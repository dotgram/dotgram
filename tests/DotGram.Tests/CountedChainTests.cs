using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule that comes back to itself where it stands and is counted compiles only where its cycle is a chain
/// (docs/syntax.md §7.2): each rule of the cycle calls back from one place, read past one way, followed round the cycle by
/// nothing or by something that always reads, and the cycle reads no text in two ways. Every other counted cycle is
/// refused (GRAM5021, an error), the message naming the condition it fails; a chain compiles as it did before the test,
/// and its count adds at most the square of the input to what a refusal costs without it.
/// </summary>
/// <remarks>
/// That the cycle reads no text in two ways is shown, not searched for: every part of what it reads is followed down to
/// its characters, a recognizer of the host and braces have to stand where every reading comes to them, and what cannot
/// be followed is refused. Held three ways here: by the shapes, each refused for its reason; by a family of generated
/// cycles, of which every one the build takes hands its caller one reading for each end on every short input; and by
/// ladders, quadratic for what the build takes and steeper than any power, with the chain test taken away, for what it
/// refuses.
/// </remarks>
public sealed partial class CountedChainTests
{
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
			Assert.Empty(result.Sources);

			// The hook moved after the call back is offered exactly where the grammar so rewritten compiles, and then the
			// message shows the alternative as it would stand.
			if (Moved.TryGetValue(name, out var moves))
			{
				Assert.Contains($"Move {moves[0].Hook} after the call back, in front of what follows it — '{moves[0].Shown}'", error.Message, StringComparison.Ordinal);
				Assert.Contains("the rule reads as ordinary left recursion (§4.3)", error.Message, StringComparison.Ordinal);

				var rewritten = moves.Aggregate(grammar, static (text, move) => text.Replace(move.Was, move.Is, StringComparison.Ordinal));

				Assert.NotEqual(grammar, rewritten);
				Assert.DoesNotContain(Compiled(rewritten, chainTest: true).Diagnostics, static one => one.Severity is GramSeverity.Error or GramSeverity.Warning);
			}
			else
				Assert.DoesNotContain("ordinary left recursion", error.Message, StringComparison.Ordinal);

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

	/// <summary>
	/// The shapes whose message offers the hook moved after the call back: where the hook stands before the call back in
	/// each alternative that comes back, what it is written as there, what the message shows of the first, and the hook.
	/// </summary>
	/// <remarks>
	/// Every other refused shape is offered no rewrite: moved, <c>Sides</c> is recursive on both sides, which §4.3
	/// refuses (<see cref="A_rewrite_that_would_not_compile_is_not_offered"/>); <c>AliasSides</c> and
	/// <c>AliasPrefix</c> would compile and come back on both sides all the same, through the rule that only forwards;
	/// a step that may read nothing leaves the call back the last thing read; and a cycle refused for what it reads
	/// reads the same in the repetition a rewrite would leave.
	/// </remarks>
	static readonly Dictionary<string, (string Was, string Is, string Shown, string Hook)[]> Moved = new()
	{
		["C14"]         = Prefixes("g: G", "d: D"),
		["C14s"]        = Prefixes("g: G", "d: D"),
		["Nested"]      = [("@Ws & g: G", "g: G & @Ws", "g: G & @Ws & '+' & d: D", "@Ws")],
		["NestedFirst"] = [("@Ws & g: G", "g: G & @Ws", "g: G & @Ws & '+' & d: D", "@Ws")],
		["TriviaRun"]   = [("@Ws & g: G", "g: G & @Ws", "g: G & @Ws & '+' & d: D", "@Ws")],
		["Inner"]       = [("@Still & A & B", "A & @Still & B", "A & @Still & B", "@Still")],
		["DocPrefixes"] = [("@Ws & A", "A & @Ws", "A & @Ws & '+' & N', and so in the other alternatives that come back: 'A & @Wa & '-' & N", "@Ws"), ("@Wa & A", "A & @Wa", "", "@Wa")],
	};

	/// <summary>The four prefixes of C14, each moved after its call back.</summary>
	static (string, string, string, string)[] Prefixes(string back, string operand)
	{
		return
		[
			($"@Ws & {back}", $"{back} & @Ws", $"{back} & @Ws & '+' & {operand}', and so in the other alternatives that come back: '{back} & @Wa & '-' & {operand}", "@Ws"),
			($"@Wa & {back}", $"{back} & @Wa", "", "@Wa"),
			($"@Wb & {back}", $"{back} & @Wb", "", "@Wb"),
			($"@Wc & {back}", $"{back} & @Wc", "", "@Wc"),
		];
	}

	/// <summary>Each fix fits its shape: the operands on both sides, the prefixes that differ, the step that may read nothing, the text read two ways.</summary>
	[Theory]
	[InlineData("C12", "write the operands at the next level down")]
	[InlineData("C11", "binding powers without the hook")]
	[InlineData("C14", "one common prefix and choose after the call: '@Ws & g: G & ('+' | '-' | '*' | '/') & …'")]
	[InlineData("Nested", "Move @Ws after the call back, in front of what follows it — 'g: G & @Ws & '+' & d: D'")]
	[InlineData("C14", "'g: G & @Ws & '+' & d: D', and so in the other alternatives that come back: 'g: G & @Wa & '-' & d: D'")]
	[InlineData("C14", "and drop @Ws and the hooks of the other alternatives.")]
	[InlineData("HookReads", "having read 'a', 'A' may go on with @SkipB or with 'b', and what a recognizer of the host reads there the build cannot know")]
	[InlineData("HookReads", "Read @SkipB where nothing else can be read in its place")]
	[InlineData("HookAfterRun", "having read ['0'..'9'], 'G' may go on with @Ws or with ['0'..'9']")]
	[InlineData("BracesBeside", "'A' may go on with { \"bc\" } or with 'b', and { \"bc\" }, braces that keep one reading whatever follows them, may read just what the other way reads")]
	[InlineData("BracedRule", "'A' may go on with 'X' or with 'b'")]
	[InlineData("OtherHookLeadsBase", "where it begins, 'A' may go on with @SkipB or with 'b'")]
	[InlineData("Recursive", "'A' reads 'P', a rule that calls itself, which the build cannot follow to the characters it reads")]
	[InlineData("Recursive", "or keep one reading of it with braces, '{ P }', where it is called")]
	[InlineData("BackReference", "reads the back-reference '$q', whose text is whatever its binding read")]
	[InlineData("Switch", "reads 'a' 'b' 'c' in two ways")]
	[InlineData("CountByLength", "reads 'a' 'b' 'c' in two ways")]
	[InlineData("HostClass", "reads 'a' 'b' 'c' in two ways")]
	[InlineData("SeamRun", "reads 'a' '+' ' ' in two ways")]
	[InlineData("Nested", "Or read the white space as a braced 'trivia' ('trivia = { [' ']* }') and drop @Ws.")]
	[InlineData("Nested", "calls 'd: D' in")]
	[InlineData("AliasSides", "write the operand at the next level down")]
	[InlineData("Sides", "where @Still always reads something, say so at this site, '@Still:+', or read that in the grammar instead")]
	[InlineData("Inner", "calls 'B' in '@Still & A & B', which is a rule that counts")]
	[InlineData("C14", "where @Wa, @Wb, @Wc and @Ws succeed without moving")]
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

	/// <summary>
	/// A rewrite the grammar so rewritten would not compile under is not offered: with the hook moved after the call
	/// back, a rule that comes back on both sides is left recursion §4.3 refuses, and the message says nothing of left
	/// recursion, only the fix that fits.
	/// </summary>
	[Theory]
	[InlineData("Sides", "@Still & E & '+' & E", "E & @Still & '+' & E")]
	[InlineData("DocSides", "@Ws & E & '+' & E", "E & @Ws & '+' & E")]
	[InlineData("C12", "@Ws & a: G & '+' & b: G", "a: G & @Ws & '+' & b: G")]
	public void A_rewrite_that_would_not_compile_is_not_offered(string name, string was, string moved)
	{
		var (_, grammar, _) = Shapes.Single(shape => shape.Name == name);

		Assert.Contains(Compiled(grammar.Replace(was, moved, StringComparison.Ordinal), chainTest: true).Diagnostics, static one => one.Severity == GramSeverity.Error);

		var error = Assert.Single(Compiled(grammar, chainTest: true).Diagnostics, static one => one.Id == Reentry.Reenters && one.Severity == GramSeverity.Error);

		Assert.DoesNotContain("Move ", error.Message, StringComparison.Ordinal);
		Assert.Contains("write the operands at the next level down", error.Message, StringComparison.OrdinalIgnoreCase);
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

	/// <inheritdoc cref="RefusesInQuadraticWork"/>
	/// <remarks>The ladder without its top rung, four thousand terms, which DotGram.Tests.Slow climbs.</remarks>
	[Theory]
	[InlineData("C01", true)]
	[InlineData("C01", false)]
	[InlineData("C01s", true)]
	[InlineData("C01s", false)]
	[InlineData("C09", true)]
	[InlineData("C09", false)]
	[InlineData("C15s", true)]
	[InlineData("C15s", false)]
	public void A_chain_refuses_in_quadratic_work(string name, bool direct)
	{
		RefusesInQuadraticWork(name, direct, rungs: 4);
	}

	/// <inheritdoc cref="PastRecognizersRefusesInQuadraticWork"/>
	/// <remarks>Each ladder without its top rung, which DotGram.Tests.Slow climbs.</remarks>
	[Theory]
	[InlineData("HookTokens", true)]
	[InlineData("HookTokens", false)]
	[InlineData("HookTokensSpaced", true)]
	[InlineData("HookTokensSpaced", false)]
	[InlineData("CommentTrivia", true)]
	[InlineData("CommentTrivia", false)]
	[InlineData("SeamsMeet", true)]
	[InlineData("SeamsMeet", false)]
	[InlineData("BracedRecursive", true)]
	[InlineData("BracedRecursive", false)]
	[InlineData("OneCharacterTurns", true)]
	[InlineData("OneCharacterTurns", false)]
	public void A_chain_past_recognizers_and_braces_refuses_in_quadratic_work(string name, bool direct)
	{
		PastRecognizersRefusesInQuadraticWork(name, direct, rungs: 4);
	}

	/// <inheritdoc cref="MultipliesWithoutTheTest"/>
	/// <remarks>
	/// Two of the shapes, refused for a recognizer and for a rule that cannot be followed; DotGram.Tests.Slow reads them
	/// all.
	/// </remarks>
	[Theory]
	[InlineData("HookReads", "bc")]
	[InlineData("Recursive", "+x")]
	public void What_is_refused_for_reading_a_text_two_ways_multiplies_without_the_test(string name, string twice)
	{
		MultipliesWithoutTheTest(name, twice);
	}

	/// <inheritdoc cref="HandsOneReadingForEachEnd"/>
	/// <remarks>
	/// The first twenty cycles of each family, the least each has to hold scaled down with them (seven chains and two
	/// multiplied of one rule, two and five of two, when it was written); DotGram.Tests.Slow reads a hundred and twenty.
	/// </remarks>
	[Theory]
	[InlineData(false, 5, 2)]
	[InlineData(true, 2, 4)]
	public void A_chain_hands_its_caller_one_reading_for_each_end(bool rounds, int fewestChains, int fewestMultiplied)
	{
		HandsOneReadingForEachEnd(rounds, 20, fewestChains, fewestMultiplied);
	}

	/// <summary>The parenthesised operand of a chain's shape, with the hook moved after the call back: ordinary left recursion.</summary>
	const string HookAfter =
		"D : @int = d: ['0'..'9']+ => @(int.Parse(d)) | '(' & g: G & ')' => @(g)\n" +
		"G : @int = g: G & @Ws & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G";

	/// <summary>
	/// The fix the message offers first keeps the hook: moved after the call back, in front of what follows it, the rule is
	/// ordinary left recursion — parentheses around an operand that holds the expression again, and the two prefixes of
	/// C14 folded into one, compile with no error and nothing counted.
	/// </summary>
	[Theory]
	[InlineData(HookAfter)]
	[InlineData("D : @int = d: ['0'..'9']+ => @(int.Parse(d))\nG : @int = g: G & @Ws & o: ('+' | '-') & d: D => @(o == \"+\" ? g + d : g - d) | d: D & when @(d >= 0) => @(d)\nparse G")]
	public void The_fix_that_keeps_the_hook_compiles(string grammar)
	{
		var diagnostics = Compiled(grammar, chainTest: true).Diagnostics;

		Assert.DoesNotContain(diagnostics, static one => one.Severity == GramSeverity.Error);
		Assert.DoesNotContain(diagnostics, static one => one.Id == Reentry.Reenters && one.Message.Contains("its entries at one position are counted", StringComparison.Ordinal));
	}

	/// <summary>
	/// The fix that keeps the hook refuses in work at most quadratic, by methods and in the engine: nested parentheses,
	/// the same after an operator, closed and then refused, and a run of operators with no operand at its end.
	/// </summary>
	[Theory]
	[InlineData("open", true)]
	[InlineData("open", false)]
	[InlineData("after", true)]
	[InlineData("after", false)]
	[InlineData("closed", true)]
	[InlineData("closed", false)]
	[InlineData("operators", true)]
	[InlineData("operators", false)]
	public void The_fix_that_keeps_the_hook_refuses_in_quadratic_work(string ladder, bool direct)
	{
		Func<int, string> input = ladder switch
		{
			"open"   => depth => new string('(', depth) + "1",
			"after"  => depth => new StringBuilder().Insert(0, "1+(", depth).ToString() + "1",
			"closed" => depth => new string('(', depth) + "1" + new string(')', depth) + "x",
			_        => depth => new StringBuilder().Insert(0, "1+", depth).ToString(),
		};

		int[] sizes = ladder == "operators" ? [64, 128, 256, 512, 1024] : [8, 16, 32, 64, 128];

		Exponents(ladder, direct, Ladder(HookAfter, direct, "TryParseG", sizes, input), 2.3);
	}

	/// <summary>
	/// Through the incremental generator, in one process, each GRAM5021 is said at its own severity whatever was said
	/// before: a refusal after a chain is an error, and a chain after a refusal is Information, so neither a refused grammar
	/// builds without its parser nor a chain fails the build.
	/// </summary>
	[Fact]
	public void The_generator_says_each_GRAM5021_at_its_own_severity()
	{
		const string Members = """
			static bool Ws(System.ReadOnlySpan<char> input, ref int p) { while (p < input.Length && input[p] == ' ') p++; return true; }
			static bool Still(System.ReadOnlySpan<char> input, ref int p) { return true; }
			""";

		const string Chain   = "D : @int = d: ['0'..'9']+ => @(int.Parse(d))\\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\\nparse G";
		const string Refused = "D : @int = d: ['0'..'9']+ => @(int.Parse(d))\\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | @Still & g: G & '-' & d: D => @(g - d) | d: D & when @(d >= 0) => @(d)\\nparse G";
		const string Sides   = "T = E & eof\\nE = 'a' | @Still & E & '+' & E\\nparse T";

		var order = new[] { ("chain", Chain), ("refused", Refused), ("chain", Chain), ("sides", Sides), ("chain", Chain), ("refused", Refused) };

		for (var at = 0; at < order.Length; at++)
		{
			var (kind, grammar) = order[at];

			var run  = GeneratorDriverTests.RunGenerator($"[DotGram.Gram(\"{grammar}\")]\npublic partial class Probe{at}\n{{\n{Members}\n}}\n");
			var told = run.Diagnostics.Where(static one => one.Id == Reentry.Reenters).ToList();

			Assert.NotEmpty(told);

			if (kind == "chain")
			{
				Assert.All(told, one => Assert.Equal(DiagnosticSeverity.Info, one.Severity));
				Assert.Contains(run.Results.SelectMany(static result => result.GeneratedSources), static source => source.HintName.Contains("Probe", StringComparison.Ordinal));
			}
			else
			{
				var errors = told.Where(static one => one.GetMessage().Contains("its cycle is not a chain", StringComparison.Ordinal)).ToList();

				Assert.Equal(DiagnosticSeverity.Error, Assert.Single(errors).Severity);
				Assert.All(told.Except(errors), one => Assert.Equal(DiagnosticSeverity.Info, one.Severity));
			}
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
							ExponentialRepetition.TwoReadings(graph, rule, body);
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
}
