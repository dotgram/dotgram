using System;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>
/// What a construct can begin with, and what that says about a grammar.
/// </summary>
/// <remarks>
/// <para>
/// Ordered choice hides ambiguity rather than reporting it. <c>Row* &amp; Trailer</c>
/// where a trailer also reads as a record parses perfectly well: the repetition takes the
/// trailer, the rule fails, the repetition gives it back, and the parse succeeds by the
/// second reading. Nothing is wrong with the answer and nothing tells the author that
/// their grammar had two of them and backtracking picked one.
/// </para>
/// <para>
/// It is worth saying because the cost is invisible until it is not: the grammar reads as
/// though the trailer is a trailer, a reader assumes the repetition stops at it, and the
/// engine only agrees by accident. It also decides what a streamed parse may do — an
/// element handed to the caller cannot be given back, so a repetition that would ever
/// want to is exactly the one a stream cannot read.
/// </para>
/// <para>
/// The sets are approximate, and in the safe direction: a construct this cannot decide
/// about answers "anything", two "anything"s overlap, and the report is a report rather
/// than a refusal. Being told about an overlap that is not real costs a sentence; missing
/// one costs the thing this exists to prevent.
/// </para>
/// </remarks>
static class FirstSets
{
	/// <summary>A repetition that may be unable to tell its own end from its elements.</summary>
	public const string Ambiguous = "GRAM5002";

	/// <summary>
	/// The same overlap where nothing can give back what it took.
	/// </summary>
	/// <remarks>
	/// A different diagnostic because it has a different consequence, not a different cause.
	/// Over characters an overlap is resolved by backtracking and the parse succeeds by the
	/// second reading, which is <see cref="Ambiguous"/>: worth saying, and not a defect.
	/// Over kinds a rule's answer stands (docs/syntax.md §4) — the optional takes what
	/// follows it, what follows is not there any more, and the rule fails. It does not parse
	/// at all, and it stops one token past what it ate, which is the least helpful place a
	/// parse can stop.
	/// </remarks>
	public const string Swallows = "GRAM5009";

	/// <summary>
	/// What a construct can begin with.
	/// </summary>
	/// <param name="Anything">
	/// Nothing useful is known — a complement, a Unicode category, a C# predicate. Treated
	/// as overlapping everything, which is the direction that reports too much.
	/// </param>
	/// <param name="Nothing">It consumes nothing at all, so it begins with nothing.</param>
	/// <param name="Ends">
	/// The input may end here. Not a character and not the absence of knowledge: a place
	/// where a parse that must read everything has read it. It is what tells a repetition at
	/// the end of a whole parse that nothing is waiting for the input it took — and it
	/// overlaps nothing, because no character is the end of the text.
	/// </param>
	/// <param name="Stops">
	/// A reading from a position may stop here, and what follows it can then neither fail nor be
	/// asked for anything: the positional end of a <c>parse</c>, reached through nothing that can
	/// refuse (<see cref="FollowSets.Continuation.Taught"/>). Like <see cref="Ends"/> it is not a
	/// character and overlaps nothing, and it is never set on what a construct begins with, nor on
	/// any continuation but the view only the proofs that ask whether what follows can fail read.
	/// Composed past something that may read nothing and can refuse, it is anything
	/// (<see cref="Past"/>): from there what follows can fail at one place and stop at another.
	/// </param>
	public sealed record First(
		bool Anything, bool Nothing, IReadOnlyList<CharRange> Ranges, bool Ends = false, bool Stops = false)
	{
		/// <summary>
		/// An experiment of a measurement (PhaseMetrics.Experiment, bits 128 and 256), never a build's: the sets met
		/// while one fixed point is worked out, each numbered by what it holds, and what two of them answered to
		/// one another kept by the pair of numbers. A set is compared range by range once, where it is numbered;
		/// after that the same question of the same two sets is a lookup.
		/// </summary>
		internal sealed class Table
		{
			sealed class Identity : IEqualityComparer<First>
			{
				public bool Equals(First? x, First? y)
				{
					return ReferenceEquals(x, y);
				}

				public int GetHashCode(First value)
				{
					return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value);
				}
			}

			sealed class Contents : IEqualityComparer<First>
			{
				public bool Equals(First? x, First? y)
				{
					return ReferenceEquals(x, y) || x is not null && y is not null && Same(x, y);
				}

				public int GetHashCode(First value)
				{
					unchecked
					{
						var hash = (value.Anything ? 1 : 0) | (value.Nothing ? 2 : 0) | (value.Ends ? 4 : 0) | (value.Stops ? 8 : 0);

						for (var at = 0; at < value.Ranges.Count; at++)
							hash = (hash * 31 + value.Ranges[at].From) * 31 + value.Ranges[at].To;

						return hash;
					}
				}
			}

			readonly Dictionary<First, int> _byIdentity = new(new Identity());
			readonly Dictionary<First, int> _byContents = new(new Contents());
			readonly List<First>            _sets       = [];

			internal readonly Dictionary<long, bool>  Covered    = [];
			internal readonly Dictionary<long, bool>  Overlapped = [];
			internal readonly Dictionary<long, First> Joined     = [];
			internal readonly Dictionary<long, First> Met        = [];

			/// <summary>Whether Or and And are kept as well as the two questions (bit 256).</summary>
			internal bool Keeps;

			internal long Asked, Answered;

			internal int Count => _sets.Count;

			internal int Of(First set)
			{
				if (_byIdentity.TryGetValue(set, out var number))
					return number;

				if (!_byContents.TryGetValue(set, out number))
				{
					number = _sets.Count;

					_byContents.Add(set, number);
					_sets.Add(set);
				}

				_byIdentity.Add(set, number);

				return number;
			}

			internal static long Pair(int one, int other)
			{
				return ((long)one << 32) | (uint)other;
			}
		}

		/// <summary>The table of the fixed point under way on this thread, or null (see <see cref="Table"/>).</summary>
		[ThreadStatic] internal static Table? Kept;

		/// <summary>Counts of a measurement: how often each operation of a set ran, and over how many ranges.</summary>
		internal static long Ors, OrsCovered, OrsMerged, Ands, CoversAsked, OverlapsAsked, CharsMade, MaximalAsked, MaximalRanges, RangesMerged;

		public static readonly First All  = new(true,  false, []);
		public static readonly First None = new(false, true,  []);

		/// <summary>Nothing follows but the end of the input.</summary>
		public static readonly First End = new(false, false, [], Ends: true);

		/// <summary>A reading from a position stops here, and nothing else follows (<see cref="Stops"/>).</summary>
		public static readonly First Stop = new(false, false, [], Stops: true);

		/// <summary>The same set without the positional stop; <see cref="None"/> where that was all it held.</summary>
		internal First Unstopped()
		{
			return !Stops ? this :
				Ranges.Count == 0 && !Ends ? None :
				this with { Stops = false };
		}

		/// <summary>The same set with the positional stop.</summary>
		First Stopped()
		{
			return Anything || Stops ? this :
				Nothing ? Stop :
				this with { Stops = true };
		}

		/// <summary>
		/// A known set, its ranges sorted and merged.
		/// </summary>
		/// <remarks>
		/// Everything below leans on the ranges being in this form: <see cref="Covers"/> is
		/// exact only over maximal ranges, <see cref="Overlaps"/> walks the two lists once
		/// each, and the fixed point in <c>FollowSets</c> stops growing only because a union
		/// of the same sets is the same list rather than a longer spelling of it.
		/// </remarks>
#if DOTGRAM_HOT
		[System.Runtime.CompilerServices.MethodImpl((System.Runtime.CompilerServices.MethodImplOptions)512)] // AggressiveOptimization: an experiment of a measurement
#endif
		public static First Chars(IEnumerable<CharRange> ranges, bool ends = false)
		{
			CharsMade++;

			var merged = Normalized(ranges);

			return merged.Count == 0 && !ends ? None : new First(false, false, merged, ends);
		}

#if DOTGRAM_HOT
		[System.Runtime.CompilerServices.MethodImpl((System.Runtime.CompilerServices.MethodImplOptions)512)] // AggressiveOptimization: an experiment of a measurement
#endif
		internal static IReadOnlyList<CharRange> Normalized(IEnumerable<CharRange> ranges)
		{
			// Worked in a list kept for the thread and handed back as an array of exactly what
			// it holds: this runs for every union of every first set, and two lists a call —
			// one to sort, one to merge into — were most of what those unions allocated. Taken
			// out of its slot while in use, so that anything `ranges` computes as it is read
			// gets a list of its own rather than this one cleared under it.
			var sorted = _sorting ?? new List<CharRange>();

			_sorting = null;

			try
			{
				sorted.Clear();
				sorted.AddRange(ranges);

				// Most of what arrives is in order already — `Or` merges two lists that are — and
				// a sort of what is sorted was a fifth of the time spent working out first sets.
				for (var i = 1; i < sorted.Count; i++)
					if (sorted[i].From < sorted[i - 1].From)
					{
						sorted.Sort(static (a, b) => a.From.CompareTo(b.From));

						break;
					}

				// Merged in place: what is written never runs ahead of what is read.
				var count = 0;

				for (var i = 0; i < sorted.Count; i++)
				{
					var range = sorted[i];

					if (range.To < range.From)
						continue;

					// Overlapping or adjacent: one maximal range. `To + 1` is int arithmetic,
					// so the top of the character space does not wrap.
					if (count > 0 && sorted[count - 1].To + 1 >= range.From)
					{
						if (range.To > sorted[count - 1].To)
							sorted[count - 1] = sorted[count - 1] with { To = range.To };

						continue;
					}

					sorted[count++] = range;
				}

				if (count == 0)
					return [];

				var merged = new CharRange[count];

				sorted.CopyTo(0, merged, 0, count);

				return merged;
			}
			finally
			{
				sorted.Clear();
				_sorting = sorted;
			}
		}

		[ThreadStatic] static List<CharRange>? _sorting;
		[ThreadStatic] static List<CharRange>? _merging;

		/// <summary>Whether it says anything a repetition can be held to.</summary>
		public bool IsKnown => !Anything && !Nothing;

		/// <summary>Both, for a place either could begin.</summary>
#if DOTGRAM_HOT
		[System.Runtime.CompilerServices.MethodImpl((System.Runtime.CompilerServices.MethodImplOptions)512)] // AggressiveOptimization: an experiment of a measurement
#endif
		public First Or(First other)
		{
			if (Kept is { Keeps: true } table)
			{
				var pair = Table.Pair(table.Of(this), table.Of(other));

				table.Asked++;

				if (table.Joined.TryGetValue(pair, out var known))
				{
					table.Answered++;

					return known;
				}

				Kept = null;

				try
				{
					return table.Joined[pair] = OrOf(other);
				}
				finally
				{
					Kept = table;
				}
			}

			return OrOf(other);
		}

		First OrOf(First other)
		{
			Ors++;

			if (Anything || other.Anything) return All;

			// The stop rides beside the characters and the end, joined as they are.
			if (Stops || other.Stops)
				return Unstopped().Or(other.Unstopped()).Stopped();

			if (Nothing)                    return other.Ends || !Ends ? other : Chars(other.Ranges, true);
			if (other.Nothing)              return this;

			if (Ends == (Ends || other.Ends) && Covers(other))
			{
				OrsCovered++;

				return this;
			}

			if (other.Ends == (Ends || other.Ends) && other.Covers(this))
			{
				OrsCovered++;

				return other;
			}

			OrsMerged++;
			RangesMerged += Ranges.Count + other.Ranges.Count;

			// Both sorted, so merged in order rather than appended and sorted again — into a
			// list kept for the thread, for the reason `Normalized` keeps one.
			var ranges = _merging ?? new List<CharRange>();
			var mine   = 0;
			var theirs = 0;

			_merging = null;

			try
			{
				ranges.Clear();

				var ordered = true;

				while (mine < Ranges.Count || theirs < other.Ranges.Count)
				{
					var range = theirs >= other.Ranges.Count ||
						mine < Ranges.Count && Ranges[mine].From <= other.Ranges[theirs].From
							? Ranges[mine++]
							: other.Ranges[theirs++];

					if (range.To < range.From)
						continue;

					if (ordered && ranges.Count > 0)
					{
						var last = ranges[ranges.Count - 1];

						// Public construction can supply unsorted ranges. Keep their union and
						// use the general normalizer if the ordered merge encounters one.
						if (range.From < last.From)
							ordered = false;
						else if (last.To + 1 >= range.From)
						{
							if (range.To > last.To)
								ranges[ranges.Count - 1] = last with { To = range.To };
							continue;
						}
					}

					ranges.Add(range);
				}

				if (!ordered)
					return Chars(ranges, Ends || other.Ends);

				return ranges.Count == 0 && !Ends && !other.Ends
					? None
					: new First(false, false, ranges.ToArray(), Ends || other.Ends);
			}
			finally
			{
				ranges.Clear();
				_merging = ranges;
			}
		}

		/// <summary>
		/// What both admit — how a lookahead's demand narrows what a sequence begins with.
		/// </summary>
		/// <remarks>
		/// The one asymmetry to <see cref="Or"/>: "anything" is the identity here rather
		/// than the absorber, which is exactly what makes a known constraint survive an
		/// unknown operand — <c>?="@(" &amp; text: @CSharp</c> begins with <c>'@'</c>,
		/// whatever the external would say for itself.
		/// </remarks>
#if DOTGRAM_HOT
		[System.Runtime.CompilerServices.MethodImpl((System.Runtime.CompilerServices.MethodImplOptions)512)] // AggressiveOptimization: an experiment of a measurement
#endif
		public First And(First other)
		{
			if (Kept is { Keeps: true } table)
			{
				var pair = Table.Pair(table.Of(this), table.Of(other));

				table.Asked++;

				if (table.Met.TryGetValue(pair, out var known))
				{
					table.Answered++;

					return known;
				}

				Kept = null;

				try
				{
					return table.Met[pair] = AndOf(other);
				}
				finally
				{
					Kept = table;
				}
			}

			return AndOf(other);
		}

		First AndOf(First other)
		{
			Ands++;

			if (other.Anything)           return this;
			if (Anything)                 return other;
			if (Nothing || other.Nothing) return None;

			if (Stops || other.Stops)
			{
				var both = Unstopped().And(other.Unstopped());

				return Stops && other.Stops ? both.Stopped() : both;
			}

			var mine   = Maximal(Ranges);
			var others = Maximal(other.Ranges);
			var shared = new List<CharRange>();
			var left   = 0;
			var right  = 0;

			while (left < mine.Count && right < others.Count)
			{
				var from = (char)Math.Max(mine[left].From, others[right].From);
				var to   = (char)Math.Min(mine[left].To,   others[right].To);

				if (from <= to)
					shared.Add(new CharRange(from, to));

				if (mine[left].To < others[right].To)
					left++;
				else
					right++;
			}

			return Chars(shared, Ends && other.Ends);
		}

		/// <summary>Whether this says everything that one does.</summary>
		/// <remarks>What a fixed point is reached by: nothing new was said this time round.</remarks>
#if DOTGRAM_HOT
		[System.Runtime.CompilerServices.MethodImpl((System.Runtime.CompilerServices.MethodImplOptions)512)] // AggressiveOptimization: an experiment of a measurement
#endif
		public bool Covers(First other)
		{
			if (Kept is { } table)
			{
				var pair = Table.Pair(table.Of(this), table.Of(other));

				table.Asked++;

				if (table.Covered.TryGetValue(pair, out var known))
				{
					table.Answered++;

					return known;
				}

				return table.Covered[pair] = CoversOf(other);
			}

			return CoversOf(other);
		}

		bool CoversOf(First other)
		{
			CoversAsked++;

			if (Anything)
				return true;

			if (other.Anything || other.Ends && !Ends || other.Stops && !Stops)
				return false;

			// Both lists sorted and maximal, so containment is one walk: each of theirs must
			// sit inside a single one of mine, and the candidates only move forward.
			var mine = 0;
			var held = Maximal(Ranges);

			foreach (var theirs in Maximal(other.Ranges))
			{
				while (mine < held.Count && held[mine].To < theirs.From)
					mine++;

				if (mine >= held.Count || held[mine].From > theirs.From || theirs.To > held[mine].To)
					return false;
			}

			return true;
		}

#if DOTGRAM_HOT
		[System.Runtime.CompilerServices.MethodImpl((System.Runtime.CompilerServices.MethodImplOptions)512)] // AggressiveOptimization: an experiment of a measurement
#endif
		public bool Overlaps(First other)
		{
			if (Kept is { } table)
			{
				var pair = Table.Pair(table.Of(this), table.Of(other));

				table.Asked++;

				if (table.Overlapped.TryGetValue(pair, out var known))
				{
					table.Answered++;

					return known;
				}

				return table.Overlapped[pair] = OverlapsOf(other);
			}

			return OverlapsOf(other);
		}

		bool OverlapsOf(First other)
		{
			OverlapsAsked++;

			if (Nothing  || other.Nothing)  return false;
			if (Anything || other.Anything) return true;

			var held   = Maximal(Ranges);
			var others = Maximal(other.Ranges);
			var mine   = 0;
			var theirs = 0;

			while (mine < held.Count && theirs < others.Count)
			{
				if (held[mine].To < others[theirs].From)
					mine++;
				else if (others[theirs].To < held[mine].From)
					theirs++;
				else
					return true;
			}

			return false;
		}

		/// <summary>
		/// The ranges in the form <see cref="Chars"/> gives them — sorted and merged — which the
		/// walks above need. Lists built here already are, and are returned as they are; a
		/// <see cref="First"/> built by hand from a public constructor may not be.
		/// </summary>
#if DOTGRAM_HOT
		[System.Runtime.CompilerServices.MethodImpl((System.Runtime.CompilerServices.MethodImplOptions)512)] // AggressiveOptimization: an experiment of a measurement
#endif
		static IReadOnlyList<CharRange> Maximal(IReadOnlyList<CharRange> ranges)
		{
			MaximalAsked++;
			MaximalRanges += ranges.Count;

			for (var at = 0; at < ranges.Count; at++)
			{
				var range = ranges[at];

				if (range.To < range.From || at > 0 && range.From <= ranges[at - 1].To + 1)
					return Normalized(ranges);
			}

			return ranges;
		}
	}

	/// <summary>
	/// Every repetition whose end is not told apart from one more of its elements.
	/// </summary>
	public static IReadOnlyList<GramDiagnostic> Check(RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		var reported = new List<GramDiagnostic>();

		foreach (var rule in graph.Rules)
		{
			if (rule.Declaration is not { } declaration)
				continue;

			// Only a rule that asks to be read in parts. An overlap is not a defect on its
			// own — §11 makes backtracking total and a grammar is entitled to lean on it,
			// which is what `'a'+ & 'a'` does and means. It becomes a defect exactly where
			// the parse cannot go back: a rule declaring a sequence is asking to be handed
			// over an element at a time, and an element handed over cannot be taken back.
			if (!graph.Types.TryGetValue(rule, out var type) || !graph.Language.IsSequence(type))
			{
				continue;
			}

			var seam = graph.Trivia.TryGetValue(rule, out var seamNode) &&
				seamNode is Node.Call(var seamRule, _)
					? seamRule
					: null;

			Walk(graph.Bodies[rule], rule, declaration, reported, graph, seam);
		}

		return reported;
	}

	/// <summary>
	/// Every optional and every repetition that can take what stands after it, in a grammar
	/// that cannot give it back.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <see cref="Check"/>'s question asked of the syntactic half of a split grammar, where
	/// two of its answers change. It asks only about rules that hand over an array, because
	/// over characters backtracking is total and an overlap is a defect only where an
	/// element already handed over cannot be taken back; here nothing can be taken back at
	/// all, so it asks about every rule. And it asks only about repetitions with no upper
	/// bound, because those are the ones that stop of their own accord; an optional stops of
	/// its own accord too, and three of the five this was written for were optionals.
	/// </para>
	/// <para>
	/// The sets are approximate and in the safe direction, so this over-reports: an optional
	/// whose body begins like what follows but cannot match the whole of it fails and gives
	/// nothing back, and is fine. That is why it is a warning about a shape rather than a
	/// refusal, and why the message says what to write instead — a lookahead in front of the
	/// optional naming what must not be taken, which is what every one of the five became.
	/// Information rather than a warning for the same reason <see cref="Ambiguous"/> is: it
	/// names a shape to look at, and the author is the one who can tell whether the overlap
	/// is real.
	/// </para>
	/// </remarks>
	public static IReadOnlyList<GramDiagnostic> Committed(
		RecognitionGraph graph, TerminalInventory? inventory = null)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		var reported = new List<GramDiagnostic>();
		var follow   = FollowSets.Of(graph);

		foreach (var rule in graph.Rules)
			if (rule.Declaration is { } declaration && graph.Bodies.TryGetValue(rule, out var body))
			{
				// What follows the rule itself, for the optionals that stand at the end of
				// it. `RoutineOption`'s last operand is followed by the `AS` of the rule
				// that called it, and nothing inside `RoutineOption` says so.
				var after = follow.TryGetValue(rule, out var beyond) ? beyond.Plain : First.None;

				Swallowed(body, rule, declaration, reported, graph, inventory, after, follow);
			}

		return reported;
	}

	static void Swallowed(
		Node node, RuleSymbol rule, Decl.Rule declaration,
		List<GramDiagnostic> reported, RecognitionGraph graph, TerminalInventory? inventory,
		First after, IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation> follow)
	{
		if (node is Node.Sequence(var parts))
		{
			for (var i = 0; i < parts.Count; i++)
			{
				if (Takes(parts, i, graph, after, rule, follow) is not { } taken)
					continue;

				reported.Add(new GramDiagnostic(
					Swallows,
					$"In '{rule.Name}', '{Said(parts[i], inventory)}' can take {Spelled(taken, inventory)}, which is " +
					"what follows it — and over kinds a reading that fits is the one that stands " +
					"(docs/syntax.md §4), so nothing gives it back and the rule fails one token past " +
					"what it ate. Say what it may not take: a lookahead in front of it naming the " +
					"words that begin the clause after it.",
					declaration.At.Position,
					declaration.At.Length,
					GramSeverity.Info));
			}
		}

		// Only the body's own alternatives are followed by what follows the rule, and what
		// stands for the whole of one — the construction a rule with `=>` wraps its
		// alternative in, a capture, a mark, an atomic group. Anything nested deeper is
		// followed by the rest of the shape around it, which is a question this does not
		// ask and would answer wrongly by borrowing the rule's. Stopped at the construction,
		// a rule that builds never had its last optional held to what follows it.
		var inside = node is Node.Choice or Node.Construct or Node.Capture or Node.Marked or Node.Atomic or Node.Bind
			? after
			: First.None;

		foreach (var child in Children(node))
			Swallowed(child, rule, declaration, reported, graph, inventory, inside, follow);
	}

	/// <summary>An operand said with its tokens named, where they can be looked up.</summary>
	/// <remarks>
	/// Over kinds a terminal is a kind, held as a character of the kind's number, and the
	/// node's own spelling printed that character: <c>Lex.Text*</c> came out as a control
	/// character between quotes. The shapes an optional or a repetition is written in are said
	/// here with each kind named as <see cref="Spelled"/> names it; anything else as it prints.
	/// </remarks>
	static string Said(Node node, TerminalInventory? inventory)
	{
		if (inventory is null)
			return node.ToString();

		switch (node)
		{
			case Node.Literal(var text) when text.Length == 1:
				return Spelled(First.Chars([new CharRange(text[0], text[0])]), inventory);

			case Node.Element(false, var ranges, { Count: 0 }, { Count: 0 }):
				return Spelled(First.Chars(ranges), inventory);

			case Node.Sequence(var parts):
				return string.Join(" & ", parts.Select(part => Said(part, inventory)));

			case Node.Choice(var alternatives) { Selection: null }:
				return $"({string.Join(" | ", alternatives.Select(one => Said(one, inventory)))})";

			case Node.Repeat(var body, var min, var max):
			{
				var repeated = body is Node.Sequence ? $"({Said(body, inventory)})" : Said(body, inventory);

				return (min, max) switch
				{
					(0, 1) => $"{repeated}?",
					(0, null) => $"{repeated}*",
					(1, null) => $"{repeated}+",
					var (least, most) when least == most => $"{repeated}{{{least}}}",
					(var least, null) => $"{repeated}{{{least},}}",
					var (least, most) => $"{repeated}{{{least},{most}}}",
				};
			}

			default:
				return node.ToString();
		}
	}

	/// <summary>The overlap said as the words it stands for, where they can be looked up.</summary>
	/// <remarks>
	/// A kind is a number and a number tells an author nothing. The inventory knows which
	/// patterns each accepting state carries, so the set comes out as `WITH`, `PIVOT`,
	/// `TABLESAMPLE` — which is the whole of what makes this diagnostic answerable. Four at
	/// most: a set of thirty is a set the author will read as "a name", and that is what it
	/// is.
	/// </remarks>
	static string Spelled(First taken, TerminalInventory? inventory)
	{
		if (inventory is null)
			return "what follows it";

		var words = new List<string>();

		// Walked as an int and only over the kinds there are: `any` runs to U+FFFF, where a
		// char would wrap to zero and never pass the end.
		foreach (var range in taken.Ranges)
			for (var kind = Math.Max((int)range.From, 1); kind <= Math.Min((int)range.To, inventory.Kinds.Count) && words.Count < 5; kind++)
				foreach (var pattern in inventory.Kinds[kind - 1].Matched)
				{
					var said = pattern switch
					{
						TerminalInventory.Pattern.Word(_, var text, _) => "`" + text + "`",
						TerminalInventory.Pattern.Mark(_, var text, _) => "`" + text + "`",
						TerminalInventory.Pattern.Class(_, var named)  => named.Name,
						_                                              => null,
					};

					if (said is not null && !words.Contains(said))
						words.Add(said);

					break;
				}

		return words.Count switch
		{
			0 => "what follows it",
			1 => words[0],
			< 5 => string.Join(", ", words.Take(words.Count - 1)) + " and " + words[^1],
			_ => string.Join(", ", words.Take(4)) + " and more",
		};
	}

	/// <summary>Whether one part of a sequence can take what the next one needs.</summary>
	/// <remarks>
	/// <para>
	/// Any repetition that may stop before its bound: <c>X?</c> and <c>X*</c> and
	/// <c>X{1,3}</c> all decide where to stop by what they can match, and <c>X{3}</c> does
	/// not.
	/// </para>
	/// <para>
	/// Asked of what the body can match in <em>one token</em> rather than of what it can
	/// begin with, which is the difference between a warning worth reading and sixty. An
	/// optional that begins like what follows and cannot match the whole of it fails and
	/// gives nothing back: <c>SecurableClass?</c> begins with a word and needs a <c>::</c>
	/// after it, so it never takes a bare name. What bites is an optional that is <em>done</em>
	/// after one token and that token is the one the next clause needed — a run of words, a
	/// bare identifier, an option's name — and that is what this asks about.
	/// </para>
	/// <para>
	/// <b>What a cure proves.</b> The failure this names is one token long: the optional
	/// finished on a token the next part needed, and the next part cannot begin. A cure is an
	/// assertion by the author that proves that failure cannot happen — not that the grammar
	/// is unambiguous, only that the reading the optional commits to always leaves the next
	/// part able to begin. Two are recognized. A body every way through which ends with a
	/// positive lookahead, directly or inside the rules it calls, whose first set is inside
	/// what can come next (<see cref="Looked"/>): a turn finishes only where the next token
	/// is one the next part can begin with. And a body that begins with a negative lookahead
	/// longer than one token (<see cref="Barred"/>).
	/// </para>
	/// <para>
	/// <b>The one place this looks past one token.</b> A negative lookahead of one token
	/// narrows what the body may begin with, and <see cref="Only"/> reads it. One of two
	/// tokens — <c>?!("GENERATED" &amp; ("ALWAYS" | "BY")) &amp; DataType</c> — says nothing
	/// about the first token alone, and what it proves is about the second: for each token
	/// the body and the next part share, every way the next part can go on from it is one the
	/// refused pattern goes on by, so the body never begins where the next part does. That
	/// is asked of the second token only (<see cref="Second"/>), only here, and where the
	/// answer is not known the token stays shared and is reported.
	/// </para>
	/// </remarks>
	static First? Takes(
		IReadOnlyList<Node> parts, int at, RecognitionGraph graph, First beyond,
		RuleSymbol owner, IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation> follow)
	{
		if (parts[at] is not Node.Repeat(var body, var min, var max) || max is int most && most <= min)
			return null;

		var only = Only(body, graph, []);
		var rest = Following(parts, at + 1, graph);

		// Where nothing after it in this sequence has to read anything, what follows is
		// whatever follows the rule — the caller's next clause, which is where two of the
		// five this was written for did their damage.
		var after = rest.Nothing ? beyond : rest;

		if (after.Nothing)
			return null;

		// What can begin once the optional is done: the rest of this sequence, and past it,
		// where the rest may read nothing, what follows the rule.
		var next = rest.Nothing ? beyond : RestNullable(parts, at + 1, graph) ? rest.Or(beyond) : rest;

		// A turn done in one token, or — for a repetition, whose turns are how a list goes on
		// — a turn of two that begins and goes on the way the next part does.
		var shared = only.Overlaps(after)
			? only.And(after)
			: max is null or > 1
				? Turned(body, after, parts, at, graph, owner, follow)
				: First.None;

		if (shared.Nothing)
			return null;

		if (Looked(body, graph, []) is { IsKnown: true } looked && next.IsKnown && next.Covers(looked))
			return null;

		var taken = Barred(body, shared, parts, at, graph, beyond, owner, follow);

		return taken.Nothing ? null : taken;
	}

	/// <summary>
	/// The tokens a turn of a repetition begins with where a whole reading of the turn is the
	/// beginning of a longer reading of the next part.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>(',' &amp; ColumnName)*</c> before <c>(',' &amp; Identifier &amp; "WITHOUT"
	/// &amp; "OVERLAPS")?</c>: a turn reads <c>, p</c>, stands, and the period's comma and
	/// name are gone. No turn is done in one token, so the one-token question cannot see it.
	/// What is asked instead is the same failure said at the turn's own length: the turn is
	/// done, and what it read is how the next part would have begun.
	/// </para>
	/// <para>
	/// Asked only of a turn every reading of which is at most <see cref="TurnLength"/>
	/// tokens — a list's separator and its item, which is where this bites. A turn with no
	/// such bound (<c>'|' &amp; Binary</c>, a statement) is left to the one-token question:
	/// telling where two unbounded readings part is not something first sets can do, and
	/// asking it by a fixed number of tokens reported every list whose items begin alike,
	/// which is nearly every one. A prefix of the next part this cannot see past — a
	/// repetition, a lookahead, a rule it is inside — is taken as matching, the direction
	/// that reports.
	/// </para>
	/// </remarks>
	static First Turned(
		Node body, First after, IReadOnlyList<Node> parts, int at, RecognitionGraph graph,
		RuleSymbol owner, IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation> follow)
	{
		// A turn that cannot begin as the next part does cannot be the beginning of it: the
		// question is only asked where the first token is shared, which is what keeps it off
		// nearly every repetition a grammar has.
		if (!Of(body, graph).Overlaps(after) ||
			Shapes(body, TurnLength, graph, []) is not { Count: > 0 } turns)
			return First.None;

		var taken = First.None;

		Ambient.Current.FirstSetsBudget = Budget;

		foreach (var turn in turns)
		{
			if (turn.Length == 0 || !turn[0].Overlaps(after))
				continue;

			foreach (var prefix in Continued(parts, at + 1, turn.Length + 1, graph, owner, follow, []))
				if (prefix is null || Begins(turn, prefix))
					taken = taken.Or(prefix is null ? turn[0] : turn[0].And(prefix[0]));
		}

		// A question too large to answer is left unasked, where it was before the check was
		// written: this adds warnings, and it may not cost a build its time to find them.
		return Ambient.Current.FirstSetsBudget < 0 ? First.None : taken;
	}

	/// <summary>How many prefixes one turn's question may look at, and how many are left.</summary>
	/// <remarks>
	/// Counted in steps of the prefix walk and in climbs to a caller. Lists of a separator and
	/// an item need a few dozen; the budget is for the grammar whose callers and choices fan out
	/// without end, where following every way on is what made generating T-SQL go from 4 s to
	/// 86 and a split SQL:2023 not finish at all (2026-09-18).
	/// <para>
	/// <b>Past the budget the question is not asked</b>, and the diagnostic says nothing about
	/// that repetition: it is left where it was before this check existed, which costs a
	/// warning and never a build. That is the intended direction, not a gap to close — making
	/// the walk complete again is what took generation to 86 s. A larger budget is a
	/// measurement (DotGram.Sql's generator time before and after), not a fix.
	/// </para>
	/// </remarks>
	const int Budget = 2048;

	// The budget is Ambient.FirstSetsBudget: per thread, and carried with a walk that moves (DeepStack).

	/// <summary>
	/// What is known of a prefix, and anything after it: a way on this cannot follow is taken
	/// as matching from where it begins, and not before, so a prefix that already parted from
	/// the turn stays parted.
	/// </summary>
	static First[] Unknown(First[] known, int length)
	{
		var filled = new First[length];

		for (var i = 0; i < length; i++)
			filled[i] = i < known.Length ? known[i] : First.All;

		return filled;
	}

	/// <summary>The longest turn <see cref="Turned"/> asks about, in tokens.</summary>
	const int TurnLength = 3;

	/// <summary>Whether a turn could be read as the beginning of this prefix: each token of it could be the prefix's.</summary>
	static bool Begins(First[] turn, First[] prefix)
	{
		for (var i = 0; i < turn.Length; i++)
			if (!turn[i].Overlaps(prefix[i]))
				return false;

		return true;
	}

	/// <summary>
	/// Every reading of a node as its tokens, one set per token; null where some reading may
	/// be longer than <paramref name="most"/>, or is not known.
	/// </summary>
	static List<First[]>? Shapes(Node node, int most, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Shapes(node, most, graph, seen));

		switch (node)
		{
			case Node.Empty:
				return [[]];

			case Node.Literal(var text):
				return text.Length <= most
					? [[.. text.Select(static one => First.Chars([new CharRange(one, one)]))]]
					: null;

			case Node.Element(var negated, var ranges, _, var references):
				return negated || references.Count > 0 || most < 1 ? null : [[First.Chars(ranges)]];

			case Node.Sequence(var parts):
			{
				List<First[]> made = [[]];

				foreach (var part in parts)
				{
					if (Silent(part))
						continue;

					if (Shapes(part, most, graph, seen) is not { } each)
						return null;

					var next = new List<First[]>();

					foreach (var before in made)
						foreach (var one in each)
						{
							if (before.Length + one.Length > most)
								return null;

							next.Add([.. before, .. one]);
						}

					if (next.Count > 64)
						return null;

					made = next;
				}

				return made;
			}

			case Node.Choice(var alternatives):
			{
				var made = new List<First[]>();

				foreach (var one in alternatives)
				{
					if (Shapes(one, most, graph, seen) is not { } each)
						return null;

					made.AddRange(each);
				}

				return made.Count > 64 ? null : made;
			}

			case Node.Repeat(var body, var min, var max) when max is int bound && bound <= most:
			{
				var one  = Shapes(body, most, graph, seen);
				var made = new List<First[]>();

				if (one is null)
					return null;

				List<First[]> turns = [[]];

				for (var count = 0; count <= bound; count++)
				{
					if (count >= min)
						made.AddRange(turns);

					if (count == bound)
						break;

					var next = new List<First[]>();

					foreach (var before in turns)
						foreach (var each in one)
							if (before.Length + each.Length <= most)
								next.Add([.. before, .. each]);
							else
								return null;

					turns = next;
				}

				return made.Count > 64 ? null : made;
			}

			case Node.Capture(_, var held):    return Shapes(held, most, graph, seen);
			case Node.Atomic(var kept):        return Shapes(kept, most, graph, seen);
			case Node.Marked(var kept, _):     return Shapes(kept, most, graph, seen);
			case Node.Construct(var built, _): return Shapes(built, most, graph, seen);

			case Node.Call(var rule, _):
			{
				if (!seen.Add(rule) || !graph.Bodies.TryGetValue(rule, out var called))
					return null;

				var made = Shapes(called, most, graph, seen);

				seen.Remove(rule);

				return made;
			}

			default:
				return null;
		}
	}

	/// <summary>
	/// The first <paramref name="length"/> tokens of every reading of what follows a part —
	/// the rest of its sequence, then where the rule is called from — as sets; a null entry
	/// for a way on this cannot see.
	/// </summary>
	static List<First[]?> Continued(
		IReadOnlyList<Node> parts, int from, int length, RecognitionGraph graph,
		RuleSymbol owner, IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation> follow,
		HashSet<RuleSymbol> climbing)
	{
		var found = new List<First[]?>();

		if (--Ambient.Current.FirstSetsBudget < 0)
			return found;

		foreach (var (shape, open) in Prefixes(parts, from, length, graph, []))
		{
			if (shape is null)
			{
				found.Add(Unknown([], length));

				continue;
			}

			if (!open || shape.Length == length)
			{
				if (shape.Length == length)
					found.Add(shape);

				continue;
			}

			// Short of the length and done: what follows the rule goes on from here.
			if (!climbing.Add(owner))
			{
				found.Add(Unknown(shape, length));

				continue;
			}

			// Published and never called: the input ends there, and a prefix this short is
			// no reading at all.
			foreach (var (caller, continuation) in CallsOf(graph, owner))
			{
				if (continuation is null)
				{
					found.Add(Unknown(shape, length));

					continue;
				}

				foreach (var rest in Continued(continuation, 0, length - shape.Length, graph, caller, follow, climbing))
					found.Add(rest is null ? Unknown(shape, length) : [.. shape, .. rest]);

				if (Ambient.Current.FirstSetsBudget < 0)
					return found;
			}

			climbing.Remove(owner);
		}

		return found;
	}

	/// <summary>
	/// Readings of a sequence from one part on, cut at <paramref name="length"/> tokens:
	/// each with whether it is done short of that (open), so what follows the sequence may
	/// go on from it; null for a reading this cannot follow.
	/// </summary>
	static List<(First[]? Shape, bool Open)> Prefixes(
		IReadOnlyList<Node> parts, int from, int length, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		List<(First[]? Shape, bool Open)> made = [([], true)];

		for (var i = from; i < parts.Count; i++)
		{
			var next = new List<(First[]? Shape, bool Open)>();

			foreach (var (shape, open) in made)
			{
				if (shape is null || !open || shape.Length == length)
				{
					next.Add((shape, open));

					continue;
				}

				foreach (var (more, ended) in Prefix(parts[i], length - shape.Length, graph, seen))
					next.Add(more is null ? (Unknown(shape, length), false) : ([.. shape, .. more], ended));
			}

			if (next.Count > 256)
				return [(Unknown([], length), false)];

			made = next;
		}

		return made;
	}

	/// <summary>Readings of one node cut at <paramref name="length"/> tokens, as <see cref="Prefixes"/> says them.</summary>
	static List<(First[]? Shape, bool Open)> Prefix(Node node, int length, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Prefix(node, length, graph, seen));

		// Every step spends the question's budget: a choice of a hundred alternatives each
		// calling a rule is where following every way on stops being cheap.
		if (--Ambient.Current.FirstSetsBudget < 0)
			return [(null, false)];

		switch (node)
		{
			case Node.Empty:
			case Node.Guard:
			case Node.Glue:
			case Node.Reading:
			case Node.Behind:
				return [([], true)];

			// What a look allows is narrower than what follows it; not narrowing is the
			// direction that reports.
			case Node.Lookahead:
				return [([], true)];

			case Node.Literal(var text):
			{
				var taken = Math.Min(text.Length, length);

				return [([.. text.Take(taken).Select(static one => First.Chars([new CharRange(one, one)]))], taken == text.Length)];
			}

			case Node.Element(var negated, var ranges, _, var references):
				return negated || references.Count > 0 ? [(null, false)] : [([First.Chars(ranges)], true)];

			case Node.Sequence(var parts):
				return Prefixes(parts, 0, length, graph, seen);

			case Node.Choice(var alternatives):
			{
				var made = new List<(First[]? Shape, bool Open)>();

				foreach (var one in alternatives)
					made.AddRange(Prefix(one, length, graph, seen));

				return made;
			}

			case Node.Repeat(var body, var min, var max):
			{
				// Turn after turn until the length is reached: each is the body again.
				var turns = new List<Node>();
				var made  = new List<(First[]? Shape, bool Open)>();

				for (var count = 0; count <= length && (max is null || count <= max); count++)
				{
					if (count >= min)
						made.AddRange(Prefixes(turns, 0, length, graph, seen));

					turns.Add(body);
				}

				return made;
			}

			case Node.Capture(_, var held):    return Prefix(held, length, graph, seen);
			case Node.Atomic(var kept):        return Prefix(kept, length, graph, seen);
			case Node.Marked(var kept, _):     return Prefix(kept, length, graph, seen);
			case Node.Construct(var built, _): return Prefix(built, length, graph, seen);

			case Node.Call(var rule, _):
			{
				if (!seen.Add(rule) || !graph.Bodies.TryGetValue(rule, out var called))
					return [(null, false)];

				var made = Prefix(called, length, graph, seen);

				seen.Remove(rule);

				return made;
			}

			default:
				return [(null, false)];
		}
	}

	/// <summary>
	/// What can come right after <paramref name="token"/> where the next part begins with
	/// it: read by the rest of the sequence, and, where that may read nothing, by the places
	/// the rule is called from; null where some way on is not known.
	/// </summary>
	static First? Next(
		Node rest, First token, IReadOnlyList<Node> parts, int at, RecognitionGraph graph, First beyond,
		RuleSymbol owner, IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation> follow)
	{
		var (following, ended) = Second(rest, token, graph, []);

		// Where the next part may be done after the token, what comes then is the rule's
		// follow, and that is a second token too.
		if (ended)
			following = Or(following, beyond);

		// The token read by what follows the rule, past a next part that read nothing: the
		// callers say how it goes on.
		if (RestNullable(parts, at + 1, graph) && beyond.Overlaps(token))
			following = Or(following, AfterCalls(owner, token, graph, follow, []));

		return following;
	}

	/// <summary>
	/// What can come right after <paramref name="token"/> where it is the first thing read
	/// after a call of <paramref name="rule"/>, over every place the rule is called from;
	/// null where some place does not say.
	/// </summary>
	/// <remarks>
	/// A list rule is called from many places, and what follows it is theirs: <c>(a, p
	/// WITHOUT OVERLAPS)</c>'s period stands in the rule that calls the column list. What
	/// follows a call is the rest of each sequence around it, innermost first; a call inside
	/// a repetition or a lookahead goes on in a way this does not follow, and says null. A
	/// rule that is only published, never called, is followed by the end of the input.
	/// </remarks>
	static First? AfterCalls(
		RuleSymbol rule, First token, RecognitionGraph graph,
		IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation> follow, HashSet<RuleSymbol> climbing)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => AfterCalls(rule, token, graph, follow, climbing));

		if (!climbing.Add(rule))
			return null;

		First? next = First.None;

		foreach (var (caller, continuation) in CallsOf(graph, rule))
		{
			{
				if (continuation is null)
					return null;

				var (after, ended) = Second(continuation, 0, token, graph, []);

				if (ended)
					after = Or(after, follow.TryGetValue(caller, out var beyond) ? beyond.Plain : First.None);

				if (RestNullable(continuation, 0, graph) &&
					(follow.TryGetValue(caller, out var outer) ? outer.Plain : First.None).Overlaps(token))
					after = Or(after, AfterCalls(caller, token, graph, follow, climbing));

				next = Or(next, after);

				if (next is null)
					return null;
			}
		}

		return next;
	}

	/// <summary>
	/// Every call of a rule in the graph, with the rule it is called from and what follows the
	/// call there; built once per graph and kept with it.
	/// </summary>
	static IReadOnlyList<(RuleSymbol Caller, IReadOnlyList<Node>? Following)> CallsOf(RecognitionGraph graph, RuleSymbol rule)
	{
		var index = _calls.GetValue(graph, static graph =>
		{
			var made = new Dictionary<RuleSymbol, List<(RuleSymbol, IReadOnlyList<Node>?)>>();

			foreach (var caller in graph.Rules)
				if (graph.Bodies.TryGetValue(caller, out var body))
					foreach (var (called, rest) in CallSites(body))
					{
						if (!made.TryGetValue(called, out var list))
							made[called] = list = [];

						list.Add((caller, rest));
					}

			return made;
		});

		return index.TryGetValue(rule, out var calls) ? calls : [];
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RecognitionGraph, Dictionary<RuleSymbol, List<(RuleSymbol, IReadOnlyList<Node>?)>>> _calls = new();

	/// <summary>
	/// Every call inside one body, with what follows it: the parts after it in every sequence
	/// around it, innermost first; null for a call whose way on is not followed.
	/// </summary>
	static List<(RuleSymbol Called, IReadOnlyList<Node>? Following)> CallSites(Node body)
	{
		var found  = new List<(RuleSymbol, IReadOnlyList<Node>?)>();
		var frames = new List<(IReadOnlyList<Node>? Parts, int At)>();

		Visit(body);

		return found;

		void Visit(Node node)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
			{
				DeepStack.Run(() =>
				{
					Visit(node);

					return true;
				});

				return;
			}

			switch (node)
			{
				case Node.Call(var called, var arguments):
					{
						List<Node>? rest = [];

						for (var i = frames.Count - 1; i >= 0; i--)
						{
							if (frames[i].Parts is not { } parts)
							{
								rest = null;

								break;
							}

							for (var j = frames[i].At + 1; j < parts.Count; j++)
								rest.Add(parts[j]);
						}

						found.Add((called, rest));
					}

					foreach (var argument in arguments)
						Visit(argument);

					break;

				case Node.Sequence(var parts):
					for (var i = 0; i < parts.Count; i++)
					{
						frames.Add((parts, i));
						Visit(parts[i]);
						frames.RemoveAt(frames.Count - 1);
					}

					break;

				case Node.Choice(var alternatives):
					foreach (var one in alternatives)
						Visit(one);

					break;

				case Node.Repeat(var repeated, _, var max) when max is 1:
					Visit(repeated);
					break;

				case Node.Repeat(var repeated, _, _):
					frames.Add((null, 0));
					Visit(repeated);
					frames.RemoveAt(frames.Count - 1);
					break;

				case Node.Lookahead(_, var inside):
					frames.Add((null, 0));
					Visit(inside);
					frames.RemoveAt(frames.Count - 1);
					break;

				case Node.Capture(_, var held):    Visit(held);  break;
				case Node.Atomic(var kept):        Visit(kept);  break;
				case Node.Marked(var kept, _):     Visit(kept);  break;
				case Node.Construct(var built, _): Visit(built); break;
				case Node.Bind(_, var bound, _):   Visit(bound); break;

				// A count by a length may take more than one turn.
				case Node.Counted(var counted, _, _):
					frames.Add((null, 0));
					Visit(counted);
					frames.RemoveAt(frames.Count - 1);
					break;
			}
		}
	}

	/// <summary>Whether every part from here on may read nothing.</summary>
	static bool RestNullable(IReadOnlyList<Node> parts, int from, RecognitionGraph graph)
	{
		for (var i = from; i < parts.Count; i++)
			if (!Nullable(parts[i], graph))
				return false;

		return true;
	}

	/// <summary>
	/// What the positive lookahead every way through a node ends with says may come next,
	/// or null where some way does not end with one.
	/// </summary>
	/// <remarks>
	/// Read through calls, captures, constructions and marks, since a lookahead inside the
	/// rule an optional calls ends the optional's reading just the same
	/// (<c>ExistingWindowName?</c>). A choice ends with one where each of its alternatives
	/// does, and what it says is theirs together. Anything that reads after the lookahead,
	/// even what may read nothing, means it does not end the reading, and the answer is null.
	/// </remarks>
	static First? Looked(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Looked(node, graph, seen));

		switch (node)
		{
			case Node.Lookahead(true, var ahead):
				return Nullable(ahead, graph) ? null : Of(ahead, graph);

			case Node.Sequence(var parts):
			{
				First? found = null;

				for (var i = parts.Count - 1; i >= 0; i--)
				{
					var part = parts[i];

					if (part is Node.Lookahead(true, _))
					{
						if (Looked(part, graph, seen) is not { } one)
							return null;

						found = found is { } held ? held.And(one) : one;

						continue;
					}

					if (Silent(part))
						continue;

					return found ?? Looked(part, graph, seen);
				}

				return found;
			}

			case Node.Choice(var alternatives):
			{
				First? made = null;

				foreach (var one in alternatives)
				{
					if (Looked(one, graph, seen) is not { } looked)
						return null;

					made = made is { } held ? held.Or(looked) : looked;
				}

				return made;
			}

			case Node.Capture(_, var held):    return Looked(held, graph, seen);
			case Node.Atomic(var kept):        return Looked(kept, graph, seen);
			case Node.Marked(var kept, _):     return Looked(kept, graph, seen);
			case Node.Construct(var built, _): return Looked(built, graph, seen);

			case Node.Call(var rule, _):
				return seen.Add(rule) && graph.Bodies.TryGetValue(rule, out var called)
					? Looked(called, graph, seen)
					: null;

			default:
				return null;
		}
	}

	/// <summary>
	/// The shared tokens left once a negative lookahead longer than one token, in front of the
	/// body, is known to refuse every way the next part goes on from them.
	/// </summary>
	/// <remarks>
	/// For a shared token <c>t</c> the refused pattern begins with: where every token the next
	/// part can have after <c>t</c> is one the pattern can have after <c>t</c>, every reading
	/// of the next part from <c>t</c> is one the lookahead refuses, so the body does not begin
	/// there and <c>t</c> is not taken. A pattern done after <c>t</c> refuses <c>t</c> whatever
	/// comes after it. A second token that is not known leaves <c>t</c> shared. Asked token by
	/// token, so only of a set small enough to be asked that way: the syntactic half's kinds.
	/// </remarks>
	static First Barred(
		Node body, First shared, IReadOnlyList<Node> parts, int at, RecognitionGraph graph, First beyond,
		RuleSymbol owner, IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation> follow)
	{
		if (Leading(body) is not Node.Lookahead(false, var refused) ||
			OneCharacter(refused, graph, []) ||
			shared.Anything ||
			shared.Ranges.Sum(static range => range.To - range.From + 1) > 256)
		{
			return shared;
		}

		var rest = new Node.Sequence([.. parts.Skip(at + 1)]);
		var left = new List<CharRange>();

		foreach (var range in shared.Ranges)
			for (int kind = range.From; kind <= range.To; kind++)
			{
				var token = First.Chars([new CharRange((char)kind, (char)kind)]);

				if (!Refuses(token))
					left.Add(new CharRange((char)kind, (char)kind));
			}

		return First.Chars(left, shared.Ends);

		bool Refuses(First token)
		{
			if (!Of(refused, graph).Overlaps(token))
				return false;

			var (pattern, done) = Second(refused, token, graph, []);

			// The pattern is done after the token on some reading of it, so the lookahead
			// refuses the token whatever follows.
			if (done)
				return true;

			if (pattern is null)
				return false;

			var following = Next(rest, token, parts, at, graph, beyond, owner, follow);

			return following is { IsKnown: true } known && pattern.Covers(known);
		}
	}

	/// <summary>The first part of a body that is not a capture, construction or mark around it.</summary>
	static Node? Leading(Node node)
	{
		return node switch
		{
			Node.Sequence(var parts) when parts.Count > 0 => parts[0],
			Node.Capture(_, var held) => Leading(held),
			Node.Construct(var built, _) => Leading(built),
			Node.Marked(var kept, _) => Leading(kept),
			Node.Atomic(var kept) => Leading(kept),
			_ => node,
		};
	}

	/// <summary>
	/// What a node can read right after a first token from <paramref name="first"/>, and
	/// whether it can be done after that one token.
	/// </summary>
	/// <remarks>
	/// Only <see cref="Barred"/> asks it. Conservative the way the rest of this file is: a
	/// shape it does not follow — a repetition that may read nothing in front, an external,
	/// a rule it is already inside — answers null, not known, which proves nothing on either
	/// side: neither what the pattern refuses nor what the next part may read.
	/// </remarks>
	static (First? Next, bool Done) Second(Node node, First first, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Second(node, first, graph, seen));

		switch (node)
		{
			case Node.Literal(var text):
				return text.Length == 0 || !First.Chars([new CharRange(text[0], text[0])]).Overlaps(first)
					? (First.None, false)
					: text.Length == 1
						? (First.None, true)
						: (First.Chars([new CharRange(text[1], text[1])]), false);

			case Node.Element(var negated, var ranges, _, var references):
				return negated || references.Count > 0
					? (null, false)
					: First.Chars(ranges).Overlaps(first) ? (First.None, true) : (First.None, false);

			case Node.Choice(var alternatives):
			{
				First? next = First.None;
				var done = false;

				foreach (var one in alternatives)
				{
					var (after, ended) = Second(one, first, graph, seen);

					next  = Or(next, after);
					done |= ended;
				}

				return (next, done);
			}

			case Node.Sequence(var parts):
				return Second(parts, 0, first, graph, seen);

			// A turn that began with the token; whether the repetition may also be skipped is
			// the sequence around it's question (Second over parts).
			case Node.Repeat(var body, var min, var max):
			{
				var (after, ended) = Second(body, first, graph, seen);

				if (ended && max is not 1)
					after = Or(after, Of(body, graph));

				return (after, ended && min <= 1);
			}

			case Node.Capture(_, var held):    return Second(held, first, graph, seen);
			case Node.Atomic(var kept):        return Second(kept, first, graph, seen);
			case Node.Marked(var kept, _):     return Second(kept, first, graph, seen);
			case Node.Construct(var built, _): return Second(built, first, graph, seen);

			case Node.Call(var rule, _):
				return seen.Add(rule) && graph.Bodies.TryGetValue(rule, out var called)
					? Second(called, first, graph, seen)
					: (null, false);

			default:
				return (null, false);
		}
	}

	/// <summary>
	/// <see cref="Second"/> of a sequence from one part on: every part that may read nothing
	/// is tried with the token and passed over, until one that has to read something.
	/// </summary>
	/// <remarks>
	/// Where every part may read nothing the token may belong to what follows the sequence,
	/// which this cannot see; <see cref="Barred"/> asks that of the rule's follow itself.
	/// </remarks>
	static (First? Next, bool Done) Second(
		IReadOnlyList<Node> parts, int from, First first, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		First? next = First.None;
		var done = false;

		// A part that reads nothing and can refuse — a look, a guard — decides whether the
		// pattern matches by something other than the tokens it reads, wherever it stands:
		// `Word & ?!'{'` is not done after a word where a brace follows. Not followed, so
		// nothing is proved.
		for (var i = from; i < parts.Count; i++)
			if (Silent(parts[i]) && parts[i] is not Node.Empty)
				return (null, false);

		for (var i = from; i < parts.Count; i++)
		{
			if (Silent(parts[i]))
				continue;

			if (Of(parts[i], graph).Overlaps(first))
			{
				var (after, ended) = Second(parts[i], first, graph, [.. seen]);

				if (ended)
				{
					after = Or(after, Following(parts, i + 1, graph));
					ended = RestNullable(parts, i + 1, graph);
				}

				next  = Or(next, after);
				done |= ended;
			}

			if (!Nullable(parts[i], graph))
				break;
		}

		return (next, done);
	}

	/// <summary>Both, where both are known; not known where either is not.</summary>
#if DOTGRAM_HOT
	[System.Runtime.CompilerServices.MethodImpl((System.Runtime.CompilerServices.MethodImplOptions)512)] // AggressiveOptimization: an experiment of a measurement
#endif
	static First? Or(First? one, First? other)
	{
		return one is null || other is null || one.Anything || other.Anything ? null : one.Or(other);
	}

	/// <summary>What a node can match when it matches exactly one token, or nothing.</summary>
	/// <remarks>
	/// A narrower question than <see cref="Of"/>, and the one a committed reading turns on.
	/// Where no reading of the node is one token long the answer is <see cref="First.None"/>,
	/// which overlaps nothing — so a shape that has to read two things before it is done
	/// cannot take one thing that belonged to somebody else.
	/// </remarks>
	static First Only(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Only(node, graph, seen));

		switch (node)
		{
			case Node.Literal(var text):
				return text.Length == 1 ? First.Chars([new CharRange(text[0], text[0])]) : First.None;

			case Node.Element(var negated, var ranges, _, var references):
				return negated || references.Count > 0 ? First.All : First.Chars(ranges);

			case Node.Choice(var alternatives):
			{
				var made = First.None;

				foreach (var one in alternatives)
					made = made.Or(Only(one, graph, seen));

				return made;
			}

			// One thing read and the rest reading nothing. A lookahead and a guard read
			// nothing; an optional inside may or may not, and where it does the sequence is
			// two tokens long and not this question's business.
			case Node.Sequence(var parts):
			{
				var made  = First.None;
				var found = false;

				// A refusal in front narrows what the one token may be, exactly as it does
				// in `Following` — `?!WindowClause & Identifier` reads a name and not the
				// word that opens the clause after it, and a rule that says so should not
				// be told it might take one.
				First? admits = null;

				foreach (var part in parts)
				{
					if (!found &&
						part is Node.Lookahead(false, var refused) &&
						OneCharacter(refused, graph, []) &&
						Of(refused, graph) is { IsKnown: true } barred)
					{
						var admitted = First.Chars(Complement(First.Normalized(barred.Ranges)));

						admits = admits is { } narrowed ? narrowed.And(admitted) : admitted;

						continue;
					}

					if (Silent(part) || Nullable(part, graph))
						continue;

					if (found)
						return First.None;

					made  = Only(part, graph, seen);
					found = true;
				}

				return found ? admits is { } bound ? made.And(bound) : made : First.None;
			}

			case Node.Repeat(var body, var min, var max):
				return min <= 1 && max is not 0 ? Only(body, graph, seen) : First.None;

			case Node.Capture(_, var held):    return Only(held, graph, seen);
			case Node.Atomic(var kept):        return Only(kept, graph, seen);
			case Node.Marked(var kept, _):     return Only(kept, graph, seen);
			case Node.Construct(var built, _): return Only(built, graph, seen);

			case Node.Call(var rule, _):
				return seen.Add(rule) && graph.Bodies.TryGetValue(rule, out var called)
					? Only(called, graph, seen)
					: First.None;

			default:
				return First.None;
		}
	}

	static void Walk(
		Node node, RuleSymbol rule, Decl.Rule declaration,
		List<GramDiagnostic> reported, RecognitionGraph graph, RuleSymbol? seam)
	{
		if (node is Node.Sequence(var parts))
		{
			for (var i = 0; i < parts.Count - 1; i++)
			{
				if (!Undecided(parts, i, graph, seam))
					continue;

				reported.Add(new GramDiagnostic(
					Ambiguous,
					$"In '{rule.Name}', the repetition '{parts[i]}' can begin with the same input as " +
					"what follows it, so where it ends is decided by backtracking rather than by the " +
					"grammar. It parses, and the reading you get is the one the engine happened to "   +
					"find. It is also what stops the rule being read from a stream, where an element " +
					"handed over cannot be taken back (docs/syntax.md §6.3).",
					declaration.At.Position,
					declaration.At.Length,
					GramSeverity.Info));
			}
		}

		foreach (var child in Children(node))
			Walk(child, rule, declaration, reported, graph, seam);
	}

	/// <summary>
	/// Whether where a repetition ends is decided by backtracking rather than by the
	/// grammar.
	/// </summary>
	/// <remarks>
	/// Only a repetition that may stop of its own accord — one with no upper bound it can
	/// reach without the input saying so. <c>X{3}</c> ends where it ends, and nothing about
	/// what follows can move it.
	/// </remarks>
	/// <param name="parts">The sequence it is one of.</param>
	/// <param name="at">Where in that sequence it is.</param>
	public static bool Undecided(
		IReadOnlyList<Node> parts, int at, RecognitionGraph graph, RuleSymbol? seam = null)
	{
		if (parts is null) throw new ArgumentNullException(nameof(parts));
		if (graph is null) throw new ArgumentNullException(nameof(graph));

		if (at >= parts.Count - 1 || parts[at] is not Node.Repeat(var body, _, null))
			return false;

		// The seam is discounted on both sides. A turn that begins with the namespace's
		// trivia overlaps a continuation that begins with the same trivia on every space
		// — but the two readings of that space are one seam split two ways, not a choice
		// the input decides, so the question is asked of what stands past the seams.
		return Of(PastSeam(body, seam), graph)
			.Overlaps(Following(parts, at + 1, graph, seam));
	}

	/// <summary>The node with a leading application of the seam taken off, for First.</summary>
	static Node PastSeam(Node node, RuleSymbol? seam)
	{
		return seam is not null &&
		node is Node.Sequence(var parts) &&
		parts.Count > 1 &&
		parts[0] is Node.Call(var called, _) &&
		ReferenceEquals(called, seam)
			? parts.Count == 2 ? parts[1] : new Node.Sequence([.. parts.Skip(1)])
			: node;
	}

	static bool IsSeamCall(Node node, RuleSymbol? seam)
	{
		return seam is not null && node is Node.Call(var called, _) && ReferenceEquals(called, seam);
	}

	/// <summary>
	/// Whether every reading of a node consumes exactly one character, and it reads one wherever
	/// its first set admits the character there.
	/// </summary>
	/// <remarks>
	/// The second half is what a refusal of it is read for: that it refuses exactly the characters
	/// it begins with, as <see cref="Following"/> narrows them. A part that reads nothing and can
	/// refuse breaks it, unless it is a look in front decided by the same character, which narrows
	/// that set exactly — <c>?!Keyword &amp; Word</c> over kinds. Anywhere else it decides by
	/// something else: <c>?!(Word &amp; ?!'{')</c> refuses a word only where no brace follows, and
	/// taken as refusing every word it told the rule it stood in that it could begin with nothing
	/// but what came after the word.
	/// </remarks>
	static bool OneCharacter(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => OneCharacter(node, graph, seen));

		return node switch
		{
			Node.Literal(var text) => text.Length == 1,
			Node.Element(_, _, _, var references) => references.Count == 0,
			Node.Choice(var alternatives) { Selection: null } => alternatives.All(one => OneCharacter(one, graph, seen)),
			Node.Sequence(var parts) => OneCharacter(parts, graph, seen),
			Node.Capture(_, var held) => OneCharacter(held, graph, seen),
			Node.Atomic(var body) => OneCharacter(body, graph, seen),
			Node.Marked(var body, _) => OneCharacter(body, graph, seen),
			Node.Construct(var built, _) => OneCharacter(built, graph, seen),
			Node.Bind(_, var bound, _) => OneCharacter(bound, graph, seen),
			Node.Repeat(var body, var min, var max) => min == 1 && max == 1 && OneCharacter(body, graph, seen),
			Node.Call(var called, _) => seen.Add(called) &&
													   graph.Bodies.TryGetValue(called, out var body) &&
													   OneCharacter(body, graph, seen),
			_ => false,
		};
	}

	/// <summary>
	/// <see cref="OneCharacter(Node, RecognitionGraph, HashSet{RuleSymbol})"/> of a sequence: looks
	/// decided by the character in front of it, then the one part that reads it.
	/// </summary>
	static bool OneCharacter(IReadOnlyList<Node> parts, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		var read = false;

		foreach (var part in parts)
		{
			if (part is Node.Empty)
				continue;

			if (!read && part is Node.Lookahead(_, var looked) &&
				OneCharacter(looked, graph, seen) && Of(looked, graph).IsKnown)
			{
				continue;
			}

			if (read || !OneCharacter(part, graph, seen))
				return false;

			read = true;
		}

		return read;
	}

	/// <summary>A part that reads nothing: a look, a guard, or nothing at all.</summary>
	static bool Silent(Node node)
	{
		return node is Node.Empty or Node.Guard or Node.Lookahead or Node.Behind or Node.Glue or Node.Reading;
	}

	/// <summary>What the rest of a sequence can begin with, skipping what may match nothing.</summary>
	public static First Following(
		IReadOnlyList<Node> parts, int from, RecognitionGraph graph, RuleSymbol? seam = null)
	{
		return Following(parts, from, graph, seam, ByRule(graph));
	}

	static First Following(
		IReadOnlyList<Node> parts, int from, RecognitionGraph graph, RuleSymbol? seam,
		IReadOnlyDictionary<RuleSymbol, First> byRule)
	{
		var ranges  = new List<CharRange>();
		var nothing = true;

		// A positive lookahead met before anything could consume is a constraint on
		// everything after it: whatever the rest begins with must also be what the
		// lookahead's body begins with, here. It is what lets `?="@(" & text: @CSharp`
		// begin with '@' — the external alone can only answer "anything", and that one
		// answer used to poison every first set the C# expression was reachable from,
		// which is every operand of the notation.
		First? expects = null;

		for (var i = from; i < parts.Count; i++)
		{
			if (IsSeamCall(parts[i], seam))
				continue;

			// Not by a body that may begin with a repetition that recovers: what it begins with is
			// any character (LedByRecovery), and narrowed by a good element's first set, the rest
			// was entered only where one could begin.
			if (nothing &&
				parts[i] is Node.Lookahead(true, var expected) &&
				!Nullable(expected, graph) &&
				!LedByRecovery(expected, graph) &&
				Inner(expected, graph, byRule) is { IsKnown: true } ahead)
			{
				expects = expects is { } held ? held.And(ahead) : ahead;

				continue;
			}

			// A negative lookahead of one character is the mirror: the rest may not begin
			// with what it refuses. Only where every reading of the refused body is exactly
			// one character — a keyword over kinds, a single literal, a class — does the
			// refusal say anything about the first character alone: `?!"CASE"` over
			// characters refuses `CASE`, not every word beginning with `C`. This is what
			// tells `?!Reserved & Identifier` from the keywords over kinds, where a word is
			// one kind whether it is reserved or not.
			if (nothing &&
				parts[i] is Node.Lookahead(false, var refused) &&
				OneCharacter(refused, graph, []) &&
				Inner(refused, graph, byRule) is { IsKnown: true } barred)
			{
				var admitted = First.Chars(Complement(First.Normalized(barred.Ranges)));

				expects = expects is { } narrowed ? narrowed.And(admitted) : admitted;

				continue;
			}

			var first = Inner(parts[i], graph, byRule);

			if (expects is { } bound)
				first = first.And(bound);

			if (first.Anything)
				return First.All;

			if (first.Nothing)
				continue;

			nothing = false;
			ranges.AddRange(first.Ranges);

			// Something that must consume settles it; anything optional and the one after
			// it could be what actually follows.
			if (!Nullable(parts[i], graph))
				break;

			// Past a part that may have consumed, the position is no longer where the
			// lookahead looked, and the constraint may not be carried further.
			expects = null;
		}

		return nothing ? First.None : First.Chars(ranges);
	}

	/// <summary>What a node can begin with.</summary>
	public static First Of(Node node, RecognitionGraph graph)
	{
		return Inner(node, graph, ByRule(graph));
	}

	/// <summary>
	/// What a node begins with, kept on the graph once what the rules begin with has settled
	/// and asked of the settled answers; worked out afresh while it is still growing.
	/// </summary>
	/// <remarks>
	/// Everything that walks into a node's parts comes through here, and not only the first
	/// question: a choice's alternatives, a sequence's parts, the body of a repetition are
	/// asked again by every node around them, and each answer was lists of ranges built,
	/// sorted and merged once more.
	/// </remarks>
	static First Inner(Node node, RecognitionGraph graph, IReadOnlyDictionary<RuleSymbol, First> byRule)
	{
		if (!graph.FirstSettled || !ReferenceEquals(byRule, graph.FirstByRule))
			return Of(node, graph, byRule);

		var known = graph.FirstByNode ??= new Dictionary<Node, First>(NodeIdentity.Instance);

		if (!known.TryGetValue(node, out var first))
			known[node] = first = Of(node, graph, byRule);

		return first;
	}

	/// <summary>
	/// What each rule can begin with, as the least set that satisfies every rule at once.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A grammar's rules call each other and themselves, so this is not a walk: it is the
	/// least fixed point of the same kind of equations <c>Nullable</c> and <c>FOLLOW</c> are
	/// already solved as. Every rule starts at nothing and is recomputed until nothing changes.
	/// The step is not monotone for every grammar (a part that begins with nothing can let more
	/// through than a real answer), so the loop watches for a state it has already been in and
	/// stops there instead of going round for ever (see <c>ByRule</c>).
	/// </para>
	/// <para>
	/// What it replaces answered "anything" on re-entering a rule already being walked. That
	/// is sound, and it is Top — and Top at the head of a rule is Top for everything that
	/// contains it. <c>A = B | 'a'</c> with <c>B = A | 'b'</c> has the perfectly ordinary
	/// answer <c>{a, b}</c> and used to have none, and every proof that rests on knowing
	/// what something begins with was that much weaker for it.
	/// </para>
	/// <para>
	/// A rule with no body — a built-in, an external recognizer — stays "anything", which is
	/// the honest answer: what it accepts is the host's knowledge and not the grammar's.
	/// </para>
	/// </remarks>
	static IReadOnlyDictionary<RuleSymbol, First> ByRule(RecognitionGraph graph)
	{
		if (graph.FirstByRule is { } settled)
			return settled;

		var estimates = new Dictionary<RuleSymbol, First>();

		foreach (var rule in graph.Rules)
			estimates[rule] = graph.Bodies.ContainsKey(rule) ? First.None : First.All;

		// Set before the loop, so a rule reached while its own answer is still being worked
		// out reads the estimate rather than starting the walk again.
		graph.FirstByRule = estimates;

		// Every body contributes once. Later only callers of a changed estimate need
		// another visit; unrelated rules cannot learn anything from that change.
		var pending = new Queue<RuleSymbol>(graph.Rules);
		var queued = new HashSet<RuleSymbol>(graph.Rules);
		var calls = graph.Calls;

		// Whether the loop has gone round: it is a machine whose whole state is the answers and the
		// queue, and every step is decided by that state alone, so it runs for ever exactly when it
		// comes back to a state it was in. Brent's way finds that: the state is kept at steps 1, 2,
		// 4, 8 and so on, and every step is held to the one kept. Two sums say cheaply where the
		// states cannot be the same; where they may be, the answers and the queue are compared
		// whole, so a loop that would have settled is never taken for one that goes round.
		var index = new Dictionary<RuleSymbol, int>();

		foreach (var rule in graph.Rules)
			index[rule] = index.Count;

		var answers = 0UL;
		var waiting = 0UL;

		foreach (var rule in graph.Rules)
		{
			answers += Mix(index[rule], estimates[rule]);
			waiting += Mix(index[rule]);
		}

		var kept      = Keep();
		var steps     = 0L;
		var nextKeep  = 1L;

		while (pending.Count > 0)
		{
			var rule = pending.Dequeue();
			queued.Remove(rule);
			waiting -= Mix(index[rule]);

			if (graph.Bodies.TryGetValue(rule, out var body))
			{
				var next = Of(body, graph, estimates);

				// Gone round: from here every answer is joined with the one before, which only
				// climbs, and the grammar is refused (GramCompiler, GRAM4057).
				if (graph.FirstUnsettled is not null)
					next = estimates[rule].Or(next);

				if (!Same(next, estimates[rule]))
				{
					answers += Mix(index[rule], next) - Mix(index[rule], estimates[rule]);
					estimates[rule] = next;

					foreach (var caller in calls.CalledBy(rule))
						if (queued.Add(caller))
						{
							pending.Enqueue(caller);
							waiting += Mix(index[caller]);
						}
				}
			}

			if (graph.FirstUnsettled is not null)
				continue;

			steps++;

			if (answers == kept.Answers && waiting == kept.Waiting && pending.Count == kept.Queue.Length && Returned(kept))
			{
				graph.FirstUnsettled = rule;

				continue;
			}

			if (steps == nextKeep)
			{
				kept     = Keep();
				nextKeep = steps * 2;
			}
		}

		graph.FirstSettled = true;

		return estimates;

		(ulong Answers, ulong Waiting, First[] Estimates, RuleSymbol[] Queue) Keep()
		{
			var held = new First[index.Count];

			foreach (var pair in index)
				held[pair.Value] = estimates[pair.Key];

			return (answers, waiting, held, [.. pending]);
		}

		bool Returned((ulong Answers, ulong Waiting, First[] Estimates, RuleSymbol[] Queue) state)
		{
			var at = 0;

			foreach (var rule in pending)
				if (!ReferenceEquals(rule, state.Queue[at++]))
					return false;

			foreach (var pair in index)
				if (!Same(estimates[pair.Key], state.Estimates[pair.Value]))
					return false;

			return true;
		}
	}

	/// <summary>
	/// Works out what each rule begins with, if nothing has yet, and says a rule of the loop that
	/// went round rather than settling, or null where it settled.
	/// </summary>
	internal static RuleSymbol? Unsettled(RecognitionGraph graph)
	{
		ByRule(graph);

		return graph.FirstUnsettled;
	}

	/// <summary>A rule's place, scrambled: what a set of rules sums to.</summary>
	static ulong Mix(int rule)
	{
		var mixed = (ulong)rule * 0x9E3779B97F4A7C15UL + 0x632BE59BD9B4E019UL;

		mixed ^= mixed >> 31;
		mixed *= 0xBF58476D1CE4E5B9UL;

		return mixed ^ (mixed >> 29);
	}

	/// <summary>A rule's place and its answer, scrambled: what the answers sum to.</summary>
	static ulong Mix(int rule, First first)
	{
		var mixed = Mix(rule) ^ (first.Anything ? 1UL : 0) ^ (first.Nothing ? 2UL : 0) ^
			(first.Ends ? 4UL : 0) ^ (first.Stops ? 8UL : 0);

		foreach (var range in first.Ranges)
			mixed = Mix((int)(mixed ^ (mixed >> 32)) ^ (range.From << 16 | range.To));

		return mixed;
	}

	/// <summary>Whether two sets are the same set.</summary>
	/// <remarks>
	/// Written out because <see cref="First"/> is a record whose ranges are a list, so its
	/// own equality compares that list by reference — never equal here, and the loop above
	/// would never have stopped. <see cref="First.Normalized"/> sorts and merges, so equal
	/// sets really do have equal sequences.
	/// </remarks>
#if DOTGRAM_HOT
	[System.Runtime.CompilerServices.MethodImpl((System.Runtime.CompilerServices.MethodImplOptions)512)] // AggressiveOptimization: an experiment of a measurement
#endif
	public static bool Same(First one, First other)
	{
		if (one.Anything != other.Anything || one.Nothing != other.Nothing || one.Ends != other.Ends ||
			one.Stops != other.Stops)
			return false;

		if (one.Ranges.Count != other.Ranges.Count)
			return false;

		for (var at = 0; at < one.Ranges.Count; at++)
			if (one.Ranges[at] != other.Ranges[at])
				return false;

		return true;
	}

	/// <summary>
	/// An element's characters, callable before a graph exists.
	/// </summary>
	/// <remarks>
	/// The normalizer asks while it is still building the graph — §4.6 has to decide at
	/// weave time whether a literal's characters continue a word — and an element needs no
	/// graph to answer: its ranges, its categories expanded, its negation complemented.
	/// A reference inside makes the honest answer "anything".
	/// </remarks>
	public static First OfElement(Node.Element element)
	{
		if (element is null)
			throw new ArgumentNullException(nameof(element));

		if (element.References.Count > 0)
			return First.All;

		IReadOnlyList<CharRange> known;

		if (element.Categories.Count == 0)
			known = First.Normalized(element.Ranges);
		else if (element.Ranges.Count == 0 && element.Categories.Count == 1)
			known = CategoryRanges(element.Categories[0]);
		else
		{
			var all = new List<CharRange>(element.Ranges);

			foreach (var category in element.Categories)
				all.AddRange(CategoryRanges(category));

			known = First.Normalized(all);
		}

		// Both normalization and its complement produce sorted, maximal ranges.
		// Chars would normalize and copy the same result a second time.
		var ranges = element.IsNegated ? Complement(known) : known;

		return ranges.Count == 0 ? First.None : new First(false, false, ranges);
	}

	static First Of(Node node, RecognitionGraph graph, IReadOnlyDictionary<RuleSymbol, First> byRule)
	{
		switch (node)
		{
			// Everything the recognizer would fold together: the characters whose
			// upper-case form is the first character's. Worked out by the same rule the
			// emitted comparison uses, so the set is exactly the characters that can
			// begin the match — no wider and no narrower.
			case Node.Literal { IgnoreCase: true } literal:
				return literal.Text.Length == 0 ? First.None : Folded(literal.Text[0]);

			case Node.Literal(var text):
				return text.Length == 0
					? First.None
					: new First(false, false, [new CharRange(text[0], text[0])]);

			// A category is a set of characters like any other, and saying "anything"
			// about it was what poisoned every follow set downstream of an identifier:
			// `\p{L}` at the head of a rule made everything after that rule unknowable.
			// A reference is the one honest "anything" left — it is a C# predicate, and
			// what it accepts is the host's knowledge, not the grammar's.
			case Node.Element element:
				return OfElement(element);

			// Consumes nothing, so it begins with nothing — and a lookahead's own first set
			// is not what the sequence begins with, because the operand after it is.
			case Node.Empty:
			case Node.Guard:
			case Node.Lookahead:
			case Node.Behind:
			case Node.Glue:
			case Node.Reading:
				return First.None;

			case Node.Capture  (_,  var captured): return Inner(captured, graph, byRule);
			case Node.Construct(var built, _):     return Inner(built,    graph, byRule);
			case Node.Atomic   (var body):         return Inner(body,     graph, byRule);
			case Node.Marked   (var body, _):      return Inner(body,     graph, byRule);
			case Node.Repeat   (var body, _, _):   return Inner(body,     graph, byRule);
			case Node.Bind     (_, var bound, _):  return Inner(bound,    graph, byRule);
			case Node.Counted  (var body, _, _):   return Inner(body,     graph, byRule);

			// What a reference matches is what its binding matched, so it begins as the bodies
			// the binding is bound to begin. Where one of them reads another binding the answer
			// would lean on that one's, perhaps round again through exclusive routes: anything,
			// which is never wrong. Nullable says whether it may match nothing.
			case Node.Same(var binding, _):
			{
				var bodies = BoundBodies(graph, binding);

				if (bodies.Count == 0)
					return First.All;

				var first = First.None;

				foreach (var body in bodies)
				{
					if (GrammarNormalizer.HoldsBoundText(body))
						return First.All;

					first = first.Or(Inner(body, graph, byRule));
				}

				return first;
			}

			// What has to stop the walk is a cycle, and a cycle is a rule already on the way
			// down — not one met and left somewhere else. Kept as the path rather than as
			// everything visited, so that two alternatives calling the same rule do not make
			// the second one unknowable: it was the first that used the name up.
			// Read off the fixed point rather than walked into. A rule that reaches itself
			// used to answer "anything" — the walk had to stop somewhere and Top is the safe
			// place to stop — and that is the answer that poisoned everything below it: one
			// recursive rule at the head of a grammar made every set containing it
			// unknowable, and with it every proof that rests on knowing.
			case Node.Call(var called, _):
				return byRule.TryGetValue(called, out var settledFor) ? settledFor : First.All;

			case Node.Choice { Selection: not null }:
				return First.All;

			case Node.Choice(var alternatives):
			{
				var ranges  = new List<CharRange>();
				var nothing = true;

				foreach (var alternative in alternatives)
				{
					var first = Inner(alternative, graph, byRule);

					if (first.Anything)
						return First.All;

					if (first.Nothing)
						continue;

					nothing = false;
					ranges.AddRange(first.Ranges);
				}

				return nothing ? First.None : First.Chars(ranges);
			}

			case Node.Sequence(var parts):
				return Following(parts, 0, graph, null, byRule);

			default:
				return First.All;
		}
	}

	/// <summary>
	/// The characters a Unicode category holds, as ranges over the UTF-16 code units the
	/// recognizer reads.
	/// </summary>
	/// <remarks>
	/// Found by asking <see cref="UnicodeCategories.Of"/> once per code unit and once per
	/// category, and cached: the scan is a compile-time cost paid per distinct category a
	/// grammar names, and what it buys is that `\p{L}` stops being "anything" — which is what
	/// let follow sets stay known across an identifier. The generator's own table and never
	/// the runtime's, so that the sets, and the code written from them, are the same whatever
	/// runtime the generator runs on, and the same as what the emitted test admits.
	/// </remarks>
	static IReadOnlyList<CharRange> CategoryRanges(string name)
	{
		lock (_categoryRanges)
		{
			if (_categoryRanges.TryGetValue(name, out var cached))
				return cached;
		}

		var ranges = new List<CharRange>();

		// The graph carries the abbreviation as written — `L`, `Lu` — and the same table
		// the emitter renders tests from says which .NET categories that stands for.
		var members = new List<System.Globalization.UnicodeCategory>();

		foreach (var member in UnicodeCategories.Expand(name))
			if (Enum.TryParse<System.Globalization.UnicodeCategory>(member, out var category))
				members.Add(category);

		if (members.Count > 0)
		{
			var start = -1;

			for (var c = 0; c <= CharRange.Last; c++)
			{
				var inside =
					members.Contains(UnicodeCategories.Of((char)c));

				if (inside && start < 0)
					start = c;
				else if (!inside && start >= 0)
				{
					ranges.Add(new CharRange((char)start, (char)(c - 1)));
					start = -1;
				}
			}

			if (start >= 0)
				ranges.Add(new CharRange((char)start, CharRange.Last));
		}
		else
		{
			// A name this cannot place is not a licence to guess: the whole space is the
			// honest answer, and it arrives as one known range rather than as "anything"
			// so that negation still works over it.
			ranges.Add(CharRange.All);
		}

		lock (_categoryRanges)
			_categoryRanges[name] = ranges;

		return ranges;
	}

	static readonly Dictionary<string, IReadOnlyList<CharRange>> _categoryRanges = [];

	/// <summary>Everything outside a normalized set of ranges.</summary>
	internal static IReadOnlyList<CharRange> Complement(IReadOnlyList<CharRange> ranges)
	{
		var outside = new List<CharRange>(ranges.Count + 1);
		var next    = 0;

		foreach (var range in ranges)
		{
			if (range.From > next)
				outside.Add(new CharRange((char)next, (char)(range.From - 1)));

			next = range.To + 1;
		}

		if (next <= CharRange.Last)
			outside.Add(new CharRange((char)next, CharRange.Last));

		return outside;
	}

	/// <summary>
	/// The characters the case-folded comparison accepts where <paramref name="first"/> is the
	/// literal's first character.
	/// </summary>
	static First Folded(char first)
	{
		return First.Chars(CaseFold.Ranges(first));
	}

	/// <summary>
	/// What must begin the input where a node begins, given what must begin it where the
	/// node ends.
	/// </summary>
	/// <remarks>
	/// A node that must consume something answers for itself. One that may match nothing
	/// leaves the question to what comes after it as well as to itself, so the two are taken
	/// together — the direction that admits too much, and so proves too little, rather than
	/// the one that proves something false.
	/// </remarks>
#if DOTGRAM_HOT
	[System.Runtime.CompilerServices.MethodImpl((System.Runtime.CompilerServices.MethodImplOptions)512)] // AggressiveOptimization: an experiment of a measurement
#endif
	public static First Precedes(Node node, First after, RecognitionGraph graph)
	{
		var first = Of(node, graph);

		return first.Nothing      ? Past(node, after, graph) :
			Nullable(node, graph) ? first.Or(Past(node, after, graph)) :
			first;
	}

	/// <summary>
	/// What follows a node that may read nothing, as seen from where the node begins: the same
	/// set, except that a positional stop (<see cref="First.Stops"/>) behind something that can
	/// refuse is anything.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The stop is worth something only while what follows cannot fail: then nothing is ever asked
	/// back for it. Behind a look, a guard, a selector, a recognizer the host writes — anything that
	/// may read nothing and still refuse — what follows can fail at one place and stop at another,
	/// and from there it may begin with any character at all. Only a node that matches wherever it
	/// stands (<see cref="Unfailing"/>) carries the stop past it.
	/// </para>
	/// <para>
	/// One refusal is known exactly: a negative look over what one character decides,
	/// <c>?![a-z]</c> or a rule that is only that. Past it the stop is where that character is not:
	/// the complement of the class, and the end of the input. That is a set with no stop in it,
	/// since the look can fail; and it is all a give-back asks, which is whether what follows could
	/// succeed where a turn began, on a character the turn read.
	/// </para>
	/// </remarks>
	public static First Past(Node node, First after, RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		if (!after.Stops || Unfailing(node, graph))
			return after;

		return Refused(node, graph) is { } refused
			? after.Unstopped().Or(First.Chars(Complement(refused.Ranges), ends: true))
			: First.All;
	}

	/// <summary>
	/// What a negative look refuses, where it is one over something one character decides —
	/// written in place, or a rule that is nothing else; null for anything more.
	/// </summary>
	internal static First? Refused(Node node, RecognitionGraph graph)
	{
		var seen = new HashSet<RuleSymbol>();

		while (true)
		{
			switch (node)
			{
				case Node.Call(var rule, { Count: 0 }) when seen.Add(rule) && graph.Bodies.TryGetValue(rule, out var body):
					node = body;
					continue;

				case Node.Capture(_, var held):
					node = held;
					continue;

				case Node.Bind(_, var bound, _):
					node = bound;
					continue;

				case Node.Marked(var kept, _):
					node = kept;
					continue;

				case Node.Lookahead(false, var watched) when Decided(watched, graph, seen):
				{
					var first = Of(watched, graph);

					return first.IsKnown && !first.Ends ? first : null;
				}

				default:
					return null;
			}
		}
	}

	/// <summary>Whether a node matches exactly where its first set admits the character in hand.</summary>
	static bool Decided(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Decided(node, graph, seen));

		return node switch
		{
			Node.Literal { IgnoreCase: false } literal => literal.Text.Length == 1,
			// A class of ranges alone: a Unicode category is as exact as the generator's tables, and is
			// left out rather than leaned on here.
			Node.Element(_, _, var categories, var references) => categories.Count == 0 && references.Count == 0,
			Node.Choice(var alternatives) { Selection: null } => alternatives.Count > 0 && alternatives.All(one => Decided(one, graph, seen)),
			Node.Capture(_, var held) => Decided(held, graph, seen),
			Node.Bind(_, var bound, _) => Decided(bound, graph, seen),
			Node.Marked(var kept, _) => Decided(kept, graph, seen),
			Node.Atomic(var kept) => Decided(kept, graph, seen),
			Node.Call(var called, { Count: 0 }) => seen.Add(called) &&
				graph.Bodies.TryGetValue(called, out var body) &&
				Decided(body, graph, seen),
			_ => false,
		};
	}

	/// <summary>
	/// Whether a node matches wherever it stands, reading nothing where it can read nothing else:
	/// an empty node, a repetition that may take no turn, and what is built only of those, of
	/// sequences of them and of choices with one of them among the alternatives.
	/// </summary>
	/// <remarks>
	/// Conservative: a look, a guard, a selector, an external recognizer, anything that reads a
	/// character, and a rule that reaches itself before this is settled all answer no.
	/// </remarks>
	public static bool Unfailing(Node node, RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		var rules = _unfailing.GetValue(graph, static _ => new Dictionary<RuleSymbol, bool>());

		return Unfailing(node, graph, rules);
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RecognitionGraph, Dictionary<RuleSymbol, bool>> _unfailing = new();

	static bool Unfailing(Node node, RecognitionGraph graph, Dictionary<RuleSymbol, bool> rules)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Unfailing(node, graph, rules));

		switch (node)
		{
			case Node.Empty:
				return true;

			case Node.Literal(var text):
				return text.Length == 0;

			case Node.Repeat(var body, var min, _):
				return min == 0 || Unfailing(body, graph, rules);

			case Node.Sequence(var parts):
				foreach (var part in parts)
					if (!Unfailing(part, graph, rules))
						return false;

				return true;

			case Node.Choice { Selection: not null }:
				return false;

			case Node.Choice(var alternatives):
				foreach (var alternative in alternatives)
					if (Unfailing(alternative, graph, rules))
						return true;

				return false;

			case Node.Capture(_, var captured): return Unfailing(captured, graph, rules);
			case Node.Construct(var built, _):  return Unfailing(built,    graph, rules);
			case Node.Atomic(var kept):         return Unfailing(kept,     graph, rules);
			case Node.Marked(var kept, _):      return Unfailing(kept,     graph, rules);
			case Node.Bind(_, var bound, _):    return Unfailing(bound,    graph, rules);

			// No turn at all is always enough where none is asked for; a length may ask for more
			// turns than an upper bound allows, and a reference for text that is not there.
			case Node.Counted(_, CountBound.Items(0), _):
				return true;

			case Node.Call(var called, { Count: 0 }):
			{
				if (rules.TryGetValue(called, out var known))
					return known;

				// Assumed no while it is asked, so a rule that reaches itself answers no.
				rules[called] = false;

				var answer = graph.Bodies.TryGetValue(called, out var body) && Unfailing(body, graph, rules);

				rules[called] = answer;

				return answer;
			}

			default:
				return false;
		}
	}

	/// <summary>Whether a node can match without consuming anything.</summary>
	public static bool Nullable(Node node, RecognitionGraph graph)
	{
		return Nullable(node, graph.RuleIsNullable, graph, null);
	}

	/// <summary>
	/// The same question where the answer for a rule is not settled yet.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Which is the normalizer's case: it computes rule nullability as a fixed point, so
	/// while that is running the answer for a call has to come from the estimate rather than
	/// from a graph that does not exist. That is the only thing the two callers differ in,
	/// and it used to be the reason there were two of this function — with the two drifting
	/// apart in both directions. One did not look inside a repetition, so <c>A+</c> over a
	/// nullable <c>A</c> was called consuming; the other did not know <c>Behind</c>, so a
	/// lookbehind was too. Each was right where the other was wrong, which is what a second
	/// copy of a definition is for.
	/// </para>
	/// <para>
	/// So the shape of a node is answered here, once, and who can answer for a rule is the
	/// parameter.
	/// </para>
	/// <para>
	/// A reference <c>$q</c> matches nothing where what it reads matched nothing, which is a
	/// question about the bindings of <c>q</c> this form cannot see: it answers that it may,
	/// the answer that never calls a loop safe that is not. The form below sees them.
	/// </para>
	/// </remarks>
	public static bool Nullable(Node node, Func<RuleSymbol, bool> rule)
	{
		return Nullable(node, rule, null, null);
	}

	/// <summary>
	/// The same question, with where each binding a reference or a length reads is bound —
	/// the bodies of its <see cref="Node.Bind"/> nodes.
	/// </summary>
	public static bool Nullable(Node node, Func<RuleSymbol, bool> rule, Func<TextBinding, IEnumerable<Node>> bound)
	{
		return Nullable(node, rule, null, bound);
	}

	/// <summary>The same, a recognizer of the host taken to match nothing where <paramref name="hosts"/> says it may.</summary>
	public static bool Nullable(Node node, Func<RuleSymbol, bool> rule, Func<TextBinding, IEnumerable<Node>> bound, bool hosts)
	{
		return Nullable(node, rule, null, bound, hosts);
	}

	/// <param name="hosts">
	/// Whether a recognizer of the host may match nothing (<see cref="StandsStill"/>); otherwise it
	/// is taken at its word, that it consumes.
	/// </param>
	static bool Nullable(
		Node node, Func<RuleSymbol, bool> rule, RecognitionGraph? graph, Func<TextBinding, IEnumerable<Node>>? bound,
		bool hosts = false)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Nullable(node, rule, graph, bound, hosts));

		return node switch
		{
			Node.Empty or Node.Guard or Node.Lookahead or Node.Behind or Node.Glue or Node.Reading => true,
			Node.Literal(var text) => text.Length == 0,
			Node.Element => false,
			Node.External external => external.Stands is not null || hosts && !external.Moves,
			Node.Atomic(var body) => Nullable(body, rule, graph, bound, hosts),
			Node.Marked(var body, _) => Nullable(body, rule, graph, bound, hosts),
			Node.Capture(_, var captured) => Nullable(captured, rule, graph, bound, hosts),
			Node.Construct(var built, _) => Nullable(built, rule, graph, bound, hosts),
			Node.Repeat(var body, var min, _) => min == 0 || Nullable(body, rule, graph, bound, hosts),
			Node.Sequence(var parts) => All(parts, rule, graph, bound, hosts),
			Node.Choice(var alternatives) => Any(alternatives, rule, graph, bound, hosts),
			Node.Call(var called, _) => rule(called),

			// A binding records what its body matched and reads nothing more.
			Node.Bind(_, var body, _) => Nullable(body, rule, graph, bound, hosts),

			// What the binding matched, again: nothing where it may have matched nothing.
			Node.Same(var binding, _) => MayBeEmpty(binding, rule, graph, bound, hosts),

			// A length is zero where the text it measures may be empty, and then so many turns
			// are none.
			Node.Counted(var body, var min, _) => min switch
			{
				CountBound.Items(var count) => count == 0,
				CountBound.Length(var binding, _) => MayBeEmpty(binding, rule, graph, bound, hosts),
				_ => true,
			} || Nullable(body, rule, graph, bound, hosts),

			_ => false,
		};
	}

	static bool All(
		IReadOnlyList<Node> nodes, Func<RuleSymbol, bool> rule, RecognitionGraph? graph, Func<TextBinding, IEnumerable<Node>>? bound,
		bool hosts)
	{
		foreach (var node in nodes)
			if (!Nullable(node, rule, graph, bound, hosts))
				return false;

		return true;
	}

	static bool Any(
		IReadOnlyList<Node> nodes, Func<RuleSymbol, bool> rule, RecognitionGraph? graph, Func<TextBinding, IEnumerable<Node>>? bound,
		bool hosts)
	{
		foreach (var node in nodes)
			if (Nullable(node, rule, graph, bound, hosts))
				return true;

		return false;
	}

	/// <summary>
	/// Whether a turn of a repetition over <paramref name="body"/> can end where it began only
	/// through a recognizer of the host: the body reads something on every path the grammar spells,
	/// and may read nothing once a recognizer is let match nothing.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The nullability GRAM4001 asks takes a recognizer at its word, that it consumes: that is what
	/// its <c>ref</c> says. Nothing in §7.2 asks it to move when it succeeds, though, so a recognizer
	/// may answer yes and leave the position where it was — and then, since its answer depends only
	/// on its arguments and the text, every turn after it would answer the same way, and the
	/// repetition would go round for ever. These are the repetitions whose emitted loop ends at a
	/// turn that ended where it began; every other one cannot have such a turn and is written as
	/// it always was.
	/// </para>
	/// <para>
	/// The rules are worked out once a graph, as a fixed point over the rules' own nullability,
	/// and not at all for a grammar that calls no recognizer.
	/// </para>
	/// </remarks>
	public static bool StandsStill(Node body, RecognitionGraph graph)
	{
		var standing = _standing.GetValue(graph, static graph => StandingRules(graph));

		if (ReferenceEquals(standing, NoRecognizers))
			return false;

		return Nullable(body, standing.Contains, graph, null, hosts: true) && !Nullable(body, graph);
	}

	/// <summary>
	/// The rules that may match nothing once a recognizer may, or <see cref="NoRecognizers"/> where no
	/// rule calls one.
	/// </summary>
	static HashSet<RuleSymbol> StandingRules(RecognitionGraph graph)
	{
		// A recovery's synchronization is read as much as a body is, and is not under one.
		static bool Calls(Node read)
		{
			return NodeWalk.Descendants(read).Any(static node => node is Node.External);
		}

		if (!graph.Bodies.Values.Any(Calls) && !graph.Recoveries.Values.Any(static one => Calls(one.Sync)))
			return NoRecognizers;

		var standing = new HashSet<RuleSymbol>();

		foreach (var pair in graph.Nullable)
			if (pair.Value)
				standing.Add(pair.Key);

		for (var grew = true; grew; )
		{
			grew = false;

			foreach (var pair in graph.Bodies)
				if (!standing.Contains(pair.Key) && Nullable(pair.Value, standing.Contains, graph, null, hosts: true))
				{
					standing.Add(pair.Key);
					grew = true;
				}
		}

		return standing;
	}

	/// <summary>Whether a recognizer of the host is called anywhere, and so whether anything may stand still through one.</summary>
	internal static bool HostsMayStand(RecognitionGraph graph)
	{
		return !ReferenceEquals(_standing.GetValue(graph, static graph => StandingRules(graph)), NoRecognizers);
	}

	/// <summary>
	/// Whether a node may match nothing once a recognizer of the host may: the nullability
	/// <see cref="StandsStill"/> asks of a turn, asked of any part (<see cref="Reentry"/>).
	/// </summary>
	internal static bool MayStandStill(Node node, RecognitionGraph graph)
	{
		var standing = _standing.GetValue(graph, static graph => StandingRules(graph));

		if (ReferenceEquals(standing, NoRecognizers))
			return Nullable(node, graph);

		return Nullable(node, standing.Contains, graph, null, hosts: true);
	}

	static readonly HashSet<RuleSymbol> NoRecognizers = [];

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RecognitionGraph, HashSet<RuleSymbol>> _standing = new();

	/// <summary>
	/// Whether <paramref name="node"/> may begin with a repetition that recovers: one that steps over
	/// a bad first element whatever character it begins with (§8.2), so that what the node begins
	/// with is any character, whatever <see cref="Of"/> says.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <see cref="Of"/> answers what a good element begins with, and is left so where it stands for
	/// what follows something: a repetition before such a one is proved never to give a turn back on
	/// it, and a part of a stream to be read once, and widened there it would take both from every
	/// feed that reads a header and then its records. Where a node is <em>entered</em> on the
	/// character in hand — an alternative of a choice, an optional, a turn of a repetition — and
	/// where a turn of its own is proved never to be given back, this is asked as well: entered only
	/// where a good element could begin, a recovering rule reached through a choice or an optional
	/// was refused where reading it steps over its bad first element, and a rule means one thing
	/// everywhere it is called.
	/// </para>
	/// <para>
	/// Worked out once a graph, as a fixed point over the rules that begin with one, and not at
	/// all for a grammar that recovers nowhere.
	/// </para>
	/// </remarks>
	public static bool LedByRecovery(Node node, RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		if (graph.Recoveries.Count == 0)
			return false;

		var led = _ledByRecovery.GetValue(graph, static graph => RulesLedByRecovery(graph));

		return LedByRecovery(node, graph, led.Contains);
	}

	static bool LedByRecovery(Node node, RecognitionGraph graph, Func<RuleSymbol, bool> rule)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => LedByRecovery(node, graph, rule));

		switch (node)
		{
			case Node.Repeat when graph.Recoveries.ContainsKey(node):
				return true;

			case Node.Repeat   (var body, _, _):   return LedByRecovery(body,     graph, rule);
			case Node.Capture  (_, var captured):  return LedByRecovery(captured, graph, rule);
			case Node.Construct(var built, _):     return LedByRecovery(built,    graph, rule);
			case Node.Atomic   (var body):         return LedByRecovery(body,     graph, rule);
			case Node.Marked   (var body, _):      return LedByRecovery(body,     graph, rule);
			case Node.Bind     (_, var bound, _):  return LedByRecovery(bound,    graph, rule);
			case Node.Counted  (var body, _, _):   return LedByRecovery(body,     graph, rule);

			case Node.Call(var called, _):
				return rule(called);

			case Node.Choice(var alternatives):
				foreach (var alternative in alternatives)
					if (LedByRecovery(alternative, graph, rule))
						return true;

				return false;

			// A part that may read nothing leaves the next one to begin the sequence too.
			case Node.Sequence(var parts):
				foreach (var part in parts)
				{
					if (LedByRecovery(part, graph, rule))
						return true;

					if (!Nullable(part, graph))
						return false;
				}

				return false;

			default:
				return false;
		}
	}

	static HashSet<RuleSymbol> RulesLedByRecovery(RecognitionGraph graph)
	{
		var led = new HashSet<RuleSymbol>();

		for (var grew = true; grew; )
		{
			grew = false;

			foreach (var pair in graph.Bodies)
				if (!led.Contains(pair.Key) && LedByRecovery(pair.Value, graph, led.Contains))
				{
					led.Add(pair.Key);
					grew = true;
				}
		}

		return led;
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RecognitionGraph, HashSet<RuleSymbol>> _ledByRecovery = new();

	/// <summary>
	/// Whether the text a binding holds may be empty: whether any of the bodies it is bound to
	/// may match nothing.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Bindings of one name on routes that exclude each other are one binding, so it may have
	/// several bodies, and one may read another binding: <c>$a: $b</c>. Two such bodies can
	/// read each other on two exclusive routes, and the walk keeps the bindings it is inside so
	/// that it does not go round: one met again answers no, as a rule met again answers its
	/// estimate in a fixed point. The question is a disjunction, so a body that may be empty
	/// is found without going round at all.
	/// </para>
	/// <para>
	/// Where nobody says where the binding is bound, it may be empty: the answer that never
	/// calls a loop safe that is not.
	/// </para>
	/// </remarks>
	static bool MayBeEmpty(
		TextBinding binding, Func<RuleSymbol, bool> rule, RecognitionGraph? graph, Func<TextBinding, IEnumerable<Node>>? bound,
		bool hosts = false)
	{
		var bodies = bound is not null ? bound(binding) : graph is not null ? BoundBodies(graph, binding) : null;

		if (bodies is null)
			return true;

		var inside = Ambient.Current.InsideBindings ??= new HashSet<TextBinding>();

		if (!inside.Add(binding))
			return false;

		try
		{
			var any   = false;
			var empty = false;

			foreach (var body in bodies)
			{
				any = true;

				if (Nullable(body, rule, graph, bound, hosts))
				{
					empty = true;

					break;
				}
			}

			return empty || !any;
		}
		finally
		{
			inside.Remove(binding);
		}
	}

	/// <summary>The bodies each binding of a graph is bound to, gathered at the first reference asked about.</summary>
	/// <remarks>
	/// Gathered lazily and only then: a grammar that binds nothing is never walked for it, and
	/// a graph's bodies do not change once it is made.
	/// </remarks>
	internal static IReadOnlyList<Node> BoundBodies(RecognitionGraph graph, TextBinding binding)
	{
		var index = _boundBodies.GetValue(graph, static graph =>
		{
			var found = new Dictionary<TextBinding, List<Node>>();

			foreach (var body in graph.Bodies.Values)
				foreach (var node in NodeWalk.Descendants(body))
					if (node is Node.Bind(var bound, var held, _))
					{
						if (!found.TryGetValue(bound, out var list))
							found[bound] = list = [];

						list.Add(held);
					}

			return found;
		});

		return index.TryGetValue(binding, out var bodies) ? bodies : [];
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RecognitionGraph, Dictionary<TextBinding, List<Node>>> _boundBodies = new();

	static IEnumerable<Node> Children(Node node)
	{
		switch (node)
		{
			case Node.Sequence (var parts):        return parts;
			case Node.Choice   (var alternatives): return alternatives;
			case Node.Repeat   (var body, _, _):   return [body];
			case Node.Capture  (_, var captured):  return [captured];
			case Node.Construct(var built, _):     return [built];
			case Node.Atomic   (var body):         return [body];
			case Node.Marked   (var body, _):      return [body];
			case Node.Bind     (_, var bound, _):  return [bound];
			case Node.Counted  (var body, _, _):   return [body];
			default:                               return [];
		}
	}
}
