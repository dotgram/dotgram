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
		var random = new Random(seed * 7919 + (direct ? 0 : 1));
		var held   = 0;
		var left   = new Dictionary<string, int>(StringComparer.Ordinal);

		// The engine remembers neither the failures nor the successes of a rule: a grammar the reader by methods reads in
		// polynomial work only because it remembers them is exponential there, a class of its own, told and not held.
		var engineOnly = new List<string>();

		for (var round = 0; held < 10 && round < 400; round++)
		{
			var grammar = ParseCostFamilies.Standing(random);
			var why     = ParseCostFamilies.Excluded(grammar);

			if (why is null)
			{
				var subject = new CostSubject("random standing", $"seed {seed}, round {round}", grammar, Entry: "R0", Direct: direct);
				var report  = ParseCostHarness.Read(subject);

				if (report.Refusal is not null)
					why = report.Refusal.StartsWith("nothing", StringComparison.Ordinal) ? "nothing counted" : "no pump";
				else if (report.Flagged && ParseCostFamilies.ExponentialWithoutStanding(subject))
					why = "exponential over characters without standing";
				else if (report.Flagged && !direct && ParseCostHarness.Read(subject with { Direct = true }) is { Refusal: null, Flagged: false })
				{
					why = "exponential in the engine only";
					engineOnly.Add(report.Describe());
				}
				else
				{
					Assert.False(report.Flagged, report.Describe());

					held++;

					continue;
				}
			}

			left[why] = left.GetValueOrDefault(why) + 1;
		}

		TestContext.Current.SendDiagnosticMessage(
			$"seed {seed}: {held} held, left out {string.Join(", ", left.Select(static one => $"{one.Value} {one.Key}"))}" +
			string.Concat(engineOnly.Select(static one => "\n" + one)));

		Assert.Equal(10, held);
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
	/// the memos off and the counted rule read on both sides of an operator. The engine remembers no successes, and reads
	/// a shared prefix over tokens again for every alternative: it is held as exponential there, as a control is.
	/// </summary>
	static IEnumerable<CostSubject> Subjects(bool direct)
	{
		return ParseCostFamilies.Ambiguous(direct)
			.Concat(direct ? ParseCostFamilies.SharedPrefix(direct) : ParseCostFamilies.SharedPrefix(direct).Select(static one => one with { Exponential = true }))
			.Concat(ParseCostFamilies.SharedPrefixControls(direct))
			.Append(ParseCostFamilies.StandingControl(direct));
	}

	[Theory]
	[MemberData(nameof(Written))]
	public void A_written_shape_is_read_as_it_is_held(string name, bool direct)
	{
		var subject = Subjects(direct).Single(one => one.Name == name);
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
		var report            = ParseCostHarness.Read(subject);

		TestContext.Current.SendDiagnosticMessage(report.Describe());

		Assert.Null(report.Refusal);
		Assert.True(
			report.Flagged,
			$"'{name}' is tolerated as exponential ({reason}) and is no longer flagged: if a fix has landed, remove its entry from " +
			$"ParseCostHarness.Exponential.txt.\n{report.Describe()}");
	}
}
