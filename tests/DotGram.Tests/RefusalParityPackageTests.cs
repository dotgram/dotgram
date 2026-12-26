using System;
using System.IO;
using System.Linq;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The packages beside the web one in the refusal-parity matrix: a class of its own, so that their compilations run beside
/// the web package's rather than after them.
/// </summary>
public sealed class RefusalParityPackageTests
{
	/// <summary>
	/// The smoke entries of the packages beside the web one (<see cref="RefusalParity.Packages"/>) read by every machine
	/// through every form, over a spread of the harness's inputs: the outcome, the place and the value are one everywhere,
	/// and the counts are held by the ratchet under <c>packages</c>. The slow suite reads every entry.
	/// </summary>
	[Fact]
	public void The_other_packages_answer_alike_on_every_machine_and_form()
	{
		var result = RefusalParityCorpus.ReadPackages("packages", RefusalParity.Packages.Where(static one => one.Smoke), [(true, true)], most: 60, [null, 1]);

		if (RefusalParity.ReportDirectory() is { } directory)
		{
			File.WriteAllLines(Path.Combine(directory, "RefusalParity.ratchet.packages.tsv"), RefusalParityCorpus.Lines(result.Counts));
			File.WriteAllLines(Path.Combine(directory, "refusal-matrix-rows.packages.tsv"), result.Rows);
		}

		TestContext.Current.TestOutputHelper?.WriteLine($"{result.Cells} cells");

		Assert.True(result.Cells > 0);
		Assert.True(result.Broken.Count == 0, string.Join("\n", result.Broken));

		var moved = RefusalParityCorpus.Moved(result.Counts);

		Assert.True(moved.Count == 0, string.Join("\n", moved));
	}
}
