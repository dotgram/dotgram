using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule that comes back to itself where it stands and is counted compiles only where its cycle is a chain
/// (docs/syntax.md §7.2): each rule of the cycle calls back from one place, read past one way, followed round the cycle by
/// nothing or by something that always reads, and the cycle reads no text in two ways. Every other counted cycle is
/// refused (GRAM5021, an error), the message naming the condition it fails; a chain compiles as it did before the test,
/// and its refusals cost work quadratic in the input.
/// </summary>
public sealed class CountedChainTests
{
	const string Digits = "D : @int = d: ['0'..'9']+ => @(int.Parse(d))";

	/// <summary>The host: recognizers that skip their own character, and one that never moves; every call counted.</summary>
	const string Host = """
		public static long Calls;
		static bool Skip(System.ReadOnlySpan<char> input, ref int p, char c) { Calls++; while (p < input.Length && input[p] == c) p++; return true; }
		static bool Ws(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, ' '); }
		static bool Wa(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, '\t'); }
		static bool Wb(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, '\r'); }
		static bool Wc(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, '\n'); }
		static bool Still(System.ReadOnlySpan<char> input, ref int p) { Calls++; return true; }
		""";

	/// <summary>What a shape is: a chain (null), or the condition it fails.</summary>
	static readonly (string Name, string Grammar, Reentry.Unchained? Fails)[] Shapes =
	[
		.. Both("C01", "", "@Ws & g: G & '+' & d: D => @(g + d)", "d: D & when @(d >= 0) => @(d)", "parse G", null),
		.. Both("C02", "S : @int = x: G & when @(x >= 0) => @(x)", "@Ws & g: G & '+' & d: D => @(g + d)", "d: D => @(d)", "parse S", null),
		.. Both("C02b", "", "@Ws & g: G & '+' & d: D & when @(g < 1000) => @(g + d)", "d: D => @(d)", "parse G", null),
		.. Both("C06", "", "@Ws & g: G & $q: '+' & d: D => @(g + d)", "d: D => @(d)", "parse G", null),
		.. Both("C09", "H : @int = g: G & '!'? => @(g)", "@Ws & h: H & '+' & d: D => @(h + d)", "d: D => @(d)", "parse G", null),
		.. Both("C15", "X : @int = @Ws & g: G => @(g)", "x: X & '+' & d: D => @(x + d)", "d: D => @(d)", "parse G", null),
		.. Both("C16", "", "@Ws & g: G & $q: '+' & '-'{#q} & d: D => @(g + d)", "d: D => @(d)", "parse G", null),
		.. Both("C11", "", "@Ws & l: G & '+' & r: G << 1 => @(l + r)", "d: D => @(d)", "parse G", Reentry.Unchained.Calls),
		.. Both("C12", "", "@Ws & a: G & '+' & b: G => @(a + b)", "d: D => @(d)", "parse G", Reentry.Unchained.Calls),
		.. Both("C13", "", "@Ws & g: G & '+'? => @(g)", "d: D => @(d)", "parse G", Reentry.Unchained.Remainder),
		.. Both(
			"C14", "",
			"@Ws & g: G & '+' & d: D => @(g + d) | @Wa & g: G & '-' & d: D => @(g - d) | @Wb & g: G & '*' & d: D => @(g * d) | @Wc & g: G & '/' & d: D => @(g / d)",
			"d: D => @(d)", "parse G", Reentry.Unchained.Calls),
		("C03",  $"{Digits}\nS : @int = x: G('+') => @(x)\nG(t) : @int = @Ws & g: G(t) & t & d: D => @(g + d) | d: D => @(d)\nparse S", null),
		("C04",  $"{Digits}\nG : @int = switch @(0) {{ case 0: @Ws & g: G & '+' & d: D => @(g + d)  default: d: D => @(d) }}\nparse G", null),
		("C05",  $"{Digits}\ncontext : @Ctx\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D => @(d)\nparse G", null),
		("C08",  $"{Digits}\nG = @Ws & g: G & '+' & d: D | d: D\nparse G", null),
		("C10",  $"{Digits}\nG : @int = @Ws & g: G & '+' & d: D => @(g + d)\nparse G", null),
		("X05",  "S : @int = x: F & when @(x >= 5) => @(x)\nF : @int = eof => @(0) | @Still & g: F => @(g + 1)\nparse S", null),
		("X03",  $"{Digits}\nS : @int = x: G & when @(x >= 5) => @(x)\nG : @int = d: D => @(d) | @Ws & g: G & '+'? => @(g + 1)\nparse S", Reentry.Unchained.Remainder),
		("R1",   "T = A & 'c'\nA = (@Still & A)? & @Still & A | 'b' & A\nparse T", Reentry.Unchained.Calls),
		("Cut2", "T = A & eof\nA = 'a' & A | @Still & A | 'b' | B & 'z'\nB = @Still & A\nparse T", Reentry.Unchained.Calls),
		("Sides", "T = E & eof\nE = 'a' | @Still & E & '+' & E\nparse T", Reentry.Unchained.Calls),
		("Maybe", "S : @int = x: G & when @(x >= 5) => @(x)\nG : @int = 'a' => @(1) | @Still & g: G & 'b'? => @(g + 1)\nparse S", Reentry.Unchained.Remainder),
		("Plus", "T = A & 'c'\nA = 'a' | @Still & (A)+ & 'b'\nparse T", Reentry.Unchained.Inside),
		("Option", "T = A & 'c'\nA = 'a' | @Still & (A & 'x')? & 'b'\nparse T", Reentry.Unchained.Inside),
		("Braced", "T = A & 'c'\nA = 'a' | @Still & { A & 'x' } & 'b'\nparse T", Reentry.Unchained.Inside),
		("Choice", "T = A & 'c'\nA = 'a' & when @(true) | (@Still | @Ws) & A & 'b'\nparse T", Reentry.Unchained.Prefix),
		("Turns", "T = A & 'c'\nA = 'a' & when @(true) | @Still & A & X\nX = 'b' | 'b' & 'b'\nparse T", Reentry.Unchained.TwoWays),
		("Seed", "T = A & 'c'\nA = 'a' & when @(true) | 'a' & 'b' | @Still & A & 'b'\nparse T", Reentry.Unchained.TwoWays),
		("Mutual", "T = A & 'c'\nA = 'a' | @Still & B\nB = A & 'b'\nparse T", null),
		("Swap", "T = P('a', 'b')\nP(x, y) = @Still & P(y, x) & x | y\nparse T", null),
		("Grouped", "T = (@Still & T | 'a') & 'b'\nparse T", null),
	];

	/// <summary>A shape with the base last and with the base first: the same cycle, the same answer.</summary>
	static IEnumerable<(string, string, Reentry.Unchained?)> Both(string name, string head, string steps, string seed, string parse, Reentry.Unchained? fails)
	{
		var lines = head.Length == 0 ? Digits : $"{Digits}\n{head}";

		yield return (name, $"{lines}\nG : @int = {steps} | {seed}\n{parse}", fails);
		yield return (name + "s", $"{lines}\nG : @int = {seed} | {steps}\n{parse}", fails);
	}

	public static TheoryData<string> Names()
	{
		var names = new TheoryData<string>();

		foreach (var shape in Shapes)
			names.Add(shape.Name);

		return names;
	}

	/// <summary>
	/// A shape that fails a condition is refused with exactly one GRAM5021 error naming that condition and the rule, and a
	/// fix; a chain is told as Information and generated exactly as it is with the chain test taken away.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void A_counted_rule_compiles_only_as_a_chain(string name)
	{
		var (_, grammar, fails) = Shapes.Single(shape => shape.Name == name);

		var result = Compiled(grammar, chainTest: true);
		var told   = result.Diagnostics.Where(static one => one.Id == Reentry.Reenters).ToList();
		var errors = told.Where(static one => one.Severity == GramSeverity.Error).ToList();

		Assert.NotEmpty(told);

		if (fails is { } condition)
		{
			var error = Assert.Single(errors);

			TestContext.Current.SendDiagnosticMessage($"{name}: {error.Message}");

			Assert.Contains("its cycle is not a chain", error.Message, StringComparison.Ordinal);
			Assert.Contains(Said[condition], error.Message, StringComparison.Ordinal);
			Assert.Contains("move that into 'trivia' and drop the hook, and where the hook always reads something, read that in the grammar", error.Message, StringComparison.Ordinal);
			Assert.Empty(result.Sources);

			// Without the chain test the grammar compiles, counted, as it did before.
			Assert.DoesNotContain(Compiled(grammar, chainTest: false).Diagnostics, static one => one.Severity == GramSeverity.Error);

			return;
		}

		Assert.Empty(errors);
		Assert.DoesNotContain(told, static one => one.Message.Contains("exponential", StringComparison.Ordinal));

		var without = Compiled(grammar, chainTest: false);

		Assert.Equal(
			without.Sources.Select(static one => one.Text),
			result.Sources.Select(static one => one.Text));
	}

	/// <summary>What the message says of each condition.</summary>
	static readonly Dictionary<Reentry.Unchained, string> Said = new()
	{
		[Reentry.Unchained.Calls]     = "calls into its cycle",
		[Reentry.Unchained.Inside]    = "stands inside",
		[Reentry.Unchained.Prefix]    = "may be read in more than one way",
		[Reentry.Unchained.Remainder] = "may read nothing or something",
		[Reentry.Unchained.TwoWays]   = "in two ways",
		[Reentry.Unchained.Budget]    = "past its budget",
	};

	/// <summary>Each fix fits its shape: the operands on both sides, the prefixes that differ, the step that may read nothing, the text read two ways.</summary>
	[Theory]
	[InlineData("C12", "write the operands at the next level down")]
	[InlineData("C11", "binding powers without the hook")]
	[InlineData("C14", "one common prefix and choose after the call")]
	[InlineData("C13", "'X & (sep? & X)*'")]
	[InlineData("Option", "an alternative of its own")]
	[InlineData("Turns", "reads 'a' 'b' 'b' in two ways")]
	[InlineData("R1", "from one place only")]
	[InlineData("Seed", "reads 'a' 'b' in two ways")]
	public void The_message_suggests_the_fix_that_fits(string name, string fix)
	{
		var (_, grammar, _) = Shapes.Single(shape => shape.Name == name);

		var error = Assert.Single(Compiled(grammar, chainTest: true).Diagnostics, static one => one.Id == Reentry.Reenters && one.Severity == GramSeverity.Error);

		Assert.Contains(fix, error.Message, StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>A cycle that is no chain and whose hook names the context cannot be read in bounded time either, and says so.</summary>
	[Fact]
	public void A_context_cycle_that_is_no_chain_says_why_it_cannot_be_read()
	{
		const string Grammar = "context : @Ctx\nT = A & 'c'\nA = when @(context.Depth >= 5) & 'x' | when @(context.Bump() > 0) & @Still & A & 'b'?\nparse T";

		var error = Assert.Single(Compiled(Grammar, chainTest: true).Diagnostics, static one => one.Id == Reentry.Reenters && one.Severity == GramSeverity.Error);

		Assert.Contains("names the 'context'", error.Message, StringComparison.Ordinal);
		Assert.Contains("cannot be read in time bounded by a power of the input", error.Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// A chain refuses <c>1+</c> repeated in work quadratic in the input: rule entries and recognizer calls over a doubling
	/// ladder, each doubling's increment at most a quadratic's and a margin, by methods, whose reader counts each rule's entries.
	/// </summary>
	[Theory]
	[InlineData("C01", true)]
	[InlineData("C01s", true)]
	[InlineData("C09", true)]
	[InlineData("C15s", true)]
	public void A_chain_refuses_in_quadratic_work(string name, bool direct)
	{
		var (_, grammar, _) = Shapes.Single(shape => shape.Name == name);

		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Grammar",
			Direct         = direct,
			CountRules     = true,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var parser   = EmittedCode.Compile(result.Sources[0].Text, "Grammar", declarationMembers: Host, sourceParts: result.Sources.Skip(1).Select(static one => one.Text), symbols: ["DOTGRAM_COUNTS"]);
		var type     = parser.GetType("Grammar")!;
		var calls    = type.GetField("Calls", BindingFlags.Public | BindingFlags.Static)!;
		var counters = type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
			.SelectMany(static nested => nested.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
			.Where(static field => field.Name.StartsWith("CountEntered_", StringComparison.Ordinal))
			.ToList();

		Assert.NotEmpty(counters);

		var work = new List<long>();

		for (var terms = 250; terms <= 4000; terms *= 2)
		{
			foreach (var counter in counters)
				counter.SetValue(null, 0L);

			calls.SetValue(null, 0L);

			var input = new StringBuilder().Insert(0, "1+", terms).ToString();

			Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseG", input).IsSuccess);

			work.Add(counters.Sum(static counter => (long)counter.GetValue(null)!) + (long)calls.GetValue(null)!);
		}

		var said = string.Join(", ", work);

		for (var i = 2; i < work.Count; i++)
		{
			var exponent = Math.Log2((double)(work[i] - work[i - 1]) / (work[i - 1] - work[i - 2]));

			TestContext.Current.SendDiagnosticMessage($"{name} {(direct ? "methods" : "engine")}: step {i}, increment exponent {exponent:F2} ({said})");

			Assert.True(exponent <= 2.3, $"{name} {(direct ? "methods" : "engine")}: the work grows faster than quadratic, increment exponent {exponent:F2} ({said})");
		}
	}

	/// <summary>
	/// The chain test asks GRAM4052's automaton a question of its own and leaves its answers about repetitions as they
	/// were: over every shipped grammar, read each way it is compiled, the repetitions asked, past the budget, opaque, told
	/// and the work are the same whether or not every rule's body was asked for a text it reads in two ways first.
	/// </summary>
	/// <remarks>
	/// What it tells of the repository's grammars is held, finding by finding, by <c>ExponentialRepetitionTests.Corpus</c>.
	/// </remarks>
	[Fact]
	public void Asking_for_two_readings_leaves_the_repetitions_told_as_before()
	{
		var (read, asked) = (0, 0);

		foreach (var below in new[] { "src", "examples" })
			foreach (var grammar in ExponentialRepetitionTests.Grammars(System.IO.Path.Combine(SourceRoot.Directory, below)))
				foreach (var lexical in grammar.Modes)
				{
					var graph = ExponentialRepetitionTests.Built(grammar, lexical, out var split);

					if (graph.HasErrors)
						continue;

					var before = Told(ExponentialRepetition.Check(graph, split, out var work), work);

					foreach (var (rule, body) in graph.Bodies)
						if (!rule.IsBuiltIn)
						{
							ExponentialRepetition.TwoReadings(graph, rule, body, out _);
							asked++;
						}

					Assert.Equal(before, Told(ExponentialRepetition.Check(graph, split, out work), work));

					read++;
				}

		TestContext.Current.SendDiagnosticMessage($"{read} readings, {asked} rule bodies asked for two readings");

		Assert.True(read > 30, $"Only {read} shipped grammars were read; the walk over the repository is broken.");
	}

	static string Told(ExponentialRepetition.Result result, int work)
	{
		return $"{result.Loops} {result.Skipped} {result.Opaque} {work}: " + string.Join("; ", result.Found.Select(static one => $"{one.Rule.Name} {one.Witness}"));
	}

	static GramCompilation Compiled(string grammar, bool chainTest)
	{
		var was = Reentry.ChainTestDisabledForTesting;

		try
		{
			Reentry.ChainTestDisabledForTesting = !chainTest;

			return GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName      = "Grammar",
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});
		}
		finally
		{
			Reentry.ChainTestDisabledForTesting = was;
		}
	}
}
