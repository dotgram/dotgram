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
		return OneCallBack(grammar, "'b'");
	}

	/// <summary>
	/// Whether a grammar of the grid has the shape of a chain, its rule coming back to itself once past a recognizer, with
	/// <paramref name="segment"/> read after the call back.
	/// </summary>
	static bool OneCallBack(string grammar, string segment)
	{
		var rules = grammar[(grammar.IndexOf('\n', StringComparison.Ordinal) + 1)..grammar.IndexOf("\nparse", StringComparison.Ordinal)];

		foreach (var recognizer in new[] { "@Still", "@Half" })
			foreach (var basis in new[] { "'a'", "'a'+" })
				if (rules == $"A = {basis} | {recognizer} & A & {segment}" ||
					rules == $"A = {recognizer} & A & {segment} | {basis}" ||
					rules == $"A = {basis} | {recognizer} & C\nC = A & {segment}")
					return true;

		return false;
	}

	/// <summary>
	/// Whether a grammar of the grid is the control: a chain's shape but for what is read after the call back, which may
	/// be a letter or nothing, so that every level doubles the readings of the level below — the growth a count of the
	/// entries does not bound. Read past <c>@Still</c>, over the base <c>'a'</c>, under the plainest top.
	/// </summary>
	internal static bool Control(string grammar)
	{
		return OneCallBack(grammar, "'b'?") && grammar.StartsWith("T = A & 'c'\n", StringComparison.Ordinal) &&
			grammar.Contains("@Still", StringComparison.Ordinal) && !grammar.Contains("'a'+", StringComparison.Ordinal);
	}

	/// <summary>
	/// The chains of the grid but those whose top reads the rule twice over a base that gives back: their cost is cubic
	/// with a constant that passes the explosive cap at 64 units of a five-character pump (120 million at 64), and the
	/// whole grid, on request, reads them.
	/// </summary>
	public static TheoryData<int, bool> Chains()
	{
		var data = new TheoryData<int, bool>();

		foreach (var direct in new[] { true, false })
			for (var at = 0; at < Grid.Count; at++)
				if (Chain(Grid[at]) && Degree(Grid[at]) == 2)
					data.Add(at, direct);

		return data;
	}

	/// <summary>
	/// A chain of the grid refuses, and accepts, in at most the square of its input, beside what the rest of the grammar
	/// costs: where the top reads the rule twice over a base that gives back (<c>'a'+</c>), every end of the first
	/// reading is tried with the second, one power more.
	/// </summary>
	[Theory]
	[MemberData(nameof(Chains))]
	public void A_counted_chain_reads_within_the_square_of_its_input(int index, bool direct)
	{
		Hold(new CostSubject("reentry grid", $"grid #{index}", Grid[index], Degree: Degree(Grid[index]), Direct: direct));
	}

	/// <summary>
	/// The chains of the grid whose top reads the steps again after the rule: by methods they read in the square of their
	/// input (an increment exponent of 1.9 and more), where the others are linear.
	/// </summary>
	public static TheoryData<int, bool> Overstated()
	{
		var data = new TheoryData<int, bool>();

		foreach (var at in Enumerable.Range(0, Grid.Count).Where(at => Chain(Grid[at]) && Grid[at].StartsWith("T : @string", StringComparison.Ordinal)).Take(2))
			data.Add(at, true);

		return data;
	}

	/// <summary>
	/// The control of the rule itself: a chain of the grid, which reads in the square of its input, declared linear, is
	/// flagged by its increment exponent — not by the additive ladder, nor by the cap, which a polynomial one degree over
	/// its declaration does not reach.
	/// </summary>
	[Theory]
	[MemberData(nameof(Overstated))]
	public void A_chain_declared_linear_is_flagged_by_its_increment_exponent(int index, bool direct)
	{
		var report = ParseCostHarness.Read(new CostSubject("reentry grid", $"grid #{index}, declared linear", Grid[index], Degree: 1, Direct: direct));

		TestContext.Current.SendDiagnosticMessage(report.Describe());

		Assert.True(report.Flagged, report.Describe());
		Assert.StartsWith("increment exponent", report.Ladders[^1].Why, StringComparison.Ordinal);
	}

	/// <summary>The degree a chain of the grid is held to: 2, and 3 where its top reads it twice over a base that gives back.</summary>
	internal static int Degree(string grammar)
	{
		return grammar.StartsWith("T = A & A & 'c'\n", StringComparison.Ordinal) && grammar.Contains("'a'+", StringComparison.Ordinal) ? 3 : 2;
	}

	public static TheoryData<int, bool> Controls()
	{
		var data = new TheoryData<int, bool>();

		foreach (var direct in new[] { true, false })
			for (var at = 0; at < Grid.Count; at++)
				if (Control(Grid[at]))
					data.Add(at, direct);

		return data;
	}

	/// <summary>The control of the grid: a counted rule that is no chain, what follows its call back read in two ways, is flagged.</summary>
	[Theory]
	[MemberData(nameof(Controls))]
	public void A_counted_rule_that_is_no_chain_is_flagged(int index, bool direct)
	{
		Hold(new CostSubject("reentry grid", $"grid #{index}, an optional letter after the call back", Grid[index], Direct: direct, Exponential: true, Unchained: true));
	}

	public static TheoryData<string, bool> WrittenShapes()
	{
		var data = new TheoryData<string, bool>();

		foreach (var direct in new[] { true, false })
			foreach (var subject in Written(direct))
				data.Add(subject.Name, direct);

		return data;
	}

	/// <summary>
	/// The written shapes held to their degree: the repetitions in braces in both readings, and the shared prefixes over
	/// tokens by methods, whose reader remembers a rule's successes and failures. The engine remembers neither, and reads
	/// a shared prefix over tokens again for every alternative, as it reads one over characters.
	/// </summary>
	static IEnumerable<CostSubject> Written(bool direct)
	{
		return direct ? ParseCostFamilies.Ambiguous(direct).Concat(ParseCostFamilies.SharedPrefix(direct)) : ParseCostFamilies.Ambiguous(direct);
	}

	/// <summary>The repetitions in braces and the shared prefixes over tokens read within their degree.</summary>
	[Theory]
	[MemberData(nameof(WrittenShapes))]
	public void A_written_shape_reads_within_its_degree(string name, bool direct)
	{
		Hold(Written(direct).Single(one => one.Name == name));
	}

	public static TheoryData<string, bool> WrittenControls()
	{
		var data = new TheoryData<string, bool>();

		foreach (var subject in ParseCostFamilies.SharedPrefixControls(direct: true))
			data.Add(subject.Name, true);

		foreach (var direct in new[] { true, false })
			data.Add(ParseCostFamilies.StandingControl(direct).Name, direct);

		return data;
	}

	/// <summary>The controls of the shared prefix (its memos off) and of the random family are flagged.</summary>
	[Theory]
	[MemberData(nameof(WrittenControls))]
	public void A_control_is_flagged(string name, bool direct)
	{
		Hold(ParseCostFamilies.SharedPrefixControls(direct).Append(ParseCostFamilies.StandingControl(direct)).Single(one => one.Name == name));
	}

	/// <summary>
	/// A grammar whose refusal turns exponential late: up to 32 units the fixed run of 33 cannot be read and the cheap
	/// alternative answers; from 33 on the repetition of runs behind it reads what is left in every way it can be cut.
	/// Nothing before 64 units foretells it, and no recognizer of the host is called, so only the cap of the work the
	/// generated parser counts stops the reading at 64: it is flagged, and the test ends.
	/// </summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void An_exponential_that_starts_late_is_stopped_by_the_cap_of_the_work(bool direct)
	{
		var subject = new CostSubject(
			"ambiguous repetition", "a fixed run before a repetition of runs, or any run", "T = (('a'){33} & ('a'+)* | 'a'*) & 'b'\nparse T\n",
			Direct: direct, Pumps: [new CostPump("", "a", "", "", "b")], Exponential: true);

		Hold(subject);
	}

	/// <summary>
	/// A nest of atomic groups that keep their records, read by the engine: each commit looks at a record once over the
	/// whole parse, counted by the records it looked at (<c>PassedOver</c>), so the nest is read in work linear in its
	/// depth. A commit that looked again at every record the groups inside it had committed costs the square of the depth,
	/// and is flagged here at the declared degree 1.
	/// </summary>
	[Fact]
	public void A_nest_of_commits_is_read_in_linear_work()
	{
		const string grammar = """
			trivia = { ' '* }
			Start : @int = t: T & eof => @(t)
			T : @int = '(' & first: T & { (',' & more: T)* } & ')' => @(first + more.Length + 1)
			         | 'x' => @(0)
			parse Start
			""";

		Hold(new CostSubject("commit walk", "a nest of atomic tails, in the engine", grammar + "\n", Entry: "Start", Degree: 1, Direct: false, Pumps: [new CostPump("", "(x, ", "x", ")", "")]));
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

		var report = ParseCostHarness.Read(subject);

		TestContext.Current.SendDiagnosticMessage(report.Describe());

		Assert.Null(report.Refusal);
		Assert.True(
			report.Flagged,
			$"'{name}' is on the list of shapes tolerated as exponential ({reason}), and is no longer flagged: if a fix has landed, " +
			$"remove its entry from ParseCostHarness.Exponential.txt.\n{report.Describe()}");
	}

	/// <summary>Random grammars of rules that stand still and call one another, a few of each seed, read within degree 3.</summary>
	/// <remarks>One seed here, which reads its exponential grammars up to the cap; the slow grid reads eight in both readings.</remarks>
	[Theory]
	[InlineData(2)]
	public void A_random_grammar_of_standing_rules_reads_within_its_degree(int seed)
	{
		var watch = Stopwatch.StartNew();

		var excluded = ParseCostFamilies.HoldRandom("short", seed, direct: true, grammars: 6);

		TestContext.Current.SendDiagnosticMessage($"seed {seed}: left out {excluded} ({watch.Elapsed.TotalSeconds:F1} s)");
	}

	/// <summary>
	/// The whole re-entry grid, marked and counted, by methods and in the engine: run on request
	/// (<c>DOTGRAM_PARSE_COST_GRID=1</c>; <c>=marked</c> for the cycles cut at once only, those with nothing read after
	/// the call back; <c>DOTGRAM_PARSE_COST_GRID_OUT</c> names a file each line is appended to as it is read).
	/// </summary>
	[Fact]
	public void The_whole_reentry_grid_on_request()
	{
		if (Environment.GetEnvironmentVariable("DOTGRAM_PARSE_COST_GRID") is not { } asked)
			return;

		var lines = new List<string>();
		var wrong = new List<string>();
		var path  = Environment.GetEnvironmentVariable("DOTGRAM_PARSE_COST_GRID_OUT");

		for (var at = 0; at < Grid.Count; at++)
			foreach (var direct in new[] { true, false })
			{
				if (asked == "marked" && !System.Text.RegularExpressions.Regex.IsMatch(Grid[at], @"& A( \||\n)"))
					continue;

				var chain  = Chain(Grid[at]);
				var report = ParseCostHarness.Read(new CostSubject("reentry grid", $"grid #{at}", Grid[at], Degree: chain ? Degree(Grid[at]) : 3, Direct: direct, Unchained: !chain));

				lines.Add(string.Create(CultureInfo.InvariantCulture,
					$"#{at} {(direct ? "methods" : "engine")} {(chain ? "chain" : Control(Grid[at]) ? "control" : "other")} " +
					$"{(report.Refusal is not null ? "unread" : report.Flagged ? "FLAGGED" : "ok")} {report.Exponent:F2} | {Grid[at].Replace("\n", " / ", StringComparison.Ordinal)}"));

				if (path is not null)
					System.IO.File.AppendAllText(path, lines[^1] + "\n" + (report.Flagged ? report.Describe() : ""));

				if ((chain || Control(Grid[at])) && report.Flagged != !chain)
					wrong.Add(report.Describe());
			}

		TestContext.Current.SendDiagnosticMessage(string.Join("\n", lines));

		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
	}

	static void Hold(CostSubject subject)
	{
		ParseCostHarness.AssertRefusedByTheChainTest(subject);

		var watch  = Stopwatch.StartNew();
		var report = ParseCostHarness.Read(subject);

		TestContext.Current.SendDiagnosticMessage(report.Describe() + $"  ({watch.Elapsed.TotalMilliseconds:F0} ms with the compile)");

		Assert.Null(report.Refusal);
		Assert.True(
			report.Flagged == subject.Exponential,
			(subject.Exponential ? "A control is not flagged, so the harness does not see what it is for:\n" : "Super-polynomial growth:\n") + report.Describe());
	}
}
