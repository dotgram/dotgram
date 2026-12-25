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
/// Each number plus one is written in groups of <see cref="Bits"/> bits, the highest first, one
/// byte to a group: a byte from <see cref="More"/> says more of the number follows, one from
/// <c>0x40</c> is its last. A number is at least <c>-1</c>, so what is written is never
/// negative, and as many groups are written as it takes. <c>-1</c>, the commonest, is one byte,
/// <c>'@'</c>; a number below a thousand is two.
/// </para>
/// <para>
/// Each byte is written as one character of <see cref="Alphabet"/>: a letter, a digit,
/// <c>'@'</c> or <c>'_'</c>, so that no character of the literal is ever an escape, punctuation
/// or a space. The size estimates read the emitted text (<c>Machine.Branches</c>), and a
/// <c>"||"</c> or a <c>"case "</c> spelled by the data would be counted as code of the method
/// above it; an escape is six characters of source for one of data. Every character is ASCII,
/// so the UTF-8 of the literal is the characters themselves, and the same characters are the
/// same bytes in an ordinary string, one char each. A decoder turns a character back into its
/// byte by its place in the alphabet (<see cref="AppendAlphabet"/>) or through a table
/// (<see cref="AppendTable"/>), and reads the byte as before.
/// </para>
/// </remarks>
static class SpelledNumbers
{
	/// <summary>How many bits of a number one byte of its spelling carries.</summary>
	public const int Bits = 5;

	/// <summary>
	/// The bytes that say more of the number follows: <c>0x60</c> to <c>0x7F</c>. The last byte
	/// of a number is <c>0x40</c> to <c>0x5F</c>.
	/// </summary>
	public const int More = 0x60;

	/// <summary>
	/// The character each byte <c>0x40</c> to <c>0x7F</c> is written as, by the byte less
	/// <c>0x40</c>: the byte's own character where that is a letter, <c>'@'</c> or <c>'_'</c>, and a
	/// digit for the ten that are punctuation or a control character (<c>[\]^</c>, <c>`</c>,
	/// <c>{|}~</c> and DEL).
	/// </summary>
	public const string Alphabet = "@ABCDEFGHIJKLMNOPQRSTUVWXYZ0123_4abcdefghijklmnopqrstuvwxyz56789";

	/// <summary>
	/// The lowest character of <see cref="Alphabet"/>, <c>'0'</c>: the table of
	/// <see cref="AppendTable"/> starts at it, so a decoder reads the table at a character less this.
	/// </summary>
	public const char Lowest = '0';

	/// <summary>
	/// The highest character of <see cref="Alphabet"/>, <c>'z'</c>, where the table of
	/// <see cref="AppendTable"/> ends.
	/// </summary>
	public const char Highest = 'z';

	/// <summary>
	/// Appends <paramref name="numbers"/> as one string literal, quotes included, followed by
	/// <c>u8</c> where <paramref name="utf8"/> says the literal is a UTF-8 one.
	/// </summary>
	public static void Append(StringBuilder line, IEnumerable<int> numbers, bool utf8)
	{
		var groups = new Stack<int>();

		line.Append('"');

		foreach (var number in numbers)
		{
			for (var value = (uint)(number + 1); groups.Count == 0 || value != 0; value >>= Bits)
				groups.Push((int)(value & ((1 << Bits) - 1)));

			while (groups.Count > 0)
			{
				var group = groups.Pop();

				line.Append(Alphabet[(group | (groups.Count > 0 ? More : 0x40)) - 0x40]);
			}
		}

		line.Append('"');

		if (utf8)
			line.Append("u8");
	}

	/// <summary>How many bytes <paramref name="number"/> is spelled in.</summary>
	public static int Width(int number)
	{
		var width = 1;

		for (var value = (uint)(number + 1) >> Bits; value != 0; value >>= Bits)
			width++;

		return width;
	}

	/// <summary>
	/// The byte, <c>0x40</c> to <c>0x7F</c>, that <paramref name="character"/> stands for in a
	/// spelling; -1 for a character that is not in <see cref="Alphabet"/>.
	/// </summary>
	public static int Byte(char character)
	{
		var at = Alphabet.IndexOf(character);

		return at < 0 ? -1 : 0x40 + at;
	}

	/// <summary>
	/// Appends <see cref="Alphabet"/> as a UTF-8 literal where <paramref name="utf8"/> says the
	/// consumer's C# has them, and as an array of its bytes otherwise: what a decoder finds a
	/// character in, its place there being the byte it stands for less <c>0x40</c>.
	/// </summary>
	/// <remarks>
	/// The array is assigned to a <c>ReadOnlySpan&lt;byte&gt;</c>, which makes it data in the image
	/// as the literal is: neither goes into the heap of user strings, which an ordinary string
	/// below C# 11 would add to.
	/// </remarks>
	public static void AppendAlphabet(StringBuilder line, bool utf8)
	{
		if (utf8)
		{
			line.Append('"').Append(Alphabet).Append("\"u8");

			return;
		}

		line.Append("new byte[] { ");

		for (var at = 0; at < Alphabet.Length; at++)
		{
			if (at > 0)
				line.Append(", ");

			line.Append(((int)Alphabet[at]).ToString(CultureInfo.InvariantCulture));
		}

		line.Append(" }");
	}

	/// <summary>
	/// Appends, as a UTF-8 literal, the table a decoder turns a character of a spelling back into
	/// its byte through: the byte of each character from <see cref="Lowest"/> to
	/// <see cref="Highest"/>, read at the character less <see cref="Lowest"/>.
	/// </summary>
	/// <remarks>
	/// For a decoder that reads many characters, the lexer's, where a load from a table costs less
	/// than finding the character in <see cref="Alphabet"/>. The byte of a letter, <c>'@'</c> or
	/// <c>'_'</c> is the character itself, so most of the literal is written as itself and only the
	/// ten bytes the digits stand for are escapes; a character outside the alphabet is never read
	/// and is given <c>0x40</c>, <c>'@'</c>.
	/// </remarks>
	public static void AppendTable(StringBuilder line)
	{
		line.Append('"');

		for (var character = Lowest; character <= Highest; character++)
		{
			var value = Byte(character) is var known and >= 0 ? known : 0x40;

			if ((char)value is '@' or '_' or >= 'A' and <= 'Z' or >= 'a' and <= 'z')
				line.Append((char)value);
			else
				line.Append("\\u").Append(value.ToString("X4", CultureInfo.InvariantCulture));
		}

		line.Append("\"u8");
	}
}
