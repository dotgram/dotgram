using System;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>Code spans past what the specification's examples show: where the closer is found, and what a continuation line brings.</summary>
public sealed class CodeSpanTests
{
	[Theory]
	// An opener shortened by an escape before it is as long as what is left of the run.
	[InlineData("\\``a`",     "<p>`<code>a</code></p>\n")]
	[InlineData("\\```a``",   "<p>`<code>a</code></p>\n")]
	// A run of another length inside the span is content, and the first run of the opener's length closes.
	[InlineData("`a``b`c`",   "<p><code>a``b</code>c`</p>\n")]
	[InlineData("``a`b``",    "<p><code>a`b</code></p>\n")]
	// A run longer than the opener's is not its closer, though it begins with one.
	[InlineData("`a``",       "<p>`a``</p>\n")]
	// Runs with no closer are text, each of its own length, and a later span still closes.
	[InlineData("e`e``e```e``", "<p>e`e<code>e```e</code></p>\n")]
	public void The_closer_is_the_first_later_run_of_the_openers_length(string markdown, string html)
	{
		Assert.Equal(html, HtmlRenderer.Render(MarkdownParser.Parse(markdown)));
	}

	/// <summary>
	/// What stands before a continuation line's text inside a code span. The reference
	/// implementations differ: cmark (<c>S_advance_offset</c> to <c>first_nonspace</c> before every
	/// <c>add_line</c> of a paragraph, blocks.c) and commonmark.js (<c>advanceNextNonspace</c> on both
	/// ways out of the loop over block starts in <c>incorporateLine</c>, blocks.js) leave out the
	/// spaces and tabs a paragraph's line begins with, so the span sees none of them; markdown-it keeps
	/// them (<c>getLines</c> with the block's indentation only), and would write <c>aa  </c>,
	/// <c> \t</c> and <c>\t #*\`*     b</c> here. The specification has no example that tells them
	/// apart; this parser reads as cmark and commonmark.js do.
	/// </summary>
	[Theory]
	[InlineData("``aa\n `` =",              "<p><code>aa </code> =</p>\n")]
	[InlineData("``\n\t``",                 "<p><code> </code></p>\n")]
	[InlineData("&``\t #*\\`*\n    b``",    "<p>&amp;<code>\t #*\\`* b</code></p>\n")]
	public void A_continuation_lines_indentation_is_not_the_spans(string markdown, string html)
	{
		Assert.Equal(html, HtmlRenderer.Render(MarkdownParser.Parse(markdown)));
	}
}
