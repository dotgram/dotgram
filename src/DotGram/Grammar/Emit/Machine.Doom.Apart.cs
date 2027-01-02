using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The rules whose readings end apart: no two readings of one of them, from one position and at one
/// strength, end at the same position. Such a rule is not a place.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it is not.</b> A place costs what it does because a rule asked for its next reading can
/// answer where its last one did: everything after that answer has failed once and fails the same
/// way again, once for every such reading, and a nest of them multiplies. A rule that never answers
/// one position twice has nothing of the kind to give. Each of its readings hands what follows a
/// position it has not been handed before, so nothing after it is read twice for one answer, and a
/// memo of the answers that failed would never be found holding the one it is asked about.
/// </para>
/// <para>
/// <b>What is shown.</b> Of a node, either nothing, or that any two of its readings from one
/// position end apart, with what may stand where the shorter of them ends (<see cref="Ends"/>).
/// That last is what a sequence is told by: where its next part cannot begin there, the shorter
/// reading has no continuation, and two readings of the sequence differ only in its later parts.
/// An expression in brackets is the case to have in mind. Two readings of the expression differ by
/// an operator the shorter one could have gone on with, a closing bracket is no operator, and so
/// the brackets have one reading however many the expression had.
/// </para>
/// <para>
/// A rule that reaches itself is told by assuming it of every rule and looking again until a round
/// adds nothing (<see cref="Endings.Apart"/>). Two readings are two finite trees and what is
/// assumed is only ever asked of the smaller trees inside them, so nothing is taken on trust of a
/// pair that has not been shown of the pairs under it. A rule written with binding powers has an
/// argument of its own (<see cref="Endings.OfClimbing"/>): what keeps one operator out of two
/// groupings there is the ceiling, and no first set says so.
/// </para>
/// <para>
/// <b>What it rests on.</b> A rule that opens no way has one reading, and so has an atomic group
/// (<see cref="_opens"/>). The readings a reader finds are among those the structure of the grammar
/// allows. And the first sets say what a part can begin with, plainly and past the seam
/// (<see cref="FollowSets.Precedes"/>). Where one of these does not hold nothing is said, and a rule
/// nothing is said of stays a place: that costs what a place costs and nothing more.
/// </para>
/// <para>
/// <b>One reading, one answer.</b> A reader answers once for every state of the tape it is read
/// from, and that is once for every reading only where the tape holds nothing but the reading: each
/// way on it a choice the reading made. A choice read in order with no way of its own is where it
/// may hold more (<see cref="_handsOn"/>). An alternative of it that failed is not asked for its
/// other readings there: the next alternative is read with the ways of the one that failed still
/// open, and a retry that takes one of them reads the same alternatives to the same end, an answer
/// given twice for one reading. So such a choice is asked for more than how its readings end
/// (<see cref="Endings.Between"/>): where an earlier alternative may fail with a way open, no later
/// one may hold at that place.
/// </para>
/// <para>
/// It is said of where readings end and of nothing else. A rule whose readings end apart may still
/// be read again from its start for each of them, and a run of operators in an unclosed bracket
/// costs the square of its length to refuse, with or without anything kept at the rule.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>
	/// Whether the places are left as they were found, the rules whose readings end apart among them:
	/// set only by the tests that list both, which generate the same grammar both ways.
	/// </summary>
	internal static readonly AsyncLocal<bool> KeepsPlacesEndingApart = new();

	/// <summary>
	/// The alternatives the readers try in order with no way of their choice, each but the last of its
	/// choice: one of them that fails hands the place to the next with the ways it opened still open
	/// (<see cref="Endings.Between"/>). Noted while the rules are read for the first time, by node.
	/// </summary>
	HashSet<Node>? _handsOn;

	/// <summary>Alternatives a reader tries in order with no way of the choice, noted while the rules are read for the first time.</summary>
	void TriedInOrder(IReadOnlyList<Node> alternatives)
	{
		_handsOn ??= new HashSet<Node>(NodeIdentity.Instance);

		for (var i = 0; i < alternatives.Count - 1; i++)
			_handsOn.Add(alternatives[i]);
	}

	/// <summary>
	/// The rules of <paramref name="places"/> whose readings end apart.
	/// </summary>
	HashSet<RuleSymbol> EndingApart(HashSet<RuleSymbol> places, HashSet<RuleSymbol> opens)
	{
		return new Endings(this, opens).Apart(places);
	}

	/// <summary>
	/// What is known of any two readings of a node from one position.
	/// </summary>
	/// <param name="Apart">
	/// Whether they end at different positions. Where they are not known to, nothing else is said.
	/// </param>
	/// <param name="Plain">
	/// The characters one of which stands where the shorter reading ends. No character at all where
	/// the node has one reading at most and there are no two to tell apart.
	/// </param>
	/// <param name="After">
	/// The characters one of which stands where the trivia read from the shorter reading's end stops,
	/// and the longer reading ends past that too; null where it is not known. Without a seam the
	/// trivia reads nothing and this says what <paramref name="Plain"/> does.
	/// </param>
	/// <remarks>
	/// Both are needed. A part written after a seam begins with the trivia's characters as well as
	/// its own, and so does an operator the shorter reading stopped before: plainly the two overlap
	/// on a space and say nothing. Past the seam the operator's own character is left to be compared.
	/// </remarks>
	readonly record struct Ends(bool Apart, FirstSets.First Plain, FirstSets.First? After)
	{
		/// <summary>One reading at most.</summary>
		public static readonly Ends One = new(true, FirstSets.First.None, FirstSets.First.None);

		/// <summary>Nothing known: two readings may end together.</summary>
		public static readonly Ends Together = new(false, FirstSets.First.All, null);

		/// <summary>Whether the node has one reading at most.</summary>
		public bool Single => Apart && !Plain.Anything && Plain.Ranges.Count == 0;
	}

	/// <summary>
	/// The walk that tells how the readings of the rules that open a way end.
	/// </summary>
	sealed class Endings(Machine machine, HashSet<RuleSymbol> opens)
	{
		/// <summary>
		/// The rounds after which nothing is said of any rule. Each round but the last adds a
		/// character to what some rule is assumed of or gives a rule up, so a grammar could take
		/// many; none has been seen to take ten.
		/// </summary>
		const int MostRounds = 64;

		readonly RecognitionGraph            _graph   = machine._graph;
		readonly Dictionary<RuleSymbol,Ends> _assumed = [];

		/// <summary>The seam of the rule being looked at, or null.</summary>
		RuleSymbol? _seam;

		/// <summary>What the seam of the rule being looked at begins with; nothing where there is none.</summary>
		FirstSets.First _seamFirst = FirstSets.First.None;

		/// <summary>
		/// Whether the trivia read from a position stops at one place that depends on the text alone
		/// (<see cref="Steady"/>), which is what lets anything be said past the seam. True where there
		/// is no seam: nothing is read there.
		/// </summary>
		bool _steady = true;

		/// <summary>
		/// The rules of <paramref name="places"/> whose readings end apart, told together with every
		/// rule they reach that opens a way.
		/// </summary>
		/// <remarks>
		/// Every rule is first assumed to have one reading, which says the most, and each round looks
		/// at every rule under what is assumed of the others and joins what it finds to what was
		/// assumed of it. What is assumed only grows, so the rounds end; and when one adds nothing,
		/// what is assumed of each rule is what its body shows under the same assumption.
		/// </remarks>
		public HashSet<RuleSymbol> Apart(HashSet<RuleSymbol> places)
		{
			foreach (var place in places)
				_assumed[place] = Ends.One;

			for (var round = 0; ; round++)
			{
				if (round == MostRounds)
					return [];

				var settled = true;
				var known   = _assumed.Count;

				foreach (var rule in _assumed.Keys.ToList())
				{
					var was = _assumed[rule];

					if (!was.Apart)
						continue;

					// The seam is the rule's from here on, for the join as well.
					var found = OfRule(rule);
					var now   = Join(was, found);

					if (Same(was, now))
						continue;

					_assumed[rule] = now;
					settled        = false;
				}

				// A rule first met in this round was assumed to have one reading and not looked at yet.
				if (settled && _assumed.Count == known)
					break;
			}

			var apart = new HashSet<RuleSymbol>();

			foreach (var place in places)
				if (_assumed[place].Apart)
					apart.Add(place);

			return apart;
		}

		static bool Same(Ends one, Ends other)
		{
			return one.Apart == other.Apart && FirstSets.Same(one.Plain, other.Plain) &&
				(one.After is null ? other.After is null : other.After is not null && FirstSets.Same(one.After, other.After));
		}

		/// <summary>
		/// How the readings of a rule end, under what is assumed of the rules it calls.
		/// </summary>
		Ends OfRule(RuleSymbol rule)
		{
			if (!_graph.Bodies.TryGetValue(rule, out var body))
				return Ends.Together;

			_seam      = FollowSets.SeamOf(rule, _graph);
			_seamFirst = _seam is not null && _graph.Bodies.TryGetValue(_seam, out var trivia)
				? FirstSets.Of(trivia, _graph)
				: FirstSets.First.None;
			_steady    = _seam is null || Steady(_seam);

			return _graph.Climbing.TryGetValue(rule, out var levels) && levels.Count > 0
				? OfClimbing(rule, levels, body)
				: Of(body);
		}

		/// <summary>
		/// Whether the trivia read from a position stops at one place that depends on the text alone,
		/// and read again from there reads nothing.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Everything said past the seam leans on three things. Read where it cannot begin, the trivia
		/// reads nothing. Where it stops is the same whatever was read before it: the seam has one
		/// reading, and asks nothing but the text. And read again from where it stopped, it reads
		/// nothing (<see cref="RunsOut"/>): <c>' '?</c> read after itself takes the next space, and is
		/// not taken for a seam anything can be said past.
		/// </para>
		/// <para>
		/// One reading: the seam opens no way, or it is a group in braces, which keeps its first. The
		/// second is the seam with comments in it, <c>{ (Space | Comment)* }</c>: a comment read up to
		/// its closing mark opens a way, the rule that calls it is counted among those that do, and the
		/// braces are what seals it.
		/// </para>
		/// </remarks>
		bool Steady(RuleSymbol seam)
		{
			return _graph.Bodies.TryGetValue(seam, out var body) && FirstSets.Nullable(body, _graph) &&
				(!opens.Contains(seam) || Bare(body) is Node.Atomic) && RunsOut(body, []);
		}

		/// <summary>
		/// Whether a node, read again from where its one reading stopped, reads nothing or fails: a run
		/// of turns up to the first that fails, as it is, optional, in braces or in a rule of its own.
		/// </summary>
		/// <remarks>
		/// Asked only of a seam that has one reading (<see cref="Steady"/>), so the run is read greedily
		/// and never given back: it stops where a turn has no reading at all, and has none there again.
		/// </remarks>
		bool RunsOut(Node node, HashSet<RuleSymbol> inside)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(static state => state.Walk.RunsOut(state.Node, state.Inside), (Walk: this, Node: node, Inside: inside));

			switch (Bare(node))
			{
				case Node.Atomic(var kept):
					return RunsOut(kept, inside);

				// The turn that failed where the run stopped fails there again.
				case Node.Repeat(var turn, _, null) run:
					return !_graph.Recoveries.ContainsKey(run) && !FirstSets.Nullable(turn, _graph) && ByTextAlone(turn, inside);

				case Node.Repeat(var once, 0, 1):
					return RunsOut(once, inside);

				case Node.Call(var called, { Count: 0 }):
					return inside.Add(called) && _graph.Bodies.TryGetValue(called, out var body) && RunsOut(body, inside);

				default:
					return false;
			}
		}

		/// <summary>
		/// Whether what a node reads from a position depends on the text alone: nothing under it, in
		/// the rules it calls either, asks the host, a value or a count.
		/// </summary>
		bool ByTextAlone(Node node, HashSet<RuleSymbol> inside)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(static state => state.Walk.ByTextAlone(state.Node, state.Inside), (Walk: this, Node: node, Inside: inside));

			foreach (var each in NodeWalk.Descendants(node))
				switch (each)
				{
					case Node.Guard:
					case Node.Condition:
					case Node.External:
					case Node.Bind:
					case Node.Same:
					case Node.Counted:
						return false;

					case Node.Call(var called, var arguments):
						if (arguments.Count > 0)
							return false;

						if (inside.Add(called) && (!_graph.Bodies.TryGetValue(called, out var body) || !ByTextAlone(body, inside)))
							return false;

						break;
				}

			return true;
		}

		/// <summary>
		/// How the readings of a node end.
		/// </summary>
		Ends Of(Node node)
		{
			// As deep as a body is nested (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(static state => state.Walk.Of(state.Node), (Walk: this, Node: node));

			switch (node)
			{
				// One item, or nothing: read one way or not at all. An atomic group keeps its first
				// reading, and a recognizer of the host answers once.
				case Node.Empty:
				case Node.Literal:
				case Node.Element:
				case Node.Glue:
				case Node.Guard:
				case Node.Lookahead:
				case Node.Behind:
				case Node.Reading:
				case Node.External:
				case Node.Atomic:
					return Ends.One;

				case Node.Capture(_, var captured): return Of(captured);
				case Node.Construct(var built, _):  return Of(built);
				case Node.Marked(var marked, _):    return Of(marked);

				// A rule that opens no way is read by one method and answers once (Opens). One that
				// does is what the rounds assume of it; called with arguments, nothing is said.
				case Node.Call(var called, var arguments):
					return !opens.Contains(called) ? Ends.One : arguments.Count > 0 ? Ends.Together : Assumed(called);

				case Node.Sequence(var parts): return OfSequence(parts, parts.Count);
				case Node.Choice choice:       return OfChoice(choice);
				case Node.Repeat repeat:       return OfRepeat(repeat);

				// A binding, a count, a condition: what they read depends on more than the text ahead.
				default:
					return Ends.Together;
			}
		}

		/// <summary>
		/// What is assumed of a rule that opens a way, as the rule being looked at sees it.
		/// </summary>
		Ends Assumed(RuleSymbol called)
		{
			if (!_assumed.TryGetValue(called, out var ends))
				_assumed[called] = ends = Ends.One;

			// Past the seam is said of the callee's own seam. Under another, only what follows from
			// the plain half is kept.
			return ends.Apart && !ReferenceEquals(FollowSets.SeamOf(called, _graph), _seam)
				? Normal(ends with { After = null })
				: ends;
		}

		/// <summary>
		/// The same, saying past the seam what the plain half already implies: where no character
		/// the shorter reading may end before begins the trivia, the trivia reads nothing there, and
		/// what stands past it is what stands there.
		/// </summary>
		Ends Normal(Ends ends)
		{
			return ends.Apart && ends.After is null && _steady && !ends.Plain.Overlaps(_seamFirst)
				? ends with { After = ends.Plain }
				: ends;
		}

		/// <summary>
		/// What holds of a pair of readings that one or the other holds of.
		/// </summary>
		Ends Join(Ends one, Ends other)
		{
			if (!one.Apart || !other.Apart)
				return Ends.Together;

			return Normal(new Ends(
				true,
				one.Plain.Or(other.Plain),
				one.After is { } mine && other.After is { } theirs ? mine.Or(theirs) : null));
		}

		/// <summary>
		/// What a node begins with, followed by nothing: plainly, and past the seam.
		/// </summary>
		/// <remarks>
		/// A reading of the node that consumes begins with a character of the plain half. And where
		/// the other half is not anything and the seam is steady: a reading that goes past where the
		/// trivia read from its start stops finds a character of that half there, and a reading that
		/// does not go past ends at its start or at that stop. A node that cannot read nothing always
		/// goes past.
		/// </remarks>
		FollowSets.Continuation Begins(Node node)
		{
			return FollowSets.Precedes(node, FollowSets.Continuation.None, _graph, _seam);
		}

		/// <summary>What stands past the seam where a reading of what begins so goes past it, or null where that is not known.</summary>
		FirstSets.First? PastSeam(FollowSets.Continuation begins)
		{
			return _steady && !begins.AfterSeam.Anything ? begins.AfterSeam : null;
		}

		/// <summary>
		/// Whether what begins with <paramref name="begins"/> is kept from where the shorter of two
		/// readings ends: plainly, by no character it may end before beginning it; past the seam, by
		/// no character that may stand there doing so.
		/// </summary>
		static (bool Plainly, bool PastSeam) Parted(Ends ends, FollowSets.Continuation begins)
		{
			return (
				!ends.Plain.Overlaps(begins.Plain),
				ends.After is { } after && !begins.AfterSeam.Anything && !after.Overlaps(begins.AfterSeam));
		}

		/// <summary>
		/// The first <paramref name="count"/> parts of a sequence.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Two readings of the parts so far that end apart, and then a part. Where the part cannot
		/// begin at the shorter one's end, and must read something, the shorter one is no reading of
		/// the sequence: all its readings share what came before, and differ as the part's do. Where
		/// the part may read nothing, the shorter one goes on by reading nothing — or, kept out only
		/// past the seam, at most the trivia — and still ends before the longer.
		/// </para>
		/// <para>
		/// Where the part can begin there, both go on, and where they end is anybody's guess.
		/// </para>
		/// </remarks>
		Ends OfSequence(IReadOnlyList<Node> parts, int count)
		{
			var ends = Ends.One;

			for (var i = 0; i < count; i++)
			{
				var part = parts[i];

				// An optional that begins with the run the next part is, told with it as one part
				// (SharedRun): apart, they overlap on that run and say nothing.
				var shared = i + 1 < count ? SharedRun(part, parts[i + 1]) : null;
				var own    = shared ?? Of(part);
				var begins = shared is null
					? Begins(part)
					: FollowSets.Precedes(part, Begins(parts[i + 1]), _graph, _seam);
				var empty  = FirstSets.Nullable(part, _graph) && (shared is null || FirstSets.Nullable(parts[i + 1], _graph));

				if (shared is not null)
					i++;

				if (!own.Apart)
					return Ends.Together;

				if (ends.Single)
				{
					ends = own;

					continue;
				}

				var (plainly, pastSeam) = Parted(ends, begins);

				if (!plainly && !pastSeam)
					return Ends.Together;

				if (!empty)
				{
					ends = own;

					continue;
				}

				// Kept out plainly, the shorter reading ends where it did. Kept out only past the seam,
				// it may have read the trivia first: the seam itself always has, anything else may have.
				var seam = shared is null && part is Node.Call(var called, _) && ReferenceEquals(called, _seam);
				var kept = plainly ? ends : ends with { Plain = seam ? ends.After! : ends.Plain.Or(ends.After!) };

				ends = Join(kept, own);
			}

			return ends;
		}

		/// <summary>
		/// An optional that begins with a run, followed by a run of the same characters: the two as
		/// one part, or null where they are not that.
		/// </summary>
		/// <remarks>
		/// <para>
		/// <b>The shape.</b> <c>(R* &amp; C)? &amp; Y</c>, where <c>R</c> is one character of a set,
		/// <c>Y</c> is a run of the same set in braces (<c>{ R+ }</c>, <c>{ R* }</c>), <c>C</c> must
		/// read something and begins with no character of the set, and what <c>C</c> reads depends on
		/// the text alone. Folding whitespace is written so: <c>(Wsp* &amp; Crlf)? &amp; { Wsp+ }</c>,
		/// spaces before a line break and spaces after it, or spaces alone. Told part by part, the
		/// optional may end where the run after it can begin, and nothing is said.
		/// </para>
		/// <para>
		/// <b>Why its readings end apart.</b> From a position, the reading that leaves the optional out
		/// reads the run in braces, which keeps its first reading and so takes every character of the
		/// set there is: it ends at the first character that is not of the set. A reading that takes
		/// the optional reads characters of the set and then <c>C</c>, which begins with a character
		/// that is not of the set: so the run inside it stops at that same first character, and
		/// <c>C</c> is read from exactly there and reads it. The one that leaves the optional out is
		/// the shorter, and where it ends stands a character <c>C</c> begins with. Two readings that
		/// take it read the same run to the same place and differ only in <c>C</c> and the run after
		/// it, which is a sequence and told as one.
		/// </para>
		/// <para>
		/// <b>A take that fails leaves nothing open.</b> The reading that leaves the optional out is
		/// answered once only if a take that failed left no way behind it that a retry could take:
		/// such a retry would read the take again, fail it again, and leave the optional out a second
		/// time at the same place, as an alternative tried in order does (<see cref="_handsOn"/>). A
		/// take is a turn of the optional, and a turn is not a choice tried in order. A shorter run
		/// inside it puts <c>C</c> at a character of the set, where it fails at once, so that run is
		/// one the reader need not give back (<see cref="Determinism.NeverGivesBack"/>); and whatever
		/// way the turn did open, a turn that opens one is asked again from its own start for every
		/// reading it has before it is given up, so each of them is spent by then. Where the optional
		/// writes a way of its own, giving the turn up moves that way on to reading nothing and drops
		/// everything the turn decided (<c>Ways_DotGram.Next</c>). No way a failed take opened is left
		/// to be taken.
		/// </para>
		/// <para>
		/// <b>What is asked for that.</b> No recovery on the optional or on either run, which would
		/// read what they were not written to. No seam among the parts: trivia read between them would
		/// stand between the run and <c>C</c>. Nothing in <c>C</c> that asks the host, a value or a
		/// count. Where <c>C</c> may read nothing, a take reads the run and nothing more and ends
		/// where the reading without it does; where <c>C</c> may begin with a character of the set,
		/// the run inside the optional may stop short of the end of the run; and a run after it that
		/// is not in braces gives characters back and has readings of its own to end together.
		/// </para>
		/// </remarks>
		Ends? SharedRun(Node optional, Node run)
		{
			// Tells the parts inside the optional as a sequence, so as deep as a body is nested (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(static state => state.Walk.SharedRun(state.Optional, state.Run), (Walk: this, Optional: optional, Run: run));

			if (Bare(optional) is not Node.Repeat(var taken, 0, 1) once || _graph.Recoveries.ContainsKey(once) ||
				Bare(taken) is not Node.Sequence(var parts) || parts.Count < 2 ||
				Bare(parts[0]) is not Node.Repeat(var turn, _, null) leading || _graph.Recoveries.ContainsKey(leading) ||
				Bare(run) is not Node.Atomic(var kept) ||
				Bare(kept) is not Node.Repeat(var again, _, null) whole || _graph.Recoveries.ContainsKey(whole) ||
				OneCharacter(turn, []) is not { } set || OneCharacter(again, []) is not { } same || !FirstSets.Same(set, same))
			{
				return null;
			}

			var begins = FollowSets.Continuation.None;
			var reads  = false;

			for (var i = parts.Count - 1; i >= 1; i--)
			{
				if (parts[i] is Node.Call(var called, _) && ReferenceEquals(called, _seam) || !ByTextAlone(parts[i], []))
					return null;

				begins = FollowSets.Precedes(parts[i], begins, _graph, _seam);
				reads |= !FirstSets.Nullable(parts[i], _graph);
			}

			if (!reads || begins.Plain.Anything || begins.Plain.Overlaps(set))
				return null;

			// Where the readings that take it are not told apart, the parts are told one by one as before.
			var taking = OfSequence([.. parts, run], parts.Count + 1);

			return taking.Apart ? Join(taking, new Ends(true, begins.Plain, null)) : null;
		}

		/// <summary>
		/// The characters a node reads as one character, whatever the text around it, or null: a
		/// character of a set, a literal of one, or a rule that is one, through any chain of calls.
		/// </summary>
		FirstSets.First? OneCharacter(Node node, HashSet<RuleSymbol> inside)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(static state => state.Walk.OneCharacter(state.Node, state.Inside), (Walk: this, Node: node, Inside: inside));

			switch (Bare(node))
			{
				case Node.Element element when FirstSets.OfElement(element) is { IsKnown: true, Ends: false } one:
					return one;

				case Node.Literal { Text.Length: 1 } literal:
					return literal.IgnoreCase
						? FirstSets.First.Chars(CaseFold.Ranges(literal.Text[0]))
						: FirstSets.First.Chars([new CharRange(literal.Text[0], literal.Text[0])]);

				case Node.Call(var called, { Count: 0 }) when inside.Add(called) && _graph.Bodies.TryGetValue(called, out var body):
					return OneCharacter(body, inside);

				default:
					return null;
			}
		}

		/// <summary>
		/// A choice: the readings of each alternative, and a reading of one against a reading of another.
		/// </summary>
		Ends OfChoice(Node.Choice choice)
		{
			// A selector reads a value to pick its case, which is more than the text ahead.
			if (choice.Selection is not null)
				return Ends.Together;

			var alternatives = choice.Nodes;
			var ends         = Ends.One;

			foreach (var alternative in alternatives)
			{
				ends = Join(ends, Of(alternative));

				if (!ends.Apart)
					return ends;
			}

			for (var i = 0; i < alternatives.Count; i++)
				for (var j = i + 1; j < alternatives.Count; j++)
				{
					ends = Join(ends, Between(alternatives[i], alternatives[j]));

					if (!ends.Apart)
						return ends;
				}

			return ends;
		}

		/// <summary>
		/// A reading of one alternative against a reading of another, written after it, from the same
		/// position: one reading at most where no position has both.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Two alternatives that must each read something and begin apart, plainly or past the seam,
		/// are never both read. Where the later one may read nothing and they begin apart, it is read
		/// where the earlier is only by reading nothing, or at most the trivia: it is the shorter, and
		/// what stands where it ends is what the other begins with.
		/// </para>
		/// <para>
		/// Two that begin alike are told by the words they begin with (<see cref="Words"/>).
		/// </para>
		/// <para>
		/// <b>The ways of an alternative that failed.</b> A choice that has a way asks an alternative
		/// that failed for every reading it has before it moves on, and leaves none of its ways. Read
		/// in order with no way of the choice (<see cref="_handsOn"/>), an alternative that fails hands
		/// the place to the next as the tape stands, the ways it opened still open
		/// (<see cref="WriteProofs.FailsPastAWay"/>). Should the next one hold, a retry that takes one
		/// of those ways reads both again, and where the first fails again the rule answers as it did:
		/// twice for one reading. So where the earlier one may fail so, the later must not hold there.
		/// An attempt that left a way open has read a character, since a way is left by an alternative
		/// or a turn that held, and none of them reads nothing: an alternative that may is allowed only
		/// last. That character is one the earlier begins with, so a later one that must read something
		/// and begins apart does not hold; nor one whose word differs, or whose shorter word goes on to
		/// what the longer word's next character cannot begin. One that may read nothing holds
		/// anywhere, and an alternative read by a word alone holds where the longer word was read: of
		/// those nothing is said.
		/// </para>
		/// <para>
		/// An alternative that may read nothing and is not the last holds wherever it is tried, with
		/// whatever way it opened and not a character read: nothing is said of a choice that has one.
		/// </para>
		/// </remarks>
		Ends Between(Node one, Node other)
		{
			if (FirstSets.Nullable(one, _graph))
				return Ends.Together;

			var emptyOther  = FirstSets.Nullable(other, _graph);
			var beginsOne   = Begins(one);
			var beginsOther = Begins(other);
			var plainly     = !beginsOne.Plain.Overlaps(beginsOther.Plain);
			var pastSeam    = PastSeam(beginsOne) is { } mine && PastSeam(beginsOther) is { } theirs && !mine.Overlaps(theirs);
			var leaves      = machine._handsOn is { } handing && handing.Contains(one) && machine._proofs.FailsPastAWay(one, []);

			if (!emptyOther)
			{
				if (plainly || pastSeam)
					return Ends.One;

				var words = Words(one, other);

				return leaves && !words.Single ? Ends.Together : words;
			}

			if (leaves || !plainly && !pastSeam)
				return Ends.Together;

			return Normal(plainly
				? new Ends(true, beginsOne.Plain, PastSeam(beginsOne))
				: new Ends(true, beginsOne.Plain.Or(beginsOne.AfterSeam), beginsOne.AfterSeam));
		}

		/// <summary>
		/// Two alternatives that begin alike, told by the words they begin with: <c>'&lt;'</c> and
		/// <c>"&lt;="</c>, <c>'*'</c> and <c>"**"</c>.
		/// </summary>
		/// <remarks>
		/// Each begins, after the seam or without it, with a run of characters of a fixed length.
		/// Where the runs differ at a character both have, no text begins both. Where one run is the
		/// beginning of the other, the character after it is the longer run's next: an alternative
		/// that is the shorter run and nothing more ends there, before the other does; one that goes
		/// on to something that cannot begin with that character is not read at all. Two runs of one
		/// length that never differ say nothing.
		/// </remarks>
		Ends Words(Node one, Node other)
		{
			if (!Word(one, out var mine, out var ledOne, out var wordOne, out var restOne) ||
				!Word(other, out var theirs, out var ledOther, out var wordOther, out var restOther) ||
				ledOne != ledOther)
			{
				return Ends.Together;
			}

			var shared = Math.Min(wordOne.Count, wordOther.Count);

			for (var i = 0; i < shared; i++)
				if (!wordOne[i].Overlaps(wordOther[i]))
					return Ends.One;

			if (wordOne.Count == wordOther.Count)
				return Ends.Together;

			var (parts, rest, next) = wordOne.Count < wordOther.Count
				? (mine,   restOne,   wordOther[shared])
				: (theirs, restOther, wordOne[shared]);

			// What the shorter word's alternative goes on to, taken from the right as a sequence is.
			var begins = FollowSets.Continuation.None;
			var reads  = false;
			var empty  = true;

			for (var i = parts.Count - 1; i >= rest; i--)
			{
				begins = FollowSets.Precedes(parts[i], begins, _graph, _seam);
				reads |= parts[i] is not (Node.Behind or Node.Lookahead or Node.Glue or Node.Guard or Node.Empty or Node.Reading);
				empty &= FirstSets.Nullable(parts[i], _graph);
			}

			if (!reads)
				return Normal(new Ends(true, next, null));

			return !empty && !begins.Plain.Overlaps(next) ? Ends.One : Ends.Together;
		}

		/// <summary>
		/// The word an alternative begins with: whether it leads with the seam, then a set for each
		/// character of the literals and elements that follow, what reads nothing passed over, and
		/// where the rest of the alternative begins. False where it begins with no such word.
		/// </summary>
		bool Word(Node alternative, out IReadOnlyList<Node> parts, out bool led, out List<FirstSets.First> word, out int rest)
		{
			var bare = Bare(alternative);

			parts = bare is Node.Sequence(var nodes) ? nodes : [bare];
			led   = false;
			word  = [];
			rest  = 0;

			// Only a steady seam leaves both words beginning at one position.
			if (_seam is not null && _steady && parts[0] is Node.Call(var called, _) && ReferenceEquals(called, _seam))
			{
				led  = true;
				rest = 1;
			}

			for (; rest < parts.Count; rest++)
			{
				switch (Bare(parts[rest]))
				{
					case Node.Literal(var text) literal:
						foreach (var one in text)
							word.Add(FirstSets.First.Chars(literal.IgnoreCase ? CaseFold.Ranges(one) : [new CharRange(one, one)]));

						continue;

					case Node.Element element when FirstSets.OfElement(element) is { IsKnown: true } set:
						word.Add(set);

						continue;

					case Node.Behind:
					case Node.Lookahead:
					case Node.Glue:
					case Node.Guard:
					case Node.Empty:
					case Node.Reading:
						continue;
				}

				break;
			}

			return word.Count > 0;
		}

		/// <summary>
		/// A repetition: the readings of a turn, and a reading that stops against one that takes
		/// another turn.
		/// </summary>
		/// <remarks>
		/// The one that stops is the shorter, and what stands where it ends is what a turn begins
		/// with. Two readings of one turn are the sequence's case: the shorter must have no turn to
		/// go on with, unless no turn can follow at all. A turn that may read nothing has as many
		/// readings as anyone cares to count, and one that recovers reads what it was not written to.
		/// </remarks>
		Ends OfRepeat(Node.Repeat repeat)
		{
			var turn = repeat.Body;

			if (_graph.Recoveries.ContainsKey(repeat) || FirstSets.Nullable(turn, _graph))
				return Ends.Together;

			var own = Of(turn);

			if (!own.Apart)
				return own;

			var begins = Begins(turn);

			if (repeat.Max != 1 && !own.Single)
			{
				var (plainly, pastSeam) = Parted(own, begins);

				if (!plainly && !pastSeam)
					return Ends.Together;
			}

			return Join(own, new Ends(true, begins.Plain, PastSeam(begins)));
		}

		/// <summary>
		/// A rule written with binding powers: bases, then a loop of operators, each entered only at a
		/// strength it allows and under the ceiling the alternative before it left.
		/// </summary>
		/// <remarks>
		/// <para>
		/// <b>What is said.</b> Two readings of the rule from one position, at one strength, end
		/// apart, and where the shorter ends stands either what a closed alternative's readings end
		/// apart by, or an operator the shorter could have gone on with: one whose level its strength
		/// allows, and that is read to no further than the longer reading ends.
		/// </para>
		/// <para>
		/// <b>Why.</b> An alternative that ends with an operand of the rule (open) leaves the strength
		/// the operand was read at as the ceiling; any other (closed) leaves none. Take two readings
		/// and the first alternative they differ in. If one stops where the other takes an operator,
		/// that operator is the one said. If both read the same closed alternative two ways, its
		/// readings end apart by something no operator begins with, so the shorter takes no operator
		/// after it. If both read the same open alternative, they differ in its operand, which is the
		/// rule again, read at the strength the alternative says: the shorter operand could have gone
		/// on with an operator of at least that level, the ceiling the alternative leaves refuses
		/// exactly those, and no other operator begins where that one does. So the shorter reading
		/// ends where its operand does. And the operator it could have gone on with is one this
		/// reading's own strength allows: after an operator, because the operand was read no weaker
		/// than the operator that was entered here; after a prefix, because a prefix's operand takes
		/// no operator that some operand of the rule would not.
		/// </para>
		/// <para>
		/// <b>What is asked for that.</b> The ceiling is written (<see cref="Machine.Ceils"/>) and
		/// taken up by the loop. No two bases are read from one position, nor two operators, unless one
		/// is a word and nothing more and the other a longer word. Each alternative is open — ending
		/// with the operand its ceiling names, an operator's operand read no weaker than its level, and
		/// what comes before the operand read one way by the time the operand begins — or it is closed.
		/// No operator begins where two readings of a closed alternative end apart. And a prefix's
		/// operand, read at k, leaves alone every operator weaker than k and may take only operators
		/// that every operand of the rule may take: without that, <c>2 * -3 + 4</c> with the minus read
		/// at nothing is <c>2 * -(3 + 4)</c> and <c>(2 * -3) + 4</c>, two readings to one end.
		/// </para>
		/// </remarks>
		Ends OfClimbing(RuleSymbol rule, IReadOnlyDictionary<Node,int> levels, Node body)
		{
			if (!machine.Ceils(rule) ||
				body is not Node.Sequence(var whole) || whole.Count != 2 ||
				whole[1] is not Node.Repeat(var steps, 0, null) loop ||
				!_graph.Folds.TryGetValue(rule, out var fold) || !ReferenceEquals(fold.Loop, loop) ||
				_graph.Recoveries.ContainsKey(loop))
			{
				return Ends.Together;
			}

			var bases = whole[0] is Node.Choice { Selection: null } several ? several.Nodes : [whole[0]];
			var tails = steps is Node.Choice { Selection: null } many ? many.Nodes : [steps];

			// The strongest any operand of the rule is read at: no reading of it is asked at more.
			var strongest = 0;

			foreach (var power in _graph.Powers)
				if (power.Key is Node.Call(var called, _) && ReferenceEquals(called, rule) && power.Value > strongest)
					strongest = power.Value;

			var closed   = Ends.One;
			var prefixes = new List<int>();

			foreach (var one in bases)
			{
				if (FirstSets.Nullable(one, _graph) || !Alternative(one, null, out var operand))
					return Ends.Together;

				if (operand is { } read)
					prefixes.Add(read);
			}

			foreach (var tail in tails)
				if (!levels.TryGetValue(tail, out var level) || FirstSets.Nullable(tail, _graph) || !Alternative(tail, level, out _))
					return Ends.Together;

			foreach (var alternatives in new[] { bases, tails })
				for (var i = 0; i < alternatives.Count; i++)
					for (var j = i + 1; j < alternatives.Count; j++)
					{
						closed = Join(closed, Between(alternatives[i], alternatives[j]));

						if (!closed.Apart)
							return Ends.Together;
					}

			foreach (var read in prefixes)
				foreach (var level in levels.Values)
					if (level >= read && level < strongest)
						return Ends.Together;

			var ends = closed;

			foreach (var tail in tails)
			{
				var begins = Begins(tail);

				if (!closed.Single)
				{
					var (plainly, pastSeam) = Parted(closed, begins);

					if (!plainly && !pastSeam)
						return Ends.Together;
				}

				ends = Join(ends, new Ends(true, begins.Plain, PastSeam(begins)));
			}

			return ends;

			// One alternative: closed, and its readings joined to the closed ones; or open, with the
			// strength its operand is read at. False where it is neither, or cannot be told.
			bool Alternative(Node alternative, int? level, out int? operand)
			{
				operand = null;

				// The level is checked and the ceiling written for the rule that owns the node.
				if (!machine._owners.TryGetValue(alternative, out var owner) || !ReferenceEquals(owner, rule))
					return false;

				if (!_graph.Ceilings.TryGetValue(alternative, out var ceiling) || ceiling < 0)
				{
					closed = Join(closed, Of(alternative));

					return closed.Apart;
				}

				var bare  = Bare(alternative);
				var parts = bare is Node.Sequence(var nodes) ? nodes : [bare];
				var last  = parts.Count - 1;

				while (last > 0 && parts[last] is Node.Guard or Node.Lookahead or Node.Behind or Node.Empty or Node.Glue or Node.Reading)
					last--;

				if (Bare(parts[last]) is not Node.Call(var called, { Count: 0 }) call || !ReferenceEquals(called, rule) ||
					(_graph.Powers.TryGetValue(call, out var read) ? read : 0) != ceiling ||
					level > ceiling)
				{
					return false;
				}

				var before = OfSequence(parts, last);

				if (!before.Apart)
					return false;

				if (!before.Single)
				{
					var (plainly, pastSeam) = Parted(before, Begins(parts[last]));

					if (!plainly && !pastSeam)
						return false;
				}

				operand = ceiling;

				return true;
			}
		}

		/// <summary>A node without what only wraps it: a capture, a construction, a mark.</summary>
		static Node Bare(Node node)
		{
			while (true)
				switch (node)
				{
					case Node.Capture(_, var captured): node = captured; break;
					case Node.Construct(var built, _):  node = built;    break;
					case Node.Marked(var marked, _):    node = marked;   break;
					default:                            return node;
				}
		}
	}
}
