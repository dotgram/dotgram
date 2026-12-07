using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The cost harness (<see cref="ParseCostHarness"/>) over a short grid of every family, on every run: the re-entry grid's
/// chains held to the square of their input, the grammars written here and random grammars of rules that stand still
/// held to their degree, every family's control flagged, and every shape tolerated as exponential still flagged.
/// </summary>
/// <remarks>
/// <para>
/// A control proves that the harness sees the growth it is there for: a family with no control flagged would pass on a
/// harness that sees nothing. So each control that passes fails its test, and so does each tolerated shape: that is the
/// news that its fix has landed, and its entry is to be removed from <c>ParseCostHarness.Exponential.txt</c>.
/// </para>
/// <para>
/// The re-entry grid is <c>ReentryHarnessTests</c>' own enumeration, asked for its grammars; only those whose counted
/// rule comes back to itself once, past a recognizer, with one letter read after the call back, are held to degree 2
/// here. Its whole grid, marked and counted, by methods and in the engine, is read on request
/// (<c>DOTGRAM_PARSE_COST_GRID=1</c>), since it lives in this project. The larger samples of the other families are in
/// <c>DotGram.Tests.Slow</c>.
/// </para>
/// </remarks>
public sealed class ParseCostHarnessTests
{
	/// <summary>The grammars of the re-entry grid, each with its <c>parse</c> line.</summary>
	internal static IReadOnlyList<string> Grid { get; } =
	[
		.. ((IEnumerable<string>)typeof(ReentryHarnessTests).GetMethod("Enumerated", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null)!)
			.Select(static one => one + "\nparse T\n"),
	];

	/// <summary>
	/// Whether a grammar of the grid is a chain: its rule comes back to itself at one call site, past a recognizer that
	/// reads one way, with one letter read after the call back, and no other call into the cycle.
	/// </summary>
	internal static bool Chain(string grammar)
	{
		var rules = grammar[(grammar.IndexOf('\n', StringComparison.Ordinal) + 1)..grammar.IndexOf("\nparse", StringComparison.Ordinal)];

		foreach (var recognizer in new[] { "@Still", "@Half" })
			foreach (var basis in new[] { "'a'", "'a'+" })
				if (rules == $"A = {basis} | {recognizer} & A & 'b'" ||
					rules == $"A = {recognizer} & A & 'b' | {basis}" ||
					rules == $"A = {basis} | {recognizer} & C\nC = A & 'b'")
					return true;

		return false;
	}

	/// <summary>
	/// Whether a grammar of the grid is counted and reads its rule twice where it stands: two recursive alternatives, the
	/// growth a count of entries cannot bound. The control of the grid.
	/// </summary>
	internal static bool TwoRecursions(string grammar)
	{
		return grammar.Contains(" & A & 'b' | ", StringComparison.Ordinal) && grammar.Contains(" & A & 'c'", StringComparison.Ordinal);
	}

	public static TheoryData<int> Chains()
	{
		var data = new TheoryData<int>();

		for (var at = 0; at < Grid.Count; at++)
			if (Chain(Grid[at]) && !Grid[at].Contains("A & A", StringComparison.Ordinal))
				data.Add(at);

		return data;
	}

	/// <summary>A chain of the grid refuses, and accepts, in at most the square of its input.</summary>
	[Theory]
	[MemberData(nameof(Chains))]
	public void A_counted_chain_reads_within_the_square_of_its_input(int index)
	{
		Hold(new CostSubject("reentry grid", $"grid #{index}", Grid[index], Degree: 2));
	}

	public static TheoryData<int> Controls()
	{
		var data = new TheoryData<int>();

		for (var at = 0; at < Grid.Count; at++)
			if (TwoRecursions(Grid[at]) && Grid[at].StartsWith("T = A & 'c'", StringComparison.Ordinal) && Grid[at].Contains("'b' |", StringComparison.Ordinal))
				data.Add(at);

		return data;
	}

	/// <summary>The control of the grid: a counted rule read twice where it stands is flagged.</summary>
	[Theory]
	[MemberData(nameof(Controls))]
	public void A_counted_rule_that_is_no_chain_is_flagged(int index)
	{
		Hold(new CostSubject("reentry grid", $"grid #{index}, two recursions", Grid[index], Exponential: true));
	}

	public static TheoryData<string, bool> Written()
	{
		var data = new TheoryData<string, bool>();

		foreach (var direct in new[] { true, false })
			foreach (var subject in ParseCostFamilies.Ambiguous(direct).Concat(ParseCostFamilies.SharedPrefix(direct)))
				data.Add(subject.Name, direct);

		return data;
	}

	/// <summary>The repetitions in braces and the shared prefixes over tokens read within their degree.</summary>
	[Theory]
	[MemberData(nameof(Written))]
	public void A_written_shape_reads_within_its_degree(string name, bool direct)
	{
		Hold(ParseCostFamilies.Ambiguous(direct).Concat(ParseCostFamilies.SharedPrefix(direct)).Single(one => one.Name == name));
	}

	public static TheoryData<string, bool> WrittenControls()
	{
		var data = new TheoryData<string, bool>();

		foreach (var direct in new[] { true, false })
		{
			foreach (var subject in ParseCostFamilies.SharedPrefixControls(direct))
				data.Add(subject.Name, direct);

			data.Add(ParseCostFamilies.StandingControl(direct).Name, direct);
		}

		return data;
	}

	/// <summary>The controls of the shared prefix (its memos off) and of the random family are flagged.</summary>
	[Theory]
	[MemberData(nameof(WrittenControls))]
	public void A_control_is_flagged(string name, bool direct)
	{
		Hold(ParseCostFamilies.SharedPrefixControls(direct).Append(ParseCostFamilies.StandingControl(direct)).Single(one => one.Name == name));
	}

	public static TheoryData<string> Tolerated()
	{
		var data = new TheoryData<string>();

		foreach (var (subject, _) in ParseCostFamilies.Tolerated(direct: true))
			data.Add(subject.Name);

		return data;
	}

	/// <summary>Every shape on the list tolerated as exponential still is; one that is not has been fixed, and leaves the list.</summary>
	[Theory]
	[MemberData(nameof(Tolerated))]
	public void A_tolerated_shape_is_still_exponential(string name)
	{
		var (subject, reason) = ParseCostFamilies.Tolerated(direct: true).Single(one => one.Subject.Name == name);
		var report            = ParseCostHarness.Read(subject);

		TestContext.Current.SendDiagnosticMessage(report.Describe());

		Assert.Null(report.Refusal);
		Assert.True(
			report.Flagged,
			$"'{name}' is on the list of shapes tolerated as exponential ({reason}), and is no longer flagged: if a fix has landed, " +
			$"remove its entry from ParseCostHarness.Exponential.txt.\n{report.Describe()}");
	}

	/// <summary>Random grammars of rules that stand still and call one another, a few of each seed, read within degree 3.</summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	public void A_random_grammar_of_standing_rules_reads_within_its_degree(int seed)
	{
		HoldRandom(seed, grammars: 6, out var excluded);

		TestContext.Current.SendDiagnosticMessage($"seed {seed}: left out {excluded}");
	}

	/// <summary>The whole re-entry grid, marked and counted, by methods and in the engine: run on request (<c>DOTGRAM_PARSE_COST_GRID=1</c>).</summary>
	[Fact]
	public void The_whole_reentry_grid_on_request()
	{
		if (Environment.GetEnvironmentVariable("DOTGRAM_PARSE_COST_GRID") is null)
			return;

		var lines = new List<string>();
		var wrong = new List<string>();

		for (var at = 0; at < Grid.Count; at++)
			foreach (var direct in new[] { true, false })
			{
				var chain  = Chain(Grid[at]);
				var report = ParseCostHarness.Read(new CostSubject("reentry grid", $"grid #{at}", Grid[at], Degree: chain ? 2 : 3, Direct: direct));

				lines.Add(string.Create(CultureInfo.InvariantCulture,
					$"#{at} {(direct ? "methods" : "engine")} {(chain ? "chain" : TwoRecursions(Grid[at]) ? "two" : "other")} " +
					$"{(report.Refusal is not null ? "unread" : report.Flagged ? "FLAGGED" : "ok")} {report.Exponent:F2} | {Grid[at].Replace("\n", " / ", StringComparison.Ordinal)}"));

				if ((chain || TwoRecursions(Grid[at])) && report.Flagged != !chain)
					wrong.Add(report.Describe());
			}

		TestContext.Current.SendDiagnosticMessage(string.Join("\n", lines));

		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
	}

	/// <summary>Reads random grammars of a seed until <paramref name="grammars"/> were held, and says how many were left out and why.</summary>
	internal static void HoldRandom(int seed, int grammars, out string excluded)
	{
		var random = new Random(seed * 7919);
		var held   = 0;
		var left   = new Dictionary<string, int>(StringComparer.Ordinal);

		for (var round = 0; held < grammars && round < grammars * 40; round++)
		{
			var grammar = ParseCostFamilies.Standing(random);
			var why     = ParseCostFamilies.Excluded(grammar);

			if (why is null)
			{
				var report = ParseCostHarness.Read(new CostSubject("random standing", $"seed {seed}, round {round}", grammar, Entry: "R0"));

				if (report.Refusal is not null)
					why = "no pump";
				else
				{
					Assert.False(report.Flagged, report.Describe());

					held++;

					continue;
				}
			}

			left[why] = left.GetValueOrDefault(why) + 1;
		}

		excluded = string.Join(", ", left.Select(static one => $"{one.Value} {one.Key}"));

		Assert.Equal(grammars, held);
	}

	static void Hold(CostSubject subject)
	{
		var watch  = Stopwatch.StartNew();
		var report = ParseCostHarness.Read(subject);

		TestContext.Current.SendDiagnosticMessage(report.Describe() + $"  ({watch.Elapsed.TotalMilliseconds:F0} ms with the compile)");

		Assert.Null(report.Refusal);
		Assert.True(
			report.Flagged == subject.Exponential,
			(subject.Exponential ? "A control is not flagged, so the harness does not see what it is for:\n" : "Super-polynomial growth:\n") + report.Describe());
	}
}
