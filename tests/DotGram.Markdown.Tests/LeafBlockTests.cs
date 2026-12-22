using System;
using System.Linq;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>
/// Fenced code, HTML blocks and link reference definitions past what the specification's examples
/// show: tabs in a fence's indentation, line endings other than a line feed, the bounds of a label,
/// and what follows a definition.
/// </summary>
public sealed class LeafBlockTests
{
	[Theory]
	// A fence never closed runs to the end of the text, its last line ending there too.
	[InlineData("```\nabc",            "<pre><code>abc\n</code></pre>\n")]
	// The fence's indentation is taken from each line in columns; a tab it takes only part of
	// leaves the rest of its columns as spaces.
	[InlineData(" ```\n\tx\n```",      "<pre><code>   x\n</code></pre>\n")]
	[InlineData("  ```\n \tx\n```",    "<pre><code>  x\n</code></pre>\n")]
	[InlineData("```\ta b\t\n```",     "<pre><code class=\"language-a\"></code></pre>\n")]
	[InlineData("```\r\na\r\n```\r\n", "<pre><code>a\n</code></pre>\n")]
	[InlineData("~~~\r\na\rb\r~~~",    "<pre><code>a\nb\n</code></pre>\n")]
	public void A_fenced_block(string markdown, string html)
	{
		Assert.Equal(html, HtmlRenderer.Render(MarkdownParser.Parse(markdown)));
	}

	[Theory]
	[InlineData("<div>\r\nx\r\n\r\ny\r\n",  "<div>\nx\n<p>y</p>\n")]
	[InlineData("<div>",                    "<div>\n")]
	[InlineData("<!-- a\r\nb -->c\r\nd",    "<!-- a\nb -->c\n<p>d</p>\n")]
	[InlineData("<a b='c' d=e f>\nx\n\ny",  "<a b='c' d=e f>\nx\n<p>y</p>\n")]
	[InlineData("<a b=>\nx",                "<p>&lt;a b=&gt;\nx</p>\n")]
	// A tag begins a block of the seventh kind only where it is whole on its first line; inline, a
	// line ending may stand inside one.
	[InlineData("<a\nb='c'>\nx",           "<p><a\nb='c'>\nx</p>\n")]
	[InlineData("<a b='c\nd'>\nx",         "<p><a b='c\nd'>\nx</p>\n")]
	// The seventh kind begins with any closing tag.
	[InlineData("</pre>\nx",                "</pre>\nx\n")]
	public void An_HTML_block(string markdown, string html)
	{
		Assert.Equal(html, HtmlRenderer.Render(MarkdownParser.Parse(markdown)));
	}

	/// <summary>
	/// An open or closing tag of one of the names the first kind begins with, where the first kind
	/// does not take it, begins a block of the seventh, as cmark, commonmark.js and markdown-it read
	/// it: the specification's parenthetical that leaves those names out is read as giving them to
	/// the first kind, which is tried before.
	/// </summary>
	[Theory]
	[InlineData("<pre/>\nx",          "<pre/>\nx\n")]
	[InlineData("<script />\nx",      "<script />\nx\n")]
	[InlineData("</style>\nx",        "</style>\nx\n")]
	public void A_tag_of_the_first_kinds_names_begins_a_block_of_the_seventh(string markdown, string html)
	{
		Assert.Equal(html, HtmlRenderer.Render(MarkdownParser.Parse(markdown)));
	}

	/// <summary>
	/// What follows a definition on the next line is the rest of the paragraph the definition began,
	/// never a block of its own that may not interrupt a paragraph: a line indented four columns is
	/// not code, and a line that is only a tag is not an HTML block. A definition there is one.
	/// </summary>
	[Theory]
	[InlineData("[a]: /a\n    [b]: /b",   "LinkReferenceDefinition LinkReferenceDefinition")]
	[InlineData("[a]: /a\n    code",      "LinkReferenceDefinition Paragraph")]
	[InlineData("[a]: /a\n<custom-tag>",  "LinkReferenceDefinition Paragraph")]
	[InlineData("[a]: /a\n# b",           "LinkReferenceDefinition Heading")]
	[InlineData("[a]: /a\n\n    code",    "LinkReferenceDefinition CodeBlock")]
	public void What_follows_a_definition(string markdown, string kinds)
	{
		Assert.Equal(kinds, string.Join(" ", MarkdownParser.Parse(markdown).Content.Select(static node => node.Kind)));
	}

	/// <summary>
	/// A setext underline after lines that are only definitions underlines nothing: it is read as
	/// the next block, as cmark reads '=' and commonmark.js and markdown-it read '-'. After other
	/// lines too, the definitions come out first and the rest is the heading.
	/// </summary>
	[Theory]
	[InlineData("[a]: /a\n===\n[a]",  "LinkReferenceDefinition Paragraph")]
	[InlineData("[a]: /a\n---",        "LinkReferenceDefinition ThematicBreak")]
	[InlineData("[a]: /a\n--",         "LinkReferenceDefinition Paragraph")]
	[InlineData("[a]: /a\nb\n===",     "LinkReferenceDefinition Heading")]
	[InlineData("[a]: /a\n[b]: /b\n=", "LinkReferenceDefinition LinkReferenceDefinition Paragraph")]
	public void An_underline_after_definitions(string markdown, string kinds)
	{
		Assert.Equal(kinds, string.Join(" ", MarkdownParser.Parse(markdown).Content.Select(static node => node.Kind)));
	}

	/// <summary>
	/// A definition spans its text from its label to the end of its destination or title; the rest
	/// of the paragraph spans its lines from the indentation of the first.
	/// </summary>
	[Fact]
	public void A_definition_and_the_rest_of_its_paragraph_span_their_lines()
	{
		var content = MarkdownParser.Parse(" [a]:\n  /u 't'  \n  b\nc").Content;

		Assert.Equal((1, 13), (content[0].Start, content[0].Length));
		Assert.Equal((17, 5), (content[1].Start, content[1].Length));
	}

	[Theory]
	[InlineData("[a]: /u 'x\r\n  y'\r\n", "x\ny")]
	[InlineData("[a]: /u\n  (x\n\ty)",    "x\ny")]
	[InlineData("[a]: /u \"x\\\"&amp;\"", "x\"&")]
	public void A_title_over_lines_is_without_their_indentation(string markdown, string title)
	{
		Assert.Equal(title, Single(markdown).Title);
	}

	[Theory]
	[InlineData("[a]: <b c>",  "b c")]
	[InlineData("[a]:/u",      "/u")]
	[InlineData("[a]: /u\\(",  "/u(")]
	[InlineData("[a]: /(u())", "/(u())")]
	public void A_destination(string markdown, string destination)
	{
		Assert.Equal(destination, Single(markdown).Destination);
	}

	[Theory]
	[InlineData("[a]: /u(")]
	[InlineData("[a]: /u)")]
	[InlineData("[a]: <b\nc>")]
	[InlineData("[a]: /u \"t\"x")]
	[InlineData("[ \t]: /u")]
	[InlineData("[a\n\nb]: /u")]
	public void Not_a_definition(string markdown)
	{
		Assert.Empty(MarkdownParser.Parse(markdown).Definitions);
	}

	[Fact]
	public void A_label_has_at_most_999_characters()
	{
		Assert.Single(MarkdownParser.Parse("[" + new string('x', 999) + "]: /u").Definitions);
		Assert.Empty(MarkdownParser.Parse("[" + new string('x', 1000) + "]: /u").Definitions);
	}

	[Fact]
	public void Labels_that_match_are_the_first_definitions()
	{
		var definitions = MarkdownParser.Parse("[Foo \t Bar]: /1\n[foo\nbar]: /2\n[FOO BAR ]: /3").Definitions;

		Assert.Equal("/1", Assert.Single(definitions).Value.Destination);
		Assert.Equal("foo bar", definitions.Keys.Single());
	}

	static LinkReferenceDefinition Single(string markdown)
	{
		return Assert.Single(MarkdownParser.Parse(markdown).Definitions).Value;
	}
}
