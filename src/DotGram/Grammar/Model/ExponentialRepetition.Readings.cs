using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// The same letter automaton and product, asked of one reading rather than of a repetition: whether any text is read
/// by it in two ways, however few — and asked for a proof.
/// </summary>
/// <remarks>
/// <para>
/// A repetition is told only where its ambiguity grows with the run (<see cref="Check(RecognitionGraph, LexicalSplit?, out int)"/>),
/// and its warning is a search: an opaque letter that reads what another letter reads is not seen to overlap it, so not
/// told is not proved safe. A rule that comes back to itself where it stands and is read without a memo
/// (<see cref="Reentry"/>) is held to more: each level of it re-reads every reading the level below offers, so any text
/// the levels read in two ways multiplies with the depth, and such a rule compiles only where there is none. So this
/// question, put to the reading the caller builds — the rule's cycle unrolled — is answered with every part followed down
/// to the characters it reads (<see cref="Context.Followed"/>): nothing is an opaque letter, and what the build cannot
/// follow, or cannot place, is an answer of its own and no silence.
/// </para>
/// <para>
/// Why "one way" is then a proof. Every part is read as no less than the parser reads of it, so each reading the parser
/// has of a text is a path over that text here, and two readings are two paths. The letters that are not characters are
/// those of what answers once for a place and reads whatever it reads there: a recognizer of the host, and braces, which
/// keep one reading. Two readings of one text walk their paths in step: while every step is a character both read, or
/// such a letter both ask at the same place — which answers both alike — they have read the same so far and stand at a
/// pair of places the product holds. The first step that is neither — one asks such a letter where the other does
/// something else — is what <see cref="Product.Crossed"/> looks for at every pair, and passes over only where what the
/// text can hold there keeps the two apart; with none, the two readings are two paths over one word, and
/// <see cref="Product.TwoPaths"/> finds every such word. The budgets stay: past one, nothing is shown, and the answer
/// says so.
/// </para>
/// </remarks>
static partial class ExponentialRepetition
{
	/// <summary>What the build can show of how a reading reads its texts.</summary>
	public enum Shown
	{
		/// <summary>Every text one way: no word has two paths, and every reading comes to each recognizer as every other does.</summary>
		OneWay,

		/// <summary>Some text in two ways: <see cref="Readings.Witness"/> is the shortest.</summary>
		TwoWays,

		/// <summary>
		/// Nothing, since after <see cref="Readings.Witness"/> one reading may go on with
		/// <see cref="Readings.Recognizer"/>, a recognizer of the host or braces, where another goes on with
		/// <see cref="Readings.Beside"/> (or ends, where that is null): what the one reads there may be what the other
		/// reads.
		/// </summary>
		Crossed,

		/// <summary>Nothing, since <see cref="Readings.Part"/> cannot be followed to the characters it reads.</summary>
		Unfollowed,

		/// <summary>Nothing, since building or exploring the reading was past a budget.</summary>
		Past,
	}

	/// <summary>The answer of <see cref="TwoReadings"/>.</summary>
	/// <param name="Witness">The shortest text read in two ways, or what is read before the place two readings part at.</param>
	/// <param name="Recognizer">What one reading goes on with, which answers once for a place: a recognizer of the host, or braces.</param>
	/// <param name="Beside">What another reading goes on with there; null where it ends.</param>
	/// <param name="Hosted">Whether <paramref name="Recognizer"/> is a recognizer of the host, of which nothing is known, and not braces.</param>
	/// <param name="Part">What could not be followed, as a message says it after "reads".</param>
	/// <param name="Instead">What the author can write in its place.</param>
	public sealed record Readings(
		Shown Shown, string? Witness = null, string? Recognizer = null, string? Beside = null, bool Hosted = false,
		string? Part = null, string? Instead = null);

	/// <summary>
	/// Whether <paramref name="reading"/> reads every text one way, as far as the build can show: the shortest text it
	/// reads in two ways, or what kept the build from showing that there is none.
	/// </summary>
	/// <param name="graph">The grammar over characters.</param>
	/// <param name="rule">The rule the reading stands for: it is not followed into again.</param>
	/// <param name="reading">
	/// What is read, in the graph's nodes. Nothing it calls may come back to a rule whose entries are counted
	/// (<see cref="Reentry"/>): a call is read as the same wherever it is asked again.
	/// </param>
	public static Readings TwoReadings(RecognitionGraph graph, RuleSymbol rule, Node reading)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		var shown = Read(graph, rule, reading, kept: true, out var braces);

		// Braces read as what they hold read no less than they do: where that shows every text read one way, it is
		// shown, though a letter for them could not show it.
		if (braces && shown.Shown is (Shown.TwoWays or Shown.Crossed) && Read(graph, rule, reading, kept: false, out _) is { Shown: Shown.OneWay } held)
			return held;

		return shown;
	}

	/// <summary><see cref="TwoReadings"/> with braces as letters of their own, or as what they hold.</summary>
	/// <param name="braces">Whether any braces were made a letter: whether reading them the other way could differ.</param>
	static Readings Read(RecognitionGraph graph, RuleSymbol rule, Node reading, bool kept, out bool braces)
	{
		var context   = new Context(graph, null, [], followed: true, kept);
		var automaton = new Automaton(context, rule);

		braces = false;

		Fragment fragment;

		try
		{
			fragment = automaton.Of(reading);
		}
		catch (Exhausted)
		{
			return new Readings(Shown.Past);
		}
		catch (Unfollowed unfollowed)
		{
			return new Readings(Shown.Unfollowed, Part: unfollowed.Part, Instead: unfollowed.Instead);
		}

		braces = automaton.Braces > 0;

		if (automaton.Letters.Count > Longest)
			return new Readings(Shown.Past);

		// Nothing at all, read two ways: no letter tells them apart.
		if (fragment.Empty.Sum(static route => route.Ways) > 1)
			return new Readings(Shown.TwoWays, "nothing");

		var product = new Product(automaton, fragment, context);

		if (!product.Explore())
			return new Readings(Shown.Past);

		if (product.TwoPaths() is { } witness)
			return new Readings(Shown.TwoWays, witness);

		return product.Crossed() ?? new Readings(Shown.OneWay);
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
					return Spelled(state, parent, out _);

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

		/// <summary>
		/// The nearest place where one reading may go on with a letter that answers once for a place — a recognizer of
		/// the host, or braces — and another, having read the same so far, with anything else that the text there could
		/// be read by as well; null where no two readings can part so.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Such a letter overlaps only itself, and that is right only of two readings that ask it at one place, which it
		/// answers alike. Where one asks it and the other reads a character, asks another or reads nothing more, what it
		/// reads there may be what the other reads: one text read twice, and no pair of paths here to show it. So every
		/// pair of places two readings of one word can stand at is asked for such a step.
		/// </para>
		/// <para>
		/// The step is real only where one text allows both ways. Where the letter reads something, the text there
		/// begins with what it begins with; where it reads nothing, with what is read after it, through any such letters
		/// that read nothing either. So the character the other way reads has to be one of those, and where it is none
		/// the two ways are told apart by the text and the step is passed over. Of a recognizer nothing is known, and it
		/// may begin with anything; of braces, what they hold says. A reading that ends there is such a step only where
		/// the letter, and such letters after it, can be the last things read, reading nothing.
		/// </para>
		/// </remarks>
		public Readings? Crossed()
		{
			var letters = _automaton.Letters;

			// What the text may hold where each such letter is asked, and whether a reading may end with it.
			var starts = new FirstSets.First?[_count];
			var ends   = new bool[_count];

			for (var letter = 1; letter < _count; letter++)
				if (letters[letter].Opaque >= 0)
					starts[letter] = letters[letter].Starts ?? FirstSets.First.All;

			for (var grew = true; grew; )
			{
				grew = false;

				for (var letter = 1; letter < _count; letter++)
				{
					if (letters[letter].Opaque < 0 || !letters[letter].Stands)
						continue;

					var held = starts[letter]!;
					var last = ends[letter] || _final[letter];

					foreach (var (to, _) in _next[letter])
					{
						held  = held.Or(letters[to].Opaque >= 0 ? starts[to]! : letters[to].Reads!);
						last |= letters[to].Opaque >= 0 && ends[to];
					}

					if (last == ends[letter] && starts[letter]!.Covers(held))
						continue;

					starts[letter] = held;
					ends[letter]   = last;
					grew           = true;
				}
			}

			var count   = _pairs.Count;
			var parent  = new int[count];
			var seen    = new bool[count];
			var pending = new Queue<int>();

			seen[0]   = true;
			parent[0] = -1;
			pending.Enqueue(0);

			while (pending.Count > 0)
			{
				var at = pending.Dequeue();

				var (one, other) = _pairs[at];

				// The pairs are explored both ways round, so asking it of one of the two asks it of both.
				foreach (var (next, _) in _next[one])
				{
					if (letters[next].Opaque < 0)
						continue;

					foreach (var (more, _) in _next[other])
					{
						// Asked by both at one place: one answer.
						if (letters[more].Opaque == letters[next].Opaque)
							continue;

						var mixed = letters[more].Opaque < 0
							? starts[next]!.Overlaps(letters[more].Reads!)
							: starts[next]!.Overlaps(starts[more]!) || ends[next] && ends[more];

						if (mixed)
							return Crossing(at, parent, next, _context.Spelled(letters[more], letters[more]));
					}

					if (_final[other] && ends[next])
						return Crossing(at, parent, next, null);
				}

				foreach (var (to, _) in _edges[at])
				{
					if (seen[to])
						continue;

					seen[to]   = true;
					parent[to] = at;
					pending.Enqueue(to);
				}
			}

			return null;
		}

		Readings Crossing(int at, int[] parent, int letter, string? beside)
		{
			var name = _automaton.Letters[letter].Name;

			return new Readings(Shown.Crossed, Spelled(at, parent, out _), name, beside, Hosted: name.Length > 0 && name[0] == '@');
		}
	}
}
