using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What a walk for the characters a reading can end with (<see cref="Determinism.Last(Node, RecognitionGraph)"/>)
/// costs, and that keeping a rule's answer wherever it was met changes no answer.
/// </summary>
public sealed class EndingWalkTests
{
	/// <summary>
	/// Rules each calling the next in two alternatives are read once a rule, not twice the depth's
	/// power times.
	/// </summary>
	/// <remarks>
	/// The shape a run under <c>wordboundary</c> asks of: what the part before the run ends with.
	/// Twenty-four levels took the generator half a minute and gigabytes. Counted, not timed: the
	/// rules whose bodies the walk read.
	/// </remarks>
	[Fact]
	public void Rules_calling_the_next_twice_are_read_once_each()
	{
		var counts = new List<(int Levels, int Walked)>();

		// Asked before the next size is walked, so that a walk exponential in the levels fails at 8,
		// not hangs at 32.
		foreach (var levels in new[] { 4, 8, 16, 32 })
		{
			var graph = DeterminismWalkTests.Graph(Ladder(levels));
			var start = graph.Rules.First(static one => one.Name == "R0");
			var ends  = Determinism.Last(new Node.Call(start, []), graph, out var walked);

			Assert.NotNull(ends);

			counts.Add((levels, walked));

			TestContext.Current.SendDiagnosticMessage($"L={levels}: {walked} rules read");

			if (counts.Count > 1)
				Assert.True(
					walked <= 4 * counts[^2].Walked,
					$"L={levels}: {walked} rules read against {counts[^2].Walked} at L={counts[^2].Levels}");
		}

		Assert.True(counts[^1].Walked <= 32 + 4, $"{counts[^1].Walked} rules read for 32 levels");
	}

	/// <summary>
	/// The walk answers as one that remembers only its path down would, over random grammars and
	/// every grammar in the repository, each node asked in turn of one graph so that later questions
	/// read the answers earlier ones kept.
	/// </summary>
	[Fact]
	public void Keeping_each_rules_answer_changes_no_answer()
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
			$"{tally.Grammars} grammars ({tally.Unread} not read), {tally.Known} known, {tally.Unknown} not known");

		Assert.Empty(tally.Differences);
		Assert.True(tally.Grammars > 400, $"{tally.Grammars} grammars");
		Assert.True(tally.Known > 1_000 && tally.Unknown > 1_000, $"{tally.Known} known, {tally.Unknown} not known");
	}

	sealed class Tally
	{
		public int Grammars;
		public int Unread;
		public int Known;
		public int Unknown;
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

		foreach (var rule in graph.Rules.ToList())
		{
			if (!graph.Bodies.TryGetValue(rule, out var body))
				continue;

			foreach (var node in NodeWalk.Descendants(new Node.Call(rule, [])).Concat(NodeWalk.Descendants(body)))
			{
				var answer   = Determinism.Last(node, graph);
				var expected = Reference(node, graph, []);

				if (answer is null)
					tally.Unknown++;
				else
					tally.Known++;

				if (!Same(answer, expected) && tally.Differences.Count < 20)
					tally.Differences.Add($"{rule.Name}: {node}: {answer}, the path alone {expected}\n{text}");
			}
		}
	}

	static bool Same(FirstSets.First? one, FirstSets.First? other)
	{
		return one is null ? other is null : other is not null && FirstSets.Same(one, other);
	}

	/// <summary>The walk as it was when it remembered only its path, and kept nothing.</summary>
	static FirstSets.First? Reference(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		if (graph.Recoveries.ContainsKey(node))
			return null;

		switch (node)
		{
			case Node.Element element:
			{
				var set = FirstSets.OfElement(element);

				return set.IsKnown ? set : null;
			}

			case Node.Literal { Text.Length: > 0 } literal:
				return FirstSets.Of(new Node.Literal(literal.Text.Substring(literal.Text.Length - 1)) { IgnoreCase = literal.IgnoreCase }, graph);

			case Node.Call(var rule, { Count: 0 }):
			{
				if (!seen.Add(rule) || !graph.Bodies.TryGetValue(rule, out var body))
					return null;

				var ends = Reference(body, graph, seen);

				seen.Remove(rule);

				return ends;
			}

			case Node.Sequence(var parts):
			{
				for (var i = parts.Count - 1; i >= 0; i--)
				{
					if (parts[i] is Node.Empty or Node.Guard or Node.Lookahead or Node.Behind or Node.Glue or Node.Reading)
						continue;

					return FirstSets.Nullable(parts[i], graph) ? null : Reference(parts[i], graph, seen);
				}

				return null;
			}

			case Node.Choice { Selection: null } choice:
			{
				var ends = FirstSets.First.None;

				foreach (var alternative in choice.Nodes)
				{
					if (Reference(alternative, graph, seen) is not { } one)
						return null;

					ends = ends.Or(one);
				}

				return ends.IsKnown ? ends : null;
			}

			case Node.Repeat(var body, > 0, _):    return Reference(body, graph, seen);
			case Node.Capture(_, var captured):    return Reference(captured, graph, seen);
			case Node.Construct(var built, _):     return Reference(built, graph, seen);
			case Node.Atomic(var kept):            return Reference(kept, graph, seen);
			case Node.Marked(var kept, _):         return Reference(kept, graph, seen);
			case Node.Bind(_, var bound, _):       return Reference(bound, graph, seen);

			default:
				return null;
		}
	}

	/// <summary>
	/// <c>R0 = 'q' &amp; R1 | 'r' &amp; R1</c> and so on down, over a run that may bracket the whole again.
	/// </summary>
	static string Ladder(int levels)
	{
		var text = new StringBuilder("wordboundary = ['a'..'z']\n");

		for (var level = 0; level < levels; level++)
			text.Append($"R{level} = 'q' & R{level + 1} | 'r' & R{level + 1}\n");

		text.Append($"R{levels} = ['a'..'z']+ | '(' & S & ')'\n");
		text.Append("S = R0 & ['a'..'z']* & \"if\" & ';'\n");
		text.Append("parse S");

		return text.ToString();
	}
}
