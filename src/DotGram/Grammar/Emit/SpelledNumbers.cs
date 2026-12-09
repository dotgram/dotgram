using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DotGram.Grammar.Emit;

/// <summary>
/// Whole numbers written as the characters of one string literal, for data that is large
/// and has to cost the C# compiler one token and not one constant per number.
/// </summary>
/// <remarks>
/// <para>
/// Each number plus one is written in base <see cref="Radix"/>, the highest digit first, a
/// letter to a digit: a lower-case letter says more of the number follows, an upper-case one
/// is its last. A number is at least <c>-1</c>, so what is written is never negative, and as
/// many letters are written as it takes. <c>-1</c>, the commonest, is <c>A</c>; a number below
/// 675 is two letters, one below 17,575 three.
/// </para>
/// <para>
/// Letters and nothing else, so the UTF-8 of the literal is the bytes themselves, and the same
/// characters are the same bytes in an ordinary string, one char each. Never punctuation or a
/// space: the size estimates read the emitted text (<c>Machine.Branches</c>), and a
/// <c>"||"</c> or a <c>"case "</c> spelled by the data would be counted as code of the method
/// above it. And never an escape: the numbers used to be written five bits to a byte, and of
/// the sixty-four bytes that takes eleven are no letter and went out as <c>\u00XX</c>, six
/// characters for one. Where a table's commonest state happened to be spelled with one of
/// them — T-SQL's lexer — three quarters of the literal was escapes, nearly two megabytes.
/// </para>
/// <para>
/// <b>Runs.</b> Data read from its beginning to its end, as a lexer's cells are, may say a run of
/// one number once (<see cref="AppendRuns"/>): how many times in decimal digits, then the number.
/// A row of a lexer's table is a few runs — nothing for most characters, one state for every
/// character of a word, one more for the letter a keyword goes on with — so the cells of the
/// shipped lexers are a quarter of what they are letter by letter, or less. Data read from the
/// middle, by a place worked out beforehand (<see cref="Width"/>), is written without them.
/// </para>
/// </remarks>
static class SpelledNumbers
{
	/// <summary>How many values one letter of a spelling carries.</summary>
	public const int Radix = 26;

	/// <summary>
	/// The bytes from which a letter says more of the number follows: the lower-case ones stand
	/// above it, the upper-case ones, each the last of a number, below.
	/// </summary>
	public const int More = 0x60;

	/// <summary>The bytes below which a byte is no letter but a digit of how often the next number stands.</summary>
	public const int Letter = 0x40;

	/// <summary>
	/// Appends <paramref name="numbers"/> as one string literal, quotes included, followed by
	/// <c>u8</c> where <paramref name="utf8"/> says the literal is a UTF-8 one.
	/// </summary>
	public static void Append(StringBuilder line, IEnumerable<int> numbers, bool utf8)
	{
		line.Append('"');

		foreach (var number in numbers)
			Number(line, number);

		line.Append('"');

		if (utf8)
			line.Append("u8");
	}

	/// <summary>
	/// The same literal with every run of one number written once, behind how many times it
	/// stands, wherever that is shorter: for data that is read from its beginning to its end.
	/// </summary>
	public static void AppendRuns(StringBuilder line, IReadOnlyList<int> numbers, bool utf8)
	{
		line.Append('"');

		for (var at = 0; at < numbers.Count;)
		{
			var number = numbers[at];
			var end    = at + 1;

			while (end < numbers.Count && numbers[end] == number)
				end++;

			var times = (end - at).ToString(CultureInfo.InvariantCulture);
			var width = Width(number);

			if (times.Length + width < (end - at) * width)
			{
				line.Append(times);
				Number(line, number);
			}
			else
			{
				for (var i = at; i < end; i++)
					Number(line, number);
			}

			at = end;
		}

		line.Append('"');

		if (utf8)
			line.Append("u8");
	}

	/// <summary>How many letters <paramref name="number"/> is spelled in.</summary>
	public static int Width(int number)
	{
		var width = 1;

		for (var value = (uint)(number + 1) / Radix; value != 0; value /= Radix)
			width++;

		return width;
	}

	static void Number(StringBuilder line, int number)
	{
		var value = (uint)(number + 1);
		var place = 1u;

		while (value / place >= Radix)
			place *= Radix;

		for (; place > 1; place /= Radix)
			line.Append((char)('a' + value / place % Radix));

		line.Append((char)('A' + value % Radix));
	}
}
