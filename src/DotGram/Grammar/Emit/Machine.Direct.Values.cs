using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

/// <summary>
/// Values in the direct rendering: what a rule records about what it captured, and the
/// walk that builds the values from those records once the parse has accepted.
/// </summary>
/// <remarks>
/// <para>
/// The engine records derivation as arena entries and materializes by walking linked lists
/// of them per completed call. Here a valued rule writes one record at its end, after its
/// children have written theirs: the rule, which of its factories, where it began and
/// ended, and then its members in order — a text capture as its start and end, a captured
/// rule as the index of that rule's record, a collected sequence as a count and then each
/// one. Every record begins with its own length, so building is one walk from the front,
/// each record's children already built by the time it is reached, and the last record
/// written is the root's.
/// </para>
/// <para>
/// Backtracking keeps §7.2's promise the same way the arena does: a construct that runs
/// again, or fails outward, first puts the log back to where it stood when the construct
/// began, so a record of a reading given back is gone before anything could build it.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>How one member of a rule's value stands in the record.</summary>
	enum MemberShape
	{
		/// <summary>Start and end, or -1 and -1 where nothing was captured.</summary>
		Text,

		/// <summary>A count, then the start and end of each piece: the text is their join.</summary>
		Pieces,

		/// <summary>The index of the captured rule's record, or -1.</summary>
		Record,

		/// <summary>A count, then the record of each element.</summary>
		Records,
	}

	sealed record DirectMember(ResultMember Member, int Index, MemberShape Shape, IReadOnlyList<int> Slots)
	{
		/// <summary>The slots as a mask, for the side stack to collect by.</summary>
		public long Mask
		{
			get
			{
				var mask = 0L;

				foreach (var slot in Slots)
					mask |= 1L << slot;

				return mask;
			}
		}
	}

	/// <summary>
	/// The members of a rule's value, each with the shape its record holds it in — the
	/// record of a fold step holding each as the one thing that step captured, which is
	/// how the step's factory takes it (§4.3), and the record of a base holding what the
	/// rule collects, as the base's factory takes it.
	/// </summary>
	/// <summary>Whether any rule collects this one across the turns of a repetition.</summary>
	/// <remarks>
	/// Which is a stack to gather on, of the collected rule's own type. Asked by the
	/// immediate carrier about an extent: it can carry one as a value, having the two
	/// positions in hand, and cannot gather one, there being no stack of spans — nothing
	/// else ever stores a span, so the value tables leave the type out.
	/// </remarks>
	bool Gathered(RuleSymbol rule)
	{
		foreach (var owner in _rules)
			foreach (var member in DirectMembers(owner))
				if (member.Shape == MemberShape.Records && ReferenceEquals(member.Member.Rule, rule))
					return true;

		return false;
	}

	// Capture slots and factories are fixed before rendering starts. Callers only read
	// these lists; keep each shape once for this machine, including its factory index.
	readonly Dictionary<(RuleSymbol Rule, int Factory), List<DirectMember>> _directMembers = [];

	List<DirectMember> DirectMembers(RuleSymbol rule, int factory = -1)
	{
		var key = (rule, factory);

		if (_directMembers.TryGetValue(key, out var known))
			return known;

		var shaped = BuildDirectMembers(rule, factory);

		_directMembers.Add(key, shaped);

		return shaped;
	}

	List<DirectMember> BuildDirectMembers(RuleSymbol rule, int factory)
	{
		var members  = _graph.Results[rule];
		var shaped   = new List<DirectMember>(members.Count);
		var repeated = DirectRepeated(rule);

		// A step's record holds the step's own captures and no other — the members its
		// factory was written against, with the slots of that one alternative — each as
		// the one thing the step captured.
		if (IsStep(rule, factory))
		{
			var step = _factories[rule][factory];

			foreach (var mine in step.Members)
			{
				if (mine.Name == "parserText" || mine.Name == step.Accumulator)
					continue;

				for (var i = 0; i < members.Count; i++)
					if (members[i].Name == mine.Name)
						shaped.Add(new DirectMember(
							mine, i, mine.Rule is null ? Shaped(rule, mine, mine.Slots, repeated) : MemberShape.Record, mine.Slots));
			}

			return shaped;
		}

		// Every other record holds what its factory names, and nothing else. A rule of
		// several alternatives has one member per capture name across all of them, and a
		// record written for one alternative used to carry the lot: `ValueExpressionPrimary`
		// in standard SQL wrote five, four of them absent, on every one of its eight
		// alternatives — and the walk at the end read five back. Which member belongs to
		// which alternative is what the factory's parameters already say.
		if (factory >= 0 && factory < _factories[rule].Count)
		{
			var made = _factories[rule][factory];

			foreach (var wanted in made.Members)
			{
				if (wanted.Name == "parserText" || wanted.Name == made.Accumulator)
					continue;

				// Absent where the rule may leave it unwritten, and where this alternative may: a
				// fold's step writing the name says nothing of the base, which is built first.
				for (var i = 0; i < members.Count; i++)
					if (members[i].Name == wanted.Name)
						shaped.Add(new DirectMember(
							wanted.IsOptional && !members[i].IsOptional ? members[i] with { IsOptional = true } : members[i],
							i, Shaped(rule, members[i], members[i].Slots, repeated), wanted.Slots));
			}

			return shaped;
		}

		for (var i = 0; i < members.Count; i++)
			shaped.Add(new DirectMember(members[i], i, Shaped(rule, members[i], members[i].Slots, repeated), members[i].Slots));

		return shaped;
	}

	/// <summary>How a record holds one member: the text it stands on, or the record it names.</summary>
	/// <remarks>
	/// A rule that only hands back the text it captured (<see cref="HandsBackText"/>) is held as the text its call stood on,
	/// as a capture of that text would be: its value is that text, cut where something reads it. Not where an alternative
	/// hands the value up as it stands (<see cref="DirectForwards"/>): that value is the one the call left behind.
	/// </remarks>
	MemberShape Shaped(RuleSymbol rule, ResultMember member, IReadOnlyList<int> slots, HashSet<int> repeated)
	{
		if (member.Rule is { } called)
		{
			if (member.IsSequence)
				return MemberShape.Records;

			for (var i = 0; i < slots.Count; i++)
				if (repeated.Contains(slots[i]))
					return MemberShape.Record;

			return member.Joins.Count == 0 && member.Element is null && HandsBackText(called) && !Forwarded(rule, member)
				? MemberShape.Text
				: MemberShape.Record;
		}

		for (var i = 0; i < slots.Count; i++)
			if (repeated.Contains(slots[i]))
				return MemberShape.Pieces;

		return MemberShape.Text;
	}

	/// <summary>Whether some alternative of a rule hands this member's value up as it stands.</summary>
	bool Forwarded(RuleSymbol rule, ResultMember member)
	{
		if (!_factories.TryGetValue(rule, out var factories))
			return false;

		for (var factory = 0; factory < factories.Count; factory++)
			if (DirectForwards(rule, factory) &&
				factories[factory].Of is Node.Construct(var body, _) && Alone(body) is Node.Capture(var name, _) && name == member.Name)
			{
				return true;
			}

		return false;
	}

	/// <summary>The capture slots of a rule under its fold's loop: those a step writes, rule-local.</summary>
	HashSet<int> DirectStepSlots(RuleSymbol rule)
	{
		if (_directStepSlots.TryGetValue(rule, out var known))
			return known;

		var found = new HashSet<int>();

		if (_graph.Folds.TryGetValue(rule, out var fold))
			foreach (var node in NodeWalk.Descendants(fold.Loop))
				if (node is Node.Capture && _captureSlots.TryGetValue(node, out var slot))
					found.Add(slot - _captureOffsets[rule]);

		_directStepSlots[rule] = found;

		return found;
	}

	readonly Dictionary<RuleSymbol, HashSet<int>> _directStepSlots = [];

	/// <summary>Whether a factory of a rule is a fold step, whose record leads with the value so far.</summary>
	bool IsStep(RuleSymbol rule, int factory)
	{
		return factory >= 0 && _factories[rule][factory].Accumulator is not null;
	}

	/// <summary>The member a capture slot of a rule belongs to, if any — as the record that will hold it shapes it.</summary>
	DirectMember? MemberOfSlot(RuleSymbol rule, int slot)
	{
		var factory = -1;

		if (DirectStepSlots(rule).Contains(slot))
		{
			var factories = _factories[rule];

			for (var i = 0; i < factories.Count && factory < 0; i++)
				if (factories[i].Accumulator is not null)
					foreach (var mine in factories[i].Members)
						if (mine.Slots.Contains(slot))
							factory = i;
		}

		foreach (var member in DirectMembers(rule, factory))
			if (member.Slots.Contains(slot))
				return member;

		return null;
	}

	/// <summary>The rule a capture of the owner reads, or none where it reads text.</summary>
	/// <remarks>
	/// The results say which member a capture belongs to; they do not say which rule was read
	/// there, and one member may be captured in two places that read two different rules —
	/// <c>t: UnsignedLiteral =&gt; @(t)</c> beside <c>t: GeneralValueSpecification =&gt; @(t)</c>.
	/// A carrier handing values about by value type never has to ask, both of those building
	/// the type the member is declared as; one keeping a shape per rule has to, and the body
	/// is where the answer is.
	/// </remarks>
	internal RuleSymbol? RuleAt(RuleSymbol owner, int slot)
	{
		if (_read.TryGetValue((owner, slot), out var known))
			return known;

		var found = default(RuleSymbol);

		foreach (var node in NodeWalk.Descendants(_graph.Bodies[owner]))
			if (node is Node.Capture(_, var held) &&
				_captureSlots.TryGetValue(node, out var at) &&
				at - _captureOffsets[owner] == slot)
			{
				found = Called(held);

				break;
			}

		return _read[(owner, slot)] = found;

		static RuleSymbol? Called(Node node)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Called(node));

			return node switch
			{
				Node.Call     (var rule, _)                     => rule,
				Node.Construct(var body, _)                     => Called(body),
				Node.Atomic   (var body)                        => Called(body),
				Node.Bind     (_, var body, _)                  => Called(body),
				Node.Sequence (var parts) when parts.Count == 1 => Called(parts[0]),
				_                                               => null,
			};
		}
	}

	readonly Dictionary<(RuleSymbol Owner, int Slot), RuleSymbol?> _read = [];

	/// <summary>Whether a rule keeps a value at all, and so writes a record.</summary>
	bool Valued(RuleSymbol rule)
	{
		return ValueRule(rule) >= 0;
	}

	/// <summary>Whether a rule writes its record where its body ends, having no construction of its own.</summary>
	bool RecordsAtEnd(RuleSymbol rule)
	{
		return Valued(rule) && _factories[rule].Count == 0;
	}

	/// <summary>
	/// Whether a rule can be read by methods with its value kept: everything the direct
	/// rendering knows how to record, and nothing it does not yet.
	/// </summary>
	bool DirectValuedRule(RuleSymbol rule)
	{
		if (!Valued(rule))
			return true;

		if (_graph.Externals.ContainsKey(rule))
			return false;

		var layout = CaptureLayout.Of(
			_graph.Bodies[rule], other => !_graph.OwnText.Contains(other) && _results.QualifiedOf(other) is not null, lifted: _graph.LiftedBody);

		return layout.Slots.Count <= 60;
	}

	/// <summary>
	/// Whether a record can be in the log that the root does not reach, so that the walk
	/// has to find out which ones before building any.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A valued rule that matched writes a record whether or not its caller kept the
	/// value, and §7.2 says a factory runs only for what the answer is made of — so the
	/// walk marks what the root reaches, back to front, before building anything. That is
	/// a pass over every record, an array of flags the width of the log, and a switch per
	/// record to say what it names.
	/// </para>
	/// <para>
	/// None of it is needed where every call to a valued rule is captured: then every
	/// record in the log is one somebody kept, and the root reaches all of them. Which is
	/// nearly every grammar that builds — a value nobody captures is a value written for
	/// nothing, and an author who wrote one meant to capture it.
	/// </para>
	/// <para>
	/// A lookahead is the exception and is refused here: what it read is put back, but its
	/// records are not, so a record inside one may be in the log with nothing naming it.
	/// </para>
	/// </remarks>
	bool DirectStrays(IReadOnlyList<RuleSymbol> rules)
	{
		// Over characters a rule's answer can be taken back after it has answered — the
		// publication's own reader runs again from the start when the whole input was not
		// read — and the record it wrote stays in the log. Over kinds nothing is taken
		// back (docs/syntax.md §4), so what is in the log is what was read.
		if (!OverKinds)
			return true;

		foreach (var rule in rules)
			if (_graph.Bodies.TryGetValue(rule, out var body) && Strays(body, false))
				return true;

		return false;

		bool Strays(Node node, bool kept)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Strays(node, kept));

			switch (node)
			{
				case Node.Call(var called, _):
					return Valued(called) && !kept;

				case Node.Capture(_, var held):
					return Strays(
						held,
						held is Node.Call(var one, _) && Valued(one) ||
						held is Node.Repeat(Node.Call(var many, _), _, _) && Valued(many));

				case Node.Lookahead(_, var inside):
					return NodeWalk.Descendants(inside)
						.Any(one => one is Node.Call(var seen, _) && Valued(seen));

				case Node.Construct(var built, _):       return Strays(built, kept);
				case Node.Sequence (var parts):          return parts.Any(part => Strays(part,      false));
				case Node.Choice   (var alternatives):   return alternatives.Any(one => Strays(one, kept));
				case Node.Repeat   (var repeated, _, _): return Strays(repeated, kept);
				case Node.Atomic   (var body):           return Strays(body,     kept);
				case Node.Marked   (var body, _):        return Strays(body,     kept);
				default:                                 return false;
			}
		}
	}

	/// <summary>
	/// Every record a machine can write, numbered: one arm per rule and alternative that
	/// writes one. The record carries this number and the walk switches on it once.
	/// </summary>
	/// <remarks>
	/// Numbered before a line is written, because the readers name an arm as they are
	/// rendered and the walk names the same arms afterwards. Allocated on demand from
	/// two places, the two would agree only by luck.
	/// </remarks>
	void DirectArms(IReadOnlyList<RuleSymbol> rules)
	{
		_directArms.Clear();
		_directArmed.Clear();

		foreach (var rule in rules)
		{
			if (!DirectRecords(rule))
				continue;

			var factories = _factories[rule];

			if (factories.Count == 0)
			{
				Armed(rule, -1);

				continue;
			}

			for (var i = 0; i < factories.Count; i++)
				if (!DirectForwards(rule, i))
					Armed(rule, i);
		}

		// A recovered element is a record of its own (RecoveryRead), numbered after every
		// rule's so that no rule's number moves.
		_recoveryArms.Clear();

		foreach (var read in _recoveryReads.Values)
			if (rules.Contains(read.Plan.Rule))
				_recoveryArms[read.Plan.Id] = _directArms.Count + _recoveryArms.Count;

		void Armed(RuleSymbol rule, int factory)
		{
			_directArms[(rule, factory)] = _directArms.Count;
			_directArmed.Add((rule, factory));
		}
	}

	/// <summary>The arm a recovered element's record is written under, by the plan's number.</summary>
	readonly Dictionary<int, int> _recoveryArms = [];

	/// <summary>Which arm a recovered element of this plan writes its record under.</summary>
	int RecoveryArm(RecoveryPlan plan)
	{
		return _recoveryArms[plan.Id];
	}

	readonly Dictionary<(RuleSymbol Rule, int Factory), int> _directArms = [];
	readonly List<(RuleSymbol Rule, int Factory)>            _directArmed = [];

	/// <summary>The rules a direct rendering is being written for, for the record's shape.</summary>
	internal IReadOnlyList<RuleSymbol> _directRules = [];

	/// <summary>Which arm a rule's alternative writes its record under.</summary>
	public int DirectArm(RuleSymbol rule, int factory)
	{
		return _directArms[(rule, factory)];
	}

	/// <summary>
	/// Whether a rule writes a record at all: one whose every alternative hands its
	/// operand up writes none, and the walk needs no arm for it.
	/// </summary>
	bool DirectRecords(RuleSymbol rule)
	{
		if (!Valued(rule))
			return false;

		var factories = _factories[rule];

		if (factories.Count == 0)
			return true;

		for (var i = 0; i < factories.Count; i++)
			if (!DirectForwards(rule, i))
				return true;

		return false;
	}

	/// <summary>
	/// Whether any arm of the walk reads the positions a record stands on: a factory that
	/// asks for the text or the span, or a terminal the lexer measured and a machine of
	/// its own rereads. Where none does, the two loads are not made.
	/// </summary>
	/// <remarks>
	/// Asked again by every method the reader writes, and always of the same rules, so the
	/// last answer is kept with the list it was given for.
	/// </remarks>
	public bool DirectPositions(IReadOnlyList<RuleSymbol> rules)
	{
		if (!ReferenceEquals(_positionsAskedOf, rules))
		{
			_positionsAnswer  = Positions(rules);
			_positionsAskedOf = rules;
		}

		return _positionsAnswer;
	}

	IReadOnlyList<RuleSymbol>? _positionsAskedOf;
	bool                       _positionsAnswer;

	/// <summary>
	/// Whether the records carry where they stand only so that a located reading can say so: where
	/// locations are decided per call, the reading that does not ask then writes and reads the
	/// shorter record a plain parser does, the choice made by the machine's type argument
	/// (<see cref="LocatingTest"/>), which the runtime answers while it compiles each reading.
	/// </summary>
	public bool PositionsPerCall(IReadOnlyList<RuleSymbol> rules)
	{
		return UsesLocating && _recoveryPlans.Count == 0 && DirectPositions(rules) && !Positions(rules, located: false);
	}

	/// <summary>The test a per-call located machine asks whether its reading locates.</summary>
	internal static string LocatingTest => $"typeof(TLocating) == typeof({CSharpEmitter.LocatingOn})";

	/// <summary>Reads a record's start or end, where the record carries one in this reading.</summary>
	string PositionRead(IReadOnlyList<RuleSymbol> rules, string at)
	{
		return PositionsPerCall(rules) ? $"{LocatingTest} ? log[{at}] : 0" : $"log[{at}]";
	}

	/// <summary>How long a record's head is, in this reading.</summary>
	string HeadLength(IReadOnlyList<RuleSymbol> rules, bool placed)
	{
		if (!placed)
			return "2";

		return PositionsPerCall(rules) ? $"({LocatingTest} ? 4 : 2)" : "4";
	}

	bool Positions(IReadOnlyList<RuleSymbol> rules, bool located = true)
	{
		foreach (var rule in rules)
		{
			if (!Valued(rule))
				continue;

			// An extent's value is the span its record stands on; nothing else is read
			// from it, and nothing else would be there to read.
			if (IsExtent(rule))
				return true;

			if (_settings.Reread is not null && _settings.Reread.Contains(rule))
				return true;

			foreach (var factory in _factories[rule])
				if (CSharpEmitter.WantsText(_graph, factory) ||
					(located ? CSharpEmitter.WantsSpan(_graph, factory) : CSharpEmitter.TakesSpan(_graph, factory)))
				{
					return true;
				}
		}

		return false;
	}

	/// <summary>
	/// Whether an alternative's value is exactly the value of the one rule it called, so
	/// that it needs no record of its own.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A ladder is written as a rule per level, and every level but the top hands its
	/// operand up unchanged: <c>SearchCondition = … | t: BooleanTerm =&gt; @(t)</c>. Written
	/// out, that was a record saying which rule and which alternative, a slot holding the
	/// record below, and a walk that read the slot back and called a factory whose whole
	/// body is <c>t</c>. Standard SQL has fourteen alternatives of that shape, and reading
	/// <c>a = 1</c> went through nine of them.
	/// </para>
	/// <para>
	/// Nothing is written now, and the rule's value is the record its callee left — which
	/// is what <c>ways.Last</c> already holds, and what a caller capturing this rule
	/// already reads. The types have to be the same for that to be true, so they are
	/// checked rather than assumed.
	/// </para>
	/// </remarks>
	/// <summary>
	/// The same, asked where the answer decides what the reader writes rather than what the
	/// walk reads: a carrier that hands a value between rules by rule and not by type has
	/// the caller looking somewhere the callee never wrote, and the alternative has to
	/// write after all. Asked here and not inside, because the carrier is chosen from what
	/// the machine turned out to hold and the analysis runs before it does.
	/// </summary>
	bool ForwardsInPlace(RuleSymbol? rule, int factory)
	{
		return Carrier.ForwardsInPlace && DirectForwards(rule, factory);
	}

	bool DirectForwards(RuleSymbol? rule, int factory)
	{
		if (rule is null || factory < 0 || IsExtent(rule) || _settings.Reread is not null && _settings.Reread.Contains(rule))
			return false;

		var factories = _factories[rule];

		if (factory >= factories.Count)
			return false;

		var made = factories[factory];

		// A fold's step leads with the value so far, and an ambient argument is something
		// the record's own positions answer. Neither is the callee's value.
		//
		// Where locations are decided per call, a located alternative that hands back its
		// callee's value is forwarded as an unlocated grammar's is: the reading that does not
		// ask walks what a plain parser walks, and the one that asks leaves the value the range
		// of the rule that made it rather than widening it to the alternative's.
		if (made.Accumulator is not null ||
			CSharpEmitter.WantsText(_graph, made) ||
			CSharpEmitter.TakesSpan(_graph, made) ||
			CSharpEmitter.Asks(_graph, made, "parserInput") ||
			_graph.Context is not null && CSharpEmitter.Asks(_graph, made, "context") ||
			_graph.State   is not null && CSharpEmitter.Asks(_graph, made, "parserState"))
		{
			return false;
		}

		if (made.Of is not Node.Construct(var body, Construction.Expression(var text, _)))
			return false;

		if (Alone(body) is not Node.Capture(var name, Node.Call(var called, { Count: 0 })))
			return false;

		return Valued(called) &&
			_results.QualifiedOf(called) == _results.QualifiedOf(rule) &&
			Bare(text) == (Keywords.Contains(name) ? "@" + name : name);
	}

	/// <summary>
	/// Whether a rule's one alternative is a capture of text and nothing else, and its construction hands that text back
	/// unchanged (<c>Name : @string = text: NameText =&gt; @(text)</c>): its value is the text its call stood on.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A capture of such a rule is held as the positions of the call and cut where it is read, once, rather than built at
	/// every reading of the call: a reading given back and read again, as a name giving characters back to find what follows
	/// it is, built the name at every length it gave back to, and a long name cost the square of its length.
	/// </para>
	/// <para>
	/// The construction is the identity, so the value is the same and no code of the author's is skipped that does anything.
	/// Only where the cut is plainly the same text: over characters, the capture the whole of the body, the value a string
	/// held as one. A reader that builds as it reads must be able to read the rule unbuilt, so that the call builds nothing.
	/// </para>
	/// </remarks>
	bool HandsBackText(RuleSymbol rule)
	{
		if (_handsBackText.TryGetValue(rule, out var known))
			return known;

		known = IsHandingBackText(rule);
		_handsBackText.Add(rule, known);

		return known;
	}

	readonly Dictionary<RuleSymbol, bool> _handsBackText = [];

	/// <summary>
	/// Whether a call is the one a capture held as the text the call stood on is reading (<see cref="HandsBackText"/>): what
	/// the call builds is read by nothing.
	/// </summary>
	/// <remarks>
	/// Asked while the reader writes that capture, which says so: a call of a template's argument is one node wherever the
	/// template reads it, captured as text in one place and collected as a value in another.
	/// </remarks>
	bool HeldAsText(Node.Call call)
	{
		return ReferenceEquals(_readAsText, call);
	}

	/// <summary>The call the capture being written holds as text, or null.</summary>
	Node.Call? _readAsText;

	bool IsHandingBackText(RuleSymbol rule)
	{
		if (OverKinds || _settings.BufferedBytes || _settings.SpanCaptures || _settings.Reread is not null && _settings.Reread.Contains(rule))
			return false;

		if (_settings.Carrier == CarrierKind.Immediate && !Demands.ReadUnbuilt(rule))
			return false;

		if (!_factories.TryGetValue(rule, out var factories) || factories.Count != 1 || IsExtent(rule) ||
			_graph.Folds.ContainsKey(rule) || _graph.Climbing.ContainsKey(rule) || _graph.Located.Contains(rule))
			return false;

		if (!_graph.Types.TryGetValue(rule, out var type) || type != _graph.Language.Spelling(KnownType.Text) ||
			_graph.AbsentTypes.Contains(type))
			return false;

		var made = factories[0];

		if (made.Accumulator is not null ||
			made.Of is not Node.Construct(Node.Capture(var name, _), Construction.Expression(var text, _)) ||
			CSharpEmitter.WantsText(_graph, made) ||
			CSharpEmitter.TakesSpan(_graph, made) ||
			CSharpEmitter.Asks(_graph, made, "parserInput") ||
			_graph.Context is not null && CSharpEmitter.Asks(_graph, made, "context") ||
			_graph.State   is not null && CSharpEmitter.Asks(_graph, made, "parserState"))
		{
			return false;
		}

		var members = _graph.Results[rule];

		return members.Count == 1 &&
			members[0] is { Rule: null, IsSequence: false, IsOptional: false, Seam: false, Trails: false, Element: null } &&
			members[0].Name == name && members[0].Joins.Count == 0 &&
			Bare(text) == (Keywords.Contains(name) ? "@" + name : name);
	}

	/// <summary>
	/// An expression with the parentheses around the whole of it taken off, which is how
	/// <c>=&gt; @(v)</c> reaches here from some places and not others.
	/// </summary>
	static string Bare(string text)
	{
		text = text.Trim();

		while (text.Length > 2 && text[0] == '(' && text[^1] == ')')
		{
			var depth = 0;

			for (var i = 0; i < text.Length - 1; i++)
			{
				depth += text[i] == '(' ? 1 : text[i] == ')' ? -1 : 0;

				if (depth == 0)
					return text;
			}

			text = text.Substring(1, text.Length - 2).Trim();
		}

		return text;
	}

	/// <summary>
	/// The one operand an alternative is made of, where the seam woven around it is all
	/// that stands beside it (§4.5) — or the node itself where it is not a sequence.
	/// </summary>
	Node? Alone(Node body)
	{
		if (body is not Node.Sequence(var parts))
			return body;

		Node? only = null;

		foreach (var part in parts)
		{
			if (part is Node.Empty or Node.Glue or Node.Behind ||
				part is Node.Call(var seam, { Count: 0 }) && ReferenceEquals(seam, _seam))
			{
				continue;
			}

			if (only is not null)
				return null;

			only = part;
		}

		return only;
	}

	/// <summary>C#'s reserved words, for the parameter a capture's name becomes.</summary>
	static readonly HashSet<string> Keywords = ["base", "string", "object", "int", "value", "default", "params"];

	ValueStorageKind _valueStorage;
	bool _adaptiveStore;

	/// <summary>
	/// Whether the store these machines share holds a mark per type, which is what a machine
	/// that indexes by record has to raise as it writes.
	/// </summary>
	/// <remarks>
	/// Planned with the storage, before a carrier is chosen, because the materializers are
	/// rendered before then and they are what raises the marks. The carrier's own
	/// <c>DenseStore</c> says the same thing later, to the store it writes.
	/// </remarks>
	bool _denseStore;

	/// <summary>Whether this machine's walk follows references down from its root over an index of the log.</summary>
	/// <remarks>Set where the walk is rendered, and read by the store, which is rendered after it.</remarks>
	bool _indexedWalk;

	/// <summary>Many types justify dense indexing when no guard can materialize and rewind records.</summary>
	/// <remarks>Starts becomes the record-to-value map after the reachability pass has finished.</remarks>
	bool DenseDirectValues => _valueStorage == ValueStorageKind.Auto &&
		Carrier is TapeCarrier && !_directBuilds && _valueTypes.Count >= 8;

	internal static void ShareDirectStores(IEnumerable<Machine> machines)
	{
		var readers = machines.Where(machine => machine.Carrier is TapeCarrier).ToArray();
		var dense   = readers.Any(machine => machine.DenseDirectValues);
		var indexed = readers.Any(machine => machine._indexedWalk);

		foreach (var reader in readers)
		{
			((TapeCarrier)reader.Carrier).DenseStore   = dense;
			((TapeCarrier)reader.Carrier).IndexedStore = indexed;
		}
	}

	internal static void ShareAdaptiveStores(IEnumerable<Machine> machines, ValueStorageKind storage)
	{
		// Plan storage without resolving carriers. A fallback tape reads these flags, so a
		// machine asked for the immediate carrier that the carrier would refuse is planned as
		// the tape it will become; one it would carry has no store of this kind and stays out
		// of the plan.
		var all      = machines.ToArray();
		var readers  = all.Where(static machine => machine._settings.Carrier == CarrierKind.Deferred ||
			machine._settings.Carrier == CarrierKind.Immediate && machine.WouldRefuse(CarrierKind.Immediate) is not null).ToArray();
		var dense    = readers.Any(machine => !machine._directBuilds && machine._valueTypes.Count >= 8);
		var adaptive = !dense && readers.Any(machine => machine._directBuilds && machine._valueTypes.Count >= 32);

		foreach (var machine in all)
		{
			machine._valueStorage  = storage;
			machine._adaptiveStore = storage == ValueStorageKind.Adaptive || storage == ValueStorageKind.Auto && adaptive && readers.Contains(machine);
			machine._denseStore    = storage == ValueStorageKind.Auto && dense && readers.Contains(machine);
		}
	}

	/// <summary>Where a direct walk writes a rule's value: into the table's held slot.</summary>
	string DirectInto(string type, string index)
	{
		return DenseDirectValues
			? $"values.V{Table(type)}[valueSlot].Value"
			: Carrier is TapeCarrier { AdaptiveStore: true }
				? $"((uint){index} < (uint)values{Table(type)}.Length ? ref values{Table(type)}[{index}] : ref values.V{Table(type)}[{index}]).Value"
				: ValueInto(type, index) + (TableFor(type) >= 0 ? ".Value" : "");
	}

	/// <summary>
	/// What a record-indexed write leaves behind in a store whose tables carry a mark: the
	/// mark <c>Return</c> clears to, raised where the value is actually stored.
	/// </summary>
	/// <remarks>
	/// A dense machine's <c>Add</c> raises its own mark, and a store with neither dense nor
	/// adaptive tables has no marks to raise — it is cleared to the records it used. The
	/// mixed store and the adaptive one are what need this: were the marks raised for every
	/// type at once, as room is made, they would say that every table holds a value at every
	/// record, and the store would be cleared in full however little of it was written. Where
	/// the store keeps a list of the tables written (<c>CSharpEmitter.ListedTables</c>), the
	/// first raise of a parse also puts the table on it, which is all <c>Return</c> reads.
	/// </remarks>
	string DirectMark(string type, string index)
	{
		if (TableFor(type) < 0)
			return "";

		string mark;

		if (!DenseDirectValues && _denseStore)
			mark = $"values.N{Table(type)}";
		else if (_adaptiveStore)
			mark = $"values.V{Table(type)}.High";
		else
			return "";

		return _valueTypes.Count >= CSharpEmitter.ListedTables
			? $"values.Wrote({Table(type)}, ref {mark}, {index});"
			: $"if ({index} >= {mark}) {mark} = {index} + 1;";
	}

	/// <summary>
	/// What a record-indexed write into a store that also holds dense tables does first: grows
	/// the one table it writes, where the table is too short for the record.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The same store as <see cref="DirectMark"/>'s. Room used to make every table as long as the
	/// log before a walk, and in SQL:2023 that is three hundred tables for the few a guard asks
	/// about: a thousand predicates grew 164 MB of them, and the thread let so large a store go,
	/// so that every long parse after it grew them all again. A table grown where it is written
	/// is as long as the log only where its type is written that far on, and a type nothing
	/// writes stays as it was rented.
	/// </para>
	/// <para>
	/// Grown here and not where values are read: a value is read by the record that wrote it,
	/// after it was written, so the table already reaches it. Dense indexing would have bounded
	/// the tables too, but it costs every value a map read and every write a call, and a short
	/// parse is mostly that: it made them a fifth to two fifths slower.
	/// </para>
	/// </remarks>
	string DirectGrow(string type, string index)
	{
		return !DenseDirectValues && _denseStore && TableFor(type) >= 0 && Carrier is not TapeCarrier { AdaptiveStore: true }
			? $"if ((uint){index} >= (uint)values{Table(type)}.Length) values{Table(type)} = values.Grow{Table(type)}({index});"
			: "";
	}

	/// <summary>The materializer for one direct machine: a walk over the log, a switch per rule.</summary>
	/// <remarks>
	/// Written twice where once will not do. The walk around the arms is half of what the
	/// method costs, and the arms alone were what the division measured — so a materializer
	/// could sit above the JIT's limit with every part of it under the divider's budget, and
	/// nothing divided it. It is measured whole here: rendered undivided, counted, and
	/// rendered again in parts only where the count says it must be.
	/// </remarks>
	string RenderDirectMaterializer(IReadOnlyList<RuleSymbol> rules)
	{
		var armed = new List<(RuleSymbol Rule, int Factory)>(_directArmed);
		var costs = new List<int>(armed.Count);
		var whole = 0;

		foreach (var (rule, factory) in armed)
		{
			var rendered = new Writer(0);

			MaterializeDirectArm(rendered, rule, factory);

			var cost = Branches(rendered.ToString());

			costs.Add(cost);

			whole += cost;
		}

		var once = RenderDirectWalk(rules, [armed]);

		return Branches(once) <= Limit || armed.Count < 2
			? once
			: RenderDirectWalk(rules, DirectParts(armed, costs, whole));
	}

	/// <summary>The walk itself, with its arms in one group or in several.</summary>
	string RenderDirectWalk(
		IReadOnlyList<RuleSymbol> rules, List<List<(RuleSymbol Rule, int Factory)>> parts)
	{
		var file = new Writer(0);
		// What is written after the walk, beside it in the class: its arms and parts.
		var after = new Writer(0);

		file.Line("/// <summary>Builds the values a direct parse recorded, front to back (Machine.Direct.Values.cs).</summary>");


		// The root is the record whose value is wanted — the last one written, at the end;
		// a captured rule's, for a guard. `from` is where the walk may begin: a guard's
		// captures were recorded since its rule began, and nothing before that reaches them.
		using (file.Block(Signature(DirectMaterializer)))
		{
			// A guard builds while the text is read, so the walk at the end must know what
			// it already built; where no guard builds, nothing is ever built twice and the
			// flags and the clearing of them are work for a question with one answer.
			var twice    = _directBuilds;
			var strays   = DirectStrays(rules);
			var placed   = DirectPositions(rules);
			// Wherever a guard builds, a guard's walk follows references from its root, whatever the
			// size of the grammar, whether or not records can stray, and whether marks stand or a
			// recovery reads. A guard walks from its rule's mark, and the log is written children first,
			// so for a guard at every level of a nest "since the mark" is the whole nest below: a walk
			// that lists or steps over the log from there costs the nest at every level, and the nest the
			// square of its depth — over characters and over kinds alike, small grammars and padded ones
			// (a watermark of everything built below stops at the first record nobody asked for, a
			// sibling read at every level). This one reads a record twice at most over a whole parse
			// (DirectReach).
			//
			// The walk at the end of a parse is the straight one, a method of its own (below), and so is
			// the only walk where no guard builds. A record the walk reaches is handed the marks standing
			// over it from the journal of marks (MarkStanding), not from the records stepped over before
			// it; a recovered element references nothing, so its arm needs no case in the switch that
			// says what a record references.
			var selected = twice;

			// Rendered whole first and in parts only where that is too large, so the last rendering
			// is the one kept, and what it says is what the store is written for.
			_indexedWalk = selected;

			// Whether the arms are methods of their own (CallDirectArm): wherever the walk is
			// divided, and where it holds enough of them that their locals are a frame worth zeroing.
			var alone   = parts.Count > 1 || parts[0].Count >= AloneArms;
			// Such an arm is a static method of the class and not a local function of the walk
			// (DirectArmMethod), so it is handed whatever of the walk it names, rendered first
			// to learn what that is.
			var shared  = DirectShared(strays, twice, placed);
			var methods = new Dictionary<int, (Writer Body, List<(string Type, string Name)> Takes)>();

			if (alone)
				foreach (var part in parts)
					foreach (var (rule, factory) in part)
						if (!IsExtent(rule))
							methods[DirectArm(rule, factory)] = DirectArmBody(rule, factory, shared);

			// The other switch over the same arms, divided into the same groups (below), each
			// handed the log and the flags only where one of its arms reads them. Undivided, it is
			// written in the walk itself: in the loop that marks, or in the one that follows references.
			var reaches = new List<(Writer Body, List<(string Type, string Name)> Takes)>();

			if (parts.Count > 1 && (strays || selected))
				foreach (var part in parts)
				{
					var body = new Writer(1);

					using (body.Block("switch (kind)"))
					{
						foreach (var (rule, factory) in part)
							MarkDirectArm(body, rule, factory, selected ? $"{Tag.Named("MaterializeDirectReach")}" : null);

						body.Line("default: return false;");
					}

					body.Line();
					body.Line("return true;");

					// A walk that follows references hands each record reached to `_Reach`, which
					// takes it where it is not built yet (DirectReach); the other raises its flag.
					var marks = body.ToString();
					var takes = selected
						? new List<(string Type, string Name)> { ("int[]", "log"), ("bool[]", "built"), ("int[]", "pending"), ("ref int", "count"), ("int", "kind"), ("int", "read") }
						: new List<(string Type, string Name)> { ("int[]", "log"), ("bool[]", "live"), ("int", "kind"), ("int", "read") };

					reaches.Add((body, takes.Where(one => one.Name == "kind" || Names(marks, one.Name)).ToList()));
				}

			// A part is handed what any of its arms is, to hand on.
			var handed = parts
				.Select(part => shared
					.Where(one => part.Any(arm =>
						methods.TryGetValue(DirectArm(arm.Rule, arm.Factory), out var method) && method.Takes.Contains(one)))
					.ToList())
				.ToList();

			// Which arm builds the record at `at`, into `slot`.
			void Dispatch(Writer file)
			{
				using (file.Block("switch (log[at + 1])"))
				{
					// Recovered elements first and in the walk itself: their arms are few and
					// short, and a divided walk's parts are the rules'.
					foreach (var read in _recoveryReads.Values)
						if (_recoveryArms.ContainsKey(read.Plan.Id))
							MaterializeRecoveryArm(file, read.Plan);

					if (parts.Count == 1)
					{
						foreach (var (rule, factory) in parts[0])
							if (alone)
								CallDirectArm(file, rule, factory, methods);
							else
								MaterializeDirectArm(file, rule, factory);
					}
					else
					{
						for (var part = 0; part < parts.Count; part++)
						{
							foreach (var (rule, factory) in parts[part])
								file.Line($"case {DirectArm(rule, factory)}:");

							using (file.Indent())
							{
								file.Line($"{Tag.Named("MaterializeDirectPart", part)}(log[at + 1]{Handed(handed[part])});");
								file.Line("break;");
							}
						}
					}
				}
			}

			// The walk, into a method of its own: the one a guard calls, and where the walk at the end of a
			// parse is a method of its own (WholeMaterializer), that one too.
			void Walk(Writer file, bool selected)
			{
				// The caller's mark in the two numbers the walk counts in: where in the log, and which record.
				file.Line("var from  = since.LogCount;");
				file.Line("var first = since.Records;");
				file.Line();

				// THE INDEX STANDS FOR NOTHING THAT WAS PUT BACK. Where each record begins is kept from one
				// walk to the next, and a give-back that discarded records lowers `ways.Built` to the first
				// it discarded (UnwindRecords) — so before anything here raises `Built` again, the index is
				// cut to it. The record at the cut is still where it was: everything below it is untouched,
				// and it begins where the one before it ends.
				if (selected)
				{
					file.Line("if (values.Indexed > ways.Built)");

					using (file.Block(""))
					{
						file.Line("values.Indexed   = ways.Built;");
						file.Line("values.IndexedAt = values.Starts[ways.Built];");
					}

					file.Line();
				}

				// Only what this walk reads is cleared: a guard walks from its own rule's mark, and
				// clearing from the start of the log each time was a pass over every record before it.
				// A walk that follows references reads no flags of liveness, and clears none.
				file.Line($"values.Room(ways.Records{(strays && !selected ? "" : ", live: false")}{(DenseDirectValues ? ", dense: true" : "")}, from: first);");
				file.Line("#if DOTGRAM_CHECKS");
				file.Line("Ways_DotGram.CheckRecords = ways.Records;");
				file.Line("#endif");
				file.Line();
				file.Line("var log   = ways.Log;");

				// Where a recovered element is, counted on from the one before (Located_DotGram): the
				// walk visits them in the order they were read.
				if (!BufferedInput && _recoveryReads.Values.Any(read =>
					_recoveryArms.ContainsKey(read.Plan.Id) && (read.Plan.Recovery.Locates || read.Plan.Recovery.Words)))
					file.Line("var located = default(Located_DotGram);");

				if (strays && !selected)
					file.Line("var live  = values.Live;");

				if (twice)
				{
					file.Line("var built = values.Built;");
					file.Line();
					// A record above the watermark was written since anything was built: whatever
					// its flag says is about a record that was put back with the log.
					file.Line("global::System.Array.Clear(built, ways.Built, ways.Records - ways.Built);");
				}

				file.Line();

				// What the root reaches, and nothing else: a valued rule that matched without being
				// captured is in the log, and its factory must not run (docs/syntax.md §7.2).
				if (selected)
					DirectReach(file, rules, parts[0], reaches.Select(static part => part.Takes).ToList());
				else if (strays)
				{
					file.Line("var starts = values.Starts;");
					file.Line("var listed = 0;");
					file.Line();
					file.Line("for (var at = from; at < ways.LogCount; at += log[at])");
					file.Then("starts[listed++] = at;");
					// Two counters a materializer, never one a rule: what a count gate reads, and nothing a
					// consumer compiles (D144). Here rather than on `Ways_DotGram` because the reader's own numbers
					// were flat while this walk was quadratic.
					file.Line("#if DOTGRAM_COUNTS");
					file.Line("Ways_DotGram.CountListed += listed;");
					file.Line("Ways_DotGram.CountWalks++;");
					file.Line("#endif");
					file.Line();
					// One root, or every record gathered for the slots asked since `roots`: a guard handed a
					// list builds all of it in one walk (TapeCarrier.Gathered), not one walk an element.
					file.Line("if (roots < 0)");
					file.Then("live[root] = true;");
					file.Line("else");

					using (file.Block(""))
					{
						file.Line("for (var at = roots; at < ways.RefsCount; at += 3)");
						file.Then("if ((rootSlots & (1L << ways.Refs[at])) != 0) live[ways.Refs[at + 1]] = true;");
					}

					file.Line();

					using (file.Block("for (var back = listed - 1; back >= 0; back--)"))
					{
						file.Line("var at   = starts[back];");
						file.Line("var slot = first + back;");
						file.Line();
						// A built value already owns the values its factory consumed. Reaching
						// its children again cannot build anything the requested root still needs.
						// The rollback watermark has invalidated reused records above before here.
						file.Line("if (!live[slot]) continue;");
						file.Line();
						file.Line($"var read = at + {HeadLength(rules, DirectPositions(rules))};");
						file.Line();

						if (parts.Count == 1)
						{
							using (file.Block("switch (log[at + 1])"))
								foreach (var (rule, factory) in _directArmed)
									MarkDirectArm(file, rule, factory);
						}
						else
						{
							// Divided the same way and into the same groups, so that a reader
							// looking for what a rule does finds both halves of it in the parts
							// named after the same number.
							file.Line("var kind = log[at + 1];");
							file.Line();

							for (var part = 0; part < parts.Count; part++)
							{
								var call = $"{Tag.Named("MaterializeDirectReaches", part)}(" +
									string.Join(", ", reaches[part].Takes.Select(Argument)) + ")";

								file.Line(part < parts.Count - 1 ? $"if (!{call})" : $"	{call};");
							}
						}
					}
				}

				// Where the arms are methods of their own each takes its own tables, and the walk
				// keeps them only for what it builds itself: a recovered element's arm.
				if (!DenseDirectValues && (!alone || _recoveryReads.Count > 0))
				{
					// Apart from the block that puts what was reached in order.
					if (selected)
						file.Line();

					foreach (var type in MaterializationTypes)
						file.Line($"var values{Table(type)} = values.V{Table(type)}{(Carrier is TapeCarrier { AdaptiveStore: true } ? ".First" : "")};");
				}

				file.Line();

				// The marks a record's factory is handed, where the walk follows references: which records
				// ask for them, every record where a recovery reads, its factories being arms of their own.
				List<int>? marksAt = null;

				if (UsesMarks && selected)
				{
					marksAt = _recoveryReads.Count > 0
						? []
						: parts
							.SelectMany(static part => part)
							.Where(one => !_factories.TryGetValue(one.Rule, out var made) || one.Factory < 0 || one.Factory >= made.Count ||
								CSharpEmitter.Asks(_graph, made[one.Factory], "parserState") || CSharpEmitter.Asks(_graph, made[one.Factory], "parserMarks"))
							.Select(one => DirectArm(one.Rule, one.Factory))
							.Distinct()
							.OrderBy(static arm => arm)
							.ToList();

					file.Line("var marked   = 0;");
					file.Line("var markedAt = -2;");
					file.Line();
				}

				if (UsesMarks && !selected)
				{
					// This walk pushes and pops the store's stack of marks as it passes their records, so what
					// a walk that follows references kept there stands no more.
					if (twice)
					{
						file.Line("ways.MarkKept = 0;");
						file.Line();
					}

					// The marks standing over the walk's start: those opened before it and not
					// yet closed. Nothing else before the start is read — and that only where a
					// record the walk may build hands its factory the marks. A guard builds a few
					// records at the end of a long log, once per reading of it: walking the whole
					// log in front of it every time was the tape's time growing with the square of
					// the input (an expression of a thousand terms, 1.46 from a hundred).
					var asking = parts
						.SelectMany(static part => part)
						.Where(one => !_factories.TryGetValue(one.Rule, out var made) || one.Factory < 0 || one.Factory >= made.Count ||
							CSharpEmitter.Asks(_graph, made[one.Factory], "parserState") || CSharpEmitter.Asks(_graph, made[one.Factory], "parserMarks"))
						.Select(one => DirectArm(one.Rule, one.Factory))
						.Distinct()
						.OrderBy(static arm => arm)
						.ToList();

					file.Line("var marked = 0;");
					file.Line();

					// Where the grammar recovers, its failure factories are arms of their own this does
					// not look into, and the walk from the start stays on every call: a known limit. No
					// grammar shipped or among the examples has recovery, a guard and a state together.
					if (asking.Count > 0 || _recoveryReads.Count > 0)
					{
						var asked = _recoveryReads.Count > 0
							? "from > 0"
							: "from > 0 && " + Tag.Named("MaterializeDirectAsksMarks") + "(log, from, ways.LogCount)";

						using (file.Block($"if ({asked})"))
						{
							// The marks the reader HAS open, not the log replayed to find them. They are a stack,
							// so one opened later sits deeper, so their positions rise with the depth — and the
							// ones standing over this walk are therefore a PREFIX of it, those opened before the
							// walk begins. The rest were opened inside what this walk covers and are none of its
							// business, exactly as the old pass stopping at `from` decided.
							//
							// This costs the NESTING DEPTH where the pass it replaces cost the whole log in front
							// of the walk, which on n bracketing constructs was 1 + 2 + ... + n.
							file.Line("var standing = ways.MarkOpen;");
							file.Line();

							using (file.Block("for (var open = 0; open < ways.MarkDepth && standing[open] < from; open++)"))
							{
								file.Line("var at = standing[open];");
								file.Line("#if DOTGRAM_COUNTS");
								file.Line("Ways_DotGram.CountMarkSteps++;");
								file.Line("#endif");
								file.Line();
								DirectMarkOpen(file);
							}
						}

						file.Line();

						if (_recoveryReads.Count == 0)
							_marksAsked = asking;
					}
				}

				using (file.Block(selected
					? "for (var next = 0; next < count; next++)"
					: "for (int at = from, slot = first; at < ways.LogCount; at += log[at], slot++)"))
				{
					if (selected)
					{
						// What the root reached and was not built, in the order of the log, which puts
						// every record after the records it holds.
						file.Line("var slot = pending[next];");
						file.Line("var at   = starts[slot];");
						file.Line();

						if (marksAt is not null && (_recoveryReads.Count > 0 || marksAt.Count > 0))
						{
							if (_recoveryReads.Count > 0)
								DirectMarksAt(file);
							else
							{
								file.Line("switch (log[at + 1])");

								using (file.Block(""))
								{
									foreach (var arm in marksAt)
										file.Line($"case {arm}:");

									using (file.Indent())
									{
										DirectMarksAt(file);
										file.Line("break;");
									}
								}
							}

							file.Line();
						}
					}

					// A walk that follows references reaches no mark: nothing captures one.
					if (UsesMarks && !selected)
					{
						using (file.Block("if (log[at + 1] < 0)"))
						{
							DirectMark(file);
							file.Line("continue;");
						}

						file.Line();
					}

					if (!selected && (strays || twice))
					{
						file.Line(
							"if (" +
							string.Join(" || ", new[] { strays ? "!live[slot]" : null, twice ? "built[slot]" : null }
								.Where(one => one is not null)) +
							") continue;");
						file.Line();
					}

					if (placed)
					{
						file.Line($"var start = {PositionRead(rules, "at + 2")};");
						file.Line($"var end   = {PositionRead(rules, "at + 3")};");
					}

					file.Line($"var read  = at + {HeadLength(rules, placed)};");
					file.Line();

					// A walk that follows references flagged each record as it reached it.
					if (twice && !selected)
					{
						file.Line("built[slot] = true;");
						file.Line();
					}

					Dispatch(file);
				}

				if (twice)
				{
					file.Line();
					file.Line("ways.Built = ways.Records;");
				}
			}

			Walk(file, selected);

			// The walk at the end of a parse, where a guard's walk follows references: it reaches nearly
			// every record, and listing the log once is cheaper than following references to each, a pass
			// more to put them in order, and a call a record. Where the walk is divided and records stray,
			// the walk that follows references was the only one, measured as cheap there, and its switches
			// over the parts are the ones the straight walk would call by the same names: it stays, and the
			// walk at the end calls it.
			if (twice)
			{
				after.Line();
				after.Line("/// <summary>Builds the values of a parse that has accepted: the walk at its end (Machine.Direct.Values.cs).</summary>");

				using (after.Block(Signature(WholeMaterializer)))
				{
					if (!(strays && parts.Count > 1))
						Walk(after, selected: false);
					else
						after.Line(
							$"{DirectMaterializer}(ways, text, values, root, since" +
							$"{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument}, roots, rootSlots);");
				}
			}

			// Methods of their own, for the reason the tape's materializer has parts
			// (Machine.Materialization.cs): the compiler below stops optimizing a method
			// past about two thousand basic blocks, and this one is a walk with an arm per
			// valued rule — so it grows with the grammar and nothing else was dividing it.
			// `read` and `slot` are the iteration's own, `read` because an arm advances it
			// and no one after the arm reads it.
			//
			// Static methods of the class, beside the walk, and not local functions inside
			// it: the C# compiler binds and lowers a method together with its local
			// functions, one method at a time, so the largest walks — over seventeen hundred
			// arms in T-SQL — were each compiled on one thread, and were the longest part of
			// building the SQL parsers. Methods of the class are compiled in parallel. Each
			// is handed what of the walk it names (DirectShared); a local function was handed
			// the same through the frame it captured, by reference.
			if (parts.Count == 1 && alone)
				foreach (var (rule, factory) in parts[0])
					DirectArmMethod(after, rule, factory, methods);

			if (parts.Count > 1)
				for (var part = 0; part < parts.Count; part++)
				{
					after.Line();

					using (after.Block(
						$"static bool {Tag.Named("MaterializeDirectPart", part)}(int kind{Taken(handed[part])})"))
					{
						// Each arm is a method of its own, called from here. The JIT gives every
						// local of a method a slot of its own and zeroes each one that holds a
						// reference, in the prologue, on every call; with the arms' bodies here
						// that was the locals of all of them, some ten kilobytes, for a record
						// that runs one (SQL:2023's select20: 32 of its 71 µs).
						using (after.Block("switch (kind)"))
						{
							foreach (var (rule, factory) in parts[part])
								CallDirectArm(after, rule, factory, methods);

							after.Line("default: return false;");
						}

						after.Line();
						after.Line("return true;");
					}

					foreach (var (rule, factory) in parts[part])
						DirectArmMethod(after, rule, factory, methods);
				}

			// The other switch over the same arms, divided into the same groups. It says
			// what the root reaches and is walked before anything is built, and it was left
			// whole while the building half was divided — so a grammar with two hundred
			// valued rules had one method under the budget and one over it, and `GRAM5003`
			// named the method that held both.
			//
			// It answers whether it knew the kind, so the groups are asked in turn and the
			// one that knows it stops the chain. `read` is handed over by value: an arm
			// steps it and nothing after the switch reads it.
			for (var part = 0; part < reaches.Count; part++)
			{
				after.Line();

				using (after.Block(
					$"static bool {Tag.Named("MaterializeDirectReaches", part)}(" +
					string.Join(", ", reaches[part].Takes.Select(static one => $"{one.Type} {one.Name}")) + ")"))
					after.Append(reaches[part].Body);
			}

			// One record reached: taken where it is not built yet, and flagged at once, so that a
			// record two others name is taken once. A static method of the class like the parts
			// that call it, and with no attribute: those need C# 9, and the generated code is held
			// to C# 8. It is small enough for the JIT to inline unasked.
			if (selected)
			{
				after.Line();

				using (after.Block($"static void {Tag.Named("MaterializeDirectReach")}(bool[] built, int[] pending, ref int count, int slot)"))
				{
					after.Line("if (built[slot])");
					after.Then("return;");
					after.Line();
					after.Line("built[slot] = true;");
					after.Line("pending[count++] = slot;");
				}
			}

			// Whether a record between two places in the log hands its factory the marks.
			if (_marksAsked is { } arms)
			{
				after.Line();
				after.Line("// Whether a record the walk may build from here on is handed the marks standing over it.");

				using (after.Block($"static bool {Tag.Named("MaterializeDirectAsksMarks")}(int[] log, int from, int end)"))
				{
					using (after.Block("for (var at = from; at < end; at += log[at])"))
					{
						after.Line("switch (log[at + 1])");

						using (after.Block(""))
						{
							after.Line(string.Concat(arms.Select(static arm => $"case {arm}: ")) + "return true;");
						}
					}

					after.Line();
					after.Line("return false;");
				}

				_marksAsked = null;
			}
		}

		file.Append(after);

		return file.ToString();
	}

	/// <summary>
	/// What the root reaches and is not built yet, found by following its references down, and
	/// put in the order of the log for the walk to build.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <b>Why not the list and the pass back over it.</b> That walk listed every record from the
	/// guard's mark to the end of the log, and stepped back over all of them to see which the root
	/// reached. A guard at every level of a nest asks for the level's whole subtree, nearly all of it
	/// built for the guards inside — so each walk paid for the whole nest below it, and the nest paid
	/// the square of its depth: ten thousand <c>CASE … ELSE CASE …</c> in SQL:2023 took twenty-five
	/// seconds, with the reader's own work flat in the depth. Here a walk reads a record twice at most
	/// over a whole parse: once to index it, where it begins, and once when something reaches it
	/// unbuilt — after which it is built, and the next walk stops at it.
	/// </para>
	/// <para>
	/// <b>The index</b> is kept in the store between walks, so that the log is listed once rather than
	/// from the guard's mark at every walk; the cut that keeps it true across a give-back is at the
	/// top of the walk. <b>The order</b> is the log's, sorted out of what was reached, because a
	/// record's factory reads the values of the records it holds, and those were written before it.
	/// </para>
	/// </remarks>
	/// <param name="arms">The arms of an undivided walk, whose switch is written here.</param>
	/// <param name="parts">What each switch of a divided walk is handed; none where the walk is undivided.</param>
	void DirectReach(
		Writer file, IReadOnlyList<RuleSymbol> rules, List<(RuleSymbol Rule, int Factory)> arms, List<List<(string Type, string Name)>> parts)
	{
		file.Line("var starts  = values.Starts;");
		file.Line("var pending = values.Pending;");
		file.Line("var listed  = values.Indexed;");
		file.Line();
		file.Line("for (var at = values.IndexedAt; at < ways.LogCount; at += log[at])");
		file.Then("starts[listed++] = at;");
		file.Line("#if DOTGRAM_CHECKS");
		file.Line("if (listed != ways.Records) throw new global::System.InvalidOperationException(\"the index of the log lists \" + listed + \" records where it holds \" + ways.Records);");
		file.Line("#endif");
		file.Line("#if DOTGRAM_COUNTS");
		file.Line("Ways_DotGram.CountListed += listed - values.Indexed;");
		file.Line("#endif");
		file.Line("values.Indexed   = listed;");
		file.Line("values.IndexedAt = ways.LogCount;");
		file.Line();
		file.Line("var count = 0;");
		file.Line();
		// One root, or every record gathered for the slots asked since `roots`: a guard handed a
		// list builds all of it in one walk (TapeCarrier.Gathered), not one walk an element.
		file.Line("if (roots < 0)");
		file.Then($"{Tag.Named("MaterializeDirectReach")}(built, pending, ref count, root);");
		file.Line("else");

		using (file.Block(""))
		{
			file.Line("for (var at = roots; at < ways.RefsCount; at += 3)");
			file.Then($"if ((rootSlots & (1L << ways.Refs[at])) != 0) {Tag.Named("MaterializeDirectReach")}(built, pending, ref count, ways.Refs[at + 1]);");
		}

		file.Line();

		using (file.Block("for (var next = 0; next < count; next++)"))
		{
			file.Line("var at   = starts[pending[next]];");
			file.Line($"var read = at + {HeadLength(rules, DirectPositions(rules))};");

			if (parts.Count == 0)
			{
				file.Line();

				using (file.Block("switch (log[at + 1])"))
					foreach (var (rule, factory) in arms)
						MarkDirectArm(file, rule, factory, Tag.Named("MaterializeDirectReach"));
			}
			else
			{
				file.Line("var kind = log[at + 1];");
				file.Line();

				for (var part = 0; part < parts.Count; part++)
					file.Line(
						(part < parts.Count - 1 ? "if (!" : "	") +
						$"{Tag.Named("MaterializeDirectReaches", part)}({string.Join(", ", parts[part].Select(Argument))})" +
						(part < parts.Count - 1 ? ")" : ";"));
			}
		}

		file.Line();
		// Two counters a materializer, never one a rule: what a count gate reads, and nothing a
		// consumer compiles (D144). Listed here is what was indexed since the last walk and what
		// this one reached, which between them are everything the walk read.
		file.Line("#if DOTGRAM_COUNTS");
		file.Line("Ways_DotGram.CountListed += count;");
		file.Line("Ways_DotGram.CountWalks++;");
		file.Line("#endif");
		file.Line();

		// Into the order of the log. Where what was reached is most of the stretch of the log it lies
		// in — the walk at the end of a parse, which reaches nearly every record — by flagging each and
		// reading the flags across the stretch, which is what the walk before this did and costs the
		// stretch; a sort there cost a fifth of a long statement's reading. Where it is a few records
		// strewn over a long stretch — a guard at every level of a nest, whose stretch is the nest
		// below — by sorting them, which costs only what was reached. The flags are `Live`, which
		// nothing else in this walk reads, cleared across the stretch first: a walk of another machine
		// sharing the store leaves its own flags standing, and one left here would be built unreached.
		using (file.Block("if (count > 1)"))
		{
			file.Line("var low  = pending[0];");
			file.Line("var high = low;");
			file.Line();

			using (file.Block("for (var next = 1; next < count; next++)"))
			{
				file.Line("var slot = pending[next];");
				file.Line();
				file.Line("if (slot < low)");
				file.Then("low = slot;");
				file.Line("else if (slot > high)");
				file.Then("high = slot;");
			}

			file.Line();

			using (file.Block($"if (high - low < count * {DenseReach})"))
			{
				file.Line("var live = values.Live;");
				file.Line();
				file.Line("global::System.Array.Clear(live, low, high - low + 1);");
				file.Line();
				file.Line("for (var next = 0; next < count; next++)");
				file.Then("live[pending[next]] = true;");
				file.Line();
				file.Line("var placed = 0;");
				file.Line();

				using (file.Block("for (var slot = low; slot <= high; slot++)"))
				{
					file.Line("if (live[slot])");
					file.Then("pending[placed++] = slot;");
				}
			}
			file.Line("else");
			file.Then("global::System.Array.Sort(pending, 0, count);");
		}
	}

	/// <summary>
	/// How many records of the log a walk may read across for each record it reached, before it sorts
	/// what it reached rather than reading its flags across the stretch.
	/// </summary>
	/// <remarks>
	/// Sixteen, so that either way a walk costs a small multiple of what it reached: a sort of n costs
	/// some n log n, and a stretch sixteen times n read flag by flag about as much at the sizes a
	/// statement reaches. Its exact value only moves where the line falls; neither side is a square.
	/// </remarks>
	const int DenseReach = 16;

	/// <summary>Arms with this many or more are methods of their own even where the walk is not divided.</summary>
	const int AloneArms = 16;

	/// <summary>An arm called where it is a method of its own, and an extent's arm, which builds nothing.</summary>
	void CallDirectArm(
		Writer file, RuleSymbol rule, int factory,
		Dictionary<int, (Writer Body, List<(string Type, string Name)> Takes)> methods)
	{
		if (IsExtent(rule))
		{
			file.Line($"case {DirectArm(rule, factory)}: break;");

			return;
		}

		file.Line($"case {DirectArm(rule, factory)}:");
		file.Then(
			$"{Tag.Named("MaterializeDirectArm", DirectArm(rule, factory))}(" +
			string.Join(", ", methods[DirectArm(rule, factory)].Takes.Select(static one => one.Name)) + "); break;");
	}

	/// <summary>An arm as a method of its own, holding its own locals and taking its own tables.</summary>
	void DirectArmMethod(
		Writer file, RuleSymbol rule, int factory,
		Dictionary<int, (Writer Body, List<(string Type, string Name)> Takes)> methods)
	{
		if (IsExtent(rule))
			return;

		var (body, takes) = methods[DirectArm(rule, factory)];

		file.Line();

		using (file.Block(
			$"static void {Tag.Named("MaterializeDirectArm", DirectArm(rule, factory))}(" +
			string.Join(", ", takes.Select(static one => $"{one.Type} {one.Name}")) + ")"))
			file.Append(body);
	}

	/// <summary>
	/// An arm's body as the method of its own writes it, and the variables of the walk it
	/// names, which the method is handed.
	/// </summary>
	(Writer Body, List<(string Type, string Name)> Takes) DirectArmBody(
		RuleSymbol rule, int factory, List<(string Type, string Name)> shared)
	{
		// The depth of a method's body in the class the walk is written into.
		var body = new Writer(1);
		var arm  = new Writer(1);

		MaterializeDirectArmBody(arm, rule, factory);

		var rendered = arm.ToString();

		// The tables this arm reads and writes, taken from their fields here and
		// not by the walk for every arm: the walk filled a hundred of them on
		// every call to build one record, when they were fields of the frame all its
		// arms shared. A table that grows is stored back to its field by Grow, so
		// what an arm takes is always the table.
		if (!DenseDirectValues)
			foreach (var table in TablesIn(rendered))
				body.Line($"var values{table} = values.V{table}{(Carrier is TapeCarrier { AdaptiveStore: true } ? ".First" : "")};");

		body.Append(arm);

		var text = body.ToString();

		return (body, shared.Where(one => Names(text, one.Name)).ToList());
	}

	/// <summary>
	/// What of the walk an arm may name: the record it builds — where it is read from, which
	/// slot, and where it was written where positions are placed — and the walk's parameters
	/// and the locals it sets before any arm runs. An arm assigns none of them but <c>read</c>,
	/// which it advances and nothing after the arm reads.
	/// </summary>
	/// <remarks>
	/// An arm is handed only what it names, the record's own included: a parameter a method
	/// never reads is a finding of the consumer's analyzers (IDE0060), where a local function's
	/// was not.
	/// </remarks>
	List<(string Type, string Name)> DirectShared(bool strays, bool twice, bool placed)
	{
		var shared = new List<(string Type, string Name)>
		{
			(InputType, "text"),
			("int",     "read"),
			("int",     "slot"),
		};

		if (placed)
		{
			shared.Add(("int", "start"));
			shared.Add(("int", "end"));
		}

		shared.Add((WaysType, "ways"));
		shared.Add(("DirectValues_DotGram", "values"));
		shared.Add(("int[]", "log"));

		if (strays)    shared.Add(("bool[]", "live"));
		if (twice)     shared.Add(("bool[]", "built"));
		if (UsesMarks) shared.Add(("int",    "marked"));
		if (UsesInput) shared.Add(("string", "parserInput"));

		if (OverKinds)
		{
			shared.Add(("string", "parserSource"));
			shared.Add(("int[]", "parserStarts"));
			shared.Add(("int[]", "parserLengths"));
		}

		if (UsesContext)  shared.Add((_graph.Context!, "context"));
		if (UsesReading)  shared.Add(("int",           "parserReading"));
		if (UsesLocating) shared.Add(("int",           "parserLocating"));

		return shared;
	}

	/// <summary>Whether code names an identifier: the word, not a longer one it begins or ends.</summary>
	static bool Names(string code, string name)
	{
		for (var at = code.IndexOf(name, StringComparison.Ordinal); at >= 0;
			at = code.IndexOf(name, at + 1, StringComparison.Ordinal))
		{
			var end = at + name.Length;

			if ((at == 0 || !IsWordPart(code[at - 1])) && (end == code.Length || !IsWordPart(code[end])))
				return true;
		}

		return false;

		static bool IsWordPart(char c)
		{
			return char.IsLetterOrDigit(c) || c == '_';
		}
	}

	/// <summary>The walk's variables as the arguments of a call that hands them over, each after a comma.</summary>
	static string Handed(List<(string Type, string Name)> takes)
	{
		return string.Concat(takes.Select(static one => ", " + Argument(one)));
	}

	/// <summary>One of the walk's variables as the argument that hands it over: by reference where it is taken so.</summary>
	static string Argument((string Type, string Name) one)
	{
		return one.Type.StartsWith("ref ", StringComparison.Ordinal) ? "ref " + one.Name : one.Name;
	}

	/// <summary>The walk's variables as the parameters of a method that is handed them, each after a comma.</summary>
	static string Taken(List<(string Type, string Name)> takes)
	{
		return string.Concat(takes.Select(static one => $", {one.Type} {one.Name}"));
	}

	/// <summary>The tables an arm's rendered body names, each once and in the order it first names them.</summary>
	static List<string> TablesIn(string rendered)
	{
		var tables = new List<string>();
		const string named = "values";

		for (var at = rendered.IndexOf(named + TableOpens, StringComparison.Ordinal); at >= 0;
			at = rendered.IndexOf(named + TableOpens, at + 1, StringComparison.Ordinal))
		{
			var opens  = at + named.Length;
			var closes = rendered.IndexOf(TableCloses, opens);
			var table  = rendered.Substring(opens, closes - opens + 1);

			// `values.V…` is the field, and only a local is taken.
			if (at > 0 && rendered[at - 1] == '.')
				continue;

			if (!tables.Contains(table))
				tables.Add(table);
		}

		return tables;
	}

	/// <summary>The arms whose factories are handed the marks, for the walk being rendered.</summary>
	List<int>? _marksAsked;

	/// <summary>
	/// The arms of a direct walk, in as few groups as will each keep inside the budget.
	/// </summary>
	/// <remarks>
	/// The same division `MaterializeParts` makes for the tape, and it was missing here: a
	/// direct materializer was one method however many rules it held, so a grammar large
	/// enough put it past the size at which the JIT stops optimizing and nothing divided it.
	/// `GRAM5003` said so and its advice — split the rule that is too big — had nothing to
	/// answer, because no one rule was: the method was the sum of all of them.
	/// </remarks>
	List<List<(RuleSymbol Rule, int Factory)>> DirectParts(
		List<(RuleSymbol Rule, int Factory)> armed, List<int> costs, int whole)
	{
		// Two at least. The arms are asked to divide because the *method* is over the line,
		// and most of what puts it there is the walk around them — so a count taken from the
		// arms' own total says one, which is the answer to a question nobody asked. What
		// moving them out buys is their bodies; what stays behind is a label each.
		var parts   = new List<List<(RuleSymbol Rule, int Factory)>>();
		var count   = Math.Max(2, (whole + Budget * 9 / 10 - 1) / (Budget * 9 / 10));
		var each    = whole / count + 1;
		var current = new List<(RuleSymbol Rule, int Factory)>();
		var carried = 0;

		for (var at = 0; at < armed.Count; at++)
		{
			if (current.Count > 0 && carried + costs[at] > each)
			{
				parts.Add(current);

				current = [];
				carried = 0;
			}

			current.Add(armed[at]);

			carried += costs[at];
		}

		if (current.Count > 0)
			parts.Add(current);

		return parts;
	}

	string DirectMaterializer => Tag.Named("MaterializeDirect");

	/// <summary>
	/// What the walk at the end of a parse calls: a method of its own wherever a guard builds, the guard's walk
	/// then following references from its root (DirectReach); the one walk there is otherwise.
	/// </summary>
	/// <remarks>
	/// Asked where the readers are written, before the walk is, and so of nothing the writing of them adds to:
	/// the marks, for one, are counted as their sites are written.
	/// </remarks>
	internal string WholeMaterializer => _directBuilds ? Tag.Named("MaterializeDirectWhole") : DirectMaterializer;

	/// <summary>The signature of a walk: the guard's and the one at the end of a parse take the same.</summary>
	string Signature(string name)
	{
		return $"static void {name}(" +
			$"{WaysType} ways, {InputType} text, DirectValues_DotGram values, int root, {WaysType}.Snapshot since" +
			$"{InputParameter}{TokensParameter}{ContextParameter}{ReadingParameter}, int roots = -1, long rootSlots = 0)";
	}

	/// <summary>A mark met on the walk: placed, its value goes on the stack a factory is shown; taken away, it comes off.</summary>
	void DirectMark(Writer file)
	{
		using (file.Block("if (log[at + 1] == -1)"))
		{
			if (NamesMarks(_graph))
			{
				// Where it was placed, which the record keeps beside the site, for a factory
				// that names `parserMarks`.
				using (file.Block("if (marked == values.MarkState.Length)"))
				{
					file.Line("global::System.Array.Resize(ref values.MarkState, marked * 2);");
					file.Line("global::System.Array.Resize(ref values.MarkAt, marked * 2);");
				}

				file.Line();
				file.Line($"values.MarkAt[marked] = {At("log[at + 3]")};");
			}
			else
			{
				file.Line("if (marked == values.MarkState.Length)");
				file.Then("global::System.Array.Resize(ref values.MarkState, marked * 2);");
				file.Line();
			}

			file.Line($"values.MarkState[marked++] = {MarkValue("log[at + 2]")};");
		}

		file.Line("else");
		file.Then("marked--;");
	}

	/// <summary>
	/// The marks standing over the record at <c>at</c>, for a walk that follows references: read off the journal
	/// of marks (MarkStanding), and only where they differ from those standing over the record built before it.
	/// </summary>
	/// <remarks>
	/// That walk builds a few records strewn over a stretch of the log and steps over nothing between them, so
	/// the marks cannot be pushed and popped as their records pass. The chain goes up from the innermost and
	/// stops at the first depth the store's stack already holds for the same entry (Ways.MarkEntries), kept
	/// from one walk to the next: on a nest with a mark at every level, a level's record has one mark more than
	/// the one before, and rewriting the whole chain was the depth of the nest at every level.
	/// </remarks>
	void DirectMarksAt(Writer file)
	{
		var names = NamesMarks(_graph);

		file.Line("var markStanding = ways.MarkStanding(at);");
		file.Line();

		using (file.Block("if (markStanding != markedAt)"))
		{
			file.Line("markedAt = markStanding;");
			file.Line("marked   = markStanding < 0 ? 0 : ways.MarkLog[markStanding + 4] + 1;");
			file.Line();

			using (file.Block("if (marked > values.MarkState.Length)"))
			{
				file.Line("global::System.Array.Resize(ref values.MarkState, marked * 2);");

				if (names)
					file.Line("global::System.Array.Resize(ref values.MarkAt, marked * 2);");
			}

			file.Line();
			file.Line("if (marked > ways.MarkEntries.Length)");
			file.Then("global::System.Array.Resize(ref ways.MarkEntries, marked * 2);");
			file.Line();
			file.Line("var depth = marked;");
			file.Line();

			using (file.Block("for (var open = markStanding; open >= 0; open = ways.MarkLog[open + 3])"))
			{
				file.Line("depth--;");
				file.Line();
				// The same entry at the same depth, written before anything was put back over it: it and
				// every mark under it are on the stack already.
				file.Line("if (depth < ways.MarkKept && open < ways.MarkLowest && ways.MarkEntries[depth] == open)");
				file.Then("break;");
				file.Line();
				file.Line("var mark = ways.MarkLog[open];");
				file.Line("#if DOTGRAM_COUNTS");
				file.Line("Ways_DotGram.CountMarkSteps++;");
				file.Line("#endif");
				file.Line();
				file.Line($"values.MarkState[depth] = {MarkValue("log[mark + 2]")};");

				if (names)
					file.Line($"values.MarkAt[depth] = {At("log[mark + 3]")};");

				// Last, so that a mark's value that throws leaves no depth claiming what it does not hold.
				file.Line("ways.MarkEntries[depth] = open;");
			}

			file.Line();
			file.Line("ways.MarkKept   = marked;");
			file.Line("ways.MarkLowest = int.MaxValue;");
		}
	}

	/// <summary>What a standing mark hands the walk: only the opening half, since only opens stand.</summary>
	void DirectMarkOpen(Writer file)
	{
		if (NamesMarks(_graph))
		{
			using (file.Block("if (marked == values.MarkState.Length)"))
			{
				file.Line("global::System.Array.Resize(ref values.MarkState, marked * 2);");
				file.Line("global::System.Array.Resize(ref values.MarkAt, marked * 2);");
			}

			file.Line();
			file.Line($"values.MarkAt[marked] = {At("log[at + 3]")};");
		}
		else
		{
			file.Line("if (marked == values.MarkState.Length)");
			file.Then("global::System.Array.Resize(ref values.MarkState, marked * 2);");
			file.Line();
		}

		file.Line($"values.MarkState[marked++] = {MarkValue("log[at + 2]")};");
	}

	/// <summary>
	/// One arm of the walk: a rule and the alternative that wrote the record, which
	/// together are the one number the record carries.
	/// </summary>
	void MaterializeDirectArm(Writer file, RuleSymbol rule, int factory)
	{
		using (file.Block($"case {DirectArm(rule, factory)}:"))
		{
			MaterializeDirectArmBody(file, rule, factory);
			file.Line("break;");
		}
	}

	/// <summary>What one arm does, without the label or the jump that make it a case of the walk.</summary>
	void MaterializeDirectArmBody(Writer file, RuleSymbol rule, int factory)
	{
		// A rule that builds nothing of its own is a type the grammar generates, which holds the text of its captures as strings.
		using (OwnText(factory < 0))
			MaterializeDirectArmValue(file, rule, factory);
	}

	void MaterializeDirectArmValue(Writer file, RuleSymbol rule, int factory)
	{
		var type = _results.QualifiedOf(rule)!;

		if (IsExtent(rule))
		{
			// An extent is never put anywhere: whoever captured it reads its record.
			return;
		}

		if (DenseDirectValues)
			file.Line($"var valueSlot = values.Add{Table(type)}(slot);");

		if (DirectGrow(type, "slot") is { Length: > 0 } grown)
			file.Line(grown);

		if (_settings.Reread is not null && _settings.Reread.Contains(rule))
		{
			// A terminal that builds: the lexer measured it, and the character machine of its
			// own builds it from the text.
			file.Line($"{DirectInto(type, "slot")} = {CSharpEmitter.Named("Value", CSharpEmitter.IdentifierOf(rule))}({TokenOf("start")});");

			if (DirectMark(type, "slot") is { Length: > 0 } marked)
				file.Line(marked);

			return;
		}

		var shaped = DirectMembers(rule, factory);

		// A fold's step leads with the value so far (§4.3).
		if (IsStep(rule, factory))
			file.Line("var accumulated = log[read++];");

		foreach (var member in shaped)
			ReadMember(file, member, rule);

		if (factory < 0)
		{
			file.Line($"{DirectInto(type, "slot")} = new {type}(");

			using (file.Indent())
				for (var i = 0; i < shaped.Count; i++)
					file.Line(
						$"captured{shaped[i].Index}{(shaped[i].Member.IsOptional ? "" : "!")}" +
						(i + 1 < shaped.Count ? "," : ");"));
		}
		else
		{
			var made = _factories[rule][factory];

			file.Line(
				$"{DirectInto(type, "slot")} = " +
				Offered(made, $"{made.Method}({string.Join(", ", DirectArguments(rule, made, shaped))})", "start", "end - start", walk: true) + ";");
		}

		if (DirectMark(type, "slot") is { Length: > 0 } mark)
			file.Line(mark);
	}

	/// <summary>
	/// A recovered element's record built: the <c>recover</c> factory called with what it asks
	/// for, read from where the element began, where the synchronization began, how far the
	/// element got and how many elements came before it — the engine's
	/// <see cref="MaterializeRecovery"/> over the tape's record rather than the arena's.
	/// </summary>
	/// <remarks>
	/// The four are named as the arena entry names them, so that <see cref="RecoverySupplied"/>
	/// says the same things in the same words for both.
	/// </remarks>
	void MaterializeRecoveryArm(Writer file, RecoveryPlan plan)
	{
		var type = _results.QualifiedOf(plan.Element!)!;

		using (file.Block($"case {RecoveryArm(plan)}:"))
		{
			// Named only where the factory asks for any of them: a local nothing reads is a
			// warning in somebody else's build.
			if (plan.Recovery.Asks.Count > 0)
				file.Line(
					"var recovered = (Position: log[read], Value: log[read + 1], " +
					"AtomicIndex: log[read + 2], RuleIndex: log[read + 3]);");

			if (DenseDirectValues)
				file.Line($"var valueSlot = values.Add{Table(type)}(slot);");

			if (DirectGrow(type, "slot") is { Length: > 0 } grown)
				file.Line(grown);

			var arguments = new List<string>();

			foreach (var name in plan.Recovery.Asks)
				arguments.Add(RecoverySupplied(name, plan, "located", "Recalled_DotGram(ways.Expectations, at)", engine: false));

			if (WordsOnce(plan.Recovery, "Recalled_DotGram(ways.Expectations, at)") is { } once)
				file.Line(once);

			file.Line($"{DirectInto(type, "slot")} = {plan.Method}({string.Join(", ", arguments)});");

			if (DirectMark(type, "slot") is { Length: > 0 } mark)
				file.Line(mark);

			file.Line("break;");
		}
	}

	/// <summary>Marks what one arm's record names as reached, given that the record itself is.</summary>
	/// <param name="reach">
	/// The method a record reached is handed to, where the walk follows references; where it
	/// is <see langword="null"/>, the record's flag of liveness is raised instead.
	/// </param>
	void MarkDirectArm(Writer file, RuleSymbol rule, int factory, string? reach = null)
	{
		using (file.Block($"case {DirectArm(rule, factory)}:"))
		{
			if (!IsExtent(rule) && (_settings.Reread is null || !_settings.Reread.Contains(rule)))
			{
				if (IsStep(rule, factory))
				{
					file.Line("#if DOTGRAM_CHECKS");
					file.Line($"if (log[read] >= Ways_DotGram.CheckRecords || log[read] < 0) throw new global::System.InvalidOperationException(\"a step of {rule.Name} follows a reference to record \" + log[read] + \" of \" + Ways_DotGram.CheckRecords + \", at \" + read);");
					file.Line("#endif");
					file.Line(Reached(reach, "log[read]"));
					file.Line("read++;");
				}

				foreach (var member in DirectMembers(rule, factory))
					MarkMember(file, member, reach);
			}

			file.Line("break;");
		}
	}

	/// <summary>Steps over one member of a record, marking what it names as reached.</summary>
	void MarkMember(Writer file, DirectMember member, string? reach)
	{
		// An extent stands for its own record and is never built, so its liveness is
		// nobody's question — and what the log holds for it is a place, not a number.
		var extent = member.Member.Rule is { } rule && IsExtent(rule);

		switch (member.Shape)
		{
			case MemberShape.Text:
				file.Line("read += 2;");
				break;

			case MemberShape.Pieces:
				file.Line("read += 1 + log[read] * 2;");
				break;

			case MemberShape.Record:
				if (!extent)
				{
					file.Line("#if DOTGRAM_CHECKS");
					file.Line($"if (log[read] >= Ways_DotGram.CheckRecords) throw new global::System.InvalidOperationException(\"{member.Member.Name} names record \" + log[read] + \" of \" + Ways_DotGram.CheckRecords + \", at \" + read);");
					file.Line("#endif");
					file.Line("if (log[read] >= 0) " + Reached(reach, "log[read]"));
				}

				file.Line("read++;");
				break;

			// Each record with the slot it was read in (ReadMember).
			case MemberShape.Records when member.Member.Element is not null:
				file.Line("for (var item = 0; item < log[read]; item++)");
				file.Then(Reached(reach, "log[read + 1 + item * 2]"));
				file.Line("read += 1 + log[read] * 2;");
				break;

			case MemberShape.Records:
				if (!extent)
				{
					file.Line("for (var item = 0; item < log[read]; item++)");
					using (file.Block(""))
					{
						file.Line("#if DOTGRAM_CHECKS");
						file.Line($"if (log[read + 1 + item] >= Ways_DotGram.CheckRecords || log[read + 1 + item] < 0) throw new global::System.InvalidOperationException(\"{member.Member.Name}[\" + item + \"] names record \" + log[read + 1 + item] + \" of \" + Ways_DotGram.CheckRecords + \", at \" + read);");
						file.Line("#endif");
						file.Line(Reached(reach, "log[read + 1 + item]"));
					}
				}

				file.Line("read += 1 + log[read];");
				break;
		}
	}

	/// <summary>The statement that says the record <paramref name="record"/> names is reached.</summary>
	static string Reached(string? reach, string record)
	{
		return reach is null
			? $"live[{record}] = true;"
			: $"{reach}(built, pending, ref count, {record});";
	}

	/// <summary>Reads one member out of the record into <c>captured{i}</c>.</summary>
	void ReadMember(Writer file, DirectMember member, RuleSymbol owner)
	{
		var i        = member.Index;
		var optional = member.Member.IsOptional;

		switch (member.Shape)
		{
			case MemberShape.Text:
				file.Line($"var from{i} = log[read++];");
				file.Line($"var to{i}   = log[read++];");
				file.Line(
					$"var captured{i} = from{i} < 0 ? {(BorrowedCaptures ? EmptyCapture : optional ? "null" : "string.Empty")} : " +
					Cut(member.Member, $"from{i}", $"to{i} - from{i}") + ";");
				break;

			case MemberShape.Pieces:
				file.Line($"var count{i} = log[read++];");
				file.Line($"{(BorrowedCaptures ? CaptureSpanType : "string" + (optional ? "?" : ""))} captured{i};");

				using (file.Block($"if (count{i} == 0)"))
					file.Line($"captured{i} = {(BorrowedCaptures ? EmptyCapture : optional ? "null" : "string.Empty")};");

				using (file.Block($"else if (count{i} == 1)"))
				{
					file.Line($"captured{i} = {Cut("log[read]", "log[read + 1] - log[read]")};");
					file.Line("read += 2;");
				}

				using (file.Block("else"))
				{
					// §10's join, and the span where the span is the join — the reading the
					// tape already makes (Machine.Materialization.cs) and this did not.
					// Turns of a repetition that has nothing else in them are adjacent, and
					// then the pieces measure exactly the distance between the first start
					// and the last end: one cut and one string.
					//
					// Over kinds it is not an optimization but the answer. A position
					// indexes a token there, so a piece is a run of tokens and its length
					// is a count of them — what a piece is worth in characters is
					// somewhere else entirely, and what stands between two adjacent tokens
					// is part of the value the same reading over characters gives. Cut
					// whole, both are right; copied piece by piece, the buffer was sized in
					// tokens and the trivia between them was dropped.
					file.Line($"var length{i} = 0;");
					file.Line();
					file.Line($"for (var piece = 0; piece < count{i}; piece++)");
					file.Then($"length{i} += log[read + piece * 2 + 1] - log[read + piece * 2];");
					file.Line();
					file.Line($"var first{i} = log[read];");
					file.Line($"var last{i}  = log[read + (count{i} - 1) * 2 + 1];");
					file.Line();
					file.Line($"read += count{i} * 2;");
					file.Line();

					using (file.Block($"if (last{i} - first{i} == length{i})"))
						file.Line($"captured{i} = {Cut($"first{i}", $"length{i}")};");

					using (file.Block("else"))
					{
						if (OverKinds)
						{
							// The pieces do not tile, so what stands between them is not
							// part of the value and each run is cut on its own.
							file.Line(
								$"var built{i} = new global::System.Text.StringBuilder(last{i} - first{i});");
							file.Line($"var back{i}  = read - count{i} * 2;");
							file.Line();

							using (file.Block($"for (var piece = 0; piece < count{i}; piece++)"))
							{
								file.Line($"var pieceFrom = log[back{i} + piece * 2];");
								file.Line($"var pieceTo   = log[back{i} + piece * 2 + 1];");
								file.Line();
								file.Line($"built{i}.Append({Cut("pieceFrom", "pieceTo - pieceFrom")});");
							}

							file.Line();
							file.Line($"captured{i} = built{i}.ToString();");
						}
						else
						{
							file.Line($"var chars{i} = new {CaptureElement}[length{i}];");
							file.Line($"var filled{i} = 0;");
							file.Line($"var back{i}   = read - count{i} * 2;");
							file.Line();

							using (file.Block($"for (var piece = 0; piece < count{i}; piece++)"))
							{
								file.Line($"var pieceFrom = log[back{i} + piece * 2];");
								file.Line($"var pieceTo   = log[back{i} + piece * 2 + 1];");
								file.Line();
								file.Line(
									$"text.Slice(pieceFrom, pieceTo - pieceFrom)" +
									$".CopyTo(new global::System.Span<{CaptureElement}>(chars{i}, filled{i}, pieceTo - pieceFrom));");
								file.Line($"filled{i} += pieceTo - pieceFrom;");
							}

							file.Line();
							file.Line(BorrowedCaptures ? $"captured{i} = chars{i};" : $"captured{i} = new string(chars{i});");
						}
					}
				}

				break;

			case MemberShape.Record:
			{
				var valueType = _results.ValueOf(member.Member.Rule);

				file.Line($"var record{i} = log[read++];");
				file.Line(
					optional
						? $"{_results.Optional(valueType)} captured{i} = record{i} < 0 ? default({_results.Optional(valueType)}) : {RecordValue(valueType, $"record{i}")};"
						: $"var captured{i} = {RecordValue(valueType, $"record{i}")};");

				break;
			}

			// Gathered from operands of several types (ResultMember.Element): each record comes
			// with the slot it was read in, which says whose table holds it.
			case MemberShape.Records when member.Member.Element is { } element:
			{
				file.Line($"var count{i} = log[read++];");
				file.Line($"var captured{i} = {CSharpEmitter.FilledArray(element, $"count{i}")};");
				file.Line();

				using (file.Block($"for (var item = 0; item < count{i}; item++)"))
				{
					file.Line($"var record{i} = log[read++];");
					file.Line($"var slot{i}   = log[read++];");

					var value = $"default({element})!";

					foreach (var slot in member.Slots.Reverse())
						value = $"slot{i} == {slot} ? ({element}){RecordValue(_results.ValueOf(RuleAt(owner, slot)), $"record{i}")} : {value}";

					file.Line($"captured{i}[item] = {value};");
				}

				break;
			}

			case MemberShape.Records:
			{
				var valueType = _results.ValueOf(member.Member.Rule);

				file.Line($"var count{i} = log[read++];");
				file.Line($"var captured{i} = {CSharpEmitter.FilledArray(valueType, $"count{i}")};");
				file.Line();

				using (file.Block($"for (var item = 0; item < count{i}; item++)"))
				{
					file.Line($"var record{i} = log[read++];");
					file.Line($"captured{i}[item] = {RecordValue(valueType, $"record{i}")};");
				}

				break;
			}
		}

		file.Line();
	}

	/// <summary>The value a record holds: from its type's table, or for an extent the record itself.</summary>
	string RecordValue(string type, string record)
	{
		return type == "SourceSpan"
			? Span($"log[{record} + 2]", $"log[{record} + 3] - log[{record} + 2]")
			: TableFor(type) >= 0
				? DenseDirectValues
					? $"values.V{Table(type)}[values.Starts[{record}]].Value"
					: Carrier is TapeCarrier { AdaptiveStore: true }
						? $"((uint){record} < (uint)values{Table(type)}.Length ? values{Table(type)}[{record}].Value : values.V{Table(type)}[{record}].Value)"
						: $"values{Table(type)}[{record}].Value"
				: throw new InvalidOperationException($"No value table for '{type}'.");
	}

	/// <summary>
	/// Whether a value of this type kept in a <c>T?</c> local is handed to a parameter of <c>T</c>
	/// as <c>local!</c> alone: a string, any array, or a class the host said is one.
	/// </summary>
	/// <remarks>
	/// Where this is false the cast <c>(T)local!</c> is written, which is what a <c>Nullable&lt;T&gt;</c>
	/// needs to become its <c>T</c> — and what the analyzers count as redundant on every class,
	/// a thousand times over a SQL grammar, which is where the question came from. Not knowing is
	/// answered as a struct: the cast compiles for both.
	/// </remarks>
	bool IsReferenceType(string type)
	{
		return CSharpEmitter.IsReferenceType(_graph, type);
	}

	/// <summary>The factory's arguments as the walk over the log supplies them.</summary>
	List<string> DirectArguments(RuleSymbol rule, Factory factory, IReadOnlyList<DirectMember> members)
	{
		return DirectArguments(
			rule, factory, members,
			() => Cut("start", "end - start"), () => Span("start", "end - start"),
			() => RecordValue(_results.QualifiedOf(rule)!, "accumulated"),
			static member => $"captured{member.Index}");
	}

	/// <summary>
	/// The factory's arguments, in the order the factory's parameters were written, from
	/// whatever the carrier has each member as.
	/// </summary>
	/// <remarks>
	/// The text, the span and the accumulator are asked for rather than handed in, because
	/// asking is not free: <see cref="Span"/> has the file emit the helper that makes one,
	/// and a grammar that never asked for a span must not be made to compile it.
	/// </remarks>
	List<string> DirectArguments(
		RuleSymbol rule, Factory factory, IReadOnlyList<DirectMember> members,
		Func<string> text, Func<string> span, Func<string> accumulator, Func<DirectMember, string> value)
	{
		var arguments = new List<string>();

		// In the order the factory's parameters are written (CSharpEmitter.EmitFactory).
		if (CSharpEmitter.WantsText(_graph, factory))
			arguments.Add(text());

		if (CSharpEmitter.TakesSpan(_graph, factory))
			arguments.Add(span());

		if (CSharpEmitter.Asks(_graph, factory, "parserInput"))
			arguments.Add("parserInput");

		if (_graph.Context is not null && CSharpEmitter.Asks(_graph, factory, "context"))
			arguments.Add("context");

		// The stack as it stands, where there is one. `UsesMarks` counts the sites written
		// so far, which is an answer that changes as the emission goes; a reader that builds
		// as it reads asks this question while it is still writing them, and would hand one
		// construction the marks and the next `default`. Where the reader carries the stack
		// itself it is there whenever a state is declared, and that is the question asked.
		if (_graph.State is not null && CSharpEmitter.Asks(_graph, factory, "parserState"))
			arguments.Add(UsesMarks || CarriesImmediately
				? $"new global::System.ReadOnlySpan<{_graph.State}>(values.MarkState, 0, marked)"
				: "default");

		if (_graph.State is not null && CSharpEmitter.Asks(_graph, factory, "parserMarks"))
			arguments.Add(UsesMarks || CarriesImmediately
				? "new global::System.ReadOnlySpan<int>(values.MarkAt, 0, marked)"
				: "default");

		// Only where the step named it, which is where the factory has a parameter for it.
		if (factory.Accumulator is { Length: > 0 })
			arguments.Add(accumulator());

		foreach (var wanted in factory.Members)
		{
			if (wanted.Name == "parserText" || wanted.Name == factory.Accumulator)
				continue;

			foreach (var member in members)
				if (member.Member.Name == wanted.Name)
				{
					// A member kept in a `T?` local — it is not in every alternative — handed to a
					// parameter of `T`: a cast where `T?` is a Nullable<T>, and `!` alone where it is
					// a class under an annotation (IsReferenceType).
					var cast = !wanted.IsOptional && member.Member is { Rule: { } optional, IsOptional: true }
						? _results.ValueOf(optional)
						: null;

					arguments.Add(
						cast is not null && !IsReferenceType(cast)
							? $"({cast}){value(member)}!"
							: $"{value(member)}{(wanted.IsOptional ? "" : "!")}");
					break;
				}
		}

		return arguments;
	}
}
