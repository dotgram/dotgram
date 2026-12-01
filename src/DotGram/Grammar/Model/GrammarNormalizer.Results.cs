using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>
/// What each rule's value is, and how it is arrived at.
/// </summary>
/// <remarks>
/// <para>
/// Five ways, and the order between them is the language's rather than this file's: a
/// rule that wrote a <c>=&gt;</c> has said it, a sequence result collects (§4.1 case 2),
/// a rule typed as another takes that one's value (§4.1 case 3), and a declared type is
/// filled by its constructor or written into (§7.3, in that order).
/// </para>
/// <para>
/// What they have in common is the shape of the answer: every one of them ends as a
/// <see cref="Construction"/> on an alternative, so nothing downstream has to know which
/// way was taken — the machine numbers the captures, gives them up on a failed
/// alternative and rebuilds them at the accepting state, the same for all five.
/// </para>
/// </remarks>
sealed partial class GrammarNormalizer
{
	static IReadOnlyList<Node> ValueAlternatives(Node body)
	{
		return body is Node.Choice(var nodes) ? nodes : [body];
	}

	/// <summary>
	/// The C# type a rule declared for itself, if it declared one.
	/// </summary>
	/// <remarks>
	/// Only a C# type: <c>: @T</c> and the keywords that are always C# (§2). A type that
	/// names a rule is §4.1 case 3 and is not built, so it is left for the rule's own
	/// value to be worked out from its captures.
	/// </remarks>
	void ComputeTypes()
	{
		foreach (var rule in _rules)
		{
			if (rule.Declaration?.Type is not { } type)
				continue;

			if (type.IsHost || IsTypeKeyword(type.Name))
			{
				// §4.1 case 4: `: @string` over a rule that builds nothing and captures
				// nothing says out loud what such a rule says by default — the extent it
				// matched. Recorded as no declared type at all, because a declared one is
				// what tells the emitter to expect a value the machine never builds.
				if (IsKeyword(TypeName(type), KnownType.Text) &&
					_bodies.TryGetValue(rule, out var said) &&
					!HasCapture(said) &&
					Constructs(said).FirstOrDefault() is null)
				{
					continue;
				}

				_types[rule] = TypeName(type);

				continue;
			}

			// §4.1 case 3: `A : B` says A's value is B's. Nothing here knows how to make
			// that true, and what happened before this was worse than not knowing — the
			// declaration was dropped and A got a type generated from its own captures, so
			// a rule said one thing and meant another with nothing to read about it.
			// A rule taking the parameter as its type is §4.2 rather than §4.1 case 3: each
			// specialization has one concrete argument, so there is an answer, and lowering
			// wrote down what to ask. The template itself is not in `_rules`.
			// §4.2: the parameter's type, which lowering wrote down per specialization. The
			// template itself is not in `_rules`, so nothing is reported about it here.
			if (rule.Declaration.Params.Any(one => one.Name == type.Name))
				continue;

			// A specialization has answered this already, against the rules it actually
			// calls rather than the ones its namespace names (§5.1). Looking the name up
			// again here would undo that.
			if (_produces.ContainsKey(rule))
				continue;

			// §4.1 case 3: `A : B` says A's value is B's. Recorded the same way and
			// resolved with the rest — a rule named in type position is a rule whose type
			// this one takes.
			if (rule.Namespace.LookupQualified(type.Name) is { } produced)
			{
				_produces[rule] = (produced, type.IsSequence);

				continue;
			}

			Report(
				UnbuiltRuleType,
				$"'{rule.Name}' declares its type as '{type.Name}', which is neither a {HostLanguage} type " +
				$"nor a rule in view. §4.1 case 3 takes the value of a rule named here; a {HostLanguage} type " +
				"is written with '@'.",
				type.At);
		}

		ResolveProduced();
	}

	/// <summary>
	/// The name of the type the grammar generates for a rule, where it will generate one: a rule that
	/// declares no type, captures, and builds nothing of its own (§4.1 case 3). Null for any other.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Asked where another rule takes this one's type, <c>Swapped : Pair</c>, before the results are
	/// worked out; <see cref="CheckNamedTypes"/> holds the answer to what they turned out to be. The
	/// type is spelled as the class it is nested in reads it, the rule's identifier, which is what
	/// <see cref="Emit.ResultTypes"/> calls it unless that name is taken, and a name the grammar
	/// writes may not be (GRAM5018).
	/// </para>
	/// <para>
	/// It used to be <c>string</c>, the text such a rule matched: a rule typed by it was handed a value
	/// of the generated type and declared to give back a string, and the generated file did not
	/// compile (CS0029).
	/// </para>
	/// </remarks>
	string? GeneratedTypeOf(RuleSymbol rule)
	{
		if (GeneratedNameOf(rule) is not { } name)
			return null;

		_namedTypes[name] = rule;

		return name;
	}

	/// <summary>The same, asked without the grammar's naming it.</summary>
	string? GeneratedNameOf(RuleSymbol rule)
	{
		if (rule.Declaration is null || _types.ContainsKey(rule) || _produces.ContainsKey(rule) ||
			!_bodies.TryGetValue(rule, out var body) || !HasCapture(body) || Constructs(body).Any())
			return null;

		return _language.GeneratedTypeName(rule);
	}

	/// <summary>
	/// The rules whose generated type the grammar names, by that name: a rule typed by one
	/// (<see cref="GeneratedTypeOf"/>) and a construction that builds one (<c>=&gt; Pair(a, b)</c>).
	/// </summary>
	readonly Dictionary<string, RuleSymbol> _namedTypes = new(StringComparer.Ordinal);

	/// <summary>Whether the grammar generates a type for this rule, made from its captures (§4.1 case 3).</summary>
	bool HasGeneratedType(RuleSymbol rule)
	{
		return !_types.ContainsKey(rule) && _results.TryGetValue(rule, out var members) && members.Count > 0;
	}

	/// <summary>
	/// What a capture holds, as the generated code declares it: a rule's declared type, the type the
	/// grammar generates for it, or text; and a sequence of that where it collects.
	/// </summary>
	string TypeOf(ResultMember member)
	{
		var type = member.Rule is not { } rule ? _language.Spelling(KnownType.Text)
			: _types.TryGetValue(rule, out var declared) ? declared
			: HasGeneratedType(rule) ? _language.GeneratedTypeName(rule)
			: _language.Spelling(KnownType.Text);

		return member.IsSequence ? _language.SequenceOf(type) : type;
	}

	/// <summary>
	/// Whether a value of one type can certainly not be put where the other is declared, as far as
	/// the grammar can tell without the host.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Only between types whose every conversion is known here: the types the grammar generates,
	/// which declare none; C#'s own types written by their keywords, which no grammar can shadow;
	/// and arrays of those. A conversion may be declared on either side, so a type of the host's on
	/// either side — a <c>Box</c> with an <c>implicit operator Box(Pair)</c>, a <c>String</c> of its own
	/// with one from <c>string[]</c> — is the C# compiler's to judge, on the grammar's line (§7.6).
	/// </para>
	/// <para>
	/// Between two of them the answer is no where one is text or a generated type and the other a
	/// different one, or one is an array and the other is not; between two of C#'s value types, where
	/// C# has no implicit conversion from the one to the other (<c>long</c> to <c>int</c> is explicit
	/// only, <c>bool</c> converts to no number); never where the target is <c>object</c>. Arrays of
	/// value types convert only where the elements are the same type.
	/// </para>
	/// </remarks>
	bool CannotHold(string to, string from)
	{
		return CannotHold(to, from, false);
	}

	bool CannotHold(string to, string from, bool elements)
	{
		to   = Plain(to);
		from = Plain(from);

		if (!Known(to) || !Known(from) || to == from || IsKeyword(to, KnownType.Object))
			return false;

		var toElement   = _language.ElementOf(to);
		var fromElement = _language.ElementOf(from);

		if (toElement is not null && fromElement is not null)
			return CannotHold(toElement, fromElement, true);

		if (toElement is null != fromElement is null)
			return true;

		if (IsKeyword(to, KnownType.Text) || IsKeyword(from, KnownType.Text) || Generated(to) || Generated(from))
			return true;

		var toKind   = _language.Classify(to,   out _);
		var fromKind = _language.Classify(from, out _);

		return toKind is >= KnownType.Boolean and <= KnownType.NUInt &&
			fromKind is >= KnownType.Boolean and <= KnownType.NUInt &&
			(elements || !ImplicitlyConverts(fromKind, toKind));

		bool Known(string type)
		{
			return _language.ElementOf(type) is { } element
				? Known(element)
				: IsTypeKeyword(type) || Generated(type);
		}

		// Asked once the results are known, which is when the set is made; once, since a grammar of
		// several hundred rules asks for every construction that hands a capture back. Only of the
		// rules that stay: one nothing reaches is pruned and its type never written, and the name may
		// be a type of the host's, with conversions of its own.
		bool Generated(string type)
		{
			_generatedNames ??= [.. Kept().Where(HasGeneratedType).Select(_language.GeneratedTypeName)];

			return _generatedNames.Contains(type);
		}

		// `global::System.String` is `string` whatever the grammar imports; `String` or `System.String`
		// alone may be a type of the host's, and is left alone.
		string Plain(string type)
		{
			var kind = _language.Classify(type, out var form);

			return kind is KnownType.Text or KnownType.Object && form == TypeSpellingForm.Global ? _language.Spelling(kind) : type;
		}
	}

	/// <summary>
	/// Whether C# converts a value of one of its value types to another implicitly: the identity and the
	/// implicit numeric conversions of the language specification (§10.2.3), nothing to or from <c>bool</c>.
	/// </summary>
	static bool ImplicitlyConverts(KnownType from, KnownType to)
	{
		if (from == to)
			return true;

		return from switch
		{
			KnownType.SByte  => to is KnownType.Int16 or KnownType.Int32 or KnownType.Int64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt,
			KnownType.Byte   => to is KnownType.Int16 or KnownType.UInt16 or KnownType.Int32 or KnownType.UInt32 or KnownType.Int64 or KnownType.UInt64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt or KnownType.NUInt,
			KnownType.Int16  => to is KnownType.Int32 or KnownType.Int64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt,
			KnownType.UInt16 => to is KnownType.Int32 or KnownType.UInt32 or KnownType.Int64 or KnownType.UInt64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt or KnownType.NUInt,
			KnownType.Int32  => to is KnownType.Int64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt,
			KnownType.UInt32 => to is KnownType.Int64 or KnownType.UInt64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NUInt,
			KnownType.Int64  => to is KnownType.Single or KnownType.Double or KnownType.Decimal,
			KnownType.UInt64 => to is KnownType.Single or KnownType.Double or KnownType.Decimal,
			KnownType.Char   => to is KnownType.UInt16 or KnownType.Int32 or KnownType.UInt32 or KnownType.Int64 or KnownType.UInt64 or KnownType.Single or KnownType.Double or KnownType.Decimal or KnownType.NInt or KnownType.NUInt,
			KnownType.Single => to is KnownType.Double,
			KnownType.NInt   => to is KnownType.Int64 or KnownType.Single or KnownType.Double or KnownType.Decimal,
			KnownType.NUInt  => to is KnownType.UInt64 or KnownType.Single or KnownType.Double or KnownType.Decimal,
			_                => false,
		};
	}

	/// <summary>The identifiers of the types the grammar generates (<see cref="CannotHold"/>).</summary>
	HashSet<string>? _generatedNames;

	/// <summary>
	/// The generated types the grammar names — a rule typed by another's, <c>Swapped : Pair</c>, and a
	/// construction <c>=&gt; Pair(a, b)</c> — held to what the rule they are made for turned out to be,
	/// and the values a construction builds one from held to its captures.
	/// </summary>
	void CheckNamedTypes()
	{
		foreach (var rule in _rules)
		{
			if (rule.Declaration?.Type is not { IsHost: false } written ||
				!_types.TryGetValue(rule, out var type) ||
				!_namedTypes.TryGetValue(_language.ElementOf(type) ?? type, out var named) ||
				HasGeneratedType(named))
				continue;

			Report(
				ConstructionTypeMismatch,
				$"'{rule.Name}' takes the type of '{named.Name}', and the grammar generates none for it: '{named.Name}' " +
				"builds its value with a '=>' of its own or captures nothing (§4.1).",
				written.At);
		}

		foreach (var (within, rule, call) in _built)
		{
			if (!HasGeneratedType(rule))
			{
				Report(
					ConstructionTypeMismatch,
					$"'{rule.Name}(…)' names a rule, and builds the type the grammar generates for it, which it " +
					$"generates for a rule that captures and says nothing of its value; '{rule.Name}' " +
					(_types.TryGetValue(rule, out var declared) ? $"declares its type, '{declared}'." : "captures nothing.") +
					$" A {HostLanguage} type or method is written with '@' (§2).",
					call.At);

				continue;
			}

			var members   = _results[rule];
			var arguments = call.Arguments;

			if (arguments.Count != members.Count)
			{
				Report(
					ConstructionTypeMismatch,
					$"'{rule.Name}(…)' is handed {arguments.Count} value{(arguments.Count == 1 ? "" : "s")}, and the " +
					$"type the grammar generates for '{rule.Name}' is built from its {members.Count} " +
					$"capture{(members.Count == 1 ? "" : "s")}, in the order the rule writes them: " +
					string.Join(", ", members.Select(static member => member.Name)) + ".",
					call.At);

				continue;
			}

			if (!_results.TryGetValue(within, out var own))
				continue;

			for (var i = 0; i < arguments.Count; i++)
			{
				if (arguments[i] is not Expr.Reference(false, var name, { Count: 0 }) ||
					own.FirstOrDefault(member => member.Name == name) is not { Element: null } held ||
					members[i].Element is not null)
					continue;

				var from = TypeOf(held);
				var to   = TypeOf(members[i]);

				if (CannotHold(to, from))
					Report(
						ConstructionTypeMismatch,
						$"'{name}' holds {from}, and '{members[i].Name}' of the type '{rule.Name}' is made of holds {to}.",
						arguments[i].At);
			}
		}
	}

	/// <summary>
	/// A construction that hands a capture back as the rule's value, held to the type the rule declares:
	/// <c>Items : @string[] = items: { Item }* =&gt; @(items)</c> hands back text where an array is
	/// declared. Said on the construction rather than by the C# compiler in the generated file.
	/// </summary>
	/// <remarks>
	/// Only what the grammar can tell without the host (<see cref="CannotHold"/>), and only a capture
	/// handed back whole, <c>=&gt; x</c> or <c>=&gt; @(x)</c>: what a C# expression makes of it is the
	/// C# compiler's question. A fold is left out, whose steps are handed the value so far.
	/// </remarks>
	void CheckConstructionTypes()
	{
		foreach (var rule in _rules)
		{
			// A clone or a specialization is left out: its declaration is checked as written, and what a
			// rebinding changes in it is told where the rebinding is (GRAM4014).
			if (rule.Declaration is null || rule.Name != rule.Declaration.Name || _folds.ContainsKey(rule) ||
				!_types.TryGetValue(rule, out var type) || !_results.TryGetValue(rule, out var members) ||
				!_bodies.TryGetValue(rule, out var body))
				continue;

			foreach (var alternative in ValueAlternatives(body))
			{
				if (alternative is not Node.Construct(_, Construction.Expression(var text, var at)) ||
					_language.SoleName(text, SoleNameRule.EveryBracketIdentifier) is not { } name ||
					members.FirstOrDefault(member => member.Name == name) is not { Element: null } held)
					continue;

				var from = TypeOf(held);

				if (CannotHold(type, from))
					Report(
						ConstructionTypeMismatch,
						$"'{rule.Name}' is declared {type} and hands back '{name}', which holds {from}. Capture what " +
						$"holds the declared type, or build it from the capture in {HostLanguage}.",
						at >= 0 ? new Location(at, name.Length) : rule.Declaration.At);
			}
		}
	}

	/// <summary>
	/// Each alternative of a rule built by a constructor (§7.3), held to the parameters it fills: a
	/// capture the alternative does not make, or makes on some of its paths only, where the parameter
	/// admits nothing; and a capture whose value the parameter cannot hold, as far as the grammar can
	/// tell (<see cref="CannotHold"/>). And each alternative of a rule built by its properties, held to
	/// the <c>required</c> ones.
	/// </summary>
	/// <remarks>
	/// The constructor is chosen by the rule's captures, so one alternative that makes them all was
	/// enough for every other to be built by it too, and what they lacked surfaced as the C#
	/// compiler's error in the generated file, or as a constructor called with the wrong arguments.
	/// Said here on the alternative, or on the capture, in the grammar. Not where the host could not
	/// say what the parameters are: the C# compiler is then the only one who can.
	/// </remarks>
	void CheckConstructorArguments()
	{
		foreach (var rule in _rules)
		{
			if (rule.Declaration is not { } declaration || !_types.TryGetValue(rule, out var type) ||
				!_results.TryGetValue(rule, out var members) || !_bodies.TryGetValue(rule, out var body))
				continue;

			foreach (var alternative in ValueAlternatives(body))
			{
				// §7.3's second way leaves a property this alternative does not capture unwritten, which a
				// required one cannot be (CS9035).
				if (alternative is Node.Construct(var filled, Construction.Initializer(var bindings)))
				{
					if (!TrySettable(type, out var properties))
						continue;

					foreach (var binding in bindings)
						if (!Captures(filled, binding.Capture) &&
							properties.Any(property => property.Name == binding.Property && property.IsRequired))
							Report(
								UnbuiltConstruction,
								$"An alternative of '{declaration.Name}' does not capture '{binding.Capture}', and '{type}' " +
								$"requires '{binding.Property}'. Capture '{binding.Capture}' in this alternative too, or build " +
								"the value with '=>' (§7.3).",
								WithoutCapture(declaration, binding.Capture));

					continue;
				}

				if (alternative is not Node.Construct(var made, Construction.Constructor(var arguments, { } parameters)))
					continue;

				for (var i = 0; i < arguments.Count; i++)
				{
					var parameter = parameters[i];

					if (arguments[i] is not { } name)
					{
						if (parameter.IsOptional || parameter.AdmitsNull || parameter.IsParams)
							continue;

						var missing = Covered(parameters, members)![i];

						Report(
							UnbuiltConstruction,
							$"An alternative of '{declaration.Name}' does not capture '{missing}', and the constructor of " +
							$"'{type}' it is built by takes it as '{parameter.Name}', which has no default and cannot be " +
							$"null. Capture '{missing}' in this alternative too, give the parameter a default or a type " +
							"that can be null, or build the value with '=>' (§7.3).",
							WithoutCapture(declaration, missing));

						continue;
					}

					if (!Writes(made, name) && !parameter.AdmitsNull)
					{
						Report(
							UnbuiltConstruction,
							$"'{name}' is captured on some paths of this alternative of '{declaration.Name}' only, and the " +
							$"constructor of '{type}' takes it as '{parameter.Name}', which cannot be null. Capture it on " +
							"every path, give the parameter a type that can be null, or build the value with '=>' (§7.3).",
							CaptureAt(declaration, name));

						continue;
					}

					// A params array takes one element as well as the array (CS1503 only where neither fits).
					var to = parameter.AdmitsNull ? _language.OptionalElementOf(parameter.Type) ?? parameter.Type : parameter.Type;

					if (to.Length > 0 &&
						members.FirstOrDefault(member => member.Name == name) is { Element: null } held &&
						CannotHold(to, TypeOf(held)) &&
						!(parameter.IsParams && _language.ElementOf(to) is { } element && !CannotHold(element, TypeOf(held))))
					{
						Report(
							ConstructionTypeMismatch,
							$"'{name}' holds {TypeOf(held)}, and the constructor of '{type}' that '{declaration.Name}' is " +
							$"built by takes it as '{parameter.Name}', which holds {parameter.Type}.",
							CaptureAt(declaration, name));
					}
				}
			}
		}
	}

	/// <summary>The first alternative a rule's declaration writes without a capture of this name, or the rule.</summary>
	static Location WithoutCapture(Decl.Rule declaration, string name)
	{
		var alternatives = declaration.Body is Expr.Choice(var written) ? written : [declaration.Body];

		foreach (var alternative in alternatives)
			if (!Subexpressions(alternative).Any(one => one is Expr.Capture(var captured, _) && captured == name))
				return alternative.At;

		return declaration.At;
	}

	/// <summary>Where a rule's declaration first captures this name, or the rule.</summary>
	static Location CaptureAt(Decl.Rule declaration, string name)
	{
		return Subexpressions(declaration.Body)
			.Where(one => one is Expr.Capture(var captured, _) && captured == name)
			.OrderBy(static one => one.At.Position)
			.FirstOrDefault()?.At ?? declaration.At;
	}

	/// <summary>
	/// C# in a rule that names one of the rule's recognizer parameters, which stands for a piece of
	/// grammar and is no value C# could read: <c>Value(tag) = switch @(Kind(tag)) { … }</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A specialization calls the argument where the parameter is written as an operand, and puts
	/// nothing in C# for it, so the name went across as written and the C# compiler said it does not
	/// exist (CS0103), in a file the author did not write. What the author meant is a value: one is
	/// handed by a value parameter, written with its type, and is a literal or a value the caller was
	/// handed itself (§4.2) — a capture, which the parse produces, is none, and is passed by capturing
	/// the call and handing both to a <c>=&gt;</c>.
	/// </para>
	/// <para>
	/// Asked of the C# the rule's declaration writes, as written: what an argument brings in is the
	/// caller's, and may name a host member of the parameter's name (<c>Use('a' &amp; when @(x()))</c>).
	/// Said only where certain. A capture of the rule of the same name is the value C# reads; a name
	/// before a dot (<c>item.Length</c>) is asked of the host as any other is, where a namespace or a
	/// type of that name would answer. Said once for each parameter as it was written.
	/// </para>
	/// </remarks>
	void CheckRecognizersInHostCode()
	{
		if (!_language.ReadsFragments)
			return;

		var asked = new HashSet<Decl.Rule>(new DeclarationIdentity());

		foreach (var rule in _rules)
		{
			if (rule.Declaration is not { Params.Count: > 0 } declaration || !asked.Add(declaration))
				continue;

			var recognizers = declaration.Params
				.Where(parameter => parameter.Type is not { } type || !type.IsHost && !IsTypeKeyword(type.Name))
				.ToList();

			if (recognizers.Count == 0)
				continue;

			var captured = new HashSet<string>(
				Subexpressions(declaration.Body).OfType<Expr.Capture>().Select(static capture => capture.Name), StringComparer.Ordinal);

			var imports = Imports(_model.Root);

			foreach (var (named, at) in Named(declaration.Body, imports))
				foreach (var parameter in recognizers)
					if (named(parameter.Name) && !captured.Contains(parameter.Name) && Unbound(parameter.Name) &&
						_parametersInHostCode.Add(parameter))
						Report(
							RecognizerInHostCode,
							$"{HostLanguage} in '{declaration.Name}' names '{parameter.Name}', a parameter that stands for a piece of " +
							"grammar and holds no value. A value is handed by a parameter written with its type, " +
							$"'{parameter.Name}: @string', and is a literal or a value the caller was handed itself; " +
							"what the parse produces is captured where the rule is called and handed to a '=>' there " +
							"(docs/syntax.md §4.2).",
							at);
		}

		// Whether nothing in the host's C# answers to the name where the generated code stands: a member of
		// the host or of a class it derives from, a class around it or imported statically, a type or a
		// namespace. There the parameter's name is that member's, and the C# compiles (`static int x`,
		// a method handed on as `Check(x)`). Where no resolver can say — a grammar compiled with no host —
		// nothing is said: the name may be the host's, and a refusal there would refuse a grammar that
		// compiles; one that does not is told by the C# compiler on the grammar's line.
		bool Unbound(string name)
		{
			return _language.KnowsHostNames && !_language.HostAnswersTo(name, Imports(_model.Root));
		}

		// For each value the declaration writes, whether it certainly names a name, and where it stands.
		IEnumerable<(Func<string, bool> Names, Location At)> Named(Expr body, IReadOnlyList<string> imports)
		{
			foreach (var part in InValues(body))
				switch (part)
				{
					// A grammar name in a value is the rule's own name for something.
					case Expr.Reference(false, var name, _):
						yield return (one => one == name, part.At);
						break;

					// The C#'s names as the C# compiler binds them where the generated code stands, beside the
					// grammar's @using directives: one that binds to nothing there is the parameter's. Which
					// names a lambda, a local or a pattern declares, and over what, is the compiler's to say.
					case Expr.HostFragment(var text):
						var unbound = _language.NamesUnboundIn(text, imports);

						yield return (one => unbound?.Contains(one) == true, part.At);
						break;
				}
		}
	}

	/// <summary>
	/// Every part of every value a rule's body writes — a guard's, a construction's, a switch's selector,
	/// a mark's, a recovery's factory, a guard among a condition's tests, C# written as an operand.
	/// </summary>
	/// <remarks>What <see cref="CheckRecognizersInHostCode"/> asks about, and the generator asks the host about ahead of it.</remarks>
	internal static IEnumerable<Expr> InValues(Expr body)
	{
		foreach (var expression in Subexpressions(body))
		{
			IReadOnlyList<Expr> values = expression switch
			{
				Expr.Guard(var guarded)               => [guarded],
				Expr.Construct(_, var built)          => [built],
				Expr.Switch(var selector, _)          => [selector],
				Expr.Marked(_, var marked)            => [marked],
				Expr.Recovering(_, _, { } factory)    => [factory],
				Expr.Condition(var test)              => Parsing.Test.Guards(test),
				Expr.HostFragment                     => [expression],
				_                                     => [],
			};

			foreach (var value in values)
				foreach (var part in Subexpressions(value))
					yield return part;
		}
	}

	/// <summary>An expression and every expression inside it.</summary>
	static IEnumerable<Expr> Subexpressions(Expr root)
	{
		var pending = new Stack<Expr>();

		pending.Push(root);

		while (pending.Count > 0)
		{
			var current = pending.Pop();

			yield return current;

			foreach (var child in Dump.Children(current))
				pending.Push(child);
		}
	}

	/// <summary>Declarations by identity: a record compares its whole body, and clones share the one instance.</summary>
	sealed class DeclarationIdentity : IEqualityComparer<Decl.Rule>
	{
		public bool Equals(Decl.Rule? x, Decl.Rule? y)
		{
			return ReferenceEquals(x, y);
		}

		public int GetHashCode(Decl.Rule rule)
		{
			return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(rule);
		}
	}

	/// <summary>The parameters <see cref="CheckRecognizersInHostCode"/> has told of.</summary>
	readonly HashSet<Param> _parametersInHostCode = [];

	/// <summary>
	/// §4.2's <c>: item</c>: a specialization's result type is its argument's.
	/// </summary>
	/// <remarks>
	/// <para>
	/// To a fixpoint, because an argument may itself be a specialization of the same kind:
	/// <c>List(Pair(Number))</c> is a sequence of what <c>Pair(Number)</c> produces, which
	/// is what <c>Number</c> produces. Each round settles at least one, so the number of
	/// rounds is bounded by the number of specializations.
	/// </para>
	/// <para>
	/// A rule with no type of its own yields the text it matched, and <c>string</c> is what
	/// an extent is — so an argument that builds nothing gives <c>: item</c> the answer
	/// <c>string</c> rather than no answer at all.
	/// </para>
	/// </remarks>
	void ResolveProduced()
	{
		for (var settled = true; settled;)
		{
			settled = false;

			foreach (var pair in _produces)
			{
				if (_types.ContainsKey(pair.Key))
					continue;

				// Only once the argument has settled, or a rule that produces a value would
				// be read as producing its extent.
				if (!_types.TryGetValue(pair.Value.Produces, out var type))
				{
					if (_produces.ContainsKey(pair.Value.Produces))
						continue;

					type = GeneratedTypeOf(pair.Value.Produces) ?? _language.Spelling(KnownType.Text);
				}

				_types[pair.Key] = pair.Value.IsSequence ? _language.SequenceOf(type) : type;
				settled          = true;
			}
		}
	}


	/// <summary>
	/// §7.3's first way of filling a result in: a constructor whose every parameter is
	/// covered by a capture.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Rewritten into what already works, the same as §4.1 case 2 above: the alternative
	/// gets a <c>=&gt;</c> carrying <see cref="ConstructorMarker"/>, and the order the
	/// captures go in is recorded beside it. Everything about numbering captures, giving
	/// them up on a failed alternative and rebuilding them at the accepting state is then
	/// the code that already does it.
	/// </para>
	/// <para>
	/// Names are matched without regard to case, which is the mechanical transform §7.3
	/// describes: the capture <c>symbol</c> fits the parameter <c>symbol</c> and the
	/// property <c>Symbol</c>. Types are not checked here — whether the capture's value
	/// goes in that parameter is C#'s question, and it will be asked on the grammar's own
	/// line now that §7.6 puts it there.
	/// </para>
	/// <para>
	/// The longest constructor every parameter of which is covered. Two of the same length
	/// both covered is an ambiguity the grammar cannot resolve, so nothing is chosen and
	/// the rule is left to be reported as unbuilt — a wrong constructor called silently is
	/// the failure worth avoiding.
	/// </para>
	/// </remarks>
	/// <summary>
	/// §4.1 case 3: a rule whose type is another rule's takes that rule's value.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The same rewrite as a sequence result one size down: the operand that produces the
	/// value becomes a capture, and the alternative gets a <c>=&gt;</c> that hands it back.
	/// Everything about numbering, giving up and rebuilding is then the code that already
	/// does it.
	/// </para>
	/// <para>
	/// Exactly one operand may produce it. Two would be a rule with two answers and no way
	/// to say which, so it is left alone and reported as unbuilt — that is a grammar to
	/// rewrite rather than a choice for this compiler.
	/// </para>
	/// </remarks>
	/// <summary>
	/// §4.1 case 4's other half: a rule that builds nothing and captures nothing yields
	/// the extent it matched, and a rule may say out loud that it wants the bounds of
	/// that extent rather than its text.
	/// </summary>
	/// <remarks>
	/// <c>: @string</c> needs no construction at all — text is what an extent already is,
	/// and the type is recorded as absent so the machine goes on doing what it did. Bounds
	/// are a value somebody has to make, so this becomes an ordinary construction whose
	/// expression is the supplied name §8.2 already defines for exactly this
	/// (<c>parserSpan</c>). Nothing new reaches the emitter: a factory that names a
	/// supplied parameter gets it, which is the rule recovery has always been written by.
	/// </remarks>
	void ExtentValues()
	{
		foreach (var rule in _rules)
		{
			if (!_types.TryGetValue(rule, out var type) || _language.Classify(type, out _) != KnownType.SourceSpan)
				continue;

			// However the grammar wrote it, the type the emitter names is the one nested in
			// the host class — there is no `DotGram.SourceSpan` to refer to any more.
			_types[rule] = _language.Spelling(KnownType.SourceSpan);

			var body = _bodies[rule];

			// A rule that captures or builds is making something of its parts; this is for
			// the one that made nothing and is asking where it was.
			if (HasCapture(body) || Constructs(body).FirstOrDefault() is not null)
				continue;

			var rewritten = new List<Node>();

			foreach (var alternative in ValueAlternatives(body))
				rewritten.Add(new Node.Construct(alternative, new Construction.Expression("parserSpan")));

			_bodies[rule] = _bodies[rule] is Node.Choice { Selection: not null } selected
				? selected.Rebuild(rewritten)
				: rewritten.Count == 1 ? rewritten[0] : new Node.Choice(rewritten);
		}
	}

	void PassThrough()
	{
		foreach (var pair in _produces)
		{
			var rule = pair.Key;

			// A folded rule's body is the rewrite §4.3 made of it — the bases and the loop
			// over the steps — and not a choice of alternatives. Its own `=>` is what the
			// fold applies at each step, so there is nothing here to supply.
			if (_folds.ContainsKey(rule))
				continue;

			if (pair.Value.IsSequence || !_types.TryGetValue(rule, out var type))
				continue;

			var alternatives = ValueAlternatives(_bodies[rule]);

			if (alternatives.Any(static alternative => alternative is Node.Construct))
				continue;

			var rewritten = new List<Node>(alternatives.Count);
			var taken     = 0;

			foreach (var alternative in alternatives)
			{
				var before = taken;
				var built  = Gather(alternative, type, ref taken);

				// One per alternative, and one only.
				if (taken != before + 1)
				{
					taken = -1;

					break;
				}

				rewritten.Add(new Node.Construct(built, Construction.Operand.Instance));
			}

			if (taken < 0)
				continue;

			_bodies[rule] = _bodies[rule] is Node.Choice { Selection: not null } selected
				? selected.Rebuild(rewritten)
				: rewritten.Count == 1 ? rewritten[0] : new Node.Choice(rewritten);
		}
	}

	void BuildByConstructor()
	{
		foreach (var rule in _rules)
		{
			if (!_types.TryGetValue(rule, out var type) ||
				rule.Declaration?.Type is { IsSequence: true } ||
				!_results.TryGetValue(rule, out var members) ||
				members.Count == 0 ||

				// The same as the pass above: a folded rule's body is the rewrite and not
				// a choice, so the "already says how to build its value" guard below would
				// look at a sequence and see no construction where every alternative has
				// one. Left alone, the whole body was wrapped in a construction and the
				// fold's own machinery met a Construct where it laid out a Sequence.
				_folds.ContainsKey(rule))
			{
				continue;
			}

			var alternatives = ValueAlternatives(_bodies[rule]);

			// A rule that says how to build its value has said it.
			if (alternatives.Any(static alternative => alternative is Node.Construct))
				continue;

			var chosen     = (IReadOnlyList<string>?)null;
			var parameters = (IReadOnlyList<MethodParameter>?)null;
			var length     = -1;
			var tied       = false;

			if (TryConstructors(type, out var constructors))
				foreach (var constructor in constructors)
				{
					if (Covered(constructor, members) is not { } order)
						continue;

					if (order.Count > length)
					{
						(chosen, parameters, length, tied) = (order, constructor, order.Count, false);
					}
					else if (order.Count == length)
					{
						tied = true;
					}
				}

			// §7.3 in the order it lists them: a constructor first, and what it could not
			// answer is asked of the properties. A tie among constructors is left alone
			// rather than fallen through — the grammar did name a way to build this type
			// and it is the ambiguity that has to be reported, not a second way found.
			var written = tied || chosen is { Count: > 0 } ? null : Settable(type, members);


			// Where the resolver cannot see the host, its no is not a missing constructor: the rule is
			// taken to be built by a constructor of its captures, which the build asks the host about. Not for a
			// type of C#'s own, which no grammar's captures fill and which needs no host to say so.
			if (!tied && chosen is null or { Count: 0 } && written is null && _language.HostUnseen && !BuiltIn(type))
				(chosen, parameters) = ([.. members.Select(static member => member.Name)], null);

			if (tied)
				_tiedConstructors.Add(rule);

			if (tied || (chosen is null or { Count: 0 } && written is null))
				continue;

			var rewritten = new List<Node>(alternatives.Count);

			// The case carries what it needs, so nothing has to be looked up later by rule. One case for
			// the alternatives that make every capture of the constructor the rule's captures chose, as
			// every alternative had; an alternative that makes fewer is built by the largest constructor
			// its own captures cover, as the author may have written one for it, and by the rule's,
			// handed nothing for what it lacks, where none is (CheckConstructorArguments holds that to
			// what each parameter admits). Every alternative was handed the rule's whole list, and the
			// emitter dropped what the alternative did not make: a constructor of two was called with
			// one, and with whichever capture that was in the first place (CS7036).
			Construction whole = written is null
				? new Construction.Constructor([.. chosen!], parameters)
				: new Construction.Initializer(written);

			foreach (var alternative in alternatives)
			{
				if (written is not null || chosen!.All(name => Captures(alternative, name)))
				{
					rewritten.Add(new Node.Construct(alternative, whole));

					continue;
				}

				var own = OwnConstructor(alternative, members, parameters is null ? null : constructors, out var ownTied);

				// Two constructors of one size that this alternative's captures cover are as ambiguous here
				// as they are for the rule: said, as the rule's tie is, rather than passed over for the
				// rule's constructor handed nothing.
				if (ownTied && rule.Declaration is { } declaration)
					Report(
						UnbuiltConstruction,
						$"Two constructors of '{type}' of as many parameters are covered by the captures of an " +
						$"alternative of '{declaration.Name}', and §7.3 cannot choose between them: build the value " +
						"with '=>' on every alternative.",
						WithoutCapture(declaration, chosen!.First(name => !Captures(alternative, name))));

				rewritten.Add(new Node.Construct(
					alternative,
					own ?? new Construction.Constructor([.. chosen!.Select(name => Captures(alternative, name) ? name : null)], parameters)));
			}

			_bodies[rule] = _bodies[rule] is Node.Choice { Selection: not null } selected
				? selected.Rebuild(rewritten)
				: rewritten.Count == 1 ? rewritten[0] : new Node.Choice(rewritten);
		}
	}

	/// <summary>The rules no constructor was chosen for because two of the largest tie (<see cref="BuildByConstructor"/>).</summary>
	readonly HashSet<RuleSymbol> _tiedConstructors = [];

	/// <summary>
	/// The largest constructor the captures of one alternative cover, where one is and no other of its
	/// size is; null where there is none to choose, or where two of the largest tie.
	/// </summary>
	static Construction.Constructor? OwnConstructor(
		Node alternative, IReadOnlyList<ResultMember> members, IReadOnlyList<IReadOnlyList<MethodParameter>>? constructors,
		out bool tied)
	{
		tied = false;

		if (constructors is null)
			return null;

		var own    = members.Where(member => Captures(alternative, member.Name)).ToList();
		var chosen = (Construction.Constructor?)null;
		var length = -1;

		foreach (var constructor in constructors)
		{
			if (Covered(constructor, own) is not { } order)
				continue;

			if (order.Count > length)
				(chosen, length, tied) = (new Construction.Constructor([.. order], constructor), order.Count, false);
			else if (order.Count == length)
				tied = true;
		}

		return tied ? null : chosen;
	}

	/// <summary>
	/// Whether a declared type is one of C#'s keyword types, by its keyword or by its name in
	/// <c>System</c>, nullable or not: what a resolver that cannot see the host still knows about.
	/// </summary>
	bool BuiltIn(string type)
	{
		return _language.ClassifyLoosely(_language.OptionalElementOf(type) ?? type) is >= KnownType.Text and <= KnownType.NUInt;
	}

	/// <summary>
	/// §7.3's second way: the properties these captures can write, or null where the type
	/// cannot be built that way.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Every <c>required</c> property has to be covered — a type saying <c>required</c> is
	/// saying it will not compile otherwise — and at least one property has to be written,
	/// or this is not building a value so much as making an empty one.
	/// </para>
	/// <para>
	/// A constructor of no parameters is not asked for here. Whether one exists is C#'s
	/// question about the initializer this emits, and it will be asked on the grammar's
	/// own line (§7.6).
	/// </para>
	/// </remarks>
	IReadOnlyList<PropertyBinding>? Settable(string type, IReadOnlyList<ResultMember> members)
	{
		if (!TrySettable(type, out var properties))
			return null;

		var written = new List<PropertyBinding>();

		foreach (var property in properties)
		{
			var found = null as string;

			foreach (var member in members)
				if (string.Equals(member.Name, property.Name, StringComparison.OrdinalIgnoreCase))
					found = member.Name;

			if (found is null)
			{
				if (property.IsRequired)
					return null;

				continue;
			}

			written.Add(new PropertyBinding(property.Name, found));
		}

		return written.Count > 0 ? written : null;
	}

	/// <summary>
	/// The captures that fill this constructor, in its own order, or null where one of its
	/// parameters has nothing to fill it.
	/// </summary>
	static IReadOnlyList<string>? Covered(
		IReadOnlyList<MethodParameter> constructor, IReadOnlyList<ResultMember> members)
	{
		if (constructor.Count == 0)
			return null;

		var order = new List<string>(constructor.Count);

		foreach (var parameter in constructor)
		{
			var found = (string?)null;

			foreach (var member in members)
				if (string.Equals(member.Name, parameter.Name, StringComparison.OrdinalIgnoreCase))
					found = member.Name;

			if (found is null)
				return null;

			order.Add(found);
		}

		return order;
	}

	/// <summary>
	/// §4.1 case 2: a rule whose type is <c>T[]</c> collects the operands that fit.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Rewritten into what already works rather than given machinery of its own. Each
	/// operand whose value is assignable to <c>T</c> becomes an ordinary capture, and the
	/// alternative gets a <c>=&gt;</c> whose text is <see cref="SequenceMarker"/> — so the
	/// captures are numbered, given up and rebuilt by exactly the code that does it for a
	/// capture the author wrote, and the only new thing is what the factory's body says.
	/// </para>
	/// <para>
	/// Only the operands of the alternative itself. Reaching inside a group would collect
	/// what a nested rule already collected — the sequence is what this rule is made of,
	/// and what its parts are made of is their own business (§4.1).
	/// </para>
	/// </remarks>
	void CollectSequences()
	{
		foreach (var rule in _rules)
		{
			if (rule.Declaration?.Type is not { IsSequence: true } declared)
				continue;

			// A rule that says how to build its value has said it; this is for the one that
			// left it to the shape of the rule.
			if (ValueAlternatives(_bodies[rule]).Any(static alternative => alternative is Node.Construct))
				continue;

			// What the declaration says, unless it named a parameter: a specialization of
			// `List(item, sep) : item[]` has `item[]` written on it and `JsonMember[]`
			// worked out for it, and the host is asked about the second. Asking about the
			// first is asking whether a type called `item` exists, which is a question with
			// no true answer — and the permissive resolver says yes to it, so this held
			// together in tests and fell apart against a compilation.
			var element = (_types.TryGetValue(rule, out var resolved) ? _language.ElementOf(resolved) : null) ?? declared.Name;

			var rewritten = new List<Node>();
			var taken     = 0;
			var joined    = new List<List<string>>();

			foreach (var alternative in ValueAlternatives(_bodies[rule]))
				rewritten.Add(new Node.Construct(
					Gather(alternative, element, ref taken, joined, null), Construction.Sequence.Instance));

			if (joined.Count > 0)
				_joined[rule] = (element, joined);

			if (taken == 0)
			{
				// The near miss, told apart from the miss. An operand that would have joined
				// the sequence and is captured by hand is the likeliest way to write this
				// wrong, and "no operand of it produces one" is untrue of it — one does, and
				// it has a name already.
				Report(
					UnbuiltConstruction,
					Spoken(_bodies[rule], element) is { } name
						? $"'{rule.Name}' declares its result as a sequence of '{element}', and " +
							$"the operand that would fill it is captured as '{name}'. A sequence result " +
							"collects the operands nothing else has spoken for (§4.1 case 2), so drop " +
							"the name and let it be collected, or keep it and build the value with '=>'."
						: $"'{rule.Name}' declares its result as a sequence of '{element}', and no " +
							"operand of it produces one — every part either builds no value or builds a " +
							$"type that is not a '{element}'. §4.1 case 2 says which operands join " +
							"a sequence.",
					declared.At);

				continue;
			}

			_bodies[rule] = _bodies[rule] is Node.Choice { Selection: not null } selected
				? selected.Rebuild(rewritten)
				: rewritten.Count == 1 ? rewritten[0] : new Node.Choice(rewritten);
		}
	}

	/// <summary>
	/// The host asked about a type by the name the grammar wrote, then under each
	/// <c>@using</c> it declared.
	/// </summary>
	/// <remarks>
	/// The same search the binder does for a type's existence, and for the same reason: a
	/// grammar writes <c>: @Trade</c> beside an <c>@using</c> and expects to be understood,
	/// exactly as C# would. Asked only about the written name, §7.3 worked for a type in
	/// the global namespace and quietly did not for one in anybody's — which is every real
	/// project, and is how this was found.
	/// </remarks>
	bool TryConstructors(string type, out IReadOnlyList<IReadOnlyList<MethodParameter>> constructors)
	{
		// A type the grammar generates has one constructor, of the captures of the rule it is made
		// for, in the order the rule writes them; the host knows nothing of it yet.
		if (_namedTypes.TryGetValue(type, out var named) && _results.TryGetValue(named, out var members))
		{
			// A member that may be absent is declared as one that can be nothing, which is also what an
			// alternative that does not make it is handed: default(int?), not default(int).
			constructors = [[.. members.Select(member => member.IsOptional && !member.IsSequence
				? new MethodParameter(member.Name, _language.OptionalElementOf(TypeOf(member)) is null ? TypeOf(member) + "?" : TypeOf(member), false, true)
				: new MethodParameter(member.Name, TypeOf(member), false))]];

			return true;
		}

		if (_language.TryWaysToBuild(type, out constructors))
			return true;

		foreach (var import in Imports(_model.Root))
			if (_language.TryWaysToBuild(import + "." + type, out constructors))
				return true;

		return false;
	}

	bool TrySettable(string type, out IReadOnlyList<ObjectMember> properties)
	{
		if (_language.TrySettableMembers(type, out properties))
			return true;

		foreach (var import in Imports(_model.Root))
			if (_language.TrySettableMembers(import + "." + type, out properties))
				return true;

		return false;
	}

	/// <summary>
	/// Whether two slots of one name hold the same thing.
	/// </summary>
	/// <remarks>
	/// The same rule holds the same thing trivially. Two rules do when both declared a
	/// type and the types are the same name — which is what makes a value of several
	/// shapes writable: every alternative of it produces the declared base, and the member
	/// that collects them has that one type. Declared, not assignable: a member has one
	/// type and it has to be a type both alternatives certainly produce, so widening one
	/// to the other's would be choosing for the author.
	/// <para>
	/// A type is the one the generated code gives the value, declared or generated: a rule typed by
	/// another, <c>Other : Pair</c>, builds the type generated for <c>Pair</c>, so <c>p: Pair</c> and
	/// <c>p: Other</c> hold one thing. Compared by declared types alone, the rule that declares none
	/// had no type to compare, and the two captures were refused as different (GRAM4007).
	/// </para>
	/// </remarks>
	bool SameValue(CaptureSlot left, CaptureSlot right)
	{
		if (Equals(left.Rule, right.Rule))
			return true;

		return left.Rule is { } first &&
			right.Rule is { } second &&
			ValueTypeOf(first) is { } one &&
			ValueTypeOf(second) is { } other &&
			string.Equals(one, other, StringComparison.Ordinal);
	}

	/// <summary>
	/// The type of a rule's value as the generated code names it: the one it declares, or the one the
	/// grammar generates for it; null where it is neither, and its value is its text.
	/// </summary>
	string? ValueTypeOf(RuleSymbol rule)
	{
		return _types.TryGetValue(rule, out var declared) ? declared : GeneratedNameOf(rule);
	}

	/// <summary>
	/// The name of a capture holding what the sequence was looking for, where there is one.
	/// </summary>
	string? Spoken(Node node, string element)
	{
		foreach (var inside in NodeWalk.Descendants(node))
			if (inside is Node.Capture(var name, var body) && Fits(body, element))
				return name;

		return null;
	}

	/// <summary>
	/// Every operand of this alternative whose value belongs in the sequence, turned into
	/// a capture — including the ones inside a group.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Groups are gone into and rule boundaries are not, which is the line §4.1 draws
	/// everywhere else: a group has no value of its own, so its operands are this rule's
	/// however they are bracketed, while what another rule is made of is that rule's
	/// business. The canonical list of §4.2 —
	/// <c>List(item, sep) : item[] = item &amp; (sep &amp; item)*</c> — therefore collects
	/// every element rather than the first, which is what the line says to a reader and is
	/// not what it did at first.
	/// </para>
	/// <para>
	/// Not into a lookahead, which consumes nothing and so contributes nothing; not into a
	/// capture the author wrote, which is a value with a name already; not into a
	/// <c>=&gt;</c>, which is another alternative's answer.
	/// </para>
	/// </remarks>
	Node Gather(Node node, string element, ref int taken)
	{
		return Gather(node, element, ref taken, null, null);
	}

	/// <param name="joined">
	/// Where the captures of a repetition that collects through more than one are listed,
	/// for <see cref="ComputeResults"/> to make them one member; null where nothing is.
	/// </param>
	/// <param name="group">The list of the repetition this node stands in, where it stands in one.</param>
	Node Gather(Node node, string element, ref int taken, List<List<string>>? joined, List<string>? group)
	{
		if (Fits(node, element))
			return Collected(node, ref taken, group);

		switch (node)
		{
			case Node.Sequence(var parts):
			{
				var built = new List<Node>(parts.Count);

				foreach (var part in parts)
					built.Add(Gather(part, element, ref taken, joined, group));

				return new Node.Sequence(built);
			}

			case Node.Choice(var alternatives):
			{
				var built = new List<Node>(alternatives.Count);

				foreach (var alternative in alternatives)
					built.Add(Gather(alternative, element, ref taken, joined, group));

				return ((Node.Choice)node).Rebuild(built);
			}

			case Node.Repeat(var body, var min, var max):
			{
				// A repetition that collects through more than one capture: each collects an
				// array of its own, and the order between them — which §4.1 promises — is kept
				// by listing them together, for one member to gather all their slots in the
				// order they were read. The grammar is left as it is.
				if (group is null && joined is not null && max != 1 && Sites(body, element) > 1)
				{
					group = [];
					joined.Add(group);
				}

				var inner = Gather(body, element, ref taken, joined, group);

				return ReferenceEquals(inner, body)
					? node
					: Repeated(node, new Node.Repeat(inner, min, max));
			}

			case Node.Atomic(var body):
			{
				var inner = Gather(body, element, ref taken, joined, group);

				return ReferenceEquals(inner, body) ? node : new Node.Atomic(inner);
			}

			case Node.Marked(var body, var text):
			{
				var inner = Gather(body, element, ref taken, joined, group);

				return ReferenceEquals(inner, body) ? node : new Node.Marked(inner, text);
			}

			// A binding is not a capture: it records where its body was, and the operands
			// inside it are this rule's as they would be without it.
			case Node.Bind bind:
			{
				var inner = Gather(bind.Body, element, ref taken, joined, group);

				return ReferenceEquals(inner, bind.Body) ? node : bind with { Body = inner };
			}

			// A repetition, as above, whose bounds are known only while reading.
			case Node.Counted(var body, var min, var max):
			{
				if (group is null && joined is not null && max is not CountBound.Items(1) && Sites(body, element) > 1)
				{
					group = [];
					joined.Add(group);
				}

				var inner = Gather(body, element, ref taken, joined, group);

				return ReferenceEquals(inner, body) ? node : Placed(node, new Node.Counted(inner, min, max));
			}

			default:
				return node;
		}
	}

	/// <summary>
	/// An operand wrapped in the capture that puts it in the sequence.
	/// </summary>
	/// <remarks>
	/// Inside a repetition rather than around it, which is where a capture the author
	/// wrote ends up: <c>rows: Row*</c> parses as <c>(rows: Row)*</c>, because a capture
	/// binds tighter than a quantifier (§10). Written the other way round the slot holds
	/// the text of the whole run instead of collecting the values.
	/// </remarks>
	Node Collected(Node part, ref int taken, List<string>? group)
	{
		var name = "item" + taken++;

		group?.Add(name);

		if (part is Node.Counted(var counted, var least, var most))
			return Placed(part, new Node.Counted(new Node.Capture(name, counted), least, most));

		if (part is not Node.Repeat(var body, var min, var max))
			return new Node.Capture(name, part);

		return Repeated(part, new Node.Repeat(new Node.Capture(name, body), min, max));
	}

	/// <summary>
	/// A repetition that replaces another, carrying over what was recorded against it.
	/// </summary>
	/// <remarks>
	/// The node is new and <c>recover</c> was recorded against the old one. Everything
	/// downstream looks recovery up by node identity, so a repetition rewritten here would
	/// quietly stop recovering — which happened once, and is what
	/// <see cref="RecognitionGraph.Orphans"/> now catches. Where it was written goes the same
	/// way, for a diagnostic about the repetition.
	/// </remarks>
	Node.Repeat Repeated(Node old, Node.Repeat rewritten)
	{
		if (_recoveries.TryGetValue(old, out var recovery))
		{
			_recoveries.Remove(old);
			_recoveries[rewritten] = recovery;
		}

		Placed(old, rewritten);

		return rewritten;
	}

	/// <summary>
	/// Whether this operand's value belongs in a sequence of <paramref name="element"/>.
	/// </summary>
	/// <remarks>
	/// A call to a rule that declared a C# type, or a repetition of one. A rule with no
	/// declared type builds a type generated from its captures, which is nobody's
	/// ancestor and so fits nothing but a sequence of <c>@object</c> — it is left out
	/// rather than guessed at.
	/// </remarks>
	bool Fits(Node part, string element)
	{
		var called = part switch
		{
			Node.Call(var rule, _)                     => rule,
			Node.Repeat(Node.Call(var rule, _), _, _)  => rule,
			Node.Counted(Node.Call(var rule, _), _, _) => rule,
			_                                          => null,
		};

		if (called is null)
			return false;

		// A type the grammar generates is known to no host: a value of one fits a sequence of that
		// type and of no other, and nothing but one fits a sequence of it.
		if (_namedTypes.ContainsKey(element))
			return (_types.TryGetValue(called, out var declared) ? declared : GeneratedNameOf(called)) == element;

		return _types.TryGetValue(called, out var type) &&
			(_language.Fits(type, element) || string.Equals(Bound(type), Bound(element), StringComparison.Ordinal));
	}

	/// <summary>The C# types the declarations write, by spelling (<see cref="Bound"/>).</summary>
	Dictionary<string, string>? _written;

	/// <summary>
	/// A C# type's name as the generated file binds it: as written where that names a type, else under
	/// the first <c>@using</c> it is declared in.
	/// </summary>
	/// <remarks>
	/// Two spellings of one type, <c>Ns2.Item</c> and <c>Item</c> beside <c>@using Ns2</c>, are one type:
	/// asked by spelling alone, a rule typed by the one did not fit a sequence of the other (GRAM4008).
	/// Whether each spelling exists is asked of every type a declaration writes, bare and under each
	/// import, before the grammar is read; so only such a name is asked about, one a declaration wrote
	/// as it stands (not an array, not a generic), and any other is its own spelling.
	/// </remarks>
	string Bound(string type)
	{
		_written ??= WrittenTypes(_model.Root);

		if (!_language.HasHost || !_written.TryGetValue(type, out var definition) || definition != type ||
			_language.TypeExists(type))
			return type;

		foreach (var import in Imports(_model.Root))
			if (_language.TypeExists(import + "." + type))
				return import + "." + type;

		return type;
	}

	/// <summary>Whether a type is one a grammar may write by keyword alone, without <c>@</c> (§2).</summary>
	bool IsTypeKeyword(string name)
	{
		return _language.IsGrammarKeyword(name);
	}

	/// <summary>Whether a spelling is the language's keyword for <paramref name="kind"/>.</summary>
	bool IsKeyword(string spelling, KnownType kind)
	{
		return _language.Classify(spelling, out var form) == kind && form == TypeSpellingForm.Syntax;
	}

	void ComputeResults()
	{
		foreach (var rule in _rules)
		{
			var body    = _bodies[rule];
			var layout  = CaptureLayout.Of(body, BuildsValue, _folds.TryGetValue(rule, out var fold) ? fold.Loop : null);
			var members = new List<ResultMember>();
			var slots   = new Dictionary<string, List<CaptureSlot>>(StringComparer.Ordinal);

			foreach (var slot in layout.Slots)
			{
				if (slots.TryGetValue(slot.Name, out var sharing))
				{
					// The same name in two alternatives is one member — but only if the two
					// agree on what it holds, since a member has one type. Two different
					// rules agree when they declared the same type: `value: Object | value:
					// Array` with both `: @JsonValue` is one member of that type, and is how
					// a value that is one of several things gets written at all.
					//
					// What they must agree on is what the author sees, not how it is kept:
					// a slot under a fold's loop collects because a step is applied once per
					// iteration, and the step's `=>` is handed one of what it collected —
					// which is what lets a name written in a tail stand in the bases too,
					// where the same rule unfolded into several alternatives (§4.3).
					if (!SameValue(sharing[0], slot) || sharing[0].Collects != slot.Collects)
						Report(
							CaptureTypeMismatch,
							$"'{slot.Name}' is captured twice in '{rule.Name}' with different types: " +
							$"{Held(sharing[0])} and {Held(slot)}.",
							rule.Declaration!.At);

					sharing.Add(slot);

					continue;
				}

				slots[slot.Name] = [slot];

				members.Add(new ResultMember(
					slot.Name,
					slot.Rule,
					slot.IsSequence,

					// A sequence is never absent: no iterations is an empty one, the same way
					// a run of no text is "".
					IsOptional: !slot.IsSequence && !Writes(body, slot.Name),
					[]));
			}

			for (var i = 0; i < members.Count; i++)
				members[i] = members[i] with
				{
					Slots = slots[members[i].Name].Select(slot => slot.Index).ToList(),
				};

			_results[rule] = _joined.TryGetValue(rule, out var joined) ? Joined(members, joined.Element, joined.Groups) : members;
		}
	}

	/// <summary>
	/// The captures of each repetition that collects through more than one (<see cref="Gather"/>),
	/// made one member that gathers their slots in the order they were read.
	/// </summary>
	/// <remarks>
	/// The captures stay in the grammar as they are, so nothing about what is read changes;
	/// what changes is only that their values arrive as one sequence. Where the operands build
	/// values of different types the member holds the sequence's element, which each of them is.
	/// </remarks>
	List<ResultMember> Joined(List<ResultMember> members, string element, IReadOnlyList<List<string>> groups)
	{
		foreach (var group in groups)
		{
			var found = members.Where(member => group.Contains(member.Name) && member is { IsSequence: true, Rule: not null }).ToList();

			if (found.Count < 2)
				continue;

			var types  = found.Select(member => _types[member.Rule!]).Distinct(StringComparer.Ordinal).Count();
			var joined = found[0] with
			{
				Slots   = [.. found.SelectMany(static member => member.Slots).OrderBy(static slot => slot)],
				Joins   = [.. found.Skip(1).Select(static member => member.Name)],
				Element = types == 1 ? null : element,
			};

			members[members.IndexOf(found[0])] = joined;
			members.RemoveAll(member => found.Skip(1).Contains(member));
		}

		return members;
	}

	/// <summary>The captures <see cref="Gather"/> listed together, per rule, with the sequence's element.</summary>
	readonly Dictionary<RuleSymbol, (string Element, List<List<string>> Groups)> _joined = [];

	/// <summary>How many operands of this node would be collected into the sequence.</summary>
	/// <remarks>An inner repetition of one counts once: it collects in order by itself.</remarks>
	int Sites(Node node, string element)
	{
		if (Fits(node, element))
			return 1;

		return node switch
		{
			Node.Sequence(var parts)       => parts.Sum(part => Sites(part, element)),
			Node.Choice(var alternatives)  => alternatives.Sum(alternative => Sites(alternative, element)),
			Node.Repeat(var body, _, _)    => Sites(body, element),
			Node.Atomic(var body)          => Sites(body, element),
			Node.Marked(var body, _)       => Sites(body, element),
			Node.Bind(_, var body, _)      => Sites(body, element),
			Node.Counted(var body, _, _)   => Sites(body, element),
			_                              => 0,
		};
	}

	/// <remarks>
	/// What the author sees, as the comparison it explains does: a slot under a fold's loop is
	/// kept as a sequence and is one value to its step.
	/// </remarks>
	static string Held(CaptureSlot slot)
	{
		return slot.Rule is null
			? "text"
			: slot.Collects
				? $"a sequence of '{slot.Rule.Name}'"
				: $"the value of '{slot.Rule.Name}'";
	}

	/// <summary>Whether a rule has a value of its own — which is to say, any capture.</summary>
	/// <summary>
	/// Whether a rule has a value of its own, rather than the text it matched.
	/// </summary>
	/// <remarks>
	/// Captures give a rule a generated type; a declared type with a <c>=&gt;</c> gives it
	/// the author's own. The second was missing, so <c>Header : @Item = 'H' &amp; eol =&gt;
	/// @(new Head())</c> — a rule that plainly has a value and no captures — was treated as
	/// text, and a capture of it held the characters instead of the <c>Item</c>.
	/// </remarks>
	bool BuildsValue(RuleSymbol rule)
	{
		return _types.ContainsKey(rule) || (_bodies.TryGetValue(rule, out var body) && HasCapture(body));
	}

	/// <summary>Whether a node makes a capture of this name on some path, by what <see cref="HasCapture"/> counts.</summary>
	static bool Captures(Node node, string name)
	{
		return node switch
		{
			Node.Capture(var captured, var body) => captured == name || Captures(body, name),
			Node.Sequence(var nodes) => nodes.Any(one => Captures(one, name)),
			Node.Choice(var nodes) => nodes.Any(one => Captures(one, name)),
			Node.Repeat(var body, _, _) => Captures(body, name),
			Node.Atomic(var body) => Captures(body, name),
			Node.Marked(var body, _) => Captures(body, name),
			Node.Construct(var built, _) => Captures(built, name),
			Node.Bind(_, var body, _) => Captures(body, name),
			Node.Counted(var body, _, _) => Captures(body, name),
			_ => false,
		};
	}

	static bool HasCapture(Node node)
	{
		return node switch
		{
			Node.Capture => true,
			Node.Sequence(var nodes) => nodes.Any(HasCapture),
			Node.Choice(var nodes) => nodes.Any(HasCapture),
			Node.Repeat(var body, _, _) => HasCapture(body),
			Node.Atomic(var body) => HasCapture(body),
			Node.Marked(var body, _) => HasCapture(body),
			Node.Construct(var built, _) => HasCapture(built),

			// Not a capture itself — a binding makes no member — but what it holds may be.
			Node.Bind(_, var body, _) => HasCapture(body),
			Node.Counted(var body, _, _) => HasCapture(body),

			// Not across a call — that is another rule's result — and not into a lookahead,
			// which consumes nothing and is compiled with its captures stripped.
			_ => false,
		};
	}
}
