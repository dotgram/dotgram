using System;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>
/// Whether a run of <c>*</c> or <c>_</c> may open or close, read by code point: a character outside
/// the Basic Multilingual Plane is one character, of its own category, and not two surrogates of none.
/// </summary>
public sealed class EmphasisTests
{
	[Theory]
	// A symbol (So) and a punctuation mark (Po) outside the plane, between letters: a run beside one
	// is punctuation on that side and a letter on the other, which neither opens nor closes.
	[InlineData("a*\U0001F600*a",  "<p>a*\U0001F600*a</p>\n")]
	[InlineData("a*\U00010100*a",  "<p>a*\U00010100*a</p>\n")]
	[InlineData("a_\U0001D11E_a",  "<p>a_\U0001D11E_a</p>\n")]
	// A letter (Lu) outside the plane is a letter: the same text is emphasis.
	[InlineData("a*\U0001D400*a",  "<p>a<em>\U0001D400</em>a</p>\n")]
	// Punctuation outside the plane on the outer side of each run, whitespace or the text's end on the other.
	[InlineData("\U0001F600*a*\U0001F600", "<p>\U0001F600<em>a</em>\U0001F600</p>\n")]
	[InlineData("\U00010100**a**\U00010100", "<p>\U00010100<strong>a</strong>\U00010100</p>\n")]
	// An underscore beside a symbol is beside punctuation, so it may open inside what looks like a word.
	[InlineData("\U0001F600_a_\U0001F600", "<p>\U0001F600<em>a</em>\U0001F600</p>\n")]
	public void A_character_outside_the_plane_is_read_whole(string markdown, string html)
	{
		Assert.Equal(html, HtmlRenderer.Render(MarkdownParser.Parse(markdown)));
	}

	/// <summary>Strong emphasis nested 32,000 deep is read and written with no stack the text decides the depth of.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Nesting_as_deep_as_the_text_is_long_is_no_stack_overflow(bool oneRun)
	{
		const int Depth = 32_000;

		var markdown = oneRun
			? new string('*', 2 * Depth) + "a" + new string('*', 2 * Depth)
			: string.Concat(Repeated("**a ", Depth)) + "b" + string.Concat(Repeated(" a**", Depth));

		var html = HtmlRenderer.Render(MarkdownParser.Parse(markdown));

		Assert.StartsWith("<p><strong>", html, StringComparison.Ordinal);
		Assert.Equal(Depth, Count(html, "<strong>"));
		Assert.Equal(Depth, Count(html, "</strong>"));
	}

	static string[] Repeated(string text, int count)
	{
		var result = new string[count];

		Array.Fill(result, text);

		return result;
	}

	static int Count(string text, string what)
	{
		var count = 0;

		for (var at = text.IndexOf(what, StringComparison.Ordinal); at >= 0; at = text.IndexOf(what, at + what.Length, StringComparison.Ordinal))
			count++;

		return count;
	}
}
