using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What asking whether a streamed part can end in two places costs, and that keeping the answers
/// no that met nothing open above them changes no answer.
/// </summary>
public sealed class StreamedPartWalkTests
{
	/// <summary>
	/// Rules each calling the next in two alternatives are walked once a rule, not twice the depth's
	/// power times.
	/// </summary>
	/// <remarks>
	/// Below the ladder a run that has more than one reading, so that the proof of one reading fails
	/// at every level and the walk goes on down: a streamed publication over twenty levels spent
	/// most of the generator's time here. Counted, not timed: the rules whose bodies the walk read.
	/// </remarks>
	[Fact]
	public void Rules_calling_the_next_twice_are_walked_once_each()
	{
		var counts = new List<(int Levels, int Walked)>();

		// Asked before the next size is walked, so that a walk exponential in the levels fails at 8,
		// not hangs at 32.
		foreach (var levels in new[] { 4, 8, 16, 32 })
		{
			var graph = DeterminismWalkTests.Graph(Ladder(levels));
			var start = graph.Rules.First(static one => one.Name == "R0");

			Retention.EndsTwice(new Node.Call(start, []), FollowSets.Continuation.End, graph, null, true, out var walked);

			counts.Add((levels, walked));

			TestContext.Current.SendDiagnosticMessage($"L={levels}: {walked} rules walked");

			if (counts.Count > 1)
				Assert.True(
					walked <= 4 * counts[^2].Walked,
					$"L={levels}: {walked} rules walked against {counts[^2].Walked} at L={counts[^2].Levels}");
		}

		Assert.True(counts[^1].Walked <= 32 + 1, $"{counts[^1].Walked} rules walked for 32 levels");
	}

	/// <summary>
	/// The walk answers as one that remembers only its path down would, over random grammars and the
	/// hand-written ones, each rule and each of its parts asked under several continuations, in turn
	/// of one walk's memory so that later questions read what earlier ones kept.
	/// </summary>
	[Fact]
	public void Keeping_the_answers_no_changes_no_answer()
	{
		var tally = new Tally();

		for (var seed = 0; seed < 600; seed++)
			Compare(DeterminismWalkTests.Random(new Random(seed), words: false) + "\nparse Start", tally);

		foreach (var text in DeterminismWalkTests.Adversarial())
			Compare(text + "\nparse Start", tally);

		foreach (var levels in new[] { 2, 3, 5 })
			Compare(Ladder(levels), tally);

		TestContext.Current.SendDiagnosticMessage(
			$"{tally.Grammars} grammars ({tally.Unread} not read), {tally.Yes} yes, {tally.No} no");

		Assert.Empty(tally.Differences);
		Assert.True(tally.Grammars > 400, $"{tally.Grammars} grammars");
		Assert.True(tally.Yes > 1_000 && tally.No > 1_000, $"{tally.Yes} yes, {tally.No} no");
	}

	sealed class Tally
	{
		public int Grammars;
		public int Unread;
		public int Yes;
		public int No;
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

		var follows = FollowSets.Of(graph);
		var made    = new[] { FollowSets.Continuation.All, FollowSets.Continuation.End, Ends(';'), Ends('a'), Ends('x') };

		foreach (var rule in graph.Rules.ToList())
		{
			if (!graph.Bodies.TryGetValue(rule, out var body))
				continue;

			var continuations = follows.TryGetValue(rule, out var own) ? made.Append(own) : made;
			var seam          = FollowSets.SeamOf(rule, graph);
			var questions     = new List<Node> { new Node.Call(rule, []), body };

			if (body is Node.Sequence(var parts))
				questions.AddRange(parts);

			foreach (var question in questions)
				foreach (var following in continuations)
				{
					var answer   = Retention.EndsTwice(question, following, graph, seam, true,  out _);
					var expected = Retention.EndsTwice(question, following, graph, seam, false, out _);

					if (answer)
						tally.Yes++;
					else
						tally.No++;

					if (answer != expected && tally.Differences.Count < 20)
						tally.Differences.Add($"{rule.Name}: {question} under {following.Plain}: {answer}, the path alone {expected}\n{text}");
				}
		}
	}

	static FollowSets.Continuation Ends(char c)
	{
		var only = FirstSets.First.Chars([new CharRange(c, c)]);

		return new FollowSets.Continuation(only, only);
	}

	/// <summary>
	/// <c>R0 = 'a' &amp; R1 | 'b' &amp; R1</c> and so on down, over two runs of the same letters, which
	/// read <c>cc</c> in three ways.
	/// </summary>
	static string Ladder(int levels)
	{
		var text = new StringBuilder();

		for (var level = 0; level < levels; level++)
			text.Append($"R{level} = 'a' & R{level + 1} | 'b' & R{level + 1}\n");

		text.Append($"R{levels} = ['c'..'z']* & ['c'..'z']* & ';'\n");
		text.Append("Item : @string = R0 => @(\"x\")\n");
		text.Append("Start : @string[] = Item* & eof\n");
		text.Append("parse Start stream");

		return text.ToString();
	}
}
