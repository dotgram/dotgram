using System;
using System.Collections.Generic;
using System.Text;

namespace DotGram.Grammar.Emit;

/// <summary>
/// Whole numbers written as the characters of one string literal, for data that is large
/// and has to cost the C# compiler one token and not one constant per number.
/// </summary>
/// <remarks>
/// <para>
/// Each number plus one is written in base <see cref="Radix"/>, the highest digit first, one
/// character to a digit: a lowercase letter, from <see cref="More"/> on, says more of the number
/// follows, and the last digit, <c>0</c> to <c>25</c>, is <c>'@'</c> to <c>'Y'</c>. The digits before
/// the last are <c>1</c> to <c>26</c>, <c>'a'</c> to <c>'z'</c>, with no zero, so that every number
/// has one spelling and is as long as it has to be. A decoder reads each character's low five
/// bits as its digit: <c>value * 26 + (c &amp; 31)</c>, the number ending at a character below
/// <see cref="More"/>. A number is at least <c>-1</c>, so what is written is never negative.
/// <c>-1</c>, the commonest, is one character, <c>'@'</c>; a number below 700 is two.
/// </para>
/// <para>
/// Every character is a letter or <c>'@'</c> (<see cref="Alphabet"/>), never an escape,
/// punctuation or a space: the size estimates read the emitted text (<c>Machine.Branches</c>),
/// and a <c>"||"</c> or a <c>"case "</c> spelled by the data would be counted as code of the
/// method above it, while an escape is six characters of source for one byte of data. Every
/// character is ASCII, so the UTF-8 of the literal is the characters themselves, and the same
/// characters are the same bytes in an ordinary string, one char each.
/// </para>
/// </remarks>
static class SpelledNumbers
{
	/// <summary>The base a number is written in.</summary>
	public const int Radix = 26;

	/// <summary>
	/// The characters that say more of the number follows: <c>'a'</c> (<c>0x61</c>) to <c>'z'</c>,
	/// everything above this. The last character of a number is <c>'@'</c> (<c>0x40</c>) to <c>'Y'</c>.
	/// </summary>
	public const int More = 0x60;

	/// <summary>Every character a spelling is written in.</summary>
	public const string Alphabet = "@ABCDEFGHIJKLMNOPQRSTUVWXYabcdefghijklmnopqrstuvwxyz";

	/// <summary>
	/// Appends <paramref name="numbers"/> as one string literal, quotes included, followed by
	/// <c>u8</c> where <paramref name="utf8"/> says the literal is a UTF-8 one.
	/// </summary>
	public static void Append(StringBuilder line, IEnumerable<int> numbers, bool utf8)
	{
		var digits = new Stack<char>();

		line.Append('"');

		foreach (var number in numbers)
		{
			var value = (uint)(number + 1);

			digits.Push((char)(0x40 + value % Radix));

			for (value /= Radix; value != 0; value = (value - 1) / Radix)
				digits.Push((char)(More + 1 + (value - 1) % Radix));

			while (digits.Count > 0)
				line.Append(digits.Pop());
		}

		line.Append('"');

		if (utf8)
			line.Append("u8");
	}

	/// <summary>How many characters <paramref name="number"/> is spelled in.</summary>
	public static int Width(int number)
	{
		var width = 1;

		for (var value = (uint)(number + 1) / Radix; value != 0; value = (value - 1) / Radix)
			width++;

		return width;
	}
}
