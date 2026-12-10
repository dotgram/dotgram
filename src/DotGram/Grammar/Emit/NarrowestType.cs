using System;
using System.Collections.Generic;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The narrowest type a table of whole numbers can be declared with: chosen once, here, from the
/// least and the greatest number the table will ever hold.
/// </summary>
/// <remarks>
/// <para>
/// A table the generator writes out holds numbers it knows — states, kinds, places in another
/// table — so how wide an element has to be is a fact about the grammar and not a guess. Declared
/// as <c>int</c> whatever they held, the tables beside a lexer's cells were four to eight times
/// what their numbers need: T-SQL's rows were 72 kilobytes of <c>long</c> for places below
/// 2<sup>20</sup>, and what its states accept 36 kilobytes of <c>int</c> for kinds below 1,366.
/// </para>
/// <para>
/// One byte where every number is below 256 (or within a signed byte, where one is negative), two
/// below 65,536 (or within a <c>short</c>), and <c>int</c> from there. Unsigned wherever nothing is
/// negative: a number read from such an element is widened with zeros, which is the move every
/// load of a narrow element makes anyway, and an index read so needs no sign extended either.
/// Past two bytes the signed type is kept while the numbers fit it, because C# indexes with
/// <c>int</c> and an <c>uint</c> read back would be converted at every use.
/// </para>
/// <para>
/// Reading costs nothing where the element is loaded into a register, which is nearly everywhere:
/// every use in the emitted code widens to <c>int</c> implicitly, the load of a narrow element is
/// the widening move itself, and a narrower element changes a declaration and no expression,
/// except a cast where a decoder stores what it has worked out.
/// </para>
/// <para>
/// <b>The one place it is not free</b> is an element read as the operand of an addition or a
/// comparison, where the compiler had put the load into that instruction: there is no form of
/// those that widens what it reads from memory, so an element below four bytes is loaded by an
/// instruction of its own first. Measured on the scanner's loop, whose state's row is added to
/// the character where no classes stand between them: two bytes a state instead of four were one
/// instruction more a character, 1.4 per cent of what cutting the expression language's text
/// into tokens takes. Such a table says so (<c>operand</c>) and is never narrower than
/// <c>int</c>.
/// </para>
/// </remarks>
static class NarrowestType
{
	/// <summary>The type for numbers from <paramref name="least"/> to <paramref name="greatest"/>.</summary>
	/// <param name="least">The least number the table holds.</param>
	/// <param name="greatest">The greatest number it holds.</param>
	/// <param name="operand">
	/// Whether an element is read in a hot loop as the operand of an addition or a comparison, so
	/// that anything narrower than <c>int</c> would cost that loop an instruction.
	/// </param>
	public static string Of(long least, long greatest, bool operand = false)
	{
		if (least > greatest)
			throw new ArgumentOutOfRangeException(nameof(least));

		if (operand && least >= int.MinValue && greatest <= int.MaxValue)
			return "int";

		if (least >= 0)
		{
			return greatest switch
			{
				<= byte.MaxValue   => "byte",
				<= ushort.MaxValue => "ushort",
				<= int.MaxValue    => "int",
				<= uint.MaxValue   => "uint",
				_                  => "long",
			};
		}

		if (least >= sbyte.MinValue && greatest <= sbyte.MaxValue)  return "sbyte";
		if (least >= short.MinValue && greatest <= short.MaxValue)  return "short";
		if (least >= int.MinValue   && greatest <= int.MaxValue)    return "int";

		return "long";
	}

	/// <summary>The type for a table of these numbers; an empty table is one of bytes.</summary>
	public static string Of(IEnumerable<int> numbers)
	{
		var least    = 0L;
		var greatest = 0L;

		foreach (var number in numbers)
		{
			if (number < least)     least    = number;
			if (number > greatest)  greatest = number;
		}

		return Of(least, greatest);
	}

	/// <summary>The unsigned type that holds <paramref name="bits"/> flags, one bit each.</summary>
	public static string OfBits(int bits)
	{
		return bits switch
		{
			<= 8  => "byte",
			<= 16 => "ushort",
			<= 32 => "uint",
			<= 64 => "ulong",
			_     => throw new ArgumentOutOfRangeException(nameof(bits)),
		};
	}

	/// <summary>How many bytes an element of <paramref name="type"/> takes.</summary>
	public static int Size(string type)
	{
		return type switch
		{
			"byte" or "sbyte"   => 1,
			"ushort" or "short" => 2,
			"int" or "uint"     => 4,
			"long" or "ulong"   => 8,
			_                   => throw new ArgumentOutOfRangeException(nameof(type)),
		};
	}
}
