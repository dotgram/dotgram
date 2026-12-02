using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A diamond of rules — each a choice of two that call the one below — read as the only way into a
/// recursive rule: the shared-recursion analysis (<see cref="SharedRecursion"/>) costs a step count
/// that grows with the diamond's levels and not with the power of them, and asks a grammar of
/// sixteen levels in well under a second.
/// </summary>
/// <remarks>
/// An author writes such a diamond by refactoring a choice of equivalent alternatives into rules of
/// its own. Every path down the diamond reaches the same letters with the same rest of the reading,
/// so the analysis that listed each path's letter once per path read 2^n copies of one letter, and
/// compared every copy on one side with every copy on the other: sixteen levels did not finish in a
/// quarter of an hour. Held by the steps the analysis reports (<see cref="SharedRecursion.Result.Work"/>),
/// which a loaded runner does not move, and by the least of a few analyses of the deepest grammar.
/// </remarks>
[Collection(typeof(Alone))]
public sealed class SharedRecursionDiamondTests(ITestOutputHelper output)
{
	static readonly int[] Levels = [4, 6, 8, 10, 12, 14, 16];

	/// <summary>The shapes: a name, and the grammar of a diamond of the given levels.</summary>
	public static TheoryData<string> Shapes { get; } = new()
	{
		"complement",
		"letters",
		"unequal arms",
		"under +",
	};

	/// <summary>
	/// The grammar: <c>B0</c> the body, <c>Bk = B(k-1) | B(k-1)</c> up to the given level, and a
	/// recursive rule whose second alternative reads the top of the diamond.
	/// </summary>
	static string Grammar(string shape, int levels)
	{
		var text = new StringBuilder();

		text.Append(shape == "letters" ? "B0 = 'a' | 'b'\n" : "B0 = [^ ';']\n");

		for (var level = 1; level <= levels; level++)
		{
			// Two arms that read the same text through a different number of calls.
			if (shape == "unequal arms")
				text.Append(CultureInfo.InvariantCulture, $"B{level} = B{level - 1} | C{level}\nC{level} = B{level - 1}\n");
			else
				text.Append(CultureInfo.InvariantCulture, $"B{level} = B{level - 1} | B{level - 1}\n");
		}

		var loop = shape == "under +" ? "+" : "*";

		text.Append(CultureInfo.InvariantCulture, $"R = '(' & R & ')' | B{levels}{loop} & ';'\nStart = R & eof\nparse Start\n");

		return text.ToString();
	}

	static SharedRecursion.Result Check(string grammar)
	{
		var parsed = GramCompiler.Read(grammar, RoslynCSharpScanner.Instance);

		Assert.DoesNotContain(parsed.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var model = GrammarBinder.Bind(parsed.File, null, grammar.Length);
		var graph = GrammarNormalizer.Normalize(model, scanner: RoslynCSharpScanner.Instance);

		Assert.DoesNotContain(graph.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return SharedRecursion.Check(graph, null);
	}

	/// <summary>
	/// The steps grow by a constant a level: what the last two levels add is at most what the two
	/// before them did, and a little more for a constant that creeps. A count that doubled every
	/// level was the defect.
	/// </summary>
	[Theory]
	[MemberData(nameof(Shapes))]
	public void Ladder(string shape)
	{
		var counts = new List<long>();
		var line   = new StringBuilder($"  {shape}:");
		var found  = new List<string>();

		foreach (var levels in Levels)
		{
			var result = Check(Grammar(shape, levels));

			counts.Add(result.Work);
			found.Add(string.Join("; ", result.Found.Select(SharedRecursion.Describe)));
			line.Append(CultureInfo.InvariantCulture, $" {levels}: {result.Work}");
		}

		output.WriteLine(line.ToString());

		// What the analysis tells does not depend on how deep the diamond is.
		Assert.Single(found.Distinct(StringComparer.Ordinal));

		var last   = counts[^1] - counts[^2];
		var before = counts[^2] - counts[^3];

		Assert.True(last <= 1.5 * before + 50, $"{shape}: the last two levels add {last} steps where the two before added {before}: {line}");
	}

	/// <summary>The deepest grammar of each shape is analysed in under a second: the least of three.</summary>
	[Theory]
	[MemberData(nameof(Shapes))]
	public void Analysed(string shape)
	{
		var grammar = Grammar(shape, Levels[^1]);
		var least   = double.MaxValue;

		for (var run = 0; run < 3; run++)
		{
			var watch = Stopwatch.StartNew();

			Check(grammar);

			least = Math.Min(least, watch.Elapsed.TotalMilliseconds);
		}

		output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {shape}, {Levels[^1]} levels: {least:F0} ms"));

		Assert.True(least < 1000, $"{shape}: a diamond of {Levels[^1]} levels took {least:F0} ms to analyse at the least of three.");
	}
}
