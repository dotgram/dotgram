using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The fixed point of what may follow each rule (<see cref="FollowSets.Of"/>) ends, and in few walks.
/// </summary>
/// <remarks>
/// <para>
/// It did not end on five lines: <c>wordboundary</c>, a look at a recursive rule, and a word literal
/// after the call back. The literal tells the rule it follows what it begins with behind a word; the
/// join of that with a follow that may begin with anything forgets it, and the order the walk stops
/// by still found it news, so the rule was walked again, and again, and memory grew with every round.
/// The order is now the one the join climbs (<see cref="FollowSets.Continuation.Covers"/>).
/// </para>
/// <para>
/// The grammars are the one reported and the ways found to reach the same place: anything after the
/// rule through a positive look, an atomic group, a <c>find</c>, a repetition, two calls back, an
/// optional call, a keyword of two letters. Each of them ran without end before.
/// </para>
/// </remarks>
public sealed class FollowSetsFixpointTests
{
	const string Word = "wordboundary = ['a'..'z'] | ['0'..'9'] | '_'\n";

	/// <summary>How long one grammar may take to be normalized: milliseconds, where the runaway never came back.</summary>
	static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

	public static TheoryData<string, string> Grammars { get; } = new()
	{
		{ "reported", Word + "Start = ?!Y & 'z'\nY = '(' & Y & 'x' | 'n'\nparse Start\n" },
		{ "positive look", Word + "Start = ?=Y & 'z'\nY = '(' & Y & 'x' | 'n'\nparse Start\n" },
		{ "atomic group", Word + "Start = { Y } & 'z'\nY = '(' & Y & 'x' | 'n'\nparse Start\n" },
		{ "find", Word + "Start = Y\nY = '(' & Y & 'x' | 'n'\nfind Start\n" },
		{ "repetition", Word + "Start = ?!Y & 'z'\nY = ('(' & Y & 'x')* & 'n'\nparse Start\n" },
		{ "two calls back", Word + "Start = ?!Y & 'z'\nY = '(' & Y & 'x' & 'y' | '(' & Y & 'w' | 'n'\nparse Start\n" },
		{ "optional call", Word + "Start = ?!Y & 'z'\nY = '(' & Y? & 'x' | 'n'\nparse Start\n" },
		{ "keyword", "wordboundary = ['a'..'z']\nStart = ?!Y & 'z'\nY = '(' & Y & \"if\" | 'n'\nparse Start\n" },
	};

	/// <summary>
	/// Each body is walked once, and once more for each time its follow grows; these grow once or twice.
	/// Three walks a rule is far above what they take and far below what a runaway takes in a moment.
	/// </summary>
	[Theory]
	[MemberData(nameof(Grammars))]
	public void The_follow_of_a_recursive_rule_settles(string name, string grammar)
	{
		var settled = Settled(name, grammar);

		Assert.InRange(settled.FollowWalks, settled.Rules.Count, 3 * settled.Rules.Count);
	}

	/// <summary>
	/// The order the walk stops by and the join it grows by agree: the join covers both of what it
	/// joins, so a continuation that a join leaves as it was covers what was joined to it.
	/// Over continuations built as the analysis builds them, the narrowing behind a word among them.
	/// </summary>
	[Fact]
	public void The_order_is_the_one_the_join_climbs()
	{
		var pool = Continuations();

		foreach (var one in pool)
			foreach (var other in pool)
			{
				var joined = one.Or(other);

				Assert.True(one.Covers(one));
				Assert.True(joined.Covers(one), "the join does not cover its left operand");
				Assert.True(joined.Covers(other), "the join does not cover its right operand");

				if (joined.Covers(one) && one.Covers(joined))
					Assert.True(one.Covers(other), "a join that changes nothing, and a contribution not covered");
			}
	}

	static List<FollowSets.Continuation> Continuations()
	{
		FirstSets.First[] sets =
		[
			FirstSets.First.None,
			FirstSets.First.All,
			FirstSets.First.End,
			FirstSets.First.Stop,
			Chars('x', 'x'),
			Chars('a', 'z'),
			Chars('0', '9'),
			Chars('x', 'x').Or(FirstSets.First.Stop),
			Chars('a', 'z').Or(FirstSets.First.End),
		];

		FirstSets.First[] behind = [Chars('a', 'z'), Chars('0', '9'), Chars('a', 'z').Or(Chars('0', '9'))];
		FollowSets.Lead[]  leads  = [FollowSets.Lead.Unknown, FollowSets.Lead.Nothing, FollowSets.Lead.Ending, FollowSets.Lead.Reading("x")];

		var surfaces = new List<FollowSets.Continuation>();

		foreach (var plain in sets)
			foreach (var lead in leads)
			{
				var surface = new FollowSets.Continuation(plain, plain, lead);

				surfaces.Add(surface);

				foreach (var before in behind)
				{
					surfaces.Add(surface.NarrowedBehind(FirstSets.First.None, before));
					surfaces.Add(surface.NarrowedBehind(Chars('x', 'x'), before));
				}
			}

		var all = new List<FollowSets.Continuation>(surfaces);

		// A view on a few of them, as a look's seal and a positional parse give one.
		for (var at = 0; at < surfaces.Count; at += 7)
		{
			all.Add(surfaces[at] with { View = new FollowSets.Split(FollowSets.Continuation.Stop) });
			all.Add(surfaces[at] with { View = new FollowSets.Split(surfaces[(at * 3 + 1) % surfaces.Count]) });
		}

		return all;
	}

	static FirstSets.First Chars(char from, char to)
	{
		return FirstSets.First.Chars([new CharRange(from, to)]);
	}

	/// <summary>The grammar normalized and its follow worked out, on a thread of its own so that a runaway fails the test rather than hanging it.</summary>
	static RecognitionGraph Settled(string name, string grammar)
	{
		var work = Task.Factory.StartNew(
			() =>
			{
				var graph = Normalized(grammar);

				FollowSets.Of(graph);

				return graph;
			},
			TaskCreationOptions.LongRunning);

		Assert.True(work.Wait(Budget), $"{name}: no answer in {Budget.TotalSeconds} s\n\n{grammar}");

		return work.Result;
	}

	static RecognitionGraph Normalized(string grammar)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(GramParser.Parse(GramLexer.Tokenize(grammar, RoslynCSharpScanner.Instance)).File));
	}
}
