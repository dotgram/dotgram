using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// No refusal of a shipped parser over tokens names a kind by its number. A token parser reads kinds numbered from
/// one, and a node over kinds printed as written prints each kind as the character its number is: a control
/// character, or one past ASCII once there are more than a hundred kinds — `?!['\u0001'..'\u00B3']`,
/// `?='\u0442' &amp; '\u0538'`. Said by name, a kind is a class (`Word`) or the literal it was made for, and no literal of
/// these grammars holds such a character.
/// </summary>
/// <remarks>
/// Read from what the generator wrote into each package (FrameworkTextTests.GeneratedSources): every item of every
/// set a refusal can name, in each token grammar's parser. A class of characters is one of the lexer's, not of the
/// kinds, and keeps the characters it was written with (`['\u0080'..'\uFFFF']`): over kinds an element is said by the
/// names of the kinds it admits, never as a class, so an item that is a class alone is the lexer's and is not asked.
/// </remarks>
public sealed class RawKindTests
{
	[Theory]
	[InlineData("DotGram.Sql", "TransactSqlParser")]
	[InlineData("DotGram.Sql", "PostgreSqlParser")]
	[InlineData("DotGram.Sql", "Sql92Parser")]
	[InlineData("DotGram.Sql", "SqlStandardParser")]
	[InlineData("DotGram.ExpressionLanguage", "ExpressionParser")]
	[InlineData("DotGram.QueryLanguage", "QlGrammar")]
	public void A_token_parser_names_no_kind_by_its_number(string package, string parser)
	{
		var sources = FrameworkTextTests.GeneratedSources(FrameworkTextTests.Built("DotGramNewest", package))
			.Where(one => one.Key.EndsWith("." + parser + ".g.cs", StringComparison.Ordinal))
			.ToList();

		Assert.NotEmpty(sources);

		var raw = new List<string>();

		foreach (var (_, text) in sources)
			foreach (var line in text.Split('\n'))
			{
				var item = line.Trim();

				// An item of the sets is a string literal on a line of its own. One that is a class alone is the lexer's: over
				// kinds an element is said by the names of the kinds it admits, never as a class.
				if (!item.StartsWith('"') || item.StartsWith("\"[", StringComparison.Ordinal) && item.TrimEnd(',').EndsWith("]\"", StringComparison.Ordinal))
					continue;

				if (Quoted.Matches(item).Any(static one => Kind(Character(one))))
					raw.Add(item);
			}

		Assert.True(raw.Count == 0, string.Join(Environment.NewLine, raw));
	}

	/// <summary>A character as the generated source quotes it in an item: `'\\u0004'`, `'\u0442'`, `'\\n'` or itself.</summary>
	static readonly Regex Quoted = new(@"'(?:\\\\u(?<hex>[0-9A-Fa-f]{4})|\\u(?<hex>[0-9A-Fa-f]{4})|\\\\(?<escape>[nrtfvab0])|(?<plain>[^'\\]))'");

	static char Character(Match quoted)
	{
		if (quoted.Groups["hex"].Success)
			return (char)Convert.ToInt32(quoted.Groups["hex"].Value, 16);

		if (quoted.Groups["escape"].Success)
			return quoted.Groups["escape"].Value[0] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 'f' => '\f', 'v' => '\v', 'a' => '\a', 'b' => '\b', _ => '\0' };

		return quoted.Groups["plain"].Value[0];
	}

	/// <summary>
	/// Whether a quoted character can only be a kind printed by its number: a control but a tab or a line ending, or one
	/// past ASCII that is no space or line ending — what the lexer's own classes of spaces and line endings hold. A
	/// kind whose number is a tab, a line ending or printable ASCII is not told apart from a character so.
	/// </summary>
	static bool Kind(char quoted)
	{
		return quoted < ' ' ? quoted is not ('\t' or '\n' or '\r') : quoted > '~' && !char.IsWhiteSpace(quoted) && quoted is not ('\u200B' or '\uFEFF');
	}
}
