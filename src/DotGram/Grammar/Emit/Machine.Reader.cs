using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Grammar.Plan;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The reader: a grammar as the methods a person would have written.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why statements rather than regions.</b> A rendering by methods grown out of the
/// automaton keeps its vocabulary: a rule is one method, but inside it every construct is a
/// labelled region and every failure is a jump. That shape is right for one machine of a
/// thousand states, which is a graph and nothing else; for a method it is a graph nobody
/// asked for, and taking its dead jumps, labels, marks and locals back out means asking a
/// question about one construct of the whole method.
/// </para>
/// <para>
/// Here a construct is a statement. A sequence is statements one after another; a failure
/// is <c>return -1</c>; a repetition is a <c>while</c>; a choice is a switch on what the
/// alternatives begin with, or one attempt after another where the first token does not
/// divide them. An alternative that can fail halfway and has a sibling after it becomes a
/// method of its own, because that is how a caller learns it failed without a jump — and
/// where the choice dispatches, no alternative needs one, since failing the alternative the
/// token chose is failing the choice.
/// </para>
/// <para>
/// <b>What it reads.</b> Values, handed to the carrier (<c>Machine.Direct.Values.cs</c>
/// and the carriers beside it); guards, marks and folds; a rule written with binding powers,
/// entered at a strength (§4.3.1); and the tape of ways back that reading characters needs
/// — over kinds only a rule marked <c>?</c> keeps one, since everywhere else a rule's answer
/// stands (§4). What it does not read the engine keeps: <see cref="CanDirect"/> is the gate,
/// refusing a stream, a <c>find</c>, a recovery, a captured lookahead, a call with
/// arguments, an external recognizer that keeps a value and a guard it cannot hand what the
/// guard names, and it says why (<see cref="Refusal"/>) rather than guesses.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>The refusal recorder the emitted readers call.</summary>
	const string Refusing = "Refuse_DotGram";

	/// <summary>What a reader that says refusals by the rule calls to record one at a place (<see cref="SaysByRule"/>).</summary>
	internal const string RefuseAt = "RefuseAt_DotGram";

	/// <summary><see cref="RefuseAt"/> where the quiet reading writes down how far it got (<see cref="KeepsDoors"/>).</summary>
	internal const string RefusedAt = "RefusedAt_DotGram";

	/// <summary>
	/// What a place of a reader records where it refuses: the set of old a reader that records sets names, and the code
	/// the recorder of a reader that says refusals by the rule is told (<see cref="SaidTables.Code"/>), as C#: a constant,
	/// or what a walk worked out; -1 where it names no place and only says how far the reading got.
	/// </summary>
	/// <param name="Refused">
	/// The items on which the place names something other than <paramref name="Code"/> (<see cref="RecordSite.Refused"/>),
	/// less those the refusal is written where it cannot meet (<see cref="PastEnd"/>, <see cref="NoneOf"/>): written
	/// into the refusal by <see cref="CodeAt"/>.
	/// </param>
	internal readonly record struct Wanted(string Set, string Code, IReadOnlyList<RefusedBegin>? Refused = null)
	{
		/// <summary>The same refusal written where the reading stands past the end of the input, on no item at all.</summary>
		public Wanted PastEnd => this with { Refused = null };

		/// <summary>The same refusal written where the item in hand is known to be none of <paramref name="ruledOut"/>.</summary>
		public Wanted NoneOf(IEnumerable<CharRange> ruledOut)
		{
			if (Refused is null)
				return this;

			var known = ruledOut.ToList();
			var left  = Refused.Where(one => !one.Ranges.All(range => Covered(range, known))).ToList();

			return this with { Refused = left.Count == 0 ? null : left };

			static bool Covered(CharRange range, List<CharRange> known)
			{
				for (int one = range.From; one <= range.To; one++)
					if (!known.Any(other => other.From <= one && one <= other.To))
						return false;

				return true;
			}
		}

		/// <summary>A refusal that names nothing.</summary>
		public static readonly Wanted None = new("null", "-1");

		/// <summary>A refusal of a place, or of a set of them, by its code.</summary>
		public static Wanted Of(int code)
		{
			return new Wanted("null", code.ToString(CultureInfo.InvariantCulture));
		}
	}

	/// <summary>The seams of the grammar and every rule they reach: read, by the engine, without recording what they refuse.</summary>
	internal HashSet<RuleSymbol> SeamReached => _seamReached ??= ReachedFromSeams();

	HashSet<RuleSymbol>? _seamReached;

	/// <summary>Whether a node stands in the body of a rule the seam reaches.</summary>
	bool InSeam(Node node)
	{
		return (_seamNodes ??= NodeWalk.ByIdentity(SeamReached.Where(_graph.Bodies.ContainsKey).SelectMany(rule => NodeWalk.Descendants(_graph.Bodies[rule])))).Contains(node);
	}

	HashSet<Node>? _seamNodes;

	/// <summary>
	/// The negative looks that begin a turn of a repetition, whose refusal is not recorded
	/// (ReaderWriter.EmitLookahead): the loop ends where they refuse, and the continuation — or the
	/// loop short of its fewest turns — says what was wanted there. The machine's, not the writer's:
	/// the turn is written by the writer of the rule, and the look by the writer of the part the
	/// turn is lowered into.
	/// </summary>
	readonly HashSet<Node> _quietLooks = new(NodeIdentity.Instance);

	HashSet<RuleSymbol> ReachedFromSeams()
	{
		var reached = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		foreach (var trivia in _graph.Trivia.Values)
			if (trivia is Node.Call(var seam, _) && reached.Add(seam))
				pending.Push(seam);

		while (pending.Count > 0)
			if (_graph.Bodies.TryGetValue(pending.Pop(), out var body))
				foreach (var node in NodeWalk.Descendants(body))
					if (node is Node.Call(var called, _) && reached.Add(called))
						pending.Push(called);

		return reached;
	}

	bool _readerWays = true;

	/// <summary>
	/// Whether a rule is a token or a few tokens and nothing else — no rule under it, no
	/// repetition, no guard, no look — so that its reader is what a hand-written parser would
	/// write inline where it is called.
	/// </summary>
	bool Trivial(RuleSymbol rule)
	{
		return Trivial(_graph.Bodies[rule]);
	}

	/// <summary>The same of what a rule or a part of one reads.</summary>
	static bool Trivial(Node read)
	{
		var leaves = 0;

		foreach (var node in NodeWalk.Descendants(read))
		{
			switch (node)
			{
				case Node.Call:
				case Node.Repeat:
				case Node.Counted:
				case Node.Same:
				case Node.Guard:
				case Node.Lookahead:
				case Node.Behind:
				case Node.Reading:
				case Node.External:
					return false;

				case Node.Literal:
				case Node.Element:
					leaves++;
					break;
			}
		}

		return leaves > 0 && leaves <= 8;
	}

	/// <summary>
	/// The rules a way back has to be written into: the ones that put something on the
	/// tape, and the ones that call them.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A way back is a loop that calls the body again after moving the tape on, and it can
	/// only do something where there is something on the tape to move. A rule that opens no
	/// way, and calls nothing that opens one, has one reading and is written as one method.
	/// </para>
	/// <para>
	/// A caller is included even though the callee has a way back of its own: the callee
	/// answered and the caller failed after it, and asking the callee for its next answer
	/// is the caller running again from the top with the tape moved on.
	/// </para>
	/// </remarks>
	/// <summary>
	/// The rules that put something on the tape, once it is known — null while the first
	/// pass is still finding out, which is read as "assume any of them might".
	/// </summary>
	HashSet<RuleSymbol>? _opens;

	HashSet<RuleSymbol> Opens(IReadOnlyList<RuleSymbol> rules, HashSet<RuleSymbol> opens)
	{
		// A rule that calls one is one, which takes as many passes as the call chain is
		// deep and settles because nothing is ever taken out.
		//
		// Not over kinds, where a rule's answer stands (§4). There a rule that gives back
		// does so inside itself: the loop around it asks its body again until it answers or
		// until the tape has nothing left to move on, and seals what it opened the moment it
		// does answer. So by the time such a rule has returned there is nothing under it for
		// a caller to retry — it was sealed or it was exhausted — and a caller that opens no
		// way of its own needs no way back into it. The whole of an expression grammar's
		// ladder was written twice over for one repetition at the bottom of it.
		for (var again = !OverKinds; again; )
		{
			again = false;

			// A sealed climb (RecognitionGraph.SealedClimbs) seals what it opened once it has answered, as a
			// rule over kinds does: nothing under it is left for a caller to retry either.
			foreach (var rule in rules)
				if (!opens.Contains(rule) &&
					NodeWalk.Reading(_graph.Bodies[rule], _graph)
						.Any(one => one is Node.Call(var called, _) && opens.Contains(called) && !_graph.SealedClimbs.Contains(called)))
				{
					opens.Add(rule);
					again = true;
				}
		}

		return opens;
	}

	/// <summary>
	/// Whether anything under a node can put something on the tape: a rule it calls that
	/// does, once the first pass has said which those are.
	/// </summary>
	bool Opens(Node node)
	{
		return _opens is null ||
		NodeWalk.Descendants(node).Any(one => one is Node.Call(var called, _) && _opens.Contains(called));
	}

	/// <summary>
	/// The rules a reading of which that held may leave a way a retry can still move, once it is
	/// known — null while the first pass is still finding out, which is read as "any of them might".
	/// </summary>
	/// <remarks>
	/// Fewer than the rules that put something on the tape (<see cref="_opens"/>): what braces or a
	/// look keep is sealed where they end, and a way that is spent is read again but never moved. A
	/// repetition that keeps no way per turn asks this of its turn (<c>EmitTurns</c>): only a turn
	/// that may leave such a way is ever read again from inside once it has ended. Taken too wide,
	/// it costs such a repetition a way it did not need; too narrow, the step over its turns.
	/// </remarks>
	HashSet<RuleSymbol>? _leaves;

	HashSet<RuleSymbol> Leaves(IReadOnlyList<RuleSymbol> rules, HashSet<RuleSymbol> leaves)
	{
		// A rule that calls one, where nothing seals what the call left, is one. Not over kinds,
		// where a rule seals what it opened the moment it answers (Opens).
		for (var again = !OverKinds; again; )
		{
			again = false;

			foreach (var rule in rules)
				if (!leaves.Contains(rule) && Unsealed(_graph.Bodies[rule]).Any(leaves.Contains))
				{
					leaves.Add(rule);
					again = true;
				}
		}

		return leaves;
	}

	/// <summary>The rules a node calls where neither braces nor a look seal what the call left.</summary>
	IEnumerable<RuleSymbol> Unsealed(Node node)
	{
		var pending = new Stack<Node>();

		pending.Push(node);

		while (pending.Count > 0)
		{
			var current = pending.Pop();

			if (current is Node.Atomic or Node.Lookahead)
				continue;

			if (current is Node.Call(var called, _))
				yield return called;

			foreach (var child in current.Children)
				pending.Push(child);

			if (_graph.Recoveries.TryGetValue(current, out var recovery))
				pending.Push(recovery.Sync);
		}
	}

	/// <summary>
	/// Whether a rule a node calls may leave a way a retry can still move, where nothing seals it
	/// (<see cref="_leaves"/>).
	/// </summary>
	bool Leaves(Node node)
	{
		return _leaves is null || Unsealed(node).Any(_leaves.Contains);
	}

	/// <summary>
	/// Whether a node does nothing but say how far it reads: it leaves no value, capture, binding
	/// or record behind, here or in a rule it calls.
	/// </summary>
	/// <remarks>
	/// <para>
	/// What a replay may step over without calling it again (<c>EmitTurns</c>): called again, it
	/// would read the same characters to the same end and leave nothing behind but that end. A
	/// recognizer of the host is let in, as long as it hands back no value and reads no context:
	/// the engine resumes a way where it was opened and does not call it again either.
	/// </para>
	/// <para>
	/// So are a look, a count, a text read again, and a guard or a <c>switch</c> that names neither
	/// a built value nor the context: each answers from the text and from what the rule held before
	/// it, the same whenever it is asked (§7.2), and what a look decided is sealed where it ends. A
	/// guard that names a built value is not: where the tape carries, the value is built for it out
	/// of the log and stays built, which is something written, and where values are built as they
	/// are read, the guard throws what building it threw. Nor is one that names the context, which
	/// may tell how many times it was asked. A mark names no capture and is put back where its
	/// operand ends (§7.8): a count the reader keeps where values are built as they are read, which
	/// nothing under a turn that builds nothing reads, and a pair of records where the tape carries
	/// (<c>ValueCarrier.Mark</c>), so it is let in on the first alone.
	/// </para>
	/// <para>
	/// Rules are answered together, so that one which calls itself, or two which call each other,
	/// leave nothing where nothing else under them does (<see cref="LeavingBehind"/>).
	/// </para>
	/// </remarks>
	internal bool OnlyRecognizes(Node node)
	{
		var leaving = _leavingBehind ??= LeavingBehind();

		return !NodeWalk.Descendants(node).Any(one => LeavesBehind(one, leaving));
	}

	HashSet<RuleSymbol>? _leavingBehind;

	/// <summary>
	/// The rules a reading of which leaves something behind beside how far it read: a value of its
	/// own, something a node of its body leaves, or what a rule it calls leaves.
	/// </summary>
	HashSet<RuleSymbol> LeavingBehind()
	{
		var leaving = new HashSet<RuleSymbol>();
		var callers = new Dictionary<RuleSymbol, List<RuleSymbol>>();
		var pending = new Stack<RuleSymbol>();

		foreach (var rule in _rules)
		{
			var leaves = Valued(rule) || _graph.Externals.ContainsKey(rule);

			foreach (var node in NodeWalk.Descendants(_graph.Bodies[rule]))
			{
				leaves |= LeavesBehind(node, leaving);

				if (node is not Node.Call(var called, _))
					continue;

				if (!callers.TryGetValue(called, out var calling))
					callers[called] = calling = [];

				calling.Add(rule);
			}

			if (leaves)
				pending.Push(rule);
		}

		// What a rule leaves behind, every rule that calls it leaves behind as well.
		while (pending.Count > 0)
		{
			var rule = pending.Pop();

			if (leaving.Add(rule) && callers.TryGetValue(rule, out var calling))
				foreach (var caller in calling)
					pending.Push(caller);
		}

		return leaving;
	}

	/// <summary>
	/// Whether one node leaves something of its own behind, or calls a rule among
	/// <paramref name="leaving"/> (<see cref="OnlyRecognizes"/>). A kind this does not name is
	/// taken to leave something.
	/// </summary>
	bool LeavesBehind(Node node, HashSet<RuleSymbol> leaving)
	{
		if (_graph.Recoveries.ContainsKey(node))
			return true;

		switch (node)
		{
			case Node.Empty or Node.Element or Node.Literal or Node.Glue or Node.Sequence or Node.Choice or Node.Atomic or Node.Repeat:
			case Node.Lookahead or Node.Behind or Node.Reading or Node.Condition or Node.Same or Node.Counted:
				return false;

			case Node.External external:
				return external.HasValue || external.UsesContext;

			case Node.Guard guard:
				return !_owners.TryGetValue(guard, out var asking) || GuardAsksValue(asking, guard) ||
					CSharpEmitter.Uses(_graph, guard.Text, "context");

			case Node.Marked marked:
				return Carrier is not ImmediateCarrier || CSharpEmitter.Uses(_graph, marked.Text, "context");

			// A rule of another machine is not asked: its readers are not written here.
			case Node.Call call:
				return leaving.Contains(call.Rule) || !_ruleIds.ContainsKey(call.Rule) || Valued(call.Rule) ||
					_graph.Externals.ContainsKey(call.Rule);

			default:
				return true;
		}
	}

	/// <summary>
	/// What may follow a rule where it is called, which is what says whether a run inside
	/// it can ever be asked for a shorter reading.
	/// </summary>
	FollowSets.Continuation FollowOf(RuleSymbol rule)
	{
		_follows ??= FollowSets.Of(_graph);

		return _follows.TryGetValue(rule, out var following)
			? following
			: FollowSets.Continuation.All;
	}

	/// <summary>
	/// How many methods the rule being written has been cut into.
	/// </summary>
	/// <remarks>
	/// One counter for the rule and not one per writer. A part may extract a part of its
	/// own — a choice inside an alternative, a repetition inside one — and a counter
	/// belonging to the writer numbered that one from zero again, giving two methods one
	/// name.
	/// </remarks>
	int _readerPart;

	/// <summary>
	/// Whether every rule method counts its entries, for a test that asks how often a rule was
	/// entered rather than how long a reading took.
	/// </summary>
	/// <remarks>
	/// Set only where the compilation defines <c>DOTGRAM_COUNTS</c> (<c>GramGenerator</c>), and
	/// written inside an <c>#if</c> of that symbol all the same. A field a rule is bytes in every
	/// parser, where the counters every parser carries are a handful a machine, so a parser built
	/// without the symbol is written exactly as it was.
	/// </remarks>
	internal bool CountsRules => _settings.CountsRules;

	/// <summary>
	/// Whether a reader of this machine writes where a way's reading stood beside the way
	/// (<c>Ways_DotGram.Places</c>), so that the support keeps the room for it.
	/// </summary>
	/// <remarks>
	/// Set as the readers are written, which is before the support is: a grammar that has no
	/// run or repetition a replay can step over writes none of it.
	/// </remarks>
	internal bool KeepsPlaces;

	/// <summary>
	/// Whether a reader of this machine steps over turns that open ways of their own or build, so
	/// that the support keeps what a replay writes each such turn down with
	/// (<c>Ways_DotGram.Chain</c>).
	/// </summary>
	internal bool ChainsTurns;

	/// <summary>
	/// Whether a reader of this machine steps over turns that may move the ceiling of a rule read at
	/// a strength, so that the support keeps the ceiling each such turn began under
	/// (<c>Ways_DotGram.Ceilings</c>).
	/// </summary>
	internal bool KeepsCeilings;

	/// <summary>
	/// Whether a reader of this machine steps over the turns of a repetition that keeps no way per
	/// turn, so that the support keeps what stamps such a repetition and writes its turns down
	/// (<c>Ways_DotGram.Stamps</c>).
	/// </summary>
	internal bool StepsTurns;

	/// <summary>
	/// How many repetitions the readers of this machine stamp, counted as they are written: the
	/// number the next one is given, by which it finds its notes among those of other repetitions
	/// stamped at the same place on the tape (<c>Ways_DotGram.Stamped</c>).
	/// </summary>
	internal int Stamped;

	/// <summary>
	/// Whether a replay that builds nothing may step over a finished turn of <paramref name="owner"/>
	/// that leaves a value behind, whatever else it does: a guard it asks, a look, a mark it stands
	/// under.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Only on the carrier that builds as it reads, and only while its count of readings that
	/// build nothing is above zero (<c>unbuilt</c>), which the reader asks where it stands: there no
	/// construction runs, so what a turn stepped over would have built is read by nothing, and what
	/// it recognized is on the tape. A guard, a <c>switch</c> and a recognizer of the host answer
	/// from their arguments and the text alone (§7.2), so one asked again in a turn that stands
	/// would answer as it did; a mark is put back where its operand ends (§7.8). The replay that
	/// builds calls every turn, as it always did.
	/// </para>
	/// <para>
	/// Not where something reads, while the rule is read, what the turn leaves: a call whose value
	/// is built whatever the count says, for a guard that asks it
	/// (<see cref="ImmediateCarrier.BuildsAsked"/>), or a guard that names a member the turn
	/// captures. The text of a mark is not asked, as it names no capture
	/// (<see cref="GrammarNormalizer.MarkNamesCapture"/>). Not in a grammar with a <c>context</c>,
	/// which a hook may read and write as the text never is, nor in one that recovers, which the
	/// count is not kept for. Nor where the reader holds what a construction throws and some call is
	/// built for a guard: the exceptions held are counted turn by turn, and a turn stepped over would
	/// not have been counted.
	/// </para>
	/// <para>
	/// The carrier that defers has no such reading. What a turn recorded stands in a log and a stack
	/// that end where the reader is, and a replay writes over both past that end before it reaches
	/// the repetition: a look, and a turn that fails as it did the first time, record and take back
	/// exactly as far as they read. So the records of a turn stepped over are not there to go back
	/// to, as its ways are, and its turns that record are called again.
	/// </para>
	/// </remarks>
	internal bool StepsUnbuilt(RuleSymbol owner, Node turn)
	{
		if (Carrier is not ImmediateCarrier carrier || !carrier.Unbuilding || !Demands.ReadUnbuilt(owner))
			return false;

		if (_graph.Context is not null || _graph.Recoveries.Count > 0 || carrier.Holds && carrier.Asks)
			return false;

		var captured = new HashSet<int>();

		foreach (var node in NodeWalk.Descendants(turn))
		{
			if (node is Node.Call call && carrier.BuildsAsked(call))
				return false;

			if (node is Node.Capture && _captureSlots.TryGetValue(node, out var slot))
				captured.Add(slot - _captureOffsets[owner]);
		}

		var named = _graph.Results[owner].Where(member => member.Slots.Any(captured.Contains)).ToList();

		foreach (var node in NodeWalk.Descendants(_graph.Bodies[owner]))
			if (node is Node.Guard guard && named.Exists(member => CSharpEmitter.Uses(_graph, guard.Text, member.Name)))
				return false;

		return true;
	}

	/// <summary>
	/// Whether a replay calls again every turn of a repetition it could step over, as it did before
	/// it stepped over them (<c>EmitTurns</c>): the turns that open ways of their own, the steps of
	/// a rule read at strengths, the turns that build, and the turns of a repetition that keeps no
	/// way per turn. Set only by the tests that hold the step to the calls it replaces, which
	/// compile the same grammar both ways.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> CallsOpeningTurnsAgain = new();

	/// <summary>
	/// Whether the grammar says a construction of its may throw on a reading the parse gives up
	/// (<c>[Gram(ConstructionsMayThrow = true)]</c>): what an immediate reader holds such an
	/// exception for (<see cref="ImmediateCarrier.Holds"/>).
	/// </summary>
	/// <remarks>
	/// Unset, an immediate machine is written exactly as it was before it could hold one: the
	/// hold is paid for on every construction, and a grammar none of whose constructions throws
	/// should not pay it.
	/// </remarks>
	internal bool ConstructionsMayThrow => _settings.ConstructionsMayThrow;

	/// <summary>
	/// What the file's trace build numbers its events by, where it is one: then every rule's method
	/// reports its entry and each of its returns, a remembered failure, a guard asked, an element
	/// stepped over and a hand-off to another stack, and the frames of the forwarding rules the
	/// graph collapsed (GramCompilerOptions.Trace). Null writes none of it.
	/// </summary>
	internal TraceTables? Tracing => _settings.Tracing;

	/// <summary>
	/// The number a trace build's events of <paramref name="rule"/> carry where a reader reports them:
	/// the file's (<see cref="TraceTables.RuleOf"/>), held in the ledger as the readers are settled and
	/// read from it once they print.
	/// </summary>
	int TraceOf(RuleSymbol rule)
	{
		if (_ledgerUse == LedgerUse.Printing)
			return Ledger.TraceOf(rule);

		var number = Tracing!.RuleOf(rule);

		return _ledgerUse == LedgerUse.Filling ? Ledger.RecordTrace(rule, number) : number;
	}

	/// <summary>The number a trace build's events of <paramref name="guard"/> carry, as <see cref="TraceOf(RuleSymbol)"/> a rule's.</summary>
	int TraceOf(Node.Guard guard)
	{
		if (_ledgerUse == LedgerUse.Printing)
			return Ledger.TraceOf(guard);

		var number = Tracing!.GuardOf(guard);

		return _ledgerUse == LedgerUse.Filling ? Ledger.RecordTrace(guard, number) : number;
	}

	/// <summary>
	/// The counter of entries to a rule's method (<see cref="CountsRules"/>): a settled copy's are
	/// counted as the rule's it was made from (<see cref="RecognitionGraph.Counted"/>).
	/// </summary>
	string EnteredOf(RuleSymbol rule)
	{
		return CSharpEmitter.Inner("CountEntered", CSharpEmitter.IdentifierOf(_graph.Counted(rule)));
	}

	/// <summary>The publications the readers were settled for (<see cref="Settle"/>), or null before they were.</summary>
	IReadOnlyList<Publication>? _settledFor;

	/// <summary>
	/// What the readers need to know before any of them is written, found once: the rules they
	/// reach, the back edges, what the guards need, the arms, which rules open a way back — and
	/// from those, what the carrier's gates say (<see cref="AskGates"/>) and which rules remember
	/// where they failed (<see cref="ChooseMemo"/>).
	/// </summary>
	/// <remarks>
	/// Apart from <see cref="RenderReader"/>, which asks it first. Asked again for the same
	/// publications, it does nothing; asked for others, it refuses, since what it found would be
	/// another machine's.
	/// </remarks>
	internal void Settle(IReadOnlyList<Publication> publications)
	{
		if (_settledFor is not null)
		{
			if (!_settledFor.SequenceEqual(publications))
				throw new InvalidOperationException("The readers were settled for other publications.");

			return;
		}

		_settledFor = publications;

		var rules = DirectRules(publications);

		BackEdges(publications);
		DirectGuardNeeds(rules);
		DirectArms(rules);

		_directRules = rules;

		// Observe which rules open a way without retaining provisional source. Keep the
		// traversal: it also creates helpers and gathers state needed before carrier selection.
		var opens = new HashSet<RuleSymbol>();

		// And which of them may leave one a retry can still move (Leaves).
		var live = new HashSet<RuleSymbol>();

		// The flagged alternatives the readers count around (Machine.Memo.cs), known before they are rendered.
		ChoosePending(rules);

		var cancellation = Ambient.Current.Cancellation;

		foreach (var rule in rules)
		{
			cancellation.ThrowIfCancellationRequested();

			_seam       = FollowSets.SeamOf(rule, _graph);
			_readerPart = 0;

			var reader = new ReaderWriter(this, rule, analyzing: true);
			reader.Render(_graph.Bodies[rule], FollowOf(rule));

			if (reader.ObservedOpen)
				opens.Add(rule);

			if (reader.ObservedLive)
				live.Add(rule);
		}

		SettlePending();

		if (Reporting)
			OpenedHere = [.. opens];

		// Opens adds the callers to the set it is handed; the gates want those that opened one
		// themselves as well.
		var own = new HashSet<RuleSymbol>(opens);

		_opens  = Opens(rules, opens);
		_leaves = Leaves(rules, live);

		// And the gates are asked now, knowing which rules open a way: what they say decides no
		// carrier, and is said of the grammar (GateReasons).
		AskGates(rules, _opens, own);

		// Which rules remember where they failed, knowing which of them give back (Machine.Memo.cs).
		ChooseMemo(rules);

		// And where their units fail, where the machine was asked to (Machine.MemoUnits.cs).
		ChooseUnits(rules);

		// The places, knowing which rules open a way and which are remembered (Machine.Doom.cs).
		_doomPlaces = DoomPlacesOf(_opens);

		// The first pass asked the carrier about its calls, and the carrier asked demand — before the
		// rules that give back were known, so without them (GivingBack). Forgotten here, on both
		// sides, so that the readers are written against the report that has them.
		_demands = null;
		(Carrier as ImmediateCarrier)?.Resettled();
	}

	/// <summary>
	/// <see cref="Settle"/>, asked by the planning stage before anything of the file is printed: the
	/// same pass over the rules, with the sets of items it names left unnumbered until the machine is
	/// printed (<see cref="NumberPendingSets"/>).
	/// </summary>
	/// <remarks>
	/// The machines of a file share one numbering of the sets, given in the order the sets are first
	/// asked for, and the pass over the rules asks for a reader's. Printed one machine after another,
	/// a reader asked for its sets where it was printed: after every machine before it. Settled ahead,
	/// it would number them before any of those, and every number after would move. So they are held
	/// until then under numbers no set has, and nothing the pass leaves behind keeps one.
	/// </remarks>
	internal void SettleAhead(IReadOnlyList<Publication> publications)
	{
		var used = _expectedUsed;

		// What the readers print that is C# alone is held from here on (Ledger), and read once they print.
		if (_ledgerUse == LedgerUse.None)
		{
			_ledgerUse         = LedgerUse.Filling;
			Ledger.Tag         = (Tag.Variant, Tag.Id);
			Ledger.ValueTables = _valueTypes;
		}

		_pendingSets    = [];
		_pendingByItems = new(StringComparer.Ordinal);
		_pendingUsed    = [];
		_expectedUsed   = _pendingUsed;

		try
		{
			Settle(publications);
		}
		finally
		{
			_expectedUsed = used;
		}
	}

	/// <summary>
	/// The rules the readers of these publications read where they are called (<see cref="MachinePlan.ReadInPlace"/>):
	/// a call of one is read by what its body is — one character of a run, a test of it — as the
	/// analyses of the machine read it (<see cref="MeantInPlace"/>).
	/// </summary>
	internal IReadOnlyCollection<RuleSymbol> ReadInPlace(IReadOnlyList<Publication> publications)
	{
		var rules = _directRules ?? DirectRules(publications);

		return new HashSet<RuleSymbol>(rules.Where(MeantInPlace));
	}

	/// <summary>The sets the pass over the rules asked for ahead of printing, in the order it asked; null where nothing is held.</summary>
	List<(IReadOnlyList<string> Display, string Pending)>? _pendingSets;

	/// <summary>The held sets by their items (<see cref="_pendingSets"/>).</summary>
	Dictionary<string, string>? _pendingByItems;

	/// <summary>The calls the pass over the rules marked as written, held with the sets.</summary>
	HashSet<string>? _pendingUsed;

	/// <summary>Where the numbers of held sets begin: above any number a class of sets reaches.</summary>
	const int PendingNumbers = 1 << 30;

	/// <summary>
	/// The sets held since the readers were settled ahead, numbered now, in the order the pass asked for
	/// them, as they would have been had it been asked here.
	/// </summary>
	void NumberPendingSets()
	{
		if (_pendingSets is not { } pending)
			return;

		var used = _pendingUsed!;

		_pendingSets    = null;
		_pendingByItems = null;
		_pendingUsed    = null;

		var numbered = new Dictionary<string, string>(StringComparer.Ordinal);

		foreach (var (display, call) in pending)
			numbered[call] = DeclareExpected(display);

		foreach (var call in used)
			_expectedUsed.Add(numbered.TryGetValue(call, out var real) ? real : call);
	}

	/// <summary>Every rule of a reading, each as a method, with the entries above them.</summary>
	public string RenderReader(IReadOnlyList<Publication> publications)
	{
		Printing();

		Settle(publications);
		NumberPendingSets();

		// Settled ahead and numbered: from here what the ledger holds is what is printed.
		if (_ledgerUse == LedgerUse.Filling)
			_ledgerUse = LedgerUse.Printing;

		if (_opens is not { } opens)
			throw new InvalidOperationException("The readers were not settled.");

		// What the loops decide is noted as they are written, and written once: a rendering asked
		// for again says it again from the start.
		RetryLoops.Clear();

		if (Carrier is ImmediateCarrier recutting)
			recutting.Recuts = false;

		var file  = new Writer(0);
		var rules = _directRules;
		var seen  = new HashSet<RuleSymbol>();

		// Render again with the selected carrier and known open rules. Append each rule
		// and its parts immediately so completed method strings need not all stay alive.
		var entries = new Writer(0);
		var entryPoints = new List<(RuleSymbol Rule, bool Ends)>();
		var cancellation = Ambient.Current.Cancellation;

		using (file.Indent())
		{
			foreach (var rule in rules)
			{
				cancellation.ThrowIfCancellationRequested();

				_seam       = FollowSets.SeamOf(rule, _graph);
				_readerPart = 0;

				var reader = new ReaderWriter(this, rule);
				var tape   = opens.Contains(rule);

				// A rule that may be entered again where it stands is entered through its check, and read by a
				// method of its own under it (Machine.Reentry.cs); a rule with a way back has its check there.
				var checks = !tape && Reentrant.ContainsKey(rule);

				if (checks)
					RenderReentryCheck(file, rule, ReaderOf(rule), DirectStrength(rule), Deepens(rule));

				var inner  = tape ? CSharpEmitter.Inner("ReadBody", CSharpEmitter.IdentifierOf(rule)) :
					checks ? CSharpEmitter.Inner("Reentering", CSharpEmitter.IdentifierOf(rule)) : ReaderOf(rule);

				if (tape)
					RenderWayBack(
						file, rule, DirectStrength(rule), seal: OverKinds || _graph.SealedClimbs.Contains(rule),
						deepens: Deepens(rule) ? rule : null);

				file.Line(
					tape
						? $"/// <summary>What <c>{rule.Name}</c> is, one reading of it at a time.</summary>"
						: $"/// <summary><c>{rule.Name}</c>, read by a method of its own.</summary>");

				// A rule that is a token or a choice of tokens is what a hand-written parser
				// writes as a test where it stands; asked for as a call, it costs the call. The
				// JIT inlines a method this small on its own only while the refusals inside it
				// keep it under its budget, and a choice of six tokens with six of them does not.
				//
				// A body is asked for from one place and one only — the way back into it, written
				// just above — so the same thing is said of every one of them, whatever its size.
				// Nothing is written twice by it: a method the runtime never calls is a method it
				// never compiles, so what the reader has is one method a rule where it had two,
				// which is the shape a person writing the parser would have written to begin with.
				// Worth a quarter of a character parse over the notation grammar, and it is halved
				// calls rather than anything cleverer: `Name` reaches `Identifier` reaches a class,
				// with a seam between each, and every one of those was two calls where it needed
				// one.
				if (tape || checks || Trivial(rule))
					file.Line(
						"[global::System.Runtime.CompilerServices.MethodImpl(" +
						"global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");

				// The element of a repetition marked `recover` the reader reads is read once a turn
				// from the loop, and the turn is all the loop does: left to itself the JIT folds the
				// element's whole chain into the loop and the loop into the entry (FIX's text form:
				// the hot chain from 13.4 to 20.9 KB, +4..+9% a field), where a method of its own was
				// the boundary a way back used to draw. A person writing the parser would call it.
				else if (_recoveryReads.Values.Any(read => ReferenceEquals(read.Plan.Element, rule)))
					file.Line(
						"[global::System.Runtime.CompilerServices.MethodImpl(" +
						"global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");

				// A remembered rule's body is written whole first: every failure in it is sent through
				// the one place that remembers it, and one that never fails has nothing to remember.
				// A trace build's body sends them there itself, leaving the rule as it goes.
				var slot = !tape && _memo.TryGetValue(rule, out var bit) ? bit : -1;

				reader.Memoised = slot >= 0 && Tracing is not null;

				// A rule that is a unit of the memo and no entry of the recursion is written whole first as well (Machine.MemoUnits.cs).
				var unit = slot < 0 && !tape && !checks ? UnitOf(rule) : null;
				var body = slot >= 0 || unit is not null ? reader.Render(_graph.Bodies[rule], FollowOf(rule)) : null;

				if (body is not null && !body.Contains(Tracing is null ? "return -1;" : "goto Failed;", StringComparison.Ordinal))
					slot = -1;

				using (file.Block($"public int {inner}(int pos{DirectStrength(rule)})"))
				{
					if (slot >= 0)
						MemoAsked(file, rule, slot, body!);

					// The rule the way back into itself goes through, so the probe stands here and
					// not at the call: one line a rule instead of one at every place that calls it.
					if (!tape && !checks && Deepens(rule))
						Probe(file, rule);

					if (slot >= 0)
						KeptBegun(file, rule, body!);

					// After the probe: a reading carried onto a stack of its own enters the rule
					// again there, and that is the one entry.
					if (CountsRules)
					{
						file.Line("#if DOTGRAM_COUNTS");
						file.Line($"{EnteredOf(rule)}++;");
						CountLimit(file);
						file.Line("#endif");
						file.Line();
					}

					// Entered once it is read, here: a rule remembered as failing is not, and one
					// carried onto another stack is entered there.
					if (Tracing is not null)
					{
						file.Line($"failure.Trace?.Enter({TraceOf(rule)}, pos);");
						file.Line();
					}

					if (body is null)
						reader.Render(file, _graph.Bodies[rule], FollowOf(rule));
					else if (unit is not null ? !UnitRule(file, unit, body) : slot < 0 || !MemoBody(file, rule, slot, body))
						file.Write(body);
				}

				file.Line();

				foreach (var (name, taken, part) in reader.Parts)
				{
					// A part only a failure reaches is kept out of the method that calls it, so
					// that the hot one stays small (EmitRecovering).
					if (reader.Cold.Contains(name))
					{
						file.Line($"/// <summary>What <c>{rule.Name}</c> does with an element it could not read: steps over it to the next synchronization.</summary>");
						file.Line("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
					}
					else
					{
						file.Line($"/// <summary>One alternative of <c>{rule.Name}</c>, read where it stood.</summary>");

						// A token or a few, called from one place: compiled there (ReaderWriter.Small).
						if (reader.Small.Contains(name))
							file.Line("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
					}

					using (file.Block($"public int {name}(int pos{taken})"))
					{
						file.Write(part);
					}

					file.Line();
				}
			}

			// A rule two directives publish is entered once, and from a position where either asks.
			var positional = new HashSet<RuleSymbol>(publications
				.Where(static one => one.Kind == PublishKind.Parse && one.Positional)
				.Select(static one => one.Rule));

			foreach (var publication in publications)
			{
				if (!seen.Add(publication.Rule))
					continue;

				// A yield's step is read from where the driver stands and ends where the element
				// does: the positional entry, and not one that asks for the end.
				var ends = publication.Kind != PublishKind.Yield;

				// A machine that reads only from a position leaves the whole reading to the flat one.
				if (!_settings.PositionalOnly)
				{
					entryPoints.Add((publication.Rule, ends));
					RenderReaderEntryBody(file, publication.Rule, ends);
				}

				// And the entry that begins where it is told and demands no end, which is what a
				// positional overload calls, written where the directive asked for one (§6.3).
				// Only for a whole parse: `find` already reads from a position, and asking for both
				// would write one method twice. A grammar that names `eos` publishes no positional
				// overload (SegmentEmitter), so none calls it.
				if (publication.Kind == PublishKind.Parse && positional.Contains(publication.Rule) &&
					!_graph.Segmented)
				{
					entryPoints.Add((publication.Rule, false));
					RenderReaderEntryBody(file, publication.Rule, ends: false);
				}
			}

			// Include entry trivia under both whole-input and positional continuations.
			// A body or wrapper can use replay state even without opening a new way.
			_readerWays = Carrier is not ImmediateCarrier || Memoises ||
				file.ToString().Contains("ways.", StringComparison.Ordinal);
		}

		// What is printed after the readers' methods and their entries' readings — the entries, the struct,
		// the builder, the walk that builds the values once the parse is done — is printed only, as an entry's
		// reading is: it holds what it decides as it is printed.
		if (_ledgerUse == LedgerUse.Printing)
			_ledgerUse = LedgerUse.Filling;

		foreach (var (rule, ends) in entryPoints)
			RenderReaderEntry(entries, rule, ends);

		RenderReaderStruct(file);
		file.Write(entries.ToString());

		if (rules.Any(Valued))
		{
			if (UsesLocating)
			{
				PerCallBuilder = Carrier.RenderBuilder(rules);
			}
			else
			{
				file.Write(Carrier.RenderBuilder(rules));
				file.Line();
			}
		}

		return file.ToString();
	}

	/// <summary>
	/// The way back into a rule: the tape, as a loop.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Over characters a rule's answer does not stand. A repetition that swallowed a
	/// character something after it needed has to hand it back, and an alternative that
	/// matched has to give way to the next when what follows cannot be read — which is
	/// asking a rule that has already answered for its next answer.
	/// </para>
	/// <para>
	/// The rendering this replaces wrote that as a label at the top of the rule and a jump
	/// to it from the bottom. Here the rule is two methods: what it is, and the way back
	/// into it. The body is called until it answers or until the tape has nothing left to
	/// move on, and the tape is what makes a second call different from the first — every
	/// decision the body took is recorded on it, and a replay reads them back rather than
	/// taking them again (<c>Support.cs</c>, <c>Ways.Retry</c>).
	/// </para>
	/// <para>
	/// One segment for the rule and not one per construct, which the rendering beside this
	/// one has. <c>Retry</c> takes the latest way with an alternative left wherever it
	/// stands, so a segment per rule reaches every way opened inside it; what the finer
	/// segments buy is running less of the rule again, and that is a measurement to make
	/// rather than a thing to assume.
	/// </para>
	/// </remarks>
	void RenderWayBack(
		Writer file, RuleSymbol rule, string strength, bool seal = false, RuleSymbol? deepens = null)
	{
		RenderWayBack(
			file, rule, ReaderOf(rule), CSharpEmitter.Inner("ReadBody", CSharpEmitter.IdentifierOf(rule)),
			$"/// <summary><c>{rule.Name}</c>, and the way back into it.</summary>", strength, seal, deepens);
	}

	/// <summary>Whether a way back into this rule can reach it again, and so deepen the stack.</summary>
	bool Deepens(RuleSymbol rule)
	{
		foreach (var (_, called) in _backEdges)
			if (ReferenceEquals(called, rule))
				return true;

		return false;
	}

	/// <summary>
	/// The stack, probed at every entry to a rule that can reach itself by comparing where the
	/// entry stands with a floor, the runtime asked only once an entry is below it; where the
	/// address of a local cannot be had without <c>unsafe</c>, the runtime asked once in every
	/// <see cref="Interval"/> entries instead.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A grammar that recurses on input the author did not write can be handed a thousand
	/// brackets, so the probe has to be here. The runtime's answer,
	/// <c>TryEnsureSufficientExecutionStack</c>, is a call of about a hundred and twenty
	/// instructions, and asked at every entry it would be most of what a thin rule costs; so it
	/// is asked as seldom as the arithmetic below allows.
	/// </para>
	/// <para>
	/// <b>On .NET 5 and later the probe is an address.</b> <c>Unsafe.ByteOffset</c> from a null
	/// reference to a local is where the frame stands, with no <c>unsafe</c> in the consumer's
	/// project. A reading begins with its floor at the top of the address space, so its first
	/// entry asks the runtime; a yes there sets the floor <see cref="Stride"/> below that entry,
	/// and every entry above the floor goes on without asking. One below it asks again, and a yes
	/// moves the floor down another stride; a no hands the reading off
	/// (<see cref="RenderDeepening"/>). So the runtime is asked once for every stride the reading
	/// goes down, and an entry above the floor costs a compare.
	/// </para>
	/// <para>
	/// The floor stands on nothing but the runtime's own answers, so a thread with a small stack —
	/// a thread-pool thread, a host that makes 256 KiB ones — is probed exactly as a large one is:
	/// the first no comes where it always came, give or take a stride. The stack grows down under
	/// CoreCLR and NativeAOT on every processor they run on, and the address is compared as an
	/// unsigned number, which a 32-bit address sign-extended to 64 bits still orders. Mono's
	/// interpreter (WebAssembly, the iOS fallback) keeps interpreted locals on a frame stack of
	/// its own that grows up, and its runtime measures the native stack, which interpreted
	/// recursion does not grow; neither probe sees that recursion there.
	/// </para>
	/// <para>
	/// <b>Below .NET 5 — netstandard2.0 and 2.1, .NET Framework, .NET Core 3 — the probe is a
	/// count:</b> <c>(probes++ &amp; 3) == 0</c>, the runtime asked once in four entries. How often
	/// is arithmetic, and it has been got wrong twice. It was 64, on the reasoning that "the
	/// runtime reserves far more than sixty-four frames of a reader", which was never measured and
	/// is false: the whole slow suite died of it on every run and was reported as a pass. It was
	/// then going to be 16, which is 86 KiB of levels against a 114.4 KiB budget of which the
	/// hand-off needs 27.8, and crashes deterministically (D141, 2026-09-24).
	/// </para>
	/// <para>
	/// <b>The condition has four terms, and the first three were each wrong once:</b>
	/// </para>
	/// <code>
	///     what is read past the runtime's no  +  the hand-off's own stack  &lt;=  the budget
	/// </code>
	/// <list type="bullet">
	/// <item><description>
	/// <b>The budget is 114.4 KiB</b> for a reader, measured by spending it and bisecting on
	/// survival. It is not the 128 KiB <c>TryEnsureSufficientExecutionStack</c> asks for, which
	/// counts the operating system's 12 KiB guard page, and not the 88 to 92 KiB of reserve
	/// below the pointer, which leaves out committed pages that are still free. <b>Nor is it a
	/// constant of the runtime: it depends on how the stack is spent.</b> The same room taken in
	/// one <c>stackalloc</c> instead of in recursion is 97.4 KiB, because Windows commits ahead
	/// of a growing stack and moves the guard as it goes. A reader recurses, so 114.4 is the
	/// figure that applies — and it may not be carried to anything that does not.
	/// </description></item>
	/// <item><description>
	/// <b>The worst level we have measured is 5.40 KiB</b>, SQL:2023 in a DEBUG build at tier-0.
	/// <b>Taken before bafdcf00</b>, which made the towers' four value types classes and took a
	/// quarter off the level: Release is 3.36 KiB now rather than 4.50, and Debug 4.15 rather
	/// than 5.40. The arithmetic below is left on the older, wider figures, so it reserves
	/// against a level the parser no longer has and the real margin is better than it says.
	/// <b>Do not re-derive from 5.40 or 4.50</b>: if this is ever re-taken, take it afresh.
	/// Release is 4.50 and tier-1 is 2.38; neither is the number to use, because a consumer
	/// debugs their application and a first call runs at tier-0.
	/// </description></item>
	/// <item><description>
	/// <b>The hand-off costs 27.8 KiB on the first call in a process</b> and 5.1 KiB on every
	/// call after, measured on the emitted <c>Deepen</c> by ballast at its entry, bisected on
	/// survival, at three ballast widths so the burner's own overhead is solved for rather than
	/// assumed. A bare <c>new Thread</c> with Start and Join is only 2.7 KiB, so nearly all of
	/// the cold figure is compiling the hand-off path, on the leaving thread at its deepest
	/// point. <b>The cold one is the one a budget carries</b>: a process's first deep input is
	/// exactly when it is paid.
	/// </description></item>
	/// </list>
	/// <para>
	/// <b>Counted,</b> what is read past the no is the interval's levels: four levels is 21.6 KiB,
	/// so 21.6 + 27.8 = <b>49.4 against 114.4, a margin of 2.3x</b>. Sixteen levels is 86.4 + 27.8
	/// = 114.2, which is the budget to within a rounding — and 16 does die, deterministically,
	/// which is the arithmetic and the crash agreeing. <b>By address,</b> it is a stride and the
	/// level that steps over the floor: 8 + 5.4 + 27.8 = <b>41.2</b>; and once a hand-off has come
	/// back, the <see cref="Slack"/> and a second level as well: 8 + 32 + 10.8 + 27.8 =
	/// <b>78.6</b>. A 32-bit process, whose runtime refuses at 64 KiB rather than 128, halves both
	/// the stride and the slack. <b>Those halves are scaled, not measured:</b> the budget, the
	/// level and the hand-off are 64-bit Windows figures, and none has been taken on win-x86 or a
	/// 32-bit ARM, where the margin left is thinner than the one quoted here.
	/// </para>
	/// <para>
	/// <b>This covers the grammars we have measured and not every grammar, and that is a cost
	/// chosen here rather than a fact about the world.</b> Bytes-a-level is a property of the
	/// code the JIT makes from what this emitter writes: it varies five-fold between our own two
	/// SQL dialects and two to three times between the tiers of one of them, and nothing here can
	/// compute it for a grammar nobody has run. What says so before a consumer finds out is
	/// <c>StackFrameBudgetTests</c>, which measures the level of each of our grammars and holds
	/// it to this same arithmetic. If that test fails, these numbers are what has to move.
	/// </para>
	/// <para>
	/// The counter is carried onto the new stack, so the phase travels with the reading rather
	/// than restarting. That is why survival is not a function of depth — at 16, depth 200 on a
	/// 512 KiB stack died while 150 and 300 lived — and why <c>StackDepthTests</c> sweeps depths
	/// instead of choosing one. The floor is not carried: it is an address on one stack, and
	/// the reading on the new one begins by asking.
	/// </para>
	/// <para>
	/// <b>Neither is carried back.</b> The reading that handed over is still on the stack that ran
	/// low, and what it reads next may be the recursion itself. T-SQL's <c>CASE … ELSE CASE …</c>
	/// enters a probing rule four times a level, so a probe once in four entries fell on the same
	/// entries every level: on the condition and the <c>THEN</c>, which were carried off and came
	/// back, never on the <c>ELSE</c> that holds the next level, which went on down the low stack
	/// unprobed until it overflowed. So a count comes back at zero, and the next entry on that
	/// stack probes; below the margin every entry probes, and above it the interval resumes. An
	/// address probes every entry anyway; what a hand-off leaves behind it is the floor
	/// (<see cref="Slack"/>).
	/// </para>
	/// </remarks>
	/// <summary>Entries between two probes of the stack by count. A power of two: the test is a mask.</summary>
	internal const int Interval = 4;

	/// <summary>
	/// How far below an entry the runtime said yes at the floor is set, in KiB of a 64-bit stack:
	/// the entries above it go on without asking. Half of it on a 32-bit one.
	/// </summary>
	/// <remarks>
	/// Smaller asks the runtime more often; larger is more read past the runtime's no before a
	/// hand-off (<see cref="Interval"/>). Eight is a call every 8 KiB of descent — tens of levels of
	/// a JSON value, more of a thin rule — and less than the four levels the count reads past.
	/// </remarks>
	internal const int Stride = 8;

	/// <summary>
	/// How far below the entry that handed a reading off, in KiB of a 64-bit stack, the reading may
	/// go on that stack once it is back without handing off again. Half of it on a 32-bit one.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A hand-off that comes back finds the stack as low as it was, and with the floor left where it
	/// was, the next entry at that depth would hand off as well. A list of a hundred thousand values
	/// whose items begin at that depth was a hundred thousand hand-offs, every item a thread woken
	/// and waited for: two to five seconds where one level up or down took five milliseconds. So
	/// the first hand-off of a reading from a stack sets the floor this far below itself, and the
	/// rest of that list, and of anything else read at that depth, is read where it stands.
	/// </para>
	/// <para>
	/// <b>That is what it buys, and no more.</b> The floor it sets is a margin of its own: a list
	/// whose items stand just below it — about a slack's worth of levels further down — is still
	/// handed off once an item, as the first margin was before. The slack moves that depth down
	/// and does not remove it, and no floor can: an entry below the last floor the budget allows
	/// has to be read on another stack, the repetition that calls it stays on this one, and so
	/// does its next item. What would close it is moving the repetition rather than the item.
	/// </para>
	/// <para>
	/// <b>Only the first, and only after a yes:</b> the floor is then within a stride and a level of
	/// where the runtime refuses, and the slack below it is inside the budget. A later hand-off from
	/// the same stack leaves the floor where the first put it, or the floor would walk down a slack
	/// at a time. A reading whose very first entry was refused — one begun with the stack already
	/// low — has no such bound, and asks at every entry until it is done.
	/// </para>
	/// </remarks>
	internal const int Slack = 32;

	/// <remarks>
	/// One call, to a helper that is inlined, rather than the two probes under <c>#if</c> where they are
	/// made: a method with a conditional directive in its body is one the IDE's analysis of unused values
	/// leaves alone, since what is unused under one symbol may be used under another, and the rule's own
	/// method is where that analysis reads the generated code.
	/// </remarks>
	void Probe(Writer file, RuleSymbol rule)
	{
		var power = _graph.Climbing.ContainsKey(rule) ? ", power" : ", 0";

		file.Line("if (StackLow_DotGram())");
		file.Then($"return Deepen_DotGram(pos, {DeepOf(rule)}{power});");
		file.Line();

		// After the probe, so that an entry carried onto another stack is counted once, there (Machine.MemoUnits.cs).
		UnitWorked(file);
	}

	/// <summary>
	/// Whether this reader counts how deep the reading stands, for <c>ParserLimits.MaxDepth</c>: where the
	/// author asked for it, and only in a reader with a rule that can reach itself.
	/// </summary>
	/// <remarks>
	/// <para>
	/// One level is one call that goes back into a rule the reading is still inside — a call along a back
	/// edge (<see cref="_backEdges"/>), still open. Every cycle of the calls has one, so a nest of any shape
	/// is counted, each time round a cycle at least once and, in the cycles grammars are written with, once: a
	/// bracket of JSON, a parenthesis of an expression however many rules of a precedence ladder it passes on
	/// its way back in, a prefix operator, an element of a right-recursive chain. A repetition is no level, and
	/// neither is left recursion, which the reader reads as a loop; the call that begins a reading is none
	/// either.
	/// </para>
	/// <para>
	/// The count is what is left, set from the parse's limits once and carried onto every stack the reading is
	/// handed to — the hand-off is made inside the call, after its level was taken — so that a limit set while
	/// the parse runs changes nothing in it. A call with nothing left throws before it is made; one that
	/// answers gives its level back. Nothing gives it back where an exception leaves the call: nothing inside a
	/// reading catches what leaves a rule and reads on, so the reader goes with it (<see cref="Entering"/>
	/// rests on the same).
	/// </para>
	/// </remarks>
	internal bool CountsDepth => _settings.Depth && Probes;

	/// <summary>Whether a call of <paramref name="called"/> from <paramref name="owner"/> is a level (<see cref="CountsDepth"/>).</summary>
	bool CountsLevel(RuleSymbol owner, RuleSymbol called)
	{
		return CountsDepth && _backEdges.Contains((owner, called));
	}

	/// <summary>Which of the rules that probe the stack this one is, for the switch that resumes it.</summary>
	int DeepOf(RuleSymbol rule)
	{
		if (!_deep.TryGetValue(rule, out var which))
			_deep[rule] = which = _deep.Count;

		return which;
	}

	readonly Dictionary<RuleSymbol, int> _deep = [];

	bool? _probes;

	/// <param name="seal">
	/// Whether the ways the body opened are sealed once it has answered: a rule marked
	/// <c>?</c> over kinds gives back inside itself, and once it has answered the answer
	/// stands. Sealed rather than dropped, so that a replay reads the same decisions.
	/// </param>
	/// <param name="owner">The rule whose reading the loop asks again: the rule itself, or the one an entry reads.</param>
	/// <param name="entry">Whether the loop is an entry's, around its reading of the rule, rather than the rule's own.</param>
	void RenderWayBack(
		Writer file, RuleSymbol owner, string name, string body, string summary, string strength, bool seal = false,
		RuleSymbol? deepens = null, bool entry = false)
	{
		var defers = Deferral(owner, entry ? RetrySite.Entry : RetrySite.Rule, noting: true).Defers && Tracing is null;

		// A rule that may be entered again where it stands is checked here, after the probe, and its record put
		// back wherever the loop answers (Machine.Reentry.cs).
		IReadOnlyList<string> leaving = entry ? [] : Leaving(owner);

		file.Line(summary);

		using (file.Block($"public int {name}(int pos{strength})"))
		{
			if (deepens is not null)
				Probe(file, deepens);

			if (leaving.Count > 0)
				Entering(file, owner);

			file.Line("var s  = ways.Cursor;");
			if (defers)
				file.Line(DeclareDeferral(""));
			foreach (var line in Carrier.MarkRecords("lm"))
				file.Line(line);
			foreach (var line in Carrier.MarkGathered(null, "rb"))
				file.Line(line);
			file.Line();

			var restore = new List<string>(Carrier.UnwindRecords("lm"));

			restore.AddRange(Carrier.UnwindGathered(null, "rb"));

			using (file.Block("while (true)"))
			{
				file.Line(
					$"var q = {body}(pos{(strength.Length > 0 ? ", power" : "")});");
				file.Line();
				if (defers)
				{
					Stood(file, "q", "", restore, seal ? ["ways.Seal(s);", "", .. leaving, "return q;"] : [.. leaving, "return q;"]);
				}
				else if (seal)
				{
					using (file.Block("if (q >= 0)"))
					{
						file.Line("ways.Seal(s);");
						file.Line();

						foreach (var line in leaving)
							file.Line(line);

						file.Line("return q;");
					}
				}
				else if (leaving.Count > 0)
				{
					using (file.Block("if (q >= 0)"))
					{
						foreach (var line in leaving)
							file.Line(line);

						file.Line("return q;");
					}
				}
				else
				{
					file.Line("if (q >= 0)");
					file.Then("return q;");
				}

				file.Line();
				foreach (var line in restore)
					file.Line(line);

				// A loop that defers is new text, written without the empty line the others keep
				// where there is nothing to put back; those are written as they always were.
				if (!defers || restore.Count > 0)
					file.Line();

				if (defers)
				{
					using (file.Block("if (ways.Cursor > s && ways.Retry(s))"))
						Retried(file, "");

					file.Line();
					Undeferred(file, "");
				}
				else
				{
					file.Line("if (ways.Cursor > s && ways.Retry(s))");
					file.Then("continue;");
				}

				file.Line();

				foreach (var line in leaving)
					file.Line(line);

				file.Line("return -1;");
			}
		}

		file.Line();
	}

	/// <summary>
	/// The local of a loop that asks for another reading, saying where its attempts stand since a
	/// way was given back (<see cref="DefersOnGiveBack"/>): 0 building, as every loop begins; 1
	/// building still, one way given back; 2 reading unbuilt, the count raised by this loop; 3
	/// reading the attempt that stood once more, with the failure kept to be put back
	/// (<c>ImmediateCarrier.ReplayMethods</c>). Declared beside the loop's cursor mark, <c>s</c>
	/// with the same suffix, so that the two are read together.
	/// </summary>
	/// <remarks>
	/// The first way given back is read building, as it always was, and only the second raises the
	/// count: one give-back is how a choice reads — an alternative that opened a way fails, the way
	/// is flipped, the next alternative stands — and an accepted address list gives one back for
	/// every member it reads. Deferring there would read every such member twice. What grows with
	/// the input is the give-back that is given back again, and that is where the count is raised:
	/// a refused list builds its first two attempts and no more, twice the first and not its
	/// square.
	/// </remarks>
	static string DeclareDeferral(string suffix)
	{
		return $"var u{suffix}  = 0;";
	}

	/// <summary>
	/// What a loop does with an attempt that reached somewhere: answers with it — or, where the
	/// attempts since the second give-back were read unbuilt, puts back what a failed attempt
	/// puts back, sets the cursor to the loop's own mark and reads once more with the count at
	/// zero (<c>Stood_DotGram</c>). The ways from the mark on hold exactly what the attempt that
	/// stood decided, so the reading replays them, fails nowhere, and builds what the attempt only
	/// recognized. Through the same call as every attempt, so that the body is inlined into its
	/// loop once; and beside the attempt only one compare of the local, the rest being a call the
	/// hot path never makes.
	/// </summary>
	/// <param name="restore">
	/// What the failure branch of the same loop puts back before it flips a way: the records to
	/// their mark, the gathered members to theirs, the positions a part wrote. The one list for
	/// both, so that the replay cannot put back less than a retry does.
	/// </param>
	/// <param name="answer">What ends the loop with the attempt: a return, a break; a seal before either where the loop seals.</param>
	static void Stood(Writer code, string took, string suffix, IReadOnlyList<string> restore, IReadOnlyList<string> answer)
	{
		using (code.Block($"if ({took} >= 0)"))
		{
			using (code.Block($"if (u{suffix} > 1)"))
			{
				code.Line($"u{suffix} = Stood_DotGram(u{suffix}, s{suffix});");
				code.Line();

				if (restore.Count == 0)
				{
					code.Line($"if (u{suffix} > 0)");
					code.Then("continue;");
				}
				else
				{
					using (code.Block($"if (u{suffix} > 0)"))
					{
						foreach (var line in restore)
							code.Line(line);

						code.Line();
						code.Line("continue;");
					}
				}
			}

			code.Line();
			foreach (var line in answer)
				code.Line(line);
		}
	}

	/// <summary>What a loop does once a way has been flipped: moves where it stands (<c>Retried_DotGram</c>) and reads the next attempt.</summary>
	static void Retried(Writer code, string suffix)
	{
		code.Line($"u{suffix} = Retried_DotGram(u{suffix});");
		code.Line();
		code.Line("continue;");
	}

	/// <summary>A loop that ends without an answer puts back what it raised (<c>Undeferred_DotGram</c>).</summary>
	static void Undeferred(Writer code, string suffix)
	{
		code.Line($"Undeferred_DotGram(u{suffix});");
	}

	/// <summary>The whole input, handed to a reader that may have to go on with it elsewhere.</summary>
	string WholeParameter => Probes ? ", global::System.ReadOnlyMemory<char> parserWhole" : "";

	internal string WholeArgument => Probes ? ", parserWhole" : "";

	/// <summary>
	/// Whether any rule this machine reads can reach itself, and so whether its reader
	/// probes the stack and is handed the input to go on with elsewhere.
	/// </summary>
	/// <remarks>
	/// Asked of the call graph rather than of the back edges, because the publications are
	/// written before the recognizers are and the back edges are found while writing them.
	/// A back edge means a cycle, so this is true wherever one is, which is what the two
	/// halves of the signature have to agree about.
	/// </remarks>
	internal bool Probes
	{
		get
		{
			if (_probes is { } known)
				return known;

			var calls = new CallGraph(_rules, Reached);

			_probes = false;

			foreach (var rule in _rules)
				if (calls.Recurses(rule))
				{
					_probes = true;

					break;
				}

			return _probes.Value;

			IEnumerable<RuleSymbol> Reached(RuleSymbol rule)
			{
				if (!_graph.Bodies.TryGetValue(rule, out var body))
					yield break;

				foreach (var node in NodeWalk.Reading(body, _graph))
					if (node is Node.Call(var called, _) && _rules.Contains(called))
						yield return called;
			}
		}
	}

	/// <summary>
	/// A reading that ran the stack low, carried onto a stack of its own and gone on with
	/// there rather than thrown away.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The reader is a <c>ref struct</c> and holds the input as a span, and a span belongs
	/// to the thread whose stack it was made on. So what crosses is everything else — the
	/// tape, the tables, the registers, the failure, the position — together with the input
	/// as a <c>ReadOnlyMemory</c>, and the reader is made again on the other side.
	/// </para>
	/// <para>
	/// One thread a low stack rather than one a parse: the probe fires only when the runtime
	/// says the margin has gone, so a reading that never goes deep never makes one. A reading
	/// that goes deeper still probes again on the new stack and takes another, and so on for as
	/// long as there is memory to take one with. Every hand-off from one thread goes to the same
	/// one while it lingers (<see cref="RenderLingering"/>).
	/// </para>
	/// <para>
	/// What is not carried is a reading over a window (§6.3): there is no whole input to
	/// hand over, and the stack running out there is what it always was.
	/// </para>
	/// </remarks>
	void RenderDeepening(
		Writer file, IReadOnlyList<(string Type, string Name)> state,
		IReadOnlyList<(string Type, string Name)> registers)
	{
		var carried = new List<(string Type, string Name)>(state) { (CSharpEmitter.FailureType, "failure") };

		carried.AddRange(registers);

		file.Line();
		file.Line("/// <summary>Whether the stack has run low where its caller stands: the probe of a rule that can reach itself.</summary>");
		file.Line(
			"[global::System.Runtime.CompilerServices.MethodImpl(" +
			"global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");

		using (file.Block("bool StackLow_DotGram()"))
		{
			file.Line("#if NET5_0_OR_GREATER");
			file.Line("return StackAt_DotGram() < this.stackFloor && !this.Room_DotGram();");
			file.Line("#else");
			file.Line($"return (this.probes++ & {Interval - 1}) == 0 && !EnoughStack_DotGram();");
			file.Line("#endif");
		}

		if (CountsDepth)
		{
			file.Line();
			file.Line("/// <summary>Refuses the call that would take the reading deeper than the parse's limits allow (<c>ParserLimits.MaxDepth</c>).</summary>");
			file.Line(
				"[global::System.Runtime.CompilerServices.MethodImpl(" +
				"global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");

			using (file.Block("void TooDeep_DotGram()"))
			{
				file.Line(
					"throw new global::System.InsufficientExecutionStackException(\"The input nests deeper than MaxDepth allows (\" + " +
					"this.failure.Limits!.MaxDepth.ToString(global::System.Globalization.CultureInfo.InvariantCulture) + " +
					"(this.failure.Limits!.MaxDepth == 1 ? \" level).\" : \" levels).\"));");
			}
		}

		file.Line();
		file.Line("#if NET5_0_OR_GREATER");
		file.Line("/// <summary>Where on the stack its caller stands: the address of a local, as an unsigned number.</summary>");
		file.Line(
			"[global::System.Runtime.CompilerServices.MethodImpl(" +
			"global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");

		using (file.Block("static ulong StackAt_DotGram()"))
		{
			file.Line("byte here = 0;");
			file.Line();
			file.Line(
				"return (ulong)(long)global::System.Runtime.CompilerServices.Unsafe.ByteOffset(" +
				"ref global::System.Runtime.CompilerServices.Unsafe.NullRef<byte>(), ref here);");
		}

		file.Line();
		file.Line("/// <summary>Whether there is stack left to read one more level with; if there is, the floor a stride below here.</summary>");
		file.Line(
			"[global::System.Runtime.CompilerServices.MethodImpl(" +
			"global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");

		using (file.Block("bool Room_DotGram()"))
		{
			file.Line("if (!global::System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())");
			file.Then("return false;");
			file.Line();
			file.Line($"this.stackFloor = StackAt_DotGram() - (ulong)(global::System.IntPtr.Size * {Stride * 128});");
			file.Line();
			file.Line("return true;");
		}

		file.Line("#else");
		file.Line("/// <summary>Whether there is stack left to read one more level with.</summary>");
		file.Line("/// <remarks>");
		file.Line("/// `TryEnsureSufficientExecutionStack` is .NET Core's and .NET Standard 2.1's. Where");
		file.Line("/// it is not there — .NET Framework, netstandard2.0 — the older pair answers the same");
		file.Line("/// question by throwing, which is caught here and answered as a no. That costs an");
		file.Line("/// exception on the probe that finds the margin gone, and on no other: the reading is");
		file.Line("/// handed to a stack of its own at that point and goes on probing there.");
		file.Line("/// </remarks>");

		using (file.Block("static bool EnoughStack_DotGram()"))
		{
			file.Line("#if NETCOREAPP2_0_OR_GREATER || NETSTANDARD2_1_OR_GREATER");
			file.Line(
				"return global::System.Runtime.CompilerServices.RuntimeHelpers" +
				".TryEnsureSufficientExecutionStack();");
			file.Line("#else");

			using (file.Block("try"))
			{
				file.Line(
					"global::System.Runtime.CompilerServices.RuntimeHelpers" +
					".EnsureSufficientExecutionStack();");
				file.Line();
				file.Line("return true;");
			}

			using (file.Block("catch (global::System.InsufficientExecutionStackException)"))
				file.Line("return false;");

			file.Line("#endif");
		}

		file.Line("#endif");

		file.Line();
		file.Line("/// <summary>Carries this reading onto a stack of its own and answers with what it read.</summary>");

		using (file.Block("internal int Deepen_DotGram(int pos, int which, int power)"))
		{
			file.Line("// Nothing to carry it onto: a reading over a window has no whole input.");
			file.Line("if (this.whole.IsEmpty)");
			file.Then("throw new global::System.InsufficientExecutionStackException();");
			file.Line();

			// As many as the limits the reading began with allow, and no more: read once, as the
			// reader was made, so that a swap of the grammar's limits mid-parse changes nothing here.
			file.Line("// As many as the limits this reading began with allow, and no more.");
			file.Line("if (this.stacksLeft == 0)");
			file.Then("throw new global::System.InsufficientExecutionStackException();");
			file.Line();

			// What the host keeps of the reading outside it, where it asked to be told, before a thread is claimed or
			// the sink told: a hook that throws leaves none claimed, and nothing waiting for a reading that never comes.
			file.Line("object? handed = null;");
			file.Line();
			file.Line($"{HandOffHooks.Handing}(ref handed);");
			file.Line();

			// The sink travels with the failure, and is told before the reading moves.
			if (Tracing is not null)
			{
				file.Line("failure.Trace?.Deepened(pos);");
				file.Line();
			}

			file.Line($"var deep = {Tag.Named("Deep")}.Take();");
			file.Line();
			file.Line("deep.whole  = this.whole;");
			if (_readerWays)
				file.Line("deep.ways   = this.ways;");

			foreach (var (_, name) in carried)
				file.Line($"deep.{name} = this.{name};");

			// The count travels with the reading; the floor is an address on this stack and does not.
			file.Line("#if !NET5_0_OR_GREATER");
			file.Line("deep.probes = this.probes;");
			file.Line("#endif");
			file.Line("deep.stacksLeft = this.stacksLeft - 1;");

			// The levels left travel with the reading; the call being handed over took its own before it was made.
			if (CountsDepth)
				file.Line("deep.depthLeft  = this.depthLeft;");

			file.Line("deep.pos    = pos;");
			file.Line("deep.which  = which;");
			file.Line("deep.power  = power;");
			file.Line();
			file.Line("deep.handed = handed;");
			file.Line();
			file.Line("deep.Go();");
			file.Line();

			// Back into the reading that asked: what it hands over is readonly and did not
			// move, and what it works with did.
			file.Line("this.failure = deep.failure;");

			foreach (var (_, name) in registers)
				file.Line($"this.{name} = deep.{name};");

			// Still on the stack that ran low. Not the count the other stack ended on: whatever is
			// read on this one next probes on its first entry, and every entry after that until the
			// reading climbs back above the margin (Interval). Not the floor it had either, or every
			// entry at this depth would be handed off as this one was (Slack).
			file.Line("#if NET5_0_OR_GREATER");
			file.Line("// Still on the stack that ran low: the first hand-off after a yes leaves the floor a slack below");
			file.Line("// itself, so that what follows on this stack is read here; a later one leaves it where it is.");

			using (file.Block("if (!this.stackHanded && this.stackFloor != ulong.MaxValue)"))
			{
				file.Line("this.stackHanded = true;");
				file.Line($"this.stackFloor  = StackAt_DotGram() - (ulong)(global::System.IntPtr.Size * {Slack * 128});");
			}

			file.Line("#else");
			file.Line("// Still on the stack that ran low: the next entry probes it again.");
			file.Line("this.probes = 0;");
			file.Line("#endif");

			file.Line();
			file.Line("var thrown = deep.thrown;");
			file.Line("var end    = deep.end;");
			file.Line();
			file.Line("// It lingers for the next hand-off: what it holds of this reading goes now.");
			file.Line("deep.Clear();");
			file.Line();
			file.Line("if (thrown != null)");
			file.Then(
				"global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(thrown).Throw();");
			file.Line();
			file.Line("return end;");
		}
	}

	/// <summary>
	/// The thread a reading is handed to: one for every hand-off from the same thread, made on the first
	/// and kept until it has waited <see cref="Linger"/> for another.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A hand-off that comes back finds the stack as low as it was, so what is read after it on
	/// that stack may be handed off too, one rule at a time: with the count, a list of a hundred
	/// thousand values that begins at the margin is a hundred thousand hand-offs (the address probe
	/// leaves room below a hand-off for that, <see cref="Slack"/>). A thread made for each cost about
	/// 150 microseconds, and such a list was read in eight seconds where it takes a tenth of one.
	/// Handed to the thread the last one went to, each costs a wake-up.
	/// </para>
	/// <para>
	/// It holds a stack, and the pages a deep reading touched stay with it, so it does not outlive the
	/// work by more than <see cref="Linger"/> milliseconds; what it was handed of a reading is cleared
	/// as soon as that reading has it back. The thread that made it may ask again at the moment it
	/// decides to go, and <c>deepState</c> says which came first: 0 waiting, 1 reading, 2 gone.
	/// </para>
	/// <para>
	/// <b>Whose context a reading runs in.</b> The caller's: its execution context — every
	/// <c>AsyncLocal</c> a semantic action or a <c>when</c> may read — and its cultures are captured
	/// at every hand-off and the reading runs under them, and the thread goes back to its own after,
	/// so nothing one parse set is seen by the next. What does stay with the thread from one reading
	/// to the next is its thread-static state, which in generated code is the spare stores that are
	/// kept per thread to be reused, so a reused thread is what they are for; nothing emitted assumes
	/// a fresh one.
	/// </para>
	/// <para>
	/// <b>What a host keeps outside the reading.</b> A thread-static field a semantic action reads is
	/// the thread's and not the reading's, and is not taken across; nor is any context where the
	/// caller suppressed its flow (then nothing is captured and the reading runs in this thread's
	/// own). A host that keeps such state carries it through two partial methods it implements
	/// (<see cref="HandOffHooks"/>): one on the handing thread fills the slot the reading takes across,
	/// one on this thread exchanges it with this thread's own before the reading and back after. A
	/// thread reused for another hand-off is handed the slot afresh each time, so nothing one reading
	/// left in the thread's fields is read by the next.
	/// </para>
	/// <para>
	/// <b>How many there are.</b> One for every thread that handed a reading off in the last
	/// <see cref="Linger"/> milliseconds, for every parser class, and one more for every level of
	/// hand-off below that: 16 MiB of address space each, and as much of it in use as the reading
	/// touched. There is no cap; a reading this deep is rare, and each ends shortly after its last.
	/// </para>
	/// <para>
	/// <b>A wait disturbed.</b> An interrupt of the thread that handed a reading off is held until the
	/// reading is done and thrown then: returning at once would leave a completion behind for the next
	/// hand-off to take as its own, and clear fields the reading still had in hand. (One that meets the
	/// reading's end may instead find the wait already over, and is then left pending for the thread's
	/// next wait, as the runtime leaves any interrupt that comes too late.) The interrupt retires the
	/// thread too, and so does anything else that ends the wait early: a <c>SemaphoreSlim</c> whose
	/// waiter is interrupted as it is released does not count that waiter as woken, and never wakes the
	/// next one, so the next hand-off to that thread would wait for ever. The hand-over itself waits
	/// for the semaphore's lock when the thread it goes to holds it, and an interrupt there is held the
	/// same way rather than leaving that thread claimed with nothing sent; an interrupt the grammar's own
	/// code leaves pending on that thread is dropped, there as in its wait for the next reading, rather
	/// than thrown where nothing catches it.
	/// </para>
	/// </remarks>
	void RenderLingering(Writer file, IReadOnlyList<(string Type, string Name)> carried)
	{
		var deep = Tag.Named("Deep");

		file.Line("/// <summary>The thread the hand-offs of this thread go to, while it waits for another.</summary>");
		file.Line("[global::System.ThreadStatic]");
		file.Line($"static {deep}? deepLingering;");
		file.Line();
		file.Line("/// <summary>The reading, under the context it was handed with.</summary>");
		file.Line($"static readonly global::System.Threading.ContextCallback deepReadIn = ReadIn;");
		file.Line();
		file.Line("readonly global::System.Threading.SemaphoreSlim deepGo   = new global::System.Threading.SemaphoreSlim(0, 1);");
		file.Line("readonly global::System.Threading.SemaphoreSlim deepDone = new global::System.Threading.SemaphoreSlim(0, 1);");
		file.Line();
		file.Line("int deepState = 1;");
		file.Line("volatile bool deepRetired;");
		file.Line("global::System.Threading.ExecutionContext? deepContext;");
		file.Line("global::System.Globalization.CultureInfo? deepCulture;");
		file.Line("global::System.Globalization.CultureInfo? deepUiCulture;");
		file.Line();
		file.Line("/// <summary>The thread this one handed off to last, if it is still waiting, or a new one.</summary>");

		using (file.Block($"internal static {deep} Take()"))
		{
			file.Line("var deep = deepLingering;");
			file.Line();
			file.Line("if (deep != null && !deep.deepRetired && global::System.Threading.Interlocked.CompareExchange(ref deep.deepState, 1, 0) == 0)");
			file.Then("return deep;");
			file.Line();
			file.Line($"deep       = new {deep}();");
			file.Line("deepLingering = deep;");
			file.Line();
			file.Line("var thread = new global::System.Threading.Thread(deep.Loop, 16 * 1024 * 1024) { IsBackground = true };");
			file.Line();
			file.Line("thread.Start();");
			file.Line();
			file.Line("return deep;");
		}

		file.Line();
		file.Line("/// <summary>Reads on that thread, in this one's context and cultures, and waits for it.</summary>");
		file.Line("/// <remarks>");
		file.Line("/// However the wait is disturbed: an interrupt is held until the reading is done and then thrown,");
		file.Line("/// since returning early would leave its completion for the next hand-off to take as its own, and");
		file.Line("/// the interrupt or anything else that ends the wait retires the thread, so that it is never handed");
		file.Line("/// another.");
		file.Line("/// </remarks>");

		using (file.Block("internal void Go()"))
		{
			file.Line("deepContext   = global::System.Threading.ExecutionContext.Capture();");
			file.Line("#pragma warning disable RS1035 // Read only to hand the caller's cultures to the thread the reading moves to; nothing here formats by them.");
			file.Line("deepCulture   = global::System.Globalization.CultureInfo.CurrentCulture;");
			file.Line("deepUiCulture = global::System.Globalization.CultureInfo.CurrentUICulture;");
			file.Line("#pragma warning restore RS1035");
			file.Line();
			file.Line("global::System.Threading.ThreadInterruptedException? interrupted = null;");
			file.Line();
			file.Line("// A release waits for the semaphore's lock when another thread holds it, and that wait can be");
			file.Line("// interrupted before the reading is handed over: the interrupt is held like one in the wait below.");

			using (file.Block("while (true)"))
			{
				using (file.Block("try"))
				{
					file.Line("deepGo.Release();");
					file.Line();
					file.Line("break;");
				}

				using (file.Block("catch (global::System.Threading.ThreadInterruptedException caught)"))
					file.Line("interrupted = caught;");
			}

			file.Line();

			using (file.Block("while (true)"))
			{
				using (file.Block("try"))
				{
					file.Line("deepDone.Wait();");
					file.Line();
					file.Line("break;");
				}

				using (file.Block("catch (global::System.Threading.ThreadInterruptedException caught)"))
					file.Line("interrupted = caught;");

				using (file.Block("catch"))
				{
					file.Line("deepRetired = true;");
					file.Line();
					file.Line("throw;");
				}
			}

			file.Line();

			using (file.Block("if (interrupted != null)"))
			{
				file.Line("// An interrupt that meets the release leaves deepDone unable to wake its next waiter.");
				file.Line("deepRetired = true;");
				file.Line();
				file.Line("Clear();");
				file.Line();
				file.Line("global::System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(interrupted).Throw();");
			}
		}

		file.Line();
		file.Line("/// <summary>Lets go of what it was handed of a reading.</summary>");

		using (file.Block("internal void Clear()"))
		{
			file.Line("whole  = default;");
			if (_readerWays)
				file.Line("ways   = default!;");

			foreach (var (_, name) in carried)
				file.Line($"{name} = default!;");

			file.Line("thrown = null;");
			file.Line("handed = null;");
		}

		file.Line();

		using (file.Block("void Loop()"))
		{
			using (file.Block("while (true)"))
			{
				using (file.Block("try"))
				{
					using (file.Block($"if (!deepGo.Wait({Linger}))"))
					{
						file.Line("if (global::System.Threading.Interlocked.CompareExchange(ref deepState, 2, 0) == 0)");
						file.Then("return;");
						file.Line();
						file.Line("// Taken in the moment before it could go: the reading is on its way.");
						file.Line("deepGo.Wait();");
					}
				}

				using (file.Block("catch (global::System.Threading.ThreadInterruptedException)"))
				{
					file.Line("// Nobody outside holds this thread, but the grammar's own code can interrupt it.");
					file.Line("continue;");
				}

				file.Line();
				file.Line("var handed = deepContext;");
				file.Line("var read   = false;");
				file.Line();
				file.Line("deepContext = null;");
				file.Line();

				using (file.Block("try"))
				{
					file.Line("if (handed == null)");
					file.Then("ReadIn(this);");
					file.Line("else");
					file.Then("global::System.Threading.ExecutionContext.Run(handed, deepReadIn, this);");
					file.Line();
					file.Line("read = true;");
				}

				// The reading is answered however this thread leaves it: an abort on .NET Framework passes through
				// every catch, and the thread that handed the reading over would otherwise wait for ever.
				using (file.Block("finally"))
				{
					file.Line("deepCulture   = null;");
					file.Line("deepUiCulture = null;");
					file.Line();
					file.Line("if (!read)");
					file.Then("deepRetired = true;");
					file.Line();
					file.Line("global::System.Threading.Volatile.Write(ref deepState, 0);");
					file.Line();
					file.Line("// An interrupt the grammar's own code left pending here is dropped, as the wait above drops it,");
					file.Line("// rather than thrown by a release that waits for the semaphore's lock, where nothing would catch it.");

					using (file.Block("while (true)"))
					{
						using (file.Block("try"))
						{
							file.Line("deepDone.Release();");
							file.Line();
							file.Line("break;");
						}

						using (file.Block("catch (global::System.Threading.ThreadInterruptedException)"))
						{
						}
					}
				}

				file.Line();
				file.Line("// Retired by the reading it just answered: no hand-off is given it again, so it ends now.");
				file.Line("if (deepRetired)");
				file.Then("return;");
			}
		}

		file.Line();
		file.Line("/// <summary>The reading, in the cultures of the thread that handed it over, and this thread's own put back.</summary>");

		using (file.Block("static void ReadIn(object? state)"))
		{
			file.Line($"var deep      = ({deep})state!;");
			file.Line("#pragma warning disable RS1035 // Read only to put this thread's own cultures back afterwards; nothing here formats by them.");
			file.Line("var culture   = global::System.Globalization.CultureInfo.CurrentCulture;");
			file.Line("var uiCulture = global::System.Globalization.CultureInfo.CurrentUICulture;");
			file.Line("#pragma warning restore RS1035");
			file.Line();

			using (file.Block("try"))
			{
				file.Line("#pragma warning disable RS1035 // The caller's cultures, set on the thread that does the caller's work.");
				file.Line("global::System.Globalization.CultureInfo.CurrentCulture   = deep.deepCulture!;");
				file.Line("global::System.Globalization.CultureInfo.CurrentUICulture = deep.deepUiCulture!;");
				file.Line("#pragma warning restore RS1035");
				file.Line();
				file.Line("deep.Run();");
			}

			using (file.Block("finally"))
			{
				file.Line("#pragma warning disable RS1035 // This thread's own cultures, put back before it waits for the next reading.");
				file.Line("global::System.Globalization.CultureInfo.CurrentCulture   = culture;");
				file.Line("global::System.Globalization.CultureInfo.CurrentUICulture = uiCulture;");
				file.Line("#pragma warning restore RS1035");
			}
		}

		file.Line();
	}

	/// <summary>Milliseconds a thread a reading was handed to waits for the next before it ends.</summary>
	internal const int Linger = 100;

	/// <summary>The state of a reading, in a shape that may be handed to another thread.</summary>
	void RenderDeep(
		Writer file, IReadOnlyList<(string Type, string Name)> state,
		IReadOnlyList<(string Type, string Name)> registers)
	{
		var carried = new List<(string Type, string Name)>(state) { (CSharpEmitter.FailureType, "failure") };

		carried.AddRange(registers);

		file.Line();
		file.Line("/// <summary>A reading, in a shape another thread can pick up (Machine.Reader.cs).</summary>");

		using (file.Block($"private sealed class {Tag.Named("Deep")}"))
		{
			file.Line("internal global::System.ReadOnlyMemory<char> whole;");
			if (_readerWays)
				file.Line($"internal {WaysType} ways = default!;");

			foreach (var (type, name) in carried)
				file.Line($"internal {type} {name} = default!;");

			file.Line("#if !NET5_0_OR_GREATER");
			file.Line("internal int probes;");
			file.Line("#endif");
			file.Line("internal int stacksLeft;");

			if (CountsDepth)
				file.Line("internal int depthLeft;");

			file.Line("internal int pos;");
			file.Line("internal int which;");
			file.Line("internal int power;");
			file.Line("internal int end;");
			file.Line("internal global::System.Exception? thrown;");
			file.Line("internal object? handed;");
			file.Line();
			RenderLingering(file, carried);

			using (file.Block("internal void Run()"))
			{
				file.Line("var taken = false;");
				file.Line();

				using (file.Block("try"))
				{
					using (file.Block("try"))
					{
						// The host's state of the reading in and this thread's own out, inside the try: a hook that
						// throws is the reading's exception, carried back like any other.
						file.Line($"{HandOffHooks.Taking}(ref this.handed);");
						file.Line();
						file.Line("taken = true;");
						file.Line();
						file.Line(
							$"var reader = new {ReaderStruct}(this.whole.Span{(_readerWays ? ", this.ways" : "")}" +
							string.Concat(state.Select(one => $", this.{one.Name}")) + ", this.whole);");
						file.Line();

						foreach (var (_, name) in carried)
							if (state.All(one => one.Name != name))
								file.Line($"reader.{name} = this.{name};");

						file.Line("#if !NET5_0_OR_GREATER");
						file.Line("reader.probes = this.probes;");
						file.Line("#endif");

						file.Line("reader.stacksLeft = this.stacksLeft;");

						if (CountsDepth)
							file.Line("reader.depthLeft  = this.depthLeft;");

						file.Line();

						using (file.Block("switch (this.which)"))
							foreach (var one in _deep.OrderBy(each => each.Value))
							{
								var asked = _graph.Climbing.ContainsKey(one.Key) ? ", this.power" : "";

								file.Line(
									$"case {one.Value}: this.end = reader.{ReaderOf(one.Key)}(this.pos{asked}); break;");
							}

						file.Line();

						foreach (var (_, name) in carried)
							if (state.All(one => one.Name != name))
								file.Line($"this.{name} = reader.{name};");

						file.Line("#if !NET5_0_OR_GREATER");
						file.Line("this.probes = reader.probes;");
						file.Line("#endif");
					}

					using (file.Block("catch (global::System.Exception caught)"))
					{
						file.Line("this.thrown = caught;");
						file.Line();
						file.Line("// A host whose hook failed may have half its state on this thread: it is handed no more.");
						file.Line("if (!taken)");
						file.Then("this.deepRetired = true;");
					}
				}

				// In a finally, so that it runs where the catch rethrows on its own, as a ThreadAbortException does.
				using (file.Block("finally"))
				{
					file.Line("// This thread's own state back, where the host's went in, whatever the reading did; a hook that throws");
					file.Line("// here is carried back too, unless the reading threw first, and retires the thread, which may still");
					file.Line("// hold the host's state.");

					using (file.Block("if (taken)"))
					{
						using (file.Block("try"))
							file.Line($"{HandOffHooks.Taking}(ref this.handed);");

						using (file.Block("catch (global::System.Exception caught)"))
						{
							file.Line("this.deepRetired = true;");
							file.Line();
							file.Line("if (this.thrown == null)");
							file.Then("this.thrown = caught;");
						}
					}
				}
			}
		}
	}

	/// <summary>The name of the reader the rules of this machine are members of.</summary>
	string ReaderStruct => Tag.Named("Reader");

	/// <summary>
	/// Whether some repetition marked <c>recover</c> the reader reads has the end of the reading
	/// for its continuation, which a reading that begins where it is told has none of: the
	/// reader is told which (<see cref="ReaderStruct"/>'s <c>open</c>).
	/// </summary>
	bool OpenEnds => _recoveryReads.Values.Any(static read => read.Continuation.Count == 0);

	/// <summary>The tokens, as a reader over kinds holds them.</summary>
	internal static readonly (string Type, string Name)[] TokenState =
		[("string", "parserSource"), ("int[]", "parserStarts"), ("int[]", "parserLengths")];

	/// <summary>
	/// The reader: every rule and every part of one as a method, and what they all read from
	/// as fields — the text, the failure, the ways, whatever the carrier has them hold, and
	/// the registers the carrier has them hand values through.
	/// </summary>
	/// <remarks>
	/// A <c>ref struct</c>, so that it may hold the text as a span and live where a
	/// hand-written reader lives, on the stack of the call that made it. Before this every
	/// reader took eight parameters and passed them on to every reader it called; now a call
	/// between two of them passes a position, and the state is loaded once.
	/// </remarks>
	void RenderReaderStruct(Writer file)
	{
		var header    = new Writer(0);
		var state     = Carrier.ReaderState.ToList();
		var registers = Carrier.ReaderRegisters.Concat(ReentryRegisters()).Concat(RunEndRegisters()).Concat(UnitRegisters()).ToList();
		var cuts      = _graph.Segmented && file.Contains("ref segmentEnd", 0);

		header.Line("/// <summary>The readers of the grammar, and what they all read from, in one place: a call between them passes a position and nothing else.</summary>");

		header.Line($"private ref struct {ReaderStruct}");
		header.Line("{");

		using (header.Indent())
		{
			header.Line($"readonly {InputType} text;");
			header.Line($"internal {CSharpEmitter.FailureType} failure;");

			// Read by a recovering repetition whose continuation is the end of the reading
			// (EmitRecovering): nothing, from a position.
			if (OpenEnds)
			{
				header.Line("/// <summary>Whether the reading ends where the rule does rather than where the input does: one that begins where it is told (§6.3).</summary>");
				header.Line("internal bool open;");
			}

			// Where the segment a recognizer of the host is called in ends, as far as the last one
			// found it (CSharpEmitter.SegmentOf).
			if (cuts)
			{
				header.Line("internal int segmentFrom;");
				header.Line("internal int segmentEnd;");
			}

			if (Probes)
			{
				header.Line("#if NET5_0_OR_GREATER");
				header.Line("/// <summary>The address on this stack below which an entry to a rule that can reach itself asks the runtime for room.</summary>");
				header.Line("internal ulong stackFloor;");
				header.Line("/// <summary>Whether a reading handed off from this stack has come back, and set the floor for the rest of it.</summary>");
				header.Line("internal bool stackHanded;");
				header.Line("#else");
				header.Line("/// <summary>Entries to a rule that can reach itself, for the stack probe.</summary>");
				header.Line("internal int probes;");
				header.Line("#endif");

				header.Line("/// <summary>How many more stacks this reading may take past the one it is on.</summary>");
				header.Line("internal int stacksLeft;");

				if (CountsDepth)
				{
					header.Line("/// <summary>How many more levels this reading may nest (<c>ParserLimits.MaxDepth</c>).</summary>");
					header.Line("internal int depthLeft;");
				}
			}

			// Where the reader keeps no tape, a constant stands in for it on the paths that ask
			// whether there is one — written once the rest is, and only where something asks: a
			// reader that never names it carried a member nothing read (IDE0051).
			var waysAt = header.Length;

			if (_readerWays)
				header.Line($"readonly {WaysType} ways;");

			if (Memoises)
				MemoFields(header);

			if (CountsRules && _directRules is not null)
			{
				header.Line();
				header.Line("#if DOTGRAM_COUNTS");
				header.Line("// Entries to each rule's method, for a test that counts them; compiled only under");
				header.Line("// DOTGRAM_COUNTS, which no project defines, and not a supported setting.");

				// One counter a rule, a settled copy and the rule it was made from sharing one.
				var counted = new HashSet<RuleSymbol>();

				foreach (var rule in _directRules)
				{
					if (!counted.Add(_graph.Counted(rule)))
						continue;

					header.Line($"internal static long {EnteredOf(rule)};");

					if (_scanning.Contains(_graph.Counted(rule)))
						header.Line($"internal static long {ScannedOf(rule)};");
				}

				header.Line("#endif");
				header.Line();
			}

			if (Probes)
			{
				header.Line("/// <summary>The whole input, for a reading that has to go on with it elsewhere.</summary>");
				header.Line("readonly global::System.ReadOnlyMemory<char> whole;");
			}

			foreach (var (type, name) in state)
				header.Line($"readonly {type} {name};");

			foreach (var (type, name) in registers)
				header.Line($"internal {type} {name};");

			header.Line();

			using (header.Block(
				$"internal {ReaderStruct}({InputType} text{(_readerWays ? $", {WaysType} ways" : "")}" +
				string.Concat(state.Select(one => $", {one.Type} {one.Name}")) + WholeParameter + ")"))
			{
				header.Line("this.text    = text;");
				header.Line("this.failure = default;");

				if (OpenEnds)
					header.Line("this.open    = false;");

				if (cuts)
				{
					header.Line("this.segmentFrom = 0;");
					header.Line("this.segmentEnd  = -1;");
				}

				if (_readerWays)
					header.Line("this.ways    = ways;");

				// A C# 8 struct auto-defaults nothing, and the floor is C# 8. The stack's floor begins
				// above every address, so that the first entry asks the runtime.
				if (Probes)
				{
					header.Line("#if NET5_0_OR_GREATER");
					header.Line("this.stackFloor  = ulong.MaxValue;");
					header.Line("this.stackHanded = false;");
					header.Line("#else");
					header.Line("this.probes  = 0;");
					header.Line("#endif");
				}

				// Set from the parse's limits once the failure it carries them on is handed over (Rec),
				// or from the reading it was carried from (Deep).
				if (Probes)
					header.Line("this.stacksLeft = 0;");

				if (CountsDepth)
					header.Line("this.depthLeft  = 0;");

				foreach (var (_, name) in state)
					header.Line($"this.{name} = {name};");

				foreach (var (_, name) in registers)
					header.Line($"this.{name} = default!;");

				if (Probes)
					header.Line("this.whole   = parserWhole;");

				if (Memoises)
					MemoTaken(header);
			}

			if (Memoises)
				MemoFailedMethod(header, _looks);

			UnitMethods(header, _looks);

			if (Probes)
				RenderDeepening(header, state, registers);

			if (Tracing is not null)
				header.Write(Lines.Normalize(CSharpEmitter.TraceReaderMethods).Replace("/*LOOKING*/", _looks ? " && failure.Looking == 0" : ""));

			header.Line();
			if (Carrier.ReaderMethods is { Length: > 0 } methods)
				header.Write(methods);

			// Only where a construction calls it: a reader that never does carried a member nothing
			// read (IDE0051). Both asked: that a call was written, and that it is still in the text
			// (a construction written and then dropped leaves the flag behind).
			if (Carrier is ImmediateCarrier { Recuts: true } immediate && file.Names(ImmediateCarrier.Recut))
				header.Write(immediate.RecutMethod);

			if (!_readerWays && (file.Names("ways") || header.Names("ways")))
				header.InsertLine(waysAt, $"const {WaysType}? ways = null;");
		}

		// After the readers whose calls asked for them.
		RenderGiven(file);

		file.Prepend(header);
		file.Line("}");

		if (Probes)
			RenderDeep(file, state, registers);

		file.Line();
	}

	/// <summary>The number a rental is stamped with for a reading of a rule in one form: whole, from a position, or in a window.</summary>
	/// <remarks>
	/// What a pool tells its entries apart by: a store that a reading of one entry used is aged
	/// by whole rounds by that entry's parses and only by their share by any other's
	/// (CSharpEmitter.Aged). The same number wherever the form rents, so a constant at the reader's
	/// rental and the engine's own sum of the rule it is asked for and whether it is whole agree.
	/// A reading in a window shares the entry that reads from a position where the two share one
	/// method; only what is cut for it before that method, the tokens, tells the window apart.
	/// The rule is numbered by its place among the file's rules and not by the machine's own
	/// numbering: the pools are the file's, every machine of it rents them, and two machines
	/// number their own first rules alike (a Markdown file's whole inline reading and its link
	/// destination's were one entry to them).
	/// </remarks>
	internal int EntryNumber(RuleSymbol rule, EntryForm form)
	{
		return EntryForms * FileRuleNumber(rule) + (int)form;
	}

	/// <summary>The place of <paramref name="rule"/> among the rules of the file, the same in every machine of it.</summary>
	int FileRuleNumber(RuleSymbol rule)
	{
		_fileRuleNumbers ??= _graph.Rules.Select(static (one, at) => (one, at)).ToDictionary(static pair => pair.one, static pair => pair.at);

		return _fileRuleNumbers[rule];
	}

	/// <summary>
	/// What the engine stamps its arena with, as C#, from <c>rootRule</c>, the machine's own number
	/// of the rule it is asked for: that number where the machine numbers its rules as the file does,
	/// and otherwise the file's number read from a table of the machine's rules (a negative number,
	/// no rule's, as it is).
	/// </summary>
	string EngineEntryRule()
	{
		if (_engineEntryRule is not null)
			return _engineEntryRule;

		var numbers = _rules.Select(FileRuleNumber).ToArray();

		if (numbers.Select(static (number, at) => number == at).All(static same => same))
			return _engineEntryRule = "rootRule";

		var table  = Tag.Named("EntryRules");
		var helper = new Writer(0);

		helper.Line("/// <summary>The file's number of each rule this machine numbers, for the entry its arena is rented by.</summary>");
		helper.Line($"static readonly int[] {table} = new int[] {{ {string.Join(", ", numbers)} }};");

		_extra.Add(helper.ToString());

		// A reading asked for no rule of its own (a part of another, a lookahead) passes a negative
		// number, which no table holds, and is stamped with it as it is.
		return _engineEntryRule = $"(rootRule < 0 ? rootRule : {table}[rootRule])";
	}

	/// <summary>The file's numbering of its rules, taken once (<see cref="FileRuleNumber"/>).</summary>
	Dictionary<RuleSymbol, int>? _fileRuleNumbers;

	/// <summary>What <see cref="EngineEntryRule"/> said, and wrote, the first time.</summary>
	string? _engineEntryRule;

	/// <summary>How many forms of <see cref="EntryForm"/> a rule's entry numbers leave room for.</summary>
	internal const int EntryForms = 3;

	/// <summary>The forms a publication reads a rule in, each an entry of its own to the pools (<see cref="EntryNumber"/>).</summary>
	internal enum EntryForm
	{
		Whole,
		Positional,
		Windowed,
	}

	/// <summary>The whole input as one rule, which is what a publication asks for.</summary>
	/// <param name="ends">
	/// Whether the input has to be finished where the rule is: what a whole parse asks and a
	/// reading that begins where it was told does not. The two are the same entry otherwise —
	/// the same renting, the same reader, the same root built — so they are written by one
	/// method and told apart by this.
	/// </param>
	void RenderReaderEntry(Writer file, RuleSymbol rule, bool ends)
	{
		_seam = FollowSets.SeamOf(rule, _graph);

		var core   = CSharpEmitter.EntryOf(rule, ends, Tag);
		var type   = _results.QualifiedOf(rule);
		var valued = type is not null;
		var value  = valued ? $", out {type} value" : "";
		var climbs = _graph.Climbing.ContainsKey(rule);
		var asked  = climbs ? ", power" : "";

		file.Line($"/// <summary>The whole input as <c>{rule.Name}</c>, read by methods.</summary>");

		// The parameters in the order the wrapper hands them: the strength beside the
		// position, then the value, the input, the tokens, the context (CSharpEmitter.EmitPublication).
		using (file.Block(
			$"static int {core}(" +
			$"{InputType} text, int pos{(climbs ? ", int power" : "")}, " +
			$"ref {CSharpEmitter.FailureType} failure{value}{InputParameter}{TokensParameter}{ContextParameter}{ReadingParameter}{WholeParameter})"))
		{
			// The tape is what the records of a parse are written on; the tables are what
			// the walk at the end builds into. A refusal inside a lookahead is kept quiet by
			// the failure's own count, not by the tape (EmitLookahead).
			// Every store this entry rents is stamped with the form it reads in (EntryNumber).
			var entry = EntryNumber(rule, ends ? EntryForm.Whole : EntryForm.Positional);

			if (_readerWays)
				file.Line($"var ways = {WaysType}.Rent({entry});");

			// The store is rented where the entry builds, and also where the reader is handed
			// one anyway: a carrier that builds as it reads hands its reader the store in every
			// entry of a machine that builds anywhere, a recognizing one included.
			var handed = Carrier.ReaderState.Any(static one => one.Name == "values");
			var renting = valued || handed;

			// Where the reader is not handed the store, nothing touches it until the walk at
			// the end, and a refusal never reaches that walk: it leaves at `if (end < 0)`
			// having read, recorded and decided without a table. Renting it before the read
			// therefore costs every refusal a rent and a return of a store it does not see —
			// about 20 ns of a 42 ns refusal of a media type, measured — so it is rented
			// after the reading stands instead, and returned by a `finally` of its own so
			// that a construction which throws still hands the pool back.
			var returning = renting ? Carrier.Return().ToList() : new List<string>();

			// And only where there is a store to rent at all: a carrier that builds as it
			// reads may need none — it keeps what it built in the reader's own locals — and
			// moving nothing later would buy nothing and write an empty `finally` for it.
			var late = renting && !handed && returning.Count > 0;
			var cleanup = _readerWays || returning.Count > 0 && !late;

			if (renting && !late)
				foreach (var line in Carrier.Rent(entry))
					file.Line(line);

			file.Line();

			using (cleanup ? file.Block("try") : null)
			{
				if (Memoises)
					MemoBegun(file);

				file.Line($"var reader = new {ReaderStruct}(text{(_readerWays ? ", ways" : "")}{Carrier.ReaderArgument}{WholeArgument});");
				file.Line();
				file.Line("reader.failure = failure;");

				UnitsBegun(file);

				// The limits the parse began with, which its first reading takes from the class and
				// every reading after it finds on the failure: a reading of the same input made again
				// — for its message, after a guard set other limits — is held to the same ones. Nought is
				// no extra stack at all; int.MaxValue, no limit.
				if (Probes)
				{
					file.Line("reader.failure.Limits ??= Limits;");
					file.Line("reader.stacksLeft = reader.failure.Limits.MaxExtraStacks;");

					if (CountsDepth)
						file.Line("reader.depthLeft  = reader.failure.Limits.MaxDepth;");
				}

				if (!ends && OpenEnds)
					file.Line("reader.open = true;");

				// A reading nothing asks the value of — the second reading of a refused input, made
				// for its message — begins with the count raised, and the carrier that builds as it
				// reads builds only what a guard asks for (ImmediateCarrier.AroundCall). Not for a
				// rule whose own guard asks for its value so far: that one builds whenever it is read.
				if (valued && CarriesImmediately && UnaskedEntries.Contains(rule) && Demands.ReadUnasked(rule))
					file.Line("if (failure.Unasked) reader.unbuilt = 1;");

				file.Line();
				ReadUnits(file, $"reader.{CSharpEmitter.Inner(ends ? "RecWholeRead" : "RecRead", CSharpEmitter.IdentifierOf(rule))}(pos{asked})");
				file.Line("failure = reader.failure;");
				file.Line();

				if (valued)
				{
					// A reading nothing asks the value of may stand in a trace build over tokens
					// (StandsUnbuilt), and the tape is not walked for it: the walk is what runs the
					// constructions.
					var refused = StandsUnbuilt && !CarriesImmediately ? "if (end < 0 || failure.Unasked)" : "if (end < 0)";

					using (file.Block(refused))
					{
						file.Line("value = default!;");
						file.Line();
						file.Line("return end;");
					}

					file.Line();

					if (late)
					{
						foreach (var line in Carrier.Rent(entry))
							file.Line(line);

						file.Line();
					}

					using (late ? file.Block("try") : null)
					{
						foreach (var line in Carrier.BuildRoot(rule, type!, IsExtent(rule)))
							file.Line(line);

						if (late)
						{
							file.Line();
							file.Line("return end;");
						}
					}

					if (late)
					{
						file.Line("finally");

						using (file.Block(""))
						{
							foreach (var line in returning)
								file.Line(line);
						}
					}

					file.Line();
				}

				if (!(valued && late))
					file.Line("return end;");
			}

			if (cleanup)
			{
				file.Line("finally");

				using (file.Block(""))
				{
					if (_readerWays)
						file.Line($"{WaysType}.Return(ways);");

					// A store rented late is handed back by the `finally` that stands with
					// its rent, inside the reading that stands; nothing is owed here.
					if (!late)
						foreach (var line in returning)
							file.Line(line);
				}
			}
		}

		file.Line();

	}

	/// <summary>The entry's reading, including trivia and its continuation.</summary>
	void RenderReaderEntryBody(Writer members, RuleSymbol rule, bool ends)
	{
		// An entry's reading is printed only, around a call of its rule made for it (RecordSites): what
		// it decides of its own is held in the ledger as it is printed, and what it shares is read there.
		var use = _ledgerUse;

		if (use == LedgerUse.Printing)
			_ledgerUse = LedgerUse.Filling;

		try
		{
			RenderReaderEntryBodyHeld(members, rule, ends);
		}
		finally
		{
			_ledgerUse = use;
		}
	}

	/// <summary>An entry's reading (<see cref="RenderReaderEntryBody"/>), as it is printed.</summary>
	void RenderReaderEntryBodyHeld(Writer members, RuleSymbol rule, bool ends)
	{
		_seam = FollowSets.SeamOf(rule, _graph);

		var core = CSharpEmitter.Inner(ends ? "RecWholeRead" : "RecRead", CSharpEmitter.IdentifierOf(rule));
		var inner = CSharpEmitter.Inner(ends ? "RecWholeReadBody" : "RecReadBody", CSharpEmitter.IdentifierOf(rule));

		// Over characters the whole input is a reading like any other: the rule may have
		// answered with less than all of it, and then it is asked for its next answer
		// rather than refused. Without this the very first reading that reached the end
		// short was the last, whatever the tape still had to offer.
		var tape = _opens is null || _opens.Contains(rule) ||
			(_graph.Trivia.TryGetValue(rule, out var around) && Opens(around));

		var said = ends ? "The whole input as" : "A reading of";

		if (tape)
			RenderWayBack(members, rule, core, inner, $"/// <summary>{said} <c>{rule.Name}</c>, and the way back into it.</summary>", DirectStrength(rule), entry: true);

		members.Line($"/// <summary>What <c>{rule.Name}</c> is read by, whichever stack it is read on.</summary>");

		using (members.Block($"public int {(tape ? inner : core)}(int pos{DirectStrength(rule)})"))
		{
			// A whole input is the trivia, the rule and the trivia again, because reaching the
			// end is what it is for. A reading that begins where it is told stops where the
			// rule ends (§6.3): the value's own extent is what a host reading a piece of a text
			// it holds is asking for, and the trivia after it is the next reading's leading
			// trivia.
			var reader = new ReaderWriter(this, rule);

			// A reading that begins where it is told says where the value began, which is where
			// the trivia it started on ended: the entry writes it between the two.
			// Where nothing reads it there is no field to write it into (CSharpEmitter.RecordsBegan).
			if (!ends && _graph.Trivia.ContainsKey(rule) && CSharpEmitter.RecordsBegan(_graph, OverKinds))
				reader.MarkLead("failure.Began = p;");

			// A whole input whose value is the rule's extent says where the rule began and where it
			// ended, between the trivia on either side, which is not the value's (§6).
			if (ends && TrimsWhole(rule))
			{
				reader.MarkLead("failure.Began = p;");
				reader.MarkTrail("failure.Ended = p;");
			}

			var body   = _graph.Trivia.TryGetValue(rule, out var seam)
				? ends
					? new Node.Sequence([seam, new Node.Call(rule, []), seam])
					: new Node.Sequence([seam, new Node.Call(rule, [])])
				: (Node)new Node.Call(rule, []);

			// The trivia a reading that begins where it is told starts on is skipped, not read:
			// `Position` says where the value began, past it (§6.3), and the engine reads it as a
			// recognition of its own, which cannot be asked back. What the seam gave back here the
			// rule read — `' '*` before `any` on a space — so what the seam decided is sealed.
			if (!ends && seam is not null && _readerWays && Opens(seam))
				reader.SealLead();

			members.Write(reader.Render(
				body,
				ends ? FollowSets.Continuation.End : FollowSets.Continuation.All,
				entry: true,
				ends: ends));
		}

		members.Line();
	}

	/// <summary>
	/// One rule's body as statements.
	/// </summary>
	/// <remarks>
	/// The position is a local, and every construct that reads moves it. Nothing else is
	/// carried: there is no tape while the readers commit, so a construct that fails has
	/// nothing to put back but the position, and the position is the caller's own copy.
	/// </remarks>
	/// <param name="given">Positions the rule captured before this part, which it only reads.</param>
	/// <param name="taken">Positions this part captures and something after it reads.</param>
	/// <param name="handed">
	/// Whether the value built so far arrived as an argument, which every part of a folded
	/// rule but its body does.
	/// </param>
	sealed partial class ReaderWriter(
		Machine machine, RuleSymbol owner, IReadOnlyList<int>? given = null,
		IReadOnlyList<int>? taken = null, bool handed = false, bool analyzing = false)
	{
		/// <summary>
		/// Whether the rule was left-recursive, and so is a base and a loop of steps over it.
		/// </summary>
		/// <remarks>
		/// A step's record leads with the value built so far — the record of the base or of
		/// the step before it (§4.3) — which is one local, written after every record the
		/// rule makes and read by the next step. The rule's body and every part of it are
		/// separate methods here, so the local is handed between them by reference.
		/// </remarks>
		readonly bool _folds = machine._graph.Folds.ContainsKey(owner);

		/// <summary>
		/// Whether a record carries where it stood, which the walk reads where a factory
		/// asks for the text or the span and where a terminal is reread from its span.
		/// </summary>
		/// <remarks>
		/// Where it does, the walk reads a four-word header and a record written with two
		/// puts it two words out of step with every record after it. The start it carries
		/// is the rule's, which in a part is not that method's own <c>pos</c>: it arrives
		/// as <c>start</c>.
		/// </remarks>
		readonly bool _positions = machine._directRules is { } placed && machine.DirectPositions(placed);

		/// <summary>Whether this method is a part of a rule rather than its body.</summary>
		readonly bool _part = given is not null;

		/// <summary>
		/// Whether the rule is written with binding powers (§4.3.1), and so is entered at a
		/// strength: every method of it takes <c>power</c>, and an alternative below the
		/// strength asked for is refused without a word.
		/// </summary>
		readonly bool _climbs = machine._graph.Climbing.ContainsKey(owner);

		/// <summary>
		/// Whether the rule carries a ceiling across the turns of its loop (<see cref="Machine.Ceils"/>):
		/// two locals of the body handed to every part — <c>ceiling</c>, what the turn before left,
		/// which an alternative is checked against where it is entered, and <c>ceiled</c>, by
		/// reference, what an alternative leaves where it ends, which the loop takes up at its
		/// next turn.
		/// </summary>
		/// <remarks>
		/// Two and not one, because a turn may be read more than once — retried after a part of it
		/// failed, read again once it stood where the loop defers (<c>Stood_DotGram</c>) — and each
		/// reading has to be checked against what the turn found, not what an earlier reading of
		/// the same turn left.
		/// </remarks>
		readonly bool _ceils = machine.Ceils(owner);

		/// <summary>Whether this is the entry's own reading, which calls the rule at the strength it was asked.</summary>
		bool _entry;

		/// <summary>
		/// Whether this rule writes on the tape: every rule over characters, and over kinds
		/// the one marked <c>?</c> (§4), which gives back inside itself — its choices and
		/// runs are recorded, its own failures are retried, and once it has answered the
		/// answer stands and is sealed. A caller, which commits, is never sent back into it.
		/// </summary>
		readonly bool _tape = !machine.OverKinds || owner.GivesBack;

		/// <summary>
		/// Whether the rule has a <c>when</c> in it (§7.7), which reads what the rule has
		/// captured so far and the text from where the rule began: every method of the rule
		/// is handed the rule's start and its log mark for that.
		/// </summary>
		readonly bool _guarded = NodeWalk.Descendants(machine._graph.Bodies[owner]).Any(static one => one is Node.Guard);

		/// <summary>
		/// Whether a guard of the rule names a built value no one local holds (<see cref="Machine.GuardAsksWider"/>):
		/// what decides whether the mark the rule takes at its start carries, on a carrier that
		/// builds as it reads, the exception held when it began (<see cref="ValueCarrier.GuardMarkRecords"/>).
		/// </summary>
		readonly bool _asksWider = NodeWalk.Descendants(machine._graph.Bodies[owner]).OfType<Node.Guard>().Any(guard => machine.GuardAsksWider(owner, guard));

		/// <summary>
		/// The record slots a guard of the rule names (<see cref="Machine.GuardFlaggedSlots"/>), on a
		/// carrier that holds what a construction threw: each keeps a flag beside its local — the
		/// place in the held exceptions of the first raised while its value was read, or -1 —
		/// written where the value is captured and read where the guard is asked
		/// (<see cref="ValueCarrier.GuardAsks"/>). Empty on every other carrier.
		/// </summary>
		readonly HashSet<int> _flagged = machine.Carrier is ImmediateCarrier { Holds: true }
			? [.. NodeWalk.Descendants(machine._graph.Bodies[owner]).OfType<Node.Guard>().SelectMany(guard => machine.GuardFlaggedSlots(owner, guard))]
			: [];

		/// <summary>
		/// Whether anything in this reading writes a record, and so a failed attempt can
		/// leave records on the log that nothing will ever refer to.
		/// </summary>
		/// <remarks>
		/// The log is put back when it does. Nothing was wrong while it was not — the walk
		/// at the end follows references and an abandoned record has none — but the log
		/// grew with every alternative that failed, the value tables were sized to it, and
		/// returning them cleared what had never been used. Half a microsecond a parse on
		/// the SQL yardstick, measured (docs/internal/next.md).
		/// </remarks>
		readonly bool _logs = machine._directRules is { } rules && rules.Any(machine.Valued);

		/// <summary>Whether anything the rule keeps is gathered across the turns of a repetition.</summary>
		readonly bool _gathers = machine.DirectMembers(owner)
			.Exists(one => one.Shape is MemberShape.Pieces or MemberShape.Records);

		/// <summary>
		/// Whether what this method has written on the path to here pushes a gathered member —
		/// itself, or through a part — and so whether a failure past this point gives it back
		/// (<see cref="Fails"/>). Written in the order the method is, except across the
		/// alternatives of a choice, which <see cref="PushedApart"/> keeps apart.
		/// </summary>
		bool _pushed;

		/// <summary>
		/// Whether a failure leaves this method with a gathered member still pushed: one written past
		/// a push and not giving it back (<see cref="Fails"/>). A part's caller puts the gathered
		/// members back where the part failed only where this holds of the part (<see cref="Called"/>).
		/// </summary>
		bool _failsPushed;

		/// <summary>
		/// The alternatives of one choice with their pushes kept apart: each is rendered from
		/// what stood pushed before the choice — what the one before it pushed was given back
		/// before this one was tried, and is not on this one's path — and the choice leaves
		/// pushed whatever any of them did.
		/// </summary>
		sealed class PushedApart(ReaderWriter writer)
		{
			readonly bool _before = writer._pushed;
			bool _any;

			/// <summary>Before each alternative.</summary>
			public void Next()
			{
				_any |= writer._pushed;
				writer._pushed = _before;
			}

			/// <summary>After the last.</summary>
			public void Done()
			{
				writer._pushed |= _any;
			}
		}

		readonly RecognitionGraph _graph = machine._graph;

		/// <summary>What stands in this method already, and so is not declared in it.</summary>
		readonly HashSet<int> _handed = [.. given ?? [], .. taken ?? []];

		/// <summary>The alternatives written as methods of their own, and their bodies.</summary>
		public List<(string Name, string Taken, string Body)> Parts { get; } = [];

		/// <summary>The parts only a failure reaches, written out of line (<see cref="EmitRecovering"/>).</summary>
		public HashSet<string> Cold { get; } = [];

		/// <summary>
		/// The parts that are a token or a few tokens and nothing else (<see cref="Machine.Trivial(Node)"/>),
		/// written to be compiled where they are called.
		/// </summary>
		/// <remarks>
		/// A part is called from one place, so compiling it there writes nothing twice; and what such a
		/// part is — the token a look asks for, an alternative that is one key word — is a test a person
		/// would have written where it stands. The JIT does it on its own while the method that calls
		/// has room left in what it may inline, which depends on everything else in that method: a
		/// change to another line of <c>Identifier</c> in SQL:2023 left the one token its look asks for
		/// behind a call, at every identifier of a query.
		/// </remarks>
		public HashSet<string> Small { get; } = [];

		/// <summary>Whether the provisional method or any of its parts writes an open way.</summary>
		public bool ObservedOpen { get; private set; }

		/// <summary>
		/// Whether the method or any of its parts writes an open way that nothing seals where the part
		/// ends: braces and a look seal what they keep (<see cref="Machine._leaves"/>).
		/// </summary>
		public bool ObservedLive { get; private set; }

		/// <summary>
		/// Whether the method itself has opened a way, said where each one is written
		/// (<see cref="Opening"/>, and the turns an <c>until</c> keeps to give back from): what
		/// <see cref="ObservedLive"/> is of the method before its parts are counted in. A
		/// repetition's stamp is not one (<c>Ways_DotGram.Stamp</c>).
		/// </summary>
		bool _opened;

		/// <summary>
		/// Whether the part <see cref="Called"/> was last asked for may leave a way a retry can still
		/// move: one it opens itself, or one a rule it calls leaves.
		/// </summary>
		bool _calledLive;

		/// <summary>
		/// Whether the part <see cref="Called"/> was last asked for is handed the ceiling it leaves
		/// (<see cref="Handing"/>): a part that moves the ceiling, or hands it to one that does.
		/// </summary>
		bool _calledCeils;

		bool _character;

		/// <summary>Ways opened and marks taken, which only a reading over characters has.</summary>
		int _ways;
		int _marks;
		int _turns;

		/// <summary>Doors a reading that records goes through shut (TriesBehindTheDoor), counted apart so that naming them moves no other local.</summary>
		int _doors;

		/// <summary>Whether this method writes a record, and so needs the side stack mark.</summary>
		bool _records;

		/// <summary>One body as statements: a rule's own, a part of one, or an entry's.</summary>
		/// <param name="entry">
		/// Whether this body is an entry's rather than the rule's own. An entry wraps a
		/// <em>call</em> to the rule instead of being what the rule is, so the rule is called at
		/// the strength the entry was asked, and the two tails a rule writes at the end of its
		/// own body are not written here — they belong to the body this one calls.
		/// </param>
		/// <param name="ends">
		/// Whether the input has to be finished where this body is: what <c>parse</c> says and
		/// <c>find</c> does not.
		/// </param>
		/// <remarks>
		/// The two were one flag called <c>whole</c>, which was true of every entry there was
		/// because every entry read the whole input from zero. They are apart now because that
		/// is no longer the only kind: an entry asked to read from a position is an entry — it
		/// calls the rule and writes no tails — and is not an end.
		/// </remarks>
		public string Render(
			Node body, FollowSets.Continuation following, bool entry = false, bool ends = false)
		{
			var code = analyzing ? new Writer(0, "ways.Open(") : new Writer(0);
			Render(code, body, following, entry, ends);
			return code.ToString();
		}

		/// <summary>Writes a method body directly into its destination, inserting locals at its start.</summary>
		public void Render(
			Writer code, Node body, FollowSets.Continuation following, bool entry = false, bool ends = false)
		{
			var prefix = code.Length;

			_entry = entry;

			Emit(code, body, following);

			// A rule whose value is the record of its captures and nothing more has no
			// construction to write that record at, so it is written where the rule ends —
			// by the rule's body and not by a part of it, and not by the entry that reads
			// the whole input through it.
			if (!entry && !_part && machine.RecordsAtEnd(owner))
				EmitRecord(code, -1);

			// And a folding rule is worth its base and the turns over it, which is known
			// where the turns stop — the loop being an ordinary repetition, the only place
			// that knows is after the body.
			if (!entry && !_part && _folds)
				Carried(code, machine.Carrier.Folded(owner));

			if (ends)
			{
				using (code.Block($"if ({machine.NotAtEnd("p")})"))
				{
					var end = Expected(body, 0, () => new EndSite { Items = [EndOfInputSaid] });

					machine._expectedUsed.Add(end.Set);
					code.Line(Refusal(end));
					code.Line(Fails());
				}
			}

			code.Line(Succeeds("p"));

			// What the method opened itself: what its parts opened was counted in where each was called.
			ObservedLive |= _opened;

			if (analyzing)
			{
				ObservedOpen |= code.Observed;
				return;
			}

			// The body tells us which locals are needed. Insert only those declarations
			// at this method's start, leaving previously emitted methods untouched.
			var written = code.Since(prefix);
			var depth   = code.Depth;

			Declare("var p = pos;");

			// The trivia's own method counts itself in as it enters (SeamRoot), and out as it leaves.
			if (SeamRoot)
				Declare("failure.Seaming++;");

			foreach (var line in _hoisted)
				Declare(line);

			// A byte is read into an int, as the engine reads one, so that it compares with the
			// character a set or a literal is written in.
			if (_character)
				Declare(machine.BufferedBytes ? "var c = 0;" : "var c = '\\0';");

			// The input through a local of the method's own, where the method reads it (ReadsInput).
			if (!machine.BufferedInput && !machine.BufferedBytes && ReadsInput(code.Since(prefix)))
				Declare("var text = this.text;");

			// The refs mark: where this method writes a record, and where the rule gathers
			// and this is its body, which hands the mark to every part whether or not it
			// writes one itself.
			// The lists a rule gathers into, where the carrier keeps them as such: the body's
			// own, handed to every part of it.
			if (_gathers && !_part)
				foreach (var member in machine.DirectMembers(owner))
					if (member.Shape is MemberShape.Pieces or MemberShape.Records)
						foreach (var slot in member.Slots)
							foreach (var line in machine.Carrier.DeclareGathered(slot, member.Shape == MemberShape.Pieces ? "string" : machine._results.ValueOf(member.Member.Rule)))
								Declare(line);

			if (_records || (_gathers && !_part))
				foreach (var line in machine.Carrier.MarkGathered(owner, "rb"))
					Declare(line);

			// The held exceptions where the method began, where a construction it writes asks.
			foreach (var line in machine.Carrier.EntryFaults("rb"))
				if (code.Contains("faults > rbf", prefix))
					Declare(line);

			// Only where something in the method names it: a rule folds, but a method of it
			// that neither writes a record nor hands the value on has nothing to do with it,
			// and a local nothing reads is an error in somebody else's build.
			if (_folds && !handed)
				foreach (var (_, name) in machine.Carrier.FoldState(owner))
					if (code.Contains(name, prefix))
					{
						Declare(machine.Carrier.DeclareAccumulator(owner));

						break;
					}

			// No ceiling where the rule begins: the first turn after a base that is an atom may
			// take any operator its strength allows (§4.3.1).
			// The loop takes `ceiled` up before its first turn, so that is what reads the first.
			if (_ceils && !_part && code.Contains("ceiled", prefix))
			{
				Declare("var ceiling = int.MaxValue;");
				Declare("var ceiled  = ceiling;");
			}

			// Where the log stood when the rule began, for a guard that builds a value from
			// what has been recorded since.
			if (_guarded && !_part)
				foreach (var line in machine.Carrier.GuardMarkRecords("lm", _asksWider))
					Declare(line);

			foreach (var slot in _kept.OrderBy(static one => one))
			{
				// A position handed in is already a name in this method.
				if (_handed.Contains(slot))
					continue;

				// A binding is kept as a run of text is, and is a member of nothing.
				if (machine.IsBindingSlot(owner, slot))
				{
					Declare($"var a{slot} = -1;");
					Declare($"var b{slot} = -1;");

					continue;
				}

				switch (machine.MemberOfSlot(owner, slot)?.Shape)
				{
					case MemberShape.Text:
						Declare($"var a{slot} = -1;");
						Declare($"var b{slot} = -1;");
						break;

					// Where it was pushed from is all a gathered run of text keeps: the end
					// is the position the push is written at.
					case MemberShape.Pieces:
						Declare($"var a{slot} = -1;");
						break;

					default:
						Declare(machine.Carrier.DeclareRecordLocal(slot, RuleOfSlot(slot), Optional(slot)));

						if (_flagged.Contains(slot))
							Declare($"var r{slot}f = -1;");
						break;
				}
			}

			void Declare(string text)
			{
				if (Settled(text, written, depth) is { } settled)
					prefix = code.InsertLine(prefix, settled);
			}
		}

		/// <summary>
		/// A declaration as the body needs it: without its value where the body sets the local before anything
		/// reads it, and not at all where the body never names it — each a store nothing reads, which is a
		/// warning in the consumer's analysis. Otherwise as it is.
		/// </summary>
		/// <remarks>
		/// Set before anything reads it means the first line that names the local is an assignment to it, standing
		/// in the body itself and not inside any block, with nothing on its right naming it: every way through the
		/// method passes that line before any other naming, so the compiler sees the local assigned wherever it is
		/// read. A method with a label is left as it is. Only a value with no effect is dropped: a literal, a
		/// default, or a field or local read.
		/// </remarks>
		static string? Settled(string declaration, string body, int depth)
		{
			var match = DeclarationShape.Match(declaration);

			if (!match.Success)
				return declaration;

			var type  = match.Groups["type"].Value;
			var name  = match.Groups["name"].Value;
			var value = match.Groups["value"].Value;

			var first = FirstNaming(body, name);

			if (first < 0)
				return null;

			if (body.Contains("goto ", StringComparison.Ordinal))
				return declaration;

			// The line it is first named on, which has to stand at the body's own depth and assign it.
			var start = body.LastIndexOf('\n', first) + 1;
			var end   = body.IndexOf('\n', first);
			var line  = body.Substring(start, (end < 0 ? body.Length : end) - start).TrimEnd('\r');
			var shown = line.TrimStart('\t');

			if (line.Length - shown.Length != depth || !shown.StartsWith(name + " = ", StringComparison.Ordinal) ||
				!shown.EndsWith(";", StringComparison.Ordinal) || FirstNaming(shown.Substring(name.Length + 3), name) >= 0)
			{
				return declaration;
			}

			var declared = type != "var" ? type
				: value == "-1" || value == "0" ? "int"
				: value == "'\\0'" ? "char"
				: value == "string.Empty" ? "string"
				: null;

			return declared is null ? declaration : $"{declared} {name};";
		}

		/// <summary>The shapes of declaration <see cref="Settled"/> knows: a local given a value with no effect.</summary>
		static readonly System.Text.RegularExpressions.Regex DeclarationShape = new(
			@"^(?<type>var|[\w.?\[\]<>]+!?) (?<name>[a-z]\w*)\s*= (?<value>-1|0|'\\0'|string\.Empty|default!?|[a-z]\w*);$",
			System.Text.RegularExpressions.RegexOptions.CultureInvariant);

		/// <summary>Where <paramref name="text"/> first names <paramref name="name"/> as a word of its own, or -1.</summary>
		static int FirstNaming(string text, string name)
		{
			for (var at = text.IndexOf(name, StringComparison.Ordinal); at >= 0; at = text.IndexOf(name, at + 1, StringComparison.Ordinal))
			{
				var before = at == 0 ? ' ' : text[at - 1];
				var after  = at + name.Length == text.Length ? ' ' : text[at + name.Length];

				if (!(char.IsLetterOrDigit(before) || before is '_' or '.' or '@') && !(char.IsLetterOrDigit(after) || after == '_'))
					return at;
			}

			return -1;
		}

		/// <summary>
		/// Whether a method's text reads the input where it stands — <c>text[p]</c>, <c>text.Length</c>,
		/// a slice of it — and so begins by taking the reader's span into a local of its own.
		/// </summary>
		/// <remarks>
		/// <para>
		/// The span is a field of the reader, and a reader's method reaches it through <c>this</c>:
		/// its length and its first character's place are loaded from the reader again at every
		/// token asked for, because a call between two of them might have written the reader. A
		/// local the method fills once is two registers, which nothing but the method writes. That
		/// is a load or two less for every token tested: about one per cent of the instructions
		/// an SQL statement takes to parse, for one line a method.
		/// </para>
		/// <para>
		/// Every method that reads the input, and not only one that reads it often: held to the
		/// methods that ask for two tokens or more the gain was half, and for four or more a
		/// sixth. A method that never reads it — one that only calls others — is written as it was.
		/// Not over a buffer that reads on as it is asked, which is an object and a load either way.
		/// </para>
		/// </remarks>
		static bool ReadsInput(string body)
		{
			for (var at = body.IndexOf("text", StringComparison.Ordinal); at >= 0; at = body.IndexOf("text", at + 4, StringComparison.Ordinal))
			{
				// `context[`, `parserText.` and the like are other names.
				if (at > 0 && (char.IsLetterOrDigit(body[at - 1]) || body[at - 1] == '_'))
					continue;

				if (string.CompareOrdinal(body, at + 4, "[", 0, 1) == 0 ||
					string.CompareOrdinal(body, at + 4, ".Length", 0, 7) == 0 ||
					string.CompareOrdinal(body, at + 4, ".Slice(", 0, 7) == 0)
				{
					return true;
				}
			}

			return false;
		}

		/// <summary>
		/// Whether this writer renders a remembered rule's own method in a trace build, whose
		/// failures then go to the one place that remembers them (Machine.Memo.cs).
		/// </summary>
		internal bool Memoised;

		/// <summary>
		/// The frames of forwarding rules open where code is being written, innermost last: the
		/// rule's number and the local holding where it was entered. A trace build's only.
		/// </summary>
		readonly List<(int Rule, string At)> _frames = [];

		/// <summary>The frames open where the method this writer renders is called, which it does not close.</summary>
		List<int> _outer = [];

		int _frameLocals;

		/// <summary>Whether this writer renders a rule's own method in a trace build, and so reports its returns.</summary>
		bool Reports => machine.Tracing is not null && !_part && !_entry;

		/// <summary>
		/// What leaves this method refusing: <c>return -1;</c>, and in a trace build the frames
		/// open here closed first and the rule's own exit reported, or the way to the place a
		/// remembered rule's failures go.
		/// </summary>
		/// <remarks>
		/// Written at every return site rather than recovered from the text afterwards: a site
		/// knows which frames are open where it stands, and the text does not.
		/// </remarks>
		string Fails()
		{
			var given = GivenBack();

			// A failure past a push that is not given back here leaves it to the caller.
			if (_pushed && given.Length == 0)
				_failsPushed = true;

			// The trivia's own method counts itself out as it leaves (SeamRoot).
			if (SeamRoot)
				given = "failure.Seaming--; " + given;

			if (machine.Tracing is not { } tracing)
				return given.Length == 0 ? "return -1;" : $"{{ {given} return -1; }}";

			var leave = !Reports
				? "return -1;"
				: Memoised
					? "goto Failed;"
					: $"return Exited_DotGram({machine.TraceOf(owner)}, pos, -1);";

			if (_frames.Count == 0 && given.Length == 0)
				return leave;

			var closed = new System.Text.StringBuilder("{ ");

			if (given.Length > 0)
				closed.Append(given).Append(' ');

			for (var i = _frames.Count - 1; i >= 0; i--)
				closed.Append($"failure.Trace?.Exit({_frames[i].Rule}, {_frames[i].At}, -1); ");

			return closed.Append(leave).Append(" }").ToString();
		}

		/// <summary>What a failure here gives back before it leaves (<see cref="Fails"/>), or nothing.</summary>
		/// <remarks>
		/// What the rule pushed is given back by the rule's own body, past a push: not by a part,
		/// whose failure the turn or the choice around it puts back, and not by the entry, whose
		/// failure ends the parse.
		/// </remarks>
		string GivenBack()
		{
			return !_part && !_entry && _gathers && _pushed
				? string.Join(" ", machine.Carrier.GiveBackGathered(owner, "rb"))
				: "";
		}

		/// <summary>What leaves this method having read to <paramref name="end"/>.</summary>
		string Succeeds(string end)
		{
			var leave = Reports
				? $"return Exited_DotGram({machine.TraceOf(owner)}, pos, {end});"
				: $"return {end};";

			return SeamRoot ? $"{{ failure.Seaming--; {leave} }}" : leave;
		}

		/// <summary>The rules of the frames open here, those of the caller first.</summary>
		List<int> Open()
		{
			var open = new List<int>(_outer);

			foreach (var (rule, _) in _frames)
				open.Add(rule);

			return open;
		}

		/// <summary>
		/// The frames a node stands for that are not open already, outermost first: a call
		/// under a choice that is framed by the same rule is framed only by what lies between.
		/// </summary>
		List<int> Unopened(Node node)
		{
			var chain = machine.Tracing!.FramesOf(node);

			if (chain.Count == 0)
				return [];

			var ids  = chain.Select(machine.TraceOf).ToList();
			var open = Open();

			for (var skip = Math.Min(open.Count, ids.Count); skip > 0; skip--)
			{
				var same = true;

				for (var i = 0; i < skip && same; i++)
					same = open[open.Count - skip + i] == ids[i];

				if (same)
					return ids.Skip(skip).ToList();
			}

			return ids;
		}

		/// <summary>
		/// A call whose part is the call alone, framed by the forwarding rules it stands for: the
		/// frames entered as its position is handed in and left as its end is handed back.
		/// </summary>
		string Framed(Node.Call call, string reader, string strength)
		{
			List<int> frames = machine.Tracing is null ? [] : Unopened(call);
			var entered      = "p";

			foreach (var rule in frames)
				entered = $"Entered_DotGram({rule}, {entered})";

			var framed = $"{reader}({entered}{strength})";

			for (var i = frames.Count - 1; i >= 0; i--)
				framed = $"Exited_DotGram({frames[i]}, p, {framed})";

			return framed;
		}

		/// <param name="loaded">
		/// Whether <c>c</c> already holds <c>text[p]</c> and the position is known to be in
		/// bounds — true right after a choice's dispatch, and carried only as far as
		/// nothing has consumed. What it saves is what every alternative of a dispatched
		/// choice used to do over again: its own bounds check and its own read of the
		/// character the switch had just read.
		/// </param>
		/// <remarks>
		/// In a trace build a node a collapsed forwarding rule stood for is framed by that rule:
		/// entered before it, left after it where it reads, and left at every return inside it
		/// where it refuses (<see cref="Fails"/>). What is emitted between is what it always was.
		/// </remarks>
		void Emit(Writer code, Node node, FollowSets.Continuation following, bool loaded = false)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
			{
				DeepStack.Run(() =>
				{
					Emit(code, node, following, loaded);

					return true;
				});

				return;
			}

			List<int> frames = machine.Tracing is null ? [] : Unopened(node);

			foreach (var rule in frames)
			{
				var at = $"tf{_frameLocals++}";

				code.Line($"var {at} = p;");
				code.Line($"failure.Trace?.Enter({rule}, p);");
				_frames.Add((rule, at));
			}

			EmitInside(code, node, following, loaded);

			for (var i = 0; i < frames.Count; i++)
			{
				var (rule, at) = _frames[_frames.Count - 1];

				code.Line($"failure.Trace?.Exit({rule}, {at}, p);");
				_frames.RemoveAt(_frames.Count - 1);
			}
		}

		void EmitInside(Writer code, Node node, FollowSets.Continuation following, bool loaded)
		{
			// Whatever is written from here, the guard written before it is no longer the last thing written.
			_guardLast = false;

			// An alternative of a rule written with binding powers is entered only at a
			// strength it allows. Refused without a word: what could not be entered here was
			// never expected here, and the alternatives after it still can be.
			if (machine._owners.TryGetValue(node, out var climbs) &&
				_graph.Climbing.TryGetValue(climbs, out var levels) &&
				levels.TryGetValue(node, out var level))
			{
				// And not above the ceiling the turn before left: an operator its operand would
				// have taken, and gave back, is not this loop's to take (§4.3.1).
				code.Line(_ceils ? $"if ({level} < power || {level} >= ceiling)" : $"if ({level} < power)");
				code.Then(Fails());
				code.Line();
			}

			switch (node)
			{
				case Node.Empty:
					break;

				// Two tokens with nothing between them (`~`): over kinds the next has to begin
				// where the last ended, which the token positions say; over characters there
				// is nothing between two characters to begin with.
				case Node.Glue:
				{
					var apart = machine.OverKinds ? machine.Unglued(_glued) : null;

					_glued = null;

					if (apart is not null)
					{
						using (code.Block($"if ({apart})"))
						{
							Refused(code, Expected(node, 0, () => new TerminalSite { Items = Said(machine.ReaderDisplays(node)) }));
						}
					}

					break;
				}

				case Node.Literal(var text) { IgnoreCase: var folded }:
					EmitLiteral(code, node, text, folded, loaded);
					break;

				case Node.Element element:
					EmitElement(code, element, loaded);
					break;

				// What follows a part is the parts after it, and past the last of them
				// whatever follows the sequence — read backwards, which is the only order
				// in which that is known.
				case Node.Sequence(var parts):
				{
					var follows = new FollowSets.Continuation[parts.Count];
					var next    = following;

					for (var i = parts.Count - 1; i >= 0; i--)
					{
						follows[i] = next;
						next       = FollowSets.Precedes(parts[i], next, _graph, machine._seam);
					}

					// The token the dispatch read is still in hand past a look, which moves
					// nothing: the part after it is the first to consume, and reads as if it
					// had been first.
					var still = loaded;

					for (var i = 0; i < parts.Count; i++)
					{
						// A repetition marked `recover` tries what follows it at every boundary
						// (§8.2), so it reads what follows it too, and the sequence ends there.
						if (Recovering(parts[i]) is (Node.Repeat recovering, RecoveryRead read) && read.Continuation.Count > 0)
						{
							EmitRecovering(code, recovering, read, following);

							// A guard the sequence ends with was written inside the repetition's own blocks.
							_guardLast = false;

							break;
						}

						// A repetition that stops at one character is told what follows that character,
						// for the turn that begins with it (Determinism.NeverGivesBackPast).
						if ((parts[i] is Node.Repeat one ? one : parts[i] is Node.Capture(_, Node.Repeat held) ? held : null) is { } stopped &&
							i + 1 < parts.Count &&
							parts[i + 1] is Node.Literal { IgnoreCase: false, Text: { Length: 1 } stop })
							_stopAfter = (stopped, stop[0], follows[i + 1]);

						if (i == 0 && _sealsLead)
							code.Line("var sl = ways.Cursor;");

						// A choice the look after it keeps from going on into a word may be a choice of
						// words, which its dispatch reads through a table (Machine.Words).
						_wordLook = i + 1 < parts.Count && parts[i] is Node.Choice { Selection: null } && parts[i + 1] is Node.Lookahead { IsPositive: false } look
							? look
							: null;

						// A guard handed text alone, and the one token that has to follow it: a quiet
						// reading asks for the token first, and for the guard only where it is there
						// (TokenFirst).
						if (parts[i] is Node.Guard unasked && i + 1 < parts.Count &&
							parts[i + 1] is Node.Literal { IgnoreCase: false, Text: { Length: 1 } token } &&
							TokenFirst(unasked))
						{
							using (code.Block($"if (failure.Quiet && ({machine.RawPast("p")} || {CSharpEmitter.Differs(machine.ReadAt("p"), token[0], false)}))"))
							{
								code.Line(Refusal(Wanted.None));
								code.Line(Fails());
							}
						}

						// And where what has to follow it is one of a few tokens, or a rule only a few
						// tokens begin: the same question, asked as a door asks it (Door). What may
						// read nothing, or begin with anything, is not asked for; nor what many tokens
						// begin, an operand say, where the token is there nearly every time and the
						// question was only one more to ask before the guard (FewBegin).
						else if (parts[i] is Node.Guard before && i + 1 < parts.Count && TokenFirst(before) &&
							Doorway([parts[i + 1]]) is { } doorway && FewBegin(doorway) &&
							Door([parts[i + 1]]) is { } begun)
						{
							var door = $"open{_doors++}";

							using (code.Block("if (failure.Quiet)"))
							{
								code.Line($"var {door} = {machine.RawWithin("p")};");
								code.Line();

								using (code.Block($"if ({door})"))
								{
									code.Line($"c = {machine.ReadAt("p")};");
									code.Line($"{door} = {begun};");
								}

								code.Line();

								using (code.Block($"if (!{door})"))
								{
									code.Line(Refusal(Wanted.None));
									code.Line(Fails());
								}
							}
						}

						// A `~` over kinds is asked about the item it joins (Machine.Unglued).
						if (parts[i] is Node.Glue && i + 1 < parts.Count && machine.OverKinds)
							_glued = parts[i + 1];

						Emit(code, parts[i], follows[i], still);

						_wordLook = null;

						// Where the value begins, for a reading that begins where it is told: the entry
						// reads the trivia at the position it was handed and the rule after it, and this
						// is between the two (§6.3) — and what the trivia decided is sealed there (SealLead).
						if (i == 0 && _sealsLead)
						{
							code.Line("ways.Seal(sl);");
							_sealsLead = false;
						}

						if (i == 0 && _leadMark is { } mark)
						{
							code.Line(mark);
							_leadMark = null;
						}

						// And where it ends, for a whole input: between the rule and the trivia after it.
						else if (i == 1 && _trailMark is { } trail)
						{
							code.Line(trail);
							_trailMark = null;
						}

						_stopAfter = null;
						still = still && parts[i] is Node.Lookahead or Node.Empty;
					}

					break;
				}

				case Node.Choice { Selection: { } selection } choice:
					EmitSelection(code, choice, selection, following);
					break;

				case Node.Choice(var alternatives):
					EmitChoice(code, alternatives, following);
					break;

				case Node.Repeat repeat:
					EmitRepeat(code, repeat, following);
					break;

				case Node.Call(var called, _):
					EmitCall(code, node, called);
					break;

				case Node.Lookahead(var positive, var inside):
					EmitLookahead(code, node, positive, inside, loaded);
					break;

				case Node.Capture(_, var held):
					EmitCapture(code, node, held, following, loaded);
					break;

				// A look at the character behind, which reads into `c`: where the token in
				// hand was in `c`, it is put back after.
				case Node.Behind(var boundary):
				{
					var name = Expected(node, 0, () => new TerminalSite { Items = Said(machine.ReaderDisplays(node)) });

					_character = true;

					using (code.Block("if (p > 0)"))
					{
						code.Line($"c = {machine.ReadAt("p - 1")};");
						code.Line();

						using (code.Block($"if ({CSharpEmitter.Test(boundary, machine.Tabulate)})"))
							Refused(code, name);

						if (loaded)
						{
							code.Line();
							code.Line($"c = {machine.ReadAt("p")};");
						}
					}

					break;
				}

				// Which parsers keep this alternative was answered while they were generated.
				case Node.Reading(var readings):
					using (code.Block($"if (((0x{readings:X}UL >> parserReading) & 1UL) == 0UL)"))
					{
						code.Line(Refusal(Wanted.None));
						code.Line(Fails());
					}

					break;

				// A recognizer the author wrote, handed the position by reference: it says
				// yes or no, and where it said no is where it left the position.
				case Node.External external:
					using (code.Block($"if (!{machine.ExternalCall(external, "p")})"))
					{
						code.Line(Refusal(Wanted.None));
						code.Line(Fails());
					}

					break;

				case Node.Atomic(var kept):
					EmitAtomic(code, kept, following, loaded);
					break;

				case Node.Guard guard:
					EmitGuard(code, guard, loaded ? _guardRefuses : null);
					_guardLast = true;
					break;

				// A mark is a record of its own: it goes with the log wherever the log is put
				// back, which is the whole of what an abandoned reading owes it (§7.8).
				case Node.Marked(var marked, var text):
				{
					var site = machine.MarkSite(text);

					Carried(code, machine.Carrier.Mark(-1, site));
					Emit(code, marked, following, loaded);
					Carried(code, machine.Carrier.Mark(-2, site));

					break;
				}

				// Where what was read ends with a guard, the record is written straight after it, in
				// the block the guard is in, and may take a run the guard was handed (_guardRuns).
				case Node.Construct(var built, _):
					Emit(code, built, following, loaded);
					EmitRecord(code, machine._constructs[node], _guardLast);
					break;

				case Node.Bind(var binding, var bound, _):
					EmitBind(code, binding, bound, following, loaded);
					break;

				case Node.Same(var binding, _):
					EmitSame(code, node, binding);
					break;

				case Node.Counted counted:
					EmitCounted(code, counted, following);
					break;

				default:
					throw new InvalidOperationException(
						$"{node.GetType().Name} passed CanRead and the reader has no statement for it.");
			}

			// An alternative of a climbing rule, read: what it read last says what the next turn
			// may take. Written where it ends and nowhere before, so that an alternative that
			// fails part way leaves the ceiling as the turn found it for the next to be checked
			// against. A base that leaves none has nothing to say: there was none before it.
			if (_ceils && machine.CeilingAfter(node) is { } after &&
				machine._owners.TryGetValue(node, out var alternativeOf) && ReferenceEquals(alternativeOf, owner) &&
				(after != "int.MaxValue" || _graph.Climbing[owner].ContainsKey(node)))
			{
				code.Line($"ceiled = {after};");
			}

			// A guard stays the last thing written through the sequences it ends, which write their
			// parts one after another in one block, and through nothing else: any other node may
			// have written it inside a block of its own, which has closed by now.
			if (node is not (Node.Guard or Node.Sequence))
				_guardLast = false;
		}

		/// <summary>
		/// <c>$q: X</c>: where the body began and where it ended, in the two locals a run of
		/// text is kept in — as a text capture is kept, with no member to hand them to.
		/// </summary>
		/// <remarks>
		/// Written again by every reading that reaches it, so a reading given back and read
		/// again leaves what the last one bound: nothing has to be put back. A binding nothing
		/// reads is its body and no locals.
		/// </remarks>
		void EmitBind(Writer code, TextBinding binding, Node bound, FollowSets.Continuation following, bool loaded)
		{
			var slot = machine.BindingSlot(owner, binding);

			if (!ReadAnywhere.Contains(slot))
			{
				Emit(code, bound, following, loaded);

				return;
			}

			code.Line($"a{slot} = p;");
			Emit(code, bound, following, loaded);
			code.Line($"b{slot} = p;");

			_kept.Add(slot);
		}

		/// <summary>
		/// <c>$q</c>: the items the binding recorded, compared ordinally with those at the
		/// position and read past. Refused where they differ or the input ends first.
		/// </summary>
		void EmitSame(Writer code, Node node, TextBinding binding)
		{
			var slot = machine.BindingSlot(owner, binding);
			var name = Expected(node, 0, () => new TerminalSite { Items = Said(machine.ReaderDisplays(node)) });

			using (code.Block($"if (!{machine.SameText()}(text, p, a{slot}, b{slot}))"))
				Refused(code, name);

			code.Line($"p += b{slot} - a{slot};");
		}

		/// <summary>
		/// <c>X{#q}</c>, <c>X{#q,}</c>, <c>X{n,#q}</c>: the loop of a repetition, with each
		/// length read once where the count is reached.
		/// </summary>
		/// <remarks>
		/// A count is never taken to be settled the way a repetition is proved to be: nothing
		/// knows its bounds before the parse, so every turn past the fewest is one a failure
		/// after it may ask back — except where both bounds are the one length, and there is
		/// only one number of turns.
		/// </remarks>
		void EmitCounted(Writer code, Node.Counted counted, FollowSets.Continuation following)
		{
			if (!_tape)
				throw new InvalidOperationException("A count over a bound length passed CanRead over kinds.");

			var (body, min, max) = counted;

			var inside = following.Map(one => new FollowSets.Continuation(
				FirstSets.Of(body, _graph).Or(one.Plain),
				one.AfterSeam));

			// `{#q}` is one length, read once.
			var settled = max is not null && SameBound(min, max);
			var least   = Bound(code, min, floor: true);
			var most    = max is null ? null : settled && least is not null ? least : Bound(code, max, floor: false);

			if (analyzing && !settled)
				machine.OpeningCount(owner, counted);

			_stopping = counted;

			if (machine.RunTest(body) is { } test)
			{
				Site(counted, 0, () => new DoorSite { Begins = FirstSets.Of(body, _graph).Ranges, PastFewest = true, Scanned = true });
				EmitRun(code, body, test, least, most, settled);
			}
			else
				EmitTurns(code, body, null, least, most, inside, settled);

			_stopping = null;
		}

		/// <summary>
		/// A count's bound as C#: a number as written, and a length as a local holding it,
		/// declared here — where the count is reached — and read by the loop after.
		/// </summary>
		/// <param name="floor">Whether this is the fewest, which is no bound at all where it is the number 0.</param>
		string? Bound(Writer code, CountBound bound, bool floor)
		{
			switch (bound)
			{
				case CountBound.Items(var count):
					return floor && count == 0 ? null : Number(count);

				case CountBound.Length(var binding, _):
				{
					var slot   = machine.BindingSlot(owner, binding);
					var length = $"n{_lengths++}";

					code.Line($"var {length} = b{slot} - a{slot};");

					return length;
				}

				default:
					throw new InvalidOperationException($"A count bound the reader does not know: {bound}.");
			}
		}

		/// <summary>Whether two bounds of a count are the same number or the same binding's length.</summary>
		static bool SameBound(CountBound one, CountBound other)
		{
			return (one, other) switch
			{
				(CountBound.Items(var a), CountBound.Items(var b))             => a == b,
				(CountBound.Length(var a, _), CountBound.Length(var b, _)) => ReferenceEquals(a, b),
				_                                                              => false,
			};
		}

		/// <summary>The lengths a count has read into locals, which name them.</summary>
		int _lengths;

		/// <summary>A number as C# writes it.</summary>
		static string Number(int value)
		{
			return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
		}

		/// <summary>What the rule keeps of what it read: a record it names, or the text.</summary>
		void EmitCapture(
			Writer code, Node capture, Node held, FollowSets.Continuation following, bool loaded = false)
		{
			// Slots are numbered across the whole machine and members are numbered inside
			// one rule, so the rule's first slot is where the two meet (Machine.Direct.cs).
			var slot   = machine._captureSlots[capture] - machine._captureOffsets[owner];
			var member = machine.MemberOfSlot(owner, slot);

			if (member is null)
			{
				Emit(code, held, following, loaded);

				return;
			}

			// A capture nothing reads — `v: Primary => @(v)` hands the operand up through
			// the register, and its local was written on every reading and read on none
			// — is the reading and no local: a frame of eight references nothing reads is
			// eight words zeroed on every call, and the value expression primary of SQL
			// had exactly that.
			if (member.Shape is MemberShape.Text or MemberShape.Record && !ReadAnywhere.Contains(slot))
			{
				Emit(code, held, following, loaded);

				return;
			}

			switch (member.Shape)
			{
				case MemberShape.Text:
				{
					// A rule that hands back the text it captured is read for where it stood alone (HandsBackText).
					var reading = machine._readAsText;

					machine._readAsText = member.Member.Rule is null ? null : held as Node.Call;
					code.Line($"a{slot} = p;");
					Emit(code, held, following, loaded);
					code.Line($"b{slot} = p;");
					machine._readAsText = reading;
					break;
				}

				case MemberShape.Record:
					// A slot a guard names, on a carrier that holds what a construction threw: the
					// first exception raised while this value was read is the one held at the count
					// the journal stood at before — a reading given up inside cut the journal back,
					// so one raised and still held is one that stands (_flagged,
					// ValueCarrier.GuardAsks). Each capture writes its own place, as the tape builds
					// the value the slot holds and nothing it held before: an earlier capture's place
					// may name a held exception that was cut away with its reading and another
					// raised at the same count since.
					if (_flagged.Contains(slot))
					{
						var before = $"cf{_snapshots++}";

						code.Line($"var {before} = faults;");
						Emit(code, held, following, loaded);
						code.Line($"r{slot} = {machine.LastRead(RuleOfSlot(slot))};");
						code.Line($"r{slot}f = faults > {before} ? {before} : -1;");

						break;
					}

					Emit(code, held, following, loaded);
					code.Line($"r{slot} = {machine.LastRead(RuleOfSlot(slot))};");
					break;

				// What a repetition gathers is pushed as it goes and collected when the
				// record is written: the pushes are on the tape, which every method of the
				// rule shares, so nothing has to be handed between them.
				case MemberShape.Pieces:
					code.Line($"a{slot} = p;");
					Emit(code, held, following, loaded);
					Carried(code, machine.Carrier.PushText(slot, $"a{slot}", "p"));
					_pushed = true;
					break;

				case MemberShape.Records:
					Emit(code, held, following, loaded);
					Carried(code, member.Member.Element is null
						? machine.Carrier.PushRecord(slot, RuleOfSlot(slot))
						: machine.Carrier.PushTagged(slot));
					_pushed = true;
					break;

				default:
					throw new InvalidOperationException(
						$"A {member.Shape} capture passed CanRead and the reader cannot keep it.");
			}

			if (member.Shape != MemberShape.Records)
				_kept.Add(slot);
		}

		/// <summary>The slots some record or guard of the rule reads, wherever it stands.</summary>
		HashSet<int> ReadAnywhere => _readAnywhere ??= Elsewhere(new Node.Empty());

		HashSet<int>? _readAnywhere;

		/// <summary>Where the rule's pushes begin: this method's own mark in the body, the handed one in a part.</summary>
		string Refs => _part && _gathers ? "refs" : "rb";

		/// <summary>
		/// The one of a member's slots that was written: the same name in two alternatives is
		/// one member with a slot per alternative, and the record takes whichever is set.
		/// </summary>
		static string First(string test, string take, IReadOnlyList<int> slots)
		{
			if (slots.Count == 1)
				return $"{take}{slots[0]}";

			var chain = "-1";

			for (var i = slots.Count - 1; i >= 0; i--)
				chain = $"{test}{slots[i]} >= 0 ? {take}{slots[i]} : {chain}";

			return $"({chain})";
		}

		/// <summary>The rule's record: which arm wrote it, and each member the factory names.</summary>
		/// <param name="guarded">
		/// Whether a guard is the last thing written before the record, in the block the record
		/// is written in: what it was handed of a gathered member still stands, and the record
		/// takes it (<see cref="_guardRuns"/>).
		/// </param>
		void EmitRecord(Writer code, int factory, bool guarded = false)
		{
			// An alternative that only hands its operand up writes no record of its own, and
			// the operand's is the value: for a folded rule that is what the step after it
			// builds on, so the local still moves.
			if (factory >= 0 && machine.ForwardsInPlace(owner, factory))
			{
				if (_folds)
					Carried(code, machine.Carrier.Accumulated(owner));

				return;
			}

			_records = true;

			Carried(code, machine.Carrier.Begin(
				owner, factory,
				_positions ? (_part ? "start" : "pos") : null,
				_positions ? "p" : null));

			// A fold step's first member is the value so far, and each of the rest is the
			// one thing the step captured (§4.3).
			if (machine.IsStep(owner, factory))
				Carried(code, machine.Carrier.PutAccumulator());

			foreach (var member in machine.DirectMembers(owner, factory))
				Carried(code, member.Shape switch
				{
					MemberShape.Text    => machine.Carrier.PutText(
						member, First("a", "a", member.Slots), First("a", "b", member.Slots),
						_guardTexts.TryGetValue(member.Member.Name, out var cut) ? cut : null),
					MemberShape.Pieces  => machine.Carrier.Collect(member, Refs, true),
					MemberShape.Records => machine.Carrier.Collect(
						member, Refs, member.Member.Element is not null,
						guarded && _guardRuns.TryGetValue(member.Member.Name, out var run) ? run : null),
					_                   => machine.Carrier.PutRecord(
						member, machine.Carrier.FirstRecord(member.Slots, member.Member.Rule!)),
				});

			var built = machine.Carrier.End("rb");

			if (!_folds)
			{
				Carried(code, built);
				return;
			}

			var accumulated = machine.Carrier.Accumulated(owner);
			var merged      = MergeIntoAccumulated(built, accumulated);

			if (merged is not null)
			{
				Carried(code, merged);
				return;
			}

			Carried(code, built);
			Carried(code, accumulated);
		}

		/// <summary>
		/// Where a fold step's own record ends in a plain "<c>into = expr;</c>" and the carrier's
		/// <see cref="ValueCarrier.Accumulated"/> would only copy that same local into
		/// <c>fold</c> right after ("<c>fold = into;</c>"), the two are written as one chained
		/// assignment instead ("<c>fold = into = expr;</c>"): <c>into</c> — the type's shared
		/// "last" register (Machine.Carrier.cs, <c>Register</c>) — still ends the turn holding
		/// what it read, current for whatever else reads it, and <c>fold</c> still gets the same
		/// value, but the emitter no longer writes the value into a local Roslyn compiles, only
		/// to copy it nowhere else the very next line.
		/// </summary>
		/// <remarks>
		/// A record wrapped for <c>Unbuilding</c> ("<c>if (unbuilt == 0) into = expr; else { … }</c>")
		/// keeps its own two lines: merging inside a conditional's single statement risks
		/// misreading the wrapper for a shape it is not, and the two-line form there was never
		/// the copy this exists to remove (Accumulated only ever runs when the record was built,
		/// so the "then" branch is the only one asking, and the plain shape below already covers
		/// every grammar measured so far).
		/// </remarks>
		static string? MergeIntoAccumulated(string built, string accumulated)
		{
			if (accumulated.Length == 0 || !built.EndsWith(";", StringComparison.Ordinal) || built.Contains("if (unbuilt"))
				return null;

			var eq = built.IndexOf(" = ", StringComparison.Ordinal);
			if (eq < 0)
				return null;

			var target = built.Substring(0, eq);

			// The exact shape base Carrier.Accumulated produces (Machine.Carrier.cs) for this
			// same target; a carrier override with different text (Tape's own, which reads a
			// log rather than a bare local) is left with its own two lines, unmerged.
			if (accumulated != $"fold = {target};")
				return null;

			var expr = built.Substring(eq + 3, built.Length - eq - 3 - 1);

			return $"fold = {target} = {expr};";
		}

		readonly HashSet<int> _kept = [];

		void EmitLiteral(Writer code, Node node, string text, bool folded, bool loaded = false)
		{
			if (text.Length == 0)
				return;

			// One of a run, or the last of it, which refuses for the run: named, and recorded by none of them.
			// A place of its own, apart from the literal's where it stands alone: what follows the choice
			// decides whether there is a run, so one literal can be both in one reader (RunMemberSite).
			var quiet   = _closing is not null || ReferenceEquals(node, _quiet);
			var name    = quiet
				? Expected(node, 0, () => new RunMemberSite { Items = Said(machine.ReaderDisplays(node)), Records = false })
				: Expected(node, 0, () => new TerminalSite { Items = Said(machine.ReaderDisplays(node)) });
			var closing = _closing;
			var run     = _closingRun;

			_closing    = null;
			_closingRun = null;

			// A literal of a run records nothing of its own, and the last of them refuses for
			// the run (RefusedRun).
			if (closing is not null || ReferenceEquals(node, _quiet))
			{
				var mismatch = text.Length == 1
					? $"{machine.ReadAt("p")} != {CSharpEmitter.Char(text[0])}"
					: machine.BufferedBytes
					? $"!text.Matches(p, {Quoted(text)})"
					: $"!global::System.MemoryExtensions.SequenceEqual(text.Slice(p, {text.Length}), {Spanned(text)})";

				using (code.Block($"if ({machine.LacksRoom(text.Length, text, folded)} || {mismatch})"))
				{
					if (closing is not null)
						RefusedRun(code, node, closing, run!);
					else
						code.Line(Fails());
				}

				code.Line($"p += {text.Length};");

				return;
			}

			if (text.Length == 1)
			{
				// The token the dispatch read is the one this wants, and is in a register:
				// there is nothing to bound and nothing to read. And where the case label that
				// brought the reading here admits nothing but this token, there is nothing to
				// test either — the switch was the test.
				if (loaded && Chosen(FirstSets.Of(node, _graph)))
				{
					code.Line($"p += {text.Length};");

					return;
				}

				var test = CSharpEmitter.Differs(loaded ? "c" : machine.ReadAt("p"), text[0], folded);
				var room = loaded ? "" : $"{machine.RawPast("p")} || ";

				if (loaded)
					_character = true;

				using (code.Block($"if ({room}{test})"))
					Refused(code, name);

				code.Line($"p += {text.Length};");

				return;
			}

			// Bytes compare with a literal written in characters one by one, which the buffer does
			// where it holds them (byte literals are case-sensitive values below 256).
			// A span made and dropped inside the one comparison: nothing fills between (the span
			// contract at Machine.Cut). An ASCII literal is read from one slice, as the engine
			// does (Machine.CompileUnguarded); beyond ASCII each character is tested for what it
			// accepts, with the characters in place.
			var comparison = machine.BufferedBytes
				? $"!text.Matches(p, {Quoted(text)})"
				: folded && !Ascii(text)
				? string.Join(" || ", text.Select((one, i) => CSharpEmitter.Differs(machine.ReadAt(i == 0 ? "p" : $"p + {i}"), one, true)))
				: folded
				? machine.FoldedDiffers($"text.Slice(p, {text.Length})", text)
				: $"!global::System.MemoryExtensions.SequenceEqual(text.Slice(p, {text.Length}), {Spanned(text)})";

			// As the engine answers, so that the renderings of one grammar name one place: a
			// character that does not fit is refused where it is, the literal's matching beginning
			// read on the failing branch alone (Machine.Sharpen); and so is one where the input
			// ends inside the literal, which is refused at the end, as input that ran out, only
			// where every character there agrees (§7.5).
			using (code.Block($"if ({machine.LacksRoom(text.Length, text, folded)})"))
			{
				machine.Reached(code, text, folded, machine.Quiets ? "!failure.Quiet" : "", "true");

				Refused(code, name);
			}

			using (code.Block($"if ({comparison})"))
			{
				Sharpened(code, text, folded);
				Refused(code, name);
			}

			code.Line($"p += {text.Length};");
		}

		/// <summary>The texts of the run the literal being written closes, where it closes one.</summary>
		List<string>? _closing;

		/// <summary>The literals of the run <see cref="_closing"/> names, as nodes.</summary>
		IReadOnlyList<Node>? _closingRun;

		/// <summary>The literal this part is, where it is one of a run and so records nothing.</summary>
		Node? _quiet;

		/// <summary>Whether alternative <paramref name="at"/> is one of the run <paramref name="closing"/> names.</summary>
		static bool Quiet(List<string>? closing, IReadOnlyList<Node> alternatives, int at)
		{
			return closing is not null && at >= alternatives.Count - closing.Count;
		}

		/// <summary>
		/// The texts of the alternatives that end a choice, where they are two or more literals
		/// never come back to — the run the engine compiles as one (Machine.CompileLiterals).
		/// </summary>
		List<string>? Closing(IReadOnlyList<Node> alternatives, FollowSets.Continuation following)
		{
			var run = LiteralRun(alternatives, alternatives.Count - 1, following.Taught.Plain);

			if (run == 0)
				return null;

			var texts = new List<string>(run);

			foreach (var node in alternatives.Skip(alternatives.Count - run))
				if (node is Node.Literal(var text))
					texts.Add(text);

			return texts;
		}

		/// <summary>
		/// The refusal of a run of literals, written where the last of them has failed: at the
		/// deepest character any of them agreed with, naming the ones still agreeing there,
		/// as the engine places it. The literals themselves record nothing (<see cref="_quiet"/>),
		/// so what the message says, and in what order, is what the engine's does.
		/// </summary>
		/// <param name="run">The literals of the run, whose places it names: those still agreeing where it refused.</param>
		void RefusedRun(Writer code, Node last, List<string> texts, IReadOnlyList<Node> run)
		{
			var displays = texts.Select(text => machine.Display(new Node.Literal(text))).ToList();
			var all      = Expected(last, 0, () => new RunSite { Items = Said(displays) }, named: run);
			var shared   = texts[0];

			foreach (var text in texts)
			{
				var common = 0;

				while (common < shared.Length && common < text.Length && shared[common] == text[common])
					common++;

				shared = shared.Substring(0, common);
			}

			// Input that ends inside what they all begin with is walked as the rest is: the walk
			// reads only what the input holds, and stops at the end where they all agree there.
			// Where it is not recorded, as a single literal's: ran out at the beginning.
			if (shared.Length > 1)
				using (code.Block($"if ({machine.LacksRoom(shared.Length, shared)})"))
					machine.Reached(code, shared, false, null, "true");

			var narrowed = $"narrowed{_calls++}";

			// Where the reader says refusals by the rule, the walk narrows the code of the places still agreeing, each
			// literal's place standing for its text.
			if (machine.SaysByRule)
			{
				var facts  = machine.RefusalPlaces();
				var places = run.Count == texts.Count
					? run.Select(node => facts.Of(machine._graph, node)?.ID ?? -1).ToList()
					: null;

				code.Line($"var {narrowed} = {all.Code};");

				if (machine.Quiets)
					code.Line("if (!failure.Quiet)");

				code.Then(places is null || places.Contains(-1)
					? $"p = {machine.Sharpening(texts, displays, [])}(text, p);"
					: $"p = {machine.Sharpening(texts, displays, places)}(text, p, ref {narrowed});");
				code.Line(Refusal(all with { Code = narrowed }));
				code.Line(Fails());

				return;
			}

			machine._expectedUsed.Add(all.Set);

			code.Line($"string[]? {narrowed} = {all.Set};");

			if (machine.Quiets)
				code.Line("if (!failure.Quiet)");

			code.Then($"p = {machine.Sharpening(texts, displays)}(text, p, ref {narrowed});");
			code.Line(Refusal(all with { Set = narrowed }));
			code.Line(Fails());
		}

		/// <summary>
		/// Moves <c>p</c> to the character of <paramref name="text"/> that did not fit, on a branch
		/// already refusing — and only where the refusal is recorded: a quiet one is not read.
		/// </summary>
		void Sharpened(Writer code, string text, bool folded)
		{
			// The helper folds as ordinal folding does for an ASCII literal; one beyond ASCII is
			// rare enough to have its ladder written out, testing what each character accepts.
			if (folded && !Ascii(text))
			{
				if (machine.Quiets)
				{
					using (code.Block("if (!failure.Quiet)"))
						machine.Sharpen(code, text, true);
				}
				else
				{
					machine.Sharpen(code, text, true);
				}

				return;
			}

			if (machine.Quiets)
				code.Line("if (!failure.Quiet)");

			var step = $"p = {machine.Agreeing()}(text, p, {Quoted(text)}, {(folded ? "true" : "false")});";

			if (machine.Quiets)
				code.Then(step);
			else
				code.Line(step);
		}

		/// <summary>
		/// Whether every token the enclosing switch could have chosen this group by is one the
		/// set admits — so that a test against the set, made on that token, could only pass.
		/// </summary>
		bool Chosen(FirstSets.First admits)
		{
			return _dispatched is { } chosen && chosen.IsKnown && admits.IsKnown && admits.Covers(chosen);
		}

		void EmitElement(Writer code, Node.Element element, bool loaded = false)
		{
			var name  = Expected(element, 0, () => new TerminalSite { Items = Said(machine.ReaderDisplays(element)) });
			var first = FirstSets.Of(element, _graph);

			_character = true;

			if (!loaded)
			{
				using (code.Block($"if ({machine.RawPast("p")})"))
					Refused(code, name);

				code.Line($"c = {machine.ReadAt("p")};");
			}

			var test = CSharpEmitter.Test(element, machine.Tabulate);

			// Not where the case label that brought the reading here admits nothing the
			// element would refuse: the switch was the test.
			if (!string.Equals(test, "true", StringComparison.Ordinal) && !(loaded && Chosen(first)))
				using (code.Block($"if (!({test}))"))
					Refused(code, name);

			code.Line("p++;");
		}

		/// <summary>
		/// A call of a rule that reads one lexeme, refused where it read nothing, said by its name over what it
		/// recorded there (docs/syntax.md §7.5): `Name` and not `['a'..'z']`. What it recorded is told from what
		/// was recorded here before the call as a choice's set said over its call is (Refuse_DotGram_Named, as
		/// Refuse_DotGram_Over). Writes what is kept before the call, and hands back what records the name after
		/// it, which <paramref name="result"/> answers; null where the call is not said so.
		/// </summary>
		/// <remarks>
		/// Not where a choice says its own set over the call (_refuseWith), which names the rule already; not for a
		/// rule that says its own refusal, whose words are the whole answer; not inside the trivia, which names
		/// nothing; and not the entry's own call of the rule it publishes, which nothing called: what it refused is
		/// said by what its body wanted. Asked of every call alike, a turn's of a repetition among them: said only
		/// where a call stood alone, the turn of <c>Row*</c> named what <c>Row</c> began with, where the engine
		/// named <c>Row</c>.
		/// </remarks>
		/// <returns>
		/// The line that keeps what was recorded before the call, to be written right before it, and what writes
		/// the record after it; null where the call is not said by its name.
		/// </returns>
		(string Before, Action After)? Lexeme(Writer code, Node call, RuleSymbol called, string result)
		{
			var lexeme = _refuseWith is null && call is Node.Call { Arguments.Count: 0 } && machine.SaysOf(called) is null &&
				Seamed is null && !(_entry && ReferenceEquals(called, owner)) && machine.ReadsOneLexeme(called)
					? Expected(call, 0, () => new LexemeSite { Items = Said(machine.LexemeSaid(call, called)) })
					: (Wanted?)null;

			// A reader that says refusals by the rule names the call where it leaves it (Entered).
			if (lexeme is null || machine.SaysByRule)
				return null;

			var stood = $"n{result}";

			// Nothing named here before the call, the furthest refusal short of here or naming nothing yet, is -1:
			// all that is named here after it is the call's. The quiet reading names nothing, and asks nothing of
			// what is recorded: it is the reading every input pays for, and a refusal is read again to be said.
			var before =
				$"var {stood} = {(machine.Quiets ? "failure.Quiet || " : "")}failure.Position < p ? -1 : TiedHere_DotGram(ref failure);";

			return (before, () =>
			{
				machine._expectedUsed.Add(lexeme.Value.Set);
				code.Line(
					$"if ({result} < 0 && failure.Position == p{(machine.Quiets ? " && !failure.Quiet" : "")}) " +
					$"{Refusing}_Named{(machine.OverKinds ? "Kinds" : "")}(ref failure, p, {lexeme.Value.Set}, {stood}, " +
					$"{(machine.SpeaksWithin(called) ? "true" : "false")});");
			});
		}

		/// <summary>
		/// What a reader that says refusals by the rule tells the recorder around a call (<see cref="SaysByRule"/>), as
		/// the lines written before and after it, given the call's result; null where it tells nothing.
		/// </summary>
		/// <remarks>
		/// <para>
		/// A call of a rule that reads one lexeme, with no lexeme around it, opens the lexeme's scope: where the lexeme
		/// matched and ended, what it recorded at its end and before it is not said; where it refused, its scope closes. A
		/// call inside a lexeme opens none, and a call the trivia makes is no lexeme's (<see cref="RefusalPlaces.Scopes"/>).
		/// </para>
		/// <para>
		/// A call of a lexeme, or of a rule with words of its own, that refused having read nothing, where its insides
		/// recorded nothing further than where it began, is named instead of them: by the lexeme's name, or by the rule's
		/// words, which stand back for words its insides said there. The entry's own call of a rule with words says them
		/// at a place of its own (<see cref="RefusalPlaces.Tops"/>); any other call of the entry's opens and names nothing.
		/// </para>
		/// <para>
		/// A call of a rule that can begin nothing records what it refused, which places the refusal, and names none of it;
		/// the entry's own call is not one, and what its rule refused is said.
		/// </para>
		/// </remarks>
		(Func<string, string> Before, Func<string, string> After)? Around(Node call, RuleSymbol called, bool own)
		{
			if (!machine.SaysByRule || call is not Node.Call { Arguments.Count: 0 } || Seamed is not null)
				return null;

			var facts = machine.RefusalPlaces();
			var node  = machine._graph.Original(call);
			var opens = !own && facts.Scopes.TryGetValue(node, out var scope) && scope is LexemeScope.Opens or LexemeScope.Both;
			var quiet = !own && facts.BeginNothing.Contains(called);
			var name  = Wanted.None;

			if (machine.SaysOf(called) is { } spoken)
				name = Expected(call, 0, () => new MessageSite { Items = Said([Spoken(spoken)]) });
			else if (!own && machine.ReadsOneLexeme(called) && facts.Of(machine._graph, call) is { Kind: RefusalPlaceKind.Lexeme } &&
				!(facts.Scopes.TryGetValue(node, out var told) && told == LexemeScope.None))
				name = Expected(call, 0, () => new LexemeSite { Items = Said(machine.LexemeSaid(call, called)) });

			if (!opens && !quiet && name.Code == "-1")
				return null;

			if (name.Code != "-1")
				machine.SaidPlaces.Used = true;

			var opened = opens ? "true" : "false";

			return (
				result => $"var m{result} = Enter_DotGram(ref failure, {opened}, {(quiet ? "true" : "false")}, out var o{result});",
				result => $"Left_DotGram(ref failure, o{result}, m{result}, p, {result}, {name.Code}, {(quiet ? "true" : "false")});");
		}

		/// <summary>
		/// <see cref="Around"/> as one expression, for a call written where a statement cannot stand (a part that is one
		/// call, <see cref="Called"/>): the recorder is told the call begins, the call is made, and the recorder is told how
		/// it answered, which the expression answers.
		/// </summary>
		string Bracketed(Node.Call call, string expression)
		{
			if (Around(call, call.Rule, own: false) is not { } around)
				return expression;

			var result = $"b{_calls++}";
			var before = around.Before(result);
			var after  = around.After(result);

			// `var mX = Enter_DotGram(ref failure, opens, quiet, out var oX);` and `Left_DotGram(ref failure, oX, mX, p, X, place, quiet);`
			// become one call whose arguments are read in order: the mark and the scope first, then the call.
			var enter = before.Substring(before.IndexOf("Enter_DotGram(", StringComparison.Ordinal)).TrimEnd(';');
			var left  = after.Substring("Left_DotGram(ref failure, ".Length).TrimEnd(';', ')');
			var parts = left.Split([", "], StringSplitOptions.None);

			// parts: oX, mX, p, X, place, quiet
			return $"Called_DotGram(ref failure, {enter}, o{result}, p, {expression}, {parts[4]}, {parts[5]})";
		}

		/// <summary>What a guard that said no records: the guard, named as the weakest item.</summary>
		Wanted GuardWanted(Node.Guard guard)
		{
			if (!machine.SaysByRule)
				return new Wanted(machine.GuardRefusal(guard), "-1");

			return machine.RefusalPlaces().Of(machine._graph, guard) is { } place ? Wanted.Of(place.ID) : Wanted.None;
		}

		void EmitCall(Writer code, Node call, RuleSymbol called)
		{
			var result = $"q{_calls++}";

			// The strength the operand is read at: what `<<` or `>>` recorded against this
			// call, everything where nothing was recorded, and for the entry's own call of
			// the rule it reads through, whatever the entry was asked.
			var strength = _entry && ReferenceEquals(called, owner) && _graph.Climbing.ContainsKey(called)
				? ", power"
				: machine.DirectStrengthOf(call, called);

			// Where the value this call reads is built otherwise than the reading around it
			// is — nobody asks for it, or a guard asks for it inside a reading nobody asks the
			// value of — the carrier says so around the call (Demand). Not around the entry's
			// own call of the rule it reads through: that call is the reading, and what the
			// reading asks of its value was decided by the entry that began it (Failure.Unasked).
			var around = call is Node.Call asked && !(_entry && ReferenceEquals(called, owner))
				? machine.Carrier.AroundCall(owner, asked, result)
				: null;

			if (around is { } before)
				code.Line(before.Before);

			// A rule that has a scanner is scanned first, and read by its method only where the method's records are
			// wanted (Machine.ScanFirst): in the quiet reading where the scan refused; in the reading that records, of a
			// rule the engine scans first, where it refused or matched short of where it read to, and of any other rule
			// always. What follows, down to the refusal, is then that method's reading as it always was, written inside
			// the test of what the scan answered; and what it keeps before the call, it keeps only there.
			var own     = _entry && ReferenceEquals(called, owner);
			var first   = machine.ScansFirst(called) && Seamed is null && !own;
			var reached = first ? $"r{result}" : null;
			var scan    = around is null && strength.Length == 0 && call is Node.Call { Arguments.Count: 0 } && !own &&
				Seamed is null && (first || machine.Quiets) && !(machine.SaysByRule && !machine.Quiets)
					? machine.ScanFirst(called, reached)
					: null;

			if (scan is not null)
				code.Line(first ? $"var {result} = {scan};" : $"var {result} = failure.Quiet ? {scan} : -1;");

			// A scan that matched short of where it read to is taken by the quiet reading, whose only record is how
			// far it got, and not by the reading that records, which says what the method wanted further in.
			// Where the reader says refusals by the rule, the reading that records reads the method wherever it is: what the
			// method recorded on its way, where it stopped, is said, and a scan that matched names nothing.
			var readPast = machine.SaysByRule && scan is not null && first
				? " || !failure.Quiet"
				: reached is not null && scan is not null && scan.Contains($"out var {reached}", StringComparison.Ordinal)
				? $" || {reached} > {result}{(machine.Quiets ? " && !failure.Quiet" : "")}"
				: "";
			var scanned = scan is null ? null : code.Block($"if ({result} < 0{readPast})");

			// What was recorded here before the call, for a refusal said over the call's own
			// (Refuse_DotGram_Over): nothing where the furthest refusal stood short of here, and
			// otherwise how many sets had tied here, those after them being the call's.
			var stood = _refuseWith is { } refusing && _refuseOver is { } over && over.Set != refusing.Set ? $"f{result}" : null;

			if (stood is not null)
				code.Line($"var {stood} = failure.Position < p ? -1 : failure.ExpectedMore?.Count ?? 0;");

			// A rule that reads one lexeme, refused where it read nothing, is said by its name over
			// what it recorded there (docs/syntax.md §7.5): `Name` and not `['a'..'z']`. What it
			// recorded is told from what was recorded here before the call as a choice's set said
			// over its call is (Refuse_DotGram_Named, as Refuse_DotGram_Over). Not where a choice says its own set over the
			// call (_refuseWith), which names the rule already; not for a rule that says its own
			// refusal, whose words are the whole answer; not inside the trivia, which names nothing; and not
			// the entry's own call of the rule it publishes, which nothing called: what it refused is said
			// by what its body wanted.
			var lexeme = Lexeme(code, call, called, result);

			if (lexeme is { } naming)
				code.Line(naming.Before);

			// A rule the engine scans first (ScansFirst) gives back what a call of it that matched recorded no
			// further than where it ended: what it would have taken next is said by what reads after it. What is
			// kept is three numbers (Refuse_DotGram_Gave): where the furthest refusal stood, where the input had run
			// out, and how many sets tied there (-1 for none named) — not the sets, so that a call that moved the
			// furthest refusal on and then gives it back leaves nothing named where it stood before.
			var kept = first ? $"k{result}" : null;

			if (kept is not null)
				Site(call, 0, static () => new GaveSite());

			// A reader that says refusals by the rule gives back nothing a matched call recorded: the scope the call opens,
			// where it is a lexeme's outermost, drops what it recorded at its end and before it (Entered). Its entry still
			// keeps the guard a call that gives back is read under (Machine.ReadsAgainGuarded).
			if (machine.SaysByRule && kept is not null)
			{
				if (machine.Quiets && strength.Length == 0)
					machine.ReadsAgainGuarded = true;

				kept = null;
			}

			// What a reader that says refusals by the rule tells the recorder around the call, and how it names it.
			var entered = Around(call, called, own);

			// The quiet reading gives nothing back. It is the reading every input pays for, and what it would give
			// back moves only how far it got, which only a refused input's recording reading reads (Failure.Doors);
			// that reading is read once more as a guard, where the quiet one did get further (CSharpEmitter, Again). The
			// recording reading calls the rule through the one method of it that gives back (GivenOf).
			var given = kept is not null && machine.Quiets && strength.Length == 0;

			// A quiet reading whose scan refused does not ask the method after it: the method would refuse where the scan
			// did, having read the same text again, and all it would add is how far it got, which only lowers where the
			// reading that records begins to try its shut doors (Failure.Doors). Begun nearer, those doors say what they
			// said, as where the scan matched (ScanFirst). Asked again, a lexeme tried in order that refuses after
			// reading, a float before an integer, cost accepted input its text twice.
			var skips = scan is not null && machine.Quiets;

			// A call back into a rule the reading is still inside is one level more, taken before the call and
			// given back once it answers (Machine.CountsDepth).
			var level = machine.CountsLevel(owner, called);

			if (level)
				code.Line("if (this.depthLeft-- == 0) TooDeep_DotGram();");

			if (entered is { } entering)
				code.Line(entering.Before(result));

			if (given)
			{
				code.Line(
					$"{(scan is null ? "var " : "")}{result} = failure.Quiet ? {(skips ? "-1" : $"{machine.ReaderOf(called)}(p)")} : " +
					$"{machine.GivenOf(called)}(p);");
			}
			else
			{
				if (kept is not null)
					code.Line(
						$"var {kept}p = failure.Position; var {kept}o = failure.OutOfInput; " +
						$"var {kept}c = TiedHere_DotGram(ref failure);");

				var read = $"{machine.ReaderOf(called)}(p{strength})";

				code.Line(
					$"{(scan is null ? "var " : "")}{result} = {(skips ? $"failure.Quiet ? -1 : {read}" : read)};");

				// What the call recorded stands at p and after it; where the furthest refusal is short of p, it recorded
				// nothing.
				if (kept is not null)
					code.Line(
						$"if ({result} >= 0 && failure.Position <= {result} && failure.Position >= p) " +
						$"{Refusing}_Gave(ref failure, {kept}p, {kept}o, {kept}c);");
			}

			if (level)
				code.Line("this.depthLeft++;");

			if (entered is { } leaving)
				code.Line(leaving.After(result));

			lexeme?.After();

			if (around is { } after)
				code.Line(after.After);

			// What the rule says about its own refusal (§4's `on fail`), where the refusal is
			// the rule's own: it was entered here and read nothing, which is what the furthest
			// position not having passed this call says. A rule that got further in failed at
			// something it wanted, and what it wanted there is the better answer.
			if (machine.SaysOf(called) is { } spoken && !machine.SaysByRule)
			{
				var said = Expected(call, 0, () => new MessageSite { Items = Said([Spoken(spoken)]) }).Set;

				machine._expectedUsed.Add(said);

				// The quiet reading writes down how far it got here too (KeepsDoors): the reading
				// that records gets at least this far, recording the words or having got past them.
				var seamed = Seamed is { } gate ? $"({gate}) && " : "";

				code.Line(machine.KeepsDoors
					? $"if ({seamed}{result} < 0 && failure.Position <= p) Refused_DotGram(ref failure, p, {said});"
					: $"if ({seamed}{result} < 0 && failure.Position <= p{(machine.Quiets ? " && !failure.Quiet" : "")}) " +
						$"{Refusing}(ref failure, p, {said});");
			}

			if (_refuseWith is { } expected)
			{
				_refuseWith = null;

				using (code.Block($"if ({result} < 0)"))
				{
					if (_refuseOver is { } covered && covered.Set != expected.Set)
					{
						machine._expectedUsed.Add(expected.Set);
						machine._expectedUsed.Add(covered.Set);

						if (_refuseUnless is var (guard, without))
						{
							_refuseUnless = null;

							RefusedUnless(code, expected, guard, without, (covered.Set, stood!));
						}
						else
						{
							// Inside the trivia, recorded only where the input ran out (Seamed), as Refusal records.
							var covering = $"{Refusing}_Over(ref failure, p, {expected.Set}, {covered.Set}, {stood});";

							code.Line(Recording is { } recording ? $"if ({recording}) {covering}" : covering);
							code.Line(Fails());
						}
					}
					else if (_refuseUnless is var (guard, without))
					{
						_refuseUnless = null;

						RefusedUnless(code, expected, guard, without);
					}
					else
					{
						Refused(code, expected);
					}
				}

				_refuseOver = null;
			}
			else
			{
				code.Line($"if ({result} < 0) {Fails()}");
			}

			scanned?.Dispose();

			code.Line($"p = {result};");
		}

		int _calls;

		/// <summary>
		/// Alternatives in order: the one the token chooses where a token chooses, and one
		/// attempt after another where none does.
		/// </summary>
		/// <remarks>
		/// Where the choice dispatches, an alternative that fails is a choice that fails —
		/// no other could have matched here — so each is written where it stands and ends
		/// the reader. Where it does not, every alternative but the last becomes a method,
		/// because <c>-1</c> is how one tells its caller to try the next — or, where it is
		/// one call to a rule and nothing more, is that call, which answers the same way.
		/// </remarks>
		void EmitChoice(Writer code, IReadOnlyList<Node> alternatives, FollowSets.Continuation following)
		{
			// The look after this choice, where the sequence it stands in has one: this choice's alone.
			var look = _wordLook;

			_wordLook = null;

			if (alternatives.Count == 1)
			{
				Emit(code, alternatives[0], following);

				return;
			}

			// Decided for the whole choice whichever way it is read below — tried in order, by a switch
			// on its first character, past the seam — so that the plan says of every choice the readers
			// read whether it needs a way, and not only of those tried in order.
			if (machine.Plan is null)
				WritesAWay(alternatives, following);

			// Before the switch: a seam in front of every alternative puts its characters in
			// every first set, and a switch on them reads all the alternatives in one group, in
			// order, with a way into them.
			if (machine.PastTheSeam(alternatives) is { } seamed)
			{
				EmitSeamChain(code, alternatives, seamed, following);

				return;
			}

			if (machine.Dispatchable(alternatives, least: 2) is { } groups)
			{
				var widest = Widest(groups);
				var dispatch = Site(alternatives[0], alternatives.Count, () => new DispatchSite
				{
					Items   = Said(machine.ReaderPredicted(alternatives)),
					Begins  = [.. groups.Select(static group => group.Set.Ranges)],
					Members = Grouped(alternatives, groups.Select(static group => (IReadOnlyList<Node>)group.Members)),
					Called  = widest,
				}, named: alternatives);
				var name = Wanting(dispatch);

				// A group that is one alternative led by a guard is named in a refusal only where
				// its guard would let it read: tried in order, that alternative would have asked
				// and been told no, and said nothing. Asked on the way out only, where one such
				// group stands; with more, each would want its own set, and all are named.
				var asked = Asked(alternatives, groups);

				// The groups whose alternatives are all words are tried through a table of them, as
				// they would have been tried one after another (Machine.Words).
				var words  = asked is null && widest < 0 ? PlanWords(alternatives, groups, following, look) : null;
				var chosen = words is null ? null : $"wg{_calls++}";

				_character = true;

				using (code.Block($"if ({machine.RawPast("p")})"))
				{
					if (asked is { } past)
						RefusedUnless(code, name.PastEnd, past.Guard, past.Without.PastEnd);
					else
						Refused(code, name.PastEnd);
				}

				code.Line($"c = {machine.ReadAt("p")};");

				if (chosen is not null)
					code.Line($"var {chosen} = -1;");

				// The widest group is the one the jump table exists for: name its characters
				// and the compiler builds a table spanning them, an indirect branch the
				// processor guesses at. Where that group is one alternative whose reading
				// begins with a call, it needs no labels — the call tests the character
				// itself, and a character no group holds is a character that call refuses.
				// What is left is a handful of labels the compiler compares in a line.
				var apart = new PushedApart(this);

				using (code.Block("switch (c)"))
				{
					for (var g = 0; g < groups.Count; g++)
					{
						if (g == widest)
							continue;

						var group  = groups[g];
						var labels = "";

						foreach (var range in group.Set.Ranges)
							for (var one = range.From; ; one++)
							{
								labels += $"case {CSharpEmitter.Char(one)}: ";

								if (one == range.To)
									break;
							}

						code.Line(labels);

						// A group of words is where its words begin in the table.
						if (words is not null && words.Groups[g] >= 0)
						{
							using (code.Indent())
							{
								code.Line($"{chosen} = {words.Groups[g].ToString(CultureInfo.InvariantCulture)};");
								code.Line("break;");
							}

							continue;
						}

						using (code.Indent())
						using (code.Block(""))
						{
							// A group is what one token cannot tell apart. Reaching it is a
							// jump table; inside it there is nothing to tell the members
							// apart by, so they are tried in order — and a group that fails
							// fails the choice, no other group's first set holding the token
							// that chose this one.
							// A guard the group begins with refuses where the token was read, and
							// what the other groups would have taken there is what the choice
							// wanted: tried in order, their refusals would have said so.
							var refused = _guardRefuses;
							_guardRefuses = GuardRefuses(alternatives, group.Members);
							_dispatched = group.Set;
							apart.Next();
							EmitAmong(code, group.Members, following, loaded: true);
							_dispatched = null;
							_guardRefuses = refused;
							code.Line("break;");
						}
					}

					code.Line("default:");

					if (widest < 0)
					{
						using (code.Indent())
						{
							var tested = groups.SelectMany(static group => group.Set.Ranges);

							if (asked is { } other)
								RefusedUnless(code, name.NoneOf(tested), other.Guard, other.Without.NoneOf(tested));
							else
								Refused(code, name.NoneOf(tested));
						}
					}
					else
					{
						using (code.Indent())
						using (code.Block(""))
						{
							// The call that begins it answers for the characters no group
							// holds, and says so in its own words. The choice adds what it
							// wanted here, so that the message is no poorer than the one the
							// labels would have given: recorded at the position the call was
							// made from, it merges with the call's refusal where the call
							// refused there and is dropped where it read on.
							// And where the call refused right there, what it said is the widest
							// group's own first set, which the choice's set holds: said once, in
							// the choice's words, as the engine says it.
							// A reader that says refusals by the rule lets the call name what it names, and the choice adds
							// what the others begin with: nothing is said over the call.
							_refuseWith = AfterFailure(dispatch);
							_refuseOver = machine.SaysByRule ? null : Expected(alternatives[0], alternatives.Count, () => new OverSite
							{
								Items = Said(machine.ReaderPredicted(groups[widest].Members)),
							}, named: groups[widest].Members);
							_refuseUnless = asked;
							apart.Next();
							Emit(code, groups[widest].Members[0], following);
							_refuseWith = null;
							_refuseOver = null;
							_refuseUnless = null;
							code.Line("break;");
						}
					}
				}

				apart.Done();

				if (words is not null)
					EmitWords(code, words, chosen!);

				return;
			}

			if (machine.Chainable(alternatives) is { } chain)
			{
				EmitChain(code, alternatives, chain, following);

				return;
			}

			if (machine.SpansAKindTable(alternatives) &&
				machine.Dispatchable(alternatives, least: 2, named: Machine.KindTableSize) is { } wide &&
				machine.KindTable(wide) is { } table)
			{
				EmitGroupTable(code, alternatives, wide, table, following);

				return;
			}

			EmitAmong(code, alternatives, following);
		}

		/// <summary>
		/// Groups too wide for a switch to name their characters, found by a table: the switch is
		/// on the group the table gives, and inside a group its members are tried in order, as
		/// inside a group of the switch.
		/// </summary>
		/// <remarks>
		/// What a token path's choices among names are: `CAST (…)`, `a0` and `f(x)` begin with
		/// kinds that overlap, and all the kinds that are not reserved words begin a name. Tried in
		/// order, each alternative was a call that refused a token its first set does not hold.
		/// Found by the table, only the alternatives that can begin with the token are tried, and
		/// a token none of them begins with refuses the choice at once.
		/// </remarks>
		void EmitGroupTable(
			Writer code, IReadOnlyList<Node> alternatives, List<(FirstSets.First Set, List<Node> Members)> groups,
			(string Name, int From) table, FollowSets.Continuation following)
		{
			var name  = Expected(alternatives[0], alternatives.Count, () => new DispatchSite
			{
				Items   = Said(machine.ReaderPredicted(alternatives)),
				Begins  = [.. groups.Select(static group => group.Set.Ranges)],
				Members = Grouped(alternatives, groups.Select(static group => (IReadOnlyList<Node>)group.Members)),
			}, named: alternatives);
			var asked = Asked(alternatives, groups);

			_character = true;

			using (code.Block($"if ({machine.RawPast("p")})"))
				RefusedAsking(code, name.PastEnd, asked is { } end ? (end.Guard, end.Without.PastEnd) : null);

			code.Line($"c = {machine.ReadAt("p")};");

			// Two choices share a table where its bytes are the same, each from its own start.
			var at    = table.From == 0 ? "c" : $"c - {table.From}";
			var apart = new PushedApart(this);

			using (code.Block($"switch ((uint)({at}) < (uint){table.Name}.Length ? {table.Name}[{at}] : 0)"))
			{
				for (var g = 0; g < groups.Count; g++)
				{
					code.Line($"case {g + 1}:");

					using (code.Indent())
					using (code.Block(""))
					{
						var refused = _guardRefuses;
						_guardRefuses = GuardRefuses(alternatives, groups[g].Members);
						_dispatched   = groups[g].Set;
						apart.Next();
						EmitAmong(code, groups[g].Members, following, loaded: true);
						_dispatched   = null;
						_guardRefuses = refused;
						code.Line("break;");
					}
				}

				code.Line("default:");

				var tested = groups.SelectMany(static group => group.Set.Ranges);

				using (code.Indent())
					RefusedAsking(code, name.NoneOf(tested), asked is { } rest ? (rest.Guard, rest.Without.NoneOf(tested)) : null);
			}

			apart.Done();
		}

		/// <summary>
		/// The guard a dispatched choice asks before a refusal names the group it leads: where one
		/// group is a single alternative led by a guard, that guard, and what the choice wanted
		/// without it. Asked on the way out only; with more such groups, each would want its own
		/// set, and all are named.
		/// </summary>
		(Node.Guard Guard, Wanted Without)? Asked(
			IReadOnlyList<Node> alternatives, List<(FirstSets.First Set, List<Node> Members)> groups)
		{
			var guarded = groups.Where(one => one.Members.Count == 1 && LeadingGuard(one.Members[0]) is not null).ToList();

			return guarded.Count == 1
				? (LeadingGuard(guarded[0].Members[0])!, Expected(guarded[0].Members[0], 0, () => new UnguardedSite
				{
					Items = Said(machine.ReaderPredicted(alternatives.Where(one => !ReferenceEquals(one, guarded[0].Members[0])).ToList())),
				}, named: [.. alternatives.Where(one => !ReferenceEquals(one, guarded[0].Members[0]))]))
				: null;
		}

		/// <summary>The refusal of a dispatched choice, asking its guarded group's guard where there is one (<see cref="Asked"/>).</summary>
		void RefusedAsking(Writer code, Wanted name, (Node.Guard Guard, Wanted Without)? asked)
		{
			if (asked is { } one)
				RefusedUnless(code, name, one.Guard, one.Without);
			else
				Refused(code, name);
		}

		/// <summary>
		/// What a guard beginning a dispatched group refuses with: the first tokens of the other
		/// groups, which tried in order would have said what they wanted. Null where no member
		/// begins with a guard.
		/// </summary>
		Wanted? GuardRefuses(IReadOnlyList<Node> alternatives, List<Node> members)
		{
			return members.Any(LeadsWithGuard)
				? Expected(members[0], members.Count, () => new GuardedGroupSite
				{
					Items = Said(machine.ReaderPredicted(alternatives.Where(one => !members.Contains(one)).ToList())),
				}, named: [.. alternatives.Where(one => !members.Contains(one))])
				: (Wanted?)null;
		}

		/// <summary>
		/// Alternatives the first character tells apart, but too widely for a switch to name:
		/// a test for each but the widest, narrowest first, and the widest as what is left.
		/// </summary>
		/// <remarks>
		/// <para>
		/// <c>(Plain | Escape)*</c> with <c>Plain = [^ '"' | '\\']</c> is one comparison with
		/// <c>'\\'</c> a character, and not a test of the complement: the sets are disjoint, so a
		/// character that is not <c>'\\'</c> can only begin <c>Plain</c>, and <c>Plain</c> says
		/// itself what it does not take. Nothing is put on the tape, since no alternative but
		/// the one the character chose could have begun here — the way the ordered reading
		/// opened led nowhere.
		/// </para>
		/// <para>
		/// The widest is read as the switch's <c>default:</c> is read, where it begins with a
		/// call: the call refuses what it does not begin with, and the choice adds what it
		/// wanted. Otherwise it is tested like the others, and the choice refuses as one.
		/// </para>
		/// </remarks>
		/// <summary>
		/// Alternatives that all begin with the seam, told apart by the character after it: the
		/// seam read once to look, the position put back, and the alternative the character chose
		/// read whole (<see cref="Machine.PastTheSeam"/>).
		/// </summary>
		/// <remarks>
		/// A character no alternative begins with past the seam refuses the choice there, where
		/// each alternative in turn would have refused it after reading the same seam. Nothing is
		/// put on the tape: past the seam only one alternative can begin.
		/// </remarks>
		void EmitSeamChain(
			Writer code, IReadOnlyList<Node> alternatives, List<(FirstSets.First Set, Node Node)> chain,
			FollowSets.Continuation following)
		{
			var name  = Expected(alternatives[0], alternatives.Count, () => new DispatchSite
			{
				Items   = Said(machine.ReaderPredicted(alternatives)),
				Begins  = [.. chain.Select(static one => one.Set.Ranges)],
				Members = Grouped(alternatives, chain.Select(static one => (IReadOnlyList<Node>)[one.Node])),
				Seam    = true,
			}, named: alternatives);
			var began = $"k{_ways++}";

			code.Line($"var {began} = p;");

			// The seam alone, as the first part of any of them reads it.
			Emit(code, ((Node.Sequence)Machine.Bare(chain[0].Node)).Nodes[0], following);

			_character = true;

			using (code.Block($"if ({machine.RawPast("p")})"))
				Refused(code, name.PastEnd);

			code.Line($"c = {machine.ReadAt("p")};");

			var apart = new PushedApart(this);

			for (var i = 0; i < chain.Count; i++)
			{
				code.Line($"{(i == 0 ? "if" : "else if")} ({machine.RangesTest(chain[i].Set.Ranges, machine.Tabulate)})");

				using (code.Block(""))
				{
					code.Line($"p = {began};");
					apart.Next();
					Emit(code, chain[i].Node, following);
				}
			}

			apart.Done();

			code.Line("else");

			using (code.Block(""))
				Refused(code, name.NoneOf(chain.SelectMany(static one => one.Set.Ranges)));
		}

		void EmitChain(
			Writer code, IReadOnlyList<Node> alternatives, List<(FirstSets.First Set, Node Node)> chain,
			FollowSets.Continuation following)
		{
			// The widest is read by the call it begins with where that call tests the item itself.
			var site = Site(alternatives[0], alternatives.Count, () => new DispatchSite
			{
				Items   = Said(machine.ReaderPredicted(alternatives)),
				Begins  = [.. chain.Select(static one => one.Set.Ranges)],
				Members = Grouped(alternatives, chain.Select(static one => (IReadOnlyList<Node>)[one.Node])),
				Called  = Leads(chain[^1].Node) is { } leading && machine.Decidable(leading) is { Ends: false } ? chain.Count - 1 : -1,
			}, named: alternatives);
			var name = Wanting(site);

			_character = true;

			using (code.Block($"if ({machine.RawPast("p")})"))
				Refused(code, name.PastEnd);

			code.Line($"c = {machine.ReadAt("p")};");

			var apart = new PushedApart(this);

			for (var i = 0; i < chain.Count - 1; i++)
			{
				code.Line($"{(i == 0 ? "if" : "else if")} ({machine.RangesTest(chain[i].Set.Ranges, machine.Tabulate)})");

				using (code.Block(""))
				{
					_dispatched = chain[i].Set;
					apart.Next();
					Emit(code, chain[i].Node, following, loaded: true);
					_dispatched = null;
				}
			}

			var (widest, last) = chain[chain.Count - 1];

			code.Line("else");

			using (code.Block(""))
			{
				apart.Next();

				if (site.Called >= 0)
				{
					_refuseWith = AfterFailure(site);
					Emit(code, last, following);
					_refuseWith = null;
				}
				else
				{
					using (code.Block($"if (!({machine.RangesTest(widest.Ranges, machine.Tabulate)}))"))
						Refused(code, name.NoneOf(chain.SelectMany(static one => one.Set.Ranges)));

					_dispatched = widest;
					Emit(code, last, following, loaded: true);
					_dispatched = null;
				}
			}

			apart.Done();
		}

		/// <summary>
		/// The group to write as <c>default:</c>: the widest, where its one alternative is
		/// read by a call before anything else is read at all.
		/// </summary>
		/// <remarks>
		/// Soundness is the call's. A character reaching <c>default:</c> begins no
		/// alternative, so it begins neither this one nor — the call being first and reading
		/// something — the rule the call names, which therefore refuses it. Anything that
		/// could match before the call, a look for one, would leave that argument short.
		/// </remarks>
		int Widest(List<(FirstSets.First Set, List<Node> Members)> groups)
		{
			var found = -1;
			var width = 0;

			for (var i = 0; i < groups.Count; i++)
			{
				var wide = 0;

				foreach (var range in groups[i].Set.Ranges)
					wide += range.To - range.From + 1;

				if (wide > width)
				{
					found = i;
					width = wide;
				}
			}

			return found >= 0 && groups[found].Members.Count == 1 &&
				Leads(groups[found].Members[0]) is { } call &&
				machine.Decidable(call) is { Ends: false }
					? found
					: -1;
		}

		/// <summary>The call a part reads before it reads anything else, where it is one.</summary>
		static Node.Call? Leads(Node part)
		{
			while (true)
				switch (part)
				{
					case Node.Call call:
						return call;

					case Node.Capture(_, var held):
						part = held;
						break;

					case Node.Construct(var built, _):
						part = built;
						break;

					case Node.Sequence(var parts) when parts.Count > 0:
						part = parts[0];
						break;

					default:
						return null;
				}
		}

		/// <summary>
		/// What the next call is to record when it refuses, over what the rule it names
		/// recorded: set while the group written as <c>default:</c> is being written.
		/// </summary>
		/// <summary>The line an entry writes between the trivia it begins with and its rule.</summary>
		string? _leadMark;

		public void MarkLead(string line)
		{
			_leadMark = line;
		}

		/// <summary>The line a whole entry writes between its rule and the trivia after it.</summary>
		string? _trailMark;

		public void MarkTrail(string line)
		{
			_trailMark = line;
		}

		bool _sealsLead;

		/// <summary>Seals what the first part of the entry's sequence, the trivia, decided (§6.3).</summary>
		public void SealLead()
		{
			_sealsLead = true;
		}

		Wanted? _refuseWith;

		/// <summary>The call's own first set beside <see cref="_refuseWith"/>, which that one holds.</summary>
		Wanted? _refuseOver;

		/// <summary>A repetition about to be written, the one character after it, and what follows that.</summary>
		(Node.Repeat Repeat, char Stop, FollowSets.Continuation Beyond)? _stopAfter;

		/// <summary>
		/// Alternatives with nothing to tell them apart by: one attempt after another.
		/// </summary>
		/// <remarks>
		/// Each but the last is a method, so that its failure is a number rather than a
		/// jump out of the middle of this one. Called at the top of a choice nothing can
		/// dispatch, and inside a group of one that can.
		/// </remarks>
		/// <summary>
		/// The token the enclosing <c>switch</c> chose this group by, while the group is being
		/// written: an alternative whose first test admits exactly those tokens has nothing to
		/// test, the case label having done it.
		/// </summary>
		FirstSets.First? _dispatched;

		void EmitAmong(
			Writer code, IReadOnlyList<Node> alternatives, FollowSets.Continuation following, bool loaded = false)
		{
			if (alternatives.Count == 1)
			{
				Emit(code, alternatives[0], following, loaded);

				return;
			}

			var tried = $"q{_calls++}";

			// Whether c holds the token in hand, and what it is known to be one of where that is
			// known: the alternatives' quiet doors below test it, and need not where it can only pass.
			var inHand = loaded;
			var known  = loaded ? _dispatched : null;

			// Where the token in hand can begin none of the alternatives, the choice is
			// refused here and as one thing — the expectation the rendering beside this one
			// reports — rather than alternative by alternative, each recording its own
			// refusal at the same place and the message listing them all.
			// Not where the case label that brought the reading here admits nothing the door
			// would refuse: the switch was the door.
			if (alternatives[alternatives.Count - 1] is not Node.Empty &&
				Doorway(alternatives) is { } gate && !(loaded && Chosen(gate)))
			{
				var whole = Expected(alternatives[0], alternatives.Count, () => new PredictedSite { Items = Said(machine.ReaderPredicted(alternatives)), Begins = gate.Ranges }, named: alternatives);

				if (!loaded)
				{
					using (code.Block($"if ({machine.RawPast("p")})"))
						Refused(code, whole.PastEnd);

					code.Line($"c = {machine.ReadAt("p")};");
					code.Line();
				}

				_character = true;

				using (code.Block($"if (!({machine.RangesTest(gate.Ranges, machine.Tabulate)}))"))
					Refused(code, whole.NoneOf(gate.Ranges));

				code.Line();

				inHand = true;
				known  = gate;
			}

			// A choice that is one run of text, where no shorter text can be wanted by what
			// follows (LiteralRun, PrefixSettled), has nothing to come back to on the tape
			// either: it is tried in order below and opens no way, as the engine compiles it.
			// `eol` is that choice wherever what follows it cannot begin with '\n'. And so is a
			// choice none of whose alternatives can hold where another held (Exclusive):
			// `(eol | ?=eof)`, whose lookahead cannot hold where `eol` read a character. And a
			// run of text the engine's run does not take (SettledText): texts built from, and
			// texts that ignore case.
			if (_tape && WritesAWay(alternatives, following))
			{
				if (analyzing)
					machine.OpeningChoice(owner, alternatives, following);

				EmitChoiceOverCharacters(code, alternatives, tried, following);

				return;
			}

			// Tried in order from here on, with no way of the choice: one that fails is not asked for
			// its other readings and hands the place to the next as the tape stands, which is what the
			// places are told by (Machine.Doom.Apart.cs).
			if (analyzing)
				machine.TriedInOrder(alternatives);

			// An optional is a choice whose last alternative is nothing, and trying the
			// others where the token in hand cannot begin any of them is a refusal for
			// each — recorded, and on a tie between them allocated — for a reading that was
			// always going to be the empty one. So the token is looked at first, which is
			// the door the rendering beside this one has always had.
			var door = alternatives[alternatives.Count - 1] is Node.Empty
				? Door(alternatives.Take(alternatives.Count - 1))
				: null;

			IDisposable? opened = null;

			if (door is not null)
			{
				// A door that does not open is still what the rule wanted here, and says so
				// — the rendering beside this one records the first test of the alternative
				// it did not take, and a message that leaves it out is a worse message —
				// but it is a note and not a failure: the reading goes on with nothing.
				var wanted = Expected(alternatives[0], alternatives.Count, () => new OptionalSite
				{
					Items  = Said(machine.ReaderPredicted(alternatives.Take(alternatives.Count - 1).ToList())),
					Noted  = true,
					Begins = Doorway(alternatives.Take(alternatives.Count - 1))!.Ranges,
				}, named: [.. alternatives.Take(alternatives.Count - 1)]);

				if (!loaded)
				{
					code.Line($"if ({machine.RawPast("p")})");
					code.Then(Noted(wanted.PastEnd));
					code.Line("else");

					var outer = code.Block("");

					code.Line($"c = {machine.ReadAt("p")};");
					code.Line();
					code.Line($"if (!({door}))");
					code.Then(Noted(wanted.NoneOf(Doorway(alternatives.Take(alternatives.Count - 1))!.Ranges)));
					code.Line("else");

					opened = new Both(outer, code.Block(""));
				}
				else
				{
					code.Line($"if (!({door}))");
					code.Then(Noted(wanted.NoneOf(Doorway(alternatives.Take(alternatives.Count - 1))!.Ranges)));
					code.Line("else");

					opened = code.Block("");
				}

				inHand = true;
				known  = Doorway(alternatives.Take(alternatives.Count - 1));
			}

			// Where the last alternatives are all text, the last of them refuses for all of
			// them where they have all failed (RefusedRun).
			var closing = Closing(alternatives, following);
			var apart   = new PushedApart(this);
			var shut    = QuietDoors(alternatives, known);

			if (Array.Exists(shut, static test => test is not null))
			{
				if (!inHand)
				{
					var open = $"open{_doors++}";

					code.Line($"var {open} = {machine.RawWithin("p")};");
					code.Line();

					using (code.Block($"if ({open})"))
						code.Line($"c = {machine.ReadAt("p")};");

					code.Line();

					for (var i = 0; i < shut.Length; i++)
						if (shut[i] is { } test)
							shut[i] = $"{open} && ({test})";
				}

				if (shut[0] is not null)
					code.Line($"var {tried} = -1;");
			}

			for (var i = 0; i < alternatives.Count - 1; i++)
			{
				apart.Next();

				var (part, undo, _, leaves) = Called(alternatives[i], following, Quiet(closing, alternatives, i));

				// The first attempt is made, where its door lets it; each after it, only where the
				// one before failed.
				var admit = shut[i] is { } can ? Admitted(can, alternatives[i]) : null;
				var guard = (i == 0, admit) switch
				{
					(true, null)  => null,
					(true, _)     => $"if ({admit})",
					(false, null) => $"if ({tried} < 0)",
					_             => $"if ({tried} < 0 && ({admit}))",
				};

				using (guard is null ? null : code.Block(guard))
				{
					// What an alternative that failed wrote is not the rule's: what it
					// pushed, the record written after it would collect, and what it
					// logged would size the value tables.
					var back   = _gathers || _logs ? _ways++ : -1;
					var marks  = new List<string>();
					var unwind = new List<string>();

					// Only where the alternative may leave one pushed (Called).
					if (_gathers && back >= 0 && leaves)
					{
						marks.AddRange(machine.Carrier.MarkGathered(owner, $"rr{back}"));
						unwind.AddRange(machine.Carrier.UnwindGathered(owner, $"rr{back}"));
					}

					if (_logs && back >= 0)
					{
						marks.AddRange(machine.Carrier.MarkRecords($"lm{back}"));
						unwind.AddRange(machine.Carrier.UnwindRecords($"lm{back}"));
					}

					if (undo.Length > 0)
						unwind.Add(undo);

					foreach (var line in marks)
						code.Line(line);

					if (marks.Count > 0)
						code.Line();

					// Inside the earlier alternative of a flagged choice, a success of the rule kept for it is worth storing (Machine.Memo.cs).
					var (raised, restored) = Pending(alternatives[i]);

					foreach (var line in raised)
						code.Line(line);

					code.Line(i == 0 && shut[0] is null ? $"var {tried} = {part};" : $"{tried} = {part};");

					foreach (var line in restored)
						code.Line(line);

					if (unwind.Count > 0)
					{
						code.Line();

						using (code.Block($"if ({tried} < 0)"))
						{
							foreach (var line in unwind)
								code.Line(line);
						}
					}
				}
			}

			using (code.Block($"if ({tried} < 0)"))
			{
				// The one written in place, and the only one that can still use the token
				// the dispatch read: what came before it was a method, which reads its own.
				_closing    = closing;
				_closingRun = closing is null ? null : alternatives.Skip(alternatives.Count - closing.Count).ToList();
				apart.Next();
				Emit(code, alternatives[alternatives.Count - 1], following, loaded);
				_closing    = null;
				_closingRun = null;

				code.Line($"{tried} = p;");
			}

			apart.Done();

			code.Line($"p = {tried};");

			opened?.Dispose();
		}

		/// <summary>How many flagged alternatives this reader has counted around, for the names of their saved counts.</summary>
		int _pendings;

		/// <summary>
		/// The lines that raise, and put back, the counts of the rules kept for the choices a part is
		/// the earlier alternative of, around the part's call (Machine.Memo.cs); none where it is no
		/// such alternative, or the reader keeps every success anyway. Noted while the readers are
		/// first rendered, so that an alternative read in place rather than called is known before
		/// any reader is written.
		/// </summary>
		(List<string> Raised, List<string> Restored) Pending(Node alternative)
		{
			var raised   = new List<string>();
			var restored = new List<string>();

			if (!machine.IsPending(alternative))
				return (raised, restored);

			machine.Wrapped(alternative);

			if (!machine.KeepsPending)
				return (raised, restored);

			foreach (var cell in machine.Pending(alternative))
			{
				var saved = $"kp{_pendings++}";
				var count = Machine.PendingOf(cell);

				raised.Add($"var {saved} = {count}; {count} = {saved} + 1;");
				restored.Add($"{count} = {saved};");
			}

			return (raised, restored);
		}

		/// <summary>Two blocks, closed in the order they were opened in reverse.</summary>
		sealed class Both(IDisposable outer, IDisposable inner) : IDisposable
		{
			public void Dispose()
			{
				inner.Dispose();
				outer.Dispose();
			}
		}

		/// <summary>
		/// The test that the token in hand can begin one of the alternatives, or null where
		/// the first sets cannot say.
		/// </summary>
		string? Door(IEnumerable<Node> alternatives)
		{
			if (Doorway(alternatives) is not { } whole)
				return null;

			_character = true;

			return machine.RangesTest(whole.Ranges, machine.Tabulate);
		}

		/// <summary>
		/// For each alternative of a choice tried in order but the last, the test that the token
		/// in hand can begin it, which the quiet reading asks before it calls the alternative;
		/// null where there is none to ask.
		/// </summary>
		/// <remarks>
		/// <para>
		/// A call that cannot begin with the token in hand refuses where it stands, and that is
		/// all it does — in the SQL grammars, a fifth to a half of the calls a reader makes. The
		/// quiet reading keeps only how far it got, and the choice goes on from the same place:
		/// the parse either reads on or fails at a test at or past it that does run, so leaving
		/// the call out changes nothing it answers. The reading that records makes every call as
		/// before, and so says every refusal as before — except below where the quiet reading got
		/// (<see cref="FromTheQuiet"/>), where what it would say is wiped when the furthest
		/// refusal moves on. This is the door a repetition's turn already has.
		/// </para>
		/// <para>
		/// Not for an alternative the first sets cannot decide, nor where the token is already
		/// known to be one it can begin with (the case label or the door above it said so), nor
		/// where it runs code of the host before its first item
		/// (<see cref="Machine.RunsCodeBeforeItsFirstItem"/>): a guard is called as often as it
		/// was. Not in a trace build, whose sink is told every reading as it was.
		/// </para>
		/// </remarks>
		string?[] QuietDoors(IReadOnlyList<Node> alternatives, FirstSets.First? known)
		{
			var tests = new string?[alternatives.Count - 1];

			if (!machine.Quiets || machine.Tracing is not null)
				return tests;

			for (var i = 0; i < tests.Length; i++)
			{
				if (machine.Decidable(alternatives[i]) is not { Ends: false } first)
					continue;

				if (known is { IsKnown: true } && first.IsKnown && first.Covers(known))
					continue;

				if (OpensToAll(first))
					continue;

				if (machine.RunsCodeBeforeItsFirstItem(alternatives[i]))
					continue;

				// A call of a rule that is a token or a few is written into the caller by the JIT,
				// and what it begins with is the test the door would ask again.
				if (Bare(alternatives[i]) is { } bare && machine.Trivial(bare.Rule))
					continue;

				// Nor before the first alternative where what it may begin with is too wide for a
				// few comparisons (Tabulated): a name, mostly, which is what stands there as often
				// as not, so that the door is a lookup paid on the common path, and a method the JIT
				// wrote into its caller grows past what it will (T-SQL's `NamePartName`, +2 % on
				// every statement).
				if (i == 0 && first.Ranges.Count >= Tabulated)
					continue;

				_character = true;
				tests[i]   = machine.RangesTest(first.Ranges, machine.Tabulate);
			}

			return tests;
		}

		/// <summary>
		/// Whether a door on these tokens would open to every token there is — `any`, whose look is
		/// `eof` — and so is no door: a test asked for nothing.
		/// </summary>
		static bool OpensToAll(FirstSets.First first)
		{
			return first.Ranges is [{ From: '\0', To: '\uFFFF' }];
		}

		/// <summary>
		/// Whether an alternative behind a quiet door (<see cref="QuietDoors"/>) is called: where
		/// the token in hand can begin it, and in the reading that records — from where the quiet
		/// reading got, where that is kept.
		/// </summary>
		string Admitted(string test, Node alternative)
		{
			return FromTheQuiet(alternative)
				? $"({test}) || (!failure.Quiet && p >= failure.Doors)"
				: $"({test}) || !failure.Quiet";
		}

		/// <summary>The tokens that can begin one of the alternatives, or null where the first sets cannot say.</summary>
		FirstSets.First? Doorway(IEnumerable<Node> alternatives)
		{
			FirstSets.First? whole = null;

			foreach (var alternative in alternatives)
			{
				if (machine.Decidable(alternative) is not { Ends: false } first)
					return null;

				whole = whole is null ? first : whole.Or(first);
			}

			return whole;
		}

		/// <summary>
		/// A choice over characters: which alternative was taken is on the tape, so that a
		/// failure after the choice can come back and ask for the next one.
		/// </summary>
		/// <remarks>
		/// The first reading opens a way standing at the first alternative and reaching to
		/// the last; a reading that is a replay finds the way already there and takes what
		/// it says. An alternative that fails where it stands moves the way on itself, so
		/// the run continues into the next without the tape having to be asked again.
		/// </remarks>
		void EmitChoiceOverCharacters(
			Writer code, IReadOnlyList<Node> alternatives, string tried, FollowSets.Continuation following)
		{
			var way  = $"w{_ways}";
			var took = $"d{_ways++}";

			// Both branches below set the way, so it is declared without a value.
			code.Line($"int {way};");
			code.Line($"var {took} = 0;");

			using (code.Block("if (ways.Cursor < ways.Count)"))
			{
				code.Line($"{way}  = ways.Cursor;");
				code.Line($"{took} = ways.Items[{way} * 2];");
				code.Line("ways.Cursor++;");
			}

			code.Line("else");

			using (code.Block(""))
				code.Line($"{way} = {Opening($"0, {alternatives.Count - 1}")};");

			code.Line();
			code.Line($"var {tried} = -1;");

			// Where the last alternatives are all text, they refuse together once they have all
			// failed (RefusedRun).
			var closing = Closing(alternatives, following);
			var apart   = new PushedApart(this);

			for (var i = 0; i < alternatives.Count; i++)
			{
				using (code.Block($"if ({tried} < 0 && {took} <= {i})"))
				{
					// An alternative is asked for every reading it has before the choice
					// moves on. Without this the way the choice stands on is spent while a
					// run inside the alternative still had a shorter reading to give, and
					// that reading becomes unreachable: the tape says the choice has moved
					// past the alternative it was in.
					var segment = _ways++;

					code.Line($"var s{segment}  = ways.Cursor;");
					foreach (var line in machine.Carrier.MarkRecords($"lm{segment}"))
						code.Line(line);

					apart.Next();

					var (call, undo, opens, leaves) = Called(alternatives[i], following, Quiet(closing, alternatives, i));

					// Asked of the alternative once it is written; a loop that defers puts the
					// gathered members back after an attempt that stood, too.
					var gathered = leaves || opens && Defers(RetrySite.Alternative, noting: false);

					if (gathered)
						foreach (var line in machine.Carrier.MarkGathered(owner, $"rr{segment}"))
							code.Line(line);
					code.Line();

					if (analyzing)
						machine.NoteRetrySite(owner, alternatives[i]);

					if (opens)
					{
						var defers  = Defers(RetrySite.Alternative);
						var restore = Restore(segment, undo, gathered);

						// Declared here and not with the mark above: whether there is a loop to
						// read it is known only once the alternative has been written.
						if (defers)
							code.Line(DeclareDeferral(segment.ToString()));

						using (code.Block("while (true)"))
						{
							code.Line($"{tried} = {call};");
							code.Line();
							Stood(code, tried, segment, defers, restore);
							code.Line();
							foreach (var line in restore)
								code.Line(line);

							if (!defers || restore.Count > 0)
								code.Line();
							Retried(code, segment, defers);
							code.Line("break;");
						}
					}
					else
					{
						// Nothing under it goes on the tape, so it has one reading and asking
						// for another is a loop that can only go round once.
						code.Line($"{tried} = {call};");

						var back = Restore(segment, undo, gathered);

						if (back.Count > 0)
						{
							code.Line();

							using (code.Block($"if ({tried} < 0)"))
							{
								foreach (var line in back)
									code.Line(line);
							}
						}
					}

					if (i < alternatives.Count - 1)
					{
						code.Line();
						code.Line($"if ({tried} < 0)");
						code.Then($"ways.Next({way}, {i + 1}, {alternatives.Count - 1});");
					}
				}
			}

			apart.Done();

			code.Line();

			if (closing is not null)
				using (code.Block($"if ({tried} < 0)"))
				{
					// A reading that is a replay asking for another alternative entered the run
					// past its first text, where the engine, which has no way back into a run,
					// is not asked at all: nothing is recorded.
					code.Line($"if ({took} > {alternatives.Count - closing.Count})");
					code.Then(Fails());
					code.Line();
					RefusedRun(code, alternatives[^1], closing, [.. alternatives.Skip(alternatives.Count - closing.Count)]);
				}
			else
			{
				code.Line($"if ({tried} < 0)");
				code.Then(Fails());
			}

			code.Line();
			code.Line($"p = {tried};");
		}

		/// <summary>
		/// One part of a rule as a method, called: the position it reached, or -1.
		/// </summary>
		/// <remarks>
		/// <para>
		/// A method cannot see a local of the method that called it, and the normalizer
		/// makes that matter: alternatives that begin alike are factored, so a head they
		/// share is read — and captured — before the choice, and the record an alternative
		/// writes names something the alternative did not read. Those positions are handed
		/// over, which is the only thing a method has to hand anything over with.
		/// </para>
		/// <para>
		/// Two directions, told apart because the difference is worth an argument. A
		/// position the part only reads goes by value. One the part captures and something
		/// after it reads goes by reference, and is the same local seen from two methods.
		/// Measured against writing the alternative in place, handing them over costs
		/// nothing at either width tried (benchmarks/README.md).
		/// </para>
		/// </remarks>
		string Calling(Node part, FollowSets.Continuation following)
		{
			return Called(part, following).Call;
		}

		/// <summary>The call the last part <see cref="Called"/> was asked for is, where it is one call and nothing else; null otherwise.</summary>
		Node.Call? _calledBare;

		/// <summary>The item the `~` about to be written joins, where it stands before one in a sequence (Machine.Unglued).</summary>
		Node? _glued;

		/// <summary>
		/// The call, and what has to be put back where it failed.
		/// </summary>
		/// <remarks>
		/// A position handed over by reference is written by the part whether the part goes
		/// on to answer or not, and a part that failed did not capture what it wrote there.
		/// Leaving it is the defect this exists for: the alternative after it writes a
		/// record naming the position, and gets the abandoned one.
		/// </remarks>
		/// <returns>
		/// The call; what has to be put back where it failed; whether it opens a way; and whether a
		/// failure of it may leave a gathered member pushed. Where the carrier's rules give back what
		/// they pushed wherever they fail (<see cref="ValueCarrier.CallsGiveBackGathered"/>), a rule's
		/// method never does, and a part is asked how it was written (<see cref="_failsPushed"/>): a
		/// failure written past a push of its own. Elsewhere any call may. A caller marks and puts
		/// back the gathered members only where the last is true.
		/// </returns>
		(string Call, string Undo, bool Opens, bool Leaves) Called(Node part, FollowSets.Continuation following, bool quiet = false)
		{
			_calledBare  = null;
			_calledCeils = false;

			var (captured, used) = Reaches(part);
			var elsewhere        = Elsewhere(part);

			var taken = captured.Where(elsewhere.Contains).OrderBy(static one => one).ToList();
			var given = used.Where(one => !captured.Contains(one)).OrderBy(static one => one).ToList();

			// Whether a guard of the part, or of a part of it, names a value no one local holds, so
			// that the exception held where the rule began is handed down (ValueCarrier.GuardMarks):
			// handed to every part of such a rule, it was a parameter most of them never read.
			var wider = NodeWalk.Descendants(part).OfType<Node.Guard>().Any(guard => machine.GuardAsksWider(owner, guard));

			// A part that is one call and nothing else is that call. The method it would be
			// is the call between a position taken and a position returned, and a capture
			// no record outside reads — `p: Predicate => @(p)` is one, its construction
			// having been the identity — and the yardstick's hot path went through three of
			// them a clause. Not for a back edge, which the call as a statement guards, and
			// not in a rule read at a strength, whose alternatives refuse below theirs.
			if (taken.Count == 0 && !_climbs && Bare(part) is { } bare &&
				!machine._backEdges.Contains((owner, bare.Rule)) &&
				machine.Carrier.AroundCall(owner, bare, "q") is null)
			{
				_calledBare = bare;
				_calledLive = machine.Leaves(part);

				// Where the reader says refusals by the rule, the recorder is told around the call (Bracketed).
				return (
					Bracketed(bare, Framed(bare, machine.ReaderOf(bare.Rule), machine.DirectStrengthOf(bare, bare.Rule))),
					"",
					machine.Opens(part),
					!machine.Carrier.CallsGiveBackGathered);
			}

			// What the part hands back is a local of this method, so this method declares it.
			foreach (var slot in taken)
				_kept.Add(slot);

			var name  = CSharpEmitter.Inner("ReadPart" + (machine._readerPart++).ToString(System.Globalization.CultureInfo.InvariantCulture), CSharpEmitter.IdentifierOf(owner));
			var apart = new ReaderWriter(machine, owner, given, taken, _folds, analyzing);

			apart._quiet = quiet ? part : null;
			apart._outer = Open();

			var written = apart.Render(part, following);
			ObservedOpen |= apart.ObservedOpen;
			ObservedLive |= apart.ObservedLive;
			_pushed      |= apart._pushed;
			_calledLive   = apart.ObservedLive || machine.Leaves(part);

			// A part that is a unit of the memo asks where it begins whether it failed here already, and says so where
			// it fails (Machine.MemoUnits.cs): written before what it is handed is settled, since it names what its key takes.
			if (!analyzing)
				written = machine.UnitPart(
					part, written, _climbs,
					_ceils && (Mentions(">= ceiling)", written, apart.Parts) || Mentions(", ceiling", written, apart.Parts)),
					_positions || _guarded);

			// The ceiling only to a part that reads it or hands it on, as the strength is to every
			// part: a parameter nothing reads is a warning in the consumer's analysis.
			// Asked by how each is used, not by the name alone, which a #line directive may carry
			// as part of a path.
			var ceilings = (
				Found: _ceils && (Mentions(">= ceiling)", written, apart.Parts) || Mentions(", ceiling", written, apart.Parts)),
				Left:  _ceils && Mentions("ceiled", written, apart.Parts));

			_calledCeils = ceilings.Left;

			// The rule's start and its log mark likewise, only to a part that reads them or hands them on:
			// its own parts are written first, and hand them on only where they read them.
			var handed = (
				(_positions || _guarded) && MentionsWord("start", written, apart.Parts),
				_guarded && machine.Carrier.GuardMarks("lmark", wider).Any(mark => MentionsWord(mark.Name, written, apart.Parts)));

			Parts.Add((name, Handing(given, taken, "int ", wider, ceilings, handed), written));

			if (Trivial(part))
				Small.Add(name);

			foreach (var made in apart.Parts)
				Parts.Add(made);

			Cold.UnionWith(apart.Cold);
			Small.UnionWith(apart.Small);

			var undo = new System.Text.StringBuilder();

			foreach (var slot in taken)
				foreach (var name2 in Names(slot))
					undo.Append(name2[0] == 'r' && !IsFlag(name2) ? machine.Carrier.ResetRecordLocal(slot, Optional(slot)) : name2 + " = -1;").Append(' ');

			// What it wrote itself, what its own parts wrote, and what the rules it calls
			// were found to write.
			var opens = (analyzing
				? apart.ObservedOpen
				: written.Contains("ways.Open(", StringComparison.Ordinal) ||
					apart.Parts.Exists(one => one.Body.Contains("ways.Open(", StringComparison.Ordinal))) ||
				machine.Opens(part);

			return (
				$"{name}(p{Handing(given, taken, "", wider, ceilings, handed)})",
				undo.ToString().TrimEnd(),
				opens,
				apart._failsPushed || !machine.Carrier.CallsGiveBackGathered);
		}

		/// <summary>
		/// The call a part is, where it is one call under captures and nothing more — captures
		/// into locals, that is: one a turn pushes is the work of the turn, and stays a method.
		/// A construction that only hands the operand up is nothing more too, except in a
		/// rule that folds, where the part moves the value so far along.
		/// </summary>
		Node.Call? Bare(Node part)
		{
			while (true)
			{
				if (part is Node.Capture(_, var held))
				{
					if (!Handed(machine._captureSlots[part] - machine._captureOffsets[owner]))
						return null;

					part = held;
				}
				else if (part is Node.Construct(var built, _) && !_folds &&
					machine.ForwardsInPlace(owner, machine._constructs[part]))
				{
					part = built;
				}
				else if (part is Node.Sequence(var nodes) && nodes.Count == 1)
				{
					part = nodes[0];
				}
				else
				{
					return part as Node.Call;
				}
			}
		}

		/// <summary>Whether a part or a part of it names <paramref name="local"/> as a word of its own, not as part of a longer name.</summary>
		static bool MentionsWord(string local, string written, List<(string Name, string Taken, string Body)> parts)
		{
			return Word(written) || parts.Exists(one => Word(one.Body));

			bool Word(string text)
			{
				for (var at = text.IndexOf(local, StringComparison.Ordinal); at >= 0; at = text.IndexOf(local, at + 1, StringComparison.Ordinal))
				{
					var before = at == 0 ? ' ' : text[at - 1];
					var after  = at + local.Length == text.Length ? ' ' : text[at + local.Length];

					if (!(char.IsLetterOrDigit(before) || before is '_' or '.') && !(char.IsLetterOrDigit(after) || after == '_'))
						return true;
				}

				return false;
			}
		}

		/// <summary>Whether a part or a part of it names a local, which it is then handed.</summary>
		static bool Mentions(string local, string written, List<(string Name, string Taken, string Body)> parts)
		{
			return written.Contains(local, StringComparison.Ordinal) ||
				parts.Exists(one => one.Body.Contains(local, StringComparison.Ordinal));
		}

		/// <summary>
		/// The call that opens a way, which says as it is written that this method opens one
		/// (<see cref="_opened"/>). Every way a reader opens is written through here, but the one for
		/// the turns an <c>until</c> passes over, which says so itself
		/// (<see cref="Machine.EmitUntilSkip"/>): whether the method opened a way is then what it wrote,
		/// and not what its text is found to hold.
		/// </summary>
		string Opening(string arguments)
		{
			_opened = true;

			return $"ways.Open({arguments})";
		}

		/// <summary>The positions handed over, as a signature or as a call.</summary>
		/// <param name="wider">Whether a guard of the part names a value no one local holds, for the exception held where the rule began (<see cref="ValueCarrier.GuardMarks"/>).</param>
		/// <param name="ceilings">Whether the part is handed the ceiling the turn found, and the one it leaves (<see cref="_ceils"/>).</param>
		/// <param name="handed">Whether the part is handed the rule's start and its log mark, where the rule has them.</param>
		string Handing(
			IReadOnlyList<int> given, IReadOnlyList<int> taken, string type, bool wider, (bool Found, bool Left) ceilings = default,
			(bool Start, bool Marks)? handed = null)
		{
			var (starts, marks) = handed ?? (true, true);

			var text = new System.Text.StringBuilder();

			if (_folds)
				foreach (var (carried, name) in machine.Carrier.FoldState(owner))
					text.Append(", ref ").Append(Typed(type, carried)).Append(name);

			// The rule's start, for the records a part writes and the text a guard reads; the
			// body's is its own `pos`.
			if ((_positions || _guarded) && starts)
				text.Append(", ").Append(type.Length > 0 ? "int start" : _part ? "start" : "pos");

			// And the rule's log mark, for what a guard builds.
			if (_guarded && marks)
			{
				var declared = machine.Carrier.GuardMarks("lmark", wider);
				var passed   = machine.Carrier.GuardMarks(_part ? "lmark" : "lm", wider);

				for (var one = 0; one < declared.Count; one++)
					text.Append(", ").Append(type.Length > 0 ? declared[one].Type + " " + declared[one].Name : passed[one].Name);
			}

			// The strength the rule was entered at, which every method of it reads.
			if (_climbs)
				text.Append(", ").Append(type).Append("power");

			// And the ceiling the turn before left, which a turn reads, and the one it leaves.
			if (ceilings.Found)
				text.Append(", ").Append(type).Append("ceiling");

			if (ceilings.Left)
				text.Append(", ref ").Append(type).Append("ceiled");

			// Where the rule gathers across turns, what a record collects is everything pushed
			// since the rule began — not since the part did — so the rule's mark is handed on.
			if (_gathers)
				text.Append(machine.Carrier.GatherHanding(owner, type.Length > 0, !_part));

			foreach (var slot in given)
				foreach (var name in Names(slot))
					text.Append(", ").Append(TypeOf(type, slot, name)).Append(name);

			foreach (var slot in taken)
				foreach (var name in Names(slot))
					text.Append(", ref ").Append(TypeOf(type, slot, name)).Append(name);

			return text.ToString();
		}

		/// <summary>
		/// What a handed local is declared as: a position is an <c>int</c> whatever carries the
		/// values, a record is whatever the carrier keeps one in — and nothing at all where
		/// this is the argument list rather than the parameters.
		/// </summary>
		string TypeOf(string type, int slot, string name)
		{
			if (IsFlag(name))
				return Typed(type, "int ");

			return name[0] == 'r' ? Typed(type, machine.Carrier.RecordLocalType(RuleOfSlot(slot), Optional(slot))) : type;
		}

		/// <summary>The carrier's type where a type is wanted, nothing where it is not.</summary>
		static string Typed(string type, string carried)
		{
			return type.Length > 0 ? carried : "";
		}

		/// <summary>The rule whose value a slot holds, which is what a carrier is asked about.</summary>
		/// <remarks>
		/// The rule and not the type it was projected to: two rules may build the same type,
		/// and a carrier that keeps a shape per rule has to tell them apart. The tape and the
		/// immediate carrier project it back themselves, which is where the projection
		/// belongs — it is an answer about how they carry, not about what the reader read.
		/// </remarks>
		RuleSymbol RuleOfSlot(int slot)
		{
			return machine.Carrier.ByPlace && machine.RuleAt(owner, slot) is { } read
				? read
				: machine.MemberOfSlot(owner, slot)!.Member.Rule!;
		}

		/// <summary>Whether the member a slot belongs to may be left out, which a carrier may keep a local for differently.</summary>
		bool Optional(int slot)
		{
			return machine.MemberOfSlot(owner, slot)?.Member.IsOptional == true;
		}

		/// <summary>What a position is called: two names where it is a run of text, one where it is a record.</summary>
		IEnumerable<string> Names(int slot)
		{
			if (machine.IsBindingSlot(owner, slot))
			{
				yield return "a" + slot;
				yield return "b" + slot;

				yield break;
			}

			switch (machine.MemberOfSlot(owner, slot)?.Shape)
			{
				case MemberShape.Text:
					yield return "a" + slot;
					yield return "b" + slot;
					break;

				case MemberShape.Pieces:
					yield return "a" + slot;
					break;

				case MemberShape.Records:
					break;

				default:
					yield return "r" + slot;

					// Whether building the value threw, beside it (_flagged).
					if (_flagged.Contains(slot))
						yield return "r" + slot + "f";
					break;
			}
		}

		/// <summary>How many snapshots of the held exception the method has taken before a flagged capture (<see cref="_flagged"/>), for their names.</summary>
		int _snapshots;

		/// <summary>Whether a handed name is a record's flag (<see cref="_flagged"/>) rather than the record itself.</summary>
		static bool IsFlag(string name)
		{
			return name[0] == 'r' && name[name.Length - 1] == 'f';
		}

		/// <summary>
		/// Whether a position is kept in a local that another method could need.
		/// </summary>
		/// <remarks>
		/// What a repetition gathers is pushed onto the tape by the turn that captured it
		/// and collected from the tape by the record, and the tape is shared by every
		/// method of the rule: nothing about it crosses a method boundary in a local, so
		/// nothing about it is handed over.
		/// </remarks>
		bool Handed(int slot)
		{
			return machine.IsBindingSlot(owner, slot) ||
				machine.MemberOfSlot(owner, slot)?.Shape is MemberShape.Text or MemberShape.Record;
		}

		/// <summary>What a part captures, and what the records inside it read.</summary>
		(HashSet<int> Captured, HashSet<int> Used) Reaches(Node part)
		{
			var captured = new HashSet<int>();
			var used     = new HashSet<int>();

			foreach (var one in NodeWalk.Descendants(part))
			{
				if (one is Node.Capture &&
					machine._captureSlots[one] - machine._captureOffsets[owner] is var slot && Handed(slot))
				{
					captured.Add(slot);
				}

				// Every slot of a member and not its first: the record takes whichever of a
				// member's slots was written, so it names all of them.
				if (one is Node.Construct && !machine.ForwardsInPlace(owner, machine._constructs[one]))
					foreach (var member in machine.DirectMembers(owner, machine._constructs[one]))
						if (Handed(member.Slots[0]))
							foreach (var named in member.Slots)
								used.Add(named);

				// A guard reads what the rule has captured so far.
				if (one is Node.Guard guard)
					foreach (var (_, slots) in machine.GuardMembers(owner, guard))
						foreach (var named in slots)
							if (Handed(named))
								used.Add(named);

				// A binding writes its locals as a capture does, and a reference or a count
				// reads them as a record reads a capture's.
				if (one is Node.Bind(var binding, _, _))
					captured.Add(machine.BindingSlot(owner, binding));

				foreach (var read in machine.BindingsRead(one))
					used.Add(machine.BindingSlot(owner, read));
			}

			return (captured, used);
		}

		/// <summary>What the records outside this part read.</summary>
		HashSet<int> Elsewhere(Node part)
		{
			var mine = NodeWalk.ByIdentity(NodeWalk.Descendants(part));
			var used = new HashSet<int>();

			// A rule with no construction writes the record of its captures where it ends,
			// which is outside every part of it.
			if (machine.RecordsAtEnd(owner))
				foreach (var member in machine.DirectMembers(owner, -1))
					if (Handed(member.Slots[0]))
						foreach (var slot in member.Slots)
							used.Add(slot);

			foreach (var one in NodeWalk.Descendants(_graph.Bodies[owner]))
				if (!mine.Contains(one) && one is Node.Construct &&
					!machine.ForwardsInPlace(owner, machine._constructs[one]))
				{
					foreach (var member in machine.DirectMembers(owner, machine._constructs[one]))
						if (Handed(member.Slots[0]))
							foreach (var slot in member.Slots)
								used.Add(slot);
				}
				else if (!mine.Contains(one) && one is Node.Guard guard)
				{
					foreach (var (_, slots) in machine.GuardMembers(owner, guard))
						foreach (var slot in slots)
							if (Handed(slot))
								used.Add(slot);
				}
				else if (!mine.Contains(one))
				{
					foreach (var read in machine.BindingsRead(one))
						used.Add(machine.BindingSlot(owner, read));
				}

			return used;
		}

		/// <summary>
		/// At the top of each turn of a climbing rule's loop, the ceiling the base or the turn
		/// before left becomes the one this turn is checked against (<see cref="_ceils"/>).
		/// </summary>
		void TakeUpCeiling(Writer code, Node.Repeat? repeat)
		{
			if (_ceils && repeat is not null && _graph.Folds.TryGetValue(owner, out var fold) && ReferenceEquals(fold.Loop, repeat))
			{
				code.Line("ceiling = ceiled;");
				code.Line();
			}
		}

		void EmitRepeat(Writer code, Node.Repeat repeat, FollowSets.Continuation following)
		{
			if (machine._recoveryReads.TryGetValue(repeat, out var recovery))
			{
				EmitRecovering(code, repeat, recovery, following);

				return;
			}

			var (body, min, max) = repeat;

			// What a turn is followed by is another turn, or what follows the loop where
			// this was the last.
			var inside = following.Map(one => new FollowSets.Continuation(
				FirstSets.Of(body, _graph).Or(one.Plain),
				one.AfterSeam));

			// `(?!Separator & any)*` before a stop between runs of padding is a scan to the first
			// stop, as the engine's is (Machine.CompilePaddedScan): EmitScan.
			var delimiter = ReferenceEquals(_scanned, repeat) ? null : machine.PaddedDelimiter(repeat);

			if (_tape)
			{
				// A repetition that can never be asked for a shorter reading writes nothing
				// on the tape: what ends it is not a failure and there is no turn owed. The
				// rendering this replaces asked the same question in the same words; this
				// one had stopped asking, and wrote a way for every run in every grammar.
				//
				// NeverGivesBack asks whether what follows can fail and want a turn back, so it reads
				// the view (Continuation.Taught). NeverGivesBackPast asks whether what follows the
				// stop can begin with a character, which a positional stop can: the halves.
				var settled = !WritesAWay(repeat, following);

				// A body that is one character is a run whether it was spelled out or named.
				// A grammar names its classes far more often than it writes them: `Identifier
				// = Word & WordOrDigit*` is the ordinary way to write the ordinary thing, and
				// asking only whether the body was literally an element sent every one of them
				// through the machinery for turns that are not all alike.
				if (analyzing && !settled && max != 0)
					machine.OpeningRepeat(owner, repeat, following, run: machine.RunTest(body) is not null);

				if (settled && delimiter is { } scanned)
					EmitScan(code, repeat, scanned.Padding, scanned.Stop, following);
				else if (machine.RunTest(body) is { } test)
				{
					Site(repeat, 0, () => new DoorSite { Begins = FirstSets.Of(body, _graph).Ranges, PastFewest = true, Scanned = true });
					_stopping = repeat;
					EmitRun(code, body, test, min, max, settled);
					_stopping = null;
				}
				else
					EmitTurns(code, repeat, inside, settled, ends: Determinism.NeverFails(following.Taught.Plain));

				return;
			}

			// Carried immediately, a repetition is never asked for a shorter reading.
			if (delimiter is { } found)
			{
				EmitScan(code, repeat, found.Padding, found.Stop, following);

				return;
			}

			// At most one turn is not a loop, and writing it as one costs a counter nothing
			// reads, a test of it at the top and a jump backwards the reader never takes.
			// What a person writes is an `if`, and `?` is in every grammar there is — the
			// expression language alone had eighteen of them.
			if (min == 0 && max == 1)
			{
				EmitOnce(code, body, inside);

				return;
			}

			var turns = min > 0 || max is not null ? $"t{_calls++}" : null;

			if (turns is not null)
				code.Line($"var {turns} = 0;");

			using (code.Block("while (true)"))
			{
				TakeUpCeiling(code, repeat);

				if (max is { } limit)
				{
					code.Line($"if ({turns} >= {limit})");
					code.Then("break;");
					code.Line();
				}

				// `(?!X & any)*` goes straight to where X may begin (Machine.UntilStops).
				if (machine.UntilStops(repeat) is { } until)
				{
					_character = true;
					machine.EmitUntilSkip(code, until, turns: turns);
					code.Line();
				}

				// The turn is not tried where the token in hand cannot begin it. What ends
				// a repetition is not a failure, and trying the turn made it one: a
				// refusal recorded at the token, and — nine levels of a ladder each asking
				// for their operator at the same token — a tie between them, which
				// allocates. This is the door the rendering beside this one has always had.
				if (Door([body]) is { } door && TriesBehindTheDoor(body, repeat))
				{
					Site(repeat, 0, () => new DoorSite { Begins = Doorway([body])!.Ranges, QuietOnly = true });

					// The reading that records tries the turn anyway, as EmitTurns does and for
					// the same reason: where the loop ends and what follows it refuses too, the
					// turn's refusal is half of the message.
					var open = $"open{_doors++}";

					code.Line($"var {open} = {machine.RawWithin("p")};");
					code.Line();

					using (code.Block($"if ({open})"))
					{
						code.Line($"c = {machine.ReadAt("p")};");
						code.Line($"{open} = {door};");
					}

					code.Line();

					// Nor below where the quiet reading got (FromTheQuiet): what the turn would say
					// there is wiped when the furthest refusal moves on.
					using (code.Block(FromTheQuiet(body) ? $"if (!{open} && (failure.Quiet || p < failure.Doors))" : $"if (!{open} && failure.Quiet)"))
						code.Line("break;");

					code.Line();
				}
				else if (Door([body]) is { } closed)
				{
					// A turn owed below the minimum and not tried for the code it would run
					// (SaysBehindTheDoor) is the rule failing here: the reading that records says
					// what the turn would have begun with, as EmitTurns says it — noted at the door.
					var owed = min > 0 && SaysBehindTheDoor(body, repeat);
					var shut = Site(repeat, 0, () => owed
						? new DoorSite { Begins = Doorway([body])!.Ranges, Items = Said(machine.ReaderPredicted([body])), Noted = true }
						: new DoorSite { Begins = Doorway([body])!.Ranges });
					var said = owed
						? $"if ({turns} < {min}) " + Noted(Wanting(shut))
						: null;
					var ended = owed
						? $"if ({turns} < {min}) " + Noted(Wanting(shut).PastEnd)
						: null;

					// Where the reader says refusals by the rule, the turn not tried is told the recorder.
					var stopped = Stopped(repeat);

					if (said is null && stopped is null)
					{
						code.Line($"if ({machine.RawPast("p")})");
						code.Then("break;");
					}
					else
					{
						using (code.Block($"if ({machine.RawPast("p")})"))
						{
							if (ended is not null)
								code.Line(ended);

							if (stopped is not null)
								code.Line(stopped);

							code.Line("break;");
						}
					}

					code.Line();
					code.Line($"c = {machine.ReadAt("p")};");
					code.Line();

					using (code.Block($"if (!({closed}))"))
					{
						if (said is not null)
							code.Line(said);

						if (stopped is not null)
							code.Line(stopped);

						// A fold's loop ending is the operator ladder saying that what stands
						// here continues nothing — which is what a reader is owed where the
						// parse then fails at this very token: `x` and then `}` was told
						// everything but that a `+` could have stood there. One note of the
						// whole ladder, and not the nine refusals this door exists to stop.
						NoteTails(code, repeat, body);

						code.Line("break;");
					}

					code.Line();
				}

				var turn = $"q{_calls++}";
				var back = _gathers || _logs ? _ways++ : -1;
				var (call, undo, _, leaves) = Called(body, inside);

				// A turn that ended where it began is put back as a failed one is: only a turn that
				// cannot stand still is put back for its failure alone.
				var gathered = _gathers && (leaves || FirstSets.Nullable(body, _graph) || FirstSets.StandsStill(body, _graph));

				if (back >= 0)
				{
					if (gathered)
						foreach (var line in machine.Carrier.MarkGathered(owner, $"rr{back}"))
							code.Line(line);

					if (_logs)
						foreach (var line in machine.Carrier.MarkRecords($"lm{back}"))
							code.Line(line);

					code.Line();
				}

				var (raised, restored) = Pending(body);

				foreach (var line in raised)
					code.Line(line);

				code.Line($"var {turn} = {call};");

				foreach (var line in restored)
					code.Line(line);

				code.Line();

				// A turn that ends where it began is not taken, and the loop ends before it — but one
				// short of the fewest, which a recognizer of the host may give, is counted as the
				// turns written out one after another would be (EmitTurns).
				var stands = min > 0 && FirstSets.StandsStill(body, _graph);

				using (code.Block(stands ? $"if ({turn} < 0 || {turn} == p && {turns} >= {min})" : $"if ({turn} < 0 || {turn} == p)"))
				{
					if (gathered && back >= 0)
						foreach (var line in machine.Carrier.UnwindGathered(owner, $"rr{back}"))
							code.Line(line);

					if (_logs && back >= 0)
						LogBack(code, $"lm{back}");

					if (undo.Length > 0)
						code.Line(undo);

					code.Line("break;");
				}
				code.Line();
				code.Line($"p = {turn};");

				if (turns is not null)
					code.Line($"{turns}++;");
			}

			// Short of the fewest, the loop ending is the rule failing. Over kinds the turn is not
			// tried where the token in hand cannot begin it, or at the end of the tokens, and said
			// nothing of its own: the parse was refused where the rule began. It says what the turn
			// would have begun with, where it stands, as the engine does when it tries the turn. Over
			// characters the reading that records tries the turn, which says it.
			if (min > 0)
			{
				code.Line();

				if (machine.OverKinds)
				{
					using (code.Block($"if ({turns} < {min})"))
						Refused(code, Expected(repeat, 0, () => new ShortSite { Items = Said(machine.ReaderPredicted([body])) }));
				}
				else
				{
					code.Line($"if ({turns} < {min})");
					code.Then(Fails());
				}
			}
		}

		/// <summary>
		/// A repetition of <c>(?!Separator &amp; any)</c>, where the separator is a stop between
		/// runs of padding: scanned to where the separator first matches, then finished by its own
		/// loop.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Written as turns, the loop asks the separator at every character, and at every
		/// character of a run of padding the separator reads the rest of the run before it finds
		/// no stop there: a run of n was n²/2 characters read (a FIX log field's value with a
		/// long run of spaces in it). The scan reads each once (Machine.EmitDelimiterScan), and
		/// where it stops is where the loop would have: every position before the padding in
		/// front of the first stop is one the separator does not match at, and at that position
		/// it does.
		/// </para>
		/// <para>
		/// The loop is then written as it always was and handed the last turns: as many as the
		/// fewest it may take, or all of them where the scan found fewer. So whatever it says
		/// where it ends — a refusal at the end of the input, a note, too few turns — it says as
		/// before, and for no more than the fewest turns' worth of reading again. Only a
		/// repetition nothing asks for a shorter reading: one that is asked gives back what the
		/// scan read, which the turns' ways are not there to offer.
		/// </para>
		/// </remarks>
		void EmitScan(Writer code, Node.Repeat repeat, string padding, string stop, FollowSets.Continuation following)
		{
			var min  = repeat.Min;
			var mark = $"m{_marks++}";

			_character = true;

			code.Line($"var {mark} = p;");

			// A block of its own: a rule may scan more than once, and the scan names its locals.
			using (code.Block(""))
				machine.EmitDelimiterScan(code, padding, stop);

			if (min > 0)
				code.Line($"p = p - {mark} > {min} ? p - {min} : {mark};");

			code.Line();

			_scanned = repeat;
			EmitRepeat(code, repeat, following);
			_scanned = null;
		}

		/// <summary>
		/// Whether the reading that records tries a turn its door has closed on, as the engine
		/// does, so that what refused the turn is said beside what refuses after the loop.
		/// </summary>
		/// <remarks>
		/// Only where a quiet reading comes first, which stops at the door as before. Not in a rule
		/// the engine reads as a scan, nor in the seam or what it calls, which the engine reads
		/// without recording; nor in a fold's loop, whose ending is said once for the whole ladder
		/// (NoteTails) and not by every level of it. Nor where the turn is one character, which
		/// the engine reads as a run and does not record either. Nor where the turn would run
		/// code of the host before its first item (RunsCodeBeforeItsFirstItem), whose effects
		/// would outlive the turn and could change what the quiet reading answered.
		/// </remarks>
		bool TriesBehindTheDoor(Node body, Node.Repeat? repeat)
		{
			return BehindTheDoor(body, repeat) && !machine.RunsCodeBeforeItsFirstItem(body);
		}

		/// <summary>
		/// Whether a turn behind a shut door would be tried (TriesBehindTheDoor) but for the code of
		/// the host it would run before its first item. Where the turn is owed, below a loop's
		/// minimum, the reading that records says what it would have begun with instead; an
		/// optional turn or one past the minimum is left unsaid, since a first set says nothing
		/// of the guard that would have refused it.
		/// </summary>
		bool SaysBehindTheDoor(Node body, Node.Repeat? repeat)
		{
			return BehindTheDoor(body, repeat) && machine.RunsCodeBeforeItsFirstItem(body);
		}

		bool BehindTheDoor(Node body, Node.Repeat? repeat)
		{
			return machine.Quiets && !machine.EngineScans(owner) && !machine.SeamReached.Contains(owner) &&
				machine.RunTest(body) is null && (repeat is null || !machine.IsFoldLoop(repeat));
		}

		/// <summary>
		/// Whether a turn tried behind a shut door (TriesBehindTheDoor) is tried only from where
		/// the quiet reading got (<c>Failure.Doors</c>): where the quiet reading writes that down,
		/// and the turn does not look around before its first item, which could read past where
		/// it stands (Machine.LooksBeforeItsFirstItem).
		/// </summary>
		bool FromTheQuiet(Node body)
		{
			return machine.KeepsDoors && !machine.LooksBeforeItsFirstItem(body);
		}

		/// <summary>The repetition <see cref="EmitScan"/> is writing the loop of.</summary>
		Node.Repeat? _scanned;

		/// <summary>
		/// A repetition of at most one turn: the turn, under the test that says it is there.
		/// </summary>
		/// <remarks>
		/// The same three things the loop does — the door, the turn, and putting back what a
		/// turn that read nothing gathered — with the loop taken away. A turn that fails is
		/// no failure here either: it is the repetition ending, which for this one means it
		/// was not written.
		/// </remarks>
		void EmitOnce(Writer code, Node body, FollowSets.Continuation inside)
		{
			var scopes = new Stack<IDisposable>();

			if (Door([body]) is { } door && TriesBehindTheDoor(body, null))
			{
				// The reading that records tries the turn anyway (EmitRepeat's loop says why).
				var open = $"open{_doors++}";

				_character = true;

				code.Line($"var {open} = {machine.RawWithin("p")};");
				code.Line();

				using (code.Block($"if ({open})"))
				{
					code.Line($"c = {machine.ReadAt("p")};");
					code.Line($"{open} = {door};");
				}

				code.Line();
				scopes.Push(code.Block(FromTheQuiet(body) ? $"if ({open} || (!failure.Quiet && p >= failure.Doors))" : $"if ({open} || !failure.Quiet)"));
			}
			else if (Door([body]) is { } closed)
			{
				_character = true;

				scopes.Push(code.Block($"if ({machine.RawWithin("p")})"));
				code.Line($"c = {machine.ReadAt("p")};");
				code.Line();
				scopes.Push(code.Block($"if ({closed})"));
			}

			var turn = $"q{_calls++}";
			var back = _gathers || _logs ? _ways++ : -1;
			var (call, undo, _, leaves) = Called(body, inside);

			// Put back where the part failed and where it ended where it began, which only a part
			// that can read nothing does.
			var gathered = _gathers && (leaves || FirstSets.Nullable(body, _graph) || FirstSets.StandsStill(body, _graph));

			if (back >= 0)
			{
				if (gathered)
					foreach (var line in machine.Carrier.MarkGathered(owner, $"rr{back}"))
						code.Line(line);

				if (_logs)
					foreach (var line in machine.Carrier.MarkRecords($"lm{back}"))
						code.Line(line);

				code.Line();
			}

			var (raised, restored) = Pending(body);

			foreach (var line in raised)
				code.Line(line);

			code.Line($"var {turn} = {call};");

			foreach (var line in restored)
				code.Line(line);

			code.Line();

			var undone = gathered && back >= 0 || _logs && back >= 0 && machine.Carrier.UnwindRecords($"lm{back}").Any() || undo.Length > 0;

			using (code.Block($"if ({turn} >= 0 && {turn} != p)"))
				code.Line($"p = {turn};");

			if (undone)
				using (code.Block("else"))
				{
					if (gathered && back >= 0)
						foreach (var line in machine.Carrier.UnwindGathered(owner, $"rr{back}"))
							code.Line(line);

					if (_logs && back >= 0)
						LogBack(code, $"lm{back}");

					if (undo.Length > 0)
						code.Line(undo);
				}

			while (scopes.Count > 0)
				scopes.Pop().Dispose();
		}

		/// <summary>
		/// A run of one character, read where it stands and given back a character at a time.
		/// </summary>
		/// <remarks>
		/// <para>
		/// A method a turn is what a repetition of anything else costs, and for a character
		/// class it is all cost: the turn is a bounds check, a read and a test. So it is
		/// written as the loop it is — whether the class was spelled out or named, which
		/// is what <see cref="Machine.RunTest"/> answers.
		/// </para>
		/// <para>
		/// And the loop takes everything it can, which is not always what the rule wanted.
		/// What it can give back is the difference between where it stopped and the fewest
		/// turns it was allowed — one number, so the tape carries how many characters were
		/// handed back rather than a way for each. Replayed, the run reaches the same end
		/// and hands back what the tape says.
		/// </para>
		/// </remarks>
		/// <param name="test">
		/// The one-character test the body is, from <see cref="Machine.RunTest"/>.
		/// </param>
		/// <param name="settled">
		/// Whether nothing after the run can ever want a character it took, in which case
		/// there is no shorter reading to offer and nothing goes on the tape.
		/// </param>
		void EmitRun(Writer code, Node body, string test, int min, int? max, bool settled)
		{
			EmitRun(code, body, test, min > 0 ? Number(min) : null, max is { } most ? Number(most) : null, settled);
		}

		/// <summary>The same, with the bounds as C# expressions read where the run is.</summary>
		/// <param name="min">The fewest characters, or null where the fewest is none.</param>
		/// <param name="max">The most characters, or null where there is no most.</param>
		void EmitRun(Writer code, Node body, string test, string? min, string? max, bool settled)
		{
			var name = Expected(body, 0, () => new TerminalSite { Items = Said(machine.ReaderDisplays(body)) });
			var mark = $"m{_marks++}";

			// Where the reader says refusals by the rule, where the run stops below its most is told the recorder.
			var stopped = _stopping is { } stopping ? Stopped(stopping) : null;

			// Where the run has no ceiling, no floor and nothing to give back, nobody ever
			// asks where it started, and writing it down is a local the consumer's compiler
			// would rightly warn about.
			var counted = max is not null || min is not null || !settled;

			// Where a run of this class already read from before here ends: its end from here
			// (Machine.RunEndOf). Only for a run with no most, which reads to the first character
			// outside the class.
			var remembered = max is null ? machine.RunEndOf(body) : null;

			counted |= remembered is not null;

			// A replay of a run that gives back reads where it ended off the tape rather than
			// scanning to its end again (Ways_DotGram.Places): the moment it passes its floor, the
			// way at the cursor is this run's, since whether there is a way at all is the same
			// question the scan asked the first time, at the same place. Asked there and nowhere
			// else, so that a run that stops at its floor, which is most of them, pays nothing, and
			// one that goes on pays a comparison a character. Not where there is a most: the scan is
			// then as short as the most.
			var floor   = min is null ? mark : $"({mark} + {min})";
			var replays = !settled && max is null;

			_character = true;

			if (counted)
				code.Line($"var {mark} = p;");

			var from = $"runFrom{remembered}";
			var to   = $"runTo{remembered}";

			if (remembered is not null)
			{
				code.Line($"if ({from} != 0 && p >= {from} - 1 && p <= {to})");

				if (stopped is null)
					code.Then($"p = {to};");
				else
					using (code.Block(""))
					{
						code.Line($"p = {to};");

						// A replay of a run that gives back stops where the tape says, short of the end it knows, and
						// what stopped the run there is told only by the reading that scanned to it.
						if (replays)
						{
							code.Line("if (ways.Cursor >= ways.Count)");
							code.Then(stopped);
						}
						else
						{
							code.Line(stopped);
						}
					}

				code.Line("else");
			}

			// Read to the end where it is not known, and then known: the end of the reading, not of a
			// reading that gave back, which is where the scan stopped or where the tape says it did.
			var unknown = remembered is null ? null : code.Block("");

			using (code.Block("while (true)"))
			{
				if (max is { } limit)
				{
					code.Line($"if (p - {mark} >= {limit})");
					code.Then("break;");
					code.Line();
				}

				code.Line($"if ({machine.RawPast("p")})");

				if (stopped is null)
					code.Then("break;");
				else
					using (code.Block(""))
					{
						code.Line(stopped);
						code.Line("break;");
					}

				code.Line();
				code.Line($"c = {machine.ReadAt("p")};");
				code.Line();

				if (!string.Equals(test, "true", StringComparison.Ordinal))
				{
					code.Line($"if (!({test}))");

					if (stopped is null)
						code.Then("break;");
					else
						using (code.Block(""))
						{
							code.Line(stopped);
							code.Line("break;");
						}

					code.Line();
				}

				code.Line("p++;");

				machine.CountScanned(code, owner);

				if (replays)
				{
					code.Line();

					// The first character past the floor, folded where the floor is a number.
					var past = min is null
						? $"{mark} + 1"
						: int.TryParse(min, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var least)
						? $"{mark} + {least + 1}"
						: $"{floor} + 1";

					using (code.Block($"if (p == {past} && ways.Cursor < ways.Count)"))
					{
						code.Line("p = ways.Places[ways.Cursor * 2];");
						code.Line("break;");
					}
				}
			}

			if (unknown is not null)
			{
				code.Line();
				code.Line($"{from} = {mark} + 1;");
				code.Line($"{to} = p;");

				unknown.Dispose();
			}

			code.Line();

			if (min is not null)
			{
				using (code.Block($"if (p < {mark} + {min})"))
					Refused(code, name);

				code.Line();
			}

			// A run nothing can ask for a shorter reading of has nothing to give.
			if (settled)
				return;

			var gave = $"d{_ways++}";

			using (code.Block($"if (p > {floor})"))
			{
				code.Line($"var {gave} = 0;");
				code.Line();

				using (code.Block("if (ways.Cursor < ways.Count)"))
				{
					code.Line($"{gave} = ways.Items[ways.Cursor * 2];");
					code.Line("ways.Cursor++;");
				}

				code.Line("else");

				using (code.Block(""))
				{
					if (replays)
					{
						machine.KeepsPlaces = true;
						code.Line($"{Opening($"0, p - {floor}, p")};");
					}
					else
						code.Line($"{Opening($"p - {floor}")};");
				}

				code.Line();
				code.Line($"p -= {gave};");
			}
		}

		/// <summary>The repetition marked <c>recover</c> a part is, or captures, where the reader reads it.</summary>
		(Node.Repeat, RecoveryRead)? Recovering(Node part)
		{
			var held = part is Node.Capture(_, var inner) ? inner : part;

			return held is Node.Repeat repeat && machine._recoveryReads.TryGetValue(repeat, out var read)
				? (repeat, read)
				: null;
		}

		/// <summary>
		/// A repetition marked <c>recover</c> (docs/syntax.md §8.2): at every boundary the
		/// complete continuation first, then an element, then — where both failed and input
		/// remains — a bad element, skipped past the next match of the synchronization.
		/// </summary>
		/// <remarks>
		/// <para>
		/// The continuation is the rest of the rule's sequence, which ends in <c>eof</c>, or
		/// where there is none the end of the input the publication reads to
		/// (<see cref="UnreadRecovery"/>). One that succeeds has
		/// read to the end, so the loop is over and so is the rule's sequence: nothing after
		/// it can take a turn back. An element that succeeds is committed for the same
		/// reason, as the engine's <c>DeactivateChoices</c> commits it — the ways it opened
		/// are dropped, so that no failure later can ask it for another reading.
		/// </para>
		/// <para>
		/// A bad element is a record of its own on the tape, under an arm of its own: where it
		/// began, where the synchronization began, how far it got and how many elements came
		/// before it. The walk builds it with the <c>recover</c> factory, as the engine's does
		/// from its arena entry (<see cref="MaterializeRecoveryArm"/>), and it is gathered where
		/// its siblings are. How far it got is the failure's <c>Reach</c>, which a refusal
		/// raises and the loop resets where each element begins: the engine's <c>reach</c>.
		/// </para>
		/// </remarks>
		void EmitRecovering(Writer code, Node.Repeat repeat, RecoveryRead read, FollowSets.Continuation following)
		{
			var (body, min, _) = repeat;
			var plan   = read.Plan;
			var inside = following.Map(one => new FollowSets.Continuation(FirstSets.Of(body, _graph).Or(one.Plain), one.AfterSeam));
			var turn   = $"t{_turns++}";
			var slot   = plan.Slot - machine._captureOffsets[owner];
			var began  = $"m{_ways++}";

			if (plan.Recovery.YieldStep)
			{
				EmitYieldStep(code, body, read, slot, inside);

				return;
			}

			// What an element opened on the ways is dropped at its commit. A reader carrying
			// immediately has ways only where something opens one, and then only an element that
			// can open one has anything to drop.
			var ways = machine.Carrier is not ImmediateCarrier || machine.Opens(body);

			code.Line($"var {turn} = 0;");

			if (ways)
				code.Line($"var {began} = ways.Cursor;");

			// What a turn of an enclosing recovering repetition marked on the failure, put back
			// wherever this one is left: its element is told what it wanted since its own turn began.
			var stood = read.Plan.Recovery.Explains ? $"{turn}s" : null;

			if (stood is not null)
				code.Line($"var {stood} = failure.Stood; var {stood}t = failure.Tied;");

			code.Line();

			using (code.Block("while (true)"))
			{
				// What came before the turn is built and nothing reads behind it: the buffer may let
				// it go (Machine.ReleasesTurns).
				if (machine.ReleasesTurns(owner))
				{
					// Where the turn begins no binding is open: a binding still to be read would
					// keep the text it began on, and letting go here would lose it.
					if (machine.BindingLiveAtTurn(owner, repeat))
						throw new InvalidOperationException(
							$"'{owner.Name}' lets the window go at each turn while a binding begun before the turn is still to be read.");

					code.Line("text.LetGo(p);");
					code.Line();
				}

				// What stood at the place the turn begins, for what its element is told it wanted.
				if (read.Plan.Recovery.Explains)
					code.Line(Machine.Stand);

				// The complete continuation first, once the minimum is met. Where the continuation
				// is the end the reading reads to, a reading that begins where it is told has
				// nothing to read after the rule (§6.3): the continuation is nothing, and succeeds.
				using (min > 0 ? code.Block($"if ({turn} >= {min})") : null)
				{
					if (read.Continuation.Count == 0)
					{
						code.Line($"if ({(machine.OpenEnds ? "open || " : "")}{machine.RawPast("p")})");
						code.Then("break;");
					}
					else
					{
						Attempt(code, new Node.Sequence(read.Continuation), following, succeeded: static (code, rest) =>
						{
							code.Line($"p = {rest};");
							code.Line("break;");
						});
					}
				}

				code.Line();

				// An element, with how far it gets counted from where it begins.
				code.Line("failure.Reach = p;");

				var mark  = $"k{_ways++}";
				Attempt(code, body, inside, ways ? mark : null, succeeded: (code, taken) =>
				{
					// Committed: what it opened on the tape can never be asked for again.
					if (ways)
						code.Line($"ways.Count = ways.Cursor = {mark};");
					code.Line($"p = {taken};");
					code.Line($"{turn}++;");
					code.Line("continue;");
				});

				// Neither, and nothing left: an element or the continuation is missing, which the
				// two attempts have said. What the loop opened on the tape goes with it: the
				// engine never comes back into a recovering repetition, so a reading of the rule
				// asked again may change only what came before it.
				code.Line($"if ({machine.RawPast("p")})");

				using (code.Block(""))
				{
					if (ways)
						code.Line($"ways.Count = ways.Cursor = {began};");

					if (stood is not null)
						code.Line($"failure.Stood = {stood}; failure.Tied = {stood}t;");

					code.Line(Fails());
				}

				code.Line();

				// A bad element: stepped over to past the next match of the synchronization, or to
				// the end, by a method of its own that only a failure calls.
				code.Line($"p = {Broken(read, slot, out var handed)}(p, {turn}{handed});");
				code.Line($"{turn}++;");
			}

			if (stood is not null)
				code.Line($"failure.Stood = {stood}; failure.Tied = {stood}t;");
		}

		/// <summary>
		/// The step a <c>yield</c> is lowered to (GrammarNormalizer.LowerYieldPublications): one turn
		/// of a repetition marked <c>recover</c>, read each time the driver is asked for the next
		/// element. The next step is the continuation, so nothing is tried before the element; where
		/// the element fails and input remains, the bad element is stepped over, numbered by the
		/// driver's own count (Failure.RecoveryOrdinal), and where nothing remains there is no element.
		/// </summary>
		void EmitYieldStep(Writer code, Node body, RecoveryRead read, int slot, FollowSets.Continuation inside)
		{
			var ways  = machine.Carrier is not ImmediateCarrier || machine.Opens(body);
			var mark  = $"k{_ways++}";

			if (read.Plan.Recovery.Explains)
				code.Line(Machine.Stand);

			code.Line("failure.Reach = p;");

			Attempt(code, body, inside, ways ? mark : null, succeeded: (code, taken) =>
			{
				if (ways)
					code.Line($"ways.Count = ways.Cursor = {mark};");

				code.Line($"p = {taken};");
			}, failed: code =>
			{
				code.Line($"if ({machine.RawPast("p")})");
				code.Then(Fails());
				code.Line();
				code.Line($"p = {Broken(read, slot, out var handed)}(p, failure.RecoveryOrdinal{handed});");

				// The step's element is what it recovered: the item, as a read one would have been.
				code.Line($"r{slot} = {machine.LastRead(RuleOfSlot(slot))};");
			});
		}

		/// <summary>
		/// The method that steps over a bad element: from where it began to the next match of the
		/// synchronization, which it moves past, or to the end; and the record of it, pushed
		/// where its siblings are. Named <c>Read_{Rule}_Broken</c>, and handed the position and
		/// how many elements came before.
		/// </summary>
		string Broken(RecoveryRead read, int slot, out string handed)
		{
			// One a marked repetition: a rule may mark more than one (§8.2).
			var before = machine._recoveryReads.Values.Count(one => one.Plan.Rule == read.Plan.Rule && one.Plan.Id < read.Plan.Id);
			var name   = CSharpEmitter.Inner("ReadBroken" + (before > 0 ? before.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""), CSharpEmitter.IdentifierOf(owner));
			var code = new Writer(0);

			code.Line("var p     = pos;");
			code.Line("var reach = failure.Reach;");
			code.Line("var to    = p;");

			// What would have fit where the element stopped, taken before the synchronization is
			// looked for: a candidate that begins to match and does not records further along.
			if (read.Plan.Recovery.Explains)
			{
				code.Line("var expecting = Expecting_DotGram(ref failure, reach, failure.Stood, failure.Tied);");

				if (machine.YieldEnded(read.Plan, "pos", "expecting") is { } ended)
					code.Line(ended);
			}

			if (machine.PaddedDelimiter(read.Plan.Recovery.Sync) is not null)
				code.Line(machine.BufferedBytes ? "var c     = 0;" : "var c     = '\\0';");

			code.Line();

			using (code.Block("while (true)"))
			{
				code.Line($"if ({machine.RawPast("p")})");

				using (code.Block(""))
				{
					code.Line("to = p;");
					code.Line("break;");
				}

				code.Line();

				var stops = SyncStops(read.Plan.Recovery.Sync);

				// A stop between runs of padding (`' '* & '|' & ' '*`) is found as the engine finds
				// it (Machine.EmitRecoverySearch): in one pass to the first stop, from the start of the
				// padding before it. Tried at every character of a run, it read the rest of the run
				// each time, and a long run was a square. The tries it skips could only fail short of
				// the stop, which the reading then goes past.
				if (machine.PaddedDelimiter(read.Plan.Recovery.Sync) is { } delimiter)
				{
					machine.EmitDelimiterScan(code, delimiter.Padding, delimiter.Stop);
					code.Line();

					code.Line($"if ({machine.RawPast("p")})");

					using (code.Block(""))
					{
						code.Line("to = p;");
						code.Line("break;");
					}

					code.Line();
				}
				// Where the synchronization begins with one of a few characters, the next place it
				// can begin is searched for (Machine.EmitSearch, IndexOf) rather than tried at
				// every position: a feed with a bad line in ten pays a scan, not an attempt per
				// character.
				else if (stops is not null)
				{
					machine.EmitSearch(code, "hit", "p", stops);
					code.Line("if (hit < 0)");

					using (code.Block(""))
					{
						code.Line($"p  = {machine.EndOfInput};");
						code.Line("to = p;");
						code.Line("break;");
					}

					code.Line();
					code.Line("p = hit;");
					code.Line();
				}

				var synced = Attempt(code, read.Plan.Recovery.Sync, FollowSets.Continuation.All);

				code.Line($"if ({synced} > p)");

				using (code.Block(""))
				{
					code.Line("to = p;");
					code.Line($"p = {synced};");
					code.Line("break;");
				}

				code.Line();
				code.Line("p++;");
			}

			code.Line();

			_records = true;

			// Kept by where the element's record begins, for the walk that builds it after the parse.
			if (machine.Carrier is TapeCarrier && read.Plan.Recovery.Explains)
				code.Line($"{Keep("ways")}[ways.LogCount] = expecting;");

			foreach (var line in machine.Carrier.Recovered(
				read.Plan, slot, RuleOfSlot(slot), _positions, machine.MemberOfSlot(owner, slot)?.Member.Element is not null))
				Carried(code, line);

			// The element stepped over, told where the build traces: from where it began to where
			// reading goes on, and how far it got.
			if (machine.Tracing is { } tracing)
				code.Line($"failure.Trace?.Recovered({machine.TraceOf(owner)}, pos, p, reach);");

			code.Line("return p;");

			// What the synchronization's call hands on of the rule's gathering is the rule's, and
			// is handed over under the same name: the tape's one mark, or the immediate carrier's
			// one a stack, whose names hold the stack's type until the file numbers it
			// (Machine.TableName) and so are asked of the carrier rather than read off the text.
			var body  = code.ToString();
			var marks = machine.Carrier is TapeCarrier
				? System.Text.RegularExpressions.Regex.IsMatch(body, @"\brb\b") ? ["rb"] : new List<string>()
				: machine.Carrier.GatherHanding(owner, declared: false, inBody: true)
					.Split(',').Select(static one => one.Trim()).Where(one => one.Length > 0 && body.Contains(one)).ToList();

			handed = string.Concat(marks.Select(static one => ", " + one));

			Parts.Add((name, ", int ordinal" + string.Concat(marks.Select(static one => ", int " + one)), body));
			Cold.Add(name);

			return name;
		}

		/// <summary>
		/// The characters a synchronization can begin with, where they are few enough to search
		/// for and it cannot match nothing; null where it has to be tried at every position.
		/// </summary>
		List<char>? SyncStops(Node sync)
		{
			if (machine.Decidable(sync) is not { IsKnown: true, Ends: false } first)
				return null;

			var stops = new List<char>(5);

			foreach (var range in first.Ranges)
				for (int one = range.From; one <= range.To; one++)
				{
					if (stops.Count == 5)
						return null;

					stops.Add((char)one);
				}

			return stops.Count > 0 ? stops : null;
		}

		/// <summary>
		/// One attempt at a part, asked for every reading it has, with what it wrote put back
		/// where it fails: the name of the position it reached, or of -1.
		/// </summary>
		/// <param name="mark">
		/// Where the attempt began on the tape's ways, declared under this name, for a caller
		/// that commits what the attempt opened.
		/// </param>
		/// <param name="succeeded">
		/// What the caller does where the attempt answered, written here as the branch the failure's
		/// own putting back is the other side of, so that the answer is tested once.
		/// </param>
		/// <param name="failed">What the caller does where it failed, after what the attempt put back.</param>
		string Attempt(
			Writer code, Node part, FollowSets.Continuation following, string? mark = null,
			Action<Writer, string>? succeeded = null, Action<Writer>? failed = null)
		{
			var (call, undo, opens, leaves) = Called(part, following);
			var segment = _ways++;
			var began   = mark ?? $"s{segment}";
			var took    = $"q{_calls++}";

			if (opens || mark is not null)
				code.Line($"var {began} = ways.Cursor;");

			foreach (var line in machine.Carrier.MarkRecords($"lm{segment}"))
				code.Line(line);
			if (leaves)
				foreach (var line in machine.Carrier.MarkGathered(owner, $"rr{segment}"))
					code.Line(line);

			// What a failure puts back: the records, the gathered members where the part may leave
			// one pushed, and the positions it wrote.
			var restore = Restore(segment, undo, leaves);

			if (!opens)
			{
				code.Line($"var {took} = {call};");
				code.Line();

				if (succeeded is not null)
				{
					using (code.Block($"if ({took} >= 0)"))
						succeeded(code, took);

					if (restore.Count > 0 || failed is not null)
					{
						code.Line("else");

						using (code.Block(""))
						{
							foreach (var line in restore)
								code.Line(line);

							if (failed is not null)
							{
								if (restore.Count > 0)
									code.Line();
								failed(code);
							}
						}
					}

					code.Line();

					return took;
				}

				if (restore.Count > 0)
				{
					using (code.Block($"if ({took} < 0)"))
					{
						foreach (var line in restore)
							code.Line(line);
					}

					code.Line();
				}

				return took;
			}

			// A loop that asks again, noted with the others and never deferring: the recovering path is outside the deferral's scope.
			machine.Deferral(owner, RetrySite.Yield, noting: !analyzing);

			// Set first thing in the loop below, which leaves only after it is.
			code.Line($"int {took};");
			code.Line();

			using (code.Block("while (true)"))
			{
				code.Line($"{took} = {call};");
				code.Line();
				code.Line($"if ({took} >= 0)");
				code.Then("break;");
				code.Line();
				foreach (var line in restore)
					code.Line(line);

				if (restore.Count > 0)
					code.Line();
				code.Line($"if (ways.Cursor > {began} && ways.Retry({began}))");
				code.Then("continue;");
				code.Line();
				code.Line("break;");
			}

			code.Line();

			if (succeeded is not null)
			{
				using (code.Block($"if ({took} >= 0)"))
					succeeded(code, took);

				if (failed is not null)
				{
					code.Line("else");

					using (code.Block(""))
						failed(code);
				}

				code.Line();
			}

			return took;
		}

		/// <summary>
		/// A repetition of anything longer than one element, over characters: a way for
		/// every turn.
		/// </summary>
		/// <remarks>
		/// <para>
		/// What a run of characters gives back is a count, because every turn of it is one
		/// character and a shorter run is the same scan stopped earlier. A turn of anything
		/// else is not a character and not the same size as its neighbours, so what has to
		/// be given back is the turn itself — and the tape carries that as a way per turn,
		/// each standing at "went round again" and reaching to "stopped here".
		/// </para>
		/// <para>
		/// The way is opened before the turn rather than after it, and only where stopping
		/// is allowed: below the minimum there is nothing to offer, because stopping there
		/// is not a reading the repetition has. A turn that fails spends its own way — the
		/// way now says "stopped here" — and a turn that fails below the minimum fails the
		/// repetition.
		/// </para>
		/// </remarks>
		/// <param name="settled">
		/// Whether nothing after the loop can ever want what a turn took, in which case no
		/// turn is owed and the loop writes nothing on the tape.
		/// </param>
		/// <param name="ends">
		/// Whether nothing follows the loop but a stop (<see cref="Determinism.NeverFails"/>): the end of
		/// what keeps its first reading, after which nothing fails and asks anything before it again.
		/// </param>
		void EmitTurns(Writer code, Node.Repeat repeat, FollowSets.Continuation inside, bool settled, bool ends)
		{
			var (body, min, max) = repeat;

			if (max == 0)
				return;

			EmitTurns(code, body, repeat, min > 0 ? Number(min) : null, max is { } most ? Number(most) : null, inside, settled, ends);
		}

		/// <summary>The same, with the bounds as C# expressions read where the loop runs.</summary>
		/// <param name="repeat">The repetition, or null where the turns are a count's (<see cref="Node.Counted"/>).</param>
		/// <param name="min">The fewest turns, or null where the fewest is none.</param>
		/// <param name="max">The most turns, or null where there is no most.</param>
		void EmitTurns(
			Writer code, Node body, Node.Repeat? repeat, string? min, string? max, FollowSets.Continuation inside, bool settled,
			bool ends = false)
		{
			// The repetition or count the turns are written for, taken before the turn's body is written, which may write others.
			var stoppedNode = repeat ?? _stopping;

			var turn     = min is not null || max is not null ? $"t{_turns++}" : null;

			// A turn that ends where it began ends the loop. Where only a recognizer of the host can
			// end it so (FirstSets.StandsStill), a turn short of the fewest is counted as the turns
			// written out one after another would be, and one past them is not taken: it is given up
			// as a turn that failed, and the turn asked for its other readings first. A loop of one
			// turn has no next to stop.
			var nullable = FirstSets.Nullable(body, _graph);
			var stands   = !nullable && repeat?.Max != 1 && FirstSets.StandsStill(body, _graph);

			// A negative look that begins the turn records nothing (EmitLookahead), but by the rule: below the fewest
			// turns, the loop refuses where the turn began with nothing said, as the look would have.
			// Not in the seam or what it calls, where the look would have recorded nothing either.
			var quiet = (body is Node.Sequence { Nodes: [Node.Lookahead(false, _) first, ..] } ? first : body as Node.Lookahead) is { IsPositive: false } heading
				? heading
				: null;

			if (quiet is not null)
				machine._quietLooks.Add(quiet);

			// Nor does the door below the fewest turns, where the look is what the door stands for:
			// `(?!'\n' & any)+` in the trivia, shut at a line break, said "anything but '\n'" there.
			// The turn is tried instead: the look refuses silently, and a terminal after it — `any`
			// at the end of the input — records its own refusal, as the engine's scan does.
			var silent = quiet is not null && machine.SeamReached.Contains(owner);
			var says   = quiet is not null && !silent;

			var (call, undo, opens, leaves) = Called(body, inside);

			// Where the turn is one call and nothing else, that call (EmitCall names it as any call).
			var bareTurn = _calledBare;

			// Whether a turn that held may leave a way a retry can still move (Machine._leaves).
			var live = _calledLive;

			// Whether the turn is handed the ceiling it leaves, and so moves what the next one begins under.
			var moves = _calledCeils;

			// `(?!X & any)*` goes straight to where X may begin (Machine.UntilStops). Where a
			// turn may be asked back, the turns passed over are one way, as a run's are
			// (EmitRun); not where the fewest turns would have to be counted against it. The turns
			// of a choice (UntilScan.Through) only where none is asked back.
			var until = repeat is not null && (settled || min is null) && machine.UntilStops(repeat) is { } stopping &&
				(settled || stopping.Through is null)
					? stopping
					: null;

			// A replay of turns that do nothing but recognize steps over them to the last it took
			// rather than calling each again (Ways_DotGram.Places). What a replay reads there is the
			// same decisions in the same places: the turn where it stands is the one the last reading
			// stopped at, or the one a retry moved since, whichever comes first. A turn that opens no
			// way is one way, so the turns are ways side by side from the first and the one to stand
			// at is a subtraction. A turn that opens ways of its own — an optional tail inside it, a
			// choice — has them between its way and the next turn's. The first replay calls the turns
			// again, as it always did, and writes each down as it goes: beside its place, the turn
			// written down before it, and beside the first turn's way, the last one. A replay that
			// finds them written down walks back from the last to the first that is still on the tape:
			// a way it passes is one a retry cut, and leaves the chain there, so no way is walked over
			// twice. The first reading writes nothing down, not even that nothing is: that the turns
			// are written down is said in the first turn's way itself (Ways_DotGram.Chain), which a
			// way opened again in its place does not say. So a turn read once costs what it did before
			// any of this (written down on the first reading, every turn of a quoted string or a
			// domain literal in an address list cost 10-24% more, and most of them are never
			// replayed). Without this a refusal after n such turns gave each one back by calling every
			// turn before it again, n²/2 calls: an open tag of n attributes that never reaches its '>'
			// (`'<' & Name & Attr* & '>'`, an attribute's optional value beginning with the space the
			// next attribute begins with). Any turn in a trace build is called again, which reports
			// every call. Not where there is a most, as for a run: the turns a replay could step over
			// are then as few as the most.
			//
			// A turn that leaves a value behind, whatever else it does, is stepped over the same way,
			// but only by a replay that builds nothing (Machine.StepsUnbuilt), which the reader asks
			// where it finds the turns written down: what such a turn recognized is on the tape, and
			// nothing reads what it would have built. The replay that builds calls every
			// turn and writes none down, and what was written down before it is forgotten there: the
			// first replay that builds nothing after it writes the turns down again, and the ones
			// after that step. Without this the refusal of a list of n values, each of which came back
			// with a way still open, read the rule again from its start for every one of those ways.
			//
			// A turn that is handed the ceiling moves what the next one begins under: the step of a
			// rule read at strengths. The ceiling such a turn began under is written down beside it and
			// taken up again where a replay steps to it (Ways_DotGram.Ceilings), whether the turn
			// builds or only recognizes. It is the replay that writes it, as it writes the turns of a
			// repetition whose turns open ways, so the first reading of a fold writes no ceiling.
			var folded     = _ceils && repeat is not null && _graph.Folds.TryGetValue(owner, out var folding) && ReferenceEquals(folding.Loop, repeat);
			var plain      = max is null && undo.Length == 0 && until is null && !analyzing && machine.Tracing is null;
			var ceilinged  = folded || moves;
			var recognizes = plain && machine.OnlyRecognizes(body);
			var builds     = plain && !recognizes && !CallsOpeningTurnsAgain.Value && machine.StepsUnbuilt(owner, body);
			var steps      = !settled && (recognizes && !((opens || ceilinged) && CallsOpeningTurnsAgain.Value) || builds);
			var head       = steps ? $"h{_ways++}" : null;
			var chain      = steps && (opens || ceilinged || builds);
			var ceils      = moves && chain;

			// A repetition nothing can ask a turn back from keeps no way per turn, and its turns come
			// back with ways open all the same: whatever retries around it gives each of them back, and
			// every give-back called every turn before the way that changed. Such a repetition stamps
			// the place on the tape where it first offers a turn (Ways_DotGram.Stamps), and a replay
			// that finds the stamp writes its turns down beside the first way each one opened: one
			// that finds them written down goes on from the last turn that began before the way that
			// changed, or from where the repetition ended where that way is past it. The first reading
			// pays for that stamp and for nothing else, so it is written only where a turn that held
			// may leave a way a retry can still move, and something after the loop may fail and have
			// it moved: a turn whose ways are all spent where it ends is never read again from inside,
			// and neither is one at the end of what keeps its first reading. Not where a turn may stand
			// still, which is given a way of its own, nor where it moves the ceiling.
			var own        = settled && !stands && !ends && opens && live && !moves && !CallsOpeningTurnsAgain.Value &&
				(recognizes || builds)
				? $"h{_ways++}"
				: null;

			if (turn is not null)
				code.Line($"var {turn} = 0;");

			if (head is not null)
			{
				machine.KeepsPlaces = true;
				code.Line($"var {head} = -1;");
			}

			if (chain)
				machine.ChainsTurns = true;

			if (ceils)
				machine.KeepsCeilings = true;

			// The repetition's stamp, where it first offers a turn: written by the first reading,
			// which writes nothing else, and found by a replay, which writes the turns down from here
			// on and, where an earlier one did and said so beside the stamp, steps over them — to where
			// the repetition ended, which leaves the loop, or to the last turn that began before the way
			// that changed. A reading that builds steps over nothing and writes nothing down, as where
			// every turn has a way: it takes back what the stamp said, and goes on as the reading that
			// stamped it does. The repetition is named by a number of its own in the machine, as two of
			// them may come to one place on the tape.
			//
			// Where there is no fewest, the first turn is offered where the loop begins, and the
			// stamp is written or found there, once the door has let the first turn in: the loop is
			// written twice, once for each reading, and each asks the door at the end of a turn for
			// the next. The first reading's asks nothing about the stamp, and only the replay's writes
			// turns down and where the repetition ended. Asked in one loop, on every turn, that was two
			// thirds of what the stamp cost the strict address lists of comments, a text that is never
			// refused; and asked before the door, it cost the parameters of structured fields, which
			// are mostly none. The `own` local is below zero where nothing is to be written down: -1
			// until a repetition with a fewest offers its first turn, -2 where this reading stamped
			// it; and then its notes (Ways_DotGram.Notes).
			var repetition = own is not null ? machine.Stamped++ : 0;
			var peeled     = own is not null && min is null;
			var outer      = code;

			// Where in the loop as it is first written its parts are: the door, the line that leaves
			// where it is shut, the turn, and the lines that write the turn down.
			var turning    = (From: 0, Door: 0, Shut: 0, Shutting: 0, To: 0);
			var noting     = (From: 0, To: 0);

			void FindStamp()
			{
				code.Line($"{own} = ways.Stamped({repetition}, p);");
				code.Line();

				if (builds)
				{
					using (code.Block("if (unbuilt == 0)"))
					{
						code.Line($"ways.Unclose({own});");
						code.Line($"{own} = -2;");
					}
				}

				// Notes that say where the repetition ended come back as their complement. Where to go
				// on comes back as the answer, below zero where it is past the repetition: handed `ref p`,
				// the place would live in memory for the whole method.
				using (code.Block(builds ? $"else if ({own} < 0)" : $"if ({own} < 0)"))
				{
					var stepped = $"q{own}";

					code.Line($"{own} = ~{own};");
					code.Line($"var {stepped} = ways.Step({own}, p);");
					code.Line();

					using (code.Block($"if ({stepped} < 0)"))
					{
						code.Line($"p = ~{stepped};");
						code.Line("break;");
					}

					code.Line();
					code.Line($"p = {stepped};");
				}
			}

			if (own is not null)
			{
				machine.StepsTurns = true;
				code.Line($"var {own} = {(peeled ? -2 : -1)};");
			}

			// Written once, here, and copied into both branches below: a turn written twice would
			// ask its door and count its locals twice.
			if (peeled)
			{
				code.Line();
				code = new Writer(0);
			}

			using (code.Block("while (true)"))
			{
				turning.From = code.Length;
				TakeUpCeiling(code, repeat);

				if (max is { } limit)
				{
					code.Line($"if ({turn} >= {limit})");
					code.Then("break;");
					code.Line();
				}

				if (until is not null)
				{
					_character = true;
					_opened   |= machine.EmitUntilSkip(code, until, turns: turn, gave: settled ? null : $"d{_ways++}");
					code.Line();
				}

				var way   = _ways++;
				var stops = min is not null ? $"{turn} >= {min}" : null;

				// Only where nothing is recorded. A reading that records tries the turn anyway,
				// as the engine does, so that what refused it is said: where the loop ends and
				// what follows it refuses too, the turn's refusal is half of the message, and
				// without it a parse refused past the loop said only that it did not match. Not
				// in a rule the engine reads as a scan — a word — nor in the seam or what it calls,
				// which the engine reads without recording what they refuse.
				// Nor a turn that would run code of the host before its first item
				// (RunsCodeBeforeItsFirstItem): what the reading that records does must not
				// change what the quiet one answered.
				var tries = !machine.EngineScans(owner) && !machine.SeamReached.Contains(owner) &&
					!machine.RunsCodeBeforeItsFirstItem(body);

				// The turn is not tried where the token in hand cannot begin it — the same
				// door the reading over kinds has, and for the same two reasons: a turn that
				// cannot begin is the loop ending and not a failure to record, and a turn not
				// tried is a call not made.
				if (Door([body]) is { } door)
				{
					var open = $"o{_ways++}";

					code.Line($"var {open} = {machine.RawWithin("p")};");
					code.Line();

					using (code.Block($"if ({open})"))
					{
						code.Line($"c = {machine.ReadAt("p")};");
						code.Line($"{open} = {door};");
					}

					code.Line();

					// Shut on the quiet reading alone, where there is one. A machine every reading of
					// which records — a reader fed through a window — shuts it once the fewest turns
					// are read, where the loop ends and nothing is recorded, and tries the turn below
					// them, so that what refused it is said: shut there, it answered from the door
					// what its string form answered from the turn (§7.5).
					var quietly = tries && machine.Quiets;
					var loudly  = min is not null && (tries && !machine.Quiets || silent);

					// Below the fewest a shut door is the rule failing, and what the turn would have begun with is
					// said at the door (below): the door's own items.
					var owed = min is not null && !loudly;
					var closed = Site(repeat ?? body, 0, () => new DoorSite
					{
						Begins     = Doorway([body])!.Ranges,
						QuietOnly  = quietly,
						PastFewest = loudly,
						Items      = owed ? Said(machine.ReaderDisplays(body)) : [],
						Furthest   = !owed || !quietly,
					});

					// Nor below where the quiet reading got (FromTheQuiet): what the turn would say
					// there is wiped when the furthest refusal moves on.
					var shut = quietly && FromTheQuiet(body)
						? $"if (!{open} && (failure.Quiet || p < failure.Doors))"
						: quietly
						? $"if (!{open} && failure.Quiet)"
						: loudly
						? $"if (!{open} && {turn} >= {min})"
						: $"if (!{open})";

					using (code.Block(shut))
					{
						// A door that does not open below the minimum is not the loop ending
						// but the rule failing, and says what it wanted. Where the reading that
						// records tries the turn instead, this is the quiet reading's path alone,
						// and the furthest it writes down is not written here: the turn tried may
						// say nothing at all, refused by a look before its first item.
						if (owed)
						{
							using (code.Block($"if ({turn} < {min})"))
								Refused(code, Wanting(closed), furthest: !quietly);

							code.Line();
						}

						// The fold's note of its tails is the quiet reading's path alone where the turn
						// is tried instead (found by review: the turn tried may say nothing, and the
						// note would then have put the furthest past what was recorded).
						if (repeat is not null)
							NoteTails(code, repeat, body, furthest: !quietly);

						// Where the reader says refusals by the rule and the reading that records shuts the door too, the turn
						// not tried is told the recorder.
						if (!quietly && stoppedNode is not null && Stopped(stoppedNode) is { } stopped)
							code.Line(stopped);

						turning.Shut = code.Length;
						code.Line("break;");
						turning.Shutting = code.Length;
					}

					code.Line();
				}

				turning.Door = code.Length;

				// A loop nothing can ask a turn back from has no way to record — but for one whose
				// turn may stand still: given up, it leaves by its way, which takes the ways the turn
				// opened with it, so that nothing asks the turn for another reading afterwards.
				var records = !settled || stands;

				if (records)
				{
					// Both branches below set the way, unless they stand under the minimum's test.
					code.Line(stops is null ? $"int w{way};" : $"var w{way} = -1;");
					code.Line($"var d{way} = 0;");
					code.Line();

					// Below the minimum there is nothing to offer: stopping there is not a
					// reading the repetition has.
					var offering = stops is null ? null : code.Block($"if ({stops})");

					using (code.Block("if (ways.Cursor < ways.Count)"))
					{
						code.Line($"w{way} = ways.Cursor;");

						if (head is not null)
						{
							code.Line();

							// A reading that builds calls every turn again and steps over none, so it writes
							// none down either: it only takes back what a reading before it wrote, whose turns
							// above the way that changed are cut from the tape and not from what was written.
							// The head stays below zero for it, at -2, and the turns after the first write
							// nothing. One give-back in a loop is what a text that is accepted commonly has,
							// and it is read so: written down there, every turn cost a text that was never
							// going to be refused what only a refusal gets back.
							if (builds)
							{
								using (code.Block($"if ({head} == -1 && unbuilt == 0)"))
								{
									code.Line($"ways.Unchain(w{way});");
									code.Line($"{head} = -2;");
								}

								code.Line();
							}

							using (code.Block(builds ? $"if ({head} == -1)" : $"if ({head} < 0)"))
							{
								code.Line($"{head} = w{way};");

								// A replay writes its turns down as it reads them, and one that finds them written
								// down already steps over them: the first turn's way says so itself, by two more
								// than the alternative it is in force at. The walk ends at that way at the latest,
								// which is on the tape, and the chain is cut where it ends: the turns read again
								// from here are written down after the one stepped to. Past the fewest, the count
								// of turns is only ever held to the fewest, which it already reached where the
								// first way was opened: the turns stepped over leave it.
								if (chain)
								{
									code.Line();

									using (code.Block($"if (ways.Items[w{way} * 2] >= 2)"))
									{
										code.Line($"w{way} = ways.Places[{head} * 2 + 1];");
										code.Line();
										code.Line($"while (w{way} >= ways.Count)");
										code.Then($"w{way} = ways.Places[w{way} * 2 + 1];");
										code.Line();
										code.Line($"ways.Places[{head} * 2 + 1] = w{way};");
										code.Line();

										// The first turn begins where the loop does. The ceiling is the one the
										// turns stepped over left for this one, which the top of the turn took
										// up before it was known where the turn is.
										if (ceils)
										{
											using (code.Block($"if (w{way} != {head})"))
											{
												code.Line($"p = ways.Places[w{way} * 2];");
												code.Line(folded ? $"ceiling = ceiled = ways.Ceilings[w{way}];" : $"ceiled = ways.Ceilings[w{way}];");
											}
										}
										else
										{
											code.Line($"if (w{way} != {head})");
											code.Then($"p = ways.Places[w{way} * 2];");
										}
									}

									code.Line("else");
									code.Then($"ways.Chain({head});");
								}
								else
								{
									code.Line($"w{way} = global::System.Math.Min(ways.Places[w{way} * 2 + 1], ways.Count - 1);");
									code.Line($"p = ways.Places[w{way} * 2];");

									if (turn is not null)
										code.Line($"{turn} += w{way} - {head};");
								}
							}

							// A turn after the first that a replay reads again began where the first turn's way
							// was read again too, in this reading of the loop: it is written down, unless the
							// reading builds.
							var later = builds ? $"else if ({head} >= 0)" : "else";

							if (chain && ceils)
							{
								using (code.Block(later))
								{
									code.Line($"ways.Place({head}, w{way}, p);");
									code.Line($"ways.Ceil(w{way}, ceiled);");
								}
							}
							else if (chain)
							{
								code.Line(later);
								code.Then($"ways.Place({head}, w{way}, p);");
							}

							code.Line();
							code.Line(chain ? $"d{way} = ways.Items[w{way} * 2] & 1;" : $"d{way} = ways.Items[w{way} * 2];");
							code.Line($"ways.Cursor = w{way} + 1;");
						}
						else
						{
							code.Line($"d{way} = ways.Items[w{way} * 2];");
							code.Line("ways.Cursor++;");
						}
					}

					code.Line("else");

					// A turn the first reading takes opens its way and writes nothing down, whether a
					// replay will step over the turns or not: only a replay writes them down, as it reads
					// them again. Where the turns open no way of their own, their places are written as
					// they are opened, side by side.
					if (head is not null && !chain)
						using (code.Block(""))
						{
							code.Line($"w{way} = {Opening("0, 1, p")};");
							code.Line();
							code.Line($"if ({head} < 0)");
							code.Then($"{head} = w{way};");
						}
					else
						using (code.Block(""))
							code.Line($"w{way} = {Opening("1")};");

					code.Line();
					code.Line($"if (d{way} == 1)");
					code.Then("break;");

					offering?.Dispose();

					code.Line();
				}
				else if (own is not null && !peeled)
				{
					// Past the fewest turns, where the stamp is written or found as the first turn after
					// them is offered. That turn was read from here before, so the door that let it in is
					// not asked again.
					using (code.Block($"if ({own} == -1 && {stops})"))
					{
						using (code.Block("if (ways.Cursor < ways.Count)"))
							FindStamp();

						using (code.Block("else"))
						{
							code.Line("ways.Stamp();");
							code.Line($"{own} = -2;");
						}
					}

					code.Line();
				}

				// The turn is asked for every reading it has before it is called spent,
				// which is the alternative's rule (EmitChoiceOverCharacters) over again.
				var segment = _ways++;
				var took    = $"q{_calls++}";
				var defers  = opens && Defers(RetrySite.Turn);

				if (analyzing)
					machine.NoteRetrySite(owner, body);

				if (opens)
					code.Line($"var s{segment}  = ways.Cursor;");
				if (defers)
					code.Line(DeclareDeferral(segment.ToString()));

				// A reading that stood still past the fewest, read as one that failed.
				var still = stands ? stops is null ? $"if ({took} == p)" : $"if ({took} == p && {stops})" : null;

				// What a failure puts back where nothing asks the part again.
				var failing = new List<string>();

				// The gathered members are put back where the turn may leave one pushed: where it
				// failed and may, where it stood still, and after an attempt a deferring loop reads again.
				var gathered = leaves || still is not null || defers;

				foreach (var line in machine.Carrier.MarkRecords($"lm{segment}"))
					code.Line(line);
				if (gathered)
					foreach (var line in machine.Carrier.MarkGathered(owner, $"rr{segment}"))
						code.Line(line);

				// A turn that is one call of a rule that reads one lexeme says it by its name, as the call says it
				// anywhere else.
				var named = bareTurn is { } bareCall ? Lexeme(code, bareCall, bareCall.Rule, took) : null;

				// Set by the call below before anything reads it, in the loop or without one.
				code.Line($"int {took};");
				code.Line();

				if (opens)
				{
					// The failure branch puts back the records and the gathered members and no
					// more: what a part wrote is undone only once the turn is given up, below.
					var restore = Restore(segment, "", gathered);

					using (code.Block("while (true)"))
					{
						if (named is { } naming)
							code.Line(naming.Before);

						code.Line($"{took} = {call};");
						named?.After();
						code.Line();

						// Given up as it stands, its other readings not asked for: a turn that stood
						// still ends the repetition, whatever else it could have read.
						if (still is not null)
						{
							using (code.Block(still))
							{
								foreach (var line in restore)
									code.Line(line);
								if (defers)
									Undeferred(code, segment.ToString());
								code.Line($"{took} = -1;");
								code.Line("break;");
							}

							code.Line();
						}

						Stood(code, took, segment, defers, restore);
						code.Line();
						foreach (var line in restore)
							code.Line(line);
						if (!defers || restore.Count > 0)
							code.Line();
						Retried(code, segment, defers);
						code.Line("break;");
					}
				}
				else
				{
					if (named is { } naming)
						code.Line(naming.Before);

					code.Line($"{took} = {call};");
					named?.After();
					code.Line();

					if (still is not null)
					{
						code.Line(still);
						code.Then($"{took} = -1;");
						code.Line();
					}

					// Put back on the failing branch below, which tests the same answer.
					failing = Restore(segment, "", gathered);
				}

				if (opens)
					code.Line();

				using (code.Block($"if ({took} < 0)"))
				{
					foreach (var line in failing)
						code.Line(line);

					if (failing.Count > 0 && undo.Length > 0)
						code.Line();

					if (undo.Length > 0)
					{
						code.Line(undo);
						code.Line();
					}

					// Where a replay writes the turns down, the first turn's way may say so, in both its
					// integers (Ways_DotGram.Chain): written whole here, it stops and is spent whatever
					// it said, and the turns after it are cut from the tape with what was written down.
					var stopped = chain ? $"ways.Next(w{way}, 1, 1);" : $"ways.Next(w{way}, 1);";

					if (stops is null)
					{
						if (records)
							code.Line(stopped);
					}
					else
					{
						// The turn is spent, so the way that offered it now says "stopped
						// here" — and a turn short of the minimum is not a stop but a
						// refusal, which the body has already said everything about.
						if (records)
						{
							code.Line($"if ({stops})");
							code.Then(stopped);
							code.Line();
						}

						if (says)
						{
							using (code.Block($"if ({turn} < {min})"))
							{
								code.Line(Refusal(Wanted.None));
								code.Line(Fails());
							}
						}
						else
						{
							code.Line($"if ({turn} < {min})");
							code.Then(Fails());
						}
					}

					code.Line();
					code.Line("break;");
				}

				code.Line();

				// A turn that opened a way is written down beside the first it opened, by a reading
				// that read the repetition's own way again: before a turn that took nothing ends the
				// loop, whose ways stand as any turn's do.
				if (own is not null)
				{
					noting.From = code.Length;
					code.Line($"if ({own} >= 0 && ways.Cursor > s{segment})");
					code.Then($"ways.Note({own}, s{segment}, p);");
					code.Line();
					noting.To = code.Length;
				}

				if (nullable)
				{
					code.Line($"if ({took} == p)");
					code.Then("break;");
					code.Line();
				}

				code.Line($"p = {took};");

				if (turn is not null)
					code.Line($"{turn}++;");

				turning.To = code.Length;
			}

			// Where the turns stopped, for the replay that steps over them: the last way they took,
			// where they are ways side by side. A chain of them says it as it is written down.
			if (head is not null && !chain)
			{
				code.Line();
				code.Line($"if ({head} >= 0)");
				code.Then($"ways.Places[{head} * 2 + 1] = ways.Cursor - 1;");
			}

			// And where a repetition that keeps no way per turn ended, where a replay found its stamp.
			if (peeled)
			{
				// The lines as the loop holds them, one tab in: written whole, each in a loop or a block
				// of its own, they stand where they stood. The door is asked once before the loop, and
				// then after every turn; in a block of its own there, as it declares what it reads. A
				// door shut there says so in the `own` local, at -3, and the repetition has no turns:
				// without a jump, which not every target has.
				var loop   = code.ToString();
				var door   = loop.Substring(turning.From, turning.Door - turning.From).TrimEnd() + Lines.Ending;
				var asks   = door.Trim().Length > 0;
				var turns  = loop.Substring(turning.Door, turning.To - turning.Door);
				var shuts  = turning.Shutting > turning.Shut;
				var going  = $"q{own}";

				code = outer;

				if (asks)
				{
					var asked = shuts
						? loop.Substring(turning.From, turning.Shut - turning.From) +
						  loop.Substring(turning.Shut, turning.Shutting - turning.Shut).Replace("break;", $"{own} = -3;") +
						  loop.Substring(turning.Shutting, turning.Door - turning.Shutting).TrimEnd() + Lines.Ending
						: door;

					code.Write("{" + Lines.Ending + asked + "}" + Lines.Ending);
					code.Line();
				}

				using (shuts ? code.Block($"if ({own} == -2)") : null)
				{
					using (code.Block("if (ways.Cursor == ways.Count)"))
					{
						code.Line("ways.Stamp();");
						code.Line();
						Rotated(turns.Remove(noting.From - turning.Door, noting.To - noting.From));
					}

					using (code.Block("else"))
					{
						// Where to go on comes back as the answer, below zero where it is past the
						// repetition, which then has no turns to read.
						code.Line($"{own} = ways.Stamped({repetition}, p);");
						code.Line($"var {going} = p;");
						code.Line();

						if (builds)
						{
							using (code.Block("if (unbuilt == 0)"))
							{
								code.Line($"ways.Unclose({own});");
								code.Line($"{own} = -2;");
							}
						}

						using (code.Block(builds ? $"else if ({own} < 0)" : $"if ({own} < 0)"))
						{
							code.Line($"{own} = ~{own};");
							code.Line($"{going} = ways.Step({own}, p);");
						}

						code.Line();

						using (code.Block($"if ({going} >= 0)"))
						{
							code.Line($"p = {going};");
							code.Line();
							Rotated(turns);
						}

						code.Line("else");
						code.Then($"p = ~{going};");
						code.Line();
						code.Line($"if ({own} >= 0)");
						code.Then($"ways.Close({own}, p);");
					}
				}

				// A turn, and then the door for the next.
				void Rotated(string turned)
				{
					code.Write("while (true)" + Lines.Ending + "{" + Lines.Ending + turned + (asks ? Lines.Ending + door : "") + "}" + Lines.Ending);
				}
			}
			else if (own is not null)
			{
				code.Line();
				code.Line($"if ({own} >= 0)");
				code.Then($"ways.Close({own}, p);");
			}

			// A count whose most is below its fewest stops at the most and is short of the
			// fewest there: one more turn was wanted. A repetition's bounds never cross.
			if (repeat is null && min is not null && max is not null)
			{
				code.Line();

				using (code.Block($"if ({turn} < {min})"))
					Refused(code, Expected(repeat ?? body, 0, () => new ShortSite { Items = Said(machine.ReaderDisplays(body)) }));
			}
		}

		/// <summary>
		/// A group in braces: its first reading is its only one.
		/// </summary>
		/// <remarks>
		/// Over kinds every reading is already the only one, and the braces say nothing the
		/// rendering does not. Over characters the group is asked for a reading until it has
		/// one, and then what it decided is sealed: nothing after it may come back into it.
		/// </remarks>
		void EmitAtomic(Writer code, Node kept, FollowSets.Continuation following, bool loaded)
		{
			if (!_tape)
			{
				Emit(code, kept, following, loaded);

				return;
			}

			// Inside, the group is sealed. "Nothing after it may come back into it" is a
			// statement about the continuation, and the group's contents are entitled to hear
			// it: what ends the group is the seal, so a repetition standing at the end of one is
			// never asked for a shorter reading and owes no way per turn. `trivia = { (Space |
			// LineComment | BlockComment)* }` is the shape this is written for, and it is in
			// every grammar that spaces its operands: it was opening a way for every character
			// of whitespace and sealing all of them a moment later. What follows inside the
			// group is threaded as it always was — `{ A* & B }` still hands B's first set to
			// the star before it, and `{ A* & ?!B }` what the refusal lets through.
			var segment             = _ways++;
			var took                = $"q{_calls++}";
			var live                = ObservedLive;
			var (call, undo, opens, leaves) = Called(kept, FollowSets.Continuation.Sealed);

			// What the group opened is sealed where it ends: none of it is left to be moved.
			ObservedLive = live;

			// Where nothing under the group can open a way, there is nothing to take back into it
			// and nothing to seal: the loop never went round, the seal spent nothing, and the one
			// `ways.` it wrote was all that gave a reader carrying immediately a Ways to rent (FIX's
			// Tag, `{ ['1'..'9'] & ['0'..'9']* }`, twice a field). A failure inside is a failure of
			// the part, which whoever marked the records puts back, as for any other part.
			if (!opens)
			{
				code.Line($"var {took} = {call};");
				code.Line($"if ({took} < 0)");
				code.Then(Fails());
				code.Line($"p = {took};");

				return;
			}

			var defers  = Defers(RetrySite.Atomic);
			var restore = Restore(segment, undo, leaves || defers);

			code.Line($"var s{segment}  = ways.Cursor;");
			if (defers)
				code.Line(DeclareDeferral(segment.ToString()));
			foreach (var line in machine.Carrier.MarkRecords($"lm{segment}"))
				code.Line(line);
			if (leaves || defers)
				foreach (var line in machine.Carrier.MarkGathered(owner, $"rr{segment}"))
					code.Line(line);
			// Set first thing in the loop below, which leaves only after it is.
			code.Line($"int {took};");
			code.Line();

			// The replay, where there is one, reads before the seal below: what is sealed is the
			// attempt that stands, built.
			using (code.Block("while (true)"))
			{
				code.Line($"{took} = {call};");
				code.Line();
				Stood(code, took, segment, defers, restore);
				code.Line();
				foreach (var line in restore)
					code.Line(line);

				if (!defers || restore.Count > 0)
					code.Line();
				Retried(code, segment, defers);
				code.Line("break;");
			}

			code.Line();
			code.Line($"if ({took} < 0)");
			code.Then(Fails());
			code.Line();
			code.Line($"ways.Seal(s{segment});");
			code.Line($"p = {took};");
		}

		/// <summary>
		/// Whether a choice among <paramref name="alternatives"/> writes a way on the tape
		/// (<see cref="WriteProofs.Choice"/>): proved by the first pass over the rules, which notes it
		/// for the plan, and read from the plan by every pass once the machine is planned.
		/// </summary>
		bool WritesAWay(IReadOnlyList<Node> alternatives, FollowSets.Continuation following)
		{
			var context = WriteContext.OfChoice(following.Taught.Plain);

			if (machine.Plan is { } plan)
				return Planned(plan).Of(owner, alternatives[0], alternatives.Count, context).WritesAWay;

			if (machine.Writes.Held(owner, alternatives[0], alternatives.Count, context) is { } held)
				return held.WritesAWay;

			var decision = machine._graph.SealedClimbs.Contains(owner) && machine._graph.SealedNodes.Contains(alternatives[0])
				? WriteDecision.By(WriteProof.SealedClimb)
				: machine._proofs.Choice(alternatives, following.Taught.Plain);

			machine.Writes.Record(owner, alternatives[0], alternatives.Count, context, decision);

			return decision.WritesAWay;
		}

		/// <summary>
		/// Whether a repetition writes a way on the tape (<see cref="WriteProofs.Repetition"/>), proved
		/// and read as a choice's is. What it is decided against is what follows it, the rule's trivia,
		/// and the stop it is read past where the sequence it stands in put one before what follows.
		/// </summary>
		bool WritesAWay(Node.Repeat repeat, FollowSets.Continuation following)
		{
			(char Stop, FollowSets.Continuation Beyond)? stopped =
				_stopAfter is var (at, stop, beyond) && ReferenceEquals(at, repeat) ? (stop, beyond) : null;

			var context = WriteContext.OfRepetition(following.Taught, machine._seam, stopped);

			if (machine.Plan is { } plan)
				return Planned(plan).Of(owner, repeat, 0, context).WritesAWay;

			if (machine.Writes.Held(owner, repeat, 0, context) is { } held)
				return held.WritesAWay;

			var decision = machine._graph.SealedClimbs.Contains(owner) && machine._graph.SealedNodes.Contains(repeat)
				? WriteDecision.By(WriteProof.SealedClimb)
				: machine._proofs.Repetition(repeat, following.Taught, machine._seam, stopped);

			machine.Writes.Record(owner, repeat, 0, context, decision);

			return decision.WritesAWay;
		}

		static WriteDecisions Planned(MachinePlan plan)
		{
			return plan.Writes ?? throw new InvalidOperationException("A machine planned without readers prints a reader.");
		}

		/// <summary>
		/// The set a place of this reader names where it refuses (<see cref="Site"/>), declared.
		/// </summary>
		Wanted Expected<T>(Node at, int count, Func<T> site, IReadOnlyList<Node>? named = null)
			where T : RecordSite
		{
			return Wanting(Site(at, count, site, named));
		}

		/// <summary>
		/// What a place said by the first pass records where it refuses: its set of old, declared, or its code, where the
		/// reader says refusals by the rule and declares no set.
		/// </summary>
		Wanted Wanting(RecordSite site)
		{
			if (!machine.SaysByRule)
				return new Wanted(machine.DeclareExpected(site.Items), "-1");

			var wanted = Wanted.Of(machine.SaidPlaces.Code(site.Places));

			// On an item a look refuses, the place names nothing behind that look.
			return site.Refused.Count == 0 ? wanted : wanted with { Refused = site.Refused };
		}

		/// <summary>What a place records after an alternative it entered has failed (<see cref="RecordSite.AfterFailure"/>).</summary>
		Wanted AfterFailure(RecordSite site)
		{
			return machine.SaysByRule && site.AfterFailure is { } places
				? Wanted.Of(machine.SaidPlaces.Code(places))
				: Wanting(site);
		}

		/// <summary>
		/// What a place of this reader records where it refuses: said by the first pass over the rules,
		/// which notes it for the plan, and read from the plan by every pass once the machine is planned
		/// — but an entry's, which is printed only (<see cref="RecordSites"/>).
		/// </summary>
		/// <param name="at">The node the place stands at: a node of a settled copy is the node it was copied from.</param>
		/// <param name="count">How many alternatives a choice is read among from <paramref name="at"/>; 0 for any other place.</param>
		/// <param name="site">What the place records, said where nothing has said it yet.</param>
		/// <param name="named">
		/// For a place that names what several nodes begin with, merged — the alternatives of a choice, the body of a
		/// repetition — those nodes, whose places would name its items (<see cref="RecordSite.Places"/>); null for any
		/// other place.
		/// </param>
		T Site<T>(Node at, int count, Func<T> site, IReadOnlyList<Node>? named = null)
			where T : RecordSite
		{
			var graph = machine._graph;
			var rule  = graph.Counted(owner);
			var node  = graph.Original(at);

			if (machine.Plan is { } plan && !_entry)
			{
				var held = PlannedSites(plan).Of<T>(rule, node, count);

				// Asked by a test, the place is said again where it is printed: an answer that depended on what
				// the key does not hold — what follows the node, the seam — would differ here from the plan's.
				if (RecordSites.CheckedWhilePrinting && Placed(site(), rule, node, named) is var again && !held.SaysAs(again))
					throw new InvalidOperationException(
						$"A place of '{rule.Name}' at {node} is printed as {again} where the plan says {held}.");

				return held;
			}

			var sites = machine.Plan is { } printed ? PlannedSites(printed) : machine.RefusalSites;
			var made  = site();

			// A place said again keeps the places it was said with: they are said by its node and the nodes it names, which
			// its key holds, and working them out at every saying would cost the reader's every pass over its rules.
			if (sites.Held<T>(rule, node, count) is { } said)
				return sites.Record(rule, node, count, (T)made.At(said.Places, said.AfterFailure, said.Refused));

			return sites.Record(rule, node, count, Placed(made, rule, node, named));
		}

		/// <summary>
		/// A place with the places of the grammar that would name its items (<see cref="Machine.PlacesOf"/>). Asked by a
		/// test, one that has none throws: it would record nothing at all where the methods record by place.
		/// </summary>
		T Placed<T>(T site, RuleSymbol rule, Node node, IReadOnlyList<Node>? named)
			where T : RecordSite
		{
			var places = machine.PlacesOf(site, rule, node, named);

			if (RecordSites.CheckedWhilePrinting && places is null)
				throw new InvalidOperationException(
					$"A place of '{rule.Name}' at {node} ({typeof(T).Name}) is no place of the grammar's refusal facts.");

			// What records after an entered alternative failed: the walk stops at every look.
			IReadOnlyList<int>? after = null;

			if (site is DispatchSite && named is not null && places is not null)
			{
				var stopped = machine.RefusalPlaces().Begun(named, static _ => true, "*").Select(static one => one.ID).ToList();

				if (!stopped.SequenceEqual(places))
					after = stopped;
			}

			// What a place that merges beginnings names on an item a look of theirs refuses.
			var merged = named ?? (site, node) switch
			{
				(DoorSite or ShortSite or TailsSite, Node.Repeat repeat)   => [repeat.Body],
				(DoorSite or ShortSite or TailsSite, Node.Counted counted) => [counted.Body],
				_                                                          => null,
			};

			return (T)site.At(places, after, merged is not null && places is not null ? machine.RefusedBegins(merged, places) : null);
		}

		static RecordSites PlannedSites(MachinePlan plan)
		{
			return plan.Sites ?? throw new InvalidOperationException("A machine planned without readers prints a reader.");
		}

		/// <summary>Where each member of each group stands among <paramref name="alternatives"/>, by identity; -1 where it is none of them.</summary>
		static IReadOnlyList<IReadOnlyList<int>> Grouped(IReadOnlyList<Node> alternatives, IEnumerable<IReadOnlyList<Node>> groups)
		{
			var at = new Dictionary<Node, int>(alternatives.Count, NodeIdentity.Instance);

			for (var i = alternatives.Count - 1; i >= 0; i--)
				at[alternatives[i]] = i;

			return [.. groups.Select(group => (IReadOnlyList<int>)[.. group.Select(one => at.TryGetValue(one, out var index) ? index : -1)])];
		}

		/// <summary>The items of a display as a refusal says them: the same list where saying changes none of them.</summary>
		static IReadOnlyList<string> Said(IReadOnlyList<string> display)
		{
			for (var i = 0; i < display.Count; i++)
				if (!ReferenceEquals(Machine.Said(display[i]), display[i]))
					return [.. display.Select(Machine.Said)];

			return display;
		}

		/// <summary>
		/// Whether a loop of this rule's reading defers building on a give-back: what the machine
		/// decided for the site (<see cref="Machine.Deferral"/>), noted where the readers are being
		/// written rather than read through for the first time — and never in a trace build, whose
		/// sink would hear the attempt that stood twice.
		/// </summary>
		bool Defers(RetrySite site, bool noting = true)
		{
			return machine.Deferral(owner, site, noting: noting && !analyzing).Defers && machine.Tracing is null;
		}

		/// <summary>
		/// What a loop around a part puts back where the part failed, before the way is flipped:
		/// the records to the loop's mark, the gathered members to theirs, and the positions the
		/// part wrote where the site undoes those on a retry.
		/// </summary>
		/// <param name="gathered">Whether the gathered members are put back too: whether the part may leave one pushed (<see cref="Called"/>).</param>
		List<string> Restore(int segment, string undo, bool gathered)
		{
			var restore = new List<string>(machine.Carrier.UnwindRecords($"lm{segment}"));

			if (gathered)
				restore.AddRange(machine.Carrier.UnwindGathered(owner, $"rr{segment}"));

			if (undo.Length > 0)
				restore.Add(undo);

			return restore;
		}

		/// <summary>
		/// A part that reached somewhere ends the loop around it — or, where the loop defers
		/// building on a give-back, is read once more to build it (<see cref="Machine.Stood"/>).
		/// </summary>
		static void Stood(Writer code, string took, int segment, bool defers, IReadOnlyList<string> restore)
		{
			if (defers)
			{
				Machine.Stood(code, took, segment.ToString(), restore, ["break;"]);

				return;
			}

			code.Line($"if ({took} >= 0)");
			code.Then("break;");
		}

		/// <summary>The way flipped and the part asked again — where the loop defers, moving where it stands first (<see cref="Machine.Retried"/>).</summary>
		static void Retried(Writer code, int segment, bool defers)
		{
			if (defers)
			{
				using (code.Block($"if (ways.Cursor > s{segment} && ways.Retry(s{segment}))"))
					Machine.Retried(code, segment.ToString());

				code.Line();
				Undeferred(code, segment.ToString());
				code.Line();

				return;
			}

			code.Line($"if (ways.Cursor > s{segment} && ways.Retry(s{segment}))");
			code.Then("continue;");
			code.Line();
		}

		/// <summary>
		/// A guard or selector helper, handed what the rule has captured so far (§7.7).
		/// </summary>
		/// <remarks>
		/// A text capture is cut from the locals that hold it; a captured rule's value is
		/// built now, from the records already in the log, and stays built — the walk at
		/// the end skips what a guard built, so no factory runs twice. The predicate itself
		/// is a method of its own under a <c>#line</c> pointing at the grammar, handed the
		/// captures by name. A selector uses the same arguments and returns a branch index.
		/// </remarks>
		string EmitGuardCall(Writer code, Node.Guard guard, Node.SwitchSelection? selection = null)
		{
			var rule       = machine._owners[guard];
			var number     = machine._guards++;
			var method     = machine.Tag.Named("RecognizeGuard", number);
			var key        = machine.Tag.Named("RecognizeGuardKey", number);
			var helper     = new Writer(0);
			var parameters = new List<string>();
			var arguments  = new List<string>();
			var text       = guard.Text;
			var begun      = _part ? "start" : "pos";
			var mark       = _part ? "lmark" : "lm";

			var accumulator = machine.GuardAccumulator(rule, guard);
			var members     = machine.GuardMembers(rule, guard);

			_guardRuns.Clear();

			// A value the guard names is built already on a carrier that builds as it reads, and
			// what a construction under it threw is thrown now, where the tape would build it.
			if (machine.GuardAsksValue(rule, guard))
			{
				Carried(code, machine.Carrier.GuardAsks(
					mark,
					[.. machine.GuardFlaggedSlots(rule, guard).Select(static slot => $"r{slot}f")],
					machine.GuardAsksWider(rule, guard)));
			}

			if (CSharpEmitter.Uses(_graph, text, "parserText"))
			{
				parameters.Add((machine.BorrowedCaptures ? machine.CaptureSpanType : "string") + " parserText");
				arguments.Add(machine.Cut(begun, $"p - {begun}"));
			}

			if (CSharpEmitter.Uses(_graph, text, "parserSpan"))
			{
				parameters.Add("SourceSpan parserSpan");
				arguments.Add(machine.Span(begun, $"p - {begun}"));
			}

			if (_graph.ContextOf(rule) is { } contract && CSharpEmitter.Uses(_graph, text, "context"))
			{
				parameters.Add($"{contract} context");
				arguments.Add("context");
			}

			// The value so far (§4.3), where a guard in a step names it: the reader holds it as
			// `fold`, a value where the carrier builds as it reads and a record to build where
			// it does not.
			if (accumulator is { } named)
			{
				var build = machine.Carrier.BuildFold(rule, mark);

				if (build.Length > 0)
					code.Line(build);

				parameters.Add($"{machine._results.TypeOf(rule)} {ResultTypes.ParameterOf(named)}");
				arguments.Add(ValueAt(rule, "fold"));
			}

			foreach (var (member, slots) in members)
			{
				var handed = $"g{_guardLocals++}";
				var type   = member.Rule is null ? machine.BorrowedCaptures ? machine.CaptureSpanType : "string" : machine._results.ValueOf(member.Rule);

				parameters.Add(
					(member.IsSequence ? type + "[]" :
						!member.IsOptional || (machine.BorrowedCaptures && member.Rule is null) ? type :
						machine._results.Optional(type)) +
					" " + ResultTypes.ParameterOf(member));
				arguments.Add(handed);

				// A rule that hands back the text it captured is held as the text its call stood on, and is cut as one.
				if (member.Rule is null || slots.Count > 0 && machine.MemberOfSlot(rule, slots[0])?.Shape == MemberShape.Text)
				{
					var missing = machine.BorrowedCaptures ? machine.EmptyCapture : member.IsOptional ? "null" : "string.Empty";
					var cut     = machine.Cut(member, $"{handed}From", $"{handed}To - {handed}From");

					// A string the construction will want as well is kept for it: declared at the
					// method's start, where the construction can see it, and taken there where it
					// stands on the positions the construction would cut (ImmediateCarrier.PutText).
					if (machine.Carrier is ImmediateCarrier && !machine.BorrowedCaptures)
					{
						code.Line($"{handed}From = {First("a", "a", slots)};");
						code.Line($"{handed}To   = {First("a", "b", slots)};");
						code.Line($"{handed} = {handed}From < 0 ? {missing} : {cut};");

						_hoisted.Add($"var {handed}From = -1;");
						_hoisted.Add($"var {handed}To   = -1;");
						_hoisted.Add(member.IsOptional ? $"string? {handed} = null;" : $"var {handed} = string.Empty;");
						_guardTexts[member.Name] = handed;

						continue;
					}

					code.Line($"var {handed}From = {First("a", "a", slots)};");
					code.Line($"var {handed}To   = {First("a", "b", slots)};");
					code.Line($"var {handed} = {handed}From < 0 ? {missing} : {cut};");

					continue;
				}

				var build = type == "SourceSpan"
					? ""
					: machine.Carrier.Materialize("{0}", mark);

				if (!member.IsSequence)
				{
					code.Line($"var {handed}At = {machine.Carrier.FirstRecord(slots, member.Rule!)};");

					if (build.Length > 0)
						code.Line($"if (!({machine.Carrier.Absent(member.Rule!, handed + "At")})) {string.Format(build, handed + "At")}");

					// The second of these reads the record WITHOUT asking whether it is there, which is
					// what Machine.GuardCaptureAdmitsAbsence buys and what makes it load-bearing: where
					// that answer is wrong, this throws IndexOutOfRangeException rather than handing the
					// guard a wrong value — and it throws under Release as much as Debug, which the
					// engine rendering's Debug.Assert does not.
					code.Line(member.IsOptional
						? $"{machine._results.Optional(type)} {handed} = {machine.Carrier.Absent(member.Rule!, handed + "At")} ? default({machine._results.Optional(type)}) : {ValueAt(member.Rule!, handed + "At")};"
						// Declared and converted rather than `var`: the expression may be a record local the
						// rendering typed nullable (the flat path reads `int? r1`), and `var` would inherit
						// that and then not fit the parameter. The same idiom the factory call uses, and
						// the same cast: only where `T?` is a Nullable<T> (IsReferenceType).
						: $"{type} {handed} = {(machine.IsReferenceType(type) ? "" : $"({type})")}{ValueAt(member.Rule!, handed + "At")}!;");

					continue;
				}

				// Gathered turn by turn on the tape, and collected here the way the rule's end
				// would collect them.
				if (machine.Carrier.Gathered(code, Refs, slots, handed, type, build, member.Rule is null) is { } of)
					_guardRuns[member.Name] = (handed, of);
			}

			if (selection is null)
			{
				helper.Line($"static bool {method}({string.Join(", ", parameters)}) =>");
				CSharpEmitter.Handed(helper, machine._settings.Lines, guard.At, text + ";");
			}
			else
			{
				foreach (var type in new[] { "int", "uint", "long", "ulong", "string?" })
					helper.Line($"static {type} {key}({type} value) => value;");
				using (helper.Block($"static int {method}({string.Join(", ", parameters)})"))
				{
					helper.Line($"switch ({key}(");
					CSharpEmitter.Handed(helper, machine._settings.Lines, guard.At, text + "))");
					using (helper.Block(""))
					{
						for (var i = 0; i < selection.Labels.Count; i++)
							helper.Line((selection.Labels[i] is { } label ? $"case {label}" : "default") + $": return {i};");
						if (!selection.Labels.Contains(null))
							helper.Line("default: return -1;");
					}
				}
			}
			machine._extra.Add(helper.ToString());
			return $"{method}({string.Join(", ", arguments)})";
		}

		void EmitSelection(Writer code, Node.Choice choice, Node.SwitchSelection selection, FollowSets.Continuation following)
		{
			string call;
			if (_tape && machine._opens is { Count: > 0 })
			{
				// Replaying a decision inside the selected body must keep its selector's
				// answer. A way before this switch discards this sealed entry on retry. The answer is
				// kept one above its value: a refusal answers -1, and a negative reach on the tape
				// reads as the pointer of a spent stretch, which would end every retry at this entry.
				// A selection's stored answer must stay at or above zero: every answer the selector can give is.
				call = $"selected{_ways++}";
				code.Line($"int {call};");
				using (code.Block("if (ways.Cursor < ways.Count)"))
					code.Line($"{call} = ways.Items[ways.Cursor++ * 2] - 1;");
				code.Line("else");
				using (code.Block(""))
				{
					var selector = EmitGuardCall(code, selection.Selector, selection);
					code.Line($"{call} = {selector};");
					code.Line($"{Opening($"{call} + 1, {call} + 1")};");
				}
			}
			else
				call = EmitGuardCall(code, selection.Selector, selection);
			var apart = new PushedApart(this);
			using (code.Block($"switch ({call})"))
			{
				for (var i = 0; i < choice.Nodes.Count; i++)
				{
					code.Line($"case {i}:");
					using (code.Indent())
					using (code.Block(""))
					{
						apart.Next();
						Emit(code, choice.Nodes[i], following);
						code.Line("break;");
					}
				}
				code.Line("default:");
				using (code.Indent())
				{
					code.Line(Refusal(Wanted.None));
					code.Line(Fails());
				}
			}
			apart.Done();
		}

		/// <summary>
		/// Whether a quiet reading may ask for the token that follows a guard before it asks the guard.
		/// </summary>
		/// <remarks>
		/// <para>
		/// <c>name: QualifiedName &amp; when @(Callable(name)) &amp; '('</c> is how T-SQL reads a call, and
		/// it is tried at every name. For a column, the name's text was cut and the guard asked, and
		/// then the <c>(</c> was not there: a string and a call of the author's code for every column
		/// of a query, a twentieth of what reading an ordinary SELECT costs. A guard's answer depends
		/// on its arguments and the text alone (docs/syntax.md §7.2), so where the token is not there
		/// the reading fails whatever the guard would have said, and leaving without asking it changes
		/// nothing a quiet reading leaves behind: both refusals stand at the same place, and a quiet
		/// reading keeps the place and nothing else.
		/// </para>
		/// <para>
		/// The quiet reading only, which is the one every input pays for. A refused input is read
		/// again to be said, and that reading asks the guard first, as it is written, so the refusal
		/// is the guard's wherever the guard says no. Over tokens only, where one comparison says
		/// whether the token is there. A guard handed text alone: one handed a built value throws,
		/// where it is asked, what building that value threw (<c>ImmediateCarrier.GuardAsks</c>), and
		/// a reading that left first would not; and one handed the <c>context</c> is handed what the
		/// host keeps beside the reading, which is the host's to say when it is looked at. And not
		/// in a trace build, whose sink is told what every guard answered.
		/// </para>
		/// </remarks>
		bool TokenFirst(Node.Guard guard)
		{
			if (!machine.OverKinds || !machine.Quiets || machine.Tracing is not null)
				return false;

			var rule = machine._owners[guard];

			if (machine.GuardAsksValue(rule, guard) || machine.GuardAccumulator(rule, guard) is not null)
				return false;

			if (_graph.ContextOf(rule) is not null && CSharpEmitter.Uses(_graph, guard.Text, "context"))
				return false;

			foreach (var (member, slots) in machine.GuardMembers(rule, guard))
				if (member.Rule is not null && !(slots.Count > 0 && machine.MemberOfSlot(rule, slots[0])?.Shape == MemberShape.Text))
					return false;

			return true;
		}

		/// <summary>
		/// Whether so few tokens begin what follows a guard that the token in hand is worth asking for
		/// before the guard (<see cref="TokenFirst"/>): no more than four.
		/// </summary>
		/// <remarks>
		/// The question pays where the token is usually not there, and costs where it usually is. A
		/// name after a word, a bracket after a name, is one token of hundreds, and a reading tried at
		/// every word finds it now and then. An operand after an operator is there nearly every time:
		/// PostgreSQL's arithmetic asks a guard between the two at thirteen places, and asking for the
		/// operand's token first made its ordinary SELECT a quarter of a per cent slower.
		/// </remarks>
		static bool FewBegin(FirstSets.First begins)
		{
			var kinds = 0;

			foreach (var range in begins.Ranges)
				kinds += range.To - range.From + 1;

			return kinds <= 4;
		}

		void EmitGuard(Writer code, Node.Guard guard, Wanted? expected = null)
		{
			var call = EmitGuardCall(code, guard);

			// What the guard answered, told where the build traces.
			if (machine.Tracing is { } tracing)
				call = $"Guarded_DotGram({machine.TraceOf(guard)}, p, {call})";

			using (code.Block($"if (!{call})"))
			{
				if (expected is { } named)
					machine._expectedUsed.Add(named.Set);

				// Named, so that where nothing else is named here the refusal says this guard said
				// no (Machine.Guarded); a dispatched group's names what the other groups begin with.
				code.Line(Refusal(expected ?? GuardWanted(guard)));
				code.Line(Fails());
			}
		}

		/// <summary>What a guard that begins a dispatched group refuses with: the other groups' first tokens.</summary>
		Wanted? _guardRefuses;

		/// <summary>
		/// The guard a dispatched choice asks before naming the group it leads, for the refusal
		/// the widest group's call makes (<see cref="_refuseWith"/>).
		/// </summary>
		(Node.Guard Guard, Wanted Without)? _refuseUnless;

		/// <summary>
		/// A refusal that names <paramref name="expected"/> where the guard would let its group
		/// read, and <paramref name="without"/> where it would not. The guard is asked only when
		/// the refusal is recorded, so a reading that goes on pays nothing for it. Inside the
		/// trivia it is recorded only where the input ran out (<see cref="Seamed"/>), as
		/// <see cref="Refusal"/> records.
		/// </summary>
		void RefusedUnless(Writer code, Wanted expected, Node.Guard guard, Wanted without, (string Set, string Stood)? covered = null)
		{
			machine._expectedUsed.Add(expected.Set);
			machine._expectedUsed.Add(without.Set);

			// A text the guard reads is kept for the construction where the guard is asked on the
			// way in; asked again here, it must not take that place.
			var kept = new Dictionary<string, string>(_guardTexts, StringComparer.Ordinal);

			using (code.Block(Recording is { } recording ? $"if ({recording})" : ""))
			{
				var call = EmitGuardCall(code, guard);

				if (machine.SaysByRule)
				{
					machine.SaidPlaces.Used = true;
					code.Line($"{RefuseAt}(ref failure, p, {call} ? {CodeAt(expected, "p")} : {CodeAt(without, "p")});");
				}
				else
				{
					var named = ExpectedEither(call, expected.Set, without.Set);

					code.Line(covered is not { } over
						? $"{Refusing}(ref failure, p, {named});"
						: $"{Refusing}_Over(ref failure, p, {named}, {over.Set}, {over.Stood});");
				}
			}

			_guardTexts.Clear();

			foreach (var one in kept)
				_guardTexts[one.Key] = one.Value;

			code.Line(Fails());
		}

		/// <summary>The guard an alternative's reading begins with, through what builds or names it.</summary>
		static Node.Guard? LeadingGuard(Node alternative)
		{
			var read = alternative;

			while (true)
			{
				switch (read)
				{
					case Node.Construct(var built, _):
						read = built;
						continue;

					case Node.Capture(_, var captured):
						read = captured;
						continue;

					case Node.Sequence(var parts) when parts.Count > 0:
						read = parts[0];
						continue;

					default:
						return read as Node.Guard;
				}
			}
		}

		/// <summary>Whether an alternative's reading begins with a guard, through what builds or names it.</summary>
		static bool LeadsWithGuard(Node alternative)
		{
			return LeadingGuard(alternative) is not null;
		}

		int _guardLocals;

		/// <summary>
		/// The text members a guard of this method cut into a string, by name, and the local
		/// holding each: what the rule's construction may take instead of cutting it again.
		/// </summary>
		readonly Dictionary<string, string> _guardTexts = new(StringComparer.Ordinal);

		/// <summary>Those locals' declarations, for the method's start.</summary>
		readonly List<string> _hoisted = [];

		/// <summary>
		/// The gathered members the guard written last was handed as arrays, by name: the local
		/// holding each, and what the carrier said it is of (<see cref="ValueCarrier.Gathered"/>).
		/// The rule's record takes one instead of collecting the member again where the guard is
		/// the last thing written before it (<see cref="_guardLast"/>).
		/// </summary>
		readonly Dictionary<string, (string Local, string Of)> _guardRuns = new(StringComparer.Ordinal);

		/// <summary>
		/// Whether a guard is the last thing this method wrote, and in the block being written:
		/// set where a guard has been written, and cleared where any other node begins or ends,
		/// a sequence's end excepted (<see cref="EmitInside"/>).
		/// </summary>
		bool _guardLast;

		/// <summary>A record's value as a guard sees it.</summary>
		string ValueAt(RuleSymbol rule, string record)
		{
			return machine.Carrier.ValueOf(rule, record);
		}

		/// <summary>
		/// The test that the token in hand can begin a look's subject, asked before the subject is
		/// called; null where there is none to ask.
		/// </summary>
		/// <remarks>
		/// A subject that cannot begin with the token refuses at its first item, and that is all
		/// it does: nothing is recorded inside a look, by either reading, and having read nothing
		/// it cannot have run out of input. So the look's answer is known without the call — as a
		/// case label already answers a negative look whose subject it excludes. Not where the
		/// first sets cannot decide the subject, where the token is already known to be one it
		/// can begin with, where the subject runs code of the host or looks around before its
		/// first item (<see cref="Machine.RunsCodeBeforeItsFirstItem"/>,
		/// <see cref="Machine.LooksBeforeItsFirstItem"/>), where it is a call of a rule the JIT
		/// writes into the caller (<see cref="QuietDoors"/>), nor in a trace build, whose sink is
		/// told every reading as it was.
		/// </remarks>
		string? LookDoor(Node inside, bool loaded)
		{
			if (machine.Tracing is not null || machine.Decidable(inside) is not { Ends: false } first)
				return null;

			if (loaded && _dispatched is { IsKnown: true } chosen && first.IsKnown && first.Covers(chosen))
				return null;

			if (OpensToAll(first))
				return null;

			if (machine.RunsCodeBeforeItsFirstItem(inside) || machine.LooksBeforeItsFirstItem(inside))
				return null;

			if (Bare(inside) is { } bare && machine.Trivial(bare.Rule))
				return null;

			_character = true;

			return machine.RangesTest(first.Ranges, machine.Tabulate);
		}

		void EmitLookahead(Writer code, Node node, bool positive, Node inside, bool loaded = false)
		{
			// A negative look whose subject cannot begin with any token the case label
			// admits has been answered by the label: `?!Reserved & RegularIdentifier` is
			// dispatched on the word's kind, and inside the group the reserved kinds chose
			// there is nothing left to look for.
			if (!positive && loaded && _dispatched is { IsKnown: true } chosen &&
				machine.Decidable(inside) is { Ends: false } subject && !subject.Overlaps(chosen))
			{
				return;
			}

			var seen = $"q{_calls++}";
			var live = ObservedLive;

			// Inside, the body is sealed — the same continuation an atomic group hands its
			// contents (EmitAtomic), and the same reason: a look is decided at its first
			// match and gives back what it read, so a repetition standing at the end of its
			// body is never asked for a shorter reading and owes no way. `?!LogSeparator`
			// over `' '* & '|' & ' '*` was opening one for the trailing run of spaces.
			var (call, undo, opens, _) = Called(inside, FollowSets.Continuation.Sealed);

			// And what it opened is sealed where the look ends, as a group's is (EmitAtomic).
			ObservedLive = live;

			// What a look recorded is dropped whether it saw or not: its outcome is one bit,
			// and what it captured on the way to it is not the rule's. Over the tape, the body
			// is asked for a reading until it has one, as an atomic group's contents are — a
			// way it opened is a reading not yet tried, and `?!(Word & ?!'{')` has one wherever
			// a shorter word is not followed by the brace — and then what it decided is sealed:
			// nothing after it may reopen it, because a second reading of it can only say the
			// same. Where nothing inside can open a way there is nothing to retry or seal, and
			// nothing is written about ways.
			var mark    = _ways++;
			var sealing = _tape && opens;

			if (sealing)
				code.Line($"var s{mark}  = ways.Cursor;");

			foreach (var line in machine.Carrier.MarkRecords($"lm{mark}"))
				code.Line(line);
			foreach (var line in machine.Carrier.MarkGathered(owner, $"rr{mark}"))
				code.Line(line);
			// Whatever the look refuses on the way is not the parse's refusal: it is read and
			// given back either way. The engine records nothing inside its own lookahead; the
			// reader says so on the failure it carries, which every reading has, ways or not.
			// A negative look holds where its body refuses and wants nothing more of the input: the
			// mark of input that ran out inside it — a literal of more than one character, read here,
			// through a rule it calls or by a scanner — is put back whatever the look answered
			// (Machine.MayRunOut). The boundary woven after every keyword, `?!WordChar`, is a class
			// and keeps nothing.
			var negates = !positive && machine.MayRunOut(inside);

			// A positive look refused is refused where it began, and starved there where its body ran
			// out (§7.5): a literal of it marked the input, or something in it was refused at the end,
			// which the refusals inside a look write down on the failure (Looked) and nothing else
			// does. A look that holds wants nothing more of the input, whatever its body tried on the
			// way, so both are put back as they were. A negative look reading past where it began puts
			// back what its body was refused at, which is its own business as the mark is — where the
			// grammar has a positive look for it to be inside.
			var past = positive || machine.PositiveLooks && !ExecutionPlan.OneCharacter(inside, machine._graph, machine.MeantInPlace);

			if (negates || positive)
				code.Line($"var ro{mark} = failure.OutOfInput;");
			if (past)
				code.Line($"var rl{mark} = failure.Looked;");
			if (positive)
				code.Line("failure.Looked = 0;");

			// What the look records inside it the recorder keeps where it began, until it is known whether the look saw what
			// it looked for; a negative look records nothing.
			if (machine.SaysByRule)
				code.Line($"var lr{mark} = Look_DotGram(ref failure, p, {(positive ? "true" : "false")});");

			code.Line("failure.Looking++;");
			machine._looks = true;
			machine.ReadsPositiveLooks |= past;

			// The earlier reading of a flagged look's pair: a success of the rule kept for it is worth storing (Machine.Memo.cs).
			var (raised, restored) = Pending(inside);

			foreach (var line in raised)
				code.Line(line);

			if (sealing)
			{
				// A loop that asks again, noted with the others and never deferring: what a look reads is built by nothing.
				machine.Deferral(owner, RetrySite.Lookahead, noting: !analyzing);

				// Declared and not set: every way out of the loop below has just set it.
				code.Line($"int {seen};");
				code.Line();

				using (code.Block("while (true)"))
				{
					code.Line($"{seen} = {call};");
					code.Line();
					code.Line($"if ({seen} >= 0)");
					code.Then("break;");
					code.Line();
					LogBack(code, $"lm{mark}");
					foreach (var line in machine.Carrier.UnwindGathered(owner, $"rr{mark}"))
						code.Line(line);

					if (undo.Length > 0)
						code.Line(undo);

					code.Line();
					code.Line($"if (ways.Cursor > s{mark} && ways.Retry(s{mark}))");
					code.Then("continue;");
					code.Line();
					code.Line("break;");
				}
			}
			else if (machine.SaysByRule && positive && !machine.Quiets)
			{
				// Where the reader says refusals by the rule, what a positive look's subject refuses is recorded where the
				// look began, and every reading records: no door.
				code.Line($"var {seen} = {call};");
			}
			else if (LookDoor(inside, loaded) is { } admits)
			{
				// Asked only where the token in hand can begin the subject: elsewhere the subject
				// refuses at its first item, and inside a look a refusal is recorded nowhere. At the
				// end of the input it is asked as before, for what running out there says. Where the
				// reader says refusals by the rule, a positive look's subject is asked by the reading
				// that records wherever it stands, for what it refuses.
				var records = machine.SaysByRule && positive ? " || !failure.Quiet" : "";

				if (loaded)
				{
					code.Line($"var {seen} = ({admits}){records} ? {call} : -1;");
				}
				else
				{
					var open = $"open{_doors++}";

					code.Line($"var {open} = {machine.RawWithin("p")};");
					code.Line($"if ({open}) c = {machine.ReadAt("p")};");
					code.Line($"var {seen} = !{open} || ({admits}){records} ? {call} : -1;");
				}
			}
			else
			{
				code.Line($"var {seen} = {call};");
			}

			foreach (var line in restored)
				code.Line(line);

			code.Line("failure.Looking--;");

			if (machine.SaysByRule)
				code.Line($"Looked_DotGram(ref failure, lr{mark}, {(positive ? "true" : "false")}, {seen} >= 0);");

			if (positive)
				code.Line($"if ({seen} < 0 && (failure.OutOfInput > p || failure.Looked > 0 && {machine.RawPast("(failure.Looked - 1)")}) && p + 1 > ro{mark}) ro{mark} = p + 1;");
			if (negates || positive)
				code.Line($"failure.OutOfInput = ro{mark};");
			if (past)
				code.Line($"failure.Looked = rl{mark};");
			code.Line();
			LogBack(code, $"lm{mark}");
			foreach (var line in machine.Carrier.UnwindGathered(owner, $"rr{mark}"))
				code.Line(line);

			if (undo.Length > 0)
				code.Line(undo);

			if (sealing)
				code.Line($"ways.Seal(s{mark});");

			code.Line();

			// A rule that is nothing but a look, the engine reads as a scan and names where it
			// refuses: `eof`. Said so here too, or a parse refused at the end by it after a loop
			// said only that the input did not match. Any other look refuses where it stands, as
			// the engine records one: the furthest position the parse reached is the look's own
			// (§7.5), and a parse refused by a look at the end of the input is starved there, not
			// refused where the rule began. Nothing is said to be expected there, as the engine's
			// look on the arena says nothing: what is said is left to what else is read that far.
			var named = _graph.Bodies.TryGetValue(owner, out var body) &&
				body is Node.Lookahead(_, var looked) && ReferenceEquals(looked, inside) &&
				machine.EngineScans(owner);

			// The end of the input written in place is said as the rule would be. Over kinds
			// every `eof` is: the built-in is rewritten through to its body there, and a parse
			// refused at the end after an optional said only that the input did not match,
			// where the engine names the end. Not in a rule the engine reads as a scan, nor in
			// the seam or what it calls, which the engine reads without recording.
			// In a grammar that names `eos`, `any` leaves the joiner out, and `?!any` holds at the end
			// of a segment as well: said as that, which is where it holds within the input.
			var input   = Machine.IsAny(inside, machine._graph.Segmented);
			var segment = machine.IsSegmentAny(inside);
			// A reader that says refusals by the rule says the end of the input in a rule the engine scans too (`eof`): what
			// the look wanted is recorded nowhere else, a negative look recording nothing inside it.
			var ends    = !positive && (input || segment) &&
				(machine.SaysByRule || !machine.EngineScans(owner)) && !machine.SeamReached.Contains(owner);

			if (ends)
			{
				using (code.Block($"if ({seen} >= 0)"))
					Refused(code, Expected(node, 0, () => new EndSite { Items = [input ? EndOfInputSaid : EndOfSegmentSaid] }));

				return;
			}

			// Not in a rule the engine reads as a scan, nor in the seam or what it calls, which the
			// engine reads without recording: a look inside the trivia refused where the trivia
			// stood, and a parse refused by the rule after it answered from inside the trivia. Nor
			// a negative look that begins a turn of a repetition: the loop ends where it refuses,
			// and what follows the loop — or the loop itself, short of its fewest turns (EmitTurns)
			// — records there or further. The one that ends every field of a feed,
			// `(?!Separator & any)+`, recorded at the end of each.
			// In the seam a positive look whose body ran out records where it stands — the parse is
			// starved there (Refusal asks) — and nothing else is recorded; in a rule the grammar calls
			// too, a look refused where the grammar called it is recorded as any look's.
			if (!named && machine.SeamReached.Contains(owner))
			{
				Site(node, 0, static () => new SilentSite { Records = false });

				using (code.Block($"if ({seen} {(positive ? "<" : ">=")} 0)"))
				{
					if (machine.Shared.Contains(owner))
						code.Line($"if (failure.Seaming == 0{(positive ? $" || {RanOut}" : "")}) {Record(Wanted.None)}");
					else if (positive)
						code.Line($"if ({RanOut}) {Record(Wanted.None)}");

					code.Line(Fails());
				}

				return;
			}

			// A reader that says refusals by the rule records its place all the same, which names nothing: a call of the rule
			// refused there has refused on something, and is named for it.
			if (!named && !machine.SaysByRule && machine._quietLooks.Contains(node))
			{
				Site(node, 0, static () => new SilentSite { Records = false });

				code.Line($"if ({seen} {(positive ? "<" : ">=")} 0)");
				code.Then(Fails());

				return;
			}

			var silent = named ? null : Site(node, 0, static () => new SilentSite());

			if (!named && positive)
			{
				using (code.Block($"if ({seen} < 0)"))
				{
					code.Line(Refusal(Wanted.None));
					code.Line(Fails());
				}

				return;
			}

			// A negative look refused says nothing it expected either, as the engine's on the arena
			// says nothing: what is said there is left to what else is read that far.
			var said = named ? Expected(node, 0, () => new NamedSite { Items = Said([owner.Name]) }) : Wanted.None;

			// Where the reader says refusals by the rule, a negative look refused on input that was there records its
			// place, which names nothing; and a rule that is only a look names nothing where it is refused, what the look
			// wanted being recorded inside it, where it began.
			if (machine.SaysByRule)
				said = silent is null ? Wanted.None : Wanting(silent);

			if (named)
				machine._expectedUsed.Add(said.Set);

			using (code.Block($"if ({seen} {(positive ? "<" : ">=")} 0)"))
			{
				code.Line(Refusal(said));
				code.Line(Fails());
			}
		}

		/// <summary>
		/// The log put back to a count — and with it the watermark of what a guard built,
		/// where anything builds: a record above the watermark is one written since, and
		/// a value a guard built in a derivation that was then abandoned is not the value
		/// of the record the next derivation writes at the same place.
		/// </summary>
		/// <summary>A line the carrier may have nothing to say at.</summary>
		static void Carried(Writer code, string text)
		{
			if (text.Length > 0)
				code.Line(text);
		}

		void LogBack(Writer code, string count)
		{
			foreach (var line in machine.Carrier.UnwindRecords(count))
				code.Line(line);
		}

		/// <summary>What a fold's loop could have gone round with, noted where it stops (§4.3).</summary>
		/// <remarks>
		/// A repetition ending is not a failure and records nothing, which is right — and for
		/// a repetition the author wrote it is the whole story. A fold's loop is the operator
		/// ladder: where the parse then fails at the token that ended it, what could have
		/// continued the expression is exactly what the message is missing, and the door's own
		/// first set is it. `x` and then `}` said everything but that a `+` could have stood
		/// there.
		/// </remarks>
		/// <param name="furthest">Whether the quiet reading writes down how far it got here (<see cref="Refused"/>).</param>
		void NoteTails(Writer code, Node.Repeat repeat, Node body, bool furthest = true)
		{
			if (!machine.IsFoldLoop(repeat) || Doorway([body]) is not { } tails)
				return;

			code.Line(Noted(Expected(repeat, 0, () => new TailsSite
			{
				Items    = Said(machine.ReaderDisplays(machine.OverKinds ? new Node.Element(false, [.. tails.Ranges], [], []) : body)),
				Noted    = true,
				Furthest = furthest,
			}), furthest));
		}

		/// <summary>A refusal recorded and not acted on: what was wanted here, for the message.</summary>
		string Noted(Wanted expected, bool furthest = true)
		{
			machine._expectedUsed.Add(expected.Set);

			// Braced where it asks first: a note stands between an `if` and its `else`, and an
			// `if` of its own there would take the `else` for itself.
			var asks = machine.Quiets && !(machine.KeepsDoors && furthest);

			return asks ? "{ " + Refusal(expected, furthest) + " }" : Refusal(expected, furthest);
		}

		/// <param name="furthest">
		/// Whether the quiet reading writes down how far it got here (<see cref="Refusal"/>). Not
		/// on a path only the quiet reading takes, where the reading that records says nothing of
		/// its own: the furthest it writes must be somewhere the reading that records gets to.
		/// </param>
		void Refused(Writer code, Wanted expected, bool furthest = true)
		{
			// Declaring the array is not asking for it: what is written out is what
			// something wrote a reference to, and until the reader said so the only thing
			// that ever did was the rendering beside it.
			machine._expectedUsed.Add(expected.Set);

			code.Line(Refusal(expected, furthest));
			code.Line(Fails());
		}

		/// <summary>
		/// The statement that records a refusal here, asking first where a reading may be quiet —
		/// through Refused_DotGram where the quiet reading writes down how far it got (KeepsDoors).
		/// </summary>
		/// <param name="at">Where the refusal stands: the position the reading is at, unless told otherwise.</param>
		internal string Refusal(Wanted expected, bool furthest = true, string at = "p")
		{
			var record = Record(expected, furthest, at);

			// Inside the trivia, and what it calls, a refusal is recorded only where the input ran
			// out (§7.5): a turn given back, a look refused, a rule refused there say nothing, and
			// the parse answers from the rule after the trivia; a literal the input ended inside, or
			// a terminal refused at the end, is what starves it. A rule the grammar calls too asks
			// whether the reading is inside the trivia at all (Seaming).
			return SeamedAt(at) is { } seamed ? $"if ({seamed}) {record}" : record;
		}

		/// <summary>
		/// The code a refusal at <paramref name="position"/> tells the recorder: the place's own, or what it names on the
		/// item there (<see cref="Wanted.Refused"/>).
		/// </summary>
		string CodeAt(Wanted wanted, string position)
		{
			var code = wanted.Code;

			if (wanted.Refused is { } refused)
				for (var i = refused.Count - 1; i >= 0; i--)
					code = $"{machine.RefusedPick(refused[i].Ranges)}(text, {position}, {machine.SaidPlaces.Code(refused[i].Places).ToString(CultureInfo.InvariantCulture)}, {code})";

			return code;
		}

		/// <summary>The statement that records a refusal here, whatever stands around it (<see cref="Refusal"/>).</summary>
		string Record(Wanted wanted, bool furthest = true, string at = "p")
		{
			// By the place that made it, where the reader says refusals by the rule: the recorder the reading carries is
			// told the place, and the failure how far the reading got, as it is told with a set.
			if (machine.SaysByRule)
			{
				var said = CodeAt(wanted, at);

				if (said != "-1")
					machine.SaidPlaces.Used = true;

				return machine.KeepsDoors && furthest
					? $"{RefusedAt}(ref failure, {at}, {said});"
					: machine.Quiets
					? $"if (!failure.Quiet) {RefuseAt}(ref failure, {at}, {said});"
					: $"{RefuseAt}(ref failure, {at}, {said});";
			}

			var expected = wanted.Set;

			// A numbered set is passed as its number, and built only where the refusal is recorded
			// (ExpectedSets.CallsRefused): most refusals stand behind the furthest one, inside a
			// look or in a quiet reading, and a parse that succeeds records few of them, so the
			// table the sets are decoded from is never compiled for it. Not in a trace build, whose
			// sink is told every refusal with its set.
			if (machine.Tracing is null && ExpectedSets.TryId(expected, out var id))
			{
				var number = id.ToString(CultureInfo.InvariantCulture);

				if (machine.KeepsDoors && furthest)
				{
					machine._expectedSets.CallsRefused = true;

					return $"{ExpectedSets.Refused}(ref failure, {at}, {number});";
				}

				machine._expectedSets.CallsRefuse = true;

				return machine.Quiets
					? $"if (!failure.Quiet) {ExpectedSets.Refuse}(ref failure, {at}, {number});"
					: $"{ExpectedSets.Refuse}(ref failure, {at}, {number});";
			}

			return machine.KeepsDoors && furthest
				? $"Refused_DotGram(ref failure, {at}, {expected});"
				: machine.Quiets
				? $"if (!failure.Quiet) {Refusing}(ref failure, {at}, {expected});"
				: $"{Refusing}(ref failure, {at}, {expected});";
		}

		/// <summary>
		/// Where the reader says refusals by the rule, the line that tells the recorder a repetition stopped where it stands
		/// without trying a next turn: the places the turn would have recorded there (<see cref="RefusalPlaces.NextTurns"/>),
		/// inside the trivia only where the input ran out. Nothing where the reader records the sets of old, or the turn would
		/// record nothing.
		/// </summary>
		/// <summary>The repetition or count a run or a loop of turns is written for, where its emitter is not handed it.</summary>
		Node? _stopping;

		string? Stopped(Node repetition)
		{
			if (!machine.SaysByRule)
				return null;

			var said  = machine.SaidPlaces;
			var facts = said.Facts!;

			if (!facts.NextTurns.TryGetValue(_graph.Original(repetition), out var places) || places.Count == 0)
				return null;

			var all = said.Code(places.Select(static one => one.ID).ToList());

			if (all < 0)
				return null;

			said.Used = true;

			// Inside the trivia, only where the input ran out, as any refusal there (Seamed).
			return Seamed is { } seamed
				? $"if ({seamed}) Stop_DotGram(ref failure, p, {Number(all)});"
				: $"Stop_DotGram(ref failure, p, {Number(all)});";
		}

		/// <summary>Whether the input ran out where the reading stands: at the end of the text, or inside a literal that marked it (<see cref="Refusal"/>).</summary>
		string RanOut => RanOutAt("p");

		/// <summary><see cref="RanOut"/> at <paramref name="at"/> rather than where the reading is.</summary>
		string RanOutAt(string at)
		{
			return $"{machine.Past(at)} || failure.OutOfInput > {at}";
		}

		/// <summary>The condition a refusal here is recorded under at all, or null where it always is: <see cref="Seamed"/>, and not a quiet reading where readings may be quiet.</summary>
		string? Recording =>
			Seamed is { } seamed ? machine.Quiets ? $"({seamed}) && !failure.Quiet" : seamed
			: machine.Quiets ? "!failure.Quiet"
			: null;

		/// <summary>The condition a refusal of this rule is recorded under, or null where it is recorded as any rule's: inside the seam, where the input ran out; in a rule the grammar calls too, or where the reading is not inside the trivia.</summary>
		string? Seamed => SeamedAt("p");

		/// <summary><see cref="Seamed"/> for a refusal at <paramref name="at"/> rather than where the reading is.</summary>
		string? SeamedAt(string at)
		{
			return machine.Shared.Contains(owner) ? $"failure.Seaming == 0 || {RanOutAt(at)}"
				: machine.SeamReached.Contains(owner) ? RanOutAt(at)
				: null;
		}

		/// <summary>Whether this is the method of the trivia itself, counted on the failure while it reads (<see cref="Seamed"/>).</summary>
		bool SeamRoot => !_part && machine.CountsSeam && machine.SeamRoots.Contains(owner);
	}
}

/// <summary>
/// The two hooks a host implements to carry state of its own with a reading handed to another stack
/// (docs/syntax.md §6.5). Declared once a class, wherever a machine of it probes the stack.
/// </summary>
/// <remarks>
/// <para>
/// A hand-off takes the reading's own state across, and the execution context and the cultures; it
/// does not take what a host keeps for its semantic actions outside the reading, in a thread-static
/// field, nor an <c>AsyncLocal</c> where the caller suppressed the flow of the context. A host that
/// keeps such state says what to carry: the first hook runs on the thread that hands the reading off
/// and is given an empty slot to fill, the second runs on the thread that takes it, before the reading
/// and again after it, and exchanges what is in the slot with what that thread had, so that the second
/// call puts the thread's own back.
/// </para>
/// <para>
/// Partial methods: a host that implements neither compiles as if they were not there, calls and all.
/// What stays is a slot, a null written into it and a flag on each hand-off, and the second exchange's own
/// catch: written for every grammar that probes, because whether the host implements the pair is decided in
/// the host's half of the class, which the generator does not see, and what a consumer compiles should not
/// depend on how it was built. All of it is on the hand-off, which a reading reaches only where its stack
/// ran low, and none on the path that reads.
/// </para>
/// <para>
/// Where a hook throws, the reading throws it. The handing one is asked before a thread is claimed, so a
/// throw there leaves no thread waiting; the taking ones run inside the transport that carries the
/// reading's own exceptions back, the second in a finally whenever the first returned, so that it runs
/// where a catch rethrows on its own (an abort on .NET Framework); what the second throws comes back
/// where the reading threw nothing, and the reading's own exception wins where it did. A thread whose
/// taking hook failed, either call, may still hold some of the host's state, so it is retired: it ends
/// once it has answered the reading, and the next hand-off makes another.
/// </para>
/// </remarks>
internal static class HandOffHooks
{
	public const string Handing = "OnHandingOff";

	public const string Taking = "OnTakingOver";

	public const string Declarations = """
		/// <summary>
		/// Called on the thread that hands a deep reading to a stack of its own, just before it goes
		/// (docs/syntax.md §6.5): put in <paramref name="state"/> what the reading's semantic actions need of
		/// this thread and the reading does not carry, such as a thread-static field. Leave it alone and
		/// every call to it is removed at compile time.
		/// </summary>
		static partial void OnHandingOff(ref object? state);

		/// <summary>
		/// Called on the thread that takes a deep reading, before it reads and again after: exchange
		/// <paramref name="state"/>, what <see cref="OnHandingOff"/> put in it, with this thread's own, so
		/// that the second call puts the thread's own back.
		/// </summary>
		static partial void OnTakingOver(ref object? state);
		""";
}
