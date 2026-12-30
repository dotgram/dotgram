using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The gate to reading by methods, and what the reader's methods are handed.
/// </summary>
/// <remarks>
/// <para>
/// This file held the first rendering by methods: one method per rule, grown out of the
/// automaton and keeping its vocabulary — a construct a labelled region, a failure a jump,
/// and four passes to take the dead jumps, labels, marks and locals back out. The reader
/// (<c>Machine.Reader.cs</c>) replaced it, construct by construct, until every grammar in
/// the repository read the same tree either way; then the writer went (docs/internal/next.md, "the
/// direct path goes").
/// </para>
/// <para>
/// What stays is what both needed and the reader still does. <see cref="CanDirect"/> says
/// whether a publication may be read by methods at all — the engine keeps what it refuses:
/// a stream, a <c>find</c>, a recovery, a captured lookahead, a call with arguments — and
/// says why (<see cref="Refusal"/>, reported as <c>GRAM5005</c>). The rest is the plumbing
/// a method takes beyond the text and the position: the value tables where a guard builds,
/// the tokens where a guard or a <c>~</c> reads them, the context, the strength a climb is
/// entered at, and the back edges that need a stack check.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>
	/// Whether every publication in a group can be written as methods.
	/// </summary>
	public bool CanDirect(IReadOnlyList<Publication> publications)
	{
		Refusal            = null;
		RefusedForRecovery = false;
		RefusedForOrder    = false;

		if (publications.Count == 0)
			return Refused(null, "there is nothing published");

		foreach (var publication in publications)
		{
			// A yield over a buffer is stepped by its driver one element a call, and the reader
			// reads that step (EmitYieldStep); over a string its driver is the engine's still.
			if (publication.Kind != PublishKind.Parse && !(publication.Kind == PublishKind.Yield && BufferedInput))
				return Refused(publication.Rule, $"it is published with '{Directive(publication.Kind)}'");

			if (!DirectReachable(publication.Rule))
				return false;
		}

		// A guard handed a value builds it from the log while the text is read, and a
		// factory that asks for the input would have to be handed it there: not yet.
		DirectGuardNeeds(DirectRules(publications));

		if (_directBuilds && UsesInput)
			return Refused(null, "a guard is handed a value whose factory asks for the input");

		// Methods the immediate carrier refuses are carried on the tape, which builds every construction
		// once the reading is accepted: a hook would read the context before a construction ahead of it
		// had run. The engine builds such a construction where it is read (ContextBuilders). Said at the
		// first rule the carrier refuses, and why, which is what the author can change.
		if (!OrdersContext || new ImmediateCarrier(this).Refusals() is not [var (refused, _), ..] refusals)
			return true;

		RefusedForOrder = true;

		return Refused(
			refused,
			$"the immediate carrier refuses it ({string.Join("; ", refusals.Select(static one => one.Why))}), and the tape " +
			"that would carry it instead builds every construction after the parse is accepted, so a hook that reads " +
			"`context` would not see what the constructions ahead of it wrote");
	}

	/// <summary>
	/// Why the methods could not be written, where they could not: a rule and what about
	/// it, in words a grammar's author can act on. Null where they were.
	/// </summary>
	/// <remarks>
	/// Kept because the answer matters beyond the emitter's own choice. A grammar cut in two
	/// is cut to be read by methods, and a machine that falls back to the engine — which over
	/// kinds reads the same committed reading (docs/syntax.md §4), more slowly — is told so
	/// (GRAM5005) rather than left to run there silently.
	/// </remarks>
	public (RuleSymbol? Rule, string Why)? Refusal { get; private set; }

	/// <summary>Whether <see cref="Refusal"/> is a repetition marked <c>recover</c> the methods do not read yet.</summary>
	public bool RefusedForRecovery { get; private set; }

	/// <summary>
	/// Whether <see cref="Refusal"/> is the order of constructions and hooks sharing the context, where the
	/// immediate carrier refuses the methods and the tape would carry them (<see cref="ContextBuilders"/>).
	/// </summary>
	public bool RefusedForOrder { get; private set; }

	bool Refused(RuleSymbol? rule, string why)
	{
		Refusal ??= (rule, why);

		return false;
	}

	static string Directive(PublishKind kind)
	{
		return kind switch
		{
			PublishKind.Find => "find",
			_ => kind.ToString().ToLowerInvariant(),
		};
	}

	/// <summary>What a machine that could not be written as methods is refused for (§4, over kinds).</summary>
	public const string Backtracks = "GRAM5005";

	bool DirectReachable(RuleSymbol root)
	{
		var seen         = new HashSet<RuleSymbol>();
		var pending      = new Stack<RuleSymbol>();
		var cancellation = Ambient.Current.Cancellation;

		pending.Push(root);

		while (pending.Count > 0)
		{
			var rule = pending.Pop();

			if (!seen.Add(rule))
				continue;

			cancellation.ThrowIfCancellationRequested();

			if (_graph.Externals.ContainsKey(rule))
				return Refused(rule, "it is an external recognizer that keeps a value");

			if (!_graph.Bodies.TryGetValue(rule, out var body))
				return Refused(rule, "it has no body here");

			if (!DirectValuedRule(rule))
				return Refused(rule, "of what it builds");

			// A step's record holds one of each thing the step captured; a sequence of values
			// collected inside one step is kept by the engine.
			if (_graph.Folds.ContainsKey(rule) &&
				_factories[rule].Any(static made => made.Accumulator is not null && made.Members.Any(static one => one.IsSequence)))
			{
				return Refused(rule, "a step of its fold collects a rule's values");
			}

			var bodies = new List<Node> { body };

			if (_graph.Trivia.TryGetValue(rule, out var seam))
				bodies.Add(seam);

			// Indexed, because a repetition marked `recover` adds its synchronization: it is
			// read by the rule as much as the body is, and is not under it.
			for (var at = 0; at < bodies.Count; at++)
				foreach (var node in NodeWalk.Descendants(bodies[at]))
				{
					if (_graph.Recoveries.TryGetValue(node, out var recovery))
					{
						if (UnreadRecovery(root, rule, node) is { } unread)
						{
							RefusedForRecovery |= Refusal is null;

							return Refused(rule, unread);
						}

						bodies.Add(recovery.Sync);
					}

					switch (node)
					{
						case Node.Empty or Node.Literal or Node.Element or Node.Sequence or Node.Choice
							or Node.Repeat or Node.Lookahead or Node.Behind or Node.Atomic or Node.Glue
							or Node.Reading:
							break;

						case Node.External { HasValue: false }:
							break;

						// What a lookahead saw is a capture the engine compiles as a machine
						// of its own; not here yet.
						case Node.Capture(_, Node.Lookahead):
							return Refused(rule, "it captures what a lookahead saw");

						case Node.Capture or Node.Construct or Node.Marked:
							break;

						// A binding is kept in two locals, and a reference and a count read them.
						case Node.Bind or Node.Same or Node.Counted:
							break;

						case Node.Guard guard:
							if (!DirectGuard(rule, guard))
								return Refused(rule, "of what one of its guards is handed");

							break;

						case Node.Call(var called, var arguments):
							if (arguments.Count > 0)
								return Refused(rule, "it calls a rule with arguments");

							pending.Push(called);
							break;

						default:
							return Refused(rule, $"of a {node.GetType().Name.ToLowerInvariant()} in it");
					}
				}
		}

		return true;
	}

	/// <summary>
	/// Why a reader cannot read this repetition marked <c>recover</c>, or null where it can:
	/// the scenario of a repetition whose only way back is <c>recover</c>, whose continuation
	/// <see cref="Commit.Recovering(RecognitionGraph, RuleSymbol, Node)"/> finds whole (docs/internal/design/
	/// fix-reader-2026-09-18.md §8).
	/// </summary>
	/// <remarks>
	/// What the reader does not yet do is refused here and kept by the engine: a recovery
	/// with no <c>=&gt;</c>, or one whose elements nothing collects; a factory
	/// that asks for the input, the state or the marks; a repetition in a rule the publication
	/// does not read first. Either carrier reads the rest: the tape writes the element as a record
	/// of its own, and the immediate carrier builds it where it is stepped over, where it is let
	/// carry the machine (<see cref="RecoveryRefusal"/>).
	/// </remarks>
	string? UnreadRecovery(RuleSymbol root, RuleSymbol rule, Node node)
	{
		const string Why = "it recovers from a bad element";

		if (rule != root || !_recoveries.TryGetValue(node, out var plan))
			return Why;

		if (plan.Recovery.Factory is null || plan.Slot < 0 ||
			plan.Recovery.Asks.Any(name => name is "parserInput" or "parserState" or "parserMarks"))
			return Why;

		if (Commit.Recovering(_graph, rule, node) is not { } continuation)
			return Why;

		// The reader tries the continuation before every element and has no turn that ends the
		// loop without it; an element that may stand still, through a recognizer of the host, ends
		// the repetition where it stood (FirstSets.StandsStill), which the engine reads.
		if (node is Node.Repeat { Body: var element } && FirstSets.StandsStill(element, _graph))
			return "an element of the repetition it recovers in may end where it began";

		_recoveryReads[node] = new RecoveryRead(plan, continuation);

		return null;
	}

	/// <summary>
	/// A repetition marked <c>recover</c> the reader reads: its plan, and the parts of its
	/// rule's sequence after it — the continuation §8.2 tries at every boundary, ending in
	/// <c>eof</c> — or none, where the end of the input is the continuation.
	/// </summary>
	sealed record RecoveryRead(RecoveryPlan Plan, IReadOnlyList<Node> Continuation);

	/// <summary>
	/// Why the immediate carrier may not carry this machine's repetitions marked <c>recover</c>,
	/// or null where it may: every one of them is read by the reader (<see cref="UnreadRecovery"/>),
	/// and every construction of the machine is settled at the end of the rule it is in
	/// (<see cref="Commit"/>, <see cref="Commit.Kind.Rule"/>) — which is where that carrier runs
	/// it. A call only hands up what its rule built at its own end; a bad element is built where
	/// it is stepped over, past which the turn it stands in is settled by construction.
	/// </summary>
	internal (RuleSymbol? Rule, string Why)? RecoveryRefusal()
	{
		const string Why = "it recovers";

		if (_recoveries.Count == 0)
			return null;

		foreach (var pair in _recoveries)
			if (!_recoveryReads.ContainsKey(pair.Key))
				return (null, Why);

		var commit = Commit.Of(_graph, _settings.Replay ?? Replay.Of(_graph));

		foreach (var site in commit.Sites)
			if (site.Node is Node.Construct && _rules.Contains(site.Owner) &&
				!(commit.TryGet(site.Node, out var point) && point.Kind == Commit.Kind.Rule))
				return (site.Owner, $"it recovers, and a construction of '{site.Owner.Name}' is not settled at the rule's end");

		return null;
	}

	/// <summary>
	/// Whether a reader of this machine lets go of the input before each turn of the repetition
	/// marked <c>recover</c> that <paramref name="rule"/> reads: the whole-result form of a stream
	/// holding one turn and not all it has read (D5, docs/internal/design/fix-reader-buffered-2026-09-18.md §3).
	/// </summary>
	/// <remarks>
	/// <para>
	/// It may where nothing reads behind the turn once the turn has begun. The carrier builds
	/// every element at its rule's end and a bad one where it is stepped over, so what came
	/// before is built by then; the repetition is the first thing its rule reads, so no capture
	/// of the rule stands before it; the rule's value is typed, its constructions and guards ask
	/// for no text of the whole rule, and no rule of the machine looks behind. A line or a column
	/// is counted by the buffer as it lets go.
	/// </para>
	/// <para>
	/// A stream only: bytes held in place hold nothing a release would free.
	/// </para>
	/// </remarks>
	internal bool ReleasesTurns(RuleSymbol rule)
	{
		if (!BufferedInput || InPlace || Carrier is not ImmediateCarrier || _results.QualifiedOf(rule) is null)
			return false;

		if (_factories.TryGetValue(rule, out var made) && made.Any(factory => CSharpEmitter.WantsText(_graph, factory)))
			return false;

		if (!_graph.Bodies.TryGetValue(rule, out var body) ||
			NodeWalk.Descendants(body).Any(node => node is Node.Guard guard && CSharpEmitter.Uses(_graph, guard.Text, "parserText")))
			return false;

		// A keyword in a synchronization looks behind where it begins as one in a body does.
		foreach (var one in _rules)
			if (_graph.Bodies.TryGetValue(one, out var read) && NodeWalk.Reading(read, _graph).Any(static node => node is Node.Behind))
				return false;

		while (body is Node.Construct(var built, _))
			body = built;

		if (body is Node.Sequence(var parts) && parts.Count > 0)
			body = parts[0];

		if (body is Node.Capture(_, var held))
			body = held;

		return _recoveryReads.ContainsKey(body);
	}

	/// <summary>
	/// Whether a binding may still be read when a turn of <paramref name="repeat"/>, the
	/// repetition of <paramref name="rule"/> that lets the window go (<see cref="ReleasesTurns"/>),
	/// begins: one whose body holds the repetition, or calls a rule that reaches
	/// <paramref name="rule"/>.
	/// </summary>
	/// <remarks>
	/// The window is let go at every turn, so the text such a binding began on would be let go
	/// before the reference after it compares with it. Nothing the grammar may say today gets
	/// there — the repetition is the first thing its rule reads, so no binding of the rule is open
	/// before it, and a binding around a recovery point, written there or reached through a call,
	/// is refused (GRAM4034) — so the reader asks this only to stop with a defect where that
	/// stops being so, rather than to decide anything. Bindings that begin after the turn, in the
	/// rule's continuation or in trivia, are read whole before the next turn and hold nothing back.
	/// </remarks>
	internal bool BindingLiveAtTurn(RuleSymbol rule, Node repeat)
	{
		foreach (var one in _rules)
			if (_graph.Bodies.TryGetValue(one, out var read))
				foreach (var node in NodeWalk.Descendants(read))
					if (node is Node.Bind(_, var bound, _) && Holds(bound))
						return true;

		return false;

		bool Holds(Node bound)
		{
			foreach (var inner in NodeWalk.Descendants(bound))
			{
				if (ReferenceEquals(inner, repeat))
					return true;

				if (inner is Node.Call(var called, _) && _graph.Reaches(called).Contains(rule))
					return true;
			}

			return false;
		}
	}

	/// <summary>Whether a reader of this machine reads a repetition marked <c>recover</c>.</summary>
	public bool ReadsRecovery => _recoveryReads.Count > 0;

	/// <summary>
	/// Whether the tape keeps what an element this machine's reader stepped over wanted where it
	/// stopped, for the walk that builds the element after the parse; the immediate carrier builds
	/// it where it is stepped over, and reads the failure there.
	/// </summary>
	public bool ReadsExplainedRecovery => _recoveryReads.Values.Any(static read => read.Plan.Recovery.Explains);

	public bool TapeKeepsExpectations =>
		Carrier is TapeCarrier && _recoveryReads.Values.Any(static read => read.Plan.Recovery.Explains);

	/// <summary>The recovering repetitions <see cref="UnreadRecovery"/> admitted, by the repetition.</summary>
	readonly Dictionary<Node, RecoveryRead> _recoveryReads = new(NodeIdentity.Instance);

	/// <summary>
	/// Whether a guard can be run by a reader: what it names has to be something the
	/// reader's locals can hand it, and a capture repeated inside a loop is not — its
	/// pieces are on the side stack, gathered only when the rule ends.
	/// </summary>
	bool DirectGuard(RuleSymbol rule, Node.Guard guard)
	{
		if (CSharpEmitter.Uses(_graph, guard.Text, "parserInput"))
			return false;

		foreach (var (member, _) in GuardMembers(rule, guard))
			if (member.Rule is null && DirectRepeated(rule).Overlaps(member.Slots))
				return false;

		return true;
	}

	/// <summary>
	/// Whether a guard names a built value — a captured rule's value that is not an extent, or
	/// the fold's value so far — which the tape builds for it, and a carrier that builds as it
	/// reads has in hand already, with what building it threw (<c>ImmediateCarrier.GuardAsks</c>).
	/// </summary>
	bool GuardAsksValue(RuleSymbol rule, Node.Guard guard)
	{
		return GuardAsksWider(rule, guard) || GuardFlaggedSlots(rule, guard).Any();
	}

	/// <summary>
	/// The slots of the built values a guard names one at a time — a captured rule's value that
	/// is not an extent and not a sequence — for which a carrier that builds as it reads keeps,
	/// beside the local, whether building it threw (<c>ImmediateCarrier.GuardAsks</c>).
	/// </summary>
	IEnumerable<int> GuardFlaggedSlots(RuleSymbol rule, Node.Guard guard)
	{
		foreach (var (member, slots) in GuardMembers(rule, guard))
			if (member is { Rule: { } valued, IsSequence: false } && Valued(valued) && !IsExtent(valued))
				foreach (var slot in slots)
					yield return slot;
	}

	/// <summary>
	/// Whether a guard names a built value no one local holds — the fold's value so far, or a
	/// sequence gathered across turns — for which a carrier that builds as it reads has only the
	/// exception held since the rule began to go by (<c>ImmediateCarrier.GuardAsks</c>).
	/// </summary>
	bool GuardAsksWider(RuleSymbol rule, Node.Guard guard)
	{
		return GuardAccumulator(rule, guard) is not null ||
			GuardMembers(rule, guard).Any(one => one.Member is { Rule: { } valued, IsSequence: true } && Valued(valued) && !IsExtent(valued));
	}

	/// <summary>
	/// The members a guard is handed: those captured before it that its condition names,
	/// each with the slots that stand before it. Whether the condition names one is the
	/// scanner's answer (<see cref="CSharpEmitter.Uses"/>), not merely whether its text
	/// contains the name's spelling — a guard mentioning <c>context</c> does not also name
	/// a capture called <c>c</c>. Asked by the capture's own name, not the parameter it
	/// becomes: a capture called <c>class</c> is escaped to <c>@class</c> as a parameter
	/// (<see cref="ResultTypes.ParameterOf(ResultMember)"/>), but the scanner's free names
	/// hold what C# calls the identifier, which is <c>class</c> either way.
	/// </summary>
	List<(ResultMember Member, IReadOnlyList<int> Slots)> GuardMembers(RuleSymbol rule, Node.Guard guard)
	{
		var layout = CaptureLayout.Of(
			_graph.Bodies[rule],
			other => _graph.BuildsValue(other),
			_graph.Folds.TryGetValue(rule, out var fold) ? fold.Loop : null,
			_graph.LiftedBody);
		var before  = layout.Before(guard);
		var visible = new List<(ResultMember, IReadOnlyList<int>)>();

		// A guard in a fold's step is handed what that step captured (§4.3), as its `=>` is:
		// a slot before it outside the loop is the base's, written once for every step.
		var step = fold is not null && NodeWalk.Descendants(fold.Loop).Any(node => ReferenceEquals(node, guard))
			? DirectStepSlots(rule)
			: null;

		// The accumulator's name is the value so far, handed on its own.
		var accumulator = GuardAccumulator(rule, guard);

		foreach (var member in _graph.Results[rule])
		{
			var slots = new List<int>();

			foreach (var slot in member.Slots)
				if (slot < before && (step is null || step.Contains(slot)))
					slots.Add(slot);

			if (slots.Count == 0 || !CSharpEmitter.Uses(_graph, guard.Text, member.Name) || member.Name == accumulator)
				continue;

			var optional = GuardCaptureAdmitsAbsence(rule, guard, member);

			// And as the step's `=>` takes it: a slot under the fold's loop is kept as a
			// sequence because the loop writes it once per step, and is one thing to the step
			// unless a repetition of the author's inside the step collects it.
			var sequence = step is null ? member.IsSequence : slots.Exists(slot => layout.Slots[slot].Collects);

			visible.Add((member with { IsOptional = optional, IsSequence = sequence }, slots));
		}

		return visible;
	}

	/// <summary>Whether any guard the readers run is handed a value, which the reader then builds from the log.</summary>
	bool _directBuilds;
	internal bool BuildsDuringRecognition => _directBuilds;

	/// <summary>Whether any guard the readers run names the context.</summary>
	bool _directGuardContext;

	/// <summary>Whether the readers run a guard at all.</summary>
	bool _directGuards;

	/// <summary>Whether the readers ask about a gap, which over kinds needs the tokens.</summary>
	bool _directGlue;

	void DirectGuardNeeds(IReadOnlyList<RuleSymbol> rules)
	{
		_directBuilds = _directGuardContext = _directGuards = _directGlue = false;

		foreach (var rule in rules)
			foreach (var node in NodeWalk.Reading(_graph.Bodies[rule], _graph))
			{
				if (node is Node.Glue)
					_directGlue = true;

				// An external recognizer handed the context is handed the reader's.
				if (node is Node.External { UsesContext: true })
					_directGuardContext = true;

				if (node is Node.Guard guard)
				{
					_directGuards = true;

					if (_graph.ContextOf(rule) is not null && CSharpEmitter.Uses(_graph, guard.Text, "context"))
						_directGuardContext = true;

					foreach (var (member, _) in GuardMembers(rule, guard))
						if (member.Rule is not null)
							_directBuilds = true;

					if (GuardAccumulator(rule, guard) is not null)
						_directBuilds = true;
				}
			}
	}

	/// <summary>Whether the readers carry the context: a guard or an external recognizer names it, or a guard builds a value whose factory might.</summary>
	bool DirectReaderContext => UsesContext && (_directGuardContext || _directBuilds);

	/// <summary>What a reader takes beyond the text, the position, the failure and the tape.</summary>

	/// <summary>
	/// The strength a rule written with binding powers is read at, where it is one
	/// (§4.3.1). Last of the parameters rather than beside the position, because every
	/// other reader in the file has the same shape without it.
	/// </summary>
	string DirectStrength(RuleSymbol rule)
	{
		return _graph.Climbing.ContainsKey(rule) ? ", int power" : "";
	}

	/// <summary>
	/// The strength a call reads its operand at: what <c>&lt;&lt;</c> or <c>&gt;&gt;</c>
	/// recorded against this call, and 0 — everything — where it recorded nothing.
	/// </summary>
	string DirectStrengthOf(Node call, RuleSymbol called)
	{
		return _graph.Climbing.ContainsKey(called)
			? ", " + (_graph.Powers.TryGetValue(call, out var requested) ? requested : 0)
			: "";
	}

	/// <summary>
	/// Whether a climbing rule carries a ceiling across the turns of its loop (§4.3.1): after an
	/// operand read at k, the next turn takes only operators weaker than k.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Without it a turn may take an operator the operand before it gave back, which reads the
	/// same text grouped the other way: every such operator is a second reading, so a refusal
	/// costs two to the power of their count, and a guard in a tail can accept the grouping
	/// it was written to exclude. The ceiling refuses the second reading, and the first — the
	/// operand having taken all it could — is never one it refuses.
	/// </para>
	/// <para>
	/// So it is written only where the second reading can be reached, judged on this
	/// compilation: where the rule gives back (every rule over characters, and over kinds the
	/// one marked <c>?</c>), or where a tail has a guard, which may refuse in the operand's
	/// loop what it accepts in the enclosing one. A guard reached through a call the tail makes
	/// cannot read the value so far, and differs between the two only through state a
	/// construction changed in between, which §7.2 leaves to the author. Elsewhere the ceiling
	/// could never refuse anything, and the rule is written as it was before there was one.
	/// </para>
	/// </remarks>
	internal bool Ceils(RuleSymbol rule)
	{
		if (_ceils.TryGetValue(rule, out var known))
			return known;

		var ceils = _settings.WritesCeilings && _graph.Climbing.TryGetValue(rule, out var levels) && levels.Count > 0 &&
			(!OverKinds || rule.GivesBack ||
				levels.Keys.Any(static tail => NodeWalk.Descendants(tail).Any(static one => one is Node.Guard)));

		_ceils[rule] = ceils;

		return ceils;
	}

	readonly Dictionary<RuleSymbol, bool> _ceils = [];

	/// <summary>
	/// The ceiling an alternative of a climbing rule leaves the next turn, as C#: the strength
	/// its last operand was read at, or <c>int.MaxValue</c> where it left none. Null for a node
	/// that is no alternative of one.
	/// </summary>
	string? CeilingAfter(Node alternative)
	{
		if (!_graph.Ceilings.TryGetValue(alternative, out var after))
			return null;

		return after >= 0 ? after.ToString(System.Globalization.CultureInfo.InvariantCulture) : "int.MaxValue";
	}

	/// <summary>
	/// The capture slots of a rule that a turn of a loop writes again — a fold's loop
	/// excepted, whose turns are steps that each consume what they captured (§4.3).
	/// </summary>
	HashSet<int> DirectRepeated(RuleSymbol rule)
	{
		if (_directRepeated.TryGetValue(rule, out var known))
			return known;

		var found   = new HashSet<int>();
		var offset  = _captureOffsets[rule];
		var loop    = _graph.Folds.TryGetValue(rule, out var fold) ? fold.Loop : null;
		var pending = new Stack<(Node Node, bool Inside)>();

		pending.Push((_graph.Bodies[rule], false));

		while (pending.Count > 0)
		{
			var (node, inside) = pending.Pop();

			if (inside && node is Node.Capture && _captureSlots.TryGetValue(node, out var slot))
				found.Add(slot - offset);

			// A count's bounds are read while parsing, and any of them may be more than one.
			var loops = node is Node.Repeat(_, _, var most) && most != 1 && !ReferenceEquals(node, loop) ||
				node is Node.Counted;

			foreach (var child in node.Children)
				pending.Push((child, inside || loops));
		}

		_directRepeated[rule] = found;

		return found;
	}

	readonly Dictionary<RuleSymbol, HashSet<int>> _directRepeated = [];

	/// <summary>The rules a group of publications reaches, in a stable order.</summary>
	/// <remarks>
	/// Each rule in the order a depth-first walk first enters it, a callee entered where its call
	/// is met. The walk keeps its own stack of the rules it is inside, one frame per rule: a chain
	/// of calls is as long as the grammar makes it, and a C# frame per rule put the limit on the
	/// thread.
	/// </remarks>
	List<RuleSymbol> DirectRules(IReadOnlyList<Publication> publications)
	{
		var seen   = new HashSet<RuleSymbol>();
		var order  = new List<RuleSymbol>();
		var inside = new Stack<BodiesWalk>();

		void Reach(RuleSymbol rule)
		{
			if (!seen.Add(rule))
				return;

			order.Add(rule);

			var bodies = new List<Node> { _graph.Bodies[rule] };

			if (_graph.Trivia.TryGetValue(rule, out var seam))
				bodies.Add(seam);

			inside.Push(new BodiesWalk(bodies));
		}

		foreach (var publication in publications)
		{
			Reach(publication.Rule);

			while (inside.Count > 0)
			{
				var walk = inside.Peek();

				if (!walk.Next(out var node))
				{
					inside.Pop();

					continue;
				}

				// A repetition's synchronization is read by its rule (DirectReachable). Asked before
				// the callee is entered, which changes nothing: it only lengthens this rule's list.
				if (_graph.Recoveries.TryGetValue(node, out var recovery))
					walk.Bodies.Add(recovery.Sync);

				if (node is Node.Call(var called, _))
					Reach(called);
			}
		}

		return order;
	}

	/// <summary>
	/// The method a rule is read by. Not tagged: it is declared in this machine's own reader, whose name
	/// is, and nothing outside that class calls it.
	/// </summary>
	string ReaderOf(RuleSymbol rule)
	{
		return CSharpEmitter.Inner("Read", CSharpEmitter.IdentifierOf(rule));
	}

	/// <summary>
	/// The method the recording reading calls a rule the engine scans first through: the rule's reader, and what the
	/// call recorded where it matched given back (Refuse_DotGram_Gave). Written once a rule, after the readers
	/// (<see cref="RenderGiven"/>), for every rule a call was written through it.
	/// </summary>
	string GivenOf(RuleSymbol rule)
	{
		if (_givenSet.Add(rule))
			_given.Add(rule);

		return CSharpEmitter.Inner("ReadGiven", CSharpEmitter.IdentifierOf(rule));
	}

	/// <summary>The rules a call was written through <see cref="GivenOf"/>, in the order they were first asked.</summary>
	readonly List<RuleSymbol> _given = [];

	readonly HashSet<RuleSymbol> _givenSet = [];

	/// <summary>Whether a call of a rule was written through <see cref="GivenOf"/>: the quiet reading then records less than the recording one.</summary>
	internal bool Gives => _given.Count > 0;

	/// <summary>
	/// Whether a call of a rule the engine scans first was written where a reader that does not say refusals by the rule
	/// writes it through <see cref="GivenOf"/>: the entry keeps the guard it is read under where the quiet reading got
	/// further, whichever of the two the reader is.
	/// </summary>
	internal bool ReadsAgainGuarded { get; set; }

	/// <summary>
	/// Each rule's method that gives back what a call of it recorded where it matched (<see cref="GivenOf"/>). The
	/// three numbers kept are those a call written in place keeps (EmitCall), and live only in this method's frame,
	/// so that the quiet reading, which calls the reader itself, carries none of them.
	/// </summary>
	void RenderGiven(Writer file)
	{
		using (file.Indent())
		{
			// The readers end with a blank line, which stands before the first of these.
			for (var at = 0; at < _given.Count; at++)
			{
				var rule = _given[at];

				if (at > 0)
					file.Line();

				using (file.Block($"public int {CSharpEmitter.Inner("ReadGiven", CSharpEmitter.IdentifierOf(rule))}(int pos)"))
				{
					file.Line("var kept   = failure.Position;");
					file.Line("var ranOut = failure.OutOfInput;");
					file.Line("var tied   = TiedHere_DotGram(ref failure);");
					file.Line($"var q      = {ReaderOf(rule)}(pos);");
					file.Line();
					file.Line("if (q >= 0 && failure.Position <= q && failure.Position >= pos)");
					file.Then("Refuse_DotGram_Gave(ref failure, kept, ranOut, tied);");
					file.Line();
					file.Line("return q;");
				}
			}
		}
	}

	/// <summary>
	/// The calls that close a cycle: from a rule to one still being entered above it. Every
	/// cycle of the call graph has one, so a stack check before each is a check per level of
	/// nesting rather than per rule, which for a ladder of a dozen rules is a dozen times
	/// fewer.
	/// </summary>
	readonly HashSet<(RuleSymbol From, RuleSymbol To)> _backEdges = [];

	void BackEdges(IReadOnlyList<Publication> publications)
	{
		_backEdges.Clear();

		var done  = new HashSet<RuleSymbol>();
		var above = new HashSet<RuleSymbol>();

		// Depth first, with a stack of its own rather than a C# frame per rule entered: a chain
		// of calls is as long as the grammar makes it. Each frame is a rule still being entered
		// and where its reading has got to; the order is the recursion's.
		var entered = new Stack<(RuleSymbol Rule, IEnumerator<Node>? Reading)>();

		void Visit(RuleSymbol rule)
		{
			if (!above.Add(rule))
				return;

			entered.Push((rule, done.Contains(rule) ? null : NodeWalk.Reading(_graph.Bodies[rule], _graph).GetEnumerator()));

			while (entered.Count > 0)
			{
				var (at, reading) = entered.Peek();

				if (reading is not null && reading.MoveNext())
				{
					if (reading.Current is Node.Call(var called, _))
					{
						if (above.Contains(called))
							_backEdges.Add((at, called));
						else if (above.Add(called))
							entered.Push((called, done.Contains(called) ? null : NodeWalk.Reading(_graph.Bodies[called], _graph).GetEnumerator()));
					}

					continue;
				}

				reading?.Dispose();
				entered.Pop();
				done.Add(at);
				above.Remove(at);
			}
		}

		// The trivia read at the two ends of a publication is a root of its own (DirectRules): woven
		// between operands it is in the bodies already, but a rule of one operand reads it only there,
		// and a comment that nests is a cycle whose stack is probed like any other.
		foreach (var publication in publications)
		{
			Visit(publication.Rule);

			if (_graph.Trivia.TryGetValue(publication.Rule, out var seam))
				foreach (var node in NodeWalk.Reading(seam, _graph))
					if (node is Node.Call(var called, _))
						Visit(called);
		}
	}

	/// <summary>The name of the tape of ways back, shared by every direct rendering in a file.</summary>
	internal const string WaysType = "Ways_DotGram";
}
