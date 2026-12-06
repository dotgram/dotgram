using System;
using System.Globalization;
using System.Linq.Expressions;

namespace DotGram.QueryLanguage;

/// <summary>The numbers of the language: how a literal is read, which types meet without loss, and widening.</summary>
static class Numbers
{
	/// <summary>
	/// A number as written: an <c>int</c> where it fits, then a <c>long</c>, then a <c>decimal</c>; with a point a
	/// <c>decimal</c>; with an exponent a <c>double</c>. Null where none of them holds it: too large, a <c>decimal</c>
	/// with more digits than it keeps, or a <c>double</c> so small that it would be 0.
	/// </summary>
	public static object? Natural(string text)
	{
		if (text.IndexOf('e') >= 0 || text.IndexOf('E') >= 0)
			return Double(text) is { } real ? real : null;

		if (text.IndexOf('.') < 0)
		{
			if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var small))
				return small;

			if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var large))
				return large;
		}

		return Decimal(text) is { } exact ? exact : null;
	}

	/// <summary>The number as a value of <paramref name="type"/>, where it is exactly one; null where it is not.</summary>
	public static object? Convert(string text, QlType type)
	{
		var natural = Natural(text);

		switch (type)
		{
			// An integer written with a point or an exponent is the integer: `n == 1.0` compares integers, as `n == 1`
			// does, on every provider, where a decimal would be compared as SQLite compares decimals under EF Core.
			case QlType.Int:
				return Integer(text) is { } small and >= int.MinValue and <= int.MaxValue ? (int)small : null;

			case QlType.Long:
				return Integer(text);

			case QlType.Decimal:
				if (natural is double)
					return Decimal(text);

				return natural is null ? null : Widen(natural, QlType.Decimal);

			case QlType.Double:
			{
				// A double holds an integer exactly only up to 2^53, as a parameter's value is taken; a fraction
				// is the double nearest to it, as `0.1` is.
				if (Double(text) is not { } real)
					return null;

				if (Written.Of(text) is { Exponent: >= 0 } integer && (Math.Abs(real) > TwoTo53 || integer != Written.Of(real.ToString("R", CultureInfo.InvariantCulture))))
					return null;

				return real;
			}

			default:
				return null;
		}
	}

	const double TwoTo53 = 9007199254740992d;

	/// <summary>A <c>decimal</c> that is exactly the number written; null where a <c>decimal</c> would round it.</summary>
	static decimal? Decimal(string text)
	{
		if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact))
			return null;

		return Written.Of(text) == Written.Of(exact.ToString(CultureInfo.InvariantCulture)) ? exact : null;
	}

	/// <summary>
	/// The <c>double</c> nearest the number written; null where it is infinite, 0 for a number that is not, or, for an
	/// integer however it is written (<c>9.007199254740993e15</c> too), a double whose own shortest text is another.
	/// </summary>
	static double? Double(string text)
	{
		if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) || double.IsInfinity(real))
			return null;

		var written = Written.Of(text);

		if (real == 0 && written.Digits.Length > 0)
			return null;

		if (written.Exponent >= 0 && written != Written.Of(real.ToString("R", CultureInfo.InvariantCulture)))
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

	public static QlType TypeOf(object number)
	{
		return number switch
		{
			int     => QlType.Int,
			long    => QlType.Long,
			decimal => QlType.Decimal,
			_       => QlType.Double,
		};
	}

	/// <summary>
	/// The type two numbers meet in without loss: <c>int</c> to <c>long</c> to <c>decimal</c>, and <c>int</c> to
	/// <c>double</c>. <c>long</c> and <c>double</c> do not meet (a <c>double</c> holds integers exactly only to
	/// 2^53), nor do <c>decimal</c> and <c>double</c>.
	/// </summary>
	public static QlType? Common(QlType left, QlType right)
	{
		if (left == right)
			return left;

		return (Rank(left), Rank(right)) switch
		{
			(0, 1) or (1, 0) => QlType.Long,
			(0, 2) or (2, 0) => QlType.Decimal,
			(1, 2) or (2, 1) => QlType.Decimal,
			(0, 3) or (3, 0) => QlType.Double,
			_                => null,
		};

		static int Rank(QlType type)
		{
			return type switch
			{
				QlType.Int     => 0,
				QlType.Long    => 1,
				QlType.Decimal => 2,
				_              => 3,
			};
		}
	}

	/// <summary>A number of one type as a number of a wider one.</summary>
	public static object Widen(object value, QlType type)
	{
		return type switch
		{
			QlType.Int     => value,
			QlType.Long    => value switch { int i => (long)i, _ => value },
			QlType.Decimal => value switch { int i => (decimal)i, long l => (decimal)l, _ => value },
			QlType.Double  => value switch { int i => (double)i, long l => (double)l, decimal d => (double)d, _ => value },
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
			throw new QlException(QlErrorCode.Overflow, "The value overflows.", position);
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
			throw new QlException(QlErrorCode.Overflow, "The value overflows.", position);
		}
		catch (DivideByZeroException)
		{
			throw new QlException(QlErrorCode.DivisionByZero, "Division by zero.", position);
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
