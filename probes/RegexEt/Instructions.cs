using System;
using System.Collections.Generic;

namespace RegexEt;

// The matcher's program: a backtracking machine's instructions, which the emitter turns into
// one expression tree, a label per instruction. Nothing interprets them.

public enum Op
{
	Set,            // one character of Set; Rtl reads leftwards
	CharLoop,       // a run of Set, Min..Max, greedy or Lazy, given back one at a time
	Split,          // try A, and B when that fails
	Jump,           // go to A
	Memo,           // A: the visited table's row; a (row, position) seen before has failed
	RegPos,         // registers[A] = position
	EmptyExit,      // leave a loop at B when its turn read nothing: position == registers[A]
	CountInit,      // registers[A] = 0, registers[A + 1] = -1
	CountBranch,    // the head of a counted loop: count in A, mark in A + 1, body B, exit C
	CloseCapture,   // group slot A from registers[B] to here
	BarrierStart,   // atomic, look or condition: registers[A] = stack height; B: where a failed body goes
	BarrierEnd,
	ReferenceCondition, // group slot A has no capture: go to B
	Anchor,
	BackReference,  // the text of group slot A again
	Match,
}

public enum BarrierKind
{
	Atomic,
	Look,
	NegativeLook,
	Condition,
}

public sealed class Instruction(Op op)
{
	public Op          Op      { get; } = op;
	public int         A       { get; set; }
	public int         B       { get; set; }
	public int         C       { get; set; }
	public int         Min     { get; set; }
	public int         Max     { get; set; }
	public bool        Lazy    { get; set; }
	public bool        Rtl     { get; set; }
	public bool        Flag    { get; set; }
	public bool        Possessive { get; set; }
	public CharSet?    Set     { get; set; }
	public AnchorKind  Anchor  { get; set; }
	public BarrierKind Barrier { get; set; }
}

public sealed class MatcherProgram
{
	public List<Instruction> Code          { get; } = [];
	public int               Registers     { get; set; }
	public int               MemoRows      { get; set; }
	public int               Slots         { get; set; }
	public ulong[]?          FirstChars    { get; set; }
	public bool              AnchoredStart { get; set; }
	public bool              LineStart     { get; set; }

	// Where a match can be looked for faster than by its first character: a literal prefix, or
	// one set at a fixed distance from the start.
	public string?           Prefix        { get; set; }
	public ulong[]?          FixedSet      { get; set; }
	public int               FixedOffset   { get; set; }

	// A leading greedy run that keeps what it reads: a start inside the run it read fails the
	// way the run's own start did, so the next start is where it ended. -1 when there is none.
	public int               SkipRegister  { get; set; } = -1;

	// The first of the three registers of each run that remembers what it read (CharLoop.Flag).
	public List<int>         RunCaches     { get; } = [];
}

public sealed class MatcherCompiler
{
	readonly MatcherProgram       _program = new();
	readonly Dictionary<int, int> _slotOf;
	readonly bool                 _memo;

	// Greedy runs of one set that never gain by giving a character back: what must follow them
	// cannot begin with one of theirs, or nothing follows them at all.
	readonly HashSet<LoopNode>    _possessive = [];

	MatcherCompiler(Dictionary<int, int> slotOf, bool memo)
	{
		_slotOf = slotOf;
		_memo   = memo;
	}

	// The visited table is exact when what follows a (place, position) depends on nothing
	// else: no back references, no group conditions, no balancing groups.
	static bool MemoIsExact(Node node)
	{
		switch (node)
		{
			case BackReferenceNode:
			case ReferenceConditionNode:
				return false;
			case CaptureNode capture:
				return capture.Uncapture < 0 && MemoIsExact(capture.Body);
			case ConcatNode concat:
				return Array.TrueForAll(concat.Items, MemoIsExact);
			case AlternateNode alternate:
				return Array.TrueForAll(alternate.Items, MemoIsExact);
			case LoopNode loop:
				return MemoIsExact(loop.Body);
			case AtomicNode atomic:
				return MemoIsExact(atomic.Body);
			case LookNode look:
				return MemoIsExact(look.Body);
			case ExpressionConditionNode condition:
				return MemoIsExact(condition.Test) && MemoIsExact(condition.Yes) && MemoIsExact(condition.No);
			default:
				return true;
		}
	}

	public static MatcherProgram Compile(ResolvedPattern pattern)
	{
		var slotOf = new Dictionary<int, int>();

		for (var i = 0; i < pattern.GroupNumbers.Length; i++)
			slotOf[pattern.GroupNumbers[i]] = i;

		var compiler = new MatcherCompiler(slotOf, MemoIsExact(pattern.Root));

		compiler._program.Slots = pattern.GroupNumbers.Length;
		compiler.Mark(pattern.Root, (new ulong[1024], false));
		compiler.Emit(pattern.Root, false, compiler._memo);
		compiler.Add(Op.Match);

		var (first, nullable) = First(pattern.Root);

		if (!nullable)
			compiler._program.FirstChars = first;

		compiler._program.AnchoredStart = StartsAnchored(pattern.Root);
		compiler._program.LineStart     = StartsWith(pattern.Root, AnchorKind.Bol);

		var prefix = new List<ulong[]>();

		FixedPrefix(pattern.Root, prefix);
		compiler.ChooseSearch(prefix);

		var head = compiler._program.Code[0];

		if (compiler._memo && head.Op == Op.CharLoop && head.Possessive && head.Max == int.MaxValue && !head.Rtl)
		{
			compiler._program.SkipRegister = compiler.NewRegisters(1);
			head.C                         = compiler._program.SkipRegister;
		}

		return compiler._program;
	}

	// The sets of the characters at offsets 0, 1, … for as long as every match has one there.
	// Returns false where the fixed part ends.
	static bool FixedPrefix(Node node, List<ulong[]> sets)
	{
		switch (node)
		{
			case SetNode set:
				sets.Add(set.Set.Bits);
				return true;
			case EmptyNode:
			case AnchorNode:
			case LookNode:
				return true;
			case ConcatNode concat:
				foreach (var item in concat.Items)
				{
					if (!FixedPrefix(item, sets))
						return false;
				}

				return true;
			case CaptureNode capture:
				return FixedPrefix(capture.Body, sets);
			case AtomicNode atomic:
				return FixedPrefix(atomic.Body, sets);
			case LoopNode { Body: SetNode run } loop:
				for (var i = 0; i < Math.Min(loop.Min, 64); i++)
					sets.Add(run.Set.Bits);

				return loop.Min == loop.Max;
			default:
				return false;
		}
	}

	static int Count(ulong[] bits)
	{
		var count = 0;

		foreach (var word in bits)
			count += System.Numerics.BitOperations.PopCount(word);

		return count;
	}

	void ChooseSearch(List<ulong[]> sets)
	{
		var literal = new System.Text.StringBuilder();

		foreach (var set in sets)
		{
			if (Count(set) != 1)
				break;

			for (var w = 0; w < set.Length; w++)
			{
				if (set[w] != 0)
				{
					literal.Append((char)(w * 64 + System.Numerics.BitOperations.TrailingZeroCount(set[w])));
					break;
				}
			}
		}

		if (literal.Length >= 2)
		{
			_program.Prefix = literal.ToString();

			return;
		}

		// The rarest set at a fixed distance, if it is much rarer than the first.
		var best = -1;

		for (var i = 0; i < sets.Count; i++)
		{
			if (best < 0 || Count(sets[i]) < Count(sets[best]))
				best = i;
		}

		if (best > 0 && Count(sets[best]) <= 4 && Count(sets[best]) * 8 <= Count(sets[0]))
		{
			_program.FixedSet    = sets[best];
			_program.FixedOffset = best;
		}
	}

	static bool StartsWith(Node node, AnchorKind kind)
	{
		switch (node)
		{
			case AnchorNode anchor:
				return anchor.Kind == kind;
			case ConcatNode concat:
				return concat.Items.Length > 0 && StartsWith(concat.Items[0], kind);
			case CaptureNode capture:
				return StartsWith(capture.Body, kind);
			case AtomicNode atomic:
				return StartsWith(atomic.Body, kind);
			default:
				return false;
		}
	}

	static bool StartsAnchored(Node node)
	{
		switch (node)
		{
			case AnchorNode anchor:
				return anchor.Kind == AnchorKind.Beginning;
			case ConcatNode concat:
				return concat.Items.Length > 0 && StartsAnchored(concat.Items[0]);
			case CaptureNode capture:
				return StartsAnchored(capture.Body);
			case AtomicNode atomic:
				return StartsAnchored(atomic.Body);
			default:
				return false;
		}
	}

	Instruction Add(Op op)
	{
		var instruction = new Instruction(op);

		_program.Code.Add(instruction);

		return instruction;
	}

	int Here => _program.Code.Count;

	int NewRegisters(int count)
	{
		var register = _program.Registers;

		_program.Registers += count;

		return register;
	}

	void AddMemo(bool memo)
	{
		if (memo)
			Add(Op.Memo).A = _program.MemoRows++;
	}

	static bool Nullable(Node node)
	{
		switch (node)
		{
			case SetNode:
				return false;
			case ConcatNode concat:
				return Array.TrueForAll(concat.Items, Nullable);
			case AlternateNode alternate:
				return Array.Exists(alternate.Items, Nullable);
			case LoopNode loop:
				return loop.Min == 0 || Nullable(loop.Body);
			case CaptureNode capture:
				return Nullable(capture.Body);
			case AtomicNode atomic:
				return Nullable(atomic.Body);
			default:
				return true;
		}
	}

	// The characters a match can begin with, and whether it can be empty; null is "any".
	static (ulong[]? Bits, bool Nullable) First(Node node)
	{
		switch (node)
		{
			case SetNode set:
				return ((ulong[])set.Set.Bits.Clone(), false);
			case EmptyNode:
			case AnchorNode:
			case LookNode:
				return (new ulong[1024], true);
			case ConcatNode concat:
				var bits = new ulong[1024];

				foreach (var item in concat.Items)
				{
					var (itemBits, itemNullable) = First(item);

					if (itemBits == null)
						return (null, true);

					for (var i = 0; i < bits.Length; i++)
						bits[i] |= itemBits[i];

					if (!itemNullable)
						return (bits, false);
				}

				return (bits, true);
			case AlternateNode alternate:
				var union    = new ulong[1024];
				var nullable = false;

				foreach (var item in alternate.Items)
				{
					var (itemBits, itemNullable) = First(item);

					if (itemBits == null)
						return (null, true);

					for (var i = 0; i < union.Length; i++)
						union[i] |= itemBits[i];

					nullable |= itemNullable;
				}

				return (union, nullable);
			case LoopNode loop:
				var (loopBits, loopNullable) = First(loop.Body);

				return (loopBits, loop.Min == 0 || loopNullable);
			case CaptureNode capture:
				return First(capture.Body);
			case AtomicNode atomic:
				return First(atomic.Body);
			default:
				return (null, true);
		}
	}

	static int Size(Node node)
	{
		switch (node)
		{
			case ConcatNode concat:
				var sum = 0;

				foreach (var item in concat.Items)
					sum += Size(item);

				return sum;
			case AlternateNode alternate:
				var total = alternate.Items.Length;

				foreach (var item in alternate.Items)
					total += Size(item);

				return total;
			case LoopNode loop:
				return 4 + Size(loop.Body);
			case CaptureNode capture:
				return 2 + Size(capture.Body);
			default:
				return 1;
		}
	}

	void Emit(Node node, bool rtl, bool memo)
	{
		switch (node)
		{
			case EmptyNode:
				return;
			case SetNode set:
				var instruction = Add(Op.Set);

				instruction.Set = set.Set;
				instruction.Rtl = rtl;

				return;
			case ConcatNode concat:
				if (rtl)
				{
					for (var i = concat.Items.Length - 1; i >= 0; i--)
						Emit(concat.Items[i], rtl, memo);
				}
				else
				{
					foreach (var item in concat.Items)
						Emit(item, rtl, memo);
				}

				return;
			case AlternateNode alternate:
				EmitAlternate(alternate.Items, rtl, memo);
				return;
			case LoopNode loop:
				EmitLoop(loop, rtl, memo);
				return;
			case CaptureNode capture:
				if (capture.Uncapture >= 0)
					throw new NotSupportedException("Balancing groups are not compiled.");

				var register = NewRegisters(1);

				Add(Op.RegPos).A = register;
				Emit(capture.Body, rtl, memo);

				var close = Add(Op.CloseCapture);

				close.A   = _slotOf[capture.Number];
				close.B   = register;
				close.Rtl = rtl;

				return;
			case AtomicNode atomic:
				EmitBarrier(BarrierKind.Atomic, atomic.Body, rtl, rtl);
				return;
			case LookNode look:
				EmitBarrier(look.Negative ? BarrierKind.NegativeLook : BarrierKind.Look, look.Body, look.Behind, rtl);
				return;
			case AnchorNode anchor:
				Add(Op.Anchor).Anchor = anchor.Kind;
				return;
			case BackReferenceNode reference:
				var backReference = Add(Op.BackReference);

				backReference.A    = _slotOf[reference.Number];
				backReference.Flag = reference.IgnoreCase;
				backReference.Rtl  = rtl;

				return;
			case ReferenceConditionNode condition:
				var test = Add(Op.ReferenceCondition);

				test.A = _slotOf[condition.Number];
				Emit(condition.Yes, rtl, memo);

				var skip = Add(Op.Jump);

				test.B = Here;
				Emit(condition.No, rtl, memo);
				skip.A = Here;

				return;
			case ExpressionConditionNode expression:
				var conditionRegister = NewRegisters(1);
				var start             = Add(Op.BarrierStart);

				start.A       = conditionRegister;
				start.Barrier = BarrierKind.Condition;
				Emit(expression.Test, rtl, false);

				var end = Add(Op.BarrierEnd);

				end.A       = conditionRegister;
				end.Barrier = BarrierKind.Condition;
				Emit(expression.Yes, rtl, memo);

				var over = Add(Op.Jump);

				start.B = Here;
				Emit(expression.No, rtl, memo);
				over.A = Here;

				return;
			default:
				throw new InvalidOperationException(node.GetType().Name);
		}
	}

	// What must come next, as the characters it can begin with; null where that is not known,
	// Nullable where it may be nothing at all. The end of the pattern is (empty, false).
	static (ulong[]? Bits, bool Nullable) Then((ulong[]? Bits, bool Nullable) first, (ulong[]? Bits, bool Nullable) after)
	{
		if (first.Bits == null)
			return (null, true);

		if (!first.Nullable)
			return first;

		// Something that may read nothing, before the end of the pattern: a look or an anchor in
		// it can say no to a run's end and yes to an earlier one, so what follows is not known.
		if (after.Bits != null && IsEmpty(after.Bits) && !after.Nullable)
			return (null, true);

		if (after.Bits == null)
			return (null, true);

		var union = (ulong[])first.Bits.Clone();

		for (var i = 0; i < union.Length; i++)
			union[i] |= after.Bits[i];

		return (union, after.Nullable);
	}

	void Mark(Node node, (ulong[]? Bits, bool Nullable) follow)
	{
		switch (node)
		{
			case ConcatNode concat:
				for (var i = concat.Items.Length - 1; i >= 0; i--)
				{
					Mark(concat.Items[i], follow);
					follow = Then(First(concat.Items[i]), follow);
				}

				return;
			case AlternateNode alternate:
				foreach (var item in alternate.Items)
					Mark(item, follow);

				return;
			case LoopNode loop:
				if (loop.Body is SetNode run)
				{
					if (!loop.Lazy && follow.Bits != null && !follow.Nullable && Disjoint(follow.Bits, run.Set.Bits))
						_possessive.Add(loop);

					return;
				}

				// After a turn comes another turn or what follows the loop.
				var body = First(loop.Body);

				if (body.Nullable || body.Bits == null || follow.Bits == null)
					Mark(loop.Body, (null, true));
				else
					Mark(loop.Body, (Union(body.Bits, follow.Bits), follow.Nullable));

				return;
			case CaptureNode capture:
				Mark(capture.Body, follow);
				return;
			case AtomicNode atomic:
				Mark(atomic.Body, follow);
				return;
			case LookNode look:
				// A look's body ends in the look's answer: nothing after it can need a character back.
				if (!look.Behind)
					Mark(look.Body, (new ulong[1024], false));

				return;
			case ReferenceConditionNode condition:
				Mark(condition.Yes, follow);
				Mark(condition.No, follow);
				return;
			case ExpressionConditionNode expression:
				Mark(expression.Test, (new ulong[1024], false));
				Mark(expression.Yes, follow);
				Mark(expression.No, follow);
				return;
		}
	}

	static bool IsEmpty(ulong[] bits)
	{
		return Array.TrueForAll(bits, word => word == 0);
	}

	static ulong[] Union(ulong[] a, ulong[] b)
	{
		var union = (ulong[])a.Clone();

		for (var i = 0; i < union.Length; i++)
			union[i] |= b[i];

		return union;
	}

	static bool Disjoint(ulong[] a, ulong[] b)
	{
		for (var i = 0; i < a.Length; i++)
		{
			if ((a[i] & b[i]) != 0)
				return false;
		}

		return true;
	}

	void EmitBarrier(BarrierKind kind, Node body, bool bodyRtl, bool rtl)
	{
		_ = rtl;

		var register = NewRegisters(1);
		var start    = Add(Op.BarrierStart);

		start.A       = register;
		start.Barrier = kind;
		Emit(body, bodyRtl, false);

		var end = Add(Op.BarrierEnd);

		end.A       = register;
		end.Barrier = kind;
		start.B     = Here;
	}

	void EmitAlternate(Node[] items, bool rtl, bool memo)
	{
		var jumps = new List<Instruction>();

		for (var i = 0; i < items.Length - 1; i++)
		{
			AddMemo(memo);

			var split = Add(Op.Split);

			split.A = Here;
			Emit(items[i], rtl, memo);
			jumps.Add(Add(Op.Jump));
			split.B = Here;
		}

		Emit(items[items.Length - 1], rtl, memo);

		foreach (var jump in jumps)
			jump.A = Here;
	}

	void EmitLoop(LoopNode loop, bool rtl, bool memo)
	{
		if (loop.Max == 0)
			return;

		if (loop.Body is SetNode single)
		{
			var run = Add(Op.CharLoop);

			run.Set        = single.Set;
			run.Min        = loop.Min;
			run.Max        = loop.Max;
			run.Lazy       = loop.Lazy;
			run.Rtl        = rtl;
			run.Possessive = !rtl && _possessive.Contains(loop);

			// A run that gives back, where the visited table is exact, remembers the run it read
			// last and how far down its ends have been tried: a later entry into the same run
			// reads nothing again and tries only the ends not yet tried (registers B..B+2).
			if (memo && !rtl && !run.Lazy && !run.Possessive && run.Max == int.MaxValue)
			{
				run.B    = NewRegisters(3);
				run.Flag = true;
				_program.RunCaches.Add(run.B);
			}

			AddMemo(memo);

			return;
		}

		if (loop.Min == 1 && loop.Max == 1)
		{
			Emit(loop.Body, rtl, memo);

			return;
		}

		var nullable = Nullable(loop.Body);
		var small    = Size(loop.Body) * Math.Max(loop.Min, loop.Max == int.MaxValue ? loop.Min : loop.Max) <= 400;

		if (!nullable && small && (loop.Max != int.MaxValue || loop.Min > 1))
		{
			for (var i = 0; i < loop.Min; i++)
				Emit(loop.Body, rtl, memo);

			if (loop.Max == int.MaxValue)
			{
				EmitStar(loop.Body, loop.Lazy, rtl, memo, nullable: false);

				return;
			}

			var exits = new List<Instruction>();

			for (var i = loop.Min; i < loop.Max; i++)
			{
				AddMemo(memo);

				var split = Add(Op.Split);

				if (loop.Lazy)
				{
					exits.Add(split);
					split.B = Here;
				}
				else
				{
					split.A = Here;
					exits.Add(split);
				}

				Emit(loop.Body, rtl, memo);
			}

			foreach (var split in exits)
			{
				if (loop.Lazy)
					split.A = Here;
				else
					split.B = Here;
			}

			return;
		}

		if (loop.Min == 0 && loop.Max == int.MaxValue)
		{
			EmitStar(loop.Body, loop.Lazy, rtl, memo, nullable);

			return;
		}

		if (loop.Min == 1 && loop.Max == int.MaxValue)
		{
			var mark  = nullable ? NewRegisters(1) : -1;
			var top   = Here;

			if (nullable)
				Add(Op.RegPos).A = mark;

			Emit(loop.Body, rtl, memo && !nullable);

			var empty = nullable ? Add(Op.EmptyExit) : null;

			if (empty != null)
				empty.A = mark;

			AddMemo(memo);

			var split = Add(Op.Split);

			if (loop.Lazy)
			{
				split.A = Here;
				split.B = top;
			}
			else
			{
				split.A = top;
				split.B = Here;
			}

			if (empty != null)
				empty.B = Here;

			return;
		}

		// A counted loop the program cannot spell out: a counter and the mark of the last turn.
		var registers = NewRegisters(2);

		Add(Op.CountInit).A = registers;

		var head   = Add(Op.CountBranch);
		var headAt = Here - 1;

		head.A    = registers;
		head.Min  = loop.Min;
		head.Max  = loop.Max;
		head.Lazy = loop.Lazy;
		head.B    = Here;
		Emit(loop.Body, rtl, false);
		Add(Op.Jump).A = headAt;
		head.C = Here;
	}

	void EmitStar(Node body, bool lazy, bool rtl, bool memo, bool nullable)
	{
		var mark = nullable ? NewRegisters(1) : -1;
		var top  = Here;

		AddMemo(memo);

		var split = Add(Op.Split);
		var start = Here;

		if (nullable)
			Add(Op.RegPos).A = mark;

		Emit(body, rtl, memo && !nullable);

		var empty = nullable ? Add(Op.EmptyExit) : null;

		if (empty != null)
			empty.A = mark;

		Add(Op.Jump).A = top;

		if (lazy)
		{
			split.A = Here;
			split.B = start;
		}
		else
		{
			split.A = start;
			split.B = Here;
		}

		if (empty != null)
			empty.B = Here;
	}
}
