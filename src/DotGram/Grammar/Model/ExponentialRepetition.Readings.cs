using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// The same letter automaton and product, asked of one reading rather than of a repetition: whether any text is read
/// by it in two ways, however few.
/// </summary>
/// <remarks>
/// <para>
/// A repetition is told only where its ambiguity grows with the run (<see cref="Check(RecognitionGraph, LexicalSplit?, out int)"/>).
/// A rule that comes back to itself where it stands and is read without a memo (<see cref="Reentry"/>) is held to more:
/// each level of it re-reads every reading the level below offers, so any text the levels read in two ways multiplies
/// with the depth. This is that question, put to the reading the caller builds — the rule's cycle unrolled, its
/// recognizers read as standing — with the same letters, the same budgets and the same limit: a text not found is no
/// proof that there is none.
/// </para>
/// </remarks>
static partial class ExponentialRepetition
{
	/// <summary>The shortest text <paramref name="reading"/> reads in two ways, or null where none was found.</summary>
	/// <param name="graph">The grammar over characters.</param>
	/// <param name="rule">The rule the reading stands for: a call to it is one letter.</param>
	/// <param name="reading">What is read, in the graph's nodes.</param>
	/// <param name="past">Whether building or exploring it was past a budget, so that nothing could be said.</param>
	public static string? TwoReadings(RecognitionGraph graph, RuleSymbol rule, Node reading, out bool past)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		past = false;

		var seams = new HashSet<RuleSymbol>();

		foreach (var woven in graph.Trivia.Values)
			if (woven is Node.Call(var called, _))
				seams.Add(called);

		var context   = new Context(graph, null, seams);
		var automaton = new Automaton(context, rule);

		Fragment fragment;

		try
		{
			fragment = automaton.Of(reading);
		}
		catch (Exhausted)
		{
			past = true;

			return null;
		}

		if (automaton.Letters.Count > Longest)
		{
			past = true;

			return null;
		}

		// Nothing at all, read two ways: no letter tells them apart.
		if (fragment.Empty.Sum(static route => route.Ways) > 1)
			return "nothing";

		var product = new Product(automaton, fragment, context);

		if (!product.Explore())
		{
			past = true;

			return null;
		}

		return product.TwoPaths();
	}

	sealed partial class Product
	{
		/// <summary>
		/// The shortest text read from the start to an end on two different paths, or on one edge the automaton offers
		/// twice; null where there is none.
		/// </summary>
		public string? TwoPaths()
		{
			// A path through the pairs, with whether its two readings have parted yet.
			var count   = _pairs.Count;
			var parent  = new int[2 * count];
			var seen    = new bool[2 * count];
			var pending = new Queue<int>();

			seen[0]   = true;
			parent[0] = -1;
			pending.Enqueue(0);

			while (pending.Count > 0)
			{
				var state        = pending.Dequeue();
				var at           = state % count;
				var apart        = state >= count;

				var (one, other) = _pairs[at];

				if (apart && _final[one] && _final[other])
					return Spelled(state, parent);

				foreach (var (to, both) in _edges[at])
				{
					var parted = apart || both || _pairs[to].One != _pairs[to].Other;
					var next   = to + (parted ? count : 0);

					if (seen[next])
						continue;

					seen[next]   = true;
					parent[next] = state;
					pending.Enqueue(next);
				}
			}

			return null;
		}
	}
}
