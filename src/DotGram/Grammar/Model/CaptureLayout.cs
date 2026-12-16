using System;
using System.Runtime.CompilerServices;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// Identity comparison for graph nodes. They are records, so their built-in equality is
/// by value — two structurally identical captures in one rule would collide as keys.
/// netstandard2.0 has no <c>ReferenceEqualityComparer</c> of its own.
/// </summary>
sealed class NodeIdentity : IEqualityComparer<Node>
{
	public static readonly NodeIdentity Instance = new();

	public bool Equals(Node? x, Node? y)
	{
		return ReferenceEquals(x, y);
	}

	public int GetHashCode(Node node)
	{
		return RuntimeHelpers.GetHashCode(node);
	}
}

/// <summary>
/// One capture of a rule body. <paramref name="Rule"/> is the rule whose value it takes,
/// or null when what it captures is text; <paramref name="IsSequence"/> says the capture
/// is under a repetition and so collects rather than holds.
/// </summary>
/// <param name="IsSequence">Whether the slot is written more than once, and so collects.</param>
/// <param name="InFold">
/// Why it collects, where it does: a slot under a fold's loop is written once per step
/// and read one step at a time, so what the author's <c>=&gt;</c> is handed is one of
/// what it collected — a value, not the sequence. A slot under an ordinary repetition
/// collects for the author too.
/// </param>
sealed record CaptureSlot(
	int Index, string Name, RuleSymbol? Rule, bool IsSequence, bool InFold = false)
{
	/// <summary>What the author sees: whether the name holds a sequence in their C#.</summary>
	public bool Collects => IsSequence && !InFold;
}

/// <summary>
/// Where a rule body's captures are, numbered in the order the notation writes them.
/// </summary>
/// <remarks>
/// <para>
/// Source order is not a presentation choice. A backtracking machine has to forget what
/// an abandoned attempt captured, and numbering the slots in the order they can be
/// written makes "everything written since this point" a contiguous suffix — which is a
/// constant the generator can compute, rather than a journal the running parser has to
/// keep. <see cref="Before"/> is that point, for the two nodes that can be returned to.
/// </para>
/// <para>
/// Computed here rather than in the emitter because normalization needs the same
/// numbering to decide what a rule's result type is, and two walks that had to agree
/// would eventually stop agreeing.
/// </para>
/// </remarks>
sealed class CaptureLayout
{
	readonly List<CaptureSlot>     _slots  = [];
	readonly Dictionary<Node, int> _slotOf = new(NodeIdentity.Instance);
	readonly Dictionary<Node, int> _before = new(NodeIdentity.Instance);
	readonly Dictionary<Node, int> _after  = new(NodeIdentity.Instance);
	readonly Dictionary<Node, Node> _shared = new(NodeIdentity.Instance);

	CaptureLayout()
	{
	}

	/// <summary>Empty: a rule with no captures yields the text it matched.</summary>
	public static readonly CaptureLayout None = new();

	public IReadOnlyList<CaptureSlot> Slots => _slots;

	public bool IsEmpty => _slots.Count == 0;

	/// <summary>The slot a <see cref="Node.Capture"/> writes.</summary>
	public int SlotOf(Node capture)
	{
		return _slotOf[capture];
	}

	/// <summary>The slot a capture writes, or -1 where this layout numbered none for it.</summary>
	public int SlotOrNone(Node capture)
	{
		return _slotOf.TryGetValue(capture, out var slot) ? slot : -1;
	}

	/// <summary>
	/// How many slots were already settled when this node began — so the slots from here
	/// on are exactly the ones an attempt at it could have written.
	/// </summary>
	public int Before(Node node)
	{
		return _before.TryGetValue(node, out var count) ? count : 0;
	}

	/// <summary>
	/// How many slots were settled once this node was done — so the slots from here on are
	/// the ones written after it, and nothing of its own is among them.
	/// </summary>
	public int After(Node node)
	{
		return _after.TryGetValue(node, out var count) ? count : 0;
	}

	/// <summary>
	/// The operand a left-factored alternative shares with its siblings, or null where it
	/// shares none.
	/// </summary>
	/// <remarks>
	/// What a <c>=&gt;</c> may name is what its own alternative captured, and after a fold
	/// part of that alternative is the head standing in front of the choice. Asking the tail
	/// alone would call the head's captures a sibling's and hand them over as optional.
	/// </remarks>
	public Node? SharedHead(Node node)
	{
		return _shared.TryGetValue(node, out var head) ? head : null;
	}

	/// <param name="buildsValue">Whether a rule has a value of its own rather than text.</param>
	/// <summary>Every slot that collects rather than holds.</summary>
	public IEnumerable<CaptureSlot> Sequences
	{
		get { return _slots.Where(static slot => slot.IsSequence); }
	}

	/// <param name="fold">
	/// The loop a left-recursive rule was rewritten into, if it was. Everything captured
	/// under it collects — text as well as values — because a fold step's <c>=&gt;</c> is
	/// applied once per iteration and needs that iteration's captures, not the last
	/// one's.
	/// </param>
	/// <param name="lifted">
	/// The body of a rule lifted out of an element (<see cref="RecognitionGraph.LiftedBody"/>), whose
	/// captures a call of it numbers where the call stands, as they were numbered before the lift.
	/// </param>
	public static CaptureLayout Of(
		Node body, Func<RuleSymbol, bool> buildsValue, Node? fold = null, Func<RuleSymbol, Node?>? lifted = null)
	{
		var layout = new CaptureLayout { _fold = fold, _lifted = lifted };

		layout.Walk(body, buildsValue, repeated: false, inFold: false);

		return layout;
	}

	Node? _fold;

	Func<RuleSymbol, Node?>? _lifted;

	/// <summary>
	/// Every node under one, and under every call of a rule lifted out of an element there: the
	/// nodes whose captures this layout numbers.
	/// </summary>
	public IEnumerable<Node> Through(Node node)
	{
		foreach (var one in NodeWalk.Descendants(node))
		{
			yield return one;

			if (one is Node.Call(var called, _) && _lifted?.Invoke(called) is { } inner)
				foreach (var deeper in Through(inner))
					yield return deeper;
		}
	}

	/// <param name="repeated">
	/// Whether a repetition that may run more than once encloses this node. What is
	/// captured under one is written once per iteration, which is a sequence rather than
	/// a value — §7.3, and the reason a bound of one does not count.
	/// </param>
	void Walk(Node node, Func<RuleSymbol, bool> buildsValue, bool repeated, bool inFold)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
		{
			DeepStack.Run(() =>
			{
				Walk(node, buildsValue, repeated, inFold);

				return true;
			});

			return;
		}

		switch (node)
		{
			case Node.Capture(var name, var captured):
			{
				var called = ValuedCall(captured, buildsValue);

				_slotOf[node] = _slots.Count;

				// Under a fold's loop a slot collects because the loop writes it once per step;
				// a repetition of the author's inside the step collects for the author as well,
				// and then the step is handed the sequence (§7.3), not one of it.
				_slots.Add(new CaptureSlot(
					_slots.Count, name, called,
					IsSequence: inFold || (repeated && called is not null),
					InFold: inFold && !(repeated && called is not null)));

				Walk(captured, buildsValue, repeated, inFold);
				break;
			}

			// The two nodes an attempt can be abandoned at, and so the two that need to
			// know where their slots start.
			case Node.Choice(var alternatives):

				_before[node] = _slots.Count;
				if (((Node.Choice)node).Selection is { } selection)
					_before[selection.Selector] = _slots.Count;

				foreach (var alternative in alternatives)
					Walk(alternative, buildsValue, repeated, inFold);

				break;

			// What its opener and its body capture is the rule's, in the order written; its role pattern
			// captures nothing.
			case Node.Block block:
				Walk(block.Opener, buildsValue, repeated, inFold);
				Walk(block.Body, buildsValue, repeated, inFold);
				break;

			case Node.Repeat(var body, _, var max):

				_before[node] = _slots.Count;

				Walk(
					body, buildsValue, repeated || max != 1 && !ReferenceEquals(node, _fold),
					inFold || ReferenceEquals(node, _fold));

				_after[node] = _slots.Count;
				break;

			case Node.Sequence(var nodes):
			{
				// Where a left-factored alternative starts, which is the head it shares and
				// not the tail that tells it from its siblings. The `=>` on a tail may name
				// what the head captured, so the range it is given has to begin here.
				var start = _slots.Count;

				foreach (var child in nodes)
					Walk(child, buildsValue, repeated, inFold);

				// The residue may be committed — wrapped in an atomic group where coming
				// back to it could never change the parse — and is the same residue.
				var residue = nodes[^1] is Node.Atomic(var committed) ? committed : nodes[^1];

				if (nodes.Count > 1 && residue is Node.Choice(var behind))
				{
					var head = nodes.Count == 2 ? nodes[0] : new Node.Sequence([.. nodes.Take(nodes.Count - 1)]);

					foreach (var one in behind)
						if (one is Node.Construct)
						{
							_before[one] = start;
							_shared[one] = head;
						}
				}

				break;
			}

			case Node.Atomic(var body):

				Walk(body, buildsValue, repeated, inFold);
				break;

			case Node.Marked(var marked, _):

				Walk(marked, buildsValue, repeated, inFold);
				break;

			// A guard is not a slot, but it needs a place in the numbering all the same:
			// what it may look at is what was captured before it, and "before" is this.
			case Node.Guard:

				_before[node] = _slots.Count;
				break;

			// An alternative that builds needs its own range: what its `=>` may name is
			// what that alternative captured, not what a sibling did.
			case Node.Construct(var built, _):

				_before[node] = _slots.Count;

				Walk(built, buildsValue, repeated, inFold);

				_after[node] = _slots.Count;
				break;

			// A binding is no capture and makes no member, but it is kept where captures are: a
			// slot of its own, numbered after every capture so that the captures' numbering is
			// what it would be without it. What is captured inside its body is the rule's as
			// it would be without the binding.
			case Node.Bind(var binding, var bound, _):

				if (!_bindings.Contains(binding))
					_bindings.Add(binding);

				Walk(bound, buildsValue, repeated, inFold);
				break;

			// A repetition, as above, whose bounds are read while parsing: any of them may be
			// more than one, so what is captured under it is written once per turn.
			case Node.Counted(var body, _, _):

				_before[node] = _slots.Count;

				Walk(body, buildsValue, repeated: true, inFold);

				_after[node] = _slots.Count;
				break;

			// A rule lifted out of an element keeps its captures in this rule's slots, numbered where
			// it is called as they were where it stood.
			case Node.Call(var called, _) when _lifted?.Invoke(called) is { } inner:

				_before[node] = _slots.Count;

				Walk(inner, buildsValue, repeated, inFold);

				_after[node] = _slots.Count;
				break;

			// A lookahead consumes nothing and is compiled as a separate machine, with its
			// captures stripped: there is no slot of this rule's for it to write.
			default:
				break;
		}
	}

	/// <summary>
	/// The rule whose value a capture of this node holds, or null where what it holds is text: a
	/// call of a rule that builds a value, and a positive lookahead at one, which produces that
	/// value without moving the input (§3.4).
	/// </summary>
	public static RuleSymbol? ValuedCall(Node captured, Func<RuleSymbol, bool> buildsValue)
	{
		return captured switch
		{
			Node.Call(var rule, _) when buildsValue(rule)                       => rule,
			Node.Lookahead(true, Node.Call(var rule, _)) when buildsValue(rule) => rule,
			_                                                                   => null,
		};
	}

	/// <summary>The rule's bindings, each once, in the order they are first written.</summary>
	readonly List<TextBinding> _bindings = [];

	/// <summary>The rule's bindings, in the order of their slots.</summary>
	public IReadOnlyList<TextBinding> Bindings => _bindings;

	/// <summary>
	/// The slot a binding is kept in: one per binding, however many places bind it, after
	/// the slots of every capture. -1 where the body binds no such thing.
	/// </summary>
	/// <remarks>
	/// One binding written on routes that exclude each other is one slot, which a reference
	/// after them reads whichever route bound it.
	/// </remarks>
	public int SlotOf(TextBinding binding)
	{
		var index = _bindings.IndexOf(binding);

		return index < 0 ? -1 : _slots.Count + index;
	}

	/// <summary>Whether a slot of this layout is a binding's rather than a capture's.</summary>
	public bool IsBinding(int slot)
	{
		return slot >= _slots.Count && slot < _slots.Count + _bindings.Count;
	}
}

/// <summary>
/// One member of a rule's result: a capture name, and the slots that can fill it.
/// </summary>
/// <remarks>
/// More than one slot when the same name is captured in more than one alternative —
/// <c>(a: X | a: Y)</c> is one member filled from whichever alternative matched.
/// </remarks>
sealed record ResultMember(
	string Name, RuleSymbol? Rule, bool IsSequence, bool IsOptional, IReadOnlyList<int> Slots)
{
	/// <summary>
	/// The other captures whose slots this member gathers, in the order they were read:
	/// operands of one repetition joining a sequence result (§4.1 case 2). Empty for a
	/// member that is one capture's.
	/// </summary>
	public IReadOnlyList<string> Joins { get; init; } = [];

	/// <summary>
	/// The type the member holds where its slots hold values of different types — the
	/// sequence's element — or null where it holds what <see cref="Rule"/> builds.
	/// </summary>
	public string? Element { get; init; }

	/// <summary>
	/// Whether the member holds the trivia a joined string read where it stands (§4.1 case 4): its text. Over tokens it is the
	/// input between the token before it and the token after it, which the lexer skipped.
	/// </summary>
	public bool Seam { get; init; }

	/// <summary>
	/// Whether the member holds a piece of a joined string that can read nothing, for the seam after it (§4.1 case 4): over
	/// tokens its text is the input after the piece's last token, and nothing where the piece read none, since a seam there
	/// stands where the seam before the piece did. Over characters the seam's own text is the text, and this is empty.
	/// </summary>
	public bool Trails { get; init; }

	/// <summary>Whether a slot of this name is one of this member's.</summary>
	public bool Takes(string capture)
	{
		return capture == Name || Joins.Contains(capture);
	}
}

/// <summary>
/// Where a rule normalization made of a marked repetition was lifted from (§8.2).
/// </summary>
/// <param name="Parent">The rule whose body held the repetition, and now holds the call.</param>
/// <param name="Origin">The rule the author wrote it in, which every name the user sees is.</param>
/// <param name="Transparent">
/// Whether it stood in the other one's element, so that what it captures is that rule's, in its
/// slots; one lifted out of a synchronization captures nothing anything reads.
/// </param>
sealed record Lift(RuleSymbol Parent, RuleSymbol Origin, bool Transparent);

/// <summary>
/// What a repetition marked <c>recover</c> was told (§8.2): where to resume after a
/// broken element, and how to turn it into one of the sequence.
/// </summary>
sealed record Recovery(Node Sync, string? Factory)
{
	public bool YieldStep { get; init; }

	/// <summary>
	/// The language that reads the factory, so that what it asks for is what the factory names:
	/// not a spelling inside a string or a comment, and an identifier written with an <c>@</c>
	/// or a Unicode escape is the name it spells. One that reads nothing where the grammar has none.
	/// </summary>
	public required ITargetLanguage Language { get; init; }

	/// <summary>Where the grammar wrote the <c>recover</c>, for what is said about it.</summary>
	public Parsing.Location At { get; init; }

	/// <summary>
	/// The names §8.2 supplies to a failure factory, in the order it takes them.
	/// </summary>
	/// <remarks>
	/// Supplied rather than captured: a broken element captured nothing, so everything the
	/// factory can be told about it is known here and nowhere else.
	/// </remarks>
	public static IReadOnlyList<string> Supplied => SuppliedNames.All;

	/// <summary>
	/// Which of <see cref="Supplied"/> this factory asked for, in that order.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Read out of the C# rather than declared, because §8.2 matches by name and §8.2 also
	/// says counting lines is done only when a name that needs it was asked for. A
	/// parameter nobody named would be a scan of the input per rejected element, paid for
	/// nothing.
	/// </para>
	/// <para>
	/// The search is a whole-word one over the text, so it over-approximates: <c>line</c>
	/// inside a string literal counts as having been asked for. That direction is the safe
	/// one — a name that was written is always found, and a name that was not costs an
	/// unused parameter. Reading it exactly would mean lexing C# here, which is the host's
	/// job and not this half's.
	/// </para>
	/// </remarks>
	public IReadOnlyList<string> Asks
	{
		get
		{
			if (Factory is not { } factory)
				return [];

			var asked = new List<string>();
			var free  = Language.NamesUsed(factory);

			foreach (var name in Supplied)
				if (free is not null ? free.Contains(name) : Language.Spells(factory, name, NameSearch.Word))
					asked.Add(name);

			return asked;
		}
	}

	/// <summary>
	/// Whether a rejected element must be told what would have fit where it stopped: its
	/// factory asks for that or for the message that says it, or there is no factory and
	/// the hook it reports on is handed the message.
	/// </summary>
	public bool Explains
	{
		get
		{
			if (Factory is null)
				return true;

			var asked = Asks;

			return asked.Contains("parserMessage") || asked.Contains("parserExpected");
		}
	}

	/// <summary>
	/// Whether a rejected element must be told a line and a column: where it began, or where
	/// it stopped.
	/// </summary>
	/// <remarks>
	/// A recovery without a factory always does: the hook it reports on takes the line and
	/// the column whether or not anybody implements it.
	/// </remarks>
	public bool Locates
	{
		get
		{
			if (Factory is null)
				return true;

			var asked = Asks;

			return asked.Contains("parserLine") || asked.Contains("parserColumn") ||
				asked.Contains("parserFailureLine") || asked.Contains("parserFailureColumn");
		}
	}

	/// <summary>
	/// Whether a rejected element is given a message: its factory asks for one, or there is no
	/// factory and the hook it reports on is handed one.
	/// </summary>
	/// <remarks>
	/// The message says where reading stopped as a line and a column, which counts lines as
	/// <see cref="Locates"/> does. Not part of it, because over bytes the message counts a byte a
	/// column where a name a factory is handed may not (GRAM4026).
	/// </remarks>
	public bool Words => Factory is null || Asks.Contains("parserMessage");
}

/// <summary>
/// What a left-recursive rule became: the loop of its tails, and which capture of each
/// tail is the value built so far (§4.3).
/// </summary>
/// <remarks>
/// The loop is an ordinary repetition and compiles as one. It is named here for the two
/// things that must know it is not the author's: a capture under it is written once per
/// fold step and consumed there, so it is a value and not a sequence; and the
/// alternatives under it take the accumulator as their first argument.
/// </remarks>
sealed record Fold(Node Loop, IReadOnlyDictionary<Node, string> Accumulators)
{
	/// <summary>
	/// The alternatives a rule offers — the bases and the fold steps once it has been
	/// rewritten, and the plain ones when it has not.
	/// </summary>
	public static IReadOnlyList<Node> Of(Node body, Fold? fold)
	{
		if (fold is null)
		{
			if (body is not Node.Choice(var alternatives))
				return Shared(body) ?? [body];

			var offered = new List<Node>();

			foreach (var alternative in alternatives)
				offered.AddRange(Shared(alternative) ?? [alternative]);

			return offered;
		}

		var steps = new List<Node>();

		// The rewrite made the body a sequence of the bases and the loop over the tails.
		foreach (var part in ((Node.Sequence)body).Nodes)
			steps.AddRange(Of(part is Node.Repeat(var repeated, _, _) ? repeated : part, null));

		return steps;
	}

	/// <summary>
	/// The alternatives behind a head the compiler folded out of them, or null where this is
	/// not one.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Left-factoring reads a shared leading operand once and puts what followed it in each
	/// alternative behind it, so an alternative of the rule ends up inside a sequence rather
	/// than at the top of the body. What is offered has to follow it there: these are still
	/// the rule's alternatives, and a <c>=&gt;</c> on one still builds the rule's value.
	/// </para>
	/// <para>
	/// The shape says so by itself and needs no marker. A construction is refused anywhere
	/// but on an alternative of the rule, and that is checked before anything is folded — so
	/// a choice of constructions sitting at the end of a sequence is not something an author
	/// can have written. Where a fold moved no construction there is nothing to find here,
	/// and nothing needs one.
	/// </para>
	/// </remarks>
	static IReadOnlyList<Node>? Shared(Node alternative)
	{
		if (alternative is not Node.Sequence(var parts) || parts.Count == 0)
			return null;

		// A committed residue — wrapped in an atomic group where coming back to it could
		// never change the parse — offers the same alternatives. As unwritable by hand as
		// the bare shape: a construction inside braces is refused before anything folds.
		var last = parts[^1] is Node.Atomic(var committed) ? committed : parts[^1];

		if (last is not Node.Choice(var behind))
			return null;

		foreach (var one in behind)
			if (one is not Node.Construct)
				return null;

		return behind;
	}
}
