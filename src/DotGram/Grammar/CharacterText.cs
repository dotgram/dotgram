using System;
using System.Globalization;

namespace DotGram.Grammar;

/// <summary>
/// How an "Unexpected character" message writes the character between its quotes. Expected sets share
/// only <see cref="Escape"/>: they write every other character as the grammar wrote it.
/// </summary>
static class CharacterText
{
	/// <summary>
	/// The escape C# gives a character by name — the quote, the backslash, a tab, CR and LF — or null.
	/// </summary>
	public static string? Escape(char value)
	{
		return value switch
		{
			'\n' => @"\n",
			'\r' => @"\r",
			'\t' => @"\t",
			'\'' => @"\'",
			'\\' => @"\\",
			_    => null,
		};
	}

	/// <summary>
	/// What stands between the quotes for the character at <paramref name="at"/>: an escape, its code
	/// where it has no visible form, or the character itself — both halves of a surrogate pair.
	/// </summary>
	/// <remarks>
	/// The parser a grammar cut in two generates says the same of the character no token begins with,
	/// written out as a method by the emitter.
	/// </remarks>
	public static string Shown(string text, int at)
	{
		var value = text[at];

		if (Escape(value) is { } escape)
			return escape;

		if (char.IsSurrogatePair(text, at))
			return text.Substring(at, 2);

		// A control, a format character, a lone surrogate, or a separator other than the space.
		return value != ' ' && char.GetUnicodeCategory(value)
				is >= UnicodeCategory.SpaceSeparator and <= UnicodeCategory.Surrogate
			? $"\\u{(int)value:X4}"
			: value.ToString();
	}
}
