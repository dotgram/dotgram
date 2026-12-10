using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What gathering the sets a lexical pattern tests costs, and that reading each rule once changes
/// neither the alphabet nor a refusal.
/// </summary>
public sealed class AlphabetWalkTests
{
	/// <summary>
	/// Tokens each calling the next in two alternatives are read once a rule, not twice the depth's
	/// power times.
	/// </summary>
	/// <remarks>
	/// Under <c>Lexical=true</c> twenty-two levels took the generator twenty seconds and over a
	/// gigabyte before the machine they make was found too large to build. Counted, not timed: the
	/// rules whose bodies the walk read.
	/// </remarks>
	[Fact]
	public void Tokens_calling_the_next_twice_are_read_once_each()
	{
		var counts = new List<(int Levels, int Walked)>();

		// Asked before the next size is walked, so that a walk exponential in the levels fails at 8,
		// not hangs at 32.
		foreach (var levels in new[] { 4, 8, 16, 32 })
		{
			var graph    = DeterminismWalkTests.Graph(Ladder(levels));
			var start    = graph.Rules.First(static one => one.Name == "T0");
			var gathered = LexicalAutomaton.Gathers(graph, [new Node.Call(start, [])], true, [], out var atoms, out var walked);

			Assert.True(gathered);
			Assert.NotEmpty(atoms);

			counts.Add((levels, walked));

			TestContext.Current.SendDiagnosticMessage($"L={levels}: {walked} rules read");

			if (counts.Count > 1)
				Assert.True(
					walked <= 4 * counts[^2].Walked,
					$"L={levels}: {walked} rules read against {counts[^2].Walked} at L={counts[^2].Levels}");
		}

		Assert.True(counts[^1].Walked <= 32 + 1, $"{counts[^1].Walked} rules read for 32 levels");
	}

	/// <summary>
	/// The walk gathers the alphabet and refuses as one that reads a rule again wherever it is met,
	/// with the same words, over random grammars and every grammar in the repository: each rule as
	/// a pattern of its own, and all of them as the patterns of one machine.
	/// </summary>
	[Fact]
	public void Reading_each_rule_once_changes_no_alphabet_and_no_refusal()
	{
		var tally = new Tally();

		for (var seed = 0; seed < 600; seed++)
			Compare(DeterminismWalkTests.Random(new Random(seed), words: false) + "\nparse Start", tally);

		foreach (var text in DeterminismWalkTests.Adversarial())
			Compare(text + "\nparse Start", tally);

		var root = SourceRoot.Directory;

		foreach (var path in Directory.EnumerateFiles(root, "*.gram", SearchOption.AllDirectories))
			if (!DeterminismWalkTests.Scratch(root, path))
				Compare(File.ReadAllText(path), tally);

		TestContext.Current.SendDiagnosticMessage(
			$"{tally.Grammars} grammars ({tally.Unread} not read), {tally.Gathered} gathered, {tally.Refused} refused");

		Assert.Empty(tally.Differences);
		Assert.True(tally.Grammars > 400, $"{tally.Grammars} grammars");
		Assert.True(tally.Gathered > 1_000 && tally.Refused > 1_000, $"{tally.Gathered} gathered, {tally.Refused} refused");
	}

	sealed class Tally
	{
		public int Grammars;
		public int Unread;
		public int Gathered;
		public int Refused;
		public readonly List<string> Differences = [];
	}

	static void Compare(string text, Tally tally)
	{
		RecognitionGraph graph;

		try
		{
			graph = DeterminismWalkTests.Graph(text);
		}
		catch (Exception)
		{
			tally.Unread++;

			return;
		}

		tally.Grammars++;

		var calls    = graph.Rules.Where(graph.Bodies.ContainsKey).Select(static rule => (Node)new Node.Call(rule, [])).ToList();
		var patterns = calls.Select(static call => (IReadOnlyList<Node>)[call]).Append(calls);

		foreach (var asked in patterns)
		{
			List<string> blocked = [], expectedBlocked = [];

			var gathered = LexicalAutomaton.Gathers(graph, asked, true,  blocked,         out var atoms,    out _);
			var expected = LexicalAutomaton.Gathers(graph, asked, false, expectedBlocked, out var expAtoms, out _);

			if (gathered)
				tally.Gathered++;
			else
				tally.Refused++;

			// The alphabet of a refused pattern is never built, and the walk stops at the refusal.
			if (gathered == expected && blocked.SequenceEqual(expectedBlocked) && (!gathered || atoms.SequenceEqual(expAtoms)))
				continue;

			if (tally.Differences.Count < 20)
				tally.Differences.Add(
					$"{string.Join(", ", asked)}: {gathered} [{string.Join("; ", blocked)}], read again " +
					$"{expected} [{string.Join("; ", expectedBlocked)}]\n{text}");
		}
	}

	/// <summary><c>T0 = 'a' &amp; T1 | 'b' &amp; T1</c> and so on down, over a run of digits.</summary>
	static string Ladder(int levels)
	{
		var text = new StringBuilder();

		for (var level = 0; level < levels; level++)
			text.Append($"T{level} = 'a' & T{level + 1} | 'b' & T{level + 1}\n");

		text.Append($"T{levels} = ['0'..'9']+\n");
		text.Append("Start = (T0 & ';')* & eof\n");
		text.Append("parse Start");

		return text.ToString();
	}
}
