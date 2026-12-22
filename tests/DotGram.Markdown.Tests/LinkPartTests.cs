using System;
using System.Text;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>
/// A link's destination, title and label, each read from where it begins in a text that goes on
/// after it, as whatever finds a link's brackets will read them.
/// </summary>
/// <remarks>
/// A case is the text with a <c>|</c> where the reading begins (the <c>|</c> is no part of the text),
/// and what the reading gives: its value and the text it read, or <c>null</c> where it refuses.
/// </remarks>
public sealed class LinkPartTests
{
	[Theory]
	// Between angle brackets: anything but a line ending or an unescaped bracket, even nothing.
	[InlineData("[a](|<b c>)",           "b c",       "<b c>")]
	[InlineData("[a](|<>)",              "",          "<>")]
	[InlineData("[a](|<b\\>c>)",         "b>c",       "<b\\>c>")]
	[InlineData("[a](|<b\\c>)",          "b\\c",      "<b\\c>")]
	[InlineData("[a](|<b&amp;c>)",       "b&c",       "<b&amp;c>")]
	[InlineData("[a](|<b\nc>)",          null,        null)]
	[InlineData("[a](|<b<c>)",           null,        null)]
	[InlineData("[a](|<b)",              null,        null)]
	// Bare: up to a space, a control character, or a parenthesis that closes the link.
	[InlineData("[a](|b c)",             "b",         "b")]
	[InlineData("[a](|b\tc)",            "b",         "b")]
	[InlineData("[a](|b)c",              "b",         "b")]
	[InlineData("[a](|b(c)d) e",         "b(c)d",     "b(c)d")]
	[InlineData("[a](|b((c))d)",         "b((c))d",   "b((c))d")]
	[InlineData("[a](|b\\(c) d",         "b(c",       "b\\(c")]
	[InlineData("[a](|b\\)c)",           "b)c",       "b\\)c")]
	[InlineData("[a](|b\\\\)c)",         "b\\",       "b\\\\")]
	[InlineData("[a](|b&ouml;\\*c)",     "b\u00F6*c", "b&ouml;\\*c")]
	[InlineData("[a](|b&nosuch;)",       "b&nosuch;", "b&nosuch;")]
	// An opening parenthesis left open at the end refuses it, and so does nothing at all.
	[InlineData("[a](|b(c d)",           null,        null)]
	[InlineData("[a](|b(c",              null,        null)]
	[InlineData("[a](|)",                null,        null)]
	[InlineData("[a](| b)",              null,        null)]
	// A bare one may not begin with '<', even where the bracketed one is not closed.
	[InlineData("[a](|<b c)",            null,        null)]
	// Read after a backslash, the first character is not escaped by it.
	[InlineData("\\|(b)c) d",            "(b)c",      "(b)c")]
	[InlineData("\\|\\(b) d",            "(b",        "\\(b")]
	public void A_destination(string marked, string? value, string? read)
	{
		var (text, at) = Marked(marked);

		var context  = new InlineContext(text);
		var position = at;

		Assert.Equal(value is not null, MarkdownInlines.TryParseLinkDestination(text, ref position, context, out var actual));

		if (value is null)
			return;

		Assert.Equal(value, actual);
		Assert.Equal(read, text.Substring(at, position - at));
	}

	[Theory]
	[InlineData("[a](b |\"c d\")",          "c d",       "\"c d\"")]
	[InlineData("[a](b |'c\"d')",           "c\"d",      "'c\"d'")]
	[InlineData("[a](b |(c\"d))",           "c\"d",      "(c\"d)")]
	[InlineData("[a](b |\"c\\\"d\")",       "c\"d",      "\"c\\\"d\"")]
	[InlineData("[a](b |\"c&quot;\\*\\d\")", "c\"*\\d",  "\"c&quot;\\*\\d\"")]
	[InlineData("[a](b |\"c\nd\")",         "c\nd",      "\"c\nd\"")]
	[InlineData("[a](b |\"\")",             "",          "\"\"")]
	// Parentheses inside parentheses only escaped; an unclosed one is no title.
	[InlineData("[a](b |(c\\(d\\)))",       "c(d)",      "(c\\(d\\))")]
	[InlineData("[a](b |(c(d)))",           null,        null)]
	[InlineData("[a](b |\"c)",              null,        null)]
	[InlineData("[a](b |\"c\\\")",          null,        null)]
	[InlineData("[a](b |c)",                null,        null)]
	public void A_title(string marked, string? value, string? read)
	{
		var (text, at) = Marked(marked);

		var position = at;

		Assert.Equal(value is not null, MarkdownInlines.TryParseLinkTitle(text, ref position, out var actual));

		if (value is null)
			return;

		Assert.Equal(value, actual);
		Assert.Equal(read, text.Substring(at, position - at));
	}

	[Theory]
	// A label is given as written: escapes are matched as they stand.
	[InlineData("[a]|[b c]",             "b c")]
	[InlineData("[a]|[b\\]c] d",         "b\\]c")]
	[InlineData("[a]|[b\\[c]",           "b\\[c")]
	[InlineData("[a]|[b\\\\]c]",         "b\\\\")]
	[InlineData("[a]|[b&amp;\nc]",       "b&amp;\nc")]
	[InlineData("[a]|[b[c]",             null)]
	[InlineData("[a]|[]",                null)]
	[InlineData("[a]|[ \n\t]",           null)]
	[InlineData("[a]|[b",                null)]
	public void A_label(string marked, string? value)
	{
		var (text, at) = Marked(marked);

		var position = at;

		Assert.Equal(value is not null, MarkdownInlines.TryParseLinkLabel(text, ref position, out var actual));

		if (value is null)
			return;

		Assert.Equal(value, actual);
		Assert.Equal($"[{value}]", text.Substring(at, position - at));
	}

	[Fact]
	public void A_label_is_at_most_999_characters()
	{
		var longest  = $"[{new string('a', 999)}]";
		var longer   = $"[{new string('a', 1000)}]";
		var position = 0;

		Assert.True(MarkdownInlines.TryParseLinkLabel(longest, ref position, out _));
		Assert.Equal(longest.Length, position);

		position = 0;

		Assert.False(MarkdownInlines.TryParseLinkLabel(longer, ref position, out _));
	}

	[Theory]
	[InlineData("a\\*b&amp;c\\d&nosuch;&#x41;&#65;&#0;\\", "a*b&c\\d&nosuch;AA\uFFFD\\")]
	[InlineData("",                                    "")]
	public void A_literal_resolves_escapes_and_references(string text, string value)
	{
		Assert.Equal(value, MarkdownInlines.TryParseLiteral(text).Value);
	}

	/// <summary>
	/// The index a bare destination is looked up in, held to a reading a character at a time from
	/// every position of every text of the characters that matter, up to a length.
	/// </summary>
	[Fact]
	public void A_bare_destination_ends_where_a_reading_a_character_at_a_time_ends()
	{
		const string Alphabet = "()\\ ab";
		const int    Longest  = 7;

		var checkedTexts = 0;

		for (var length = 1; length <= Longest; length++)
		{
			var digits = new int[length];

			while (true)
			{
				var text = new StringBuilder(length);

				foreach (var digit in digits)
					text.Append(Alphabet[digit]);

				Compare(text.ToString());
				checkedTexts++;

				var place = 0;

				while (place < length && ++digits[place] == Alphabet.Length)
					digits[place++] = 0;

				if (place == length)
					break;
			}
		}

		Assert.True(checkedTexts > 100_000, $"Only {checkedTexts} texts.");
	}

	/// <summary>A window short of the text is read only as far as the window: what lies past it is not there.</summary>
	[Theory]
	[InlineData("b c",   0, 1, "b")]
	[InlineData("b(c)d", 0, 2, null)]
	[InlineData("b(c)d", 0, 4, "b(c)")]
	[InlineData("b)c)",  0, 3, "b")]
	public void A_destination_in_a_window(string text, int at, int length, string? value)
	{
		var position = at;
		var context  = new InlineContext(text);

		Assert.Equal(value is not null, MarkdownInlines.TryParseLinkDestination(text, ref position, length, context, out var actual));

		if (value is not null)
			Assert.Equal(value, actual);
	}

	static void Compare(string text)
	{
		var context = new InlineContext(text);

		for (var at = 0; at < text.Length; at++)
		{
			var position = at;
			var expected = Reference(text, at);
			var read     = MarkdownInlines.TryParseLinkDestination(text, ref position, context, out _);

			Assert.True(read == expected >= 0, $"'{text}' from {at}: read {read}, expected the end {expected}.");

			if (read)
				Assert.True(position == expected, $"'{text}' from {at}: ended at {position}, expected {expected}.");
		}
	}

	/// <summary>Where a bare destination from <paramref name="at"/> ends, as the specification describes it, or -1.</summary>
	static int Reference(string text, int at)
	{
		if (text[at] == '<')
			return -1;

		var depth = 0;
		var index = at;

		while (index < text.Length && text[index] > ' ')
		{
			if (text[index] == '\\' && index + 1 < text.Length && char.IsPunctuation(text[index + 1]))
			{
				index += 2;

				continue;
			}

			if (text[index] == '(')
			{
				depth++;
			}
			else if (text[index] == ')')
			{
				if (depth == 0)
					break;

				depth--;
			}

			index++;
		}

		return depth == 0 && index > at ? index : -1;
	}

	/// <summary>The text with the <c>|</c> left out, and where it stood.</summary>
	static (string Text, int At) Marked(string marked)
	{
		var at = marked.IndexOf('|');

		return (marked.Remove(at, 1), at);
	}
}
