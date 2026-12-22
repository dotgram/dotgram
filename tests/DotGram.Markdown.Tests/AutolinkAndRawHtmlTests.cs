using System;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>Autolinks and raw HTML past what the specification's examples show: their bounds, their ends, and how a destination is written as a URL.</summary>
public sealed class AutolinkAndRawHtmlTests
{
	[Theory]
	// A scheme is two to 32 characters, the first a letter.
	[InlineData("<ab:c>",                        "<p><a href=\"ab:c\">ab:c</a></p>\n")]
	[InlineData("<abcdefghijabcdefghijabcdefghijab:c>", "<p><a href=\"abcdefghijabcdefghijabcdefghijab:c\">abcdefghijabcdefghijabcdefghijab:c</a></p>\n")]
	[InlineData("<abcdefghijabcdefghijabcdefghijabc:c>", "<p>&lt;abcdefghijabcdefghijabcdefghijabc:c&gt;</p>\n")]
	[InlineData("<1a:c>",                        "<p>&lt;1a:c&gt;</p>\n")]
	// Nothing after the colon is still a URI.
	[InlineData("<ab:>",                         "<p><a href=\"ab:\">ab:</a></p>\n")]
	// A control character ends it, and so does a line ending.
	[InlineData("<ab:c\u007Fd>",                 "<p>&lt;ab:c\u007Fd&gt;</p>\n")]
	[InlineData("<ab:c\nd>",                     "<p>&lt;ab:c\nd&gt;</p>\n")]
	// A '<' that opens none is text, and the next one may open one.
	[InlineData("<<ab:c>",                       "<p>&lt;<a href=\"ab:c\">ab:c</a></p>\n")]
	// An email address's labels: letters, digits and inner hyphens, at most 63 characters each.
	[InlineData("<a@b-c.d>",                     "<p><a href=\"mailto:a@b-c.d\">a@b-c.d</a></p>\n")]
	[InlineData("<a@-b.c>",                      "<p>&lt;a@-b.c&gt;</p>\n")]
	[InlineData("<a@b-.c>",                      "<p>&lt;a@b-.c&gt;</p>\n")]
	[InlineData("<a@b.>",                        "<p>&lt;a@b.&gt;</p>\n")]
	[InlineData("<a@b>",                         "<p><a href=\"mailto:a@b\">a@b</a></p>\n")]
	public void An_autolink_is_bounded_as_the_specification_says(string markdown, string html)
	{
		Assert.Equal(html, Rendered(markdown));
	}

	[Fact]
	public void A_domain_label_is_at_most_63_characters()
	{
		var longest = new string('b', 63);
		var longer  = new string('b', 64);

		Assert.Equal($"<p><a href=\"mailto:a@{longest}.c\">a@{longest}.c</a></p>\n", Rendered($"<a@{longest}.c>"));
		Assert.Equal($"<p>&lt;a@{longer}.c&gt;</p>\n", Rendered($"<a@{longer}.c>"));
	}

	[Theory]
	// What a URL keeps stays; a percent sign before two hexadecimal digits stays; the rest is
	// encoded, a character beyond ASCII as its UTF-8 bytes, a lone surrogate as the replacement
	// character's.
	[InlineData("<ab:a%20b>",           "ab:a%20b",                 "ab:a%20b")]
	[InlineData("<ab:a%2xb>",           "ab:a%252xb",               "ab:a%2xb")]
	[InlineData("<ab:\u00E9>",          "ab:%C3%A9",                "ab:\u00E9")]
	[InlineData("<ab:\U0001F600>",      "ab:%F0%9F%98%80",          "ab:\U0001F600")]
	[InlineData("<ab:[]\"{}|^`>",       "ab:%5B%5D%22%7B%7D%7C%5E%60", "ab:[]&quot;{}|^`")]
	[InlineData("<ab:a&b>",             "ab:a&amp;b",               "ab:a&amp;b")]
	public void A_destination_is_written_as_a_url(string markdown, string href, string text)
	{
		Assert.Equal($"<p><a href=\"{href}\">{text}</a></p>\n", Rendered(markdown));
	}

	[Theory]
	// A comment closes on its first "-->", the special short forms included.
	[InlineData("a <!----> b",                 "<p>a <!----> b</p>\n")]
	[InlineData("a <!-- b --->",               "<p>a <!-- b ---></p>\n")]
	[InlineData("a <!-- b <!-- c --> d",       "<p>a <!-- b <!-- c --> d</p>\n")]
	[InlineData("a <!-- b",                    "<p>a &lt;!-- b</p>\n")]
	// An instruction closes on the first "?>" after its "<?".
	[InlineData("a <?> b",                     "<p>a &lt;?&gt; b</p>\n")]
	[InlineData("a <??> b",                    "<p>a <??> b</p>\n")]
	[InlineData("a <?x <?y?> b",               "<p>a <?x <?y?> b</p>\n")]
	// A CDATA section closes on its first "]]>".
	[InlineData("a <![CDATA[]]> b",            "<p>a <![CDATA[]]> b</p>\n")]
	[InlineData("a <![CDATA[ b ]] >",          "<p>a &lt;![CDATA[ b ]] &gt;</p>\n")]
	// A declaration is "<!", a letter, and anything up to the first '>'.
	[InlineData("a <!b> c",                    "<p>a <!b> c</p>\n")]
	[InlineData("a <!> c",                     "<p>a &lt;!&gt; c</p>\n")]
	[InlineData("a <!b c",                     "<p>a &lt;!b c</p>\n")]
	// One that is not closed leaves the ones after it to be read.
	[InlineData("a <![CDATA[b <?c?> <!-- d -->", "<p>a &lt;![CDATA[b <?c?> <!-- d --></p>\n")]
	public void A_comment_an_instruction_a_cdata_section_and_a_declaration_close_where_the_specification_says(string markdown, string html)
	{
		Assert.Equal(html, Rendered(markdown));
	}

	[Theory]
	// A tag may hold one line ending between its parts, and not two.
	[InlineData("<a\nb\nc>",                   "<p><a\nb\nc></p>\n")]
	[InlineData("<a b =\n'c'>",               "<p><a b =\n'c'></p>\n")]
	[InlineData("x <a\tb='c' d=\"e\" f=g/>",   "<p>x <a\tb='c' d=\"e\" f=g/></p>\n")]
	// A quoted value may hold what no other part may.
	[InlineData("<a b=\"<c>\n'd'\">",           "<p><a b=\"<c>\n'd'\"></p>\n")]
	// A value without quotes is not empty.
	[InlineData("<a b=>",                      "<p>&lt;a b=&gt;</p>\n")]
	// A closing tag has no attributes.
	[InlineData("</a\n>",                      "<p></a\n></p>\n")]
	[InlineData("</a b>",                      "<p>&lt;/a b&gt;</p>\n")]
	public void A_tag_is_read_as_the_specification_says(string markdown, string html)
	{
		Assert.Equal(html, Rendered(markdown));
	}

	/// <summary>Neither an escape nor a reference means anything inside raw HTML or an autolink, and a code span or emphasis that begins before one reaches into it.</summary>
	[Theory]
	[InlineData("x <a b=\"\\*&amp;\">",        "<p>x <a b=\"\\*&amp;\"></p>\n")]
	[InlineData("<ab:\\*&amp;>",               "<p><a href=\"ab:%5C*&amp;amp;\">ab:\\*&amp;amp;</a></p>\n")]
	[InlineData("`<a b=\"`\">",                "<p><code>&lt;a b=&quot;</code>&quot;&gt;</p>\n")]
	[InlineData("*<a b=\"*\">",                "<p>*<a b=\"*\"></p>\n")]
	public void What_stands_inside_is_as_written(string markdown, string html)
	{
		Assert.Equal(html, Rendered(markdown));
	}

	[Fact]
	public void A_lone_surrogate_is_written_as_the_replacement_characters_bytes()
	{
		Assert.Equal("<p><a href=\"ab:%EF%BF%BD\">ab:\uD800</a></p>\n", Rendered("<ab:\uD800>"));
	}

	static string Rendered(string markdown)
	{
		return HtmlRenderer.Render(MarkdownParser.Parse(markdown));
	}
}
