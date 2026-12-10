using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A call of a climbing rule read committed, as <c>{ }</c> reads it, where nothing after the call can
/// begin a turn of the rule's loop: every input is answered as without the braces and as the
/// reference interpreter answers it, and a long chain refused after its last term is read in rule
/// entries linear in its length.
/// </summary>
/// <remarks>
/// <para>
/// The shape is the calculator published bare, <c>e: Expr &amp; ';'</c>: before, a chain of n operators
/// refused at a <c>)</c> was read again from its start once for every operator, and rule entries grew
/// with n².
/// </para>
/// <para>
/// The braces change nothing only because the loop around an operand never takes what the operand
/// gave back: the ceiling forbids it. Without ceilings the same text is read in other groupings that
/// end where the first did, and a guard after the call may accept one of them that the braces never
/// offer it. The test that turns the ceilings off and finds the parsers then disagree holds the pass
/// to that premise.
/// </para>
/// </remarks>
public sealed class ClimbCommitTests
{
	/// <param name="Committed">Whether the pass is expected to brace a call: the parsers with and without it differ in text.</param>
	/// <param name="Chains">Chains for the ladder: a term with its operator, repeated, then what ends it and is refused.</param>
	/// <param name="Positional">Whether <c>Start</c> is published <c>positional</c>, and read from a place as well as whole.</param>
	/// <param name="Publish">The publication, where it is not <c>parse Start</c>.</param>
	/// <param name="Reference">Whether the reference interpreter can read the grammar: not one that calls <c>Std</c>.</param>
	/// <param name="Bare">Whether the grammar is linear without the pass too (its calls braced by hand): the ladder is held linear both ways.</param>
	sealed record Row(
		string Name, string Grammar, string[] Pieces, bool Committed, (string Turn, string Last)[] Chains, bool Positional = false,
		string? Publish = null, bool Reference = true, bool Bare = false)
	{
		/// <summary>The grammar with its publication.</summary>
		public string Published => Grammar + "\n" + (Publish ?? (Positional ? "positional parse Start" : "parse Start")) + "\n";
	}

	/// <summary>
	/// A prefix that reads its operand below the strongest operand, <c>'-' &amp; o: Expr &gt;&gt; 1</c> under the 4 of
	/// <c>*</c>: inside <c>1*-…</c> the prefix takes <c>+1</c>, gives it back, and the loop that read <c>*</c> takes it —
	/// the same text grouped <c>(1*-1)+1</c>, ending where <c>1*-(1+1)</c> did.
	/// </summary>
	const string WeakPrefix = """
		Expr : @int = l: Expr & '+' & r: Expr << 2 => @(l + r)
		            | l: Expr & '*' & r: Expr << 3 => @(l * r)
		            | '-' & o: Expr >> 1 => @(-o)
		            | d: ['0'..'9'] => @(int.Parse(d))

		""";

	const string Calculator = """
		trivia = { ' '* }

		Value : @int = d: { ['0'..'9']+ } => @(int.Parse(d))

		Expr : @int = left: Expr & '+' & right: Expr  << 1 => @(left + right)
		            | left: Expr & '-' & right: Expr  << 1 => @(left - right)
		            | left: Expr & '*' & right: Expr  << 2 => @(left * right)
		            | left: Expr & '/' & right: Expr  << 2 => @(right == 0 ? 0 : left / right)
		            | left: Expr & '^' & right: Expr  >> 3 => @(left * right + 1)
		            | '-' & operand: Expr             >> 3 => @(-operand)
		            | '(' & inner: Expr & ')'              => @(inner)
		            | value: Value                         => @(value)

		""";

	/// <summary>
	/// The calculator of Nitra's sample, one rule with binding powers published itself: no call of it to brace.
	/// </summary>
	const string Itself = """
		trivia = ' '*

		Start : @long = l: Start & '+' & r: Start  << 1 => @(l + r + 1)
		              | l: Start & '-' & r: Start  << 1 => @(l + r + 1)
		              | l: Start & '*' & r: Start  << 2 => @(l + r + 1)
		              | l: Start & '/' & r: Start  << 2 => @(l + r + 1)
		              | l: Start & '%' & r: Start  << 2 => @(l + r + 1)
		              | l: Start & '^' & r: Start  >> 3 => @(l + r + 1)
		              | '-' & one: Start           >> 4 => @(one + 1)
		              | '(' & inner: Start & ')'        => @(inner + 1)
		              | t: ['0'..'9']+                  => @(t.Length > 0 ? 1L : 0L)

		""";

	static readonly Row[] Rows =
	[
		new("the calculator published bare", Calculator + """
			Start : @int = e: Expr & ';' => @(e)
			""", ["1", "23", "+", "-", "*", "/", "^", "(", ")", ";", " "], true,
			[("1^", "1)"), ("1+", "1)"), ("1 * ", "1)"), ("-1^", "1)")]),

		new("two strengths, no trivia", """
			Expr  = Expr & '+' & Expr << 1 | Expr & '*' & Expr << 2 | ['0'..'9']
			Start = Expr & ';'
			""", ["1", "+", "*", ";", ")"], true,
			[("1+", "1)"), ("1*", "1)"), ("1+1*", "1)")]),

		new("one operator to the right", """
			Expr  = Expr & '^' & Expr >> 1 | ['0'..'9']
			Start = Expr & ';'
			""", ["1", "^", ";", ")"], true,
			[("1^", "1)")]),

		new("keywords", """
			wordboundary = ['a'..'z' | 'A'..'Z']
			trivia = { ' '* }

			Expr  = Expr & "OR" & Expr << 1 | Expr & "AND" & Expr << 2 | "NOT" & Expr >> 3
			      | '(' & Expr & ')' | ['a'..'z']
			Start = Expr & ';'
			""", ["a", "b", " OR ", " AND ", "NOT ", "(", ")", ";", " "], true,
			[("a OR ", "a)"), ("a AND ", "a)"), ("NOT a AND ", "a)")]),

		new("a climb read inside another", """
			Cmp   = Cmp & '<' & Cmp << 1 | Sum
			Sum   = Sum & '+' & Sum << 1 | Sum & '*' & Sum << 2 | ['0'..'9'] | '(' & Cmp & ')'
			Start = Cmp & ';'
			""", ["1", "+", "*", "<", "(", ")", ";"], true,
			[("1<", "1)"), ("1+", "1)"), ("1*1<", "1)")]),

		new("a guard after the call reads its value", Calculator + """
			Start : @int = e: Expr & when @(e == 13) & ';' => @(e)
			""", ["2", "3", "6", "*", "^", "+", "(", ")", ";", "2*3^2"], true,
			[("2*", "3)")]),

		new("a prefix weaker than an operand, with a guard after the call", WeakPrefix + """
			Start : @int = e: Expr & when @(e == 0) & ';' => @(e)
			""", ["1", "2", "+", "*", "-", ";", ")", "1*-1+1;", "2*-1+2;"], false, []),

		new("a prefix weaker than an operand, nothing reading the value", WeakPrefix + """
			Start : @int = e: Expr & ';' & ';' => @(e)
			""", ["1", "2", "+", "*", "-", ";", ")", "1*-1+1;"], false, []),

		new("a prefix at the highest power, with a guard after the call", WeakPrefix.Replace("'-' & o: Expr >> 1", "'-' & o: Expr >> 4") + """
			Start : @int = e: Expr & when @(e == 0) & ';' => @(e)
			""", ["1", "2", "+", "*", "-", ";", ")", "1*-1+1;", "2*-1+2;"], true,
			[("1+", "1)"), ("-1*", "1)")]),

		new("a rule that says what it expected", Calculator.Replace("Expr : @int =", "Expr : @int on fail \"Expected an expression.\" =") + """
			Start : @int = e: Expr & ';' => @(e)
			""", ["1", "+", "*", "^", "(", ")", ";", " "], true,
			[("1^", "1)")]),

		new("published positional", Calculator + """
			Start : @int = e: Expr & ';' => @(e)
			""", ["1", "+", "*", "^", "(", ")", ";", " "], true,
			[("1+", "1)")], Positional: true),

		new("a climb published itself", Itself, ["1", "23", " ", "+", "-", "*", "/", "%", "^", "(", ")"], true,
			[("1 + ", "1 +"), ("1+", "1+"), ("(1 + 2) * 3 - 4 / 5 ^ 2 + ", "6 +"), ("(1 + 2) * 3 - 4 / 5 ^ 2 + ", "6 )"), ("1 * ", "(")]),

		new("a climb published itself, positional", Itself, ["1", "23", " ", "+", "-", "*", "(", ")"], true,
			[("1 + ", "1 +")], Positional: true),

		// The shipped example's grammar, its power written as a product: Std's rules, a substitution, braces. Its
		// calls are braced already and it is linear without the pass; the pass seals it, which takes its ways.
		new("the shipped calculator", """
			trivia = Std.Spacing?

			Value : @int = d: Std.Digits => @(int.Parse(d))

			Expr : Value = left: Expr & '+' & right: Expr  << 1 => @(left + right)
			             | left: Expr & '-' & right: Expr  << 1 => @(left - right)
			             | left: Expr & '*' & right: Expr  << 2 => @(left * right)
			             | left: Expr & '/' & right: Expr  << 2 => @(right == 0 ? 0 : left / right)
			             | left: Expr & '^' & right: Expr  >> 3 => @(left * right)
			             | '-' & operand: Expr             >> 3 => @(-operand)
			             | '(' & inner: Expr & ')'              => @(inner)
			             | value: Value                         => @(value)

			Whole : Value = { e: Expr } => @(e)

			IntNumber : @int = d: Std.Digits => @(int.Parse(d))
			""", ["1", "23", " ", "+", "-", "*", "/", "^", "(", ")"], true,
			[("1 + ", "1 +")], Publish: "parse Whole with (Value = IntNumber) as ParseStart", Reference: false, Bare: true),

		new("what follows begins with an operator", Calculator + """
			Start : @int = e: Expr & ('+' & '!')? & ';' => @(e)
			""", ["1", "+", "*", "!", ";", ")"], false, []),

		new("operators of two strengths begin alike", """
			Expr  = Expr & '-' & Expr << 1 | Expr & "->" & Expr << 2 | ['0'..'9']
			Start = Expr & ';'
			""", ["1", "-", "->", ">", ";", ")"], false,
			[("1-", "1)"), ("1->", "1)")]),

		new("a guard in a tail", """
			Expr  : @int = l: Expr & '+' & r: Expr & when @(r < 5) << 1 => @(l + r) | d: ['0'..'9'] => @(int.Parse(d))
			Start : @int = e: Expr & ';' => @(e)
			""", ["1", "7", "+", ";", ")"], false, []),
	];

	public static TheoryData<string> Names => new(Rows.Select(static row => row.Name));

	public static TheoryData<string> Braced => new(Rows.Where(static row => row.Committed && row.Chains.Length > 0).Select(static row => row.Name));

	public static TheoryData<string> Unreached => new(Rows.Where(static row => !row.Committed && row.Chains.Length > 0).Select(static row => row.Name));

	/// <summary>
	/// Every input answered with the braces as without them — whether, how far, the value and the
	/// message — by methods and by the engine, and accepted or refused as the reference interpreter
	/// says; and the braces put in exactly where the row says they are.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void Every_input_is_answered_as_without_the_braces_and_as_the_reference_answers_it(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Published;

		// The reference interpreter has no guards and no Std: such a row is held to the parser without the braces only.
		var held    = row.Reference && !row.Grammar.Contains("when", StringComparison.Ordinal) ? Normalized(grammar) : null;
		var differ  = Differences(
			row, grammar, ceilings: true,
			reference: held is null ? null : (held, held.Rules.First(static rule => rule.Name == "Start")));

		Assert.True(differ.Count == 0, string.Join("\n", differ));

		// The reader is where the braces or the seal show; the engine resumes its ways rather than reading the
		// call again, and a rule sealed for the reader leaves the engine's text as it was.
		var braced = Source(grammar, direct: true, counts: false, commit: true) != Source(grammar, direct: true, counts: false, commit: false);

		Assert.True(braced == row.Committed, $"{name}: braced or sealed {braced}, expected {row.Committed}");
	}

	/// <summary>
	/// With the ceilings turned off the parser reads the same text in other groupings that end where the
	/// first did, and the guard after the call accepts one the braces never offer it: the parsers with and
	/// without the braces disagree, so the differential above sees a pass whose premise is broken.
	/// </summary>
	[Fact]
	public void Without_ceilings_the_braces_change_an_answer_and_the_differential_sees_it()
	{
		var row     = Rows.Single(static one => one.Name == "a guard after the call reads its value");
		var grammar = row.Published;
		var differ  = Differences(row, grammar, ceilings: false, reference: null);

		TestContext.Current.SendDiagnosticMessage(string.Join("\n", differ.Take(3)));

		Assert.NotEmpty(differ);
	}

	/// <summary>
	/// With a prefix that reads its operand below the strongest operand let through, the call is braced and
	/// the guard after it no longer sees the second grouping (<c>1*-1+1;</c> accepted without the braces,
	/// refused with them): the differential sees a pass that leaves out the condition on prefixes.
	/// </summary>
	[Fact]
	public void With_a_weak_prefix_let_through_the_braces_change_an_answer_and_the_differential_sees_it()
	{
		var row = Rows.Single(static one => one.Name == "a prefix weaker than an operand, with a guard after the call");

		GrammarNormalizer.PrefixPowersUnasked.Value = true;

		try
		{
			var braced = Source(row.Published, direct: true, counts: false, commit: true) != Source(row.Published, direct: true, counts: false, commit: false);
			var differ = Differences(row, row.Published, ceilings: true, reference: null);

			TestContext.Current.SendDiagnosticMessage(string.Join("\n", differ.Take(3)));

			Assert.True(braced, "the call should be braced once the condition is left out");
			Assert.NotEmpty(differ);
		}
		finally
		{
			GrammarNormalizer.PrefixPowersUnasked.Value = false;
		}
	}

	/// <summary>
	/// A long chain refused at a ')' after its last term: read in rule entries linear in its length with
	/// the braces, and in entries that grow with its square without them.
	/// </summary>
	[Theory]
	[MemberData(nameof(Braced))]
	public void A_long_chain_refused_after_its_last_term_is_read_in_entries_linear_in_its_length(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Published;
		var with    = EmittedCode.Compile(Source(grammar, direct: true, counts: true, commit: true), "Grammar", symbols: ["DOTGRAM_COUNTS"]);
		var without = EmittedCode.Compile(Source(grammar, direct: true, counts: true, commit: false), "Grammar", symbols: ["DOTGRAM_COUNTS"]);
		var failed  = new List<string>();

		foreach (var chain in row.Chains)
		{
			var braced = Ladder(with, chain);
			var bare   = Ladder(without, chain);

			var line   = $"{name}, \"{chain.Turn}\": with the braces {string.Join(", ", braced)}; without them {string.Join(", ", bare)}";

			TestContext.Current.SendDiagnosticMessage(line);

			if (!Growth(braced).All(static ratio => ratio <= 2.3) ||
				!Growth(bare).All(ratio => row.Bare ? ratio <= 2.3 : ratio >= 3.5))
				failed.Add(line);
		}

		Assert.True(failed.Count == 0, "linear with the braces and quadratic without them, expected:\n" + string.Join("\n", failed));
	}

	/// <summary>
	/// A chain in a rule the pass does not reach is read as it was, and says how it grows: operators of two
	/// strengths that begin alike are the next class, still quadratic over characters.
	/// </summary>
	[Theory]
	[MemberData(nameof(Unreached))]
	public void A_chain_the_pass_does_not_reach_is_read_as_before(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var with    = EmittedCode.Compile(Source(row.Published, direct: true, counts: true, commit: true), "Grammar", symbols: ["DOTGRAM_COUNTS"]);
		var without = EmittedCode.Compile(Source(row.Published, direct: true, counts: true, commit: false), "Grammar", symbols: ["DOTGRAM_COUNTS"]);

		foreach (var chain in row.Chains)
		{
			var reached = Ladder(with, chain);
			var bare    = Ladder(without, chain);

			TestContext.Current.SendDiagnosticMessage($"{name}, \"{chain.Turn}\": {string.Join(", ", bare)}");

			Assert.Equal(bare, reached);
		}
	}

	static List<string> Differences(Row row, string grammar, bool ceilings, (RecognitionGraph Graph, RuleSymbol Start)? reference)
	{
		var differ = new List<string>();

		foreach (var (direct, carrier) in Doors)
		{
			var braced = EmittedCode.Compile(Source(grammar, direct, counts: false, commit: true, ceilings: ceilings, carrier: carrier));
			var bare   = EmittedCode.Compile(Source(grammar, direct, counts: false, commit: false, ceilings: ceilings, carrier: carrier));
			var door   = (direct ? "reader" : "engine") + ", " + carrier;

			foreach (var input in Inputs(row))
			{
				var got      = Answer(braced, input);
				var expected = Answer(bare, input);

				if (got != expected && differ.Count < 10)
					differ.Add($"{row.Name}, {door}, \"{input}\": without the braces {expected} | with them {got}");

				// From a place as well: the second character, where the input has one.
				if (row.Positional && input.Length > 1 && Answer(braced, input, 1) is var fromGot && Answer(bare, input, 1) is var fromExpected &&
					fromGot != fromExpected && differ.Count < 10)
					differ.Add($"{row.Name}, {door}, \"{input}\" from 1: without the braces {fromExpected} | with them {fromGot}");

				if (reference is not { } held)
					continue;

				var parses = ReferenceInterpreter.Parses(held.Graph, held.Start, input);

				if (!got.StartsWith(parses ? "True" : "False", StringComparison.Ordinal) && differ.Count < 10)
					differ.Add($"{row.Name}, {door}, \"{input}\": the reference says {parses}, the parser {got}");
			}
		}

		return differ;
	}

	/// <summary>The rule entries of a chain of 64, 128, 256 and 512 turns and what ends it, refused.</summary>
	static long[] Ladder(Assembly parser, (string Turn, string Last) chain)
	{
		return [.. new[] { 64, 128, 256, 512 }.Select(n => Entries(parser, string.Concat(Enumerable.Repeat(chain.Turn, n)) + chain.Last))];
	}

	static IEnumerable<double> Growth(long[] ladder)
	{
		for (var i = 1; i < ladder.Length; i++)
			yield return (double)ladder[i] / ladder[i - 1];
	}

	/// <summary>The renderings every input is read by: the reader and the engine, each with both carriers.</summary>
	static readonly (bool Direct, CarrierKind Carrier)[] Doors =
	[
		(true,  CarrierKind.Immediate),
		(true,  CarrierKind.Deferred),
		(false, CarrierKind.Immediate),
		(false, CarrierKind.Deferred),
	];

	/// <summary>What a positional publication answers read from <paramref name="at"/>, as one line.</summary>
	static string Answer(Assembly assembly, string input, int at)
	{
		var match = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(string), typeof(int)])!.Invoke(null, [input, at])!;

		return string.Join(" ", new[] { "IsSuccess", "Position", "Value", "Error" }.Select(name => match.GetType().GetProperty(name)!.GetValue(match)));
	}

	/// <summary>Everything a publication answers, as one line: whether, how far, the value and the message.</summary>
	static string Answer(Assembly assembly, string input)
	{
		var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		return $"{match.IsSuccess} {match.Position} {match.Value} {match.Error}";
	}

	/// <summary>The entries to every rule, reading one input that is refused.</summary>
	static long Entries(Assembly assembly, string input)
	{
		var type     = assembly.GetType("Grammar")!;
		var counters = new[] { type }
			.Concat(type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
			.SelectMany(static one => one.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
			.Where(static field => field.FieldType == typeof(long) && field.Name.StartsWith("CountEntered_", StringComparison.Ordinal))
			.ToList();

		Assert.NotEmpty(counters);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		Assert.False(EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess);

		return counters.Sum(static one => (long)one.GetValue(null)!);
	}

	/// <summary>Every piece alone and around a term, a few known shapes, and random runs of the pieces.</summary>
	static IEnumerable<string> Inputs(Row row)
	{
		var random = new Random(20261210 + row.Name.Length);
		var made   = new HashSet<string>(StringComparer.Ordinal)
		{
			"", "1;", "1+2*3;", "2*3^2;", "(2*3)^2;", "2*(3^2);", "1-2-3;", "1^2^3;", "-1^2;", "1+;", "1+1)", "(1;",
			"a OR b AND c;", "NOT a OR b;", "a OR;", "1<1+1*1;", "(1<1)*1;", "1->1-1;", "1+7+1;", "1+1+!;",
			"1*-1+1;", "2*-1+2;", "1*-1+1;;", "-1*1+1;", "1+-1*1;",
			"1 + 1 +", "(1 + 2) * 3 - 4 / 5 ^ 2 + 6", "(1", "1 + (2 * 3", "- - 1 ^ 2", "1 ^ 2 ^",
		};

		foreach (var piece in row.Pieces)
		{
			made.Add(piece);
			made.Add(piece + ";");
			made.Add("1" + piece + "1;");
		}

		for (var i = 0; i < 1200; i++)
		{
			var built = new StringBuilder();

			for (var length = random.Next(1, 9); length > 0; length--)
				built.Append(row.Pieces[random.Next(row.Pieces.Length)]);

			made.Add(built.ToString());
		}

		return made;
	}

	static string Source(
		string grammar, bool direct, bool counts, bool commit, bool ceilings = true, CarrierKind carrier = CarrierKind.Auto)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName        = "Grammar",
			CSharpScanner    = RoslynCSharpScanner.Instance,
			Direct           = direct,
			CountRules       = counts,
			CommitClimbCalls = commit,
			WriteCeilings    = ceilings,
			Carrier          = carrier,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return Assert.Single(result.Sources).Text;
	}

	static RecognitionGraph Normalized(string text)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).File));
	}
}
