using System.Runtime.CompilerServices;

namespace Bench;

/// <summary>
/// What a Dyck-island template would write for each scratch grammar: the bracket recursion read by a counter or by a stack
/// of kinds, no C# recursion. Hand-written here, called from the grammars as external recognizers.
/// </summary>
public static class Island
{
	public static int Sum(int? first, int[]? rest)
	{
		var sum = first ?? 0;

		foreach (var one in rest ?? [])
			sum += one;

		return sum;
	}

	/// <summary>E = '(' &amp; E &amp; ')' | 'x': one counter.</summary>
	public static bool Balanced(ReadOnlySpan<char> text, ref int pos)
	{
		var p     = pos;
		var depth = 0;

		while (p < text.Length && text[p] == '(')
		{
			p++;
			depth++;
		}

		if (p >= text.Length || text[p] != 'x')
			return false;

		p++;

		while (depth > 0)
		{
			if (p >= text.Length || text[p] != ')')
				return false;

			p++;
			depth--;
		}

		pos = p;

		return true;
	}

	/// <summary>Std.Nested("(", ")"): the counter loop NestedPairEmitter writes for a lexer.</summary>
	public static bool Nested(ReadOnlySpan<char> text, ref int pos)
	{
		var p = pos;

		if (p >= text.Length || text[p] != '(')
			return false;

		p++;

		var depth = 1;

		while (true)
		{
			var next = text.Slice(p).IndexOfAny('(', ')');

			if (next < 0)
				return false;

			p += next;

			if (text[p] == ')')
			{
				p++;

				if (--depth == 0)
					break;
			}
			else
			{
				p++;
				depth++;
			}
		}

		pos = p;

		return true;
	}

	/// <summary>
	/// V = '[' &amp; (V &amp; (',' &amp; V)*)? &amp; ']' | '{' &amp; … &amp; '}' | 'x': a stack of kinds (one bit a level here, a byte in
	/// general) and three states, which is the visibly-pushdown automaton of the rule.
	/// </summary>
	public static bool Kinds(ReadOnlySpan<char> text, ref int pos)
	{
		var p     = pos;
		var kinds = new KindStack();

		Value:
		if (p >= text.Length)
			return false;

		switch (text[p])
		{
			case 'x':
				p++;
				goto After;

			case '[':
			case '{':
				var close = text[p] == '[' ? ']' : '}';

				p++;

				if (p < text.Length && text[p] == close)
				{
					p++;
					goto After;
				}

				kinds.Push(close);
				goto Value;

			default:
				return false;
		}

		After:
		if (kinds.Depth == 0)
		{
			pos = p;

			return true;
		}

		if (p < text.Length)
		{
			if (text[p] == ',')
			{
				p++;
				goto Value;
			}

			if (text[p] == kinds.Top)
			{
				p++;
				kinds.Pop();
				goto After;
			}
		}

		return false;
	}

	/// <summary>P = '(' &amp; P &amp; ')' &amp; 'x' | '(' &amp; P &amp; ')' | 'y': a counter, and the optional 'x' after each close.</summary>
	public static bool Door9(ReadOnlySpan<char> text, ref int pos)
	{
		var p     = pos;
		var depth = 0;

		while (p < text.Length && text[p] == '(')
		{
			p++;
			depth++;
		}

		if (p >= text.Length || text[p] != 'y')
			return false;

		p++;

		while (depth > 0)
		{
			if (p >= text.Length || text[p] != ')')
				return false;

			p++;
			depth--;

			if (p < text.Length && text[p] == 'x')
				p++;
		}

		pos = p;

		return true;
	}

	/// <summary>A stack of close characters: inline for the first 64 levels, an array past them.</summary>
	ref struct KindStack
	{
		InlineChars _inline;
		char[]?     _spill;

		public int Depth;

		public readonly char Top => Depth <= 64 ? _inline[Depth - 1] : _spill![Depth - 1 - 64];

		public void Push(char close)
		{
			if (Depth < 64)
			{
				_inline[Depth++] = close;

				return;
			}

			var at = Depth - 64;

			if (_spill is null || at == _spill.Length)
				Array.Resize(ref _spill, Math.Max(64, at * 2));

			_spill[at] = close;
			Depth++;
		}

		public void Pop()
		{
			Depth--;
		}
	}

	[InlineArray(64)]
	struct InlineChars
	{
		char _first;
	}
}

/// <summary>Hand-written readers of the observed skeleton (KindsV): C# recursion against an explicit stack, same values.</summary>
public static class Hand
{
	/// <summary>Recursive descent, one method a level, no stack probe.</summary>
	public static int Recursive(string text)
	{
		var p   = 0;
		var sum = Value(text, ref p);

		return sum < 0 || p != text.Length ? -1 : sum;
	}

	static int Value(string text, ref int p)
	{
		if (p >= text.Length)
			return -1;

		var c = text[p];

		if (c == 'x')
		{
			p++;

			return 1;
		}

		if (c != '[' && c != '{')
			return -1;

		var close = c == '[' ? ']' : '}';

		p++;

		var sum = 0;

		if (p < text.Length && text[p] != close)
		{
			while (true)
			{
				var one = Value(text, ref p);

				if (one < 0)
					return -1;

				sum += one;

				if (p < text.Length && text[p] == ',')
				{
					p++;
					continue;
				}

				break;
			}
		}

		if (p >= text.Length || text[p] != close)
			return -1;

		p++;

		return sum;
	}

	/// <summary>The same, with the reader's probe: a counter a level and the runtime asked once in four.</summary>
	public static int RecursiveProbed(string text)
	{
		var p      = 0;
		var probes = 0;
		var sum    = ValueProbed(text, ref p, ref probes);

		return sum < 0 || p != text.Length ? -1 : sum;
	}

	static int ValueProbed(string text, ref int p, ref int probes)
	{
		if ((probes++ & 3) == 0 && !RuntimeHelpers.TryEnsureSufficientExecutionStack())
			throw new InsufficientExecutionStackException();

		if (p >= text.Length)
			return -1;

		var c = text[p];

		if (c == 'x')
		{
			p++;

			return 1;
		}

		if (c != '[' && c != '{')
			return -1;

		var close = c == '[' ? ']' : '}';

		p++;

		var sum = 0;

		if (p < text.Length && text[p] != close)
		{
			while (true)
			{
				var one = ValueProbed(text, ref p, ref probes);

				if (one < 0)
					return -1;

				sum += one;

				if (p < text.Length && text[p] == ',')
				{
					p++;
					continue;
				}

				break;
			}
		}

		if (p >= text.Length || text[p] != close)
			return -1;

		p++;

		return sum;
	}

	/// <summary>The same, with a probe that compares a local's address with a limit taken once at the top: no call.</summary>
	public static unsafe int RecursiveAddressed(string text)
	{
		byte top   = 0;
		var  limit = (nuint)(&top) - 512 * 1024;
		var  p     = 0;
		var  sum   = ValueAddressed(text, ref p, limit);

		return sum < 0 || p != text.Length ? -1 : sum;
	}

	static unsafe int ValueAddressed(string text, ref int p, nuint limit)
	{
		byte here = 0;

		if ((nuint)(&here) < limit)
			throw new InsufficientExecutionStackException();

		if (p >= text.Length)
			return -1;

		var c = text[p];

		if (c == 'x')
		{
			p++;

			return 1;
		}

		if (c != '[' && c != '{')
			return -1;

		var close = c == '[' ? ']' : '}';

		p++;

		var sum = 0;

		if (p < text.Length && text[p] != close)
		{
			while (true)
			{
				var one = ValueAddressed(text, ref p, limit);

				if (one < 0)
					return -1;

				sum += one;

				if (p < text.Length && text[p] == ',')
				{
					p++;
					continue;
				}

				break;
			}
		}

		if (p >= text.Length || text[p] != close)
			return -1;

		p++;

		return sum;
	}

	/// <summary>An explicit stack of (close, partial sum) frames: the same values, no recursion.</summary>
	public static int Stacked(string text)
	{
		var closes = new char[16];
		var sums   = new int[16];
		var depth  = 0;
		var p      = 0;
		int value;

		Value:
		if (p >= text.Length)
			return -1;

		switch (text[p])
		{
			case 'x':
				p++;
				value = 1;
				goto After;

			case '[':
			case '{':
				var close = text[p] == '[' ? ']' : '}';

				p++;

				if (p < text.Length && text[p] == close)
				{
					p++;
					value = 0;
					goto After;
				}

				if (depth == closes.Length)
				{
					Array.Resize(ref closes, depth * 2);
					Array.Resize(ref sums, depth * 2);
				}

				closes[depth] = close;
				sums[depth]   = 0;
				depth++;
				goto Value;

			default:
				return -1;
		}

		After:
		if (depth == 0)
			return p == text.Length ? value : -1;

		sums[depth - 1] += value;

		if (p < text.Length)
		{
			if (text[p] == ',')
			{
				p++;
				goto Value;
			}

			if (text[p] == closes[depth - 1])
			{
				p++;
				depth--;
				value = sums[depth];
				goto After;
			}
		}

		return -1;
	}
}
