using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// How much of its matrix a costly test reads: all of it (<c>DOTGRAM_TEST_DEPTH=full</c>, and when the variable is not
/// set) or, at <c>push</c>, a part that still covers every pair of values of its dimensions and moves with the commit.
/// </summary>
/// <remarks>
/// <para>
/// Full is the default, so that a test run by hand — a class filtered to check one's own area — reads everything it
/// was written to read. The continuous integration's push tier and the validation scripts set <c>push</c> explicitly;
/// the nightly run reads everything.
/// </para>
/// <para>
/// <b>What push keeps.</b> A matrix is reduced by covering, not by dropping: every value of every dimension is read at
/// least once, and every pair of values of two dimensions (<see cref="Cells{T}"/>). Which cells cover them is drawn from
/// <c>DOTGRAM_TEST_SEED</c> — the scripts and the workflow set it to the commit — so that a different commit is likely
/// to read different cells; only the nightly run is sure to read them all. A count of inputs, lengths or rounds is cut
/// to its push size (<see cref="Count"/>): the smaller ones, the same on every push, the rest read only at night.
/// </para>
/// <para>
/// <b>What it says.</b> Every reduced test says what it ran — <c>depth push, seed …: n of m cells</c> — in its output
/// and in <c>TestDepth.txt</c> beside the assembly (written afresh by every run), which the workflow prints, so that a
/// green run says what it covered.
/// Set the same <c>DOTGRAM_TEST_SEED</c> and <c>DOTGRAM_TEST_DEPTH=push</c> to read the same cells again.
/// </para>
/// </remarks>
static class TestDepth
{
	/// <summary>Whether every cell is read: anything but <c>push</c>, the default included.</summary>
	public static bool Full { get; } = !string.Equals(Environment.GetEnvironmentVariable("DOTGRAM_TEST_DEPTH"), "push", StringComparison.OrdinalIgnoreCase);

	/// <summary>What the reduced cells are drawn from: <c>DOTGRAM_TEST_SEED</c>, or the commit a workflow checked out.</summary>
	public static string Seed { get; } =
		Environment.GetEnvironmentVariable("DOTGRAM_TEST_SEED") is { Length: > 0 } seed ? seed :
		Environment.GetEnvironmentVariable("GITHUB_SHA") is { Length: > 0 } sha ? sha :
		"local";

	/// <summary>A number drawn from <see cref="Seed"/> for one test, the same in every process that has the same seed.</summary>
	public static int SeedFor(string test)
	{
		// FNV-1a over the text, not string.GetHashCode, which differs between processes.
		var hash = 2166136261u;

		foreach (var one in Encoding.UTF8.GetBytes(Seed + "/" + test))
			hash = (hash ^ one) * 16777619u;

		return (int)(hash & 0x7FFFFFFF);
	}

	/// <summary>The seed a fuzz reads: <paramref name="full"/>, or at push depth one drawn for the commit, so that another commit reads other inputs.</summary>
	public static int SeedOf(string test, int full)
	{
		var seed = Full ? full : 1 + SeedFor(test) % 1_000_000;

		Said(test, $"fuzz seed {seed}");

		return seed;
	}

	/// <summary>
	/// The cells a test reads: all of them at full depth; at push, a part in which every value of every dimension and
	/// every pair of values of two dimensions that some cell has, is had by a cell read.
	/// </summary>
	/// <param name="test">The test's name, which the cells drawn depend on beside the seed, and which the report names.</param>
	/// <param name="cells">Every cell of the matrix, in the order the full depth reads them.</param>
	/// <param name="values">A cell's value in each dimension.</param>
	/// <returns>The cells read, in the order of <paramref name="cells"/>.</returns>
	public static IReadOnlyList<T> Cells<T>(string test, IReadOnlyList<T> cells, Func<T, object?[]> values)
	{
		if (Full)
		{
			Said(test, cells.Count, cells.Count, "cells");

			return cells;
		}

		var described = cells.Select(cell => values(cell).Select(static value => value?.ToString() ?? "null").ToArray()).ToArray();
		var pairs     = new List<HashSet<string>>();
		var open      = new HashSet<string>(StringComparer.Ordinal);

		for (var i = 0; i < described.Length; i++)
		{
			var covered = Covered(described[i]);

			pairs.Add(covered);
			open.UnionWith(covered);
		}

		// The cells in an order the seed draws; each turn takes the first that covers the most still open, so that the
		// cells taken differ from seed to seed wherever the cover lets them.
		var random = new Random(SeedFor(test));
		var order  = Enumerable.Range(0, cells.Count).OrderBy(_ => random.Next()).ToList();
		var taken  = new SortedSet<int>();

		while (open.Count > 0)
		{
			var best = -1;
			var most = 0;

			foreach (var i in order)
			{
				var count = pairs[i].Count(open.Contains);

				if (count > most)
				{
					best = i;
					most = count;
				}
			}

			taken.Add(best);
			open.ExceptWith(pairs[best]);
		}

		Said(test, taken.Count, cells.Count, "cells");

		return [.. taken.Select(i => cells[i])];
	}

	/// <summary>Every value of a cell and every pair of values, each named by its dimensions.</summary>
	static HashSet<string> Covered(string[] values)
	{
		var covered = new HashSet<string>(StringComparer.Ordinal);

		for (var i = 0; i < values.Length; i++)
		{
			// A value can be any text, a grammar's included: the parts of a key are joined by control characters
			// that no value holds, so two different pairs never make the same key.
			covered.Add($"{i}\u0002{values[i]}");

			for (var j = i + 1; j < values.Length; j++)
				covered.Add($"{i}\u0002{values[i]}\u0001{j}\u0002{values[j]}");
		}

		return covered;
	}

	/// <summary>How many inputs, rounds or seeds a test reads: <paramref name="full"/>, or at push <paramref name="push"/>.</summary>
	public static int Count(string test, int full, int push, string what = "inputs")
	{
		var count = Full ? full : Math.Min(full, push);

		Said(test, count, full, what);

		return count;
	}

	/// <summary>
	/// Some of a list: all of it at full depth; at push, <paramref name="push"/> of its items, drawn from the seed and
	/// kept in their order, so that another commit reads others.
	/// </summary>
	public static IReadOnlyList<T> Some<T>(string test, IReadOnlyList<T> items, int push, string what = "cells")
	{
		if (Full || items.Count <= push)
		{
			Said(test, items.Count, items.Count, what);

			return items;
		}

		var random = new Random(SeedFor(test));
		var chosen = Enumerable.Range(0, items.Count).OrderBy(_ => random.Next()).Take(push).Order().ToList();

		Said(test, chosen.Count, items.Count, what);

		return [.. chosen.Select(i => items[i])];
	}

	static readonly HashSet<string> _said = new(StringComparer.Ordinal);

	static bool _begun;

	static void Said(string test, int ran, int of, string what)
	{
		Said(test, $"{ran} of {of} {what}");
	}

	/// <summary>Says once a process what a test reads, in the output of the test running and in <c>TestDepth.txt</c>.</summary>
	static void Said(string test, string what)
	{
		// A grammar can be part of the name: one line each, all the same.
		test = test.Replace("\r", "").Replace("\n", " / ");

		var line = Full
			? $"{test}: depth full: {what}"
			: $"{test}: depth push, seed {Seed}: {what}";

		TestContext.Current.TestOutputHelper?.WriteLine(line);

		lock (_said)
		{
			if (!_said.Add(line))
				return;

			var path = Path.Combine(AppContext.BaseDirectory, "TestDepth.txt");

			// A run's file is its own: what an earlier run read is not left beside it.
			if (!_begun)
			{
				File.Delete(path);

				_begun = true;
			}

			File.AppendAllText(path, line + Environment.NewLine);
		}
	}
}
