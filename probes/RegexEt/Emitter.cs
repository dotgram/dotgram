using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace RegexEt;

public delegate int Matcher(string text, int startat, int[] captures, Runner runner);

// What a compiled matcher needs at run time, kept between calls on one thread.
public sealed class Runner
{
	public int[]    Stack     = new int[192];
	public int[]    Registers = [];
	public ulong[]? Memo;
	public long     Budget    = long.MaxValue;
	public long     Steps;

	public static int[] Grow(Runner runner, int[] stack)
	{
		Array.Resize(ref stack, stack.Length * 2);
		runner.Stack = stack;

		return stack;
	}

	// The visited table, made only once a search has backtracked enough to need it.
	public static ulong[]? AllocateMemo(int rows, int length)
	{
		var bits = (long)rows * (length + 1);

		if (bits > 512L * 1024 * 1024)
			return null;

		return new ulong[(bits + 63) >> 6];
	}

	// An atomic group or a look ahead has succeeded: the choices it left are dropped, the
	// entries that put captures and registers back are kept.
	public static int Cut(int[] stack, int barrier, int sp)
	{
		var to = barrier;

		for (var from = barrier + 3; from < sp; from += 3)
		{
			if (stack[from] == -1 || stack[from] == -2)
			{
				stack[to]     = stack[from];
				stack[to + 1] = stack[from + 1];
				stack[to + 2] = stack[from + 2];
				to += 3;
			}
		}

		return to;
	}

	// A negative look's body has matched: everything it did is undone, the barrier with it.
	public static int Unwind(int[] stack, int barrier, int sp, int[] captures, int[] registers)
	{
		while (sp > barrier + 3)
		{
			sp -= 3;

			if (stack[sp] == -1)
				captures[stack[sp + 1]] = stack[sp + 2];
			else if (stack[sp] == -2)
				registers[stack[sp + 1]] = stack[sp + 2];
		}

		return barrier;
	}

	public static void Clear(int[] captures)
	{
		Array.Fill(captures, -1);
	}

	public static bool IsBoundary(string text, int pos)
	{
		var before = pos > 0 && CharClasses.IsBoundaryWord(text[pos - 1]);
		var after  = pos < text.Length && CharClasses.IsBoundaryWord(text[pos]);

		return before != after;
	}

	public static int BackReference(string text, int pos, int start, int end, bool ignoreCase, bool rtl)
	{
		var length = end - start;

		if (rtl)
		{
			if (pos - length < 0)
				return -1;

			for (var i = 0; i < length; i++)
			{
				var a = text[start + i];
				var b = text[pos - length + i];

				if (a != b && !(ignoreCase && CaseEquivalence.Equal(a, b)))
					return -1;
			}

			return pos - length;
		}

		if (pos + length > text.Length)
			return -1;

		for (var i = 0; i < length; i++)
		{
			var a = text[start + i];
			var b = text[pos + i];

			if (a != b && !(ignoreCase && CaseEquivalence.Equal(a, b)))
				return -1;
		}

		return pos + length;
	}

	public static int NextCandidate(string text, int start, SearchValues<char> values)
	{
		var index = text.AsSpan(start).IndexOfAny(values);

		return index < 0 ? -1 : start + index;
	}

	public static int NextCandidateBits(string text, int start, ulong[] bits)
	{
		for (var i = start; i < text.Length; i++)
		{
			var c = text[i];

			if ((bits[c >> 6] & (1UL << c)) != 0)
				return i;
		}

		return -1;
	}
}

public sealed class BudgetExceededException() : Exception("The step budget of the match is spent.");

// Turns a program into one expression tree: a label per instruction, a stack of
// (tag, position, value) triples for backtracking, a switch over the tags that resume.
public sealed class Emitter
{
	readonly MatcherProgram _program;

	readonly ParameterExpression _text     = Expression.Parameter(typeof(string), "text");
	readonly ParameterExpression _startat  = Expression.Parameter(typeof(int), "startat");
	readonly ParameterExpression _captures = Expression.Parameter(typeof(int[]), "captures");
	readonly ParameterExpression _runner   = Expression.Parameter(typeof(Runner), "runner");

	readonly ParameterExpression _n         = Expression.Variable(typeof(int), "n");
	readonly ParameterExpression _start     = Expression.Variable(typeof(int), "start");
	readonly ParameterExpression _pos       = Expression.Variable(typeof(int), "pos");
	readonly ParameterExpression _sp        = Expression.Variable(typeof(int), "sp");
	readonly ParameterExpression _stack     = Expression.Variable(typeof(int[]), "stack");
	readonly ParameterExpression _registers = Expression.Variable(typeof(int[]), "registers");
	readonly ParameterExpression _memo      = Expression.Variable(typeof(ulong[]), "memo");
	readonly ParameterExpression _tag       = Expression.Variable(typeof(int), "tag");
	readonly ParameterExpression _a         = Expression.Variable(typeof(int), "a");
	readonly ParameterExpression _b         = Expression.Variable(typeof(int), "b");
	readonly ParameterExpression _c         = Expression.Variable(typeof(int), "c");
	readonly ParameterExpression _limit     = Expression.Variable(typeof(int), "limit");
	readonly ParameterExpression _steps     = Expression.Variable(typeof(long), "steps");
	readonly ParameterExpression _budget    = Expression.Variable(typeof(long), "budget");
	readonly ParameterExpression _index     = Expression.Variable(typeof(long), "index");

	readonly LabelTarget   _fail   = Expression.Label("fail");
	readonly LabelTarget   _next   = Expression.Label("nextStart");
	readonly LabelTarget   _search = Expression.Label("search");
	readonly LabelTarget   _return = Expression.Label(typeof(int), "return");
	readonly LabelTarget[] _labels;

	readonly List<LabelTarget> _resumes = [];
	readonly List<Expression>  _body    = [];

	Emitter(MatcherProgram program)
	{
		_program = program;
		_labels  = new LabelTarget[program.Code.Count];

		for (var i = 0; i < _labels.Length; i++)
			_labels[i] = Expression.Label("i" + i);
	}

	public static Matcher Compile(MatcherProgram program)
	{
		return Build(program).Compile();
	}

	public static Expression<Matcher> Build(MatcherProgram program)
	{
		return new Emitter(program).Build();
	}

	static readonly MethodInfo CharsGetter = typeof(string).GetMethod("get_Chars")!;

	Expression CharAt(Expression index)
	{
		return Expression.Call(_text, CharsGetter, index);
	}

	static Expression Int(int value)
	{
		return Expression.Constant(value);
	}

	Expression Goto(LabelTarget label)
	{
		return Expression.Goto(label);
	}

	Expression Push(Expression tag, Expression a, Expression b)
	{
		return Expression.Block(
			Expression.IfThen(
				Expression.GreaterThan(Expression.Add(_sp, Int(3)), Expression.ArrayLength(_stack)),
				Expression.Assign(_stack, Expression.Call(typeof(Runner).GetMethod(nameof(Runner.Grow))!, _runner, _stack))),
			Expression.Assign(Expression.ArrayAccess(_stack, _sp), tag),
			Expression.Assign(Expression.ArrayAccess(_stack, Expression.Add(_sp, Int(1))), a),
			Expression.Assign(Expression.ArrayAccess(_stack, Expression.Add(_sp, Int(2))), b),
			Expression.AddAssign(_sp, Int(3)));
	}

	int Resume(LabelTarget target)
	{
		_resumes.Add(target);

		return _resumes.Count - 1;
	}

	// A test of one character against a set: comparisons for a few ranges, a bitmap otherwise.
	static Expression Test(Expression c, CharSet set)
	{
		var ranges = set.Ranges();

		if (ranges.Count == 0)
			return Expression.Constant(false);

		if (ranges.Count <= 4)
		{
			Expression? test = null;

			foreach (var (low, high) in ranges)
			{
				Expression one;

				if (low == high)
					one = Expression.Equal(c, Expression.Constant(low));
				else if (low == 0)
					one = Expression.LessThanOrEqual(c, Expression.Constant(high));
				else if (high == '\uFFFF')
					one = Expression.GreaterThanOrEqual(c, Expression.Constant(low));
				else
				{
					one = Expression.LessThanOrEqual(
						Expression.Convert(Expression.Subtract(Expression.Convert(c, typeof(int)), Int(low)), typeof(uint)),
						Expression.Constant((uint)(high - low)));
				}

				test = test == null ? one : Expression.OrElse(test, one);
			}

			return test!;
		}

		var bits  = Expression.Constant(set.Bits);
		var value = Expression.Convert(c, typeof(int));

		return Expression.NotEqual(
			Expression.And(
				Expression.ArrayIndex(bits, Expression.RightShift(value, Int(6))),
				Expression.LeftShift(Expression.Constant(1UL), Expression.And(value, Int(63)))),
			Expression.Constant(0UL));
	}

	Expression<Matcher> Build()
	{
		return BuildTree();
	}

	Expression<Matcher> BuildTree()
	{
		var code = _program.Code;

		_body.Add(Expression.Assign(_n, Expression.Property(_text, "Length")));
		_body.Add(Expression.Assign(_stack, Expression.Field(_runner, "Stack")));
		_body.Add(Expression.Assign(_registers, Expression.Field(_runner, "Registers")));
		_body.Add(Expression.Assign(_budget, Expression.Field(_runner, "Budget")));
		_body.Add(Expression.Assign(_memo, Expression.Constant(null, typeof(ulong[]))));
		_body.Add(Expression.Assign(_start, _startat));

		if (_program.SkipRegister >= 0)
			_body.Add(Expression.Assign(Expression.ArrayAccess(_registers, Int(_program.SkipRegister)), Int(-1)));

		foreach (var cache in _program.RunCaches)
			_body.Add(Expression.Assign(Expression.ArrayAccess(_registers, Int(cache + 1)), Int(-1)));
		_body.Add(Expression.Call(typeof(Runner).GetMethod(nameof(Runner.Clear))!, _captures));
		_body.Add(Expression.Goto(_search));

		// Next start.
		_body.Add(Expression.Label(_next));

		if (_program.AnchoredStart)
			_body.Add(Expression.Return(_return, Int(-1)));

		if (_program.SkipRegister >= 0)
		{
			var end = Expression.ArrayIndex(_registers, Int(_program.SkipRegister));

			_body.Add(Expression.IfThen(Expression.GreaterThan(end, _start), Expression.Assign(_start, Expression.Subtract(end, Int(1)))));
		}

		_body.Add(Expression.PreIncrementAssign(_start));
		_body.Add(Expression.Label(_search));
		_body.Add(Expression.IfThen(Expression.GreaterThan(_start, _n), Expression.Return(_return, Int(-1))));

		if (_program.AnchoredStart)
			_body.Add(Expression.IfThen(Expression.NotEqual(_start, Int(0)), Expression.Return(_return, Int(-1))));
		else if (_program.Prefix != null)
		{
			_body.Add(Expression.Assign(_start, Expression.Call(
				_text, typeof(string).GetMethod("IndexOf", [typeof(string), typeof(int), typeof(StringComparison)])!,
				Expression.Constant(_program.Prefix), _start, Expression.Constant(StringComparison.Ordinal))));
			_body.Add(Expression.IfThen(Expression.LessThan(_start, Int(0)), Expression.Return(_return, Int(-1))));
		}
		else if (_program.FixedSet != null)
		{
			var offset = _program.FixedOffset;

			_body.Add(Expression.IfThen(Expression.GreaterThanOrEqual(Expression.Add(_start, Int(offset)), _n), Expression.Return(_return, Int(-1))));
			_body.Add(Expression.Assign(_start, Expression.Call(
				typeof(Runner).GetMethod(nameof(Runner.NextCandidate))!, _text, Expression.Add(_start, Int(offset)),
				Expression.Constant(SearchValues.Create(Chars(_program.FixedSet).ToArray())))));
			_body.Add(Expression.IfThen(Expression.LessThan(_start, Int(0)), Expression.Return(_return, Int(-1))));
			_body.Add(Expression.SubtractAssign(_start, Int(offset)));
		}
		else if (_program.FirstChars != null)
			_body.Add(Prefilter(_program.FirstChars));
		else if (_program.LineStart)
		{
			// A pattern that begins at a line start: the next start is past the next '\n'.
			_body.Add(Expression.IfThen(
				Expression.AndAlso(
					Expression.AndAlso(Expression.GreaterThan(_start, Int(0)), Expression.LessThan(_start, _n)),
					Expression.NotEqual(CharAt(Expression.Subtract(_start, Int(1))), Expression.Constant('\n'))),
				Expression.Block(
					Expression.Assign(_start, Expression.Call(_text, typeof(string).GetMethod("IndexOf", [typeof(char), typeof(int)])!, Expression.Constant('\n'), _start)),
					Expression.IfThen(Expression.LessThan(_start, Int(0)), Expression.Return(_return, Int(-1))),
					Expression.PreIncrementAssign(_start))));
		}

		_body.Add(Expression.Assign(_pos, _start));
		_body.Add(Expression.Assign(_sp, Int(0)));
		_body.Add(Expression.Goto(_labels[0]));

		for (var i = 0; i < code.Count; i++)
		{
			_body.Add(Expression.Label(_labels[i]));
			EmitInstruction(i, code[i]);
		}

		// Failure: take the last entry back.
		_body.Add(Expression.Label(_fail));
		_body.Add(Expression.IfThen(Expression.Equal(_sp, Int(0)), Expression.Goto(_next)));
		_body.Add(Expression.SubtractAssign(_sp, Int(3)));
		_body.Add(Expression.Assign(_tag, Expression.ArrayIndex(_stack, _sp)));
		_body.Add(Expression.Assign(_a, Expression.ArrayIndex(_stack, Expression.Add(_sp, Int(1)))));
		_body.Add(Expression.Assign(_b, Expression.ArrayIndex(_stack, Expression.Add(_sp, Int(2)))));
		_body.Add(Expression.IfThen(
			Expression.GreaterThan(Expression.PreIncrementAssign(_steps), _budget),
			Expression.Throw(Expression.New(typeof(BudgetExceededException)))));

		if (_program.MemoRows > 0)
		{
			// The visited table once the search has backtracked more than the text is long.
			_body.Add(Expression.IfThen(
				Expression.AndAlso(
					Expression.Equal(_memo, Expression.Constant(null, typeof(ulong[]))),
					Expression.Equal(_steps, Expression.Add(Expression.Convert(_n, typeof(long)), Expression.Constant(256L)))),
				Expression.Assign(_memo, Expression.Call(typeof(Runner).GetMethod(nameof(Runner.AllocateMemo))!, Int(_program.MemoRows), _n))));
		}

		_body.Add(Expression.IfThen(Expression.Equal(_tag, Int(-1)),
			Expression.Block(Expression.Assign(Expression.ArrayAccess(_captures, _a), _b), Goto(_fail))));
		_body.Add(Expression.IfThen(Expression.Equal(_tag, Int(-2)),
			Expression.Block(Expression.Assign(Expression.ArrayAccess(_registers, _a), _b), Goto(_fail))));
		_body.Add(Expression.IfThen(Expression.Equal(_tag, Int(-3)), Goto(_fail)));
		_body.Add(Expression.Assign(_pos, _a));

		var cases = new List<SwitchCase>();

		for (var i = 0; i < _resumes.Count; i++)
			cases.Add(Expression.SwitchCase(Goto(_resumes[i]), Int(i)));

		if (cases.Count > 0)
			_body.Add(Expression.Switch(_tag, Goto(_fail), cases.ToArray()));
		else
			_body.Add(Goto(_fail));

		_body.Add(Expression.Label(_return, Int(-1)));

		var block = Expression.Block(
			typeof(int),
			[_n, _start, _pos, _sp, _stack, _registers, _memo, _tag, _a, _b, _c, _limit, _steps, _budget, _index],
			_body);

		return Expression.Lambda<Matcher>(block, _text, _startat, _captures, _runner);
	}

	static List<char> Chars(ulong[] bits)
	{
		var chars = new List<char>();

		for (var c = 0; c < 65536; c++)
		{
			if ((bits[c >> 6] & (1UL << (c & 63))) != 0)
				chars.Add((char)c);
		}

		return chars;
	}

	Expression Prefilter(ulong[] bits)
	{
		var chars = new List<char>();

		for (var c = 0; c < 65536 && chars.Count <= 4096; c++)
		{
			if ((bits[c >> 6] & (1UL << (c & 63))) != 0)
				chars.Add((char)c);
		}

		Expression call;

		if (chars.Count <= 4096)
		{
			var values = SearchValues.Create(chars.ToArray());

			call = Expression.Call(typeof(Runner).GetMethod(nameof(Runner.NextCandidate))!, _text, _start, Expression.Constant(values));
		}
		else
			call = Expression.Call(typeof(Runner).GetMethod(nameof(Runner.NextCandidateBits))!, _text, _start, Expression.Constant(bits));

		return Expression.Block(
			Expression.IfThen(Expression.GreaterThanOrEqual(_start, _n), Expression.Return(_return, Int(-1))),
			Expression.Assign(_start, call),
			Expression.IfThen(Expression.LessThan(_start, Int(0)), Expression.Return(_return, Int(-1))));
	}

	void EmitInstruction(int at, Instruction instruction)
	{
		var next = at + 1 < _labels.Length ? _labels[at + 1] : _fail;

		switch (instruction.Op)
		{
			case Op.Set:
				if (instruction.Rtl)
				{
					_body.Add(Expression.IfThen(
						Expression.OrElse(
							Expression.LessThanOrEqual(_pos, Int(0)),
							Expression.Not(Test(CharAt(Expression.Subtract(_pos, Int(1))), instruction.Set!))),
						Goto(_fail)));
					_body.Add(Expression.PreDecrementAssign(_pos));
				}
				else
				{
					_body.Add(Expression.IfThen(
						Expression.OrElse(
							Expression.GreaterThanOrEqual(_pos, _n),
							Expression.Not(Test(CharAt(_pos), instruction.Set!))),
						Goto(_fail)));
					_body.Add(Expression.PreIncrementAssign(_pos));
				}

				return;
			case Op.CharLoop:
				EmitCharLoop(instruction, next);
				return;
			case Op.Split:
				_body.Add(Push(Int(Resume(_labels[instruction.B])), _pos, Int(0)));
				_body.Add(Goto(_labels[instruction.A]));
				return;
			case Op.Jump:
				_body.Add(Goto(_labels[instruction.A]));
				return;
			case Op.Memo:
				var bit = Expression.Add(
					Expression.Multiply(Expression.Convert(Int(instruction.A), typeof(long)), Expression.Convert(Expression.Add(_n, Int(1)), typeof(long))),
					Expression.Convert(_pos, typeof(long)));
				var word = Expression.ArrayAccess(_memo, Expression.Convert(Expression.RightShift(_index, Int(6)), typeof(int)));
				var mask = Expression.LeftShift(Expression.Constant(1UL), Expression.Convert(Expression.And(_index, Expression.Constant(63L)), typeof(int)));

				_body.Add(Expression.IfThen(
					Expression.NotEqual(_memo, Expression.Constant(null, typeof(ulong[]))),
					Expression.Block(
						Expression.Assign(_index, bit),
						Expression.IfThen(Expression.NotEqual(Expression.And(word, mask), Expression.Constant(0UL)), Goto(_fail)),
						Expression.OrAssign(word, mask))));

				return;
			case Op.RegPos:
				var register = Expression.ArrayAccess(_registers, Int(instruction.A));

				_body.Add(Push(Int(-2), Int(instruction.A), register));
				_body.Add(Expression.Assign(register, _pos));
				return;
			case Op.EmptyExit:
				_body.Add(Expression.IfThen(
					Expression.Equal(_pos, Expression.ArrayIndex(_registers, Int(instruction.A))),
					Goto(_labels[instruction.B])));
				return;
			case Op.CountInit:
				var count = Expression.ArrayAccess(_registers, Int(instruction.A));
				var mark  = Expression.ArrayAccess(_registers, Int(instruction.A + 1));

				_body.Add(Push(Int(-2), Int(instruction.A), count));
				_body.Add(Push(Int(-2), Int(instruction.A + 1), mark));
				_body.Add(Expression.Assign(count, Int(0)));
				_body.Add(Expression.Assign(mark, Int(-1)));
				return;
			case Op.CountBranch:
				EmitCountBranch(instruction);
				return;
			case Op.CloseCapture:
				var startSlot = Expression.ArrayAccess(_captures, Int(instruction.A * 2));
				var endSlot   = Expression.ArrayAccess(_captures, Int(instruction.A * 2 + 1));
				var opened    = Expression.ArrayIndex(_registers, Int(instruction.B));

				_body.Add(Push(Int(-1), Int(instruction.A * 2), startSlot));
				_body.Add(Push(Int(-1), Int(instruction.A * 2 + 1), endSlot));
				_body.Add(Expression.Assign(startSlot, instruction.Rtl ? _pos : opened));
				_body.Add(Expression.Assign(endSlot, instruction.Rtl ? opened : _pos));
				return;
			case Op.BarrierStart:
				var holder = Expression.ArrayAccess(_registers, Int(instruction.A));

				_body.Add(Push(Int(-2), Int(instruction.A), holder));
				_body.Add(Expression.Assign(holder, _sp));

				if (instruction.Barrier is BarrierKind.NegativeLook or BarrierKind.Condition)
					_body.Add(Push(Int(Resume(_labels[instruction.B])), _pos, Int(0)));
				else
					_body.Add(Push(Int(-3), _pos, Int(0)));

				return;
			case Op.BarrierEnd:
				EmitBarrierEnd(instruction);
				return;
			case Op.ReferenceCondition:
				_body.Add(Expression.IfThen(
					Expression.LessThan(Expression.ArrayIndex(_captures, Int(instruction.A * 2 + 1)), Int(0)),
					Goto(_labels[instruction.B])));
				return;
			case Op.Anchor:
				_body.Add(Expression.IfThen(Expression.Not(Anchor(instruction.Anchor)), Goto(_fail)));
				return;
			case Op.BackReference:
				var groupStart = Expression.ArrayIndex(_captures, Int(instruction.A * 2));
				var groupEnd   = Expression.ArrayIndex(_captures, Int(instruction.A * 2 + 1));

				_body.Add(Expression.IfThen(Expression.LessThan(groupEnd, Int(0)), Goto(_fail)));
				_body.Add(Expression.Assign(_c, Expression.Call(
					typeof(Runner).GetMethod(nameof(Runner.BackReference))!,
					_text, _pos, groupStart, groupEnd, Expression.Constant(instruction.Flag), Expression.Constant(instruction.Rtl))));
				_body.Add(Expression.IfThen(Expression.LessThan(_c, Int(0)), Goto(_fail)));
				_body.Add(Expression.Assign(_pos, _c));
				return;
			case Op.Match:
				_body.Add(Expression.Assign(Expression.ArrayAccess(_captures, Int(0)), _start));
				_body.Add(Expression.Assign(Expression.ArrayAccess(_captures, Int(1)), _pos));
				_body.Add(Expression.Assign(Expression.Field(_runner, "Steps"), _steps));
				_body.Add(Expression.Return(_return, _start));
				return;
			default:
				throw new InvalidOperationException(instruction.Op.ToString());
		}
	}

	Expression Anchor(AnchorKind kind)
	{
		switch (kind)
		{
			case AnchorKind.Beginning:
				return Expression.Equal(_pos, Int(0));
			case AnchorKind.Bol:
				return Expression.OrElse(
					Expression.Equal(_pos, Int(0)),
					Expression.Equal(CharAt(Expression.Subtract(_pos, Int(1))), Expression.Constant('\n')));
			case AnchorKind.End:
				return Expression.Equal(_pos, _n);
			case AnchorKind.EndZ:
				return Expression.OrElse(
					Expression.Equal(_pos, _n),
					Expression.AndAlso(
						Expression.Equal(_pos, Expression.Subtract(_n, Int(1))),
						Expression.Equal(CharAt(_pos), Expression.Constant('\n'))));
			case AnchorKind.Eol:
				return Expression.OrElse(
					Expression.Equal(_pos, _n),
					Expression.Equal(CharAt(_pos), Expression.Constant('\n')));
			case AnchorKind.Start:
				return Expression.Equal(_pos, _startat);
			case AnchorKind.Boundary:
				return Expression.Call(typeof(Runner).GetMethod(nameof(Runner.IsBoundary))!, _text, _pos);
			default:
				return Expression.Not(Expression.Call(typeof(Runner).GetMethod(nameof(Runner.IsBoundary))!, _text, _pos));
		}
	}

	void EmitCharLoop(Instruction loop, LabelTarget next)
	{
		var set = loop.Set!;
		var max = loop.Max;
		var min = loop.Min;

		if (!loop.Rtl)
		{
			// limit = pos + max, bounded by the text.
			_body.Add(Expression.Assign(_limit, max == int.MaxValue
				? _n
				: Expression.Condition(Expression.LessThanOrEqual(Expression.Subtract(_n, _pos), Int(max)), _n, Expression.Add(_pos, Int(max)))));

			if (!loop.Lazy)
			{
				var scan = Expression.Label("scan");
				var done = Expression.Label("scanned");
				var back = Expression.Label("giveBack");
				var tag  = Resume(back);

				_body.Add(Expression.Assign(_c, _pos));

				if (loop.Flag)
				{
					// Inside the run read last: it ends where that one did.
					var runStart = Expression.ArrayAccess(_registers, Int(loop.B));
					var runEnd   = Expression.ArrayAccess(_registers, Int(loop.B + 1));

					_body.Add(Expression.IfThen(
						Expression.AndAlso(Expression.LessThanOrEqual(runStart, _pos), Expression.LessThan(_pos, runEnd)),
						Expression.Block(Expression.Assign(_c, runEnd), Goto(done))));
				}

				_body.Add(Expression.Label(scan));
				_body.Add(Expression.IfThen(
					Expression.OrElse(Expression.GreaterThanOrEqual(_c, _limit), Expression.Not(Test(CharAt(_c), set))),
					Goto(done)));
				_body.Add(Expression.PreIncrementAssign(_c));
				_body.Add(Goto(scan));
				_body.Add(Expression.Label(done));
				if (loop.Possessive && _program.SkipRegister >= 0 && ReferenceEquals(loop, _program.Code[0]))
					_body.Add(Expression.Assign(Expression.ArrayAccess(_registers, Int(_program.SkipRegister)), _c));

				_body.Add(Expression.IfThen(Expression.LessThan(Expression.Subtract(_c, _pos), Int(min)), Goto(_fail)));

				if (loop.Flag)
				{
					// Ends from `lowest` up were tried by an earlier entry into this run, and failed.
					var runStart = Expression.ArrayAccess(_registers, Int(loop.B));
					var runEnd   = Expression.ArrayAccess(_registers, Int(loop.B + 1));
					var lowest   = Expression.ArrayAccess(_registers, Int(loop.B + 2));

					_body.Add(Expression.IfThenElse(
						Expression.NotEqual(runEnd, _c),
						Expression.Block(
							Expression.Assign(runEnd, _c),
							Expression.Assign(runStart, _pos),
							Expression.Assign(lowest, Expression.Add(_c, Int(1)))),
						Expression.Block(
							Expression.IfThen(Expression.LessThan(_pos, runStart), Expression.Assign(runStart, _pos)),
							Expression.IfThen(
								Expression.GreaterThanOrEqual(_c, lowest),
								Expression.Assign(_c, Expression.Subtract(lowest, Int(1)))))));
					_body.Add(Expression.IfThen(Expression.LessThan(Expression.Subtract(_c, _pos), Int(min)), Goto(_fail)));
					_body.Add(Expression.Assign(lowest, _c));
				}

				if (!loop.Possessive)
				{
					_body.Add(Expression.IfThen(
						Expression.GreaterThan(_c, Expression.Add(_pos, Int(min))),
						Push(Int(tag), _c, Expression.Add(_pos, Int(min)))));
				}

				_body.Add(Expression.Assign(_pos, _c));
				_body.Add(Goto(next));

				// Resumed with a = where the run ended, b = the least it may end at.
				_body.Add(Expression.Label(back));
				_body.Add(Expression.Assign(_pos, Expression.Subtract(_a, Int(1))));

				if (loop.Flag)
				{
					var runStart = Expression.ArrayAccess(_registers, Int(loop.B));
					var runEnd   = Expression.ArrayAccess(_registers, Int(loop.B + 1));
					var lowest   = Expression.ArrayAccess(_registers, Int(loop.B + 2));

					// Another entry into the same run may have tried further down meanwhile. Runs do
					// not overlap, so an end outside the remembered run belongs to another one.
					_body.Add(Expression.IfThen(
						Expression.AndAlso(Expression.LessThanOrEqual(runStart, _pos), Expression.LessThanOrEqual(_pos, runEnd)),
						Expression.Block(
							Expression.IfThen(
								Expression.GreaterThanOrEqual(_pos, lowest),
								Expression.Assign(_pos, Expression.Subtract(lowest, Int(1)))),
							Expression.IfThen(Expression.LessThan(_pos, _b), Goto(_fail)),
							Expression.Assign(lowest, _pos))));
				}

				_body.Add(Expression.IfThen(Expression.GreaterThan(_pos, _b), Push(Int(tag), _pos, _b)));
				_body.Add(Goto(next));
			}
			else
			{
				var take = Expression.Label("take");
				var more = Expression.Label("lazyMore");
				var tag  = Resume(more);

				_body.Add(Expression.Assign(_c, _pos));
				_body.Add(Expression.Label(take));
				_body.Add(Expression.IfThen(
					Expression.LessThan(_c, Expression.Add(_pos, Int(min))),
					Expression.Block(
						Expression.IfThen(
							Expression.OrElse(Expression.GreaterThanOrEqual(_c, _n), Expression.Not(Test(CharAt(_c), set))),
							Goto(_fail)),
						Expression.PreIncrementAssign(_c),
						Goto(take))));
				_body.Add(Expression.IfThen(Expression.LessThan(_c, _limit), Push(Int(tag), _c, _limit)));
				_body.Add(Expression.Assign(_pos, _c));
				_body.Add(Goto(next));

				// Resumed with a = where the run ended, b = the most it may reach.
				_body.Add(Expression.Label(more));
				_body.Add(Expression.IfThen(
					Expression.OrElse(Expression.GreaterThanOrEqual(_a, _b), Expression.Not(Test(CharAt(_a), set))),
					Goto(_fail)));
				_body.Add(Expression.Assign(_pos, Expression.Add(_a, Int(1))));
				_body.Add(Expression.IfThen(Expression.LessThan(_pos, _b), Push(Int(tag), _pos, _b)));
				_body.Add(Goto(next));
			}

			return;
		}

		// Right to left, inside a look behind: the same, mirrored.
		_body.Add(Expression.Assign(_limit, max == int.MaxValue
			? Int(0)
			: Expression.Condition(Expression.LessThanOrEqual(_pos, Int(max)), Int(0), Expression.Subtract(_pos, Int(max)))));

		if (!loop.Lazy)
		{
			var scan = Expression.Label("scanLeft");
			var done = Expression.Label("scannedLeft");
			var back = Expression.Label("giveBackLeft");
			var tag  = Resume(back);

			_body.Add(Expression.Assign(_c, _pos));
			_body.Add(Expression.Label(scan));
			_body.Add(Expression.IfThen(
				Expression.OrElse(Expression.LessThanOrEqual(_c, _limit), Expression.Not(Test(CharAt(Expression.Subtract(_c, Int(1))), set))),
				Goto(done)));
			_body.Add(Expression.PreDecrementAssign(_c));
			_body.Add(Goto(scan));
			_body.Add(Expression.Label(done));
			_body.Add(Expression.IfThen(Expression.LessThan(Expression.Subtract(_pos, _c), Int(min)), Goto(_fail)));
			_body.Add(Expression.IfThen(
				Expression.LessThan(_c, Expression.Subtract(_pos, Int(min))),
				Push(Int(tag), _c, Expression.Subtract(_pos, Int(min)))));
			_body.Add(Expression.Assign(_pos, _c));
			_body.Add(Goto(next));

			_body.Add(Expression.Label(back));
			_body.Add(Expression.Assign(_pos, Expression.Add(_a, Int(1))));
			_body.Add(Expression.IfThen(Expression.LessThan(_pos, _b), Push(Int(tag), _pos, _b)));
			_body.Add(Goto(next));
		}
		else
		{
			var take = Expression.Label("takeLeft");
			var more = Expression.Label("lazyMoreLeft");
			var tag  = Resume(more);

			_body.Add(Expression.Assign(_c, _pos));
			_body.Add(Expression.Label(take));
			_body.Add(Expression.IfThen(
				Expression.GreaterThan(_c, Expression.Subtract(_pos, Int(min))),
				Expression.Block(
					Expression.IfThen(
						Expression.OrElse(Expression.LessThanOrEqual(_c, Int(0)), Expression.Not(Test(CharAt(Expression.Subtract(_c, Int(1))), set))),
						Goto(_fail)),
					Expression.PreDecrementAssign(_c),
					Goto(take))));
			_body.Add(Expression.IfThen(Expression.GreaterThan(_c, _limit), Push(Int(tag), _c, _limit)));
			_body.Add(Expression.Assign(_pos, _c));
			_body.Add(Goto(next));

			_body.Add(Expression.Label(more));
			_body.Add(Expression.IfThen(
				Expression.OrElse(Expression.LessThanOrEqual(_a, _b), Expression.Not(Test(CharAt(Expression.Subtract(_a, Int(1))), set))),
				Goto(_fail)));
			_body.Add(Expression.Assign(_pos, Expression.Subtract(_a, Int(1))));
			_body.Add(Expression.IfThen(Expression.GreaterThan(_pos, _b), Push(Int(tag), _pos, _b)));
			_body.Add(Goto(next));
		}
	}

	void EmitCountBranch(Instruction head)
	{
		var count     = Expression.ArrayAccess(_registers, Int(head.A));
		var mark      = Expression.ArrayAccess(_registers, Int(head.A + 1));
		var enter     = Expression.Label("enterTurn");
		var exit      = _labels[head.C];
		var exitTag   = Resume(exit);
		var enterTag  = Resume(enter);
		var maxReached = head.Max == int.MaxValue
			? (Expression)Expression.Constant(false)
			: Expression.GreaterThanOrEqual(count, Int(head.Max));

		_body.Add(Expression.IfThen(Expression.LessThan(count, Int(head.Min)), Goto(enter)));
		_body.Add(Expression.IfThen(
			Expression.OrElse(maxReached, Expression.AndAlso(Expression.GreaterThan(count, Int(0)), Expression.Equal(mark, _pos))),
			Goto(exit)));

		if (head.Lazy)
		{
			_body.Add(Push(Int(enterTag), _pos, Int(0)));
			_body.Add(Goto(exit));
		}
		else
			_body.Add(Push(Int(exitTag), _pos, Int(0)));

		_body.Add(Expression.Label(enter));
		_body.Add(Push(Int(-2), Int(head.A), count));
		_body.Add(Push(Int(-2), Int(head.A + 1), mark));
		_body.Add(Expression.Assign(count, Expression.Add(count, Int(1))));
		_body.Add(Expression.Assign(mark, _pos));
		_body.Add(Goto(_labels[head.B]));
	}

	void EmitBarrierEnd(Instruction end)
	{
		var barrier = Expression.ArrayIndex(_registers, Int(end.A));
		var cut     = typeof(Runner).GetMethod(nameof(Runner.Cut))!;

		switch (end.Barrier)
		{
			case BarrierKind.Atomic:
				_body.Add(Expression.Assign(_sp, Expression.Call(cut, _stack, barrier, _sp)));
				return;
			case BarrierKind.Look:
			case BarrierKind.Condition:
				_body.Add(Expression.Assign(_pos, Expression.ArrayIndex(_stack, Expression.Add(barrier, Int(1)))));
				_body.Add(Expression.Assign(_sp, Expression.Call(cut, _stack, barrier, _sp)));
				return;
			default:
				_body.Add(Expression.Assign(_sp, Expression.Call(
					typeof(Runner).GetMethod(nameof(Runner.Unwind))!, _stack, barrier, _sp, _captures, _registers)));
				_body.Add(Goto(_fail));
				return;
		}
	}
}
