using System;
using System.Collections.Generic;
using System.Text;

namespace DotGram.Grammar.Parsing;

/// <summary>Where something is in the grammar text.</summary>
readonly record struct Location(int Position, int Length)
{
	public int End => Position + Length;

	public override string ToString()
	{
		return $"[{Position}..{End})";
	}
}

/// <summary>
/// Anything that knows where it came from.
/// </summary>
/// <remarks>
/// The one thing the otherwise unrelated trees have in common, and the only reason
/// they would ever need a common view. Uniform traversal across kinds, should it ever
/// be wanted, is written against this rather than bought with a base class.
/// </remarks>
interface ILocated
{
	Location At { get; }
}

// ── Products: no alternatives, so nothing to match on ────────────────────────────

sealed record GrammarFile(IReadOnlyList<Using> Usings, IReadOnlyList<Decl> Decls, Location At) : ILocated
{
	public override string ToString()
	{
		return Dump.Of(this);
	}
}

/// <summary>
/// An import: a namespace, or with <see cref="Alias"/> a C# type under a name of its own
/// (<c>@using R = Ns.Type;</c>), <see cref="Name"/> then being the type as written.
/// </summary>
sealed record Using     (bool IsHost, string Name, Location At)                    : ILocated
{
	/// <summary>The name a C# <c>using</c> alias gives <see cref="Name"/>; null for a namespace.</summary>
	public string? Alias { get; init; }
}
sealed record Param     (string Name, TypeRef? Type, Location At)                  : ILocated;
sealed record TypeRef   (bool IsHost, string Name, bool IsSequence, Location At)   : ILocated
{
	/// <summary>What a generic C# type was given between its brackets, each a C# type itself.</summary>
	/// <remarks>
	/// <see cref="Name"/> already spells them — <c>KeyValuePair&lt;string, Row&gt;</c> — because
	/// the name is what every later stage writes into the generated file. These are for the one
	/// question the spelling cannot be asked as: whether each type exists.
	/// </remarks>
	public IReadOnlyList<TypeRef> TypeArguments { get; init; } = [];

	/// <summary>
	/// Whether the type was written with <c>?</c> after it, <c>@Model.Rule?</c>: a value that may be absent
	/// (§4.1). <see cref="Name"/> does not carry it, so that what the host is asked about is the type itself;
	/// of an array, <c>@Model.Rule?[]</c>, it is the elements that may be absent.
	/// </summary>
	public bool IsOptional { get; init; }

	/// <summary>The element as the generated file spells it: <see cref="Name"/>, and <c>?</c> after it where it may be absent.</summary>
	public string Element => IsOptional ? Name + "?" : Name;

	/// <summary>The type as metadata names its generic definition: <c>KeyValuePair`2</c>.</summary>
	/// <remarks>The name itself where the type takes no arguments.</remarks>
	public string Definition =>
		TypeArguments.Count == 0 ? Name : Name.Substring(0, Name.IndexOf('<')) + "`" + TypeArguments.Count;
}

sealed record Rebinding (string Left, string Right, Location At)                   : ILocated;

/// <summary><c>#q</c> in a count: the length of the text bound to <c>$q</c>, read when the count is reached.</summary>
sealed record LengthOf  (string Name, Location At)                                 : ILocated;

// ── Sums: flat, one level of alternatives each ───────────────────────────────────

/// <summary>
/// The two directives of §6, and the whole of the difference between them: whether
/// input that does not match may sit between the matches.
/// </summary>
enum PublishKind { Parse, Find, Yield }

/// <summary>Who may call what a directive publishes (§6): C#'s three, and public unless it says.</summary>
enum PublishAccess { Public, Internal, Private }

/// <summary>What a grammar file declares.</summary>
abstract record Decl : ILocated
{
	/// <remarks>
	/// An init property rather than a positional parameter, deliberately: as a
	/// parameter it would appear in every pattern over every case, and the patterns are
	/// what this shape exists for.
	/// </remarks>
	public required Location At { get; init; }

	public sealed record Rule(
		string Name, IReadOnlyList<Param> Params, TypeRef? Type, Expr Body) : Decl
	{
		/// <summary>
		/// <c>Name? = …</c>: a rule that may give back what it read — inside it, a choice
		/// or a repetition may be revisited after a later failure — where the language
		/// otherwise commits (§4). Over characters every rule gives back, and the mark is
		/// what it already is.
		/// </summary>
		public bool GivesBack { get; init; }

		/// <summary>
		/// <c>on fail "…"</c>: what a refusal of this rule says, where the refusal is this
		/// rule's own — it was entered here and read nothing (§7.5).
		/// </summary>
		/// <remarks>
		/// Whatever is written, handed back as it stands: a sentence for a reader, or a code
		/// for a caller that has its own words for it in its own languages. Nothing here
		/// reads it.
		/// </remarks>
		public string? OnFail { get; init; }

		/// <summary>
		/// The rule a rebinding's right side replaces, where this rule is what the parser made
		/// of an expression written there (<c>with (Sp = '_')</c>); null for a rule the author
		/// declared. Its name is one the author never wrote, and a message about it says where
		/// the expression is instead.
		/// </summary>
		public string? Replaces { get; init; }
	}

	public sealed record Namespace(
		string Name, IReadOnlyList<Rebinding> Rebindings, IReadOnlyList<Using> Usings, IReadOnlyList<Decl> Decls) : Decl;

	public sealed record Publish(
		PublishKind Kind, string RuleName, IReadOnlyList<Rebinding> Rebindings, string? Alias) : Decl
	{
		/// <summary><c>internal parse …</c>, <c>private find …</c>: what the methods are declared as.</summary>
		public PublishAccess Access { get; init; }

		/// <summary>
		/// <c>positional parse …</c>: the parse is also read from a position and inside a
		/// window of the input. False on a <c>find</c> and a <c>yield</c>, which refuse it.
		/// </summary>
		public bool Positional { get; init; }

		/// <summary>Where the word <c>positional</c> stands, for what refuses it later; -1 where it is not written.</summary>
		public int PositionalAt { get; init; } = -1;

		/// <summary>Where each word before the verb stands: the access, <c>positional</c>.</summary>
		public IReadOnlyList<int> ModifierPositions { get; init; } = [];

		/// <summary>Requests an additional buffered pull-input publication.</summary>
		public bool BufferedInput { get; init; }

		public bool BufferedBytes { get; init; }

		public bool Yield { get; init; }
		public TypeRef? ResultType { get; init; }
	}

	/// <summary>
	/// <c>context : @T</c> — the name a grammar's own state travels under.
	/// </summary>
	/// <remarks>
	/// A name and a type and no body, which is what tells it from the rule it otherwise
	/// looks like: `context : @T = …` declares a rule called `context`, and this does not.
	/// </remarks>
	public sealed record Context(TypeRef Type) : Decl;

	/// <summary>
	/// <c>state : @T</c> — the type every mark a <c>with state</c> site places is written
	/// in.
	/// </summary>
	/// <remarks>
	/// One type for all of them rather than one per concern: what tells two marks apart is
	/// their value, read by the hook that cares, and a hook that cares about neither walks
	/// past both. That is a deliberate limit and §7.8 states it.
	/// </remarks>
	public sealed record State(TypeRef Type) : Decl;

	public sealed override string ToString()
	{
		return Dump.Of(this);
	}
}

enum QuantifierKind { Optional, ZeroOrMore, OneOrMore, Count }

/// <summary>
/// The role of a block binding: <c>as prefix</c>, <c>as indent</c>, or <c>as (P)</c>, which is
/// <see cref="General"/>.
/// </summary>
enum UseRole { Prefix, Indent, General }

/// <summary>The shape of a recognition expression.</summary>
abstract record Expr : ILocated
{
	public required Location At { get; init; }

	public sealed record Choice    (IReadOnlyList<Expr> Alternatives)          : Expr;
	public sealed record Sequence  (IReadOnlyList<Expr> Operands)              : Expr;

	/// <summary><c>a ~ b</c> — a sequence with no trivia between its operands (§4.5).</summary>
	public sealed record Glued     (IReadOnlyList<Expr> Operands)              : Expr;
	public sealed record Construct (Expr Pattern, Expr Value)                  : Expr;

	/// <summary>An alternative that states its own binding power (§4.3.1).</summary>
	public sealed record Bound     (Expr Body, bool IsLeft, int Level)         : Expr;

	/// <summary>A repetition that survives a bad element (§8.2).</summary>
	public sealed record Recovering(Expr Body, Expr Sync, Expr? Factory)       : Expr;

	public sealed record Switch(Expr Value, IReadOnlyList<SwitchCase> Cases) : Expr;
	public sealed record SwitchCase(string? Label, Expr Body);
	public sealed record Guard     (Expr Value)                                : Expr
	{
		/// <summary>
		/// What a refusal says where this guard said no and nothing else is named (§7.5):
		/// <c>when @(…) on fail "…"</c>. Null where the guard is said by its C#.
		/// </summary>
		public string? OnFail { get; init; }

		/// <summary>Where the <c>on</c> of its <c>on fail</c> stands, or -1 where it has none.</summary>
		public int OnFailAt { get; init; } = -1;
	}

	/// <summary>
	/// <c>when A is B</c> — a question about two recognizers rather than about the input.
	/// </summary>
	/// <remarks>
	/// True where the two have a string in common, decided when the parser is generated and
	/// gone by the time one runs. What makes it useful is that `with` substitutes a rule at
	/// every one of its uses, so `parse S with (Version = "Sql2008")` decides every such
	/// question in the parser it publishes, and the alternatives that lost are not emitted.
	/// </remarks>
	public sealed record Condition (Test Test)                                 : Expr;
	public sealed record Capture   (string Name, Expr Operand)                 : Expr;

	/// <summary>
	/// <c>$q: X</c> — the text <c>X</c> matched, bound to <c>q</c> for a later <see cref="Same"/>
	/// or count to read.
	/// </summary>
	/// <remarks>
	/// Not a capture: it is no member of a built type and nothing in C# sees it, so a rule
	/// that binds keeps the result it would have without the binding. Binding names and
	/// capture names are apart, and <c>q: ($q: X)</c> is both.
	/// </remarks>
	public sealed record Bind      (string Name, Expr Operand)                 : Expr;

	/// <summary><c>$q</c> — the very text bound to <c>q</c>, matched again.</summary>
	public sealed record Same      (string Name)                               : Expr;
	public sealed record Group     (Expr Body)                                 : Expr;
	public sealed record Atomic    (Expr Body)                                 : Expr;
	public sealed record Lookahead (bool IsPositive, Expr Operand)             : Expr;
	public sealed record Literal(bool IsChar, string Value) : Expr
	{
		/// <summary>Whether a trailing `i` asked for this literal to match without regard to case.</summary>
		public bool IgnoreCase { get; init; }
	}

	public sealed record ElementSet(bool IsNegated, IReadOnlyList<Elem> Items) : Expr;
	public sealed record HostFragment(string Text)                             : Expr;

	/// <summary>
	/// A number, which is a value rather than a recognizer.
	/// </summary>
	/// <remarks>
	/// Only where a value goes: an argument to a parameterized rule (§4.2). There is no
	/// position in a recognition expression where a bare number means anything, which is
	/// why it is not one of the operands.
	/// </remarks>
	public sealed record Number(int Value) : Expr;

	public sealed record Reference(bool IsHost, string Name, IReadOnlyList<TypeRef> TypeArguments) : Expr
	{
		/// <summary>
		/// The fewest items a recognizer of the host reads on every success, as its read-length mark says:
		/// 1 for <c>@Op:+</c> or <c>@{Op:+}</c>, 0 where nothing is marked.
		/// </summary>
		public int Least { get; init; }
	}

	public sealed record Call     (Reference Target, IReadOnlyList<Expr> Arguments)                  : Expr;

	public sealed record Quantified(
		Expr Operand, QuantifierKind Kind, int? Min, string? MinName, int? Max, string? MaxName) : Expr
	{
		/// <summary><c>{#q}</c>, <c>{#q,}</c>, <c>{#q,m}</c>: a lower bound that is a bound text's length.</summary>
		/// <remarks>
		/// Init properties rather than positional ones, so that the patterns over the other
		/// counts keep their shape. Where it is set, <see cref="Min"/> and <see cref="MinName"/>
		/// are null.
		/// </remarks>
		public LengthOf? MinLength { get; init; }

		/// <summary><c>{#q}</c>, <c>{n,#q}</c>: an upper bound that is a bound text's length.</summary>
		/// <remarks>Where it is set, <see cref="Max"/> and <see cref="MaxName"/> are null.</remarks>
		public LengthOf? MaxLength { get; init; }
	}

	/// <summary>
	/// <c>Expression with (A = B, ...)</c> — §5.1's substitution, applied to one
	/// expression instead of a whole <see cref="Decl.Namespace"/> block.
	/// </summary>
	public sealed record With(Expr Operand, IReadOnlyList<Rebinding> Rebindings) : Expr;

	/// <summary>
	/// <c>Expression with state @(...)</c> — §7.8's mark, standing over one operand's
	/// extent.
	/// </summary>
	/// <remarks>
	/// The same first word as <see cref="With"/> and a different mechanism, which is why
	/// it is qualified: <c>with (A = B)</c> replaces rules before anything runs, and this
	/// leaves recognition untouched and is read by the hooks that name <c>parserState</c>.
	/// </remarks>
	public sealed record Marked(Expr Operand, Expr Value) : Expr;

	/// <summary>
	/// <c>use X as prefix</c>, <c>use X as indent</c>, <c>use X as (P)</c> — a block binding, read only
	/// where line blocks are (<c>docs/internal/design/line-blocks.md</c>).
	/// </summary>
	/// <remarks>
	/// An element of a sequence, not an operand. Where <see cref="Body"/> is null it is the short form,
	/// whose scope is the rest of the sequence it stands in; with <c>in</c> the scope is the body alone.
	/// </remarks>
	/// <param name="Opener">X: what is read where the binding stands, and opens the block.</param>
	/// <param name="Role">How every later line of the block begins.</param>
	/// <param name="RoleOperand">P, for <see cref="UseRole.General"/>; null for the other two.</param>
	/// <param name="Body">The operand after <c>in</c>, or null in the short form.</param>
	public sealed record Use(Expr Opener, UseRole Role, Expr? RoleOperand, Expr? Body) : Expr;

	public sealed override string ToString()
	{
		return Dump.Of(this);
	}
}

/// <summary>One member of an element set.</summary>
abstract record Elem : ILocated
{
	public required Location At { get; init; }

	public sealed record Chars   (string From, string? To)  : Elem;
	public sealed record Category(string Name)              : Elem;
	public sealed record Ref     (Expr.Reference Reference) : Elem;
}

// ── Rendering, in one place rather than spread over every case ───────────────────

static class Dump
{
	public static string Of(GrammarFile file)
	{
		var text = new StringBuilder().AppendEndingWith("File");

		foreach (var import in file.Usings)
			Write(text, 1, Label(import));

		foreach (var declaration in file.Decls)
			Write(text, 1, declaration);

		return text.ToString().TrimEnd();
	}

	public static string Of(Decl declaration)
	{
		var text = new StringBuilder();

		Write(text, 0, declaration);

		return text.ToString().TrimEnd();
	}

	public static string Of(Expr expression)
	{
		var text = new StringBuilder();

		Write(text, 0, expression);

		return text.ToString().TrimEnd();
	}

	static void Write(StringBuilder text, int depth, string label)
	{
		text.Append('\t', depth).AppendEndingWith(label);
	}

	static void Write(StringBuilder text, int depth, Decl declaration)
	{
		switch (declaration)
		{
			case Decl.Rule(var name, var parameters, var type, var body) rule:

				Write(text, depth, $"Rule {Quote(name)}{(rule.GivesBack ? " ?" : "")}");

				foreach (var parameter in parameters)
					Write(text, depth + 1, Label(parameter));

				if (type is not null)
					Write(text, depth + 1, Label(type));

				Write(text, depth + 1, body);
				break;

			case Decl.Namespace(var name, var rebindings, var usings, var declarations):

				Write(text, depth, $"Namespace {Quote(name)}");

				foreach (var rebinding in rebindings)
					Write(text, depth + 1, Label(rebinding));

				foreach (var import in usings)
					Write(text, depth + 1, Label(import));

				foreach (var nested in declarations)
					Write(text, depth + 1, nested);

				break;

			case Decl.Publish(var kind, var rule, var rebindings, var alias) publish:

				var access = (publish.Access == PublishAccess.Public ? "" : publish.Access + " ") +
					(publish.Positional ? "Positional " : "");

				Write(text, depth, alias is null
					? $"Publication {access}{kind} {Quote(rule)}"
					: $"Publication {access}{kind} {Quote(rule)} as {Quote(alias)}");

				if (publish.BufferedInput) Write(text, depth + 1, "Input stream");
				if (publish.BufferedBytes) Write(text, depth + 1, "Input stream bytes");
				if (publish.Yield) Write(text, depth + 1, "Yield" + (publish.ResultType is { } yielded ? " " + Label(yielded) : ""));
				else if (publish.ResultType is { } result) Write(text, depth + 1, "Result " + Label(result));

				foreach (var rebinding in rebindings)
					Write(text, depth + 1, Label(rebinding));

				break;
		}
	}

	static void Write(StringBuilder text, int depth, Expr expression)
	{
		Write(text, depth, Label(expression));

		foreach (var child in Children(expression))
			Write(text, depth + 1, child);

		if (expression is Expr.ElementSet(_, var items))
			foreach (var item in items)
				Write(text, depth + 1, Label(item));

		if (expression is Expr.Reference(_, _, var typeArguments))
			foreach (var typeArgument in typeArguments)
				Write(text, depth + 1, Label(typeArgument));

		if (expression is Expr.With(_, var rebindings))
			foreach (var rebinding in rebindings)
				Write(text, depth + 1, Label(rebinding));
	}

	/// <summary>Sub-expressions, in source order. The one place traversal is defined.</summary>
	public static IReadOnlyList<Expr> Children(Expr expression)
	{
		return expression switch
		{
			Expr.Choice(var alternatives) => alternatives,
			Expr.Sequence(var operands) => operands,
			Expr.Glued(var operands) => operands,
			Expr.Construct(var pattern, var value) => [pattern, value],
			Expr.Guard(var value) => [value],
			Expr.Switch(var value, var cases) => new[] { value }.Concat(cases.Select(one => one.Body)).ToArray(),
			Expr.Condition(var test) => Test.Operands(test),
			Expr.Capture(_, var operand) => [operand],
			Expr.Bind(_, var operand) => [operand],
			Expr.Bound(var body, _, _) => [body],
			Expr.Recovering(var body, var sync, null) => [body, sync],
			Expr.Recovering(var body, var sync, var factory) => [body, sync, factory],
			Expr.Group(var body) => [body],
			Expr.Atomic(var body) => [body],
			Expr.Lookahead(_, var operand) => [operand],
			Expr.Quantified(var operand, _, _, _, _, _) => [operand],
			Expr.With(var operand, _) => [operand],
			Expr.Marked(var operand, var value) => [operand, value],
			Expr.Call(var target, var arguments) => [target, .. arguments],
			Expr.Use(var opener, _, var role, var body) => new[] { opener, role, body }.OfType<Expr>().ToArray(),
			_ => [],
		};
	}

	public static string Label(Using import)
	{
		return $"Using{(import.IsHost ? " (C#)" : "")} {(import.Alias is null ? "" : Quote(import.Alias) + " = ")}{Quote(import.Name)}";
	}

	public static string Label(Param parameter)
	{
		return $"Parameter {Quote(parameter.Name)}";
	}

	public static string Label(Rebinding rebinding)
	{
		return $"Rebinding {Quote(rebinding.Left)} = {Quote(rebinding.Right)}";
	}

	public static string Label(TypeRef type)
	{
		return $"Type{(type.IsHost ? " (C#)" : "")} {Quote(type.Name)}{(type.IsOptional ? "?" : "")}{(type.IsSequence ? "[]" : "")}";
	}

	public static string Label(Expr expression)
	{
		return expression switch
		{
			Expr.Choice => "Choice",
			Expr.Construct => "Alternative",
			Expr.Bound(_, var isLeft, var level) => (isLeft ? "Left " : "Right ") + level,
			Expr.Recovering => "Recovering",
			Expr.Sequence => "Sequence",
			Expr.Glued => "Glued",
			Expr.Guard { OnFail: { } said } => $"Guard on fail {Quote(said)}",
			Expr.Guard => "Guard",
			Expr.Switch => "Switch",
			Expr.Condition => "Condition",
			Expr.Capture(var name, _) => $"Capture {Quote(name)}",
			Expr.Bind(var name, _) => $"Bind {Quote(name)}",
			Expr.Same(var name) => $"Same {Quote(name)}",
			Expr.Group => "Group",
			Expr.Atomic => "Atomic",
			Expr.Lookahead(true, _) => "PositiveLookahead",
			Expr.Lookahead(false, _) => "NegativeLookahead",
			Expr.Literal(true, var value) => $"Char {Quote(value)}",
			Expr.Literal(false, var value) => $"String {Quote(value)}",
			Expr.ElementSet(true, _) => "ElementSet (negated)",
			Expr.ElementSet(false, _) => "ElementSet",
			Expr.HostFragment(var text) => $"CSharp {Quote(text)}",
			Expr.Reference(var isHost, var name, _) reference => $"Reference{(isHost ? " (C#)" : "")} {Quote(name)}{(reference.Least > 0 ? " :+" : "")}",
			Expr.Call => "Call",

			Expr.Quantified(_, var kind, var min, var minName, var max, var maxName) quantified => kind switch
			{
				QuantifierKind.Optional => "Optional",
				QuantifierKind.ZeroOrMore => "ZeroOrMore",
				QuantifierKind.OneOrMore => "OneOrMore",
				_ => $"Count {Bound(min, minName, quantified.MinLength)}..{Bound(max, maxName, quantified.MaxLength) ?? "*"}",
			},

			Expr.With => "With",
			Expr.Marked => "Marked",

			Expr.Use(_, var role, _, var body) => (role switch
			{
				UseRole.Prefix => "Use prefix",
				UseRole.Indent => "Use indent",
				_              => "Use general",
			}) + (body is null ? "" : " in"),

			_ => expression.GetType().Name,
		};
	}

	public static string Label(Elem item)
	{
		return item switch
		{
			Elem.Chars(var from, null) => $"Char {Quote(from)}",
			Elem.Chars(var from, var to) => $"Range {Quote(from)}..{Quote(to)}",
			Elem.Category(var name) => $"Category {Quote(name)}",
			Elem.Ref => "Item",
			_ => item.GetType().Name,
		};
	}

	static string? Bound(int? value, string? name, LengthOf? length)
	{
		return length is not null ? "#" + length.Name : name ?? value?.ToString();
	}

	public static string Quote(string value)
	{
		return $"\"{value.Replace("\\", @"\\").Replace("\"", "\\\"")}\"";
	}
}
