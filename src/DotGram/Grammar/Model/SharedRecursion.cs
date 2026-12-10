using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// Ordered choices that defer their decision past a nested instance of the recursion they stand
/// in, so that every level of a nest is read once for each alternative that reads it before the
/// decision: r to the depth.
/// </summary>
/// <remarks>
/// <para>
/// Let <c>C = A1 | … | Am</c> stand in a rule <c>R</c> of a recursion cycle <c>S</c> of the call
/// graph. Where some <c>Ai</c> and a later <c>Aj</c> read one text <c>u</c> from where <c>C</c>
/// stands, and on the way both enter a rule of <c>S</c> at the same token, the text holds a
/// nested construct in which <c>C</c> can occur again. If the token that refuses <c>Ai</c> comes
/// after that construct, <c>Ai</c> reads it in full and is refused, and <c>Aj</c> reads it in full
/// again: <c>T(k) = 2 T(k - 1)</c> for a nest <c>k</c> deep. Every exponential reading found in the
/// SQL and expression grammars had this shape (a bracketed condition against a predicate that
/// begins with a bracket, a row against a bracketed value, a named function against a call by the
/// same name).
/// </para>
/// <para>
/// Decided by a lock-step simulation of each ordered pair of alternatives over the letters of the
/// normalized graph (kinds, where the grammar is cut in two; characters otherwise). A
/// configuration is a node to read and a continuation: the rest of the rule and the returns of the
/// calls entered. Both configurations are advanced over letters that overlap; a call pushes, a
/// return pops. Entering a rule of <c>S</c> in both configurations on the same letter is a joint
/// entry. Two joint entries are level 2, a joint entry into <c>R</c> itself is level 3, one into
/// any other rule of <c>S</c> is level 1; the pair is told only if both configurations can still
/// read one more letter together after it, which is what makes the decision come after the nest.
/// </para>
/// <para>
/// The choices asked are the explicit <c>|</c> that is not a <c>switch</c> (a <c>switch</c> is
/// decided once, by its selector, and its cases are never tried in turn), and the implicit ones:
/// an option against nothing, a repetition's next turn against its exit, and a positive lookahead
/// against what follows it, which reads its text a second time. A continuation ends at the end of
/// the rule (over kinds a rule answers once, so nothing after it gives the choice back) and at the
/// end of braces around the choice, which commit what the choice read.
/// </para>
/// <para>
/// What separates two alternatives: a <c>?!</c> whose body is a finite set of letter sequences of
/// up to <see cref="LookLetters"/> letters, honoured exactly; and over kinds, the kinds themselves,
/// so that a reserved word is not an identifier. A <c>when</c> is read as nothing, which tells too
/// much, and the pair is marked as guarded so that a reader knows a guard may separate it. Other
/// looks read nothing.
/// </para>
/// <para>
/// Not a proof either way. The search is held to cut-offs (<see cref="Recursion"/>,
/// <see cref="Stack"/>, <see cref="Depth"/>, <see cref="States"/>): a shared prefix longer than
/// <see cref="Depth"/> letters before the nested construct is not seen, nor is one that needs a
/// rule more than <see cref="Recursion"/> times on one stack. A rule marked <c>?</c>, whose answer
/// can be asked for again by its caller, is asked only within its own body.
/// </para>
/// <para>
/// Those cut-offs bound how deep the search reads, not how wide. Rules that can read nothing and
/// call one another reach one node along every order of the calls, and an expansion that kept
/// apart what told those ways apart — the calls on the way as they were made, the repetitions
/// passed — grew with the power of the rules: ten of them took the search past ten gigabytes. What
/// is read from a node depends only on the node, the rest of the reading, and the set of the
/// cycle's rules entered on the way (with the guard, the letters excluded and the looks under way),
/// so a node is read once for each of those; an order of the same rules that comes later adds
/// steps that the first order's already answer, since a pair is decided by the set and the first
/// witness found stands. A node met again while it is being read comes back to where it stands
/// without a letter, which a grammar that compiles never does, and is not read again.
/// </para>
/// <para>
/// That is not a bound in the size of the grammar: the rests and the sets can still multiply where
/// a few dozen rules may all read nothing and all call one another. So the cost is held too, one
/// expansion to <see cref="Spread"/> nodes and the whole search to <see cref="EffortPerPair"/> steps
/// for each pair it has to ask (at least <see cref="EffortFloor"/>), so that a large grammar has a
/// budget of its size; the rules whose pairs a budget cut or left unasked are told
/// (<see cref="Result.Incomplete"/>, GRAM4068) rather than silently answered in part. No grammar of
/// the repository, and no random grammar of up to eight such rules, comes near either.
/// </para>
/// </remarks>
static class SharedRecursion
{
	/// <summary>The level from which a pair is told and its cycle remembered: two joint entries into the cycle, or one into the rule itself. One joint entry is information only.</summary>
	public const int Remembered = 2;

	/// <summary>How many times one rule may be on a configuration's stack; a call past it is cut. A cut-off, not a proof.</summary>
	const int Recursion = 2;

	/// <summary>How many calls deep a configuration's stack may grow; a call past it is cut. A cut-off, not a proof.</summary>
	const int Stack = 48;

	/// <summary>How many letters one pair is simulated for. A cut-off, not a proof: a longer shared prefix is not seen.</summary>
	const int Depth = 14;

	/// <summary>How many pairs of configurations one pair of alternatives may visit. A cut-off, not a proof.</summary>
	const int States = 3000;

	/// <summary>The longest letter sequence a <c>?!</c> is honoured for; a longer look reads nothing.</summary>
	const int LookLetters = 3;

	/// <summary>How many sequences a <c>?!</c> may stand for before it reads nothing.</summary>
	const int LookSequences = 400;

	/// <summary>How many nodes one expansion may pass through without reading a letter before it is cut.</summary>
	const int Nested = 400;

	/// <summary>
	/// How many nodes one expansion may pass through; the rest of it is cut, and its rules told
	/// (GRAM4068). A budget, not a cut-off: the widest expansion of the repository's grammars passes
	/// through fewer than two thousand.
	/// </summary>
	public const int Spread = 200_000;

	/// <summary>
	/// How many steps (<see cref="Result.Work"/>) one search may take for each pair of alternatives it
	/// has to ask, before it stops asking and tells the rules it did not finish (GRAM4068). A budget,
	/// not a cut-off: it grows with the grammar, so that a grammar is not told for being large. The
	/// repository's largest grammars take a few thousand steps a pair.
	/// </summary>
	public const long EffortPerPair = 50_000;

	/// <summary>The least budget of steps one search has, however few pairs it asks: a second or two.</summary>
	public const long EffortFloor = 50_000_000;

	/// <summary>How many ways one joint letter is split by the looks that hold on it.</summary>
	const int Splits = 16;

	/// <summary>Where a witness is cut.</summary>
	const int Widest = 300;

	/// <summary>A pair of alternatives that read one nested construct before either can be refused.</summary>
	/// <param name="Rule">The rule the choice is written in, as the author wrote it.</param>
	/// <param name="Choice">The choice: a <c>|</c>, an option, a repetition or a positive lookahead.</param>
	/// <param name="Shape">Which of those: <c>|</c>, <c>?</c>, <c>*</c> or <c>?=</c>.</param>
	/// <param name="First">The earlier alternative, from one; for an implicit choice 1 is the reading, 2 what follows.</param>
	/// <param name="Second">The later alternative, from one.</param>
	/// <param name="Level">3: both enter the rule itself again; 2: two joint entries into its cycle; 1: one.</param>
	/// <param name="Guarded">Whether a <c>when</c> was read as nothing on the way, and so may separate the two.</param>
	/// <param name="Witness">The joint letters, each joint entry marked with the rules each side entered.</param>
	/// <param name="Cycle">The rules of the recursion cycle the choice stands in.</param>
	/// <param name="Joint">At each joint entry of the witness, in order, the rules of the cycle both sides entered at that letter: where a reader remembering one of them answers the second alternative without reading the nest (Machine.Memo.cs).</param>
	public sealed record Pair(RuleSymbol Rule, Node Choice, string Shape, int First, int Second, int Level, bool Guarded, string Witness, IReadOnlyList<RuleSymbol> Cycle, IReadOnlyList<IReadOnlyList<RuleSymbol>> Joint);

	/// <summary>What the analysis found, and how much it asked.</summary>
	/// <param name="Found">Every pair told, levels 1 to 3, a pair of a rule's clones once.</param>
	/// <param name="Rules">The rules of the graph asked about.</param>
	/// <param name="Cycles">The strongly connected components of the call graph that hold an edge.</param>
	/// <param name="Recursive">The rules in those components.</param>
	/// <param name="Choices">The choices asked, explicit and implicit, in rules of a cycle.</param>
	/// <param name="Pairs">The ordered pairs of alternatives asked.</param>
	/// <param name="PastStates">Pairs whose simulation reached <see cref="States"/> and was cut.</param>
	/// <param name="PastDepth">Pairs that could still read together after <see cref="Depth"/> letters.</param>
	/// <param name="CallsCut">Calls not entered because of <see cref="Recursion"/> or <see cref="Stack"/>, and expansions past <see cref="Nested"/> or <see cref="Spread"/>.</param>
	/// <param name="Work">The nodes expansions passed through and the pairs of letters compared: what the search cost, in steps a test can count.</param>
	/// <param name="Budget">The steps this search was allowed: <see cref="EffortPerPair"/> for each pair of alternatives it had to ask, and at least <see cref="EffortFloor"/>.</param>
	/// <param name="PastSpread">Expansions cut at <see cref="Spread"/> nodes.</param>
	/// <param name="PastEffort">Pairs cut, or not asked, because the search had taken its <paramref name="Budget"/> of steps.</param>
	/// <param name="Incomplete">The rules, as the author wrote them, of which a pair was cut or not asked because of <see cref="Spread"/> or the <paramref name="Budget"/>: what is told of them is not all there is (GRAM4068).</param>
	public sealed record Result(
		IReadOnlyList<Pair> Found, int Rules, int Cycles, int Recursive, int Choices, int Pairs, int PastStates, int PastDepth, int CallsCut, long Work, long Budget, int PastSpread, int PastEffort,
		IReadOnlyList<RuleSymbol> Incomplete);

	/// <param name="graph">The grammar over characters.</param>
	/// <param name="lexical">The grammar cut in two, where it is: then its syntax over kinds is asked instead.</param>
	/// <param name="scale">What the budgets are multiplied by: 1 for the compiler; more for a test that asks what an unbounded search would say.</param>
	public static Result Check(RecognitionGraph graph, LexicalSplit? lexical, double scale = 1)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		var over = lexical?.Syntax ?? graph;

		var result = new Search(over, lexical?.Inventory, scale).Run();

		// Scratch: every result of the search, for comparing two builds.
#pragma warning disable RS1035
		if (Environment.GetEnvironmentVariable("DOTGRAM_SR_DUMP") is { Length: > 0 } dump)
		{
			var line = new StringBuilder();

			line.Append($"rules={result.Rules} cycles={result.Cycles} recursive={result.Recursive} choices={result.Choices} pairs={result.Pairs} pastStates={result.PastStates} pastDepth={result.PastDepth} callsCut={result.CallsCut} work={result.Work} budget={result.Budget} pastSpread={result.PastSpread} pastEffort={result.PastEffort} scale={scale}");
			line.Append(" incomplete=[" + string.Join(",", result.Incomplete.Select(static r => r.Name)) + "]");

			foreach (var pair in result.Found)
				line.Append($" | {pair.Rule.Name} {pair.Shape} {pair.First}/{pair.Second} L{pair.Level} g={pair.Guarded} w={pair.Witness} j={string.Join(";", pair.Joint.Select(static j => string.Join(",", j.Select(static r => r.Name))))}");

			lock (DumpLock)
				System.IO.File.AppendAllText(dump, line.ToString().Replace("\n", "\\n") + "\n");
		}

#pragma warning restore RS1035
		return result;
	}

	static readonly object DumpLock = new();

	/// <summary>The rest of a reading: a node to read or a rule to return from, then the rest. Interned, so compared by reference.</summary>
	/// <remarks>
	/// Hashed by the number it was interned under rather than by reference. Most rests are hashed
	/// a few times and then dropped, and the hash the runtime keeps for an object is slow to work
	/// out the first time it is asked for: that first time was a large part of the search.
	/// </remarks>
	sealed class Rest(object head, Rest? tail, int number)
	{
		public object Head { get; } = head;

		public Rest? Tail { get; } = tail;

		/// <summary>How many returns the stack holds.</summary>
		public int Returns { get; } = (head is RuleSymbol or Leave ? 1 : 0) + (tail?.Returns ?? 0);

		/// <summary>The order it was interned in: unique within one search.</summary>
		public int Number { get; } = number;

		public override bool Equals(object? obj)
		{
			return ReferenceEquals(this, obj);
		}

		public override int GetHashCode()
		{
			return Number;
		}
	}

	/// <summary>
	/// The return from a rule that cannot reach itself. Which rule that was tells nothing about what
	/// is read after it — such a rule is never called while it is on the stack, so no cut counts it
	/// but as a return — and one return for them all makes the rests that differ only in which of
	/// them they return from one rest: a diamond of such rules, every path down which leaves its own
	/// returns, is a rest a level rather than a rest a path.
	/// </summary>
	/// <remarks>
	/// Whether a rule can reach itself is asked of every rule with a body, the built-ins among them:
	/// a cycle through one (<c>word</c> calls the author's <c>wordboundary</c>) is a cycle on the stack
	/// even where the analysis does not ask about its choices. The pairs of configurations told apart
	/// only by such returns are one pair now, so a simulation that reached <see cref="States"/> before
	/// can read further before it does, and may tell a pair at another level or with another witness:
	/// what it reads is what the budget was standing in for.
	/// </remarks>
	sealed class Leave
	{
		public static readonly Leave Instance = new();

		Leave()
		{
		}
	}

	/// <summary>The key a <see cref="Rest"/> is interned by: its head and tail, by reference.</summary>
	readonly struct Link(object head, Rest? tail) : IEquatable<Link>
	{
		public object Head { get; } = head;

		public Rest? Tail { get; } = tail;

		public bool Equals(Link other)
		{
			return ReferenceEquals(Head, other.Head) && ReferenceEquals(Tail, other.Tail);
		}

		public override bool Equals(object? obj)
		{
			return obj is Link other && Equals(other);
		}

		public override int GetHashCode()
		{
			return RuntimeHelpers.GetHashCode(Head) * 31 + (Tail?.Number ?? -1);
		}
	}

	/// <summary>
	/// The letter sequences of the <c>?!</c> looks a configuration is still inside: each a sequence's
	/// number and how many of its letters were read. Compared by value.
	/// </summary>
	sealed class Forbid : IEquatable<Forbid>
	{
		public static readonly Forbid None = new([]);

		readonly int _hash;

		Forbid(int[] items)
		{
			Items = items;

			var hash = 17;

			foreach (var item in items)
				hash = hash * 31 + item;

			_hash = hash;
		}

		/// <summary>Sorted: <c>sequence * 8 + read</c>.</summary>
		public int[] Items { get; }

		public bool IsEmpty => Items.Length == 0;

		public static Forbid Of(List<int> items)
		{
			if (items.Count == 0)
				return None;

			var sorted = items.ToArray();

			Array.Sort(sorted);

			var count = 1;

			for (var at = 1; at < sorted.Length; at++)
				if (sorted[at] != sorted[count - 1])
					sorted[count++] = sorted[at];

			if (count < sorted.Length)
				Array.Resize(ref sorted, count);

			return new Forbid(sorted);
		}

		/// <summary>Each sequence's start: <c>sequence * 8</c>, read nothing yet.</summary>
		public static Forbid Starting(int[] sequences)
		{
			if (sequences.Length == 0)
				return None;

			var items = new List<int>(sequences.Length);

			foreach (var sequence in sequences)
				items.Add(sequence * 8);

			return Of(items);
		}

		/// <summary>Both, merged in order: the two are sorted and without repeats already.</summary>
		public Forbid Or(Forbid other)
		{
			if (other.IsEmpty)
				return this;

			if (IsEmpty)
				return other;

			var merged = new int[Items.Length + other.Items.Length];
			var mine   = 0;
			var theirs = 0;
			var count  = 0;

			while (mine < Items.Length || theirs < other.Items.Length)
			{
				int item;

				if (theirs >= other.Items.Length || mine < Items.Length && Items[mine] < other.Items[theirs])
					item = Items[mine++];
				else if (mine >= Items.Length || other.Items[theirs] < Items[mine])
					item = other.Items[theirs++];
				else
				{
					item = Items[mine++];
					theirs++;
				}

				merged[count++] = item;
			}

			if (count < merged.Length)
				Array.Resize(ref merged, count);

			return new Forbid(merged);
		}

		public bool Equals(Forbid? other)
		{
			if (other is null || _hash != other._hash || Items.Length != other.Items.Length)
				return false;

			for (var at = 0; at < Items.Length; at++)
				if (Items[at] != other.Items[at])
					return false;

			return true;
		}

		public override bool Equals(object? obj)
		{
			return obj is Forbid other && Equals(other);
		}

		public override int GetHashCode()
		{
			return _hash;
		}
	}

	/// <summary>One letter a configuration can read next, and what it is then.</summary>
	/// <remarks>
	/// A class, not a record: it carries a cache of its own, and is never compared or hashed. Each
	/// search makes its own steps, the ending among them, so nothing it writes is seen by another.
	/// </remarks>
	/// <param name="letter">What it reads; null where the reading ends here (the end of the rule, or of the braces).</param>
	/// <param name="after">The configuration after the letter.</param>
	/// <param name="entered">The rules of a cycle entered on the way to the letter.</param>
	/// <param name="guarded">Whether a <c>when</c> was passed on the way.</param>
	/// <param name="forbidden">The <c>?!</c> sequences that begin at this letter.</param>
	sealed class Step(FirstSets.First? letter, Rest? after, IReadOnlyList<RuleSymbol> entered, bool guarded, Forbid forbidden)
	{
		public FirstSets.First? Letter { get; } = letter;

		public Rest? After { get; } = after;

		/// <summary>Shared by every step read past the same calls: read, never written.</summary>
		public IReadOnlyList<RuleSymbol> Entered { get; } = entered;

		public bool Guarded { get; } = guarded;

		public Forbid Forbidden { get; } = forbidden;

		/// <summary>The rule <see cref="InCycle"/> and <see cref="Self"/> were last worked out for; a pair's rule is asked about every step many times over.</summary>
		public RuleSymbol? AskedFor { get; set; }

		/// <summary>Whether a rule of that rule's cycle was entered on the way to the letter.</summary>
		public bool InCycle { get; set; }

		/// <summary>Whether that rule itself was.</summary>
		public bool Self { get; set; }

		/// <summary>
		/// Whether the letter is ranges and nothing else (<see cref="Search.IsPlain"/>); null until
		/// it is asked.
		/// </summary>
		public bool? Plain { get; set; }
	}

	/// <summary>
	/// The letters of one side of a pair state laid out by their ranges, so that the letters another
	/// can meet are found without comparing it with every one.
	/// </summary>
	/// <remarks>
	/// Two plain letters meet exactly where a range of one overlaps a range of the other. The ranges
	/// of the plain letters are sorted by where they begin, each with the furthest end among those up
	/// to it, so the ranges that overlap one are read backwards from the last that begins at or
	/// before its end, until none before can reach its beginning. A letter that is not plain is
	/// compared with every letter, as without the layout.
	/// </remarks>
	sealed class Joined
	{
		/// <summary>
		/// Below this many steps a side is compared letter by letter: the layout costs more than it
		/// saves.
		/// </summary>
		public const int Least = 4;

		/// <summary>The ranges of the plain letters by where they begin, and the furthest end up to each.</summary>
		public char[] From = [], To = [], Furthest = [];

		/// <summary>For each range, the step it is of.</summary>
		public int[] Step = [];

		/// <summary>The steps whose letter is not plain, in order.</summary>
		public int[] Others = [];

		/// <summary>
		/// For each step, how many steps before it have a letter: its place in the count of
		/// <see cref="Result.Work"/>.
		/// </summary>
		public int[] Place = [];

		/// <summary>How many steps have a letter.</summary>
		public int Lettered;
	}

	/// <summary>
	/// One joint letter of a witness, with what each side entered on the way to it where both
	/// entered the cycle. Spelled out only for the pair that is told: most states never are.
	/// </summary>
	sealed record Trail(FirstSets.First Letter, IReadOnlyList<RuleSymbol>? EnteredA, IReadOnlyList<RuleSymbol>? EnteredB, Trail? Before);

	/// <summary>A pair of configurations being simulated.</summary>
	readonly record struct State(Rest? A, Forbid ForbidA, Rest? B, Forbid ForbidB, int Joint, bool Guarded, Trail? Trail);

	/// <summary>What a pair state is told apart by: the two rests by reference, hashed by their numbers.</summary>
	readonly struct Seen(Rest? a, Forbid forbidA, Rest? b, Forbid forbidB, int joint) : IEquatable<Seen>
	{
		readonly Rest?  _a       = a;
		readonly Forbid _forbidA = forbidA;
		readonly Rest?  _b       = b;
		readonly Forbid _forbidB = forbidB;
		readonly int    _joint   = joint;

		public bool Equals(Seen other)
		{
			return ReferenceEquals(_a, other._a) && ReferenceEquals(_b, other._b) && _joint == other._joint &&
				_forbidA.Equals(other._forbidA) && _forbidB.Equals(other._forbidB);
		}

		public override bool Equals(object? obj)
		{
			return obj is Seen other && Equals(other);
		}

		public override int GetHashCode()
		{
			var hash = (_a?.Number ?? -1) * 31 + (_b?.Number ?? -1);

			hash = hash * 31 + _forbidA.GetHashCode();
			hash = hash * 31 + _forbidB.GetHashCode();

			return hash * 4 + _joint;
		}
	}

	/// <summary>A choice and the continuations of its alternatives.</summary>
	sealed record Candidate(Node Choice, string Shape, Rest?[] Alternatives);

	/// <summary>
	/// The rules of a cycle on the way to a letter, each once, in the order each was last entered.
	/// Interned by the list, so compared by reference: two ways of calling that leave the same list
	/// are one entry, and what is read past them is read once.
	/// </summary>
	sealed class Entry(RuleSymbol[] rules, int number, int set)
	{
		/// <summary>The rules: every step read past the call shares the array.</summary>
		public RuleSymbol[] Rules { get; } = rules;

		/// <summary>The order it was interned in: unique within one search.</summary>
		public int Number { get; } = number;

		/// <summary>The rules as a set, interned: the same for every order of the same rules.</summary>
		public int Set { get; } = set;
	}

	/// <summary>What a <c>?!</c> stands for: the letters it refuses outright, and its longer sequences.</summary>
	sealed record Refusal(FirstSets.First? Single, int[] Sequences);

	/// <summary>The key a call is remembered by: its rule and the entry before it, by reference.</summary>
	readonly struct Called(RuleSymbol rule, Entry? before) : IEquatable<Called>
	{
		readonly RuleSymbol _rule   = rule;
		readonly Entry?     _before = before;

		public bool Equals(Called other)
		{
			return ReferenceEquals(_rule, other._rule) && ReferenceEquals(_before, other._before);
		}

		public override bool Equals(object? obj)
		{
			return obj is Called other && Equals(other);
		}

		public override int GetHashCode()
		{
			return RuntimeHelpers.GetHashCode(_rule) * 31 + (_before?.Number ?? -1);
		}
	}

	/// <summary>Lists of rules compared item by item, as <see cref="Entry.Rules"/> are interned.</summary>
	sealed class Order : IEqualityComparer<RuleSymbol[]>
	{
		public static readonly Order Instance = new();

		public bool Equals(RuleSymbol[]? one, RuleSymbol[]? other)
		{
			if (one is null || other is null || one.Length != other.Length)
				return ReferenceEquals(one, other);

			for (var at = 0; at < one.Length; at++)
				if (!one[at].Equals(other[at]))
					return false;

			return true;
		}

		public int GetHashCode(RuleSymbol[] rules)
		{
			var hash = 17;

			foreach (var rule in rules)
				hash = hash * 31 + rule.GetHashCode();

			return hash;
		}
	}

	/// <summary>Lists of rules compared as sets: the same rules in any order are equal.</summary>
	sealed class Members : IEqualityComparer<RuleSymbol[]>
	{
		public static readonly Members Instance = new();

		public bool Equals(RuleSymbol[]? one, RuleSymbol[]? other)
		{
			if (one is null || other is null || one.Length != other.Length)
				return ReferenceEquals(one, other);

			// A rule is on such a list once, so lists of one length with every rule of one in the
			// other hold the same rules.
			foreach (var rule in one)
				if (Array.IndexOf(other, rule) < 0)
					return false;

			return true;
		}

		public int GetHashCode(RuleSymbol[] rules)
		{
			var hash = rules.Length;

			foreach (var rule in rules)
				hash += rule.GetHashCode();

			return hash;
		}
	}

	/// <summary>
	/// A node an expansion reads, with everything the letters it reaches from there depend on but
	/// how many nodes deep it is: what one expansion remembers having read. The rules entered on the
	/// way count as a set: the order they came in only names a witness, and the first one stands.
	/// </summary>
	readonly struct Place(object head, Rest? tail, Entry? entered, bool guarded, FirstSets.First? excluded, Forbid forbidden)
		: IEquatable<Place>
	{
		readonly object           _head      = head;
		readonly Rest?            _tail      = tail;
		readonly Entry?           _entered   = entered;
		readonly bool             _guarded   = guarded;
		readonly FirstSets.First? _excluded  = excluded;
		readonly Forbid           _forbidden = forbidden;

		public bool Equals(Place other)
		{
			return ReferenceEquals(_head, other._head) && ReferenceEquals(_tail, other._tail) &&
				(_entered?.Set ?? -1) == (other._entered?.Set ?? -1) && _guarded == other._guarded &&
				ReferenceEquals(_excluded, other._excluded) &&
				_forbidden.Equals(other._forbidden);
		}

		public override bool Equals(object? obj)
		{
			return obj is Place other && Equals(other);
		}

		public override int GetHashCode()
		{
			var hash = RuntimeHelpers.GetHashCode(_head) * 31 + (_tail?.Number ?? -1);

			hash = hash * 31 + (_entered?.Set ?? -1);
			hash = hash * 31 + (_excluded is null ? 0 : RuntimeHelpers.GetHashCode(_excluded));
			hash = hash * 31 + _forbidden.GetHashCode();

			return hash * 2 + (_guarded ? 1 : 0);
		}
	}

	/// <summary>
	/// What reading a <see cref="Place"/> was like: how many nodes deep it was read, the deepest
	/// node under it, and whether a node under it was cut for being past <see cref="Nested"/>.
	/// </summary>
	readonly record struct Walked(int Nested, int Reach, bool Cut);

	sealed class Search(RecognitionGraph graph, TerminalInventory? inventory, double scale)
	{
		readonly Dictionary<Link, Rest>                 _rests     = [];
		readonly Dictionary<Rest, Step[]>               _expanded  = [];
		readonly Dictionary<Node, Node>                 _starred   = new(NodeIdentity.Instance);
		readonly Dictionary<Node, Node>                 _suffixes  = new(NodeIdentity.Instance);
		readonly Dictionary<Node, Refusal?>             _refusals  = new(NodeIdentity.Instance);
		readonly HashSet<Node>                          _refusing  = new(NodeIdentity.Instance);
		readonly List<FirstSets.First[]>                _sequences = [];
		readonly Dictionary<RuleSymbol, int>            _component = [];
		readonly HashSet<RuleSymbol>                    _seams     = [];

		/// <summary>The rules that can reach themselves, built-ins included: their returns are their own, not <see cref="Leave"/>.</summary>
		readonly HashSet<RuleSymbol>                    _reentrant = [];

		// Kept for the next pair: one search simulates thousands of them.
		readonly List<State>                            _frontier  = [];
		readonly List<State>                            _next      = [];
		readonly HashSet<Seen>                          _seen      = [];

		List<Step>?                                     _steps;

		readonly Dictionary<Called, Entry>              _entries   = [];
		readonly Dictionary<RuleSymbol[], Entry>        _orders    = new(Order.Instance);
		readonly Dictionary<RuleSymbol[], int>          _sets      = new(Members.Instance);

		/// <summary>The places the expansion under way has read; taken while in use, as <see cref="_steps"/> is.</summary>
		Dictionary<Place, Walked>?                      _walked;

		Dictionary<Place, Walked>                       _walking   = [];

		/// <summary>The places the expansion under way is reading now, from the first to the innermost.</summary>
		HashSet<Place>                                  _reading   = [];

		/// <summary>Under the place being read: the deepest node, and whether one was past <see cref="Nested"/>.</summary>
		int  _reach;
		bool _cut;

		/// <summary>The nodes the expansion under way has passed through, against <see cref="Spread"/>.</summary>
		int _spread;

		/// <summary>The nodes one expansion may pass through: <see cref="Spread"/>, scaled.</summary>
		readonly int _spreadLimit = (int)Math.Min(int.MaxValue, scale * Spread);

		/// <summary>The steps this search may take, worked out from the pairs it has to ask.</summary>
		long _effort = long.MaxValue;

		/// <summary>The expansions that reached <see cref="Spread"/>.</summary>
		int _pastSpread;

		/// <summary>The configurations whose expansion a budget cut, so that what they read is not all there.</summary>
		readonly HashSet<Rest>                          _cutShort  = [];

		/// <summary>Whether the pair under way has read an expansion a budget cut.</summary>
		bool _partial;

		readonly List<CharRange>                        _ranges    = [];
		readonly Dictionary<int, FirstSets.First>       _literals  = [];
		readonly Dictionary<Node, FirstSets.First>      _elements  = new(NodeIdentity.Instance);

		readonly Step[] _ending = [new Step(null, null, [], false, Forbid.None)];

		int _callsCut;

		long _work;

		/// <summary>The second sides laid out to be joined, by their steps: one expansion is read in many states.</summary>
		readonly Dictionary<Step[], Joined>             _joins     = [];

		/// <summary>The steps a letter can meet, kept for the next letter.</summary>
		readonly List<int>                              _meeting   = [];

		/// <summary>
		/// Whether a step's letter is ranges and nothing else — no end, no stop, not anything,
		/// not nothing, sorted and apart — so that it meets another such letter exactly where
		/// their ranges overlap (<see cref="Meet"/>). Worked out once per step.
		/// </summary>
		static bool IsPlain(Step step)
		{
			step.Plain ??= step.Letter is { Ends: false, Stops: false, Anything: false, Nothing: false } letter &&
				Maximal(letter.Ranges);

			return step.Plain.Value;
		}

		Joined JoinOf(Step[] steps)
		{
			if (_joins.TryGetValue(steps, out var join))
				return join;

			join = new Joined { Place = new int[steps.Length] };

			var ranges = new List<(char From, char To, int Step)>();
			var others = new List<int>();

			for (var at = 0; at < steps.Length; at++)
			{
				join.Place[at] = join.Lettered;

				if (steps[at].Letter is not { } letter)
					continue;

				join.Lettered++;

				if (!IsPlain(steps[at]))
				{
					others.Add(at);

					continue;
				}

				for (var range = 0; range < letter.Ranges.Count; range++)
					ranges.Add((letter.Ranges[range].From, letter.Ranges[range].To, at));
			}

			ranges.Sort(static (one, other) =>
				one.From != other.From ? one.From.CompareTo(other.From) : one.Step.CompareTo(other.Step));

			join.From     = new char[ranges.Count];
			join.To       = new char[ranges.Count];
			join.Furthest = new char[ranges.Count];
			join.Step     = new int[ranges.Count];
			join.Others   = [.. others];

			var furthest = '\0';

			for (var at = 0; at < ranges.Count; at++)
			{
				join.From[at] = ranges[at].From;
				join.To[at]   = ranges[at].To;
				join.Step[at] = ranges[at].Step;

				if (ranges[at].To > furthest)
					furthest = ranges[at].To;

				join.Furthest[at] = furthest;
			}

			return _joins[steps] = join;
		}

		/// <summary>
		/// The steps of a side a plain letter can meet, in their order: those with a range that
		/// overlaps one of its own, and those that are not plain.
		/// </summary>
		List<int> Meeting(Joined join, FirstSets.First letter)
		{
			var found = _meeting;

			found.Clear();

			for (var range = 0; range < letter.Ranges.Count; range++)
			{
				var from = letter.Ranges[range].From;
				var to   = letter.Ranges[range].To;

				// Past the last range that begins at or before the end of this one.
				var low  = 0;
				var high = join.From.Length;

				while (low < high)
				{
					var middle = (low + high) >> 1;

					if (join.From[middle] <= to)
						low = middle + 1;
					else
						high = middle;
				}

				for (var at = low - 1; at >= 0 && join.Furthest[at] >= from; at--)
					if (join.To[at] >= from)
						found.Add(join.Step[at]);
			}

			found.AddRange(join.Others);

			// A step is found once for each of its ranges that overlaps.
			if (found.Count > 1)
			{
				found.Sort();

				var kept = 1;

				for (var at = 1; at < found.Count; at++)
					if (found[at] != found[kept - 1])
						found[kept++] = found[at];

				found.RemoveRange(kept, found.Count - kept);
			}

			return found;
		}

		/// <summary>
		/// Counts so many comparisons of letters into <see cref="Result.Work"/> as the search
		/// counts them, one at a time, and says whether the count went past the effort at one of
		/// them: the search stops there, with the count as it then stood.
		/// </summary>
		bool Compared(int letters)
		{
			if (letters <= 0)
				return false;

			// The comparisons still within the effort; less than none where the count is past it.
			var left = _effort - _work;

			if (letters > left)
			{
				_work += Math.Max(1, left + 1);

				return true;
			}

			_work += letters;

			return false;
		}

		public Result Run()
		{
			foreach (var woven in graph.Trivia.Values)
				if (woven is Node.Call(var called, _))
					_seams.Add(called);

			var rules = graph.Rules.Where(rule => !rule.IsBuiltIn && graph.Bodies.ContainsKey(rule)).ToList();
			var calls = new CallGraph(rules, rule => NodeWalk.Descendants(graph.Bodies[rule]).OfType<Node.Call>().Select(static call => call.Rule));
			var whole = new CallGraph(graph.Bodies.Keys, rule => NodeWalk.Descendants(graph.Bodies[rule]).OfType<Node.Call>().Select(static call => call.Rule));

			foreach (var component in whole.Components)
				if (component.Count > 1 || whole.Recurses(component[0]))
					_reentrant.UnionWith(component);

			var cycles    = 0;
			var recursive = 0;
			var members   = new List<IReadOnlyList<RuleSymbol>>();

			foreach (var component in calls.Components)
			{
				if (component.Count == 1 && !calls.Recurses(component[0]))
					continue;

				foreach (var rule in component)
					_component[rule] = cycles;

				members.Add([.. component]);

				cycles++;
				recursive += component.Count;
			}

			var found      = new List<Pair>();
			var said       = new HashSet<(object, int, int, int)>();
			var choices    = 0;
			var pairs      = 0;
			var pastStates = 0;
			var pastDepth  = 0;
			var pastEffort = 0;
			var incomplete = new List<RuleSymbol>();

			void Incomplete(RuleSymbol rule)
			{
				if (!incomplete.Contains(rule))
					incomplete.Add(rule);
			}

			// Every choice first, so that the budget is known before the first pair is asked: it grows
			// with the pairs there are to ask.
			var asked = new List<(RuleSymbol Rule, int Component, List<Candidate> Candidates)>();
			var total = 0L;

			foreach (var rule in rules)
			{
				if (!_component.TryGetValue(rule, out var component) || Spliced(graph.Origin(rule)))
					continue;

				var candidates = new List<Candidate>();

				Collect(graph.Bodies[rule], null, candidates);
				asked.Add((rule, component, candidates));

				foreach (var candidate in candidates)
					total += (long)candidate.Alternatives.Length * (candidate.Alternatives.Length - 1) / 2;
			}

			_effort = (long)(scale * Math.Max(EffortFloor, EffortPerPair * total));

			foreach (var (rule, component, candidates) in asked)
			{
				var origin = graph.Origin(rule);

				for (var at = 0; at < candidates.Count; at++)
				{
					var candidate = candidates[at];

					choices++;

					for (var i = 0; i < candidate.Alternatives.Length; i++)
						for (var j = i + 1; j < candidate.Alternatives.Length; j++)
						{
							pairs++;

							if (_work > _effort)
							{
								pastEffort++;
								Incomplete(origin);

								continue;
							}

							_partial = false;

							var told = Simulate(rule, component, candidate.Alternatives[i], candidate.Alternatives[j], out var cut, out var deep);

							// The search runs out of steps in the middle of a pair, which ends there with
							// what it had told.
							if (_work > _effort)
								pastEffort++;

							if (_work > _effort || _partial)
								Incomplete(origin);

							if (_work <= _effort)
							{
								if (cut)
									pastStates++;

								if (deep)
									pastDepth++;
							}

							// A clone of a rule is walked in the same order, so a choice's place among its
							// rule's is the same in every clone: one finding for what is written once.
							if (told is { } pair && said.Add(((object?)origin.Declaration ?? origin, at, i, j)))
								found.Add(new Pair(origin, candidate.Choice, candidate.Shape, i + 1, j + 1, pair.Level, pair.Guarded, pair.Witness, members[component], pair.Joint));
						}
				}
			}

			return new Result(found, rules.Count, cycles, recursive, choices, pairs, pastStates, pastDepth, _callsCut, _work, _effort, _pastSpread, pastEffort, incomplete);
		}

		/// <summary>Whether a rule came in with a grammar spliced onto the author's, rather than being written by the author.</summary>
		static bool Spliced(RuleSymbol rule)
		{
			for (var ns = rule.Namespace; ns is not null; ns = ns.Parent)
				if (ns.IsRoot)
					return true;

			return false;
		}

		Rest Push(object head, Rest? tail)
		{
			var key = new Link(head, tail);

			if (!_rests.TryGetValue(key, out var rest))
				_rests[key] = rest = new Rest(head, tail, _rests.Count);

			return rest;
		}

		/// <summary>A repetition after one turn: any number more, at most as many as it allows (over-approximated as any).</summary>
		Node Starred(Node loop)
		{
			if (loop is Node.Repeat { Min: 0, Max: null })
				return loop;

			if (!_starred.TryGetValue(loop, out var starred))
			{
				var body = loop switch
				{
					Node.Repeat repeat   => repeat.Body,
					Node.Counted counted => counted.Body,
					_                    => loop,
				};

				_starred[loop] = starred = new Node.Repeat(body, 0, null);
			}

			return starred;
		}

		/// <summary>Every choice of a body with the rest of the rule after it, in the order written.</summary>
		void Collect(Node node, Rest? rest, List<Candidate> into)
		{
			switch (node)
			{
				case Node.Choice { Selection: null } choice:
					into.Add(new Candidate(choice, "|", [.. choice.Nodes.Select(alternative => (Rest?)Push(alternative, rest))]));

					foreach (var alternative in choice.Nodes)
						Collect(alternative, rest, into);

					break;

				// A switch is decided once: its cases are never tried in turn.
				case Node.Choice switched:
					foreach (var alternative in switched.Nodes)
						Collect(alternative, rest, into);

					break;

				case Node.Sequence(var parts):
					for (var at = 0; at < parts.Count; at++)
					{
						var after = rest;

						for (var next = parts.Count - 1; next > at; next--)
							after = Push(parts[next], after);

						Collect(parts[at], after, into);
					}

					break;

				case Node.Repeat { Max: 0 }:
					break;

				case Node.Repeat { Min: 0, Max: 1 } option:
					into.Add(new Candidate(option, "?", [Push(option.Body, rest), rest]));
					Collect(option.Body, rest, into);

					break;

				case Node.Repeat { Max: 1 } once:
					Collect(once.Body, rest, into);

					break;

				case Node.Repeat or Node.Counted:
				{
					var body  = node is Node.Repeat repeat ? repeat.Body : ((Node.Counted)node).Body;
					var again = Push(Starred(node), rest);

					into.Add(new Candidate(node, "*", [Push(body, again), rest]));
					Collect(body, again, into);

					break;
				}

				case Node.Lookahead(true, var body):
					into.Add(new Candidate(node, "?=", [Push(body, null), rest]));
					Collect(body, null, into);

					break;

				case Node.Lookahead(false, var body):
					Collect(body, null, into);

					break;

				// Braces commit what they read: nothing after them gives a choice inside back.
				case Node.Atomic(var body):
					Collect(body, null, into);

					break;

				case Node.Capture(_, var body):
					Collect(body, rest, into);

					break;

				case Node.Marked(var body, _):
					Collect(body, rest, into);

					break;

				case Node.Construct(var body, _):
					Collect(body, rest, into);

					break;

				case Node.Bind(_, var body, _):
					Collect(body, rest, into);

					break;
			}
		}

		/// <summary>
		/// Both alternatives in lock step: the level reached, whether a guard was on the way, and the
		/// witness; null where they never enter the cycle together.
		/// </summary>
		(int Level, bool Guarded, string Witness, IReadOnlyList<IReadOnlyList<RuleSymbol>> Joint)? Simulate(RuleSymbol rule, int component, Rest? first, Rest? second, out bool cut, out bool deep)
		{
			cut  = false;
			deep = false;

			var frontier = _frontier;
			var next     = _next;
			var seen     = _seen;
			var past     = false;

			frontier.Add(new State(first, Forbid.None, second, Forbid.None, 0, false, null));

			(int Level, bool Guarded, Trail? Trail)? best = null;

			for (var depth = 0; depth < Depth && frontier.Count > 0; depth++)
			{
				foreach (var state in frontier)
				{
					var one   = Expand(state.A);
					var other = Expand(state.B);
					var join  = other.Length >= Joined.Least ? JoinOf(other) : null;

					foreach (var a in one)
					{
						if (a.Letter is null)
							continue;

						var inA       = InCycle(a, component, rule);
						var forbidOne = state.ForbidA.Or(a.Forbidden);

						// A plain letter is compared only with the letters it can meet. Each it
						// passes over is counted all the same, at its place, as a comparison that
						// met nothing: the work, and where it runs past the effort, are what
						// comparing every one gives.
						var meeting = join is not null && IsPlain(a) ? Meeting(join, a.Letter) : null;
						var width   = meeting?.Count ?? other.Length;
						var counted = 0;

						for (var index = 0; index < width; index++)
						{
							var b = other[meeting is null ? index : meeting[index]];

							if (b.Letter is null)
								continue;

							if (meeting is null)
							{
								if (++_work > _effort)
									return Told();
							}
							else
							{
								var place = join!.Place[meeting[index]];

								if (Compared(place + 1 - counted))
									return Told();

								counted = place + 1;
							}

							var joint = Meet(a.Letter, b.Letter);

							if (joint.Nothing)
								continue;

							var entered   = inA && InCycle(b, component, rule);
							var self      = entered && a.Self && b.Self;
							var count     = state.Joint + (entered ? 1 : 0);
							var guarded   = state.Guarded || a.Guarded || b.Guarded;
							var forbidTwo = state.ForbidB.Or(b.Forbidden);

							// Most pairs are inside no ?! at all, and then the joint letter is the one outcome.
							if (forbidOne.IsEmpty && forbidTwo.IsEmpty)
							{
								if (Reached(joint, Forbid.None, Forbid.None))
								{
									cut = past;

									return Told();
								}

								continue;
							}

							foreach (var (letter, forbidA, forbidB) in Advance(joint, forbidOne, forbidTwo))
							{
								if (Reached(letter, forbidA, forbidB))
								{
									cut = past;

									return Told();
								}
							}

							// Whether the simulation ends at this outcome: at the rule itself, with the pair in
							// best, or past the state budget, with what is told then in best.
							bool Reached(FirstSets.First letter, Forbid forbidA, Forbid forbidB)
							{
								if (self && Survives(a.After, b.After, forbidA, forbidB))
								{
									best = (3, guarded, Along(letter));

									return true;
								}

								var level = Math.Min(count, 2);

								if (!seen.Add(new Seen(a.After, forbidA, b.After, forbidB, level)))
									return false;

								if (seen.Count > States)
								{
									past = true;

									return true;
								}

								var trail = Along(letter);

								if (count >= 1 && (best is null || level > best.Value.Level) && Survives(a.After, b.After, forbidA, forbidB))
									best = (level, guarded, trail);

								next.Add(new State(a.After, forbidA, b.After, forbidB, count, guarded, trail));

								return false;
							}

							Trail Along(FirstSets.First letter)
							{
								return new Trail(letter, entered ? a.Entered : null, entered ? b.Entered : null, state.Trail);
							}
						}

						// The letters after the last it could meet.
						if (meeting is not null && Compared(join!.Lettered - counted))
							return Told();
					}

				}

				(frontier, next) = (next, frontier);

				next.Clear();
			}

			deep = frontier.Count > 0;

			return Told();

			// The lists are kept for the next pair, and the witness is spelled out for the pair told
			// alone, not for every state on the way.
			(int Level, bool Guarded, string Witness, IReadOnlyList<IReadOnlyList<RuleSymbol>> Joint)? Told()
			{
				frontier.Clear();
				next.Clear();
				seen.Clear();

				return best is { } reached ? (reached.Level, reached.Guarded, Written(reached.Trail, component), JointOf(reached.Trail, component)) : null;
			}
		}

		/// <summary>
		/// Whether a step entered a rule of the cycle on the way to its letter, its <see cref="Step.Self"/>
		/// set to whether the rule itself was one: worked out once per step and rule.
		/// </summary>
		bool InCycle(Step step, int component, RuleSymbol rule)
		{
			if (ReferenceEquals(step.AskedFor, rule))
				return step.InCycle;

			var inside = false;
			var self   = false;

			// Indexed: the rules are a list behind an interface, whose enumerator is an object.
			for (var index = 0; index < step.Entered.Count; index++)
			{
				var one = step.Entered[index];

				if (_component.TryGetValue(one, out var at) && at == component)
				{
					inside = true;
					self  |= ReferenceEquals(one, rule) || one.Equals(rule);
				}
			}

			step.AskedFor = rule;
			step.InCycle  = inside;
			step.Self     = self;

			return inside;
		}

		/// <summary>The rules of the cycle among those entered, in the order entered.</summary>
		List<RuleSymbol> Inside(IReadOnlyList<RuleSymbol> entered, int component)
		{
			var inside = new List<RuleSymbol>();

			for (var index = 0; index < entered.Count; index++)
				if (_component.TryGetValue(entered[index], out var at) && at == component)
					inside.Add(entered[index]);

			return inside;
		}

		// A settled copy is named as the rule it was made from, which is the one the grammar wrote.
		string Names(List<RuleSymbol> rules)
		{
			const int most = 2;

			var names = new List<string>();

			foreach (var rule in rules)
				if (!names.Contains(graph.Written(graph.Counted(rule)).Name))
				{
					names.Add(graph.Written(graph.Counted(rule)).Name);

					if (names.Count > most)
						break;
				}

			return names.Count > most ? string.Join(",", names.GetRange(0, most)) + ",..." : string.Join(",", names);
		}

		/// <summary>The rules both sides entered at each joint entry of the witness, in order, the entries where they entered none left out.</summary>
		IReadOnlyList<IReadOnlyList<RuleSymbol>> JointOf(Trail? trail, int component)
		{
			var joint = new List<IReadOnlyList<RuleSymbol>>();

			for (var at = trail; at is not null; at = at.Before)
			{
				if (at.EnteredA is null || at.EnteredB is null)
					continue;

				var inA  = Inside(at.EnteredA, component);
				var inB  = Inside(at.EnteredB, component);
				var both = new List<RuleSymbol>();

				foreach (var rule in inA)
					if (inB.Contains(rule))
						both.Add(rule);

				if (both.Count > 0)
					joint.Add([.. both]);
			}

			joint.Reverse();

			return joint;
		}

		/// <summary>The joint letters of a witness, each joint entry marked with the rules of the cycle each side entered.</summary>
		string Written(Trail? trail, int component)
		{
			var letters = new List<string>();

			for (var at = trail; at is not null; at = at.Before)
			{
				var letter = Spelled(at.Letter);

				if (at.EnteredA is not null && at.EnteredB is not null)
					letter += $"{{{Names(Inside(at.EnteredA, component))}|{Names(Inside(at.EnteredB, component))}}}";

				letters.Add(letter);
			}

			letters.Reverse();

			var written = string.Join(" ", letters);

			return written.Length <= Widest ? written : written.Substring(0, Widest) + " ...";
		}

		/// <summary>Whether both can read one more letter together.</summary>
		bool Survives(Rest? first, Rest? second, Forbid forbidA, Forbid forbidB)
		{
			foreach (var a in Expand(first))
			{
				if (a.Letter is null)
					continue;

				var forbidOne = forbidA.Or(a.Forbidden);

				foreach (var b in Expand(second))
				{
					if (b.Letter is null)
						continue;

					// Out of steps, what is not compared is not told.
					if (++_work > _effort)
						return false;

					var joint = Meet(a.Letter, b.Letter);

					if (joint.Nothing)
						continue;

					var forbidTwo = forbidB.Or(b.Forbidden);

					if (forbidOne.IsEmpty && forbidTwo.IsEmpty || Advance(joint, forbidOne, forbidTwo).Count > 0)
						return true;
				}
			}

			return false;
		}

		/// <summary>
		/// The joint letter split by the <c>?!</c> sequences each side is inside: where a sequence's
		/// next letter holds the joint letter, the sequence moves on and, read to its end, refuses that
		/// side; where it does not, the sequence is done with. A letter that is partly inside is split.
		/// </summary>
		List<(FirstSets.First Letter, Forbid A, Forbid B)> Advance(FirstSets.First joint, Forbid forbidA, Forbid forbidB)
		{
			var outcomes = new List<(FirstSets.First, Forbid, Forbid)>();

			if (forbidA.IsEmpty && forbidB.IsEmpty)
			{
				outcomes.Add((joint, Forbid.None, Forbid.None));

				return outcomes;
			}

			var items = new (int Side, int Item)[forbidA.Items.Length + forbidB.Items.Length];

			for (var at = 0; at < forbidA.Items.Length; at++)
				items[at] = (0, forbidA.Items[at]);

			for (var at = 0; at < forbidB.Items.Length; at++)
				items[forbidA.Items.Length + at] = (1, forbidB.Items[at]);

			Refine(joint, 0, [], []);

			return outcomes;

			void Refine(FirstSets.First letter, int at, List<int> keptA, List<int> keptB)
			{
				// Past the split budget, what is left is done with: telling more, never less.
				if (at == items.Length || outcomes.Count >= Splits)
				{
					outcomes.Add((letter, Forbid.Of(keptA), Forbid.Of(keptB)));

					return;
				}

				var (side, item) = items[at];
				var sequence     = _sequences[item / 8];
				var read         = item % 8;
				var inside       = Meet(letter, sequence[read]);
				var outside      = Minus(letter, sequence[read]);

				if (!inside.Nothing && read + 1 < sequence.Length)
				{
					List<int> a = side == 0 ? [.. keptA, item + 1] : keptA;
					List<int> b = side == 1 ? [.. keptB, item + 1] : keptB;

					Refine(inside, at + 1, a, b);
				}

				if (!outside.Nothing)
					Refine(outside, at + 1, keptA, keptB);
			}
		}

		/// <summary>Every letter a configuration can read next. Remembered per configuration.</summary>
		Step[] Expand(Rest? rest)
		{
			if (rest is null)
				return _ending;

			if (_expanded.TryGetValue(rest, out var known))
			{
				_partial |= _cutShort.Contains(rest);

				return known;
			}

			var steps   = _steps ?? [];
			var walked  = _walked ?? [];
			var walking = _walking;
			var reach   = _reach;
			var cut     = _cut;
			var spread  = _spread;
			var reading = _reading;

			// Taken while in use: an expansion can ask for another one, through a look's sequences.
			_steps   = null;
			_walked  = null;
			_walking = walked;
			_spread  = 0;
			_reading = reading.Count == 0 ? reading : [];

			var past = _pastSpread;

			Expand(rest.Head, rest.Tail, null, false, null, Forbid.None, steps, 0);

			// Cut by a budget rather than by a cut-off: every pair that reads it is not answered in full.
			if (_pastSpread > past || _work > _effort)
			{
				_cutShort.Add(rest);
				_partial = true;
			}

			known = [.. steps];

			steps.Clear();
			walked.Clear();

			_steps   = steps;
			_walked  = walked;
			_walking = walking;
			_reach   = reach;
			_cut     = cut;
			_spread  = spread;
			_reading = reading;

			return _expanded[rest] = known;
		}

		/// <summary>
		/// The letters a configuration can read next: a node or a return to read, <paramref name="head"/>,
		/// and the rest after it, or nothing where both are null.
		/// </summary>
		/// <remarks>
		/// The head is not pushed onto the rest: what is read at once is never a configuration of its
		/// own, and interning every such step on the way was most of the rests the search made and
		/// kept. Only what a letter leaves to read, and the returns, are interned.
		/// </remarks>
		void Expand(object? head, Rest? tail, Entry? entered, bool guarded, FirstSets.First? excluded, Forbid forbidden, List<Step> into, int nested)
		{
			_work++;

			// Counted at every node, so that an expansion reaches the end of its budget once.
			if (++_spread == _spreadLimit + 1)
				_pastSpread++;

			// Past what one expansion or the whole search may cost, the rest is cut as a call too deep is.
			if (nested > Nested || _spread > _spreadLimit || _work > _effort)
			{
				_callsCut++;
				_cut = true;

				return;
			}

			if (nested > _reach)
				_reach = nested;

			// What reads one letter at once, an end and a return are cheaper to read again than to remember.
			if (head is null or RuleSymbol or Leave or Node.Literal or Node.Element)
			{
				Walk(head, tail, entered, guarded, excluded, forbidden, into, nested);

				return;
			}

			// A place read before in this expansion has put its letters in already: rules that share a
			// rule below them, every path down which reaches it with the same rest, read it once rather
			// than once a path. Read again only where it was cut for being too deep and is now shallower.
			var place = new Place(head, tail, entered, guarded, excluded, forbidden);

			if (_walking.TryGetValue(place, out var before) && (nested >= before.Nested || !before.Cut))
			{
				var reach = before.Reach + nested - before.Nested;

				if (reach > _reach)
					_reach = reach;

				if (before.Cut || reach > Nested)
					_cut = true;

				return;
			}

			// A place met again while it is being read is a reading that comes back to where it stands
			// without a letter, a repetition of a body that reads nothing among them: what it goes on to
			// is being read already.
			if (!_reading.Add(place))
				return;

			var outerReach = _reach;
			var outerCut   = _cut;

			_reach = nested;
			_cut   = false;

			Walk(head, tail, entered, guarded, excluded, forbidden, into, nested);

			_reading.Remove(place);

			_walking[place] = new Walked(nested, _reach, _cut);
			_reach          = Math.Max(outerReach, _reach);
			_cut           |= outerCut;
		}

		/// <summary>The letters a configuration can read next, read rather than remembered: <see cref="Expand(object?, Rest?, Entry?, bool, FirstSets.First?, Forbid, List{Step}, int)"/>.</summary>
		void Walk(object? head, Rest? tail, Entry? entered, bool guarded, FirstSets.First? excluded, Forbid forbidden, List<Step> into, int nested)
		{
			if (head is null)
			{
				into.Add(new Step(null, null, Entered(entered), guarded, forbidden));

				return;
			}

			if (head is RuleSymbol or Leave)
			{
				Expand(tail?.Head, tail?.Tail, entered, guarded, excluded, forbidden, into, nested + 1);

				return;
			}

			void Letter(FirstSets.First letter, Rest? after)
			{
				if (excluded is not null)
					letter = Minus(letter, excluded);

				if (!letter.Nothing)
					into.Add(new Step(letter, after, Entered(entered), guarded, forbidden));
			}

			void Then(Rest? next)
			{
				Expand(next?.Head, next?.Tail, entered, guarded, excluded, forbidden, into, nested + 1);
			}

			void Read(Node first, Rest? next)
			{
				Expand(first, next, entered, guarded, excluded, forbidden, into, nested + 1);
			}

			switch ((Node)head)
			{
				case Node.Literal { Text.Length: 0 }:
					Then(tail);

					break;

				case Node.Literal literal:
				{
					var key = literal.Text[0] * 2 + (literal.IgnoreCase ? 1 : 0);

					if (!_literals.TryGetValue(key, out var first))
						_literals[key] = first = literal.IgnoreCase
							? FirstSets.First.Chars(CaseFold.Ranges(literal.Text[0]))
							: FirstSets.First.Chars([new CharRange(literal.Text[0], literal.Text[0])]);

					Letter(first, literal.Text.Length == 1 ? tail : Push(Suffix(literal), tail));

					break;
				}

				case Node.Element element:
				{
					if (!_elements.TryGetValue(element, out var first))
						_elements[element] = first = FirstSets.OfElement(element);

					Letter(first, tail);

					break;
				}

				case Node.Sequence(var parts):
				{
					if (parts.Count == 0)
					{
						Then(tail);

						break;
					}

					var next = tail;

					for (var at = parts.Count - 1; at > 0; at--)
						next = Push(parts[at], next);

					Read(parts[0], next);

					break;
				}

				// Indexed: the alternatives are a list behind an interface, whose enumerator is an object.
				case Node.Choice(var alternatives):
					for (var at = 0; at < alternatives.Count; at++)
						Read(alternatives[at], tail);

					break;

				case Node.Repeat { Max: 0 }:
					Then(tail);

					break;

				case Node.Repeat { Max: 1 } option:
					Read(option.Body, tail);

					if (option.Min == 0)
						Then(tail);

					break;

				case Node.Repeat or Node.Counted:
				{
					var body = head is Node.Repeat repeat ? repeat.Body : ((Node.Counted)head).Body;
					var some = head is Node.Repeat { Min: > 0 } || head is Node.Counted { Min: CountBound.Items(> 0) };

					Read(body, Push(Starred((Node)head), tail));

					if (!some)
						Then(tail);

					break;
				}

				case Node.Lookahead(false, var body):
				{
					if (Refused(body) is not { } refusal)
					{
						Then(tail);

						break;
					}

					var more = refusal.Single is null ? excluded : excluded is null ? refusal.Single : excluded.Or(refusal.Single);

					Expand(tail?.Head, tail?.Tail, entered, guarded, more, forbidden.Or(Forbid.Starting(refusal.Sequences)), into, nested + 1);

					break;
				}

				case Node.Guard:
					Expand(tail?.Head, tail?.Tail, entered, true, excluded, forbidden, into, nested + 1);

					break;

				case Node.Atomic(var body):
					Read(body, tail);

					break;

				case Node.Capture(_, var body):
					Read(body, tail);

					break;

				case Node.Marked(var body, _):
					Read(body, tail);

					break;

				case Node.Construct(var body, _):
					Read(body, tail);

					break;

				case Node.Bind(_, var body, _):
					Read(body, tail);

					break;

				// What the host or a binding reads is not known here: anything.
				case Node.Same or Node.External:
					Letter(FirstSets.First.All, tail);

					break;

				case Node.Call({ IsBuiltIn: true, Name: "any" }, _):
					Letter(FirstSets.First.All, tail);

					break;

				case Node.Call({ IsBuiltIn: true, Name: "eof" }, _):
					Letter(FirstSets.First.End, tail);

					break;

				case Node.Call(var called, _):
				{
					if (_seams.Contains(called) || !graph.Bodies.TryGetValue(called, out var callee))
					{
						Then(tail);

						break;
					}

					if (tail is not null && (tail.Returns >= Stack || OnStack(tail, called) >= Recursion))
					{
						_callsCut++;

						break;
					}

					var now = _component.ContainsKey(called) ? Enter(called, entered) : entered;

					Expand(callee, Push(_reentrant.Contains(called) ? called : Leave.Instance, tail), now, guarded, excluded, forbidden, into, nested + 1);

					break;
				}

				// Positive looks, guards decided while generating, glue, a look behind, a reading's
				// test, nothing: none reads a letter.
				default:
					Then(tail);

					break;
			}
		}

		/// <summary>A rule of a cycle entered after the ones before it.</summary>
		Entry Enter(RuleSymbol rule, Entry? before)
		{
			var key = new Called(rule, before);

			if (_entries.TryGetValue(key, out var entry))
				return entry;

			// One entry for each list of rules, however the calls came to it.
			var rules = After(Entered(before), rule);

			if (!_orders.TryGetValue(rules, out entry))
			{
				if (!_sets.TryGetValue(rules, out var set))
					_sets[rules] = set = _sets.Count;

				_orders[rules] = entry = new Entry(rules, _orders.Count, set);
			}

			return _entries[key] = entry;
		}

		static int OnStack(Rest rest, RuleSymbol rule)
		{
			var count = 0;

			for (Rest? at = rest; at is not null; at = at.Tail)
				if (at.Head is RuleSymbol returned && ReferenceEquals(returned, rule))
					count++;

			return count;
		}

		/// <summary>The rules on the way, each once, in the order of the last time each was entered.</summary>
		static RuleSymbol[] Entered(Entry? entered)
		{
			return entered is null ? [] : entered.Rules;
		}

		/// <summary>The rules on the way after one more call: those before it without that call's rule, then that rule.</summary>
		static RuleSymbol[] After(RuleSymbol[] before, RuleSymbol rule)
		{
			var rules = new RuleSymbol[before.Length + 1];
			var count = 0;

			foreach (var one in before)
				if (!one.Equals(rule))
					rules[count++] = one;

			rules[count++] = rule;

			if (count < rules.Length)
				Array.Resize(ref rules, count);

			return rules;
		}

		/// <summary>A literal past its first character.</summary>
		Node Suffix(Node.Literal literal)
		{
			if (!_suffixes.TryGetValue(literal, out var suffix))
				_suffixes[literal] = suffix = new Node.Literal(literal.Text.Substring(1)) { IgnoreCase = literal.IgnoreCase };

			return suffix;
		}

		/// <summary>
		/// What a <c>?!</c> refuses, where its body reads a finite set of letter sequences, none empty,
		/// none longer than <see cref="LookLetters"/>, with no guard and no look of its own on the way;
		/// null where it is not that, and then it reads nothing.
		/// </summary>
		Refusal? Refused(Node body)
		{
			if (_refusals.TryGetValue(body, out var known))
				return known;

			// A look reached again while its own sequences are being listed reads nothing there.
			if (!_refusing.Add(body))
				return null;

			Refusal? refusal = null;

			try
			{
				var sequences = new List<FirstSets.First[]>();
				var pending   = new Stack<(Rest? At, FirstSets.First[] Read)>();
				var whole     = true;

				pending.Push((Push(body, null), []));

				while (pending.Count > 0 && whole)
				{
					var (at, read) = pending.Pop();

					foreach (var step in Expand(at))
					{
						if (step.Letter is null)
						{
							if (read.Length == 0)
								whole = false;
							else
								sequences.Add(read);

							continue;
						}

						if (step.Guarded || !step.Forbidden.IsEmpty || step.Letter.Ends || read.Length >= LookLetters)
						{
							whole = false;

							break;
						}

						pending.Push((step.After, [.. read, step.Letter]));
					}

					if (sequences.Count + pending.Count > LookSequences)
						whole = false;
				}

				if (whole && sequences.Count > 0)
				{
					FirstSets.First? single = null;

					var longer = new List<int>();

					foreach (var sequence in sequences)
						if (sequence.Length == 1)
							single = single is null ? sequence[0] : single.Or(sequence[0]);
						else
						{
							longer.Add(_sequences.Count);
							_sequences.Add(sequence);
						}

					refusal = new Refusal(single, [.. longer]);
				}
			}
			finally
			{
				_refusing.Remove(body);
			}

			_refusals[body] = refusal;

			return refusal;
		}

		/// <summary>What two letters both read; the end of the input meets only itself.</summary>
		/// <remarks>
		/// Asked for every pair of letters of every pair of configurations: most are apart, and many
		/// meet in one of the two, so a new set is made only where what both read is neither.
		/// </remarks>
		FirstSets.First Meet(FirstSets.First one, FirstSets.First other)
		{
			if (one.Ends || other.Ends)
				return one.Ends && other.Ends ? FirstSets.First.End : FirstSets.First.None;

			if (one.Stops || other.Stops || one.Anything || other.Anything)
				return one.And(other);

			if (one.Nothing || other.Nothing)
				return FirstSets.First.None;

			var mine   = one.Ranges;
			var others = other.Ranges;

			if (!Maximal(mine) || !Maximal(others))
				return one.Overlaps(other) ? one.And(other) : FirstSets.First.None;

			var shared = _ranges;
			var left   = 0;
			var right  = 0;

			shared.Clear();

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

			return Made(shared, one, other);
		}

		/// <summary>
		/// A set of the ranges worked out, which are sorted and maximal: one of the two given where it
		/// is the same, nothing where there are none.
		/// </summary>
		static FirstSets.First Made(List<CharRange> ranges, FirstSets.First one, FirstSets.First? other)
		{
			if (ranges.Count == 0)
				return FirstSets.First.None;

			if (Same(ranges, one.Ranges))
				return one;

			if (other is not null && Same(ranges, other.Ranges))
				return other;

			return new FirstSets.First(false, false, ranges.ToArray());
		}

		static bool Same(List<CharRange> ranges, IReadOnlyList<CharRange> other)
		{
			if (ranges.Count != other.Count)
				return false;

			for (var at = 0; at < ranges.Count; at++)
				if (ranges[at] != other[at])
					return false;

			return true;
		}

		/// <summary>Whether ranges are in the form <see cref="FirstSets.First.Chars"/> gives them: sorted, apart and none empty.</summary>
		static bool Maximal(IReadOnlyList<CharRange> ranges)
		{
			for (var at = 0; at < ranges.Count; at++)
			{
				var range = ranges[at];

				if (range.To < range.From || at > 0 && range.From <= ranges[at - 1].To + 1)
					return false;
			}

			return true;
		}

		/// <summary>What one letter reads that another does not.</summary>
		FirstSets.First Minus(FirstSets.First one, FirstSets.First other)
		{
			if (other.Anything || one.Nothing)
				return FirstSets.First.None;

			if (one.Ends || other.Ends)
				return one.Ends && other.Ends ? FirstSets.First.None : one;

			if (other.Nothing)
				return one;

			if (!one.Anything && !one.Stops && !other.Stops && Maximal(one.Ranges) && Maximal(other.Ranges))
			{
				var kept   = _ranges;
				var others = other.Ranges;
				var right  = 0;

				kept.Clear();

				for (var mine = 0; mine < one.Ranges.Count; mine++)
				{
					var range = one.Ranges[mine];
					int start = range.From;

					while (right < others.Count && others[right].To < start)
						right++;

					for (var at = right; at < others.Count && others[at].From <= range.To; at++)
					{
						if (others[at].From > start)
							kept.Add(new CharRange((char)start, (char)(others[at].From - 1)));

						start = others[at].To + 1;
					}

					if (start <= range.To)
						kept.Add(new CharRange((char)start, range.To));
				}

				return Made(kept, one, null);
			}

			var complement = new List<CharRange>();
			var from       = 0;

			foreach (var range in other.Ranges)
			{
				if (range.From > from)
					complement.Add(new CharRange((char)from, (char)(range.From - 1)));

				from = range.To + 1;
			}

			if (from <= CharRange.Last)
				complement.Add(new CharRange((char)from, CharRange.Last));

			var rest = FirstSets.First.Chars(complement);

			return one.Anything ? rest : one.And(rest);
		}

		/// <summary>A letter as a witness writes it.</summary>
		string Spelled(FirstSets.First letter)
		{
			if (letter.Ends)
				return "eof";

			if (letter.Anything)
				return "any";

			var ranges = letter.Ranges;
			var count  = ranges.Sum(static range => range.To - range.From + 1);

			if (inventory is not null)
			{
				if (count == 1 && ranges[0].From > 0 && ranges[0].From - 1 < inventory.Kinds.Count)
					return Kind(inventory.Kinds[ranges[0].From - 1]);

				// A letter of many kinds is most often a name class with every word it holds: the
				// class is what the author wrote.
				TerminalInventory.Pattern? named = null;

				foreach (var range in ranges)
					for (var at = (int)range.From; at <= range.To && named is null; at++)
						if (at > 0 && at - 1 < inventory.Kinds.Count)
							named = inventory.Kinds[at - 1].Matched.FirstOrDefault(static pattern => pattern is TerminalInventory.Pattern.Class);

				if (named is not null)
					return $"[{named} +{count - 1}]";

				return ranges[0].From > 0 && ranges[0].From - 1 < inventory.Kinds.Count
					? $"[{Kind(inventory.Kinds[ranges[0].From - 1])} +{count - 1}]"
					: $"[{count} kinds]";
			}

			if (count == 1)
				return CharRange.Quote(ranges[0].From);

			return ranges.Count == 1 ? $"[{ranges[0]}]" : $"[{ranges[0]} | ...]";
		}

		static string Kind(TerminalInventory.Kind kind)
		{
			if (kind.Matched.Count == 0)
				return kind.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);

			var named = kind.Matched.FirstOrDefault(static pattern => pattern is not TerminalInventory.Pattern.Class) ?? kind.Matched[0];

			return named.ToString();
		}
	}

	/// <summary>A pair as one line of a report.</summary>
	public static string Describe(Pair pair)
	{
		if (pair is null)
			throw new ArgumentNullException(nameof(pair));

		var text = new StringBuilder();

		text.Append('L').Append(pair.Level).Append(pair.Guarded ? " guarded " : " open    ");
		text.Append(pair.Rule.Name).Append(' ').Append(pair.Shape).Append(" alts ").Append(pair.First).Append('/').Append(pair.Second);
		text.Append(": ").Append(pair.Witness);

		return text.ToString();
	}
}
