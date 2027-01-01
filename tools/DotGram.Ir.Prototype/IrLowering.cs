using System;
using System.Text.RegularExpressions;

using DotGram.Grammar.Ir;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Grammar.Plan;

namespace DotGram.Ir.Prototype;

/// <summary>
/// A recognition graph taken to <see cref="IrProgram"/>: a function a rule, read by replay.
/// </summary>
/// <remarks>
/// <para>
/// Throw-away, and it lowers what the test grammars need: sets, texts, sequences, ordered
/// choices, repetitions with number or length bounds, looks, braces, calls, captures of a text
/// or of a value, bindings and references to them, guards, and constructions written as host
/// text, as a sequence or as one capture handed through. Everything else becomes an
/// <see cref="IrStmt.Opaque"/>, which is counted and never run.
/// </para>
/// <para>
/// Whether a choice or a repetition has to stay open is asked of the generator's plan: the
/// decisions its readers take about writing a way (<see cref="WriteDecisions"/>), found by the
/// generator's own planning stage over the same graph. Where the plan has no answer for a node — a
/// rule only a flat machine reads, which has no readers, or a node read in places that disagree —
/// the lowering asks <see cref="Determinism"/> itself, and counts the miss
/// (<see cref="IrProgram.PlanMisses"/>). The values are built while reading, as the generator's
/// immediate carrier builds them.
/// </para>
/// </remarks>
sealed partial class IrLowering
{
	/// <param name="AllResumable">Every choice and every repetition stays open, whatever the proofs say.</param>
	/// <param name="OmitResets">
	/// A failed alternative or turn puts no slot back. Wrong on purpose: what the tests of the
	/// rollback contract run to show that the resets are what holds it.
	/// </param>
	/// <param name="KeepsPartsWhole">
	/// No turn and no alternative is read again in place (<see cref="Retrying"/>): a turn is read
	/// again over its own decisions only past the fewest of a repetition that writes a way, an
	/// alternative only if it is not the last. Wrong on purpose: what a closed repetition whose turn
	/// gives back inside answers otherwise with.
	/// </param>
	/// <param name="ReopensInstead">
	/// With <paramref name="KeepsPartsWhole"/>, a repetition the plan closes is opened where its turn can
	/// fail after a decision of its own (<see cref="Reopen"/>): the answers are right, the ways and the
	/// host calls are not the generated reader's.
	/// </param>
	/// <param name="AsRecorded">
	/// Each place that records a refusal records what the generator's plan says its readers record
	/// there (<see cref="RecordSites"/>): the set and how, a repetition's door, a choice told apart by the
	/// next item. Otherwise each terminal says itself and no door is shut.
	/// </param>
	/// <param name="Supplied">
	/// A probe's reading of what the tree lacks: a fragment naming <c>parserSpan</c> is handed where the rule began and the
	/// position, an operand among several members is the one its captures name, and what the compiler wrote — <c>null</c>,
	/// <c>parserSpan</c>, a sequence of several operands, a join — is a host function of its own (<see cref="Synthetic"/>).
	/// </param>
	public sealed record Options(bool AllResumable = false, bool OmitResets = false, bool KeepsPartsWhole = false, bool ReopensInstead = false, bool AsRecorded = false, bool Supplied = false);

	readonly RecognitionGraph _graph;
	readonly Options          _options;
	readonly IrProgram        _program = new();

	readonly Dictionary<RuleSymbol, IrFunction>               _functions = [];
	readonly Dictionary<string, int>                          _expected  = new(StringComparer.Ordinal);
	readonly Dictionary<int, int>                             _fragmentIds = [];
	readonly IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation> _follow;

	// The function being lowered.
	RuleSymbol                         _rule = null!;
	RuleSymbol?                        _seam;
	List<IrSlot>                       _slots = [];
	Dictionary<string, IrSlot>         _members = new(StringComparer.Ordinal);
	Dictionary<TextBinding, (IrSlot From, IrSlot To)> _bindings = [];
	HashSet<TextBinding>               _rebound = [];
	IrSlot?                            _result;
	bool                               _complete;
	Fold?                              _fold;
	IReadOnlyDictionary<Node, int>?    _levels;
	IrSlot?                            _strength;
	IrSlot?                            _ceiling;
	List<string>                       _accumulators = [];
	IrSlot?                            _start;

	/// <summary>The write decisions of every machine of the plan that has readers.</summary>
	readonly IReadOnlyList<WriteDecisions> _decisions;

	/// <summary>Where the readers of every machine of the plan stop building after a second give-back.</summary>
	readonly IReadOnlyList<DeferralPlan> _deferrals;

	/// <summary>What every place of the readers of every machine of the plan records; empty where the lowering does not ask.</summary>
	readonly IReadOnlyList<RecordSites> _sites;

	IrLowering(RecognitionGraph graph, Options options, IReadOnlyList<WriteDecisions> decisions, IReadOnlyList<DeferralPlan> deferrals, IReadOnlyList<RecordSites> sites)
	{
		_sites     = sites;
		_graph     = graph;
		_options   = options;
		_follow    = FollowSets.Of(graph);
		_decisions = decisions;
		_deferrals = deferrals;
	}

	/// <summary>The rules the publications reach, lowered, asking the generator's plan of the graph.</summary>
	public static IrProgram Lower(RecognitionGraph graph, Options? options = null)
	{
		var machines = PlannedMachines(graph);

		return Lower(graph, options, everyRule: false,
			[.. machines.Select(static machine => machine.Writes).OfType<WriteDecisions>()],
			[.. machines.Select(static machine => machine.Deferral).OfType<DeferralPlan>()],
			options is { AsRecorded: true } ? [.. machines.Select(static machine => machine.Sites).OfType<RecordSites>()] : []);
	}

	/// <param name="everyRule">Every rule of the graph that has a body, reached or not: what a measurement of the lowering asks.</param>
	/// <param name="decisions">What the plan decided about ways on the tape (<see cref="Planned"/>); empty asks every node of the lowering's own proofs.</param>
	/// <param name="deferrals">Where the plan's readers stop building after a second give-back; empty, nowhere.</param>
	/// <param name="sites">What the plan's readers record at each place (<see cref="Options.AsRecorded"/>); empty, each terminal says itself.</param>
	public static IrProgram Lower(
		RecognitionGraph graph, Options? options, bool everyRule, IReadOnlyList<WriteDecisions> decisions, IReadOnlyList<DeferralPlan>? deferrals = null,
		IReadOnlyList<RecordSites>? sites = null)
	{
		var lowering = new IrLowering(graph, options ?? new Options(), decisions, deferrals ?? [], sites ?? []);

		lowering.Run(everyRule);

		return lowering._program;
	}

	/// <summary>
	/// The generator's plan of the graph — its planning stage, run as it runs for a file with no
	/// options asked — and of it the write decisions of every machine that has readers.
	/// </summary>
	public static IReadOnlyList<WriteDecisions> Planned(RecognitionGraph graph)
	{
		return [.. PlannedMachines(graph).Select(static machine => machine.Writes).OfType<WriteDecisions>()];
	}

	/// <summary>The machines of the generator's plan of the graph.</summary>
	static IReadOnlyList<MachinePlan> PlannedMachines(RecognitionGraph graph)
	{
		var context = new EmitContext { Diagnostics = new List<GramDiagnostic>() };

		CSharpEmitter.Emit(graph, new GramCompilerOptions(), context);

		return [.. (context.Plan ?? throw new InvalidOperationException("The generator made no plan of the graph.")).Machines];
	}

	/// <summary>
	/// Whether a loop of a rule that asks for another reading stops building after its second
	/// give-back, as the readers that read the rule decide it; no where none of them read it or
	/// where they do not agree, a miss counted (<see cref="IrProgram.DeferralMisses"/>).
	/// </summary>
	bool DefersAt(RuleSymbol owner, RetrySite site)
	{
		bool? agreed = null;

		foreach (var deferral in _deferrals)
		{
			bool answer;

			try
			{
				answer = deferral.DefersOnGiveBack && deferral.Excluded(owner, site) is null;
			}
			catch (InvalidOperationException)
			{
				continue;
			}

			if (agreed is { } other && other != answer)
			{
				_program.DeferralMisses++;

				return false;
			}

			agreed = answer;
		}

		if (agreed is null && _deferrals.Count > 0)
			_program.DeferralMisses++;

		return agreed ?? false;
	}

	/// <summary>
	/// What the plan decided about writing a way at a node of the rule being lowered — a repetition,
	/// or a choice by its first alternative and how many there are — or null where no machine's
	/// readers decided it there alike; a miss, counted.
	/// </summary>
	bool? PlannedWay(Node node, int count)
	{
		_program.PlanAsked++;

		// The rule's own reader first, and where it has no answer — a rule the readers write in place
		// where it is called — any reader that reads the node, where they all agree.
		var found = Agreed(_rule) ?? Agreed(null);

		if (found is null)
		{
			_program.PlanMisses++;

			return null;
		}

		return found.WritesAWay;

		WriteDecision? Agreed(RuleSymbol? owner)
		{
			WriteDecision? agreed = null;

			foreach (var decisions in _decisions)
			{
				if (decisions.Agreed(owner, node, count) is not { } decision)
					continue;

				if (agreed is not null && agreed != decision)
					return null;

				agreed = decision;
			}

			return agreed;
		}
	}

	void Run(bool everyRule)
	{
		var rules = new List<RuleSymbol>();

		if (everyRule)
			rules.AddRange(_graph.Rules.Where(_graph.Bodies.ContainsKey));
		else
		{
			var reached = new HashSet<RuleSymbol>();

			foreach (var publication in _graph.Publications)
				reached.UnionWith(_graph.Reaches(publication.Rule));

			rules.AddRange(_graph.Rules.Where(rule => reached.Contains(rule) && _graph.Bodies.ContainsKey(rule)));
		}

		NumberFragments(rules);

		foreach (var rule in rules)
		{
			var function = new IrFunction(_program.Functions.Count, rule.Name);

			_functions.Add(rule, function);
			_program.Functions.Add(function);
		}

		foreach (var rule in rules)
			LowerRule(rule);

		Unread(rules);
		Settle();

		foreach (var publication in _graph.Publications)
		{
			if (publication.Kind != PublishKind.Parse || !_functions.TryGetValue(publication.Rule, out var read))
				continue;

			var entry = new IrFunction(_program.Functions.Count, "parse_" + publication.MethodName);
			var value = new IrSlot(0, "value", IrSlotKind.Value, null);
			var from  = new IrSlot(1, "from", IrSlotKind.Position, null);

			// The trivia the rule sees stands before its first item and after its last too, where nothing of
			// the rule's own reads it: a publication reads it at both ends of the input.
			IrStmt[] around = [];
			var      whole  = read.Complete;

			if (_graph.Trivia.TryGetValue(publication.Rule, out var trivia))
			{
				if (trivia is Node.Call { Arguments.Count: 0 } skipped && _functions.TryGetValue(skipped.Rule, out var skipping))
					around = [new IrStmt.Call(skipping, null, false)];
				else
				{
					around = [new IrStmt.Opaque("trivia at the ends of a publication that is no call of a rule")];
					whole  = false;
				}
			}

			// A rule that builds nothing is worth the text it read, which here is the whole input.
			IrStmt body = new IrStmt.Scope([value, from], new IrStmt.Block(read.Result is null
				?
				[
					.. around,
					new IrStmt.Assign(from, IrExpr.Position.Instance),
					new IrStmt.Call(read, null, false) { Strength = read.Strength is null ? -1 : 0 },
					.. around,
					new IrStmt.MatchEnd(Expect("end of input")),
					new IrStmt.Assign(value, new IrExpr.Text(from)),
				]
				:
				[
					.. around,
					new IrStmt.Call(read, value, false) { Strength = read.Strength is null ? -1 : 0 },
					.. around,
					new IrStmt.MatchEnd(Expect("end of input")),
				]));

			entry.Body      = read.Decides ? new IrStmt.Replay(body) { Defers = DefersAt(publication.Rule, RetrySite.Entry) } : body;
			entry.Result    = value;
			entry.SlotCount = 2;
			entry.Decides   = false;
			entry.Complete  = whole;
			entry.Reading   = publication.Reading;

			_program.Functions.Add(entry);
			_program.Entries[publication.MethodName] = entry;
		}

		foreach (var function in _program.Functions)
			_program.NodeCount += Count(function.Body);
	}

	static int Count(IrStmt stmt)
	{
		var count = 1 + stmt switch
		{
			IrStmt.Assign                => 1,
			IrStmt.Append                => 1,
			IrStmt.Guard guard           => guard.Arguments.Count,
			IrStmt.Construct build       => build.Arguments.Count,
			IrStmt.Repeat repeat         => repeat.Max is null ? 1 : 2,
			_                            => 0,
		};

		foreach (var child in stmt.Children)
			count += Count(child);

		return count;
	}

	/// <summary>
	/// A fragment's number is the rank of where it was written, so that a copy of a rule made by
	/// normalization calls the fragment its original calls.
	/// </summary>
	void NumberFragments(List<RuleSymbol> rules)
	{
		var places = new SortedSet<int>();

		foreach (var rule in rules)
		{
			foreach (var node in NodeWalk.Descendants(_graph.Bodies[rule]))
			{
				if (node is Node.Guard { At: >= 0 } guard)
					places.Add(guard.At);
				else if (node is Node.Construct(_, Construction.Expression { At: >= 0 } expression) && PassedThrough(expression.Text) is null)
					places.Add(expression.At);
			}
		}

		foreach (var place in places)
			_fragmentIds.Add(place, _fragmentIds.Count);
	}

	void LowerRule(RuleSymbol rule)
	{
		var function = _functions[rule];

		_rule     = rule;
		_start    = null;
		_seam     = FollowSets.SeamOf(rule, _graph);
		_slots    = [];
		_members  = new(StringComparer.Ordinal);
		_bindings = [];
		_rebound  = [];
		_result   = null;
		_complete = true;

		var body = _graph.Bodies[rule];

		if (_graph.Lifted.ContainsKey(rule) || _graph.Externals.ContainsKey(rule))
		{
			function.Body     = Unsupported(body, "a rule with a lift or an external");
			function.Complete = false;

			foreach (var _ in NodeWalk.Descendants(body))
				_program.GraphNodes++;

			return;
		}

		foreach (var node in NodeWalk.Descendants(body))
			if (node is Node.Repeat { Max: not 1 } or Node.Counted)
				foreach (var inner in NodeWalk.Descendants(node))
					if (inner is Node.Bind bind)
						_rebound.Add(bind.Binding);

		// A fold writes its value again with each tail it reads.
		if (Valued(rule))
			_result = NewSlot("result", _graph.Folds.ContainsKey(rule) ? IrSlotKind.Folded : IrSlotKind.Value, _graph.Types.TryGetValue(rule, out var type) ? type : null);

		// A capture a tail of a fold makes is the tail's own, written again by each turn: one value, not a list.
		var perTurn = _graph.Folds.TryGetValue(rule, out var folded) ? Turned(folded.Loop) : [];

		if (_graph.Results.TryGetValue(rule, out var members))
		{
			foreach (var member in members)
			{
				var kind = perTurn.Contains(member.Name) ? IrSlotKind.Folded : member.IsSequence ? IrSlotKind.List : IrSlotKind.Value;
				var slot = NewSlot(member.Name, kind,
					member.Rule is { } built && _graph.Types.TryGetValue(built, out var memberType) ? memberType : null);

				_members[member.Name] = slot;

				foreach (var joined in member.Joins)
					_members[joined] = slot;
			}

			if (members.Count > 0 && _result is null)
			{
				// What the rule hands back is a type the generator would write for its captures.
				_complete = false;
				Tally("a rule whose value is a generated type");
			}
		}

		// A rule that comes back to itself on its left reads its bases and then a loop over its tails, each tail
		// taking the value so far as its accumulator. One written with binding powers is read at a strength, and
		// keeps the strength its last operand was read at as the ceiling of the turns after it.
		_fold     = _graph.Folds.TryGetValue(rule, out var fold) ? fold : null;
		_levels   = _graph.Climbing.TryGetValue(rule, out var levels) ? levels : null;
		_strength = _levels is null ? null : NewSlot("strength", IrSlotKind.Position, null);
		_ceiling  = _levels is { Count: > 0 } ? NewSlot("ceiling", IrSlotKind.Rebound, null) : null;

		function.Strength = _strength;

		// What a tail calls the value so far is no capture of the rule as written again: a slot of its own.
		_accumulators = [];

		if (_fold is not null)
		{
			foreach (var name in _fold.Accumulators.Values.Distinct(StringComparer.Ordinal))
			{
				if (_result is not null && !_members.ContainsKey(name))
					_members[name] = NewSlot(name, IrSlotKind.Folded, _result.Type);

				_accumulators.Add(name);
			}
		}

		var following = _follow.TryGetValue(rule, out var known) ? known : FollowSets.Continuation.All;
		var lowered   = Lower(body, following, []);

		if (_ceiling is not null)
			lowered = new IrStmt.Block([new IrStmt.Assign(_ceiling, new IrExpr.Number(int.MaxValue)), lowered]);

		// Where a fragment reads the text the rule has read, the rule keeps where it began.
		if (_start is not null)
			lowered = new IrStmt.Block([new IrStmt.Assign(_start, IrExpr.Position.Instance), lowered]);

		// A slot has one lifetime: where a scope inside the body declares it — the start of a text a
		// capture cuts — the function's own scope does not declare it again.
		var inside = new HashSet<IrSlot>(ReferenceEqualityComparer.Instance);

		Declared(lowered, inside);

		// The strength is handed in by the call, not declared by the body.
		function.Body      = new IrStmt.Scope([.. _slots.Where(slot => !inside.Contains(slot) && slot != _strength)], lowered);
		function.Result    = _result;
		function.SlotCount = _slots.Count;
		function.Complete  = _complete;
	}

	/// <summary>The names a fold's loop captures in a turn of its own, not inside a repetition of the turn.</summary>
	static HashSet<string> Turned(Node loop)
	{
		var names = new HashSet<string>(StringComparer.Ordinal);

		Walk(((Node.Repeat)loop).Body);

		return names;

		void Walk(Node node)
		{
			if (node is Node.Repeat or Node.Counted)
				return;

			if (node is Node.Capture capture)
				names.Add(capture.Name);

			foreach (var child in node.Children)
				Walk(child);
		}
	}

	/// <summary>The slots the scopes of a statement declare.</summary>
	static void Declared(IrStmt stmt, HashSet<IrSlot> into)
	{
		if (stmt is IrStmt.Scope scope)
			into.UnionWith(scope.Slots);

		foreach (var child in stmt.Children)
			Declared(child, into);
	}

	bool Valued(RuleSymbol rule)
	{
		return _graph.Types.ContainsKey(rule) ||
			(_graph.Bodies.TryGetValue(rule, out var body) && (body is Node.Construct || body is Node.Choice choice && choice.Nodes.Any(static one => one is Node.Construct)));
	}

	IrSlot NewSlot(string name, IrSlotKind kind, string? type)
	{
		var slot = new IrSlot(_slots.Count, name, kind, type);

		_slots.Add(slot);

		return slot;
	}

	int Guarding(int expected)
	{
		_program.Guarding.Add(expected);

		return expected;
	}

	int Expect(string label)
	{
		return Expect(label, [label]);
	}

	/// <summary>A set the plan records, by the items it holds.</summary>
	int Expect(RecordSite site)
	{
		return Expect(Label(site), site.Items);
	}

	int Expect(string label, IReadOnlyList<string> items)
	{
		if (!_expected.TryGetValue(label, out var index))
		{
			_expected.Add(label, index = _program.Expected.Count);
			_program.Expected.Add(label);
			_program.ExpectedItems.Add(items);
		}

		return index;
	}

	void Tally(string what)
	{
		_program.UnsupportedKinds[what] = _program.UnsupportedKinds.TryGetValue(what, out var count) ? count + 1 : 1;
	}

	IrStmt Unsupported(Node node, string? what = null)
	{
		what ??= node.GetType().Name;

		_complete = false;
		_program.UnsupportedNodes++;
		Tally(what);

		return new IrStmt.Opaque(what);
	}

	IReadOnlyList<IrSlot> Resets(HashSet<IrSlot> assigned)
	{
		return _options.OmitResets ? [] : [.. assigned.OrderBy(static slot => slot.Index)];
	}

	/// <summary>
	/// A node lowered; an alternative of a fold or of a rule with binding powers with what it says besides: a tail of a
	/// rule with binding powers tried only at a strength it may be read at, a tail of a fold given the value so far, and
	/// what an alternative leaves the next turn as its ceiling.
	/// </summary>
	IrStmt Lower(Node node, FollowSets.Continuation following, HashSet<IrSlot> assigned)
	{
		if (_fold is null && _levels is null)
			return LowerNode(node, following, assigned);

		var accumulates = _fold is not null && _fold.Accumulators.TryGetValue(node, out var accumulator);
		var level       = _levels is not null && _levels.TryGetValue(node, out var at) ? at : -1;
		var ceils       = _ceiling is not null && _graph.Ceilings.TryGetValue(node, out var after) && (level >= 0 || after >= 0) ? after : (int?)null;

		if (!accumulates && level < 0 && ceils is null)
			return LowerNode(node, following, assigned);

		var items = new List<IrStmt>();

		if (level >= 0)
			items.Add(new IrStmt.Climb(level, _strength!, _ceiling));

		if (accumulates)
		{
			if (_result is null || !_members.TryGetValue(_fold!.Accumulators[node], out var into))
				return Unsupported(node, "a fold whose accumulator is no member of a rule with a value");

			items.Add(new IrStmt.Assign(into, new IrExpr.Slot(_result)));
			assigned.Add(into);
		}

		items.Add(LowerNode(node, following, assigned));

		if (ceils is { } strength)
		{
			items.Add(new IrStmt.Assign(_ceiling!, new IrExpr.Number(strength >= 0 ? strength : int.MaxValue)));
			assigned.Add(_ceiling!);
		}

		return new IrStmt.Block(items);
	}

	IrStmt LowerNode(Node node, FollowSets.Continuation following, HashSet<IrSlot> assigned)
	{
		_program.GraphNodes++;

		switch (node)
		{
			case Node.Empty:
				return new IrStmt.Block([]);

			case Node.Element element:
				return element.Categories.Count > 0 || element.References.Count > 0
					? Unsupported(node, "a set that names a category or a rule")
					: new IrStmt.MatchSet(element.Ranges, element.IsNegated, Recorded<TerminalSite>(node) ?? Expect(element.ToString()));

			case Node.Literal literal:
				// A literal that is one of a run is a place of its own kind, beside the one where it stands alone.
				return new IrStmt.MatchText(literal.Text, literal.IgnoreCase, Recorded<TerminalSite, RunMemberSite>(node) ?? Expect(literal.ToString()));

			case Node.Sequence sequence:
			{
				// What follows each part is what the parts after it begin with, worked out from the end.
				var after = new FollowSets.Continuation[sequence.Nodes.Count];
				var next  = following;

				for (var i = sequence.Nodes.Count - 1; i >= 0; i--)
				{
					after[i] = next;
					next     = Preceding(sequence.Nodes[i], next);
				}

				var items = new IrStmt[sequence.Nodes.Count];

				for (var i = 0; i < items.Length; i++)
					items[i] = Lower(sequence.Nodes[i], after[i], assigned);

				return new IrStmt.Block(items);
			}

			case Node.Choice { Selection: not null }:
				return Unsupported(node, "a choice with a selector");

			case Node.Choice choice:
			{
				var alternatives = new IrStmt[choice.Nodes.Count];
				var resets       = new IReadOnlyList<IrSlot>[choice.Nodes.Count];

				for (var i = 0; i < alternatives.Length; i++)
				{
					var inside = new HashSet<IrSlot>();

					alternatives[i] = Lower(choice.Nodes[i], following, inside);
					resets[i]       = Resets(inside);
					assigned.UnionWith(inside);
				}

				var lowered = new IrStmt.Choice(alternatives, resets,
					_options.AllResumable ||
					(PlannedWay(choice.Nodes[0], choice.Nodes.Count) ?? !Proved(() => Determinism.Of(choice, following, _graph, _seam))));

				return _sites.Count > 0 ? AsRecorded(choice.Nodes, lowered) : lowered;
			}

			case Node.Atomic atomic:
			{
				var inside = new HashSet<IrSlot>();
				var body   = Lower(atomic.Body, following.Committed(), inside);

				assigned.UnionWith(inside);

				return new IrStmt.Commit(body, Resets(inside)) { Defers = DefersAt(_rule, RetrySite.Atomic) };
			}

			case Node.Repeat repeat when _graph.Recoveries.ContainsKey(repeat):
				return Unsupported(node, "a repetition that recovers");

			case Node.Repeat repeat:
				return Repeated(
					repeat.Body, new IrExpr.Number(repeat.Min), repeat.Max is { } max ? new IrExpr.Number(max) : null,
					Preceding(repeat, following), assigned,
					_options.AllResumable ||
					(PlannedWay(repeat, 0) ?? !(repeat.Max == repeat.Min || Proved(() => Determinism.NeverGivesBack(repeat, following.Taught, _graph, _seam)))),
					at: repeat);

			case Node.Counted counted:
				return Repeated(
					counted.Body, Bound(counted.Min), counted.Max is { } most ? Bound(most) : null,
					FollowSets.Continuation.All, assigned, resumable: true, at: counted);

			case Node.Lookahead look:
			{
				var inside = new HashSet<IrSlot>();
				var body   = Lower(look.Body, FollowSets.Continuation.Sealed, inside);

				assigned.UnionWith(inside);

				var ends = !look.IsPositive && look.Body is Node.Element { IsNegated: true, Ranges.Count: 0, Categories.Count: 0, References.Count: 0 };

				return new IrStmt.Look(look.IsPositive, body, Resets(inside), RecordedLook(look) ??
					Expect(ends ? "end of input" : (look.IsPositive ? "" : "not ") + look.Body));
			}

			case Node.Capture capture:
				return Captured(capture, following, assigned);

			case Node.Bind bind:
			{
				var (from, to) = BindingSlots(bind.Binding);

				assigned.Add(from);
				assigned.Add(to);

				return new IrStmt.Block(
				[
					new IrStmt.Assign(from, IrExpr.Position.Instance),
					Lower(bind.Body, following, assigned),
					new IrStmt.Assign(to, IrExpr.Position.Instance),
				]);
			}

			case Node.Same same:
			{
				var (from, to) = BindingSlots(same.Binding);

				return new IrStmt.MatchSame(from, to, Recorded<TerminalSite>(node) ?? Expect(same.ToString()));
			}

			case Node.Guard guard:
			{
				var fragment = Fragment(guard.Text, guard.At, isGuard: true);

				return fragment is null
					? Unsupported(node, "a guard the compiler wrote")
					: new IrStmt.Guard(fragment, Arguments(fragment), Guarding(Expect(guard.OnFail ?? "when " + fragment.Name, [Machine.Guarded(guard)])));
			}

			case Node.Construct construct:
				return Constructed(construct, following, assigned);

			case Node.Reading reading:
				return new IrStmt.Reading(reading.Readings);

			case Node.Call { Arguments.Count: > 0 }:
				return Unsupported(node, "a call with arguments");

			// A rule of one character the readers read where it is called (MachinePlan.ReadInPlace) is
			// tested there as one character, and refused as the call is said.
			case Node.Call call when Fact<TerminalSite>(call) is { } tested && FirstSets.Of(call, _graph) is { Ends: false, Nothing: false } one:
				Asked(tested);

				return new IrStmt.MatchSet(one.Ranges, false, tested.Records ? Expect(tested) : -1);

			case Node.Call call:
				return _functions.TryGetValue(call.Rule, out var target)
					? new IrStmt.Call(target, null, false) { Says = Saying(call), Names = Naming(call), GivesBack = GivingBack(call), Strength = StrengthOf(call) }
					: Unsupported(node, "a call of a rule with no body");

			default:
				return Unsupported(node);
		}
	}

	FollowSets.Continuation Preceding(Node node, FollowSets.Continuation after)
	{
		try
		{
			return FollowSets.Precedes(node, after, _graph, _seam);
		}
		catch (Exception exception) when (exception is InvalidOperationException or KeyNotFoundException or NotSupportedException)
		{
			return FollowSets.Continuation.All;
		}
	}

	/// <summary>A proof asked of the generator; one that cannot be asked proves nothing.</summary>
	static bool Proved(Func<bool> proof)
	{
		try
		{
			return proof();
		}
		catch (Exception exception) when (exception is InvalidOperationException or KeyNotFoundException or NotSupportedException)
		{
			return false;
		}
	}

	IrExpr Bound(CountBound bound)
	{
		if (bound is CountBound.Items items)
			return new IrExpr.Number(items.Count);

		var (from, to) = BindingSlots(((CountBound.Length)bound).Binding);

		return new IrExpr.Length(from, to);
	}

	(IrSlot From, IrSlot To) BindingSlots(TextBinding binding)
	{
		if (!_bindings.TryGetValue(binding, out var slots))
		{
			var kind = _rebound.Contains(binding) ? IrSlotKind.Rebound : IrSlotKind.Position;

			_bindings.Add(binding, slots = (NewSlot(binding.Name + "From", kind, null), NewSlot(binding.Name + "To", kind, null)));
		}

		return slots;
	}

	IrStmt Repeated(
		Node body, IrExpr min, IrExpr? max, FollowSets.Continuation following, HashSet<IrSlot> assigned, bool resumable, Node? at = null)
	{
		var inside = new HashSet<IrSlot>();
		var turn   = Lower(body, following, inside);

		assigned.UnionWith(inside);

		var repeat = new IrStmt.Repeat(turn, min, max, Resets(inside), resumable);

		// A count whose bounds crossed as they were read stops at its most and says the turn it was owed.
		if (_sites.Count > 0 && at is Node.Counted && Asked(Fact<ShortSite>(body), misses: false) is { } owed)
			repeat = repeat with { Short = Expect(owed) };

		// Behind the door the reader shuts, no turn is read and nothing of it is said.
		// A count's turns read one by one have their door where the turn is, as the reader keys it.
		if (_sites.Count > 0 && at is not null && Asked(Fact<DoorSite>(at) ?? (at is Node.Counted ? Fact<DoorSite>(body) : null), misses: false) is { } door)
		{
			repeat = repeat with
			{
				Door              = door.Begins,
				DoorPastLeast     = door.PastFewest,
				DoorQuietOnly     = door.QuietOnly,
				DoorShort         = door.Items.Count > 0 ? Expect(door) : -1,
				DoorShortFurthest = door.Furthest,
			};

			// A fold's loop notes, where its door shuts, what could have gone on there.
			if (Asked(Fact<TailsSite>(at), misses: false) is { } tails)
				repeat = repeat with { Tails = Expect(tails), TailsFurthest = tails.Furthest };

			// A count read as a run of one test a character says that test's set wherever it stops short of the fewest.
			if (at is Node.Counted && door.Scanned && turn is IrStmt.MatchSet scanned && scanned.Expected >= 0)
				repeat = repeat with { Short = scanned.Expected };
		}

		return repeat;
	}

	/// <summary>
	/// What the plan's readers record at a place of the rule being lowered (<see cref="Options.AsRecorded"/>):
	/// the place keyed as the generator keys it, the rule a settled copy was made from and the node it was
	/// copied from. Null where the lowering does not ask, or the plan has no such place there.
	/// </summary>
	/// <remarks>
	/// A terminal and a look always have a place where the readers read them, and one the plan does not
	/// hold is a miss (<see cref="IrProgram.SiteMisses"/>); a choice or a repetition has one only where the
	/// readers decide it by the next item, and is counted where it does.
	/// </remarks>
	T? Fact<T>(Node node, int count = 0)
		where T : RecordSite
	{
		if (_sites.Count == 0)
			return null;

		var owner = _graph.Counted(_rule);
		var at    = _graph.Original(node);

		foreach (var sites in _sites)
			if (sites.Held<T>(owner, at, count) is { } held)
				return held;

		return null;
	}

	/// <summary>Counts a place asked of the plan, and a miss where it had no answer; the answer, read.</summary>
	T? Asked<T>(T? site, bool misses = true)
		where T : class
	{
		if (site is not null || misses)
			_program.SitesAsked++;

		if (site is null && misses)
			_program.SiteMisses++;

		if (site is RecordSite read && _read.Add(read))
		{
			var kind = read is DoorSite { Items.Count: > 0 } ? "DoorSite short" : read.GetType().Name;

			_program.ReadKinds[kind] = _program.ReadKinds.GetValueOrDefault(kind) + 1;
		}

		return site;
	}

	/// <summary>The places of the plan the lowering read (<see cref="Asked"/>).</summary>
	readonly HashSet<RecordSite> _read = [];

	/// <summary>
	/// Counts as misses the places the plan holds in the bodies of the rules lowered that the lowering did not
	/// read — a kind it does not lower, a choice told apart past the seam, a group it could not map — by kind:
	/// what the generated reader records there, the lowering does not. A place is read where any machine's
	/// answer for it was.
	/// </summary>
	void Unread(List<RuleSymbol> rules)
	{
		if (_sites.Count == 0)
			return;

		var owners = rules.Select(_graph.Counted).ToHashSet();
		var nodes  = NodeWalk.ByIdentity(rules.SelectMany(rule => NodeWalk.Descendants(_graph.Bodies[rule])));
		var read   = new HashSet<(RuleSymbol, Node, int, Type)>(PlaceIdentity.Instance);

		foreach (var sites in _sites)
			foreach (var (owner, node, count, site) in sites.All())
				if (_read.Contains(site))
					read.Add((owner, node, count, site.GetType()));

		foreach (var sites in _sites)
			foreach (var (owner, node, count, site) in sites.All())
			{
				if (!owners.Contains(owner) || !nodes.Contains(node) || !read.Add((owner, node, count, site.GetType())))
					continue;

				var kind = site is DispatchSite { Seam: true } ? "DispatchSite past the seam" : site.GetType().Name;

				_program.SitesAsked++;
				_program.SiteMisses++;
				_program.UnreadKinds[kind] = _program.UnreadKinds.GetValueOrDefault(kind) + 1;
			}
	}

	/// <summary>A place by the identity of its rule and node.</summary>
	sealed class PlaceIdentity : IEqualityComparer<(RuleSymbol Owner, Node Node, int Count, Type Kind)>
	{
		public static readonly PlaceIdentity Instance = new();

		public bool Equals((RuleSymbol Owner, Node Node, int Count, Type Kind) one, (RuleSymbol Owner, Node Node, int Count, Type Kind) other)
		{
			return ReferenceEquals(one.Owner, other.Owner) && ReferenceEquals(one.Node, other.Node) && one.Count == other.Count && one.Kind == other.Kind;
		}

		public int GetHashCode((RuleSymbol Owner, Node Node, int Count, Type Kind) place)
		{
			return HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(place.Owner),
				System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(place.Node), place.Count, place.Kind);
		}
	}

	/// <summary>The rule's own words a call records where the rule refused having read nothing, as the plan says; -1 for none.</summary>
	int Saying(Node.Call call)
	{
		return Asked(Fact<MessageSite>(call), misses: false) is { } said ? Expect(said) : -1;
	}

	/// <summary>The name a call of a rule that reads one lexeme records where the rule refused having read nothing, as the plan says; -1 for none.</summary>
	int Naming(Node.Call call)
	{
		return Asked(Fact<LexemeSite>(call), misses: false) is { } named ? Expect(named) : -1;
	}

	/// <summary>Whether the plan's reader gives back what a call recorded where it matched (<see cref="GaveSite"/>).</summary>
	bool GivingBack(Node.Call call)
	{
		return Asked(Fact<GaveSite>(call), misses: false) is not null;
	}

	/// <summary>A set as the readers say it: its items, one label.</summary>
	static string Label(RecordSite site)
	{
		return string.Join(" | ", site.Items);
	}

	/// <summary>What a terminal records, as the plan says: its set, or nothing where it records for none (-1); null where the plan was not asked.</summary>
	int? Recorded<T>(Node node)
		where T : RecordSite
	{
		if (_sites.Count == 0)
			return null;

		return Asked(Fact<T>(node)) is { } site ? site.Records ? Expect(site) : -1 : null;
	}

	/// <summary>What a terminal records where it may be either of two kinds of place, as the plan says; one place asked.</summary>
	int? Recorded<T1, T2>(Node node)
		where T1 : RecordSite
		where T2 : RecordSite
	{
		if (_sites.Count == 0)
			return null;

		return Asked(Fact<T1>(node) ?? (RecordSite?)Fact<T2>(node)) is { } site ? site.Records ? Expect(site) : -1 : null;
	}

	/// <summary>
	/// What a look records where it refuses: the end, the rule it is the body of, or nothing named — recorded
	/// where it stands (-2), or not at all (-1). Null where the plan was not asked or has none of them.
	/// </summary>
	int? RecordedLook(Node.Lookahead look)
	{
		if (_sites.Count == 0)
			return null;

		RecordSite? site = Fact<EndSite>(look) ?? Fact<NamedSite>(look) ?? (RecordSite?)Fact<SilentSite>(look);

		return Asked(site) switch
		{
			null                       => null,
			SilentSite { Records: true } => IrStmt.Nothing,
			SilentSite                   => IrStmt.Unrecorded,
			var said                     => Expect(said),
		};
	}

	/// <summary>
	/// A choice as the plan's readers read it where they decide it by the next item: told apart into the
	/// groups the item tells apart, each tried in order inside, with the widest read by the call it begins
	/// with; or behind a door, refused (or, an optional, noted) where the item begins no alternative.
	/// </summary>
	IrStmt AsRecorded(IReadOnlyList<Node> nodes, IrStmt.Choice choice)
	{
		var count = nodes.Count;

		// Past the seam the item that tells the alternatives apart is the one after the seam every alternative begins with.
		if (Fact<DispatchSite>(nodes[0], count) is { } dispatch)
		{
			var past = dispatch.Seam && WriteProofs.Bare(nodes[dispatch.Members[0][0]]) is Node.Sequence { Nodes.Count: > 0 } led
				? LowerNode(led.Nodes[0], FollowSets.Continuation.All, [])
				: null;

			if (dispatch.Seam && past is null)
				return choice;

			var over         = Fact<OverSite>(nodes[0], count);
			var otherwise    = Expect(dispatch);
			var alternatives = new List<IrStmt>();
			var resets       = new List<IReadOnlyList<IrSlot>>();

			if (dispatch.Members.Any(static members => members.Any(static one => one < 0)))
				return choice;

			var unless = Unguarded(nodes, dispatch.Members, choice.Alternatives);

			for (var g = 0; g < dispatch.Members.Count; g++)
			{
				var members = dispatch.Members[g];
				var each    = members.Select(one => choice.Alternatives[one]).ToArray();

				// A group of one alternative led by a guard: the guard that says no says what the other groups begin
				// with. In a group of more the reader tries the members in order, as a choice of its own, and each
				// guard says its own set: the plan names the place, and nothing there says it.
				if (Asked(Fact<GuardedGroupSite>(nodes[members[0]], members.Count), misses: false) is { } guarded && members.Count == 1)
					each[0] = GuardRefusing(each[0], Expect(guarded));

				if (members.Count > 1)
					Ran([.. members.Select(one => nodes[one])], each);

				IrStmt group = members.Count == 1
					? each[0]
					: new IrStmt.Choice(each, [.. members.Select(one => choice.Resets[one])],
						_options.AllResumable || (PlannedWay(nodes[members[0]], members.Count) ?? choice.Resumable));

				if (g == dispatch.Called)
					group = RefusingWith(group, otherwise, over is null ? -1 : Expect(over), unless);

				alternatives.Add(group);
				resets.Add([.. members.SelectMany(one => choice.Resets[one]).Distinct()]);
			}

			Asked(dispatch, misses: false);

			if (over is not null && dispatch.Called >= 0)
				Asked(over, misses: false);

			return new IrStmt.Choice(alternatives, resets, false)
			{
				Dispatch = new IrDispatch(dispatch.Begins, otherwise) { Called = dispatch.Called, Unless = unless, Past = past },
			};
		}

		var tried = choice.Alternatives.ToArray();

		Ran(nodes, tried);
		choice = choice with { Alternatives = tried };

		if (Asked(Fact<PredictedSite>(nodes[0], count), misses: false) is { } predicted)
			return choice with { Gate = new IrGate(predicted.Begins, Expect(predicted), Empty: false) };

		if (Asked(Fact<OptionalSite>(nodes[0], count), misses: false) is { } optional)
			return choice with { Gate = new IrGate(optional.Begins, Expect(optional), Empty: true) };

		// Not every choice is decided by its next item: one tried in order records nothing of its own.
		return choice;
	}

	/// <summary>
	/// The run of literals a choice ends with, where the plan's readers refuse it as one (<see cref="RunSite"/>):
	/// the last of them is given the run, the sets it says narrowed by the prefix the input agrees with.
	/// </summary>
	void Ran(IReadOnlyList<Node> nodes, IrStmt[] alternatives)
	{
		if (nodes[^1] is not Node.Literal || alternatives[^1] is not IrStmt.MatchText last || Asked(Fact<RunSite>(nodes[^1]), misses: false) is not { } run)
			return;

		var count = run.Items.Count;
		var texts = new List<string>(count);

		foreach (var node in nodes.Skip(nodes.Count - count))
			texts.Add(node is Node.Literal literal ? literal.Text : throw new InvalidOperationException("A run of literals holds something else: " + node));

		var narrowed = new List<(string Prefix, int Expected)>();

		foreach (var length in Enumerable.Range(1, texts.Max(static one => one.Length)).Reverse())
			foreach (var prefix in texts.Where(one => one.Length >= length).Select(one => one[..length]).Distinct(StringComparer.Ordinal))
			{
				var items = Enumerable.Range(0, count).Where(i => texts[i].StartsWith(prefix, StringComparison.Ordinal)).Select(i => run.Items[i]);

				narrowed.Add((prefix, Expect(string.Join(" | ", items), [.. items])));
			}

		alternatives[^1] = last with { Run = new IrRun(texts, Expect(run), narrowed) };
	}

	/// <summary>A block whose first step that reads is given <see cref="RefusingWith"/>: a capture's start before it reads nothing.</summary>
	static IrStmt Leading(IrStmt.Block block, int expected, int over, IrUnless? unless)
	{
		var items = block.Items.ToList();
		var first = items.FindIndex(static one => one is not IrStmt.Assign);

		if (first >= 0)
			items[first] = RefusingWith(items[first], expected, over, unless);

		return new IrStmt.Block(items);
	}

	/// <summary>The part, with the call it begins with recording the choice's set where it refuses, over what it said.</summary>
	static IrStmt RefusingWith(IrStmt part, int expected, int over, IrUnless? unless = null)
	{
		return part switch
		{
			IrStmt.Call call                              => call with { RefusesWith = expected, Over = over, Unless = unless },
			IrStmt.Scope scope                            => scope with { Body = RefusingWith(scope.Body, expected, over, unless) },
			IrStmt.Block block                            => Leading(block, expected, over, unless),
			_                                             => part,
		};
	}

	/// <summary>
	/// The guard of the one group of a dispatched choice that is a single alternative led by a guard, asked
	/// where the choice is refused, with what the choice wanted without that group (<see cref="UnguardedSite"/>).
	/// </summary>
	IrUnless? Unguarded(IReadOnlyList<Node> nodes, IReadOnlyList<IReadOnlyList<int>> members, IReadOnlyList<IrStmt> alternatives)
	{
		foreach (var group in members)
			if (group.Count == 1 && Asked(Fact<UnguardedSite>(nodes[group[0]]), misses: false) is { } site)
			{
				var guard = LeadingGuard(alternatives[group[0]])
					?? throw new InvalidOperationException("A group the plan says a guard leads begins with no guard.");

				return new IrUnless(guard.Fragment, guard.Arguments, Expect(site));
			}

		return null;
	}

	/// <summary>The guard a part begins with, through the scopes and the positions taken before it; null where it begins otherwise.</summary>
	static IrStmt.Guard? LeadingGuard(IrStmt part)
	{
		return part switch
		{
			IrStmt.Guard guard => guard,
			IrStmt.Scope scope => LeadingGuard(scope.Body),
			IrStmt.Block block => block.Items.FirstOrDefault(static one => one is not IrStmt.Assign) is { } first ? LeadingGuard(first) : null,
			_                  => null,
		};
	}

	/// <summary>The part, with the guard it begins with refusing with another set; as it is where it begins with none.</summary>
	static IrStmt GuardRefusing(IrStmt part, int expected)
	{
		switch (part)
		{
			case IrStmt.Guard guard:
				return guard with { Expected = expected };

			case IrStmt.Scope scope:
				return scope with { Body = GuardRefusing(scope.Body, expected) };

			case IrStmt.Block block:
			{
				var items = block.Items.ToList();
				var first = items.FindIndex(static one => one is not IrStmt.Assign);

				if (first >= 0)
					items[first] = GuardRefusing(items[first], expected);

				return new IrStmt.Block(items);
			}

			default:
				return part;
		}
	}

	IrStmt Captured(Node.Capture capture, FollowSets.Continuation following, HashSet<IrSlot> assigned)
	{
		if (!_members.TryGetValue(capture.Name, out var slot))
			return Unsupported(capture, "a capture that is no member of the rule's value");

		assigned.Add(slot);

		// What another rule built is taken from the call; anything else is the text that was read.
		if (capture.Body is Node.Call { Arguments.Count: 0 } call && _functions.TryGetValue(call.Rule, out var target) && Valued(call.Rule))
		{
			_program.GraphNodes++;

			return new IrStmt.Call(target, slot, slot.Kind == IrSlotKind.List) { Says = Saying(call), Names = Naming(call), GivesBack = GivingBack(call), Strength = StrengthOf(call) };
		}

		var from = NewSlot(capture.Name + "From", IrSlotKind.Position, null);
		var body = Lower(capture.Body, following, assigned);
		var text = new IrExpr.Text(from);

		return new IrStmt.Scope([from], new IrStmt.Block(
		[
			new IrStmt.Assign(from, IrExpr.Position.Instance),
			body,
			slot.Kind == IrSlotKind.List ? new IrStmt.Append(slot, text) : new IrStmt.Assign(slot, text),
		]));
	}

	IrStmt Constructed(Node.Construct construct, FollowSets.Continuation following, HashSet<IrSlot> assigned)
	{
		if (_result is null)
			return Unsupported(construct, "a construction in a rule with no value");

		var body = Lower(construct.Body, following, assigned);

		IrStmt build;

		switch (construct.How)
		{
			case Construction.Expression expression when PassedThrough(expression.Text) is { } name && _members.TryGetValue(name, out var passed):
				build = new IrStmt.Assign(_result, Read(passed));
				break;

			case Construction.Expression expression:
				var fragment = Fragment(expression.Text, expression.At, isGuard: false);

				if (fragment is null && _options.Supplied && expression.At < 0)
					fragment = Synthetic("written: " + expression.Text, expression.Text == "parserSpan" ? [SpanStart, SpanEnd] : []);

				if (fragment is null)
					return Unsupported(construct, "a construction the compiler wrote");

				build = new IrStmt.Construct(fragment, Arguments(fragment), _result);
				break;

			case Construction.Operand operand when _options.Supplied && _graph.Results[_rule].Count != 1:
				var named = operand.Captures.FirstOrDefault(_members.ContainsKey);

				if (named is null)
					return Unsupported(construct, "an operand whose captures are no member");

				build = new IrStmt.Assign(_result, Read(_members[named]));
				break;

			case Construction.Sequence { Taken: { Count: > 0 } taken } when _options.Supplied &&
				(taken.Count > 1 || !_graph.Results[_rule].Any(one => one.Name == taken[0] && one.IsSequence)):
				var sequence = Synthetic("sequence", [.. taken]);

				build = new IrStmt.Construct(sequence, Arguments(sequence), _result);
				break;

			case Construction.Sequence or Construction.Operand:
				var members = _graph.Results[_rule];
				var member  = construct.How is Construction.Sequence
					? members.FirstOrDefault(static one => one.IsSequence)
					: members.Count == 1 ? members[0] : null;

				if (member is null)
					return Unsupported(construct, "a sequence or an operand with no one member to take");

				build = new IrStmt.Assign(_result, Read(_members[member.Name]));
				break;

			case Construction.Join join when _options.Supplied:
				var captures = new List<string>();
				var shape    = Shape(join.Parts, captures);
				var joined   = Synthetic("join " + shape, captures);

				build = new IrStmt.Construct(joined, Arguments(joined), _result);
				break;

			default:
				return Unsupported(construct, "a construction by constructor or initializer");
		}

		assigned.Add(_result);

		return new IrStmt.Block([body, build]);
	}

	/// <summary>The strength a call of a rule with binding powers reads it at: what the operator before it asked, everything where none did; -1 for any other rule.</summary>
	int StrengthOf(Node.Call call)
	{
		return _graph.Climbing.ContainsKey(call.Rule) ? _graph.Powers.TryGetValue(call, out var power) ? power : 0 : -1;
	}

	static IrExpr Read(IrSlot slot)
	{
		return slot.Kind == IrSlotKind.List ? new IrExpr.Items(slot) : new IrExpr.Slot(slot);
	}

	/// <summary>What a fragment is handed: each capture it names, and <c>parserText</c> as the text the rule has read so far.</summary>
	IReadOnlyList<IrExpr> Arguments(IrFragment fragment)
	{
		return [.. fragment.Parameters.Select(name => name switch
		{
			ParserText => new IrExpr.Text(_start ??= NewSlot("start", IrSlotKind.Position, null)),
			SpanStart  => new IrExpr.Slot(_start ??= NewSlot("start", IrSlotKind.Position, null)),
			SpanEnd    => IrExpr.Position.Instance,
			_          => Read(_members[name]),
		})];
	}

	const string SpanStart = "parserSpanStart";
	const string SpanEnd   = "parserSpanEnd";

	int _synthetic;

	/// <summary>A host function for what the compiler wrote, numbered past every fragment of the grammar.</summary>
	IrFragment Synthetic(string text, IReadOnlyList<string> parameters)
	{
		var fragment = new IrFragment(10_000 + _synthetic++, false, text, -1, parameters, _rule.Name);

		_program.Fragments.Add(fragment);

		return fragment;
	}

	/// <summary>A join's parts as the probe's host reads them: fixed text quoted, a capture as its place among the arguments, a turn bracketed.</summary>
	static string Shape(IReadOnlyList<JoinPart> parts, List<string> captures)
	{
		var text = new System.Text.StringBuilder();

		foreach (var part in parts)
		{
			if (part.Text is { } fixedText)
				text.Append('"').Append(fixedText).Append('"');
			else if (part.Capture is { } capture)
			{
				text.Append(part.Seam ? "~" : "").Append(captures.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
				captures.Add(capture);
			}
			else if (part.Turn is { } turn)
				text.Append('[').Append(Shape(turn, captures)).Append(']');

			text.Append(' ');
		}

		return text.ToString().TrimEnd();
	}

	const string ParserText = "parserText";

	[GeneratedRegex(@"^\s*\(?\s*([A-Za-z_][A-Za-z0-9_]*)\s*\)?\s*$")]
	private static partial Regex OneName();

	/// <summary>The capture a construction hands on as it is, where it is nothing but that capture's name.</summary>
	static string? PassedThrough(string text)
	{
		var match = OneName().Match(text);

		return match.Success ? match.Groups[1].Value : null;
	}

	IrFragment? Fragment(string text, int at, bool isGuard)
	{
		if (at < 0 || !_fragmentIds.TryGetValue(at, out var id))
			return null;

		foreach (var known in _program.Fragments)
			if (known.Id == id)
				return known;

		// The captures it names, in the order the rule declares them: what the host function
		// lifted out of it takes.
		var names = _graph.FreeNames.TryGetValue(text, out var free)
			? free
			: [.. Regex.Matches(text, @"[A-Za-z_][A-Za-z0-9_]*").Select(static match => match.Value)];

		var parameters = _graph.Results.TryGetValue(_rule, out var members)
			? members.Where(member => names.Contains(member.Name)).Select(static member => member.Name).ToList()
			: [];

		// A tail of a fold takes the value so far first: it is what the rule's own call on its left built.
		parameters.InsertRange(0, _accumulators.Where(name => names.Contains(name) && !parameters.Contains(name)));

		// And a fragment that reads the text the rule has read takes it last.
		if (names.Contains(ParserText))
			parameters.Add(ParserText);

		// Where the rule began and where it is, for a fragment that names the span it read.
		if (_options.Supplied && names.Contains("parserSpan"))
			parameters.AddRange([SpanStart, SpanEnd]);

		var namesParser = names.Any(static name => name.StartsWith("parser", StringComparison.Ordinal) || name == "context");

		if (namesParser)
			Tally("a fragment that names what the parser supplies");

		var fragment = new IrFragment(id, isGuard, text, at, parameters, _rule.Name) { NamesParser = namesParser };

		_program.Fragments.Add(fragment);

		return fragment;
	}

	/// <summary>
	/// Which functions can leave a decision on the tape, and a replay region round the body of
	/// each that can: a failure after such a decision is answered by running the body again.
	/// </summary>
	void Settle()
	{
		var changed = true;

		while (changed)
		{
			changed = false;

			foreach (var function in _program.Functions)
			{
				if (!function.Decides && Decides(function.Body))
				{
					function.Decides = true;
					changed          = true;
				}
			}
		}

		// Neither reading a part again in place nor opening a repetition whose turn decides already makes
		// a function decide that did not.
		if (!_options.KeepsPartsWhole)
			foreach (var (rule, function) in _functions)
				function.Body = Retrying(function.Body, rule);
		else if (_options.ReopensInstead)
			foreach (var function in _functions.Values)
				function.Body = Reopen(function.Body);

		foreach (var (rule, function) in _functions)
			if (function.Decides)
				function.Body = new IrStmt.Replay(function.Body) { Defers = DefersAt(rule, RetrySite.Rule) };

		_program.Fragments.Sort(static (one, other) => one.Id.CompareTo(other.Id));
	}

	/// <summary>
	/// Every turn and every alternative of an open choice that can leave a decision on the tape, read
	/// again in place over its own decisions before it is given up (<see cref="IrStmt.Repeat.Retries"/>,
	/// <see cref="IrStmt.Choice.Retries"/>), and stopping building as the plan's readers do at that kind
	/// of loop (<see cref="DefersAt"/>); counted (<see cref="IrProgram.Retrying"/>).
	/// </summary>
	/// <remarks>
	/// The generated reader writes such a loop round every turn that writes a way, whatever it decided
	/// about the repetition's own way and below the fewest too, and round every alternative that writes
	/// one of a choice it reads with a way, the last too (<c>RetrySite.Turn</c>, <c>RetrySite.Alternative</c>).
	/// A closed decision of the plan says only that nothing after the node wants it back: the turn's own
	/// shorter readings are still asked for, here as there, and the replay around is not what asks them.
	/// </remarks>
	IrStmt Retrying(IrStmt stmt, RuleSymbol rule)
	{
		switch (stmt)
		{
			case IrStmt.Block block:
				return block with { Items = [.. block.Items.Select(item => Retrying(item, rule))] };

			case IrStmt.Scope scope:
				return scope with { Body = Retrying(scope.Body, rule) };

			case IrStmt.Choice choice:
			{
				var alternatives = choice.Alternatives.Select(alternative => Retrying(alternative, rule)).ToList();

				if (!choice.Resumable || !alternatives.Any(Decides))
					return choice with { Alternatives = alternatives };

				_program.Retrying++;

				return choice with { Alternatives = alternatives, Retries = true, Defers = DefersAt(rule, RetrySite.Alternative) };
			}

			case IrStmt.Repeat repeat:
			{
				var body = Retrying(repeat.Body, rule);

				if (!Decides(body))
					return repeat with { Body = body };

				_program.Retrying++;

				return repeat with { Body = body, Retries = true, Defers = DefersAt(rule, RetrySite.Turn) };
			}

			case IrStmt.Look look:
				return look with { Body = Retrying(look.Body, rule) };

			case IrStmt.Commit commit:
				return commit with { Body = Retrying(commit.Body, rule) };

			case IrStmt.Replay replay:
				return replay with { Body = Retrying(replay.Body, rule) };

			default:
				return stmt;
		}
	}

	/// <summary>
	/// The repetitions the plan left without a way whose turns can fail after a decision made inside
	/// them, opened (<see cref="IrProgram.Reopened"/>): what <see cref="Options.ReopensInstead"/> lowers.
	/// </summary>
	/// <remarks>
	/// <para>
	/// That the plan writes no way for a repetition says only that nothing after it wants a turn back.
	/// The generated reader still reads every turn in a loop of its own: a turn that fails is read again
	/// with each decision made inside it moved before the repetition gives the turn up and stops
	/// (<c>RetrySite.Turn</c>). The tree has that reading of a turn only as part of the repetition's own
	/// way: a turn past the fewest of a repetition that is not resumable is given up as it first failed,
	/// and the shorter reading inside it is never asked for — <c>(B* &amp; Letter &amp; ';')+</c> with
	/// <c>B = Letter &amp; ','?</c> refuses <c>a,b;c;</c>, whose second turn needs <c>B*</c> to give the
	/// <c>c</c> back.
	/// </para>
	/// <para>
	/// So the closed decision is not lowered where it would drop that reading: where a turn past the
	/// fewest can be read at all (the bounds differ) and can fail after a decision it leaves on the
	/// tape (<see cref="FailsAfterDeciding"/>). Opened, the repetition also offers to give its turns
	/// back, which the proof says no failure after it ever takes: what it changes is the cost and not
	/// the answer. A turn below the fewest needs no loop of its own for the answer: its failure is the
	/// repetition's, and the replay around it moves the decision inside.
	/// </para>
	/// </remarks>
	IrStmt Reopen(IrStmt stmt)
	{
		switch (stmt)
		{
			case IrStmt.Block block:
				return block with { Items = [.. block.Items.Select(Reopen)] };

			case IrStmt.Scope scope:
				return scope with { Body = Reopen(scope.Body) };

			case IrStmt.Choice choice:
				return choice with { Alternatives = [.. choice.Alternatives.Select(Reopen)] };

			case IrStmt.Repeat repeat:
			{
				var body    = Reopen(repeat.Body);
				var reopens = !repeat.Resumable && !Bounded(repeat) && FailsAfterDeciding(body);

				if (reopens)
					_program.Reopened++;

				return repeat with { Body = body, Resumable = repeat.Resumable || reopens };
			}

			case IrStmt.Look look:
				return look with { Body = Reopen(look.Body) };

			case IrStmt.Commit commit:
				return commit with { Body = Reopen(commit.Body) };

			case IrStmt.Replay replay:
				return replay with { Body = Reopen(replay.Body) };

			default:
				return stmt;
		}

		// Every turn it may take it must: none is past the fewest.
		static bool Bounded(IrStmt.Repeat repeat)
		{
			return repeat.Min is IrExpr.Number min && repeat.Max is IrExpr.Number max && min.Value == max.Value;
		}
	}

	/// <summary>
	/// Whether a reading of the statement can fail inside it after a decision made inside it that is
	/// still on the tape: a decision followed in a sequence by something that can fail, or a repetition
	/// whose turns below the fewest, two or more, decide and can fail. A call decides where its rule
	/// does, and what fails inside it its own replay takes back; so does what braces or a look hold.
	/// </summary>
	static bool FailsAfterDeciding(IrStmt stmt)
	{
		switch (stmt)
		{
			case IrStmt.Call or IrStmt.Look or IrStmt.Commit:
				return false;

			case IrStmt.Block block:
			{
				var decided = false;

				foreach (var item in block.Items)
				{
					if (decided && Failable(item) || FailsAfterDeciding(item))
						return true;

					decided |= Decides(item);
				}

				return false;
			}

			case IrStmt.Repeat repeat when repeat.Min is not IrExpr.Number { Value: < 2 } && Decides(repeat.Body) && Failable(repeat.Body):
				return true;
		}

		return stmt.Children.Any(FailsAfterDeciding);
	}

	/// <summary>
	/// Whether a statement can fail: all can but what only assigns or builds, a repetition that may
	/// take no turn, and a choice tried in order with an alternative that cannot.
	/// </summary>
	static bool Failable(IrStmt stmt)
	{
		return stmt switch
		{
			IrStmt.Assign or IrStmt.Append or IrStmt.Construct => false,
			IrStmt.Block block => block.Items.Any(Failable),
			IrStmt.Scope or IrStmt.Replay or IrStmt.Commit => Failable(stmt.Children.Single()),
			IrStmt.Choice { Dispatch: not null } => true,
			IrStmt.Choice choice => choice.Alternatives.All(Failable),
			IrStmt.Repeat repeat => repeat.Min is not IrExpr.Number { Value: 0 } && Failable(repeat.Body),
			_ => true,
		};
	}

	/// <summary>Whether a step can leave a decision on the tape. What a look or braces hold never does.</summary>
	internal static bool Decides(IrStmt stmt)
	{
		switch (stmt)
		{
			case IrStmt.Look or IrStmt.Commit:        return false;
			case IrStmt.Choice { Resumable: true }:   return true;
			case IrStmt.Repeat { Resumable: true }:   return true;
			case IrStmt.Call call:                    return call.Target.Decides;
		}

		foreach (var child in stmt.Children)
			if (Decides(child))
				return true;

		return false;
	}
}
