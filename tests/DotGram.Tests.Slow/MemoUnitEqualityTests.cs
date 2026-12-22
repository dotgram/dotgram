using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

using DotGram.Benchmarks;
using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Language;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The memo of units changes no answer (<c>Machine.MemoUnits.cs</c>): a parser compiled to remember
/// where its units failed reads every text to the same end, refuses it at the same place with the
/// same message and builds the same value as the parser that remembers nothing at all.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it can be wrong.</b> A unit answered from the store is not read, and its verdict has to
/// be a function of its key: the token it begins at, the token its rule began at where a guard
/// inside it reads what the rule handed it, the strength and the ceiling where its method is handed
/// them. The analysis that says which is the generator's own. This holds it to the parser with no
/// memo, compiled from the same grammar the same way.
/// </para>
/// <para>
/// <b>What is read.</b> The shipped SQL grammars over their corpora, as
/// <see cref="FailureMemoEqualityTests"/> reads them — whole, cut short, from a place and in a
/// window — on the tape and on the immediate carrier; the query language over the texts of its
/// tests; and small grammars written for the units' keys, over random tokens. Armed from the first
/// token, so that every failure is remembered, and once more armed by a budget of one entry a
/// token, so that a reading passes from not remembering to remembering part way.
/// </para>
/// </remarks>
public sealed class MemoUnitEqualityTests(ITestOutputHelper output)
{
	[Theory]
	[InlineData(SqlVariants.Sql92, false, 0, "off")]
	[InlineData(SqlVariants.Sql92, false, 0, "true")]
	[InlineData(SqlVariants.Sql92, false, 0, "split")]
	[InlineData(SqlVariants.Sql92, true, 0, "off")]
	[InlineData(SqlVariants.Sql92, true, 1, "off")]
	[InlineData(SqlVariants.Sql92, true, Machine.ProvisionalUnitBudget, "off")]
	[InlineData(SqlVariants.Standard, false, 0, "off")]
	[InlineData(SqlVariants.Standard, false, 0, "split")]
	[InlineData(SqlVariants.Standard, true, 0, "off")]
	[InlineData(SqlVariants.PostgreSql, false, 0, "off")]
	[InlineData(SqlVariants.PostgreSql, true, 0, "off")]
	public void A_SQL_parser_reads_its_corpus_the_same_with_its_units_remembered_and_with_nothing_remembered(string grammar, bool immediate, int budget, string follow)
	{
		Held(grammar, immediate, budget, follow);
	}

	/// <summary>T-SQL apart, which is four compilations of the largest grammar: on the tape and on the immediate carrier.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void The_TSql_parser_reads_its_corpus_the_same_with_its_units_remembered_and_with_nothing_remembered(bool immediate)
	{
		Held(SqlVariants.TransactSql, immediate, budget: 0, follow: "off");
	}

	/// <summary>
	/// The units armed beside what a rule read inside a look remembered apart: SQL:2023, whose looks reach its
	/// recursion, on the carrier it ships on, armed at once and by the provisional budget.
	/// </summary>
	[Theory]
	[InlineData(0)]
	[InlineData(Machine.ProvisionalUnitBudget)]
	public void A_SQL_parser_reads_its_corpus_the_same_with_its_units_and_what_it_read_while_looking_remembered(int budget)
	{
		Held(SqlVariants.Standard, immediate: true, budget, follow: "off", looking: true);
	}

	/// <param name="follow">The positional follow the parsers are compiled under, as <see cref="FailureMemoEqualityTests"/> has it: <c>off</c>, <c>true</c> or <c>split</c>.</param>
	/// <param name="looking">Whether the parser with the units also remembers what its rules read inside a look apart (GramCompilerOptions.MemoiseWhileLooking).</param>
	void Held(string grammar, bool immediate, int budget, string follow, bool looking = false)
	{
		var with    = SqlVariants.Parser(grammar, follow, memo: true, counts: false, immediate, units: budget, looking: looking);
		var without = SqlVariants.Parser(grammar, follow, memo: false, counts: false, immediate);
		var plan    = Planned(grammar, FailureMemoEqualityTests.Publications(with), new Random(grammar.Length * 7919 + (immediate ? 1 : 0) + budget + follow.Length));

		var (count, wrong) = FailureMemoEqualityTests.Read(with, without, plan);

		Said($"{grammar}, {(immediate ? "immediate" : "deferred")}, budget {budget}, positional follow {follow}{(looking ? ", while looking" : "")}: {count:N0} answers compared, {wrong.Count} different.");

		Assert.True(count >= 20_000, $"{grammar}: only {count} answers were compared.");
		Assert.True(wrong.Count == 0, $"{grammar}: of {count} answers, these differ:\n" + string.Join("\n", wrong.Take(20)));
	}

	/// <summary>
	/// What a SQL parser is asked: T-SQL every statement of its corpus, every sixteenth through every publication;
	/// the others every text of their own tests and every fourth corpus statement, three publications a text; and
	/// the nests of brackets the memo is for.
	/// </summary>
	internal static List<FailureMemoEqualityTests.Ask> Planned(string grammar, IReadOnlyList<string> all, Random random)
	{
		var plan = new List<FailureMemoEqualityTests.Ask>();
		var tsql = grammar == SqlVariants.TransactSql;

		if (tsql)
		{
			var index = 0;

			foreach (var statement in FailureMemoEqualityTests.Statements())
			{
				plan.Add(FailureMemoEqualityTests.Ask.Draw(SqlVariants.Entry(grammar, "TryParseStatement"), statement, random));

				if (index++ % 16 == 0)
					foreach (var name in all)
						plan.Add(FailureMemoEqualityTests.Ask.Draw(name, statement, random));
			}
		}
		else
		{
			var prefix = grammar switch
			{
				SqlVariants.Sql92      => "Sql92",
				SqlVariants.PostgreSql => "PostgreSql",
				_                      => "SqlStandard",
			};

			foreach (var text in FailureMemoEqualityTests.Harvested(prefix).Concat(FailureMemoEqualityTests.Statements().Where(static (_, i) => i % 4 == 0)))
				for (var i = 0; i < 3; i++)
					plan.Add(FailureMemoEqualityTests.Ask.Draw(all[random.Next(all.Count)], text, random));
		}

		foreach (var (name, text) in FailureMemoEqualityTests.Nests(tsql))
		{
			if (tsql)
				plan.Add(FailureMemoEqualityTests.Ask.Draw(SqlVariants.Entry(grammar, name), text, random));
			else
				foreach (var one in all)
					plan.Add(FailureMemoEqualityTests.Ask.Draw(one, text, random));
		}

		return plan;
	}

	/// <summary>The query language, its package compiled whole with the units and without: every text of its tests, whole and cut short.</summary>
	[Fact]
	public void The_query_language_reads_its_tests_the_same_with_its_units_remembered()
	{
		var with    = Loaded(MemoUnitGrammars.Generate(MemoUnitGrammars.Query, units: 0)).GetType("DotGram.QueryLanguage.QlGrammar")!;
		var without = Loaded(MemoUnitGrammars.Generate(MemoUnitGrammars.Query, units: null)).GetType("DotGram.QueryLanguage.QlGrammar")!;
		var all     = FailureMemoEqualityTests.Publications(with);
		var random  = new Random(170);
		var count   = 0;
		var wrong   = new List<string>();

		Assert.NotEmpty(all);

		foreach (var text in Literals(Path.Combine(SourceRoot.Directory, "tests", "DotGram.QueryLanguage.Tests")))
			foreach (var name in all)
				foreach (var asked in new[] { text, text.Substring(0, random.Next(text.Length + 1)), Shuffled(text, random) })
				{
					var one   = Answered(with, name, asked);
					var other = Answered(without, name, asked);

					count++;

					if (one != other)
						wrong.Add($"{name} of '{asked}':\n  with    {one}\n  without {other}");
				}

		Said($"QL: {count:N0} answers compared, {wrong.Count} different.");

		Assert.True(count >= 3_000, $"QL: only {count} answers were compared.");
		Assert.True(wrong.Count == 0, $"QL: of {count} answers, these differ:\n" + string.Join("\n", wrong.Take(20)));
	}

	/// <summary>A line of the run, and of the file MEMO_UNIT_TABLES names a directory for: what was compared, for a report.</summary>
	void Said(string line)
	{
		output.WriteLine(line);

		if (Environment.GetEnvironmentVariable("MEMO_UNIT_TABLES") is { Length: > 0 } directory)
		{
			Directory.CreateDirectory(directory);

			lock (_compiled)
				File.AppendAllText(Path.Combine(directory, "differential.txt"), line + "\n");
		}
	}

	/// <summary>A split grammar: the units are a reader's over tokens.</summary>
	const string Lexical =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tName = ['a'..'c']+\n" +
		"}\n";

	/// <summary>
	/// Rules, alternatives, an option and a turn that refuse after a nest of the recursion has been
	/// read: two readings of a bracket told apart by the sign after it, a list whose items end in a
	/// comma, and a tail that is there or not.
	/// </summary>
	const string Plain =
		Lexical +
		"Start : @string = a: A & eof => @(a)\n" +
		"A : @string = b: B => @(b) | c: C => @(c) | l: L => @(l) | n: Lexical.Name => @(n)\n" +
		"B : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
		"C : @string = '(' & a: A & ')' & '-' & t: T? => @(\"-\" + a + t)\n" +
		"T : @string = '!' & a: A & '!' => @(\"!\" + a)\n" +
		"L : @string = '[' & items: I* & last: A & ']' => @(\"[\" + string.Join(\",\", items) + \";\" + last + \"]\")\n" +
		"I : @string = a: A & ',' => @(a)\n" +
		"parse Start\n";

	/// <summary>
	/// Alternatives whose guard reads what their rule captured before them: the unit's verdict at
	/// a token is the rule's start's as well, and a guard false of some values tells a key that
	/// leaves the start out.
	/// </summary>
	const string Guarded =
		Lexical +
		"Start : @string = a: A & eof => @(a)\n" +
		"A : @string = p: P => @(p) | q: Q => @(q) | n: Lexical.Name => @(n)\n" +
		"P : @string = n: Lexical.Name & '(' & (x: A & when @(x != n) & ')' & '+' | y: A & when @(y.Length <= n.Length + 2) & ')' & '-') => @(n + \"<\" + (x ?? y) + \">\")\n" +
		"Q : @string = '(' & a: A & ')' & ('=' & b: A & when @(a.Length != b.Length) & '!')? => @(\"(\" + a + (b is null ? \"\" : \"=\" + b) + \")\")\n" +
		"parse Start\n";

	/// <summary>
	/// A rule written with binding powers, one of whose operators reads an operand between two
	/// of its own tokens and refuses after it: the strength the rule was entered at and the
	/// ceiling the turn before left decide what a turn may take.
	/// </summary>
	const string Climbing =
		Lexical +
		"Start : @string = a: A & eof => @(a)\n" +
		"A : @string = left: A & '+' & right: A << 1 => @(\"(\" + left + \"+\" + right + \")\")" +
		" | left: A & '=' & mid: A & '.' & right: A << 2 => @(\"(\" + left + \"=\" + mid + \".\" + right + \")\")" +
		" | left: A & '*' & right: A >> 3 => @(\"(\" + left + \"*\" + right + \")\")" +
		" | b: B => @(b) | c: C => @(c) | n: Lexical.Name => @(n)\n" +
		"B : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
		"C : @string = '(' & a: A & ')' & '-' => @(\"-\" + a)\n" +
		"parse Start\n";

	/// <summary>
	/// The same nest behind looks: a unit that failed outside a look answers inside one, and one
	/// read inside a look is not remembered here, so the reading after the look records what it
	/// refused.
	/// </summary>
	const string Looked =
		Lexical +
		"Start : @string = ?=(A & '!') & a: A & '!' => @(a + \"!\") | ?!(A & '.') & a: A & eof => @(a) | a: A & '.' & b: A & eof => @(a + \".\" + b)\n" +
		"A : @string = b: B => @(b) | c: C => @(c) | n: Lexical.Name => @(n)\n" +
		"B : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
		"C : @string = '(' & a: A & ')' & '-' & t: T? => @(\"-\" + a + t)\n" +
		"T : @string = '!' & a: A & '!' => @(\"!\" + a)\n" +
		"parse Start\n";

	/// <summary>Every grammar, carrier and way of arming; the grammar with looks once more where what a rule read inside a look is remembered apart.</summary>
	public static TheoryData<string, string, bool, bool> Shapes()
	{
		var shapes = new TheoryData<string, string, bool, bool>();

		foreach (var name in new[] { nameof(Plain), nameof(Guarded), nameof(Climbing), nameof(Looked) })
			foreach (var carrier in new[] { "deferred", "immediate", "immediate, may throw" })
				foreach (var armed in new[] { true, false })
				{
					shapes.Add(name, carrier, armed, false);

					if (name == nameof(Looked))
						shapes.Add(name, carrier, armed, true);
				}

		return shapes;
	}

	/// <summary>
	/// Random tokens, and nests of the grammar's own brackets with a token or two changed: fifty
	/// thousand texts a grammar, a carrier and a way of arming.
	/// </summary>
	[Theory]
	[MemberData(nameof(Shapes))]
	public void A_grammar_written_for_the_keys_reads_random_tokens_the_same(string name, string carrier, bool armed, bool looking)
	{
		var grammar = name switch
		{
			nameof(Plain)    => Plain,
			nameof(Guarded)  => Guarded,
			nameof(Climbing) => Climbing,
			_                => Looked,
		};

		var with    = Compiled(grammar, carrier, armed ? 0 : 1, looking);
		var without = Compiled(grammar, carrier, null, looking: false);
		var random  = new Random(name.Length * 31 + carrier.Length + (armed ? 1 : 0));

		string[] tokens = ["(", ")", "+", "-", "a", "b", "aa", "!", "=", "[", "]", ",", "*", "."];

		var count = 0;
		var wrong = new List<string>();

		for (var i = 0; i < 50_000; i++)
		{
			var text = i % 2 == 0
				? string.Join(" ", Enumerable.Range(0, random.Next(15)).Select(_ => tokens[random.Next(tokens.Length)]))
				: Changed(Nest(name, random, random.Next(1, 7)), tokens, random);

			var one   = Answered(with, "TryParseStart", text);
			var other = Answered(without, "TryParseStart", text);

			count++;

			if (one != other && wrong.Count < 20)
				wrong.Add($"'{text}':\n  with    {one}\n  without {other}");
		}

		Said($"{name}, {carrier}, {(armed ? "armed at once" : "armed by a budget of 1")}{(looking ? ", while looking" : "")}: {count:N0} answers compared, {wrong.Count} different.");

		Assert.True(wrong.Count == 0, $"{name}, {carrier}{(looking ? ", while looking" : "")}: of {count} answers, these differ:\n" + string.Join("\n", wrong));
	}

	/// <summary>The grammars written for the keys have the units they were written for, keyed as they were meant to be, and their bits are written.</summary>
	[Fact]
	public void The_grammars_written_for_the_keys_have_those_units()
	{
		var plain    = Units(Plain);
		var guarded  = Units(Guarded);
		var climbing = Units(Climbing);
		var looked   = Units(Looked);

		output.WriteLine(string.Join("\n", plain.Concat(guarded).Concat(climbing).Concat(looked)));

		Assert.Contains(plain, static unit => unit.Contains("| Rule | B | plain |", StringComparison.Ordinal) && unit.Contains("| method |", StringComparison.Ordinal));
		Assert.Contains(plain, static unit => unit.Contains("| Option |", StringComparison.Ordinal) || unit.Contains("| Rule | T |", StringComparison.Ordinal));
		Assert.Contains(guarded, static unit => unit.Contains("| with start |", StringComparison.Ordinal) && unit.Contains("| n |", StringComparison.Ordinal) && unit.Contains("| method |", StringComparison.Ordinal));
		Assert.Contains(guarded, static unit => unit.Contains("| with start |", StringComparison.Ordinal) && unit.Contains("| a |", StringComparison.Ordinal));
		Assert.Contains(climbing, static unit => unit.Contains("| strength |", StringComparison.Ordinal));
		Assert.Contains(climbing, static unit => unit.Contains("| A #", StringComparison.Ordinal) && unit.Contains("| method |", StringComparison.Ordinal));
		Assert.Contains(looked, static unit => unit.Contains("| method |", StringComparison.Ordinal));
	}

	/// <summary>With no units asked for, a parser is written as it was: the option off changes no character.</summary>
	[Theory]
	[InlineData(nameof(Plain))]
	[InlineData(nameof(Guarded))]
	[InlineData(nameof(Climbing))]
	[InlineData(nameof(Looked))]
	public void Asked_for_nothing_the_parser_says_nothing_of_units(string name)
	{
		var grammar = name switch
		{
			nameof(Plain)    => Plain,
			nameof(Guarded)  => Guarded,
			nameof(Climbing) => Climbing,
			_                => Looked,
		};

		var off = Source(grammar, "immediate", null, memo: true);

		Assert.DoesNotContain("Unit", off, StringComparison.Ordinal);
		Assert.Contains("ways.UnitFailed(", Source(grammar, "immediate", 0, memo: true), StringComparison.Ordinal);
	}

	/// <summary>
	/// A trace build says what it entered and left, and a unit answered from the store is a frame it never opened: so
	/// a trace build is written with no unit at all, the same text whether units were asked for or not.
	/// </summary>
	[Theory]
	[InlineData(nameof(Plain))]
	[InlineData(nameof(Guarded))]
	[InlineData(nameof(Climbing))]
	[InlineData(nameof(Looked))]
	public void A_trace_build_is_written_the_same_with_units_asked_for(string name)
	{
		var grammar = name switch
		{
			nameof(Plain)    => Plain,
			nameof(Guarded)  => Guarded,
			nameof(Climbing) => Climbing,
			_                => Looked,
		};

		foreach (var carrier in new[] { "deferred", "immediate" })
		{
			var traced = Compile(grammar, carrier, units: null, memo: true, reported: false, traced: true).Sources[0].Text;

			Assert.Contains("failure.Trace?.Enter(", traced, StringComparison.Ordinal);
			Assert.Equal(traced, Compile(grammar, carrier, units: 0, memo: true, reported: false, traced: true).Sources[0].Text);
			Assert.Equal(traced, Compile(grammar, carrier, units: Machine.ProvisionalUnitBudget, memo: true, reported: false, traced: true).Sources[0].Text);
		}
	}

	/// <summary>A nest of the grammar's brackets, closed, with the signs and tails drawn at random.</summary>
	static string Nest(string name, Random random, int depth)
	{
		if (depth == 0)
			return random.Next(3) switch { 0 => "a", 1 => "b", _ => "aa" };

		var inner = Nest(name, random, depth - 1);

		switch (name)
		{
			case nameof(Guarded):
				return random.Next(3) switch
				{
					0 => $"a ( {inner} ) {(random.Next(2) == 0 ? "+" : "-")}",
					1 => $"( {inner} ) = {Nest(name, random, random.Next(depth))} !",
					_ => $"( {inner} )",
				};

			case nameof(Climbing):
				return random.Next(5) switch
				{
					0 => $"( {inner} ) +",
					1 => $"( {inner} ) -",
					2 => $"{inner} + {Nest(name, random, random.Next(depth))}",
					3 => $"{inner} * {Nest(name, random, random.Next(depth))}",
					_ => $"{inner} = {Nest(name, random, random.Next(depth))} . {Nest(name, random, random.Next(depth))}",
				};

			default:
				return random.Next(5) switch
				{
					0 => $"( {inner} ) +",
					1 => $"( {inner} ) -",
					2 => $"( {inner} ) - ! {Nest(name, random, random.Next(depth))} !",
					3 => $"[ {inner} , {Nest(name, random, random.Next(depth))} ]",
					_ => name == nameof(Looked) ? $"( {inner} ) - {(random.Next(2) == 0 ? "!" : ". a")}" : $"[ {inner} ]",
				};
		}
	}

	/// <summary>A text with up to two of its tokens changed, dropped or doubled, or cut short.</summary>
	internal static string Changed(string text, string[] tokens, Random random)
	{
		var words = text.Split(' ').ToList();

		for (var changes = random.Next(3); changes > 0 && words.Count > 0; changes--)
		{
			var at = random.Next(words.Count);

			switch (random.Next(4))
			{
				case 0: words[at] = tokens[random.Next(tokens.Length)]; break;
				case 1: words.RemoveAt(at); break;
				case 2: words.Insert(at, tokens[random.Next(tokens.Length)]); break;
				default: words.RemoveRange(at, words.Count - at); break;
			}
		}

		return string.Join(" ", words);
	}

	/// <summary>A text with two of its words exchanged.</summary>
	static string Shuffled(string text, Random random)
	{
		var words = text.Split(' ');

		if (words.Length < 2)
			return text;

		var one   = random.Next(words.Length);
		var other = random.Next(words.Length);

		(words[one], words[other]) = (words[other], words[one]);

		return string.Join(" ", words);
	}

	/// <summary>What one publication answers of a text, written out: the outcome, where, the message, the value.</summary>
	internal static string Answered(Type parser, string name, string text)
	{
		var method = parser.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, binder: null, [typeof(string)], modifiers: null)!;

		object match;

		try
		{
			match = method.Invoke(null, [text])!;
		}
		catch (TargetInvocationException thrown)
		{
			return "threw " + thrown.InnerException?.GetType().Name + ": " + thrown.InnerException?.Message;
		}

		var kind = match.GetType();

		return
			$"{kind.GetProperty("Outcome")!.GetValue(match)} at {kind.GetProperty("Position")!.GetValue(match)}" +
			$"+{kind.GetProperty("Length")!.GetValue(match)}: {kind.GetProperty("Error")!.GetValue(match)} | " +
			((bool)kind.GetProperty("IsSuccess")!.GetValue(match)! ? PositionalSplitWebTests.Dump(kind.GetProperty("Value")!.GetValue(match)) : "");
	}

	static readonly ConcurrentDictionary<(string Grammar, string Carrier, int? Units, bool Looking), Lazy<Type>> _compiled = new();

	/// <summary>A small grammar compiled one way: with no units and no memo at all, or with both memos and the units under a budget.</summary>
	/// <param name="looking">Whether what a rule read inside a look is remembered apart as well (GramCompilerOptions.MemoiseWhileLooking).</param>
	static Type Compiled(string grammar, string carrier, int? units, bool looking = false)
	{
		return _compiled.GetOrAdd(
			(grammar, carrier, units, looking),
			static key => new Lazy<Type>(() => EmittedCode.Compile(Source(key.Grammar, key.Carrier, key.Units, memo: key.Units is not null, key.Looking), "Grammar").GetType("Grammar")!)).Value;
	}

	static string Source(string grammar, string carrier, int? units, bool memo, bool looking = false)
	{
		var result = Compile(grammar, carrier, units, memo, reported: false, looking: looking);

		return result.Sources[0].Text;
	}

	internal static GramCompilation Compile(string grammar, string carrier, int? units, bool memo, bool reported, bool counts = false, bool traced = false, bool looking = false)
	{
		var host = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
			"Host",
			[Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("public partial class Grammar { }")],
			EmittedCode.References);

		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName             = "Grammar",
			CSharpScanner         = RoslynCSharpScanner.Instance,
			SymbolResolver        = new RoslynSymbolResolver(host, "Grammar"),
			Lexical               = true,
			Carrier               = carrier == "deferred" ? CarrierKind.Deferred : CarrierKind.Immediate,
			ConstructionsMayThrow = carrier.EndsWith("may throw", StringComparison.Ordinal),
			MemoiseFailures       = memo,
			MemoiseSuccesses      = memo,
			MemoUnitBudget        = units,
			MemoiseWhileLooking   = looking,
			Trace                 = traced,
			CountRules            = counts,
			ReportCarriers        = reported,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return result;
	}

	/// <summary>The units of a small grammar, as the report says them.</summary>
	static List<string> Units(string grammar)
	{
		return [.. Compile(grammar, "immediate", 0, memo: true, reported: true).Carriers!.Where(static line => line.StartsWith("unit ", StringComparison.Ordinal))];
	}

	/// <summary>A package compiled with what a generator made of its grammar, and loaded.</summary>
	internal static Assembly Loaded(MemoUnitGrammars.Generated generated)
	{
		using var stream = new MemoryStream();

		var result = generated.Output.Emit(stream);

		Assert.True(
			result.Success,
			"The package did not compile:\n" + string.Join("\n", result.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error).Take(20)));

		return Assembly.Load(stream.ToArray());
	}

	/// <summary>The string literals of a directory of tests, those of a line or more of text.</summary>
	internal static List<string> Literals(string directory)
	{
		var found = new SortedSet<string>(StringComparer.Ordinal);

		foreach (var file in Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories).OrderBy(static one => one, StringComparer.Ordinal))
			foreach (Match literal in Regex.Matches(File.ReadAllText(file), "\"((?:[^\"\\\\\\n]|\\\\.)*)\""))
			{
				try
				{
					found.Add(Regex.Unescape(literal.Groups[1].Value));
				}
				catch (ArgumentException)
				{
					found.Add(literal.Groups[1].Value);
				}
			}

		return [.. found.Where(static one => one.Length > 0)];
	}
}
