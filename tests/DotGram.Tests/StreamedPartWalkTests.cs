using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What asking whether a streamed part can end in two places costs, and that the walk answers yes
/// wherever a walk down the real ways, a rule standing twice on the path, does.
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
		Counted(Ladder, perLevel: 1);
	}

	/// <summary>
	/// The same ladder with a way back to its top at the bottom, <c>'(' &amp; R0 &amp; ')'</c>: each rule is
	/// asked under what follows the part and under <c>)</c>, and walked once for each, not twice the
	/// depth's power times.
	/// </summary>
	[Fact]
	public void A_ladder_that_calls_back_to_its_top_is_walked_once_a_question()
	{
		Counted(Cycle, perLevel: 2);
	}

	static void Counted(Func<int, string> grammar, int perLevel)
	{
		var counts = new List<(int Levels, int Walked)>();

		// Asked before the next size is walked, so that a walk exponential in the levels fails at 8,
		// not hangs at 32.
		foreach (var levels in new[] { 4, 8, 16, 32 })
		{
			var graph = DeterminismWalkTests.Graph(grammar(levels));
			var start = graph.Rules.First(static one => one.Name == "R0");

			Retention.EndsTwice(new Node.Call(start, []), FollowSets.Continuation.End, graph, null, 0, out var walked, out _);

			counts.Add((levels, walked));

			TestContext.Current.SendDiagnosticMessage($"L={levels}: {walked} rules walked");

			if (counts.Count > 1)
				Assert.True(
					walked <= 4 * counts[^2].Walked,
					$"L={levels}: {walked} rules walked against {counts[^2].Walked} at L={counts[^2].Levels}");
		}

		Assert.True(counts[^1].Walked <= perLevel * (32 + 1), $"{counts[^1].Walked} rules walked for 32 levels");
	}

	/// <summary>
	/// Every yes of a walk that keeps nothing and lets a rule stand twice on its path is
	/// a yes of the walk, over random grammars and the hand-written ones, each rule and each of its
	/// parts asked under several continuations.
	/// </summary>
	/// <remarks>
	/// The reference reads only real ways down, so its yes is a choice that ends twice and can be
	/// reached; the walk answers whether one can. A walk that keyed its memory by less than the whole
	/// question, or cut a rule met again on the path whatever followed it, answers no to some of these.
	/// </remarks>
	[Fact]
	public void The_walk_answers_yes_wherever_an_unfolding_does()
	{
		var tally = new Tally();

		for (var seed = 0; seed < Seeds; seed++)
			Compare(DeterminismWalkTests.Random(new Random(seed), words: false) + "\nparse Start", tally);

		foreach (var text in DeterminismWalkTests.Adversarial())
			Compare(text + "\nparse Start", tally);

		foreach (var levels in new[] { 2, 3, 5 })
		{
			Compare(Ladder(levels), tally);
			Compare(Cycle(levels), tally);
		}

		foreach (var (recursive, unfolded) in Twins)
		{
			Compare(recursive, tally);
			Compare(unfolded, tally);
		}

		TestContext.Current.SendDiagnosticMessage(
			$"{tally.Grammars} grammars ({tally.Unread} not read), {tally.Yes} yes, {tally.No} no, " +
			$"{tally.UnfoldedYes} yes unfolded, {tally.Cut} past the reference's budget, at most {tally.Widest} continuations a rule");

		Assert.Empty(tally.Differences);
		Assert.True(tally.Grammars > Seeds * 2 / 3, $"{tally.Grammars} grammars");
		Assert.True(tally.UnfoldedYes > 1_000 && tally.No > 1_000, $"{tally.UnfoldedYes} yes unfolded, {tally.No} no");
	}

	/// <summary>
	/// A recursive item answers as the same item does with the rule unfolded once into a copy of
	/// itself: the choice inside the recursion is asked under what follows it there.
	/// </summary>
	[Fact]
	public void A_recursive_item_answers_as_its_unfolded_twin()
	{
		foreach (var (recursive, unfolded) in Twins)
		{
			var once  = Streamed(recursive);
			var twice = Streamed(unfolded);

			Assert.NotNull(twice);
			Assert.Equal(twice, once);
		}
	}

	static string? Streamed(string text)
	{
		var graph = DeterminismWalkTests.Graph(text);

		return Retention.StreamedParse(graph, graph.Rules.First(static one => one.Name == "Start"));
	}

	// Enough random grammars to meet every kind of node, few enough for the reference's walks to stay quick.
	const int Seeds = 300;

	// How many times the reference lets a rule stand on its path: twice reaches every continuation a cycle
	// gives a rule once round, which is where a walk keyed by less than the whole question goes wrong.
	const int Unfold = 2;

	const string Item = "Item : @string = R0 => @(\"x\")\nStart : @string[] = Item* & eof\nparse Start stream";

	/// <summary>Recursive items, each beside the same item with the recursion unfolded once.</summary>
	static readonly (string Recursive, string Unfolded)[] Twins =
	[
		// The call back is followed by an optional 'b', which the longer literal reads next.
		(
			"R0 = 'x' & R0 & 'b'? | \"ab\" | \"a\"\n" + Item,
			"R0 = 'x' & Q0 & 'b'? | \"ab\" | \"a\"\nQ0 = 'x' & R0 & 'b'? | \"ab\" | \"a\"\n" + Item
		),
		// The call back stands in parentheses, and the closing one is what the longer literal reads next.
		(
			"R0 = 'x' & R1 & (\"a)\" | \"a\")\nR1 = 'y' | '(' & R0 & ')'\n" + Item,
			"R0 = 'x' & R1 & (\"a)\" | \"a\")\nR1 = 'y' | '(' & Q0 & ')'\nQ0 = 'x' & Q1 & (\"a)\" | \"a\")\nQ1 = 'y' | '(' & R0 & ')'\n" + Item
		),
	];

	sealed class Tally
	{
		public int Grammars;
		public int Unread;
		public int Yes;
		public int No;
		public int UnfoldedYes;
		public int Cut;
		public int Widest;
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
		var made    = new[] { FollowSets.Continuation.All, FollowSets.Continuation.End, Ends(';'), Ends('a'), Ends('x'), Ends(')') };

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
					var answer = Retention.EndsTwice(question, following, graph, seam, 0, out _, out var widest);

					tally.Widest = Math.Max(tally.Widest, widest);

					if (answer)
						tally.Yes++;
					else
						tally.No++;

					bool unfolded;

					try
					{
						unfolded = Retention.EndsTwice(question, following, graph, seam, Unfold, out _, out _);
					}
					catch (OperationCanceledException)
					{
						tally.Cut++;

						continue;
					}

					if (unfolded)
						tally.UnfoldedYes++;

					if (unfolded && !answer && tally.Differences.Count < 20)
						tally.Differences.Add($"{rule.Name}: {question} under {following.Plain}: no, unfolded yes\n{text}");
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
		return Rungs(levels, $"R{levels} = ['c'..'z']* & ['c'..'z']* & ';'\n");
	}

	/// <summary>The same ladder, whose bottom may also go back to its top in parentheses.</summary>
	static string Cycle(int levels)
	{
		return Rungs(levels, $"R{levels} = ['c'..'z']* & ['c'..'z']* & ';' | '(' & R0 & ')'\n");
	}

	static string Rungs(int levels, string bottom)
	{
		var text = new StringBuilder();

		for (var level = 0; level < levels; level++)
			text.Append($"R{level} = 'a' & R{level + 1} | 'b' & R{level + 1}\n");

		text.Append(bottom);
		text.Append(Item);

		return text.ToString();
	}
}
