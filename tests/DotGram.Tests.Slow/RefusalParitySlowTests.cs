using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The refusal-parity matrix at full depth: the web package read over every input of the review harness, with every buffer
/// size and the tables on and off; the other packages over more of their inputs; and grammars nobody wrote over many more
/// seeds. DotGram.Tests runs a spread of each.
/// </summary>
/// <remarks>
/// What is asserted is what the spread asserts: the outcome, the place and the value one everywhere (and, for the
/// grammars nobody wrote, the model's), and the counts as the ratchet holds them under the scopes <c>slow</c>,
/// <c>packages slow</c> and <c>exhaustive slow</c>.
/// </remarks>
public sealed class RefusalParitySlowTests
{
	static readonly (bool Prefix, bool Words)[] Tables = [(true, true), (false, true), (true, false), (false, false)];

	[Fact]
	public void The_web_publications_answer_alike_on_every_machine_form_and_table()
	{
		var builds = new List<RefusalParityMatrix.Build>();

		foreach (var machine in RefusalParityMatrix.Machines)
			foreach (var (prefix, words) in Tables)
				builds.Add(RefusalParityMatrix.Package(Path.Combine("src", "DotGram.Web"), machine, prefix, words));

		var entries = RefusalParity.Web.Select(static one => new RefusalParityCorpus.Entry(one.Host, one.Method, one.Seeds)).ToList();
		var result  = RefusalParityCorpus.Read("slow", builds, entries, most: 5000, bufferSizes: [null, 1, 2, 3]);

		Held(result, "slow");
	}

	/// <summary>
	/// Every publication of the packages beside the web one, every form, every buffer size, with the tables as they ship:
	/// each package is compiled six times over (three machines, as it ships and over characters), and the SQL package's
	/// compilations are the slowest there are.
	/// </summary>
	[Fact]
	public void The_other_packages_answer_alike_on_every_machine_and_form()
	{
		var result = RefusalParityCorpus.ReadPackages("packages slow", RefusalParity.Packages, [(true, true)], most: 1500, [null, 1, 2, 3]);

		Held(result, "packages slow");
	}

	[Fact]
	public void Grammars_nobody_wrote_answer_as_the_model_on_every_short_input_and_table()
	{
		var result = RefusalParityCorpus.Empty();

		for (var seed = 1; seed <= 12; seed++)
			result = RefusalParityExhaustive.Sweep("exhaustive slow", seed, draws: 10, Tables, [null, 1, 2, 3], longest: 5, result);

		Held(result, "exhaustive slow");
	}

	/// <summary>What both assert, and the counts written to <c>CENSUS_REPORT</c> where it is set.</summary>
	static void Held(RefusalParityCorpus.Result result, string scope)
	{
		if (RefusalParity.ReportDirectory() is { } directory)
		{
			File.WriteAllLines(Path.Combine(directory, $"RefusalParity.ratchet.{scope.Replace(' ', '-')}.tsv"), RefusalParityCorpus.Lines(result.Counts));
			File.WriteAllLines(Path.Combine(directory, $"refusal-matrix-rows.{scope.Replace(' ', '-')}.tsv"), result.Rows);
		}

		TestContext.Current.TestOutputHelper?.WriteLine($"{result.Cells} cells");

		Assert.True(result.Cells > 0);
		Assert.True(result.Broken.Count == 0, string.Join("\n", result.Broken));

		var moved = RefusalParityCorpus.Moved(result.Counts);

		Assert.True(moved.Count == 0, string.Join("\n", moved));
	}
}
