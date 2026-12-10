using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The generator's own searches held to a polynomial in the size of the grammar, by the steps each counts and never by a
/// clock: the shared-recursion analysis, the building of a repetition's automaton, and the walk that says what a refusal
/// lists, each over a diamond of rules (each a choice of two that call the one below) and over a chain of them, at
/// depths that double. The verdict is the parse harness's (<see cref="ParseCostHarness.IncrementExponents"/>), at degree
/// 2 for every analysis.
/// </summary>
/// <remarks>
/// <para>
/// A search that asks the same question once for every path to it costs two to the depth of a diamond, and a diamond
/// is what an author writes who factors a choice of equivalent alternatives into rules. The walk of what a refusal
/// lists did that for a day: it walked a rule once for every path down to it, and a reading that records names every
/// alternative a choice passes over, so each level doubled it. Nothing held it then; this does, for each analysis that
/// counts its steps.
/// </para>
/// <para>
/// The walk of the refusal lists counts process-wide (a deep walk goes on on a thread of its own), and the bytes the
/// normalizer allocates are read process-wide too: so this runs alone, in the collection xunit runs after every parallel
/// one with nothing beside it, and no other test reads either count. A compilation another test left running on a thread
/// of its own would add to them; none does, but one that timed out and was abandoned.
/// </para>
/// </remarks>
[Collection(typeof(GeneratorCostTests.Alone))]
public sealed class GeneratorCostGrowthTests
{
	/// <summary>The degree every analysis is declared polynomial in, in the depth of the grammar.</summary>
	const int Degree = 2;

	/// <summary>The depths of the ladder.</summary>
	static readonly int[] Depths = [4, 8, 16, 32, 64];

	/// <summary>
	/// The depths a family is read at: a cyclic diamond to 16 only, since generating one takes seconds from there on and
	/// grows faster than its steps (19.6 s at 32 levels).
	/// </summary>
	static int[] Ladder(string family)
	{
		return family == "cyclic diamond" ? [4, 8, 16] : Depths;
	}

	/// <summary>A count of steps past which a rung is not read further: what a search of two to the depth reaches by depth 25.</summary>
	const long GiveUp = 30_000_000;

	/// <summary>
	/// A diamond of rules or a chain of them, <paramref name="depth"/> deep over a base that reads one character of two,
	/// and the rule at its top: <c>B0 = 'a' | 'b'</c>, then each rule a choice of two alternatives that both begin with
	/// the one below (a diamond: what begins a rule is reached down two paths at every level), a choice of two that are
	/// nothing but the one below (a diamond of forwarders), or a choice of the one below after a letter and a letter (a
	/// chain). A cyclic diamond closes the diamond into a cycle (<c>B0 = 'a' | '(' &amp; Bd &amp; ')'</c>), so that its
	/// rules are neither read as one lexeme nor written into one another, and what begins each is gathered through calls.
	/// </summary>
	internal static string Rules(string family, int depth)
	{
		var text = new StringBuilder(family switch
		{
			"host diamond"   => "B0 = @Ws & 'a' | 'b'\n",
			"cyclic diamond" => string.Create(CultureInfo.InvariantCulture, $"B0 = 'a' | '(' & B{depth} & ')'\n"),
			_                => "B0 = 'a' | 'b'\n",
		});

		for (var level = 1; level <= depth; level++)
		{
			text.Append(family switch
			{
				"diamond" or "host diamond" or "cyclic diamond" => string.Create(CultureInfo.InvariantCulture, $"B{level} = B{level - 1} & 'x' | B{level - 1} & 'y'\n"),
				"forwarders" => string.Create(CultureInfo.InvariantCulture, $"B{level} = B{level - 1} | B{level - 1}\n"),
				_            => string.Create(CultureInfo.InvariantCulture, $"B{level} = 'x' & B{level - 1} | 'y'\n"),
			});
		}

		return text.ToString();
	}

	static RecognitionGraph Graph(string grammar)
	{
		return ExponentialRepetitionTests.Graph(grammar, lexical: false, out _);
	}

	/// <summary>The steps of the shared-recursion analysis of a recursion that reads the top of the family in a repetition.</summary>
	static long SharedRecursionWork(string family, int depth)
	{
		var grammar = Rules(family, depth) + $"R = '(' & R & ')' | B{depth}* & ';'\nStart = R & eof\nparse Start\n";

		return SharedRecursion.Check(Graph(grammar), null).Work;
	}

	/// <summary>The steps of building the automaton of a repetition of the top of the family.</summary>
	static long RepetitionWork(string family, int depth)
	{
		var grammar = Rules(family, depth) + $"R = (B{depth} & ',')+ & ';'\nparse R\n";

		ExponentialRepetition.Check(Graph(grammar), null, out var steps);

		return steps;
	}

	/// <summary>The steps of the walks of what a refusal lists, while the generator writes a publication of the top of the family, by methods and in the engine.</summary>
	internal static long RefusalListWork(string family, int depth)
	{
		var grammar = Rules(family, depth) + $"Start = B{depth} & eof\nparse Start\n";
		var steps   = 0L;

		foreach (var direct in new[] { true, false })
		{
			Machine.RefusalListSteps = 0;

			var result = GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName      = "Probe",
				Direct         = direct,

				// The walk counts its steps only where the counters are asked for.
				CountRules     = true,
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});

			Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

			steps += Machine.RefusalListSteps;
		}

		return steps;
	}

	public static TheoryData<string, string> Analyses()
	{
		var data = new TheoryData<string, string>();

		foreach (var analysis in new[] { "shared recursion", "repetition", "refusal lists" })
			foreach (var family in new[] { "diamond", "chain" })
				data.Add(analysis, family);

		// The walk of the refusal lists over a cyclic diamond is held below, with the plain diamond, and the shared-recursion
		// analysis over it is held as it is today, flagged.
		data.Add("repetition", "cyclic diamond");

		return data;
	}

	/// <summary>Each analysis's steps grow with the depth of a diamond and of a chain at most to its degree.</summary>
	[Theory]
	[MemberData(nameof(Analyses))]
	public void An_analysis_costs_a_polynomial_in_the_depth(string analysis, string family)
	{
		Func<string, int, long> work = analysis switch
		{
			"shared recursion" => SharedRecursionWork,
			"repetition"       => RepetitionWork,
			_                  => RefusalListWork,
		};

		var (depths, counts) = Climb(work, family, Ladder(family));

		var said = string.Join(", ", depths.Select((depth, at) => string.Create(CultureInfo.InvariantCulture, $"{depth}: {counts[at]:N0}")));

		TestContext.Current.SendDiagnosticMessage($"{analysis}, {family}: {said}");

		// A search whose steps do not grow with the grammar has nothing to hold.
		if (counts[^1] - counts[0] < 16)
			return;

		Assert.True(counts.Count == Ladder(family).Length, $"{analysis}, {family}: a rung passed {GiveUp:N0} steps ({said})");
		Assert.Null(ParseCostHarness.Exceeds($"{analysis}, {family}", depths, counts, Degree));
	}

	/// <summary>
	/// Climbs a ladder of depths, and stops where a rung's steps pass <see cref="GiveUp"/> or the increment exponent
	/// already passes the degree: a search of two to the depth is not read to its top.
	/// </summary>
	internal static (List<int> Depths, List<long> Counts) Climb(Func<string, int, long> work, string family, IReadOnlyList<int> ladder)
	{
		var depths = new List<int>();
		var counts = new List<long>();

		foreach (var depth in ladder)
		{
			var count = work(family, depth);

			depths.Add(depth);
			counts.Add(count);

			var exponents = ParseCostHarness.IncrementExponents(counts);

			if (count > GiveUp || exponents.Count > 0 && exponents.Max() > Degree + ParseCostHarness.Slack)
				break;
		}

		return (depths, counts);
	}

	/// <summary>
	/// The bytes the normalizer allocates over a diamond of forwarders — rules each a choice of two calls of the one below
	/// and nothing else — at depths 5, 10 and 20: a count of its work, which no clock moves.
	/// </summary>
	static long NormalizerWork(string family, int depth)
	{
		var grammar = Rules(family, depth) + $"parse B{depth}\n";
		var parsed  = GramCompiler.Read(grammar, RoslynCSharpScanner.Instance);
		var model   = DotGram.Grammar.Binding.GrammarBinder.Bind(parsed.File, null, grammar.Length);
		var before  = GC.GetTotalAllocatedBytes(precise: true);

		GrammarNormalizer.Normalize(model, scanner: RoslynCSharpScanner.Instance);

		return GC.GetTotalAllocatedBytes(precise: true) - before;
	}

	/// <summary>
	/// The walks of what a refusal lists over a diamond whose base calls a recognizer of the host
	/// (<c>B0 = @Ws &amp; 'a' | 'b'</c>), so that no rule of it is read as one lexeme and said by its name: within the
	/// degree the analyses are held to, since a small rule is written into its callers only while its copy stays a small
	/// multiple of what it copies, and keeps a boundary of its own past that. Written out into one another down every
	/// path, the rules took two to the depth, as far as twelve levels (131,010 steps and five seconds).
	/// </summary>
	[Fact]
	public void What_a_refusal_lists_over_a_diamond_of_host_calls_is_polynomial()
	{
		int[] ladder = [3, 6, 12, 24];

		var counts = ladder.Select(depth => RefusalListWork("host diamond", depth)).ToList();
		var said   = string.Join(", ", ladder.Select((depth, at) => string.Create(CultureInfo.InvariantCulture, $"{depth}: {counts[at]:N0}")));

		TestContext.Current.SendDiagnosticMessage($"refusal lists, host diamond: {said}");

		Assert.Null(ParseCostHarness.Exceeds("refusal lists, host diamond", ladder, counts, Degree));
	}

	/// <summary>
	/// The shared-recursion analysis over a cyclic diamond is super-polynomial in its depth today: 9,259, 65,591 and
	/// 3,906,059 steps at 4, 8 and 16 levels. Held as it is, flagged, so that a fix shows here: then this is turned into a
	/// polynomial bound like the rest.
	/// </summary>
	[Fact]
	public void The_shared_recursion_analysis_over_a_cyclic_diamond_is_super_polynomial_today()
	{
		int[] ladder = Ladder("cyclic diamond");

		var counts = ladder.Select(depth => SharedRecursionWork("cyclic diamond", depth)).ToList();
		var said   = string.Join(", ", ladder.Select((depth, at) => string.Create(CultureInfo.InvariantCulture, $"{depth}: {counts[at]:N0}")));

		TestContext.Current.SendDiagnosticMessage($"shared recursion, cyclic diamond: {said}");

		Assert.NotNull(ParseCostHarness.Exceeds("shared recursion, cyclic diamond", ladder, counts, Degree));
	}

	/// <summary>
	/// The normalizer over a diamond of forwarders works within the degree the analyses are held to, as over a chain of
	/// as many rules: each forwarding rule is resolved once. Resolved down every path, it was exponential in the depth,
	/// four times the memory for every two levels — twenty-eight levels took a minute and seven gigabytes, thirty-two did
	/// not finish.
	/// </summary>
	[Fact]
	public void The_normalizer_over_a_diamond_of_forwarders_is_polynomial()
	{
		int[] ladder = [5, 10, 20, 40];

		// Once before, so that what the first call allocates of its own is not read as the work of the smallest.
		NormalizerWork("chain", 5);

		var counts = ladder.Select(depth => NormalizerWork("forwarders", depth)).ToList();
		var chain  = ladder.Select(depth => NormalizerWork("chain", depth)).ToList();
		var said   = string.Join(", ", ladder.Select((depth, at) => string.Create(CultureInfo.InvariantCulture, $"{depth}: {counts[at]:N0} / {chain[at]:N0} bytes")));

		TestContext.Current.SendDiagnosticMessage($"normalizer, forwarders / chain: {said}");

		Assert.Null(ParseCostHarness.Exceeds("normalizer, forwarders", ladder, counts, Degree));
		Assert.Null(ParseCostHarness.Exceeds("normalizer, chain", ladder, chain, Degree));
	}

	/// <summary>
	/// What a refusal lists over a diamond over characters — each rule a choice of two alternatives that both begin by
	/// calling the next — is walked within the degree the analyses are held to: a plain diamond at depths 15 to 120, and a
	/// cyclic one at 4 to 16. Over the cyclic diamond the walk reaches the rules by their calls, and a rule said once into
	/// a list is not walked again: 263, 823 and 2,903 steps, about the square of the depth. Walked again down every path,
	/// it is two to the depth: 539, 9,155 and 2,359,187. The plain diamond's rules each read one lexeme, and are said by
	/// it, so that walk is linear and the check makes no difference there.
	/// </summary>
	[Theory]
	[InlineData("diamond")]
	[InlineData("cyclic diamond")]
	public void What_a_refusal_lists_over_a_diamond_is_walked_within_its_degree(string family)
	{
		int[] ladder = family == "diamond" ? [15, 30, 60, 120] : Ladder(family);

		var (depths, counts) = Climb(RefusalListWork, family, ladder);

		var exponents = ParseCostHarness.IncrementExponents(counts);
		var said      = string.Join(", ", depths.Select((depth, at) => string.Create(CultureInfo.InvariantCulture, $"{depth}: {counts[at]:N0}")));

		TestContext.Current.SendDiagnosticMessage($"refusal lists over a {family}: {said}; increment exponents {string.Join(", ", exponents.Select(static one => one.ToString("F2", CultureInfo.InvariantCulture)))}");

		Assert.Equal(ladder.Length, counts.Count);
		Assert.Null(ParseCostHarness.Exceeds($"refusal lists over a {family}", depths, counts, Degree));
	}
}
