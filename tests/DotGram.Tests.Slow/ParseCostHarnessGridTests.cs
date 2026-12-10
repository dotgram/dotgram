using System;
using System.Collections.Generic;
using System.Linq;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The cost harness (<see cref="ParseCostHarness"/>) over the larger grid: random grammars of rules that stand still and
/// call one another, many seeds of them, by methods and in the engine; the written shapes and their controls in both
/// readings; and every shape tolerated as exponential, in both readings, still flagged.
/// </summary>
/// <remarks>
/// <c>DotGram.Tests</c> holds a short grid of each family on every run, and the whole re-entry grid on request, since
/// that grid is enumerated there. A failure names the seed, the grammar, the pump, the variant and the counts of every rung.
/// </remarks>
public sealed class ParseCostHarnessGridTests
{
	public static TheoryData<int, bool> Seeds()
	{
		var data = new TheoryData<int, bool>();

		foreach (var direct in new[] { true, false })
			for (var seed = 1; seed <= 8; seed++)
				data.Add(seed, direct);

		return data;
	}

	/// <summary>Random grammars of rules that stand still and call one another, ten a seed, read within degree 3.</summary>
	[Theory]
	[MemberData(nameof(Seeds))]
	public void A_random_grammar_of_standing_rules_reads_within_its_degree(int seed, bool direct)
	{
		var excluded = ParseCostFamilies.HoldRandom("slow", seed, direct, grammars: 10);

		TestContext.Current.SendDiagnosticMessage($"seed {seed} {(direct ? "methods" : "engine")}: left out {excluded}");
	}

	public static TheoryData<string, bool> Written()
	{
		var data = new TheoryData<string, bool>();

		foreach (var direct in new[] { true, false })
			foreach (var subject in Subjects(direct))
				data.Add(subject.Name, direct);

		return data;
	}

	/// <summary>
	/// The written shapes in both readings, and their controls: a shared prefix over tokens by methods, the controls with
	/// the memos off and the counted rule read on both sides of an operator. The engine keeps no memo of a recursion, and
	/// reads a shared prefix over tokens again for every alternative: that is on the list of tolerated shapes.
	/// </summary>
	static IEnumerable<CostSubject> Subjects(bool direct)
	{
		return ParseCostFamilies.Ambiguous(direct)
			.Concat(direct ? ParseCostFamilies.SharedPrefix(direct) : [])
			.Concat(ParseCostFamilies.SharedPrefixControls(direct))
			.Append(ParseCostFamilies.StandingControl(direct));
	}

	[Theory]
	[MemberData(nameof(Written))]
	public void A_written_shape_is_read_as_it_is_held(string name, bool direct)
	{
		var subject = Subjects(direct).Single(one => one.Name == name);

		ParseCostHarness.AssertRefusedByTheChainTest(subject);

		var report  = ParseCostHarness.Read(subject);

		TestContext.Current.SendDiagnosticMessage(report.Describe());

		Assert.Null(report.Refusal);
		Assert.True(report.Flagged == subject.Exponential, (subject.Exponential ? "Not flagged:\n" : "Super-polynomial growth:\n") + report.Describe());
	}

	public static TheoryData<string, bool> Tolerated()
	{
		var data = new TheoryData<string, bool>();

		foreach (var direct in new[] { true, false })
			foreach (var (subject, _) in ParseCostFamilies.Tolerated(direct))
				data.Add(subject.Name, direct);

		return data;
	}

	/// <summary>Every shape tolerated as exponential still is, in both readings.</summary>
	[Theory]
	[MemberData(nameof(Tolerated))]
	public void A_tolerated_shape_is_still_exponential(string name, bool direct)
	{
		var (subject, reason) = ParseCostFamilies.Tolerated(direct).Single(one => one.Subject.Name == name);

		var report = ParseCostHarness.Read(subject);

		TestContext.Current.SendDiagnosticMessage(report.Describe());

		Assert.Null(report.Refusal);
		Assert.True(
			report.Flagged,
			$"'{name}' is tolerated as exponential ({reason}) and is no longer flagged: if a fix has landed, remove its entry from " +
			$"ParseCostHarness.Exponential.txt.\n{report.Describe()}");
	}
}
