using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;

namespace DotGram.Grammar.Emit;

/// <summary>
/// What the compiler proves about a grammar before deciding how to write it.
/// </summary>
/// <remarks>
/// <para>
/// Every one of these answers the same shape of question: is the general machinery needed
/// here, or can something cheaper be shown to mean the same? Whether a choice is settled by
/// one character, whether a repetition can ever be asked to give a turn back, whether a
/// body writes anything into the arena at all. The direction of proof is always that the
/// machinery is <em>not</em> needed — an analysis that cannot decide says so, and what gets
/// written is what would have been written anyway.
/// </para>
/// <para>
/// They are gathered because they belong together and because of where they are going.
/// `ExecutionPlan` holds the one decision that does not depend on a caller; these are the
/// ones that do, and they move there when a region can carry a context of its own. Until
/// then they are asked during compilation, from a context threaded down the tree.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>
	/// What must begin the input where <paramref name="node"/> begins, given what must
	/// begin it where the node ends.
	/// </summary>
	/// <remarks>
	/// A node that must consume something answers for itself. One that may match nothing
	/// leaves the question to what comes after it as well as to itself, so the two are taken
	/// together — the direction that admits too much, and so proves too little, rather than
	/// the one that proves something false.
	/// </remarks>
	FirstSets.First Precedes(Node node, FirstSets.First after)
	{
		var first = FirstSets.Of(node, _graph);

		return first.Nothing                      ? after :
			FirstSets.Nullable(node, _graph) ? first.Or(after) :
			first;
	}

	/// <summary>
	/// Whether a node writes nothing into the arena, so that its failure is nobody's business
	/// but its own.
	/// </summary>
	/// <remarks>
	/// The arena is what a failure is unwound through: an entry written on the way in is
	/// taken back on the way out, and jumping past the dispatcher would leave it there. A
	/// node that writes none — text matched against the input, alternatives one character
	/// tells apart, rules small enough to be compiled in place — has nothing to take back,
	/// and its failure can go straight wherever the caller wants it.
	/// <para>
	/// An external recognizer writes nothing either: it is compiled as one <c>if (!method(
	/// text, ref p)) goto Fail;</c>, and docs/syntax.md §7.2 requires the method itself to
	/// restore <c>pos</c> on any outcome but success — the same promise a literal keeps by
	/// never moving <c>p</c> before its test fails. Nothing here can see whether the promise
	/// was kept; that is on the C# it is trusting, same as every other guarantee §7.2 asks
	/// for and does not check.
	/// </para>
	/// <para>
	/// A rule that climbs precedence is refused wholesale: its states are re-entered with
	/// binding powers, and the climb's bookkeeping is exactly the arena traffic silence
	/// claims not to have. The refusal is the owning rule's, not the grammar's — one
	/// <c>&lt;&lt;</c> anywhere used to cost every rule in the file its proofs, which is how
	/// an optional two rules away from the climb was found renting a parser.
	/// </para>
	/// </remarks>
	bool Silent(Node node, FollowSets.Continuation following)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Silent(node, following));

		// Over kinds the node is compiled inside braces (`Stands`), and asked about there.
		if (Stands(node))
		{
			_standing.Add(node);

			try
			{
				return Silent(new Node.Atomic(node), following);
			}
			finally
			{
				_standing.Remove(node);
			}
		}

		return !(_owners.TryGetValue(node, out var owner) && _graph.Climbing.ContainsKey(owner)) &&
		node switch
		{
			Node.Empty or Node.Literal or Node.Element or Node.External => true,

			// One comparison against the character behind, no entry — its compile already
			// routes failure through `_fail` like every other silent node.
			Node.Behind  => true,

			// One test of the reading, no entry, its failure routed like the look-behind's.
			Node.Reading => true,

			// Nothing read and nothing kept, whichever half of a split grammar it lands in.
			Node.Glue    => true,

			// A lookahead over a silent body needs no entry either: the body writes
			// nothing, so entering is a checkpoint local and leaving is putting the
			// position back — both directions, since a negative lookahead's failure is
			// its body succeeding.
			Node.Lookahead(_, var seen) => SilentLook(seen),

			// A capture kept in locals writes nothing — sound only where nothing ever
			// backtracks over it, which is what every other case here already proves,
			// and only the flat-value rendering compiles it that way. A capture of a
			// flat-valued call is the call's body compiled in place, silent when it is.
			Node.Capture(_, var captured) =>
				_valuesInLocals && (SiteCallee(node) is { } called
					? Silent(Expanded(called), Handed(called, following))
					: Silent(captured, following)),

			// The single construction a flat-value method runs at Accept, once the
			// whole parse is decided — deferred construction kept, no entry written.
			Node.Construct(var built, _) => _valuesInLocals && Silent(built, following),

			Node.Sequence(var parts)            => AllSilent(parts, following),
			Node.Choice { Selection: not null } => false,

			// Three ways a choice writes nothing. One character telling every alternative
			// apart is the first, and the second is the whole choice being one run of
			// literals: `CompileLiterals` decides those where their texts differ and never
			// comes back, so it writes no way back either — which `LiteralRun` is already
			// the test for, since it admits a run only where every pair in it is settled.
			// The third is the checkpoint class: a choice that does need coming back to,
			// whose way back three locals hold — sound only where failure routes through
			// `Fail:`, which is what <see cref="_checkpointsAllowed"/> stands for, and
			// only in the valueless rendering, whose retries have no captures to unset.
			Node.Choice(var alternatives) =>
				Predictive(alternatives) is not null &&
				AllSilent(alternatives, following, sequence: false)                                            ||
				LiteralRun(alternatives, alternatives.Count - 1, following.Taught.Plain) == alternatives.Count ||
				CheckpointSilent(alternatives, following),

			// A call read as one scan is one method call that writes nothing, and its refusal
			// goes through `_fail`; in a lowered method one with a scanner is silent either way,
			// scanned where its reading in place would not be. Otherwise the call is silent where
			// it is read in place and its body is: a scan put before that reading (ScansFirst)
			// writes nothing either, and what refuses is the reading. One decision with the
			// compile's (CallScanned), asked without asking the body twice.
			Node.Call(var rule, _) =>
				ScannerOf(rule) is not null && (_lowering || ScannedHere(rule)) ||
				CallInPlace(rule) && _graph.Bodies.ContainsKey(rule) && SilentInPlace(rule, following),

			// A repetition inside another is silent exactly when it is itself the loop and
			// nothing else — which is the same question, asked of it. `Path = ('/' & Segment)*`
			// with `Segment` a repetition of its own is the shape this was refusing, and it is
			// the shape most path-like grammars are written in.
			//
			// Never one that recovers: it writes its turn and the way back to the element on the
			// arena (CompileRecoveringRepeat) whatever is proved about it. Taken for silent, the
			// braces of a call over kinds around it compiled to nothing (Machine.Stands).
			Node.Repeat repeat => !_recoveries.ContainsKey(node) && SilentRepeat(repeat, following),

			// An atomic group is first-match-commits, and that is a shape locals can hold:
			// try each alternative in order through the give-back door, and the first that
			// matches is final — nothing ever comes back, which is what "atomic" says.
			// The alternatives may share prefixes freely; what each must be is silent.
			// Under the view the compile hands the contents (Machine.CompileAtomic).
			Node.Atomic(var kept) => SilentAtomic(node, kept, following),

			_ => false,
		};
	}

	/// <summary>
	/// <see cref="Silent"/>'s Atomic case: the contents under the view the compile hands them
	/// (<see cref="CompileAtomic"/>).
	/// </summary>
	bool SilentAtomic(Node node, Node kept, FollowSets.Continuation following)
	{
		var inside = Commits(node) ? following.Committed() : following;

		return kept is Node.Choice(var options) { Selection: null }
			? AllSilentWithin(options, inside)
			: SilentWithin(kept, inside);
	}

	/// <summary>
	/// Whether a rule read in place is silent, asked as the compile reads it (<see cref="Compile"/>'s call): its
	/// body composed against its own seam, and handed what follows the call as that seam sees it. Asked against
	/// the caller's seam, a repetition in a rule of another namespace was proved a plain loop by what follows past
	/// the caller's trivia, then compiled with arena entries in a lowered method, which has no arena.
	/// </summary>
	bool SilentInPlace(RuleSymbol rule, FollowSets.Continuation following)
	{
		using var modes = Keeping();

		var handed = Handed(rule, following, _seam);

		_seam = FollowSets.SeamOf(rule, _graph);

		return Silent(Expanded(rule), handed);
	}

	/// <summary>
	/// Whether a choice neither of the first two ways admitted may still keep its way
	/// back in locals — the checkpoint class. Asked last, so a run of literals or a
	/// predicted choice keeps the form it always had. Answering yes marks the machine
	/// as one whose failures can tie (<see cref="Ties"/>), which the emitted
	/// <c>Failure</c> struct and the wrapper both need to know before a line of the
	/// method is rendered.
	/// </summary>
	bool CheckpointSilent(IReadOnlyList<Node> alternatives, FollowSets.Continuation following)
	{
		if (!_checkpointsAllowed || _valuesInLocals ||
			!AllSilent(alternatives, following, sequence: false))
			return false;

		Ties = true;

		return true;
	}

	/// <summary>
	/// <see cref="Silent"/>, inside a construct whose failures leave by a door rather
	/// than through <c>Fail:</c> — where a pending checkpoint site would be jumped past,
	/// so none may open. The compile of each such construct puts the same flag down.
	/// </summary>
	bool SilentWithin(Node node, FollowSets.Continuation following)
	{
		var checkpoints = _checkpointsAllowed;

		_checkpointsAllowed = false;

		try
		{
			return Silent(node, following);
		}
		finally
		{
			_checkpointsAllowed = checkpoints;
		}
	}

	/// <summary>
	/// Whether a look's body is silent as the look kept in locals compiles it: inside its doors, where no checkpoint
	/// opens and a call of a rule with a scanner is one scan (<see cref="CallScanned"/>). Asked by <see cref="Silent"/>
	/// and by the compile of the look, so that the two agree. "Anything" for the body's own continuation: what follows
	/// the lookahead does not follow the body, which is rewound.
	/// </summary>
	bool SilentLook(Node body)
	{
		var checkpoints = _checkpointsAllowed;

		_checkpointsAllowed = false;
		_doorLooking++;

		try
		{
			return Silent(body, FollowSets.Continuation.All);
		}
		finally
		{
			_doorLooking--;
			_checkpointsAllowed = checkpoints;
		}
	}

	/// <summary>The alternatives' half of <see cref="SilentWithin"/>.</summary>
	bool AllSilentWithin(IReadOnlyList<Node> nodes, FollowSets.Continuation following)
	{
		var checkpoints = _checkpointsAllowed;

		_checkpointsAllowed = false;

		try
		{
			return AllSilent(nodes, following, sequence: false);
		}
		finally
		{
			_checkpointsAllowed = checkpoints;
		}
	}

	/// <summary>
	/// Whether a repetition is a loop and nothing else — no entry, no count, no way back.
	/// </summary>
	/// <remarks>
	/// Asked in two places and it has to answer the same in both: here, to know whether the
	/// thing around it writes nothing, and at the point of compiling it, to decide what to
	/// write. Different answers would mean jumping past entries that were made after all.
	/// </remarks>
	bool SilentRepeat(Node.Repeat repeat, FollowSets.Continuation following)
	{
		// One estimate and two proofs, and the order is not an accident: the estimate only
		// chooses between two shapes that both mean the repetition, and the proofs are what
		// say the silent one is available at all. Too heavy to unroll answers no here and
		// the general machinery stays, which is the safe direction for a guess to fail in.
		// Possessive asks whether what follows can fail after a turn and want one back, so it
		// reads the view (Continuation.Taught); the body's own nodes are asked under their own.
		// Not one that ends at a turn that stood still: the general loop is what asks (EndsWhenStill).
		return !EndsWhenStill(repeat) &&
			Unrolls   (repeat) &&
			Possessive(repeat.Body, following.Taught) &&
			SilentWithin(repeat.Body, TurnFollowing(repeat, following));
	}

	/// <summary>
	/// Every one of them, each followed by what follows it.
	/// </summary>
	/// <remarks>
	/// Threaded the way compilation threads it, because it is the same question about the
	/// same nodes: a part of a sequence is followed by the rest of the sequence, and an
	/// alternative of a choice is followed by whatever the choice is.
	/// </remarks>
	bool AllSilent(IReadOnlyList<Node> nodes, FollowSets.Continuation following, bool sequence = true)
	{
		var after = following;

		for (var i = nodes.Count - 1; i >= 0; i--)
		{
			if (!Silent(nodes[i], after))
				return false;

			if (sequence)
				after = FollowSets.Precedes(nodes[i], after, _graph, _seam);
		}

		return true;
	}

	/// <summary>
	/// Whether a repetition of this body may run to its end and never be asked to give a
	/// turn back — asked of the model, which is where the question lives now.
	/// </summary>
	bool Possessive(Node body, FollowSets.Continuation following)
	{
		return Determinism.Possessive(body, following, _graph, _seam);
	}

	/// <summary>
	/// The character tests that decide a choice outright, or null where the input does not.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A choice normally has to be able to come back: it takes the first alternative that
	/// starts and, if that one fails later, tries the next. The entry it leaves behind is
	/// what makes coming back possible, and it is written on every visit whether or not
	/// anything ever comes back for it.
	/// </para>
	/// <para>
	/// Nothing ever does when the alternatives cannot begin with the same character. Suppose
	/// the character at hand belongs to the first set of one alternative and that alternative
	/// then fails. Any other alternative that could match here would have to begin with that
	/// same character, and by disjointness none does — so the choice fails with it, and the
	/// entry that would have been popped to discover this is pure cost. One character decides
	/// which alternative it is, and having decided, there is no second reading to keep.
	/// </para>
	/// <para>
	/// Every alternative must also consume something. An alternative that can match nothing
	/// matches everywhere, so it stays reachable after another has failed, and that is
	/// exactly the alternative an entry is needed for. First sets are approximate in the
	/// direction that says "anything" when unsure, and two of those overlap, so an
	/// alternative this cannot read gives up the optimization rather than mis-taking it.
	/// </para>
	/// </remarks>
	string[]? Predictive(IReadOnlyList<Node> alternatives)
	{
		if (!Determinism.Distinguishable(alternatives, _graph))
			return null;

		var tests = new string[alternatives.Count];

		for (var i = 0; i < alternatives.Count; i++)
			tests[i] = RangesTest(FirstSets.Of(alternatives[i], _graph).Ranges, Tabulate);

		return tests;
	}

	/// <summary>
	/// How many groups of alternatives make a first character worth switching on, and how
	/// many characters that switch may name.
	/// </summary>
	/// <remarks>
	/// Below four groups the chain is already about as short: it does not test the
	/// alternatives one by one but the <em>groups</em> one by one, because
	/// <see cref="Skipped"/> jumps a failed character test past everything that begins the
	/// same way. Four groups is four tests against one switch, and that is where a switch
	/// starts being the shorter road rather than merely a different one.
	///
	/// The character cap is what keeps a switch a switch. A jump table is a table, and a
	/// group whose first set is a Unicode letter category would name tens of thousands of
	/// them; the sets this is aimed at are alphabets — fifty-two characters for a list of
	/// case-insensitive keywords, which is what standard SQL's reserved words come to.
	/// </remarks>
	const int Grouped = 4;
	const int Switched = 128;

	/// <summary>
	/// The alternatives gathered by what they can begin with — or null where the first
	/// character does not divide them.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <see cref="Predictive"/> asks whether one character decides <em>which</em> alternative
	/// this is, and a list of keywords never lets it: <c>AND</c>, <c>ALL</c>, <c>ANY</c> and
	/// <c>AS</c> all begin with <c>A</c>. But one character does decide which <em>group</em>
	/// it is, and that is the useful half of the same fact. Sixty keywords are twenty-six
	/// groups, and the parse can be put into the right one by a switch rather than walked
	/// into by testing the groups in turn.
	/// </para>
	/// <para>
	/// A group is the alternatives a character can begin, in the order they were written:
	/// the characters are cut wherever any first set begins or ends, and between two cuts
	/// every character begins the same alternatives. An alternative outside the chosen
	/// group cannot match here whatever order it was written in, so leaving it untried is
	/// not a reordering of the choice but the removal of alternatives that were going to
	/// fail. Within a group the written order is kept exactly, and so is every way back
	/// between them. Sets that overlap without being equal — <c>NOT? BETWEEN</c>,
	/// <c>NOT? IN</c> and <c>NOT? LIKE</c>, which share <c>NOT</c> and nothing else — put
	/// the shared character in a group of the three and each other character in a group
	/// of its own, which is the switch a person writes; before, they were the one shape
	/// that could not be dispatched, and a predicate's tail was tried alternative by
	/// alternative on every clause of the SQL yardstick.
	/// </para>
	/// <para>
	/// Every member of a group admits every character that chooses it, which is what makes
	/// the group's own chain cheaper than the same chain standing alone — see the
	/// <c>proven</c> argument of <c>CompileChainedChoice</c>. Both halves of that follow
	/// from the switch being the only way in.
	/// </para>
	/// </remarks>
	/// <param name="least">
	/// How many groups make a switch worth writing. Four for the automaton, where the
	/// alternatives it would replace are tests over characters; two for the reader, where
	/// each is a call into a method that refuses, and a person would have switched on the
	/// token.
	/// </param>
	/// <summary>
	/// The alternatives in the order a chain of first-character tests reads them, narrowest
	/// first — or null where one character does not tell every one of them from every other.
	/// </summary>
	/// <remarks>
	/// <para>
	/// What <see cref="Dispatchable"/> refuses for being too wide rather than for not deciding:
	/// a switch names its characters, and a class written as its complement, <c>[^ '"' | '\\']</c>,
	/// is sixty-five thousand of them. The first character decides all the same, and where it
	/// does, no alternative but the one it chose can begin here, so there is nothing to come
	/// back for either — the way the ordered reading opened into such a choice led nowhere.
	/// </para>
	/// <para>
	/// Written order is not kept, and need not be: where no two alternatives can begin with the
	/// same character, at most one of them can match, whichever is tried first. Narrowest first
	/// so that the widest, usually a complement, is the one read without a test of its own.
	/// </para>
	/// </remarks>
	/// <summary>
	/// Alternatives that all begin with the seam and that the first character after it tells
	/// apart — each with what it begins with past the seam, narrowest first — or null.
	/// </summary>
	/// <remarks>
	/// A fold's operators are written that way: <c>trivia &amp; '+' &amp; trivia &amp; r: Expr =&gt; …
	/// | trivia &amp; '-' &amp; …</c>. Each alternative begins with the same run of trivia, so no first
	/// set tells them apart, and the ordered reading opened a way into them. Past the trivia the
	/// operator does. The alternatives are not taken apart for it — their constructions are keyed
	/// by the fold — so the reader looks past the seam once and reads the alternative it chose
	/// whole, trivia included. That is sound where the seam leaves nothing to come back to and
	/// builds nothing (<see cref="ReadOnce"/>): read twice from one place, it answers the same.
	/// </remarks>
	internal List<(FirstSets.First Set, Node Node)>? PastTheSeam(IReadOnlyList<Node> alternatives)
	{
		if (alternatives.Count < 2 || _seam is not { } seam || !ReadOnce(seam))
			return null;

		var rests = new List<Node>(alternatives.Count);

		foreach (var alternative in alternatives)
		{
			if (Bare(alternative) is not Node.Sequence(var parts) || parts.Count < 2 ||
				parts[0] is not Node.Call(var called, { Count: 0 }) || !ReferenceEquals(called, seam))
				return null;

			rests.Add(parts.Count == 2 ? parts[1] : new Node.Sequence([.. parts.Skip(1)]));
		}

		if (Chainable(rests) is not { } chain)
			return null;

		// Chainable ordered the rests; hand the alternatives back in that order.
		return [.. chain.Select(one => (one.Set, alternatives[rests.IndexOf(one.Node)]))];
	}

	/// <summary>
	/// Whether the seam's reading opens no way and builds nothing: an atomic group, or a run of
	/// one class that never gives a character back — `trivia = [' ' | '\t']*` as most grammars
	/// write it, whose run the seam analysis settles.
	/// </summary>
	bool ReadOnce(RuleSymbol seam)
	{
		if (!_graph.Bodies.TryGetValue(seam, out var body))
			return false;

		if (_results.QualifiedOf(seam) is not null)
			return false;

		switch (Bare(body))
		{
			case Node.Atomic:
				return true;

			case Node.Repeat repeat when RunTest(repeat.Body) is not null:
				_follows ??= FollowSets.Of(_graph);

				return Determinism.NeverGivesBack(
					repeat,
					(_follows.TryGetValue(seam, out var after) ? after : FollowSets.Continuation.All).Taught,
					_graph, FollowSets.SeamOf(seam, _graph));

			default:
				return false;
		}
	}

	internal List<(FirstSets.First Set, Node Node)>? Chainable(IReadOnlyList<Node> alternatives)
	{
		if (alternatives.Count < 2)
			return null;

		var chain = new List<(FirstSets.First Set, Node Node, long Width, int Index)>(alternatives.Count);

		for (var i = 0; i < alternatives.Count; i++)
		{
			if (Decidable(alternatives[i]) is not { Ends: false } set)
				return null;

			foreach (var other in chain)
				if (other.Set.Overlaps(set))
					return null;

			var width = 0L;

			foreach (var range in set.Ranges)
				width += range.To - range.From + 1;

			chain.Add((set, alternatives[i], width, i));
		}

		return [.. chain.OrderBy(static one => one.Width).ThenBy(static one => one.Index).Select(static one => (one.Set, one.Node))];
	}

	/// <summary>
	/// Whether the alternatives' first characters lie within a group table's reach
	/// (<see cref="KindTableSize"/>), asked before the groups are cut for one.
	/// </summary>
	/// <remarks>
	/// Over characters a name begins with a Unicode category, and the groups of such a choice
	/// were cut one stretch at a time until they named more than a table holds, for a table that could
	/// never be written: GramGrammar's generation took a fifth longer for nothing.
	/// </remarks>
	internal bool SpansAKindTable(IReadOnlyList<Node> alternatives)
	{
		var from = int.MaxValue;
		var to   = 0;

		foreach (var alternative in alternatives)
		{
			if (Decidable(alternative) is not { Ends: false } set)
				return false;

			foreach (var range in set.Ranges)
			{
				from = global::System.Math.Min(from, range.From);
				to   = global::System.Math.Max(to, range.To);
			}
		}

		return to - from + 1 <= KindTableSize;
	}

	/// <param name="named">
	/// How many characters the groups may name together: <see cref="Switched"/> for a switch
	/// on the characters, more where the switch is on a table of them (<see cref="KindTable"/>).
	/// </param>
	List<(FirstSets.First Set, List<Node> Members)>? Dispatchable(
		IReadOnlyList<Node> alternatives, int least = Grouped, int named = Switched)
	{
		var cap = named;

		if (alternatives.Count < least)
			return null;

		var sets = new FirstSets.First[alternatives.Count];
		var cuts = new SortedSet<int>();

		for (var i = 0; i < alternatives.Count; i++)
		{
			// `Ends` is not a character and cannot be switched on; the rest of what makes a
			// first set unusable `Decidable` already refuses.
			if (Decidable(alternatives[i]) is not { Ends: false } set)
				return null;

			sets[i] = set;

			foreach (var range in set.Ranges)
			{
				cuts.Add(range.From);
				cuts.Add(range.To + 1);
			}
		}

		// Between two cuts every character begins the same alternatives, and a group is
		// those alternatives — one group per distinct set of them, its characters the
		// stretches that chose it, in the order the characters come.
		var groups = new List<(List<CharRange> Ranges, List<Node> Members)>();
		var index  = new Dictionary<string, int>(StringComparer.Ordinal);
		var from   = -1;

		named = 0;

		foreach (var cut in cuts)
		{
			if (from >= 0)
			{
				var key     = "";
				var members = new List<Node>();

				for (var i = 0; i < sets.Length; i++)
					if (Admits(sets[i], (char)from))
					{
						key += i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",";
						members.Add(alternatives[i]);
					}

				if (key.Length > 0)
				{
					named += cut - from;

					if (named > cap)
						return null;

					if (!index.TryGetValue(key, out var at))
					{
						index[key] = at = groups.Count;
						groups.Add(([], members));
					}

					groups[at].Ranges.Add(new CharRange((char)from, (char)(cut - 1)));
				}
			}

			from = cut;
		}

		if (groups.Count < least)
			return null;

		return groups.ConvertAll(static group => (FirstSets.First.Chars(group.Ranges), group.Members));

		static bool Admits(FirstSets.First set, char c)
		{
			foreach (var range in set.Ranges)
				if (range.From <= c && c <= range.To)
					return true;

			return false;
		}
	}

	/// <summary>
	/// How many alternatives ending at <paramref name="at"/> are plain text, up to two or
	/// more.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Two is where it starts paying: one literal alternative is compiled as it always was,
	/// and the saving is in not writing down where to come back to between one literal and
	/// the next.
	/// </para>
	/// <para>
	/// A run is decided where its members differ, in the order they were written, and never
	/// comes back — so it is admitted only where no pair of them needs coming back for. Two
	/// that begin differently never do; a pair where one begins the other is the case
	/// <see cref="PrefixSettled"/> decides.
	/// </para>
	/// </remarks>
	/// <summary>
	/// How many alternatives ending at <paramref name="at"/> are plain text and may be
	/// compiled as one, whether or not any of them needs a way back.
	/// </summary>
	/// <remarks>
	/// <see cref="LiteralRun"/> asks whether the run needs no way back at all, which is what
	/// decides whether the choice is silent. This asks the wider question the compiler needs:
	/// whether the texts can be compared together, sharing their prefix and testing only
	/// their tails. A later alternative that continues an earlier one — `"http" | "https"` —
	/// is admitted here and refused there, because it is compiled with a way back to the
	/// continuation rather than without one.
	///
	/// The other direction stays with <see cref="PrefixSettled"/>: an earlier alternative
	/// that is <em>longer</em> may need coming back to the shorter one written after it, and
	/// whether it does depends on what follows the choice, which is not a fact about the
	/// texts.
	/// </remarks>
	static int LiteralGroup(IReadOnlyList<Node> alternatives, int at, FirstSets.First following)
	{
		var run = 0;

		while (at - run >= 0 && alternatives[at - run] is Node.Literal { IgnoreCase: false })
			run++;

		if (run < 2)
			return 0;

		for (var i = at - run + 1; i <= at; i++)
			for (var j = i + 1; j <= at; j++)
				if (alternatives[i] is Node.Literal(var earlier) &&
					alternatives[j] is Node.Literal(var later) &&
					!later.StartsWith(earlier, StringComparison.Ordinal) &&
					!PrefixSettled(earlier, later, following))
				{
					return 0;
				}

		return run;
	}

	/// <summary>
	/// Whether no alternative written after the literal run <paramref name="from"/>..<paramref name="to"/>
	/// can be needed once a member of the run has matched.
	/// </summary>
	/// <remarks>
	/// A run compiled as one keeps no way back, so a failure after the member it took fails the
	/// choice. That is the choice's answer only where every later alternative would have failed
	/// at the same position: a later literal that a member settles (<see cref="PrefixSettled"/>,
	/// asked with the member written first), or any other alternative whose first set is known
	/// and holds no character a member begins with.
	/// </remarks>
	bool LaterSettled(IReadOnlyList<Node> alternatives, int from, int to, FirstSets.First following)
	{
		var begins = Begins(alternatives, from, to);

		for (var later = to + 1; later < alternatives.Count; later++)
		{
			if (alternatives[later] is Node.Literal { IgnoreCase: false } literal)
			{
				for (var member = from; member <= to; member++)
					if (alternatives[member] is Node.Literal(var text) && !PrefixSettled(text, literal.Text, following))
						return false;

				continue;
			}

			if (Decidable(alternatives[later]) is not { } first || first.Overlaps(begins))
				return false;
		}

		return true;
	}

	/// <summary>The run of literal alternatives ending at <paramref name="at"/> never come back to (<see cref="WriteProofs.LiteralRun"/>).</summary>
	static int LiteralRun(IReadOnlyList<Node> alternatives, int at, FirstSets.First following)
	{
		return WriteProofs.LiteralRun(alternatives, at, following);
	}

	/// <summary>Whether two literal alternatives can be decided where they differ (<see cref="WriteProofs.PrefixSettled"/>).</summary>
	static bool PrefixSettled(string first, string second, FirstSets.First following)
	{
		return WriteProofs.PrefixSettled(first, second, following);
	}

	/// <summary>What a run of literal alternatives can begin with.</summary>
	static FirstSets.First Begins(IReadOnlyList<Node> alternatives, int from, int to)
	{
		var ranges = new List<CharRange>();

		for (var i = from; i <= to; i++)
			if (alternatives[i] is Node.Literal(var text))
			{
				if (text.Length == 0)
					return FirstSets.First.All;

				ranges.Add(new CharRange(text[0], text[0]));
			}

		return FirstSets.First.Chars(ranges);
	}

	/// <summary>What an alternative can be decided by (<see cref="WriteProofs.Decidable"/>).</summary>
	FirstSets.First? Decidable(Node alternative)
	{
		return _proofs.Decidable(alternative);
	}

	/// <summary>A test over <c>c</c> for membership of a set of ranges.</summary>
	/// <remarks>
	/// Three shapes and the widest set has one too: comparisons while there are few enough
	/// to read, a table while the set stays inside ASCII, and a searched array of bounds for
	/// everything else — which is what a Unicode category is, and what used to be rendered
	/// as nothing at all.
	/// </remarks>
	string RangesTest(
		IReadOnlyList<CharRange> ranges, Func<IReadOnlyList<CharRange>, string?>? tabulate = null)
	{
		if (tabulate?.Invoke(ranges) is { } table)
			return table;

		if (ranges.Count > Emitted)
			return $"{Search}({Wide(ranges)}, c)";

		var tests = new string[ranges.Count];

		for (var i = 0; i < ranges.Count; i++)
			tests[i] = ranges[i].IsSingle
				? $"c == {CSharpEmitter.Char(ranges[i].From)}"
				: $"(c >= {CSharpEmitter.Char(ranges[i].From)} && c <= {CSharpEmitter.Char(ranges[i].To)})";

		return string.Join(" || ", tests);
	}

	/// <summary>
	/// The character test a repetition's body is, or null where the body is anything more.
	/// </summary>
	/// <remarks>
	/// A body that consumes exactly one character and keeps nothing is the case where the
	/// general machinery is pure overhead: it has no choice to resume, no capture to record
	/// and no frame to return to, so every iteration's arena traffic is bookkeeping about
	/// nothing. The test is written against <c>c</c>, like every other element test.
	/// <para>
	/// Whether the body is one is <see cref="ExecutionPlan.OneCharacter"/>'s answer, which the
	/// analysis of repetitions that read a run two ways asks as well; this writes the test. It
	/// is written as it always was, every alternative up to the first that is not one, since a
	/// class table it names is declared by being named.
	/// </para>
	/// </remarks>
	string? RunTest(Node body)
	{
		var test = WrittenTest(body);
		var one  = ExecutionPlan.OneCharacter(body, _graph, MeantInPlace);

		System.Diagnostics.Debug.Assert(one == (test is not null), "The test written and the plan's answer disagree.");

		return one ? test : null;
	}

	/// <summary>The test <see cref="RunTest"/> writes, or null where the body is not one character.</summary>
	string? WrittenTest(Node body)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => WrittenTest(body));

		switch (body)
		{
			case Node.Element element:
			{
				var test = CSharpEmitter.Test(element, Tabulate);

				return test == "false" ? null : test;
			}

			case Node.Literal(var value) { IgnoreCase: false } when value.Length == 1:
				return $"c == {CSharpEmitter.Char(value[0])}";

			// A rule that is inlined anyway is its body written somewhere else, and a grammar
			// names its character classes far more often than it spells them out.
			//
			// One the plan meant to write in place and the machine calls instead, its expansion past
			// what the machine writes (ExecutionPlan.WrittenInPlace): still one character, as the
			// analyses take it to be (GRAM4052), so still one test — written from its distinct tests,
			// each rule asked once, and not from the expansion, which is what was too large.
			case Node.Call(var rule, _) call when MeantInPlace(rule):
				return Spelled(call, rule) == TestSpelling.Expanded ? WrittenTest(_graph.Bodies[rule]) : CappedTest(rule);

			case Node.Sequence(var nodes) when nodes.Count == 1:
				return WrittenTest(nodes[0]);

			// A token that has to touch the one before it (LexicalSplit.Gaps.cs): its test, and the
			// glue's comparison of where the last token ended and this one begins, the glue's own.
			case Node.Sequence([Node.Glue, var touching]) when OverKinds:
				return WrittenTest(touching) is { } touches
					? $"({touches}) && (p == failure.First || parserStarts[p - 1] + parserLengths[p - 1] == parserStarts[p])"
					: null;

			// Alternatives that each consume exactly one character and keep nothing are a
			// disjunction, not a choice: whichever one matched, the position afterwards is the
			// same and so is the continuation, so there is nothing to come back to.
			case Node.Choice(var alternatives) { Selection: null }:
			{
				var tests = new string[alternatives.Count];

				for (var i = 0; i < alternatives.Count; i++)
					if (WrittenTest(alternatives[i]) is { } test)
						tests[i] = test == "true" ? "true" : $"({test})";
					else
						return null;

				return string.Join(" || ", tests);
			}

			default:
				return null;
		}
	}

	/// <summary>
	/// How a one-character test spells a call of a rule meant in place: its body written out where the
	/// machine writes it in place (<see cref="CanInline"/>), its distinct tests where the body is past the
	/// ceiling (<see cref="CappedTest"/>). Both test the same characters; which one is C#'s to choose, and
	/// the readers hold it in the ledger as they are settled and print what is held.
	/// </summary>
	TestSpelling Spelled(Node call, RuleSymbol rule)
	{
		if (_ledgerUse == LedgerUse.Printing && !_lowering)
			return Ledger.TestOf(call);

		var spelling = CanInline(rule) ? TestSpelling.Expanded : TestSpelling.Capped;

		return _ledgerUse == LedgerUse.Filling && !_lowering ? Ledger.RecordTest(call, spelling) : spelling;
	}

	/// <summary>
	/// Whether the plan meant a call to <paramref name="rule"/> to be written in place, whether or not
	/// the machine writes it there: <see cref="CanInline"/> before the ceiling on the size of what is
	/// written (<see cref="ExecutionPlan.WrittenInPlace"/>), as the analyses read it.
	/// </summary>
	bool MeantInPlace(RuleSymbol rule)
	{
		return _plan.CompiledInPlace.Contains(rule) && (_lowering || SaysOf(rule) is null);
	}

	/// <summary>
	/// The test of one character a rule meant in place reads, from the distinct tests it reaches; null
	/// where it reads anything else.
	/// </summary>
	/// <remarks>
	/// A disjunction, so a test reached twice is the same test, and a rule reached twice is the same
	/// rule: walked with a stack of its own and each rule once, so a diamond of choices costs its size
	/// and not the number of its paths.
	/// </remarks>
	string? CappedTest(RuleSymbol rule)
	{
		if (_cappedTests.TryGetValue((rule, _lowering), out var known))
			return known;

		var tests   = new List<string>();
		var seen    = new HashSet<string>(StringComparer.Ordinal);
		var entered = new HashSet<RuleSymbol> { rule };
		var pending = new Stack<Node>();
		var one     = true;

		pending.Push(_graph.Bodies[rule]);

		while (one && pending.Count > 0)
		{
			switch (pending.Pop())
			{
				case Node.Element element:
				{
					var test = CSharpEmitter.Test(element, Tabulate);

					if (test == "false")
						one = false;
					else if (seen.Add(test))
						tests.Add(test);

					break;
				}

				case Node.Literal(var value) { IgnoreCase: false } when value.Length == 1:
				{
					var test = $"c == {CSharpEmitter.Char(value[0])}";

					if (seen.Add(test))
						tests.Add(test);

					break;
				}

				case Node.Call(var called, _) when MeantInPlace(called):
					if (entered.Add(called))
						pending.Push(_graph.Bodies[called]);

					break;

				case Node.Sequence(var nodes) when nodes.Count == 1:
					pending.Push(nodes[0]);

					break;

				case Node.Choice(var alternatives) { Selection: null }:
					for (var i = alternatives.Count - 1; i >= 0; i--)
						pending.Push(alternatives[i]);

					break;

				default:
					one = false;

					break;
			}
		}

		string? written = null;

		if (one)
		{
			for (var i = 0; i < tests.Count; i++)
				tests[i] = tests[i] == "true" ? "true" : $"({tests[i]})";

			written = tests.Contains("true") ? "true" : string.Join(" || ", tests);
		}

		_cappedTests[(rule, _lowering)] = written;

		return written;
	}

	/// <summary>
	/// <see cref="CappedTest"/> by rule and by whether the machine is lowering: which calls are meant in
	/// place (<see cref="MeantInPlace"/>) differs between the two, and so may the test.
	/// </summary>
	readonly Dictionary<(RuleSymbol Rule, bool Lowering), string?> _cappedTests = [];
}
