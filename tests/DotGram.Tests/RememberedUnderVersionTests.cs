using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What a reader remembers under the version of its context (<c>Machine.Memo.cs</c>,
/// <see cref="GramCompilerOptions.MemoiseUnderVersion"/>) and what a lexical engine remembers of where its
/// measuring rules ended (<c>Machine.Extents.cs</c>, <see cref="GramCompilerOptions.RememberExtents"/>):
/// each held to the reader that remembers nothing, over grammars written here and over grammars made at
/// random, and to the semantics where a grammar has no hook to run.
/// </summary>
public sealed class RememberedUnderVersionTests
{
	const string Lexical =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tName = ['a'..'z']+\n" +
		"}\n";

	/// <summary>
	/// A context that counts its changes: the names it knows, a change of which is a change of
	/// <c>Version</c> — and one way to change them that does not say so.
	/// </summary>
	const string Members =
		"public sealed class Ctx " +
		"{ " +
		"public int Version; " +
		"readonly System.Collections.Generic.HashSet<string> known = new System.Collections.Generic.HashSet<string>(); " +
		"public bool Knows(string name) { return known.Contains(name); } " +
		"public bool Declare(string name) { if (known.Add(name)) Version++; return true; } " +
		"public bool Forget(string name) { if (known.Remove(name)) Version++; return true; } " +
		"public bool Silently(string name) { known.Add(name); return true; } " +
		"}";

	/// <summary>How a reader remembers.</summary>
	public enum Memo
	{
		/// <summary>Nothing.</summary>
		None,

		/// <summary>The entries that failed, under the version.</summary>
		Versioned,

		/// <summary>And the units, armed from the first token.</summary>
		Units,

		/// <summary>The entries, each answer read again and counted where it disagrees.</summary>
		Checked,
	}

	static readonly Dictionary<(string, Memo, bool, CarrierKind, bool), Assembly?> _compiled = [];

	/// <summary>A grammar compiled one way, or null where the generator refused it.</summary>
	/// <param name="turnsAgain">Whether a way back taken into a rule calls the turns of its repetitions again, which it otherwise steps over.</param>
	static Assembly? Compiled(string grammar, Memo memo, bool counts = false, CarrierKind carrier = CarrierKind.Auto, bool turnsAgain = false)
	{
		lock (_compiled)
		{
			if (_compiled.TryGetValue((grammar, memo, counts, carrier, turnsAgain), out var known))
				return known;

			var host = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
				"Host",
				[Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText($"public partial class Grammar {{ {Members} }}")],
				EmittedCode.References);

			// The switch of the step over a repetition's turns is the generator's own, and async-local.
			var flag = (System.Threading.AsyncLocal<bool>)typeof(GramCompiler).Assembly.GetType("DotGram.Grammar.Emit.Machine", throwOnError: true)!
				.GetField("CallsOpeningTurnsAgain", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

			flag.Value = turnsAgain;

			GramCompilation result;

			try
			{
				result = GramCompiler.Compile(grammar, new GramCompilerOptions
				{
					ClassName           = "Grammar",
					CSharpScanner       = RoslynCSharpScanner.Instance,
					SymbolResolver      = new RoslynSymbolResolver(host, "Grammar"),
					Lexical             = true,
					Carrier             = carrier,
					CountRules          = counts,
					MemoiseFailures     = memo != Memo.None,
					MemoiseUnderVersion = memo != Memo.None,
					MemoUnitBudget      = memo == Memo.Units ? 0 : null,
					CheckRemembered     = memo == Memo.Checked,
				});
			}
			finally
			{
				flag.Value = false;
			}

			var assembly = result.Diagnostics.Any(static one => one.Severity == GramSeverity.Error)
				? null
				: EmittedCode.Compile(result.Sources[0].Text, "Grammar", declarationMembers: Members, symbols: counts ? ["DOTGRAM_COUNTS"] : null);

			return _compiled[(grammar, memo, counts, carrier, turnsAgain)] = assembly;
		}
	}

	/// <summary>One reading with a context of its own.</summary>
	static (bool IsSuccess, string? Error, long Position) Read(Assembly assembly, string input)
	{
		// A grammar none of whose rules names the context takes none.
		var context = assembly.GetType("Grammar+Ctx")!;
		var method  = assembly.GetType("Grammar")!.GetMethods()
			.SingleOrDefault(static one => one.Name == "TryParseStart" && one.GetParameters() is [{ ParameterType: var text }, { ParameterType.Name: "Ctx" }] && text == typeof(string));
		var match   = method is null
			? assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input])!
			: method.Invoke(null, [input, Activator.CreateInstance(context)])!;

		object? Property(string name)
		{
			return match.GetType().GetProperty(name)!.GetValue(match);
		}

		return ((bool)Property("IsSuccess")!, (string?)Property("Error"), (long)Property("Position")!);
	}

	/// <summary>The sum of the static counters of a name, wherever the parser keeps them.</summary>
	static long Counted(Assembly assembly, Func<string, bool> named)
	{
		return assembly.GetTypes()
			.SelectMany(static type => type.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static))
			.Where(field => field.FieldType == typeof(long) && named(field.Name))
			.Sum(static field => (long)field.GetValue(null)!);
	}

	static void Reset(Assembly assembly, Func<string, bool> named)
	{
		foreach (var field in assembly.GetTypes()
			.SelectMany(static type => type.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static))
			.Where(field => field.FieldType == typeof(long) && named(field.Name)))
		{
			field.SetValue(null, 0L);
		}
	}

	/// <summary>
	/// <c>C</c> refused at the first token while the name is unknown, the name declared, and <c>C</c> entered
	/// there again: the failure was remembered under the version it was read at, the declaration changed the
	/// version, and the rule is read again and reads.
	/// </summary>
	[Theory]
	[InlineData("a guard",                      "C = '(' & C & ')' | n: Lexical.Name & when @(context.Knows(n))")]
	[InlineData("a guard in a rule below",      "C = '(' & C & ')' | Known\nKnown = n: Lexical.Name & when @(context.Knows(n))")]
	[InlineData("a construction a guard reads", "C = '(' & C & ')' | b: Probe & when @(b)\nProbe : @bool = n: Lexical.Name => @(context.Knows(n))")]
	public void A_rule_that_reads_the_context_is_remembered_and_read_again_where_the_context_changed(string where, string rules)
	{
		var grammar =
			Lexical +
			"context : @Ctx\n" +
			"Start = (C & '!' | Declared & C) & eof\n" +
			"Declared = when @(context.Declare(\"a\"))\n" +
			rules.Replace("\\n", "\n", StringComparison.Ordinal) + "\n" +
			"parse Start\n";

		var without = Read(Compiled(grammar, Memo.None)!, "a");
		var with    = Read(Compiled(grammar, Memo.Versioned)!, "a");

		Assert.True(without.IsSuccess, $"{where}: the reader that remembers nothing refused: {without.Error}");
		Assert.Equal(without, with);

		foreach (var input in new[] { "((a))", "((a)", "b", "(b)", "a !", "((a)) !" })
			Assert.Equal(Read(Compiled(grammar, Memo.None)!, input), Read(Compiled(grammar, Memo.Versioned)!, input));
	}

	/// <summary>
	/// <b>The contract the memo under a version rests on, broken on purpose.</b> A context changed without its
	/// version saying so is a change nothing can see: the failure remembered before it answers after it. The
	/// reader that remembers nothing reads; this one refuses.
	/// </summary>
	[Fact]
	public void A_change_the_version_does_not_count_is_not_seen()
	{
		const string grammar =
			Lexical +
			"context : @Ctx\n" +
			"Start = (C & '!' | Declared & C) & eof\n" +
			"Declared = when @(context.Silently(\"a\"))\n" +
			"C = '(' & C & ')' | n: Lexical.Name & when @(context.Knows(n))\n" +
			"parse Start\n";

		Assert.True(Read(Compiled(grammar, Memo.None)!, "a").IsSuccess);
		Assert.False(Read(Compiled(grammar, Memo.Versioned)!, "a").IsSuccess);
	}

	/// <summary>
	/// A bracket read three ways, each reading everything inside it first, with a guard on the context at the
	/// bottom: a rule that reaches the context was not remembered at all, and a nest of n around a name the
	/// context does not know read the innermost one 3^n times. Under the version its failure is remembered, and
	/// the nest costs entries by the level.
	/// </summary>
	[Fact]
	public void A_nest_whose_rule_reads_the_context_is_read_by_the_level()
	{
		const string grammar =
			Lexical +
			"context : @Ctx\n" +
			"Start = Declared & C & eof\n" +
			"Declared = when @(context.Declare(\"a\"))\n" +
			"C = '(' & C & ')' & '!' | '(' & C & ')' & '?' | '(' & C & ')' | n: Lexical.Name & when @(context.Knows(n))\n" +
			"parse Start\n";

		long Entries(Memo memo, int depth)
		{
			var assembly = Compiled(grammar, memo, counts: true)!;

			Reset(assembly, static name => name.StartsWith("CountEntered_", StringComparison.Ordinal));
			Assert.False(Read(assembly, new string('(', depth) + "b" + new string(')', depth)).IsSuccess);

			return Counted(assembly, static name => name.StartsWith("CountEntered_", StringComparison.Ordinal));
		}

		var few  = Entries(Memo.Versioned, 8);
		var many = Entries(Memo.Versioned, 16);
		var none = Entries(Memo.None, 8);

		Assert.True(many < few * 3, $"under the version: {few:N0} entries at 8 levels, {many:N0} at 16");
		Assert.True(none > few * 20, $"with nothing remembered: {none:N0} entries at 8 levels against {few:N0}");
	}

	// ── Grammars made at random ────────────────────────────────────────────────

	static readonly string[] Punctuation = ["'('", "')'", "'<'", "'>'", "','", "'!'"];

	/// <summary>A piece of a grammar made at random: how it is written, and the tokens of a text it reads.</summary>
	abstract class Piece
	{
		public abstract string Written { get; }

		/// <summary>Adds the tokens of one text the piece may read, as far down the rules as <paramref name="depth"/> lets it.</summary>
		public abstract void Sample(Random random, List<string> tokens, IReadOnlyList<Piece> rules, int depth);
	}

	/// <summary>One token: a mark, a name, or a rule that reads a name and asks the context of it.</summary>
	sealed class Token(string written, string samples) : Piece
	{
		public override string Written => written;

		public override void Sample(Random random, List<string> tokens, IReadOnlyList<Piece> rules, int depth)
		{
			tokens.Add(samples[random.Next(samples.Length)].ToString());
		}
	}

	sealed class Called(int rule) : Piece
	{
		public override string Written => "R" + rule;

		public override void Sample(Random random, List<string> tokens, IReadOnlyList<Piece> rules, int depth)
		{
			if (depth > 0)
				rules[rule].Sample(random, tokens, rules, depth - 1);
		}
	}

	sealed class Looked(bool positive, int rule) : Piece
	{
		public override string Written => (positive ? "?=" : "?!") + "R" + rule;

		public override void Sample(Random random, List<string> tokens, IReadOnlyList<Piece> rules, int depth)
		{
		}
	}

	sealed class Grouped(Piece body, string suffix) : Piece
	{
		public override string Written => "(" + body.Written + ")" + suffix;

		public override void Sample(Random random, List<string> tokens, IReadOnlyList<Piece> rules, int depth)
		{
			for (var turns = suffix switch { "?" => random.Next(2), "*" => random.Next(3), _ => 1 }; turns > 0; turns--)
				body.Sample(random, tokens, rules, depth);
		}
	}

	sealed class Chain(List<Piece> parts) : Piece
	{
		public List<Piece> Parts => parts;

		public override string Written => string.Join(" & ", parts.Select(static part => part.Written));

		public override void Sample(Random random, List<string> tokens, IReadOnlyList<Piece> rules, int depth)
		{
			foreach (var part in parts)
				part.Sample(random, tokens, rules, depth);
		}
	}

	sealed class Ways(List<Piece> ways) : Piece
	{
		public override string Written => string.Join(" | ", ways.Select(static way => way.Written));

		public override void Sample(Random random, List<string> tokens, IReadOnlyList<Piece> rules, int depth)
		{
			ways[random.Next(ways.Count)].Sample(random, tokens, rules, depth);
		}
	}

	/// <summary>A grammar made at random, and the rules it was made of.</summary>
	sealed record Made(string Grammar, IReadOnlyList<Piece> Rules);

	/// <summary>
	/// A grammar over tokens with a context: rules that call each other and themselves, and at the bottom the
	/// hooks — a name the context knows or does not, a name it is told or made to forget, by a guard or by a
	/// construction a guard reads. Half the ways of a choice begin as the way before them does, so that what
	/// one read and failed after, the next reads again at the same token: with the context as it was, or after
	/// a hook between them changed it.
	/// </summary>
	/// <param name="hooks">Whether the rules reach the hooks; without them the context is asked once, of nothing.</param>
	/// <param name="letters">How many letters a name is one of, where a name is one character.</param>
	static Made Generate(Random random, bool hooks, int? letters = null)
	{
		var text  = new StringBuilder();
		var count = 3 + random.Next(3);
		var rules = new List<Piece>();

		text.Append(letters is { } few
			? $"namespace Lexical\n{{\n\ttrivia = none\n\tName = ['a'..'{(char)('a' + few - 1)}']\n}}\n"
			: Lexical);
		text.Append("context : @Ctx\n");

		// A grammar that never asks its context has no version to remember under: without the hooks one guard
		// asks it, and always holds.
		text.Append(hooks ? "Start = R0 & eof\n" : "Start = Touched & R0 & eof\nTouched = when @(context.Version >= 0)\n");

		for (var rule = 0; rule < count; rule++)
		{
			rules.Add(Choice(random, count, hooks, 0));
			text.Append("R").Append(rule).Append(" = ").Append(rules[rule].Written).Append('\n');
		}

		if (hooks)
		{
			text.Append("Known    = n: Lexical.Name & when @(context.Knows(n))\n");
			text.Append("Unknown  = n: Lexical.Name & when @(!context.Knows(n))\n");
			text.Append("Declares = n: Lexical.Name & when @(context.Declare(n))\n");
			text.Append("Forgets  = n: Lexical.Name & when @(context.Forget(n))\n");
			text.Append("Asked    = b: Probe & when @(b)\n");
			text.Append("Probe : @bool = n: Lexical.Name => @(context.Knows(n))\n");
			text.Append("Told     = b: Teach & when @(b)\n");
			text.Append("Teach : @bool = n: Lexical.Name => @(context.Declare(n))\n");
		}

		text.Append("parse Start\n");

		return new Made(text.ToString(), rules);
	}

	static Piece Choice(Random random, int rules, bool hooks, int depth)
	{
		var count = 1 + random.Next(3);
		var ways  = new List<Piece>();

		for (var way = 0; way < count; way++)
		{
			var parts = new List<Piece>();

			// A way begins with a token, so that no rule comes back to itself where it stands.
			if (way > 0 && random.Next(2) == 0 && ways[way - 1] is Chain { Parts: var before })
				parts.AddRange(before.Take(1 + random.Next(before.Count)));
			else
				parts.Add(Leading(random, hooks));

			for (var more = random.Next(4); more > 0; more--)
				parts.Add(Item(random, rules, hooks, depth));

			ways.Add(new Chain(parts));
		}

		return ways.Count == 1 ? ways[0] : new Ways(ways);
	}

	static Piece Leading(Random random, bool hooks)
	{
		if (hooks && random.Next(3) == 0)
			return new Token(random.Next(8) switch { 0 or 1 => "Known", 2 => "Unknown", 3 => "Declares", 4 => "Forgets", 5 or 6 => "Asked", _ => "Told" }, "ab");

		if (random.Next(4) == 0)
			return new Token("Lexical.Name", "ab");

		var mark = Punctuation[random.Next(Punctuation.Length)];

		return new Token(mark, mark.Substring(1, 1));
	}

	static Piece Item(Random random, int rules, bool hooks, int depth)
	{
		switch (random.Next(depth >= 2 ? 6 : 10))
		{
			case 0 or 1:
				return Leading(random, hooks);

			case 2 or 3 or 4:
				return new Called(random.Next(rules));

			case 5:
				return new Looked(random.Next(2) == 0, random.Next(rules));

			case 6:
				return new Grouped(Choice(random, rules, hooks, depth + 1), "?");

			case 7:
				return new Grouped(Choice(random, rules, hooks, depth + 1), "*");

			default:
				return new Grouped(Choice(random, rules, hooks, depth + 1), "");
		}
	}

	/// <summary>
	/// A text for a grammar: two times in three one its rules read, with a token taken out, put in or changed
	/// some of the time, and otherwise tokens at random.
	/// </summary>
	static string Input(Random random, Made made, bool spaced)
	{
		const string letters = "ab";
		const string marks   = "()<>,!";

		var tokens = new List<string>();

		if (random.Next(3) != 0)
		{
			made.Rules[0].Sample(random, tokens, made.Rules, 2 + random.Next(5));

			if (tokens.Count > 60)
				tokens.RemoveRange(60, tokens.Count - 60);

			if (tokens.Count > 0 && random.Next(3) == 0)
			{
				var at  = random.Next(tokens.Count);
				var one = (random.Next(3) == 0 ? letters[random.Next(letters.Length)] : marks[random.Next(marks.Length)]).ToString();

				switch (random.Next(3))
				{
					case 0:  tokens.RemoveAt(at);    break;
					case 1:  tokens.Insert(at, one); break;
					default: tokens[at] = one;       break;
				}
			}
		}
		else
		{
			for (var count = random.Next(14); count > 0; count--)
				tokens.Add((random.Next(3) == 0 ? letters[random.Next(letters.Length)] : marks[random.Next(marks.Length)]).ToString());
		}

		// Two names side by side are one name unless something stands between them.
		return string.Join(spaced ? " " : "", tokens);
	}

	/// <summary>
	/// Over grammars whose rules ask the context and change it: the reader that remembers under the version, and
	/// the one that remembers the units as well, answer what the reader that remembers nothing answers — whether,
	/// where and in what words — on both carriers and with the turns of a repetition called again where a way
	/// back is taken; and no answer read again disagrees with the reading.
	/// </summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void What_is_remembered_under_the_version_answers_as_the_reading_does(int seed)
	{
		var random   = new Random(seed * 104729);
		var compiled = 0;
		var asked    = 0;
		var again    = 0L;

		for (var tried = 0; compiled < 10 && tried < 400; tried++)
		{
			var made = Generate(random, hooks: true);

			if (Compiled(made.Grammar, Memo.None) is null)
				continue;

			compiled++;

			foreach (var (carrier, turns) in new[] { (CarrierKind.Immediate, false), (CarrierKind.Immediate, true), (CarrierKind.Deferred, false) })
			{
				var plain = Compiled(made.Grammar, Memo.None, carrier: carrier, turnsAgain: turns);

				// The tape refuses some of what the immediate carrier reads.
				if (plain is null)
					continue;

				var versioned = Compiled(made.Grammar, Memo.Versioned, carrier: carrier, turnsAgain: turns);
				var units     = turns ? null : Compiled(made.Grammar, Memo.Units, carrier: carrier);
				var checking  = turns ? null : Compiled(made.Grammar, Memo.Checked, carrier: carrier);
				var inputs    = new Random(seed * 7919 + compiled);

				Assert.NotNull(versioned);

				for (var round = 0; round < 60; round++)
				{
					var input  = Input(inputs, made, spaced: true);
					var answer = Read(plain, input);

					foreach (var (name, other) in new[] { ("under the version", versioned), ("with the units", units), ("read again", checking) })
					{
						if (other is null)
							continue;

						var read = Read(other, input);

						Assert.True(
							answer == read,
							$"seed {seed}, {carrier}{(turns ? ", turns called again" : "")}: {name} {read}, with nothing remembered {answer}\ninput: \"{input}\"\ngrammar:\n{made.Grammar}");
					}

					asked++;
				}

				if (checking is null)
					continue;

				var broken = Counted(checking, static name => name.StartsWith("MemoBroken", StringComparison.Ordinal));

				Assert.True(broken == 0, $"seed {seed}, {carrier}: {broken} answers remembered were not what the rule read\ngrammar:\n{made.Grammar}");

				again += Counted(checking, static name => name.StartsWith("MemoChecked", StringComparison.Ordinal));
			}
		}

		Assert.True(compiled >= 6 && asked > 0, $"seed {seed}: only {compiled} grammars compiled");
		Assert.True(again > 0, $"seed {seed}: the memo never answered, so nothing was compared");
	}

	/// <summary>
	/// The same reader held to the semantics, where a grammar has no hook: every name one character and no space
	/// between tokens, the grammar over tokens reads what the same rules read over characters.
	/// </summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	public void What_is_remembered_under_the_version_agrees_with_the_semantics(int seed)
	{
		var random   = new Random(seed * 15485863);
		var compiled = 0;

		for (var tried = 0; compiled < 12 && tried < 400; tried++)
		{
			var made      = Generate(random, hooks: false, letters: 2);
			var grammar   = made.Grammar;
			var versioned = Compiled(grammar, Memo.Versioned);

			if (versioned is null)
				continue;

			// The same rules over characters: a name is its one character, and nothing is a context.
			var characters = grammar
				.Substring(grammar.IndexOf("Start = ", StringComparison.Ordinal))
				.Replace("Lexical.Name", "Name", StringComparison.Ordinal)
				.Replace("Start = Touched & R0 & eof\nTouched = when @(context.Version >= 0)\n", "Start = R0 & eof\n", StringComparison.Ordinal)
				.Replace("parse Start\n", "Name = ['a'..'b']\nparse Start\n", StringComparison.Ordinal);

			RecognitionGraph graph;

			try
			{
				graph = GrammarNormalizer.Normalize(
					GrammarBinder.Bind(
						GramParser.Parse(GramLexer.Tokenize(characters, RoslynCSharpScanner.Instance)).File));
			}
			catch (Exception)
			{
				continue;
			}

			var start = graph.Rules.First(static rule => rule.Name == "Start");

			compiled++;

			for (var round = 0; round < 60; round++)
			{
				var input = Input(random, made, spaced: false);

				bool oracle;

				try
				{
					oracle = ReferenceInterpreter.Parses(graph, start, input, new ReferenceInterpreter.Setting(static (_, _, _) => -1, checks: false, budget: 200_000));
				}
				catch (Exception)
				{
					continue;
				}

				var read = Read(versioned, input).IsSuccess;

				Assert.True(read == oracle, $"seed {seed}: the reader says {read}, the semantics say {oracle}\ninput: \"{input}\"\ngrammar:\n{grammar}");
			}
		}

		Assert.True(compiled >= 6, $"seed {seed}: only {compiled} grammars compiled");
	}

	// ── Where a measuring rule ended ───────────────────────────────────────────

	/// <summary>
	/// A grammar whose string is one token that a rule reads the rest of, and that holds strings in its holes:
	/// the shape of an interpolated string. What closes a string, what its text is made of and what a hole may
	/// hold are drawn at random, and among them are readings that look past where they end and readings that
	/// read far before they fail — the ones an ending remembered for one window is not an ending for another.
	/// </summary>
	static string Nested(Random random)
	{
		string[] closes =
		[
			"'>'", "'>'", "'>' & ?!'>'", "'>' & ?!\"ab\"", "\">>\"", "'>' & ?=('+' | '}' | '>')", "'>' & ?!('a' & 'b' & 'c')",
			"'>' & ?=(\"+a\" | '}' | \">>\")", "'>' & (?='+' | ?='}' | eof)", "'>' & ?!eof", "{ '>' & ?!'>' }", "{ '>' & ?=('+' | '}') }",
			"Close",
		];
		string[] closers =
		[
			"'>' & ?!'>'", "'>' & ?=('+' | '}' | '>')", "'>' & ?!\"ab\"", "'>' & ?=(\"+a\" | '}')", "\">\" & ?!'+'", "'>' & (?='}' | eof)",
		];
		string[] plains =
		[
			"t: { [^ '<' | '>' | '{' | '}']+ } => @(t)",
			"t: [^ '<' | '>' | '{' | '}'] => @(t)",
			"t: { 'a' & 'b' & 'c' & ?!'}' } => @(t) | t: [^ '<' | '>' | '{' | '}'] => @(t)",
			"t: { \"ab\" & ?!'>' } => @(t) | t: [^ '<' | '>' | '{' | '}'] => @(t)",
			"t: { 'a' & ?=\"bc\" } => @(t) | t: [^ '<' | '>' | '{' | '}'] => @(t)",
		];
		string[] holes =
		[
			"[^ '<' | '>' | '{' | '}']",
			"[^ '<' | '>' | '{' | '}'] | '>' & ?='>'",
			"'a' & 'b' & ?!'}' | [^ '<' | '>' | '{' | '}']",
			"[^ '<' | '>' | '{' | '}' | 'c'] | 'c' & ?!\"}>\"",
		];

		var close = closes[random.Next(closes.Length)];
		var plain = plains[random.Next(plains.Length)];
		var hole  = holes[random.Next(holes.Length)];
		var braced = random.Next(4) == 0 ? "'{' & ?!'{' & h: Hole & '}' => @(h)" : "'{' & h: Hole & '}' => @(h)";
		var pieces = random.Next(2) == 0 ? $"{plain} | {braced}" : $"{braced} | {plain}";

		return
			"trivia = { ' '* }\n" +
			"namespace Lexical\n" +
			"{\n" +
			"\ttrivia = none\n" +
			"\tName = ['a'..'c']+\n" +
			"\tStr : @string = '<' & body: Body => @(body + parserInput.Length)\n" +
			$"\tBody : @string = parts: Piece* & {close} => @(string.Concat(parts))\n" +
			$"\tPiece : @string = {pieces}\n" +
			"\tHole : @string = HoleRun => @(parserInput.Substring(parserSpan.Start, parserSpan.Length))\n" +
			$"\tHoleRun = (Inner | {hole})*\n" +
			"\tInner = '<' & Body\n" +
			(close == "Close" ? $"\tClose = {closers[random.Next(closers.Length)]}\n" : "") +
			"}\n" +
			"Start = (Lexical.Str | Lexical.Name | '+' | '>' | '}')* & eof\n" +
			"positional parse Start\n";
	}

	/// <summary>A text of strings in holes of strings, with some of it damaged.</summary>
	static string Nest(Random random, int depth)
	{
		var text = new StringBuilder();

		void Plain()
		{
			for (var count = random.Next(4); count > 0; count--)
				text.Append("abc+ "[random.Next(4)]);
		}

		void Str(int level)
		{
			text.Append('<');
			Plain();

			for (var count = level <= 0 ? 0 : random.Next(3); count > 0; count--)
			{
				text.Append('{');
				Plain();
				Str(level - 1);
				Plain();
				text.Append('}');
				Plain();
			}

			text.Append(random.Next(5) == 0 ? ">>" : ">");
		}

		for (var count = 1 + random.Next(2); count > 0; count--)
		{
			Str(depth);
			text.Append(" +>}a"[random.Next(5)]);
		}

		var made = text.ToString();

		// One character taken out or put in, some of the time.
		if (random.Next(3) == 0 && made.Length > 2)
		{
			var at = random.Next(made.Length);

			made = random.Next(2) == 0 ? made.Remove(at, 1) : made.Insert(at, "<>{}ab"[random.Next(6)].ToString());
		}

		return made;
	}

	static Assembly? Measured(string grammar, bool remembered, bool checking)
	{
		// Counted where it remembers and does not check, so that a test can say an ending was found at all.
		var counts = remembered && !checking;
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName       = "Grammar",
			CSharpScanner   = RoslynCSharpScanner.Instance,
			Lexical         = true,
			CountRules      = counts,
			RememberExtents = remembered,
			CheckRemembered = checking,
		});

		return result.Diagnostics.Any(static one => one.Severity == GramSeverity.Error)
			? null
			: EmittedCode.Compile(result.Sources[0].Text, symbols: counts ? ["DOTGRAM_COUNTS"] : null);
	}

	/// <summary>A string that a rule reads the rest of, and whose holes hold strings.</summary>
	const string Holed =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tName = ['a'..'c']+\n" +
		"\tStr : @string = '<' & body: Body => @(body + parserInput.Length)\n" +
		"\tBody : @string = parts: Piece* & '>' => @(string.Concat(parts))\n" +
		"\tPiece : @string = '{' & h: Hole & '}' => @(h) | t: [^ '<' | '>' | '{' | '}'] => @(t)\n" +
		"\tHole : @string = HoleRun => @(parserInput.Substring(parserSpan.Start, parserSpan.Length))\n" +
		"\tHoleRun = (Inner | [^ '<' | '>' | '{' | '}'])*\n" +
		"\tInner = '<' & Body\n" +
		"}\n" +
		"Start = (Lexical.Str | Lexical.Name | '+')* & eof\n" +
		"positional parse Start\n";

	/// <summary>
	/// A string in the hole of a string in the hole of a string, and each hole read as a text of its own over
	/// the same source, as a host reads the holes of an interpolated string: every reading measures the strings
	/// inside it from their first character, so a nest of n is measured n times over. With the endings
	/// remembered the nest is measured once, and each hole after that costs what its own level does.
	/// </summary>
	[Fact]
	public void A_nest_of_tokens_read_hole_by_hole_is_measured_once()
	{
		long Steps(bool remembered, int depth)
		{
			var result = GramCompiler.Compile(Holed, new GramCompilerOptions
			{
				ClassName       = "Grammar",
				CSharpScanner   = RoslynCSharpScanner.Instance,
				Lexical         = true,
				CountRules      = true,
				RememberExtents = remembered,
			});

			var assembly = EmittedCode.Compile(result.Sources[0].Text, symbols: ["DOTGRAM_COUNTS"]);
			var input    = new string((string.Concat(Enumerable.Repeat("<a{", depth)) + "b" + string.Concat(Enumerable.Repeat("}c>", depth))).AsSpan());

			Reset(assembly, static name => name == "SteppedValue_DotGram");
			Assert.True(EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess);

			// The hole of every level: what stands between its braces.
			for (var level = 1; level <= depth; level++)
				Assert.True(EmittedCode.Positioned(assembly, "Grammar", "TryParseStart", input, level * 3, input.Length - level * 6).IsSuccess, $"the hole of level {level}");

			return Counted(assembly, static name => name == "SteppedValue_DotGram");
		}

		var few  = Steps(remembered: true, 40);
		var many = Steps(remembered: true, 80);
		var none = Steps(remembered: false, 80);

		Assert.True(many < few * 2.3, $"remembered: {few:N0} steps of the lexer's engine at 40 levels, {many:N0} at 80");
		Assert.True(none > many * 8, $"measured every time: {none:N0} steps at 80 levels against {many:N0}");
	}

	/// <summary>
	/// Only a token inside a token is measured again. Where the holes of a string hold braces in braces and no
	/// string — a rule still reads the rest of the token, and reads no token inside it — there is no ending to
	/// write down, and the parser is the one that remembers nothing, character for character.
	/// </summary>
	[Fact]
	public void A_grammar_with_no_token_inside_a_token_is_generated_as_it_was()
	{
		static string Generated(string grammar, bool remembered)
		{
			var result = GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName       = "Grammar",
				CSharpScanner   = RoslynCSharpScanner.Instance,
				Lexical         = true,
				RememberExtents = remembered,
			});

			Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

			return result.Sources[0].Text;
		}

		var flat = Holed.Replace("\tInner = '<' & Body\n", "\tInner = '{' & HoleRun & '}'\n", StringComparison.Ordinal);

		Assert.NotEqual(Holed, flat);
		Assert.NotEqual(Generated(Holed, remembered: false), Generated(Holed, remembered: true));
		Assert.Equal(Generated(flat, remembered: false), Generated(flat, remembered: true));
	}

	/// <summary>
	/// The whole text read, as words: the answer, or what the parser threw — a token whose rule looks past its
	/// own end is refused when it is read again for its value, with or without anything remembered.
	/// </summary>
	static string Whole(Assembly assembly, string input)
	{
		try
		{
			// A value is an object of its own in each assembly, so the answer is compared as its words.
			var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

			return $"{match.IsSuccess} {match.Error} at {match.Position}: {match.Value}";
		}
		catch (TargetInvocationException thrown)
		{
			return $"{thrown.InnerException!.GetType().Name}: {thrown.InnerException.Message}";
		}
	}

	/// <summary>A window of the text read, as words.</summary>
	static string Window(Assembly assembly, string input, int at, int length)
	{
		try
		{
			return EmittedCode.Positioned(assembly, "Grammar", "TryParseStart", input, at, length).ToString();
		}
		catch (TargetInvocationException thrown)
		{
			return $"{thrown.InnerException!.GetType().Name}: {thrown.InnerException.Message}";
		}
	}

	/// <summary>
	/// Every window of a text that begins where a string or a hole does, read over the same source one after
	/// another: the lexer that remembers where its measuring rules ended answers what the one that measures
	/// every time answers, and no ending found disagrees with the rule read again in the window it was found for.
	/// </summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	[InlineData(5)]
	[InlineData(6)]
	[InlineData(7)]
	[InlineData(8)]
	public void An_ending_remembered_answers_in_another_window_as_the_rule_does(int seed)
	{
		var random   = new Random(seed * 86028121);
		var compiled = 0;
		var found    = 0L;

		for (var tried = 0; compiled < 10 && tried < 200; tried++)
		{
			var grammar = Nested(random);
			var plain   = Measured(grammar, remembered: false, checking: false);

			if (plain is null)
				continue;

			var remembering = Measured(grammar, remembered: true, checking: false);
			var checking    = Measured(grammar, remembered: true, checking: true);

			Assert.NotNull(remembering);
			Assert.NotNull(checking);
			Assert.Contains("Extents", string.Join(" ", remembering.GetTypes().Select(static type => type.Name)), StringComparison.Ordinal);

			compiled++;

			for (var round = 0; round < 25; round++)
			{
				// One string for every reading of the round: what is remembered is remembered of the source.
				var input = new string(Nest(random, 1 + random.Next(4)).AsSpan());

				var whole  = Whole(plain, input);
				var stored = Whole(remembering, input);

				Assert.True(
					whole == stored,
					$"seed {seed}: the whole text is read {stored}, and {whole} where nothing is remembered\ninput: \"{input}\"\ngrammar:\n{grammar}");

				Whole(checking, input);

				for (var at = 0; at < input.Length; at++)
				{
					if (at > 0 && input[at - 1] != '{' && input[at] != '<')
						continue;

					foreach (var length in Enumerable.Range(0, input.Length - at + 1).OrderBy(_ => random.Next()).Take(12))
					{
						var expected = Window(plain, input, at, length);
						var actual   = Window(remembering, input, at, length);

						Assert.True(
							expected == actual,
							$"seed {seed}: the window at {at} of {length} is read {actual}, and {expected} where nothing is remembered\ninput: \"{input}\"\ngrammar:\n{grammar}");

						Window(checking, input, at, length);
					}
				}
			}

			var broken = Counted(checking, static name => name == "Broken");

			Assert.True(broken == 0, $"seed {seed}: {broken} endings remembered were not where the rule ended\ngrammar:\n{grammar}");

			found += Counted(remembering, static name => name == "ExtentsFound");
		}

		Assert.True(compiled >= 5, $"seed {seed}: only {compiled} grammars compiled");
		Assert.True(found > 0, $"seed {seed}: no ending was ever found remembered");
	}
}
