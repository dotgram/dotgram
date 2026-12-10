using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What listing the strings a side of <c>when A is B</c> accepts costs, and that spelling each rule
/// once a walk changes no answer.
/// </summary>
public sealed class SpellingWalkTests
{
	/// <summary>
	/// Rules each calling the next twice are spelled once a rule, and a string too long to list is
	/// not written down.
	/// </summary>
	/// <remarks>
	/// <c>R0 = R1 &amp; R1</c> and so on down spells one string, twice as long a level, and was spelled
	/// again from both calls: twenty-six levels took the generator a minute and most of a gigabyte.
	/// Counted, not timed: the bytes normalizing the grammar allocates.
	/// </remarks>
	[Fact]
	public void Rules_calling_the_next_twice_are_spelled_once_each()
	{
		var counts = new List<(int Levels, long Bytes)>();

		DeterminismWalkTests.Graph(Ladder(2));

		// Asked before the next size is normalized, so that a walk exponential in the levels fails
		// at 16, not hangs at 32.
		foreach (var levels in new[] { 4, 8, 16, 32 })
		{
			var before = GC.GetAllocatedBytesForCurrentThread();

			DeterminismWalkTests.Graph(Ladder(levels));

			var bytes = GC.GetAllocatedBytesForCurrentThread() - before;

			counts.Add((levels, bytes));

			TestContext.Current.SendDiagnosticMessage($"L={levels}: {bytes:N0} bytes");

			if (counts.Count > 1)
				Assert.True(
					bytes <= 4 * counts[^2].Bytes,
					$"L={levels}: {bytes:N0} bytes against {counts[^2].Bytes:N0} at L={counts[^2].Levels}");
		}
	}

	/// <summary>
	/// A condition is answered as listing every string of each side again from every call, written
	/// out here over the grammar's own text, would answer it: over random grammars whose rules call
	/// each other freely, so that some of them reach themselves. No literal is one character: a
	/// choice of those is a set of characters by the time the condition is asked, and not listed.
	/// </summary>
	/// <remarks>
	/// What is read is the parser's: <c>"xq"</c> stands on <c>A is B</c> and <c>"yq"</c> on <c>A is
	/// not B</c>, so a condition that holds keeps the first, one that does not keeps the second, and
	/// one that cannot be answered keeps both, as though it held either way.
	/// </remarks>
	[Fact]
	public void Spelling_each_rule_once_changes_no_answer()
	{
		var tally = new Tally();

		for (var seed = 0; seed < 1500; seed++)
			Compare(new Random(seed), tally);

		TestContext.Current.SendDiagnosticMessage(
			$"{tally.Grammars} grammars ({tally.Unread} not read), {tally.Met} met, {tally.Apart} apart, {tally.Unknown} not known");

		Assert.True(tally.Differences.Count == 0, string.Join("\n\n", tally.Differences.Take(3)));
		Assert.True(tally.Grammars > 1_000, $"{tally.Grammars} grammars");
		Assert.True(tally.Met > 100 && tally.Apart > 100 && tally.Unknown > 100, $"{tally.Met} met, {tally.Apart} apart, {tally.Unknown} not known");
	}

	sealed class Tally
	{
		public int Grammars;
		public int Unread;
		public int Met;
		public int Apart;
		public int Unknown;
		public readonly List<string> Differences = [];
	}

	/// <summary>A side as written: a literal, a rule's number, or a sequence or a choice of sides.</summary>
	abstract record Side
	{
		public sealed record Literal(string Text) : Side;
		public sealed record Call(int Rule) : Side;
		public sealed record Sequence(Side[] Parts) : Side;
		public sealed record Choice(Side[] Alternatives) : Side;
	}

	static void Compare(Random random, Tally tally)
	{
		var rules = new Side[random.Next(2, 7)];

		for (var rule = 0; rule < rules.Length; rule++)
			rules[rule] = Choice(random, rule, rules.Length, 2);

		var left  = random.Next(rules.Length);
		var right = random.Next(4) == 0 ? (Side)new Side.Literal("ab") : new Side.Call(random.Next(rules.Length));
		var text  = new StringBuilder();

		for (var rule = 0; rule < rules.Length; rule++)
			text.Append($"R{rule} = {Written(rules[rule])}\n");

		text.Append($"Start = \"xq\" & when R{left} is {Written(right)} | \"yq\" & when R{left} is not {Written(right)} | \"zq\"\n");
		text.Append("parse Start");

		var ours     = Reference(new Side.Call(left), rules, []);
		var theirs   = Reference(right, rules, []);
		var expected = ours is null || theirs is null ? (bool?)null : ours.Intersect(theirs).Any();

		RecognitionGraph graph;

		try
		{
			graph = DeterminismWalkTests.Graph(text.ToString());
		}
		catch (Exception)
		{
			tally.Unread++;

			return;
		}

		tally.Grammars++;

		var start  = graph.Bodies[graph.Rules.First(static one => one.Name == "Start")].ToString();
		var holds  = start.Contains("xq");
		var fails  = start.Contains("yq");
		var answer = holds && fails ? (bool?)null : holds;

		switch (answer)
		{
			case null:  tally.Unknown++; break;
			case true:  tally.Met++;     break;
			case false: tally.Apart++;   break;
		}

		if ((!holds && !fails || answer != expected) && tally.Differences.Count < 20)
			tally.Differences.Add($"{answer}, listed again from every call {expected}: {start}\n{text}");
	}

	/// <summary>
	/// A choice in rule <paramref name="rule"/>, whose calls go mostly to the rules after it, so that
	/// most sides are lists, and now and then to any, so that some reach themselves.
	/// </summary>
	static Side Choice(Random random, int rule, int rules, int depth)
	{
		var alternatives = new Side[random.Next(1, 4)];

		for (var at = 0; at < alternatives.Length; at++)
		{
			var parts = new Side[random.Next(1, 4)];

			for (var part = 0; part < parts.Length; part++)
				parts[part] = random.Next(depth > 0 ? 8 : 6) switch
				{
					0 or 1 => new Side.Call(rule + 1 < rules && random.Next(6) > 0 ? random.Next(rule + 1, rules) : random.Next(rules)),
					2      => new Side.Literal("aa"),
					3      => new Side.Literal("bab"),
					4      => new Side.Literal("ab"),
					5      => new Side.Literal("ba"),
					_      => Choice(random, rule, rules, depth - 1),
				};

			alternatives[at] = new Side.Sequence(parts);
		}

		return new Side.Choice(alternatives);
	}

	static string Written(Side side)
	{
		return side switch
		{
			Side.Literal(var text)           => $"\"{text}\"",
			Side.Call(var rule)              => $"R{rule}",
			Side.Sequence(var parts)         => string.Join(" & ", parts.Select(Written)),
			Side.Choice(var alternatives)    => $"({string.Join(" | ", alternatives.Select(Written))})",
			_                                => throw new InvalidOperationException(),
		};
	}

	/// <summary>
	/// Every string a side accepts, listed again from every call, a rule met again on the path down
	/// not listable; null where they are not a list of at most 4,096 (with repeats, as the compiler
	/// counts them).
	/// </summary>
	static List<string>? Reference(Side side, Side[] rules, HashSet<int> path)
	{
		switch (side)
		{
			case Side.Literal(var text):
				return [text];

			case Side.Call(var rule):
			{
				if (!path.Add(rule))
					return null;

				var found = Reference(rules[rule], rules, path);

				path.Remove(rule);

				return found;
			}

			case Side.Sequence(var parts):
			{
				var all = new List<string> { "" };

				foreach (var part in parts)
				{
					if (Reference(part, rules, path) is not { } some || all.Count * (long)some.Count > 4096)
						return null;

					all = [.. from head in all from tail in some select head + tail];
				}

				return all;
			}

			case Side.Choice(var alternatives):
			{
				var all = new List<string>();

				foreach (var alternative in alternatives)
				{
					if (Reference(alternative, rules, path) is not { } some)
						return null;

					all.AddRange(some);

					if (all.Count > 4096)
						return null;
				}

				return all;
			}

			default:
				throw new InvalidOperationException();
		}
	}

	/// <summary><c>R0 = R1 &amp; R1</c> and so on down to <c>'a'</c>, asked whether it is <c>"aa"</c>.</summary>
	static string Ladder(int levels)
	{
		var text = new StringBuilder();

		for (var level = 0; level < levels; level++)
			text.Append($"R{level} = R{level + 1} & R{level + 1}\n");

		text.Append($"R{levels} = 'a'\n");
		text.Append("Start = \"xq\" & when R0 is \"aa\" | \"zq\"\n");
		text.Append("parse Start");

		return text.ToString();
	}
}
