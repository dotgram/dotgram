using System;

namespace DotGram.Markdown;

/// <summary>
/// The named and numeric character references a Markdown text may write: <c>&amp;copy;</c>,
/// <c>&amp;#169;</c> and <c>&amp;#xA9;</c> are the same character.
/// </summary>
/// <remarks>
/// The names are those of the HTML specification that end in a semicolon (<c>Entities.Table.cs</c>,
/// written from WHATWG's table). A numeric reference that names no character — zero, a surrogate,
/// or past the last code point — stands for the replacement character, as the specification says.
/// </remarks>
static partial class Entities
{
	const string Replacement = "\uFFFD";

	/// <summary>
	/// What the name stands for, or <c>null</c> where it is no name of the table. The name is given
	/// without its <c>&amp;</c> and <c>;</c>.
	/// </summary>
	public static string? Find(string name)
	{
		var low  = 0;
		var high = Table.Length / 2 - 1;

		while (low <= high)
		{
			var middle     = low + (high - low) / 2;
			var comparison = string.CompareOrdinal(Table[2 * middle], name);

			if (comparison == 0)
				return Table[2 * middle + 1];

			if (comparison < 0)
				low = middle + 1;
			else
				high = middle - 1;
		}

		return null;
	}

	/// <summary>
	/// What a reference stands for, given what follows its <c>&amp;</c> through its <c>;</c> — a
	/// name, <c>#</c> and decimal digits, or <c>#x</c> and hexadecimal ones — or <c>null</c> where
	/// it is empty or names no character of the table.
	/// </summary>
	public static string? Reference(string body)
	{
		if (body.Length < 2)
			return null;

		if (body[0] != '#')
			return Find(body.Substring(0, body.Length - 1));

		return body[1] is 'x' or 'X'
			? Numeric(body.Substring(2, body.Length - 3), 16)
			: Numeric(body.Substring(1, body.Length - 2), 10);
	}

	/// <summary>How many names the table holds.</summary>
	public static int Count => Table.Length / 2;

	/// <summary>The name at <paramref name="index"/> of the table's order, and what it stands for.</summary>
	public static (string Name, string Value) At(int index)
	{
		return (Table[2 * index], Table[2 * index + 1]);
	}

	/// <summary>The character a numeric reference names, its digits read in <paramref name="radix"/> (10 or 16).</summary>
	public static string Numeric(string digits, int radix)
	{
		var code = 0;

		foreach (var digit in digits)
		{
			code = code * radix + Digit(digit);

			// Seven decimal digits or six hexadecimal ones can name no more than this; past the
			// last code point the value only has to stay out of range.
			if (code > 0x10FFFF)
				return Replacement;
		}

		if (code == 0 || code is >= 0xD800 and <= 0xDFFF)
			return Replacement;

		return char.ConvertFromUtf32(code);
	}

	static int Digit(char digit)
	{
		return digit switch
		{
			>= '0' and <= '9' => digit - '0',
			>= 'a' and <= 'f' => digit - 'a' + 10,
			_                 => digit - 'A' + 10,
		};
	}
}
