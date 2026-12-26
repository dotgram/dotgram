using System;
using System.Globalization;
using System.Linq.Expressions;

namespace DotGram.QueryLanguage;

/// <summary>
/// The numbers of the language, typed as C# types them: how a literal is read, which types meet, and widening. A
/// literal takes the type of what it meets, read as C# reads it with that type's suffix — a rule of the language's
/// own, since it has no suffixes — and two typed values meet only where C# converts one to the other implicitly.
/// </summary>
static class Numbers
{
	/// <summary>
	/// A number that meets nothing typed, as C# types it: an integer is an <c>int</c> where it fits, then a
	/// <c>long</c>; a number with a point or an exponent is a <c>double</c>, rounded as C# rounds it (<c>1e-400</c> is
	/// 0). Null where it overflows: an integer past <c>long</c>, which C# would make a <c>ulong</c> and the language
	/// does not have, and a double past its range.
	/// </summary>
	public static object? Natural(string text)
	{
		if (text.IndexOf('.') >= 0 || text.IndexOf('e') >= 0 || text.IndexOf('E') >= 0)
			return Double(text);

		if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var small))
			return small;

		if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var large))
			return large;

		return null;
	}

	/// <summary>
	/// The number as a value of <paramref name="type"/>, read as C# reads it with that type's suffix: as an integer
	/// type where it is a whole number in range, however written (<c>1.0</c>, <c>10e-1</c>); as a <c>decimal</c> or a
	/// <c>double</c> rounded as an <c>m</c> or a <c>d</c> literal rounds (<c>1e-29</c> is <c>0m</c>). Null where it
	/// is no value of that type: a fraction or an integer out of range against an integer type, and an overflow
	/// against a <c>decimal</c> or a <c>double</c> (<see cref="TakesAnyNumber"/>).
	/// </summary>
	public static object? Convert(string text, QueryValueType type)
	{
		switch (type)
		{
			// An integer written with a point or an exponent is the integer: `n == 1.0` compares integers, as `n == 1`
			// does, on every provider, where a decimal would be compared as SQLite compares decimals under EF Core.
			case QueryValueType.Int:
				return Integer(text) is { } small and >= int.MinValue and <= int.MaxValue ? (int)small : null;

			case QueryValueType.Long:
				return Integer(text);

			case QueryValueType.Decimal:
				return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) ? exact : null;

			case QueryValueType.Double:
				return Double(text);

			default:
				return null;
		}
	}

	/// <summary>Whether <paramref name="type"/> takes every number short of an overflow, so that one it does not take overflows.</summary>
	public static bool TakesAnyNumber(QueryValueType type)
	{
		return type is QueryValueType.Decimal or QueryValueType.Double;
	}

	/// <summary>The <c>double</c> nearest the number written, 0 where it is smaller than any; null where it is past the range.</summary>
	static double? Double(string text)
	{
		if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) || double.IsInfinity(real))
			return null;

		return real;
	}

	/// <summary>Whether the number written is a whole number, however it is written: <c>2</c>, <c>2.0</c>, <c>2e0</c>, <c>1e30</c>.</summary>
	public static bool IsWhole(string text)
	{
		return Written.Of(text).Exponent >= 0;
	}

	/// <summary>The number written as a <c>long</c>, where it is exactly an integer, however it is written: <c>1.0</c>, <c>10e-1</c>.</summary>
	static long? Integer(string text)
	{
		var written = Written.Of(text);

		if (written.Exponent < 0 || written.Digits.Length + written.Exponent > 19)
			return null;

		var digits = (written.Negative ? "-" : "") + (written.Digits.Length == 0 ? "0" : written.Digits + new string('0', written.Exponent));

		return long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;
	}

	/// <summary>
	/// A number as its digits alone: the sign, the significant digits without leading or trailing zeros, and the power
	/// of ten of the last of them. Two texts of one value — <c>1.50</c> and <c>15e-1</c> — are equal, and zero has no
	/// digits and no sign.
	/// </summary>
	readonly record struct Written(bool Negative, string Digits, int Exponent)
	{
		public static Written Of(string text)
		{
			var mark     = text.IndexOfAny(['e', 'E']);
			var mantissa = mark < 0 ? text : text.Substring(0, mark);
			var exponent = mark < 0 ? 0 : Power(text.Substring(mark + 1));
			var negative = mantissa.StartsWith("-", StringComparison.Ordinal);
			var point    = mantissa.IndexOf('.');
			var digits   = mantissa.TrimStart('-', '+').Replace(".", "");

			if (point >= 0)
				exponent -= mantissa.Length - point - 1;

			var significant = digits.TrimStart('0');
			var trimmed     = significant.TrimEnd('0');

			exponent += significant.Length - trimmed.Length;

			return trimmed.Length == 0 ? new Written(false, "", 0) : new Written(negative, trimmed, exponent);
		}

		/// <summary>An exponent, held within a range no number of the language reaches either way: `1e-99999999999` is a digit, not an error here.</summary>
		static int Power(string text)
		{
			if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var power))
				return Math.Max(-1_000_000, Math.Min(1_000_000, power));

			return text.StartsWith("-", StringComparison.Ordinal) ? -1_000_000 : 1_000_000;
		}
	}

	public static QueryValueType TypeOf(object number)
	{
		return number switch
		{
			int     => QueryValueType.Int,
			long    => QueryValueType.Long,
			decimal => QueryValueType.Decimal,
			_       => QueryValueType.Double,
		};
	}

	/// <summary>
	/// The type two numbers meet in, as C# converts them implicitly: <c>int</c> to <c>long</c> to <c>decimal</c>, and
	/// <c>int</c> or <c>long</c> to <c>double</c>, which rounds a <c>long</c> past 2^53 as C# does. A <c>decimal</c>
	/// and a <c>double</c> do not meet: C# converts neither to the other implicitly.
	/// </summary>
	public static QueryValueType? Common(QueryValueType left, QueryValueType right)
	{
		if (left == right)
			return left;

		return (Rank(left), Rank(right)) switch
		{
			(0, 1) or (1, 0) => QueryValueType.Long,
			(0, 2) or (2, 0) => QueryValueType.Decimal,
			(1, 2) or (2, 1) => QueryValueType.Decimal,
			(0, 3) or (3, 0) => QueryValueType.Double,
			(1, 3) or (3, 1) => QueryValueType.Double,
			_                => null,
		};

		static int Rank(QueryValueType type)
		{
			return type switch
			{
				QueryValueType.Int     => 0,
				QueryValueType.Long    => 1,
				QueryValueType.Decimal => 2,
				_              => 3,
			};
		}
	}

	/// <summary>A number of one type as a number of a wider one.</summary>
	public static object Widen(object value, QueryValueType type)
	{
		return type switch
		{
			QueryValueType.Int     => value,
			QueryValueType.Long    => value switch { int i => (long)i, _ => value },
			QueryValueType.Decimal => value switch { int i => (decimal)i, long l => (decimal)l, _ => value },
			QueryValueType.Double  => value switch { int i => (double)i, long l => (double)l, decimal d => (double)d, _ => value },
			_              => value,
		};
	}
}

/// <summary>
/// Computes a value that reads no row, as C# would and checked: an integer that overflows, and a division of
/// integers or decimals by zero, are errors of the text at the operator — not a wrapped number, and not an error
/// of the database later.
/// </summary>
static class Evaluator
{
	public static bool HasParameters(BoundExpr value)
	{
		if (!WalkStack.Enough())
			return WalkStack.Deeper(value, static state => HasParameters(state));

		if (value is BoundParameter)
			return true;

		foreach (var child in Reads.Children(value))
			if (HasParameters(child))
				return true;

		return false;
	}

	/// <summary>The value; <paramref name="values"/> holds the call's values by parameter index, or is null at binding.</summary>
	public static object? Evaluate(BoundExpr value, object?[]? values)
	{
		if (!WalkStack.Enough())
			return WalkStack.Deeper((value, values), static state => Evaluate(state.value, state.values));

		switch (value)
		{
			case BoundLiteral literal:
				return literal.Value;

			case BoundParameter parameter:
				return values![parameter.Parameter.Index];

			case BoundConvert convert:
				return Evaluate(convert.Operand, values) is { } operand ? Numbers.Widen(operand, convert.Type.Type) : null;

			case BoundUnary unary:
				return Negate(Evaluate(unary.Operand, values), unary.Position);

			case BoundBinary binary:
				return Arithmetic(binary.Kind, Evaluate(binary.Left, values), Evaluate(binary.Right, values), binary.Position);

			default:
				throw new InvalidOperationException(value.GetType().Name);
		}
	}

	static object? Negate(object? operand, int position)
	{
		try
		{
			return operand switch
			{
				null      => null,
				int i     => checked(-i),
				long l    => checked(-l),
				decimal d => -d,
				_         => -(double)operand,
			};
		}
		catch (OverflowException)
		{
			throw new QueryException(QueryErrorCode.Overflow, "The value overflows.", position);
		}
	}

	static object? Arithmetic(ExpressionType kind, object? left, object? right, int position)
	{
		if (left is null || right is null)
			return null;

		try
		{
			return (left, right) switch
			{
				(int a, int b)         => Integers(kind, a, b),
				(long a, long b)       => Longs(kind, a, b),
				(decimal a, decimal b) => Decimals(kind, a, b),
				_                      => Doubles(kind, (double)left, (double)right),
			};
		}
		catch (OverflowException)
		{
			throw new QueryException(QueryErrorCode.Overflow, "The value overflows.", position);
		}
		catch (DivideByZeroException)
		{
			throw new QueryException(QueryErrorCode.DivisionByZero, "Division by zero.", position);
		}
	}

	static object Integers(ExpressionType kind, int a, int b)
	{
		return kind switch
		{
			ExpressionType.AddChecked      => checked(a + b),
			ExpressionType.SubtractChecked => checked(a - b),
			ExpressionType.MultiplyChecked => checked(a * b),
			ExpressionType.Divide          => checked(a / b),
			_                              => a % b,
		};
	}

	static object Longs(ExpressionType kind, long a, long b)
	{
		return kind switch
		{
			ExpressionType.AddChecked      => checked(a + b),
			ExpressionType.SubtractChecked => checked(a - b),
			ExpressionType.MultiplyChecked => checked(a * b),
			ExpressionType.Divide          => checked(a / b),
			_                              => a % b,
		};
	}

	static object Decimals(ExpressionType kind, decimal a, decimal b)
	{
		return kind switch
		{
			ExpressionType.Add      => a + b,
			ExpressionType.Subtract => a - b,
			ExpressionType.Multiply => a * b,
			ExpressionType.Divide   => a / b,
			_                       => a % b,
		};
	}

	/// <summary>
	/// Doubles as the other kinds are computed: a division by zero and a result past the largest double are errors of
	/// the text, not an infinity or a NaN that the query would carry to the provider, which has no literal for them.
	/// </summary>
	static object Doubles(ExpressionType kind, double a, double b)
	{
		if (kind is ExpressionType.Divide or ExpressionType.Modulo && b == 0)
			throw new DivideByZeroException();

		var result = kind switch
		{
			ExpressionType.Add      => a + b,
			ExpressionType.Subtract => a - b,
			ExpressionType.Multiply => a * b,
			ExpressionType.Divide   => a / b,
			_                       => a % b,
		};

		if (double.IsInfinity(result) || double.IsNaN(result))
			throw new OverflowException();

		return result;
	}
}
