using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Markdown.Tests.CommonMark;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>
/// Links and images past what the specification's examples show: the tokens read again after a
/// link's tail, how labels are matched, what an image's text alternative is made of, and nesting as
/// deep as a text is long.
/// </summary>
public sealed class LinkTests
{
	/// <summary>
	/// A token the grammar read across the end of a link's tail is read again from that end, and
	/// what it reads there may be other than any token of the first reading: a code span, a link.
	/// </summary>
	[Theory]
	// Text that runs on past the ')'.
	[InlineData("[a](b)c",                "<p><a href=\"b\">a</a>c</p>\n")]
	// A code span that began inside the destination: its closing backtick opens another.
	[InlineData("[a](`b)`c`",             "<p><a href=\"%60b\">a</a><code>c</code></p>\n")]
	// And one that closes nothing, after a link found only by the second reading.
	[InlineData("[a](`b)[c](d)`",         "<p><a href=\"%60b\">a</a><a href=\"d\">c</a>`</p>\n")]
	// A tag whose quoted value held the title's end and the ')'.
	[InlineData("[a](b '<c d=\"') e\">",  "<p><a href=\"b\" title=\"&lt;c d=&quot;\">a</a> e&quot;&gt;</p>\n")]
	// An autolink that held them.
	[InlineData("[a](b '<c:d')>",         "<p><a href=\"b\" title=\"&lt;c:d\">a</a>&gt;</p>\n")]
	// A full reference's label: the ']' that ends it is a token of its own, and nothing is read again.
	[InlineData("[a][b]c\n\n[b]: /u",     "<p><a href=\"/u\">a</a>c</p>\n")]
	public void A_token_across_the_end_of_a_tail_is_read_again_from_there(string markdown, string html)
	{
		Assert.Equal(html, Rendered(markdown));
	}

	/// <summary>
	/// What a text is read into from any position: the inline read there alone is the first token
	/// of the text that begins there, read whole, over every leaf of the specification's examples.
	/// </summary>
	[Fact]
	public void One_inline_read_from_a_position_is_the_first_of_the_rest_read_whole()
	{
		var positions = 0;

		foreach (var example in SpecExamples.All)
		{
			foreach (var block in MarkdownParser.Parse(example.Markdown).Content)
			{
				if (block is not LeafBlock { Segments.Length: > 0 } leaf)
					continue;

				var text    = InlinePhase.Joined(example.Markdown, leaf.Segments);
				var context = new InlineContext(text);

				for (var at = 0; at < text.Length; at++)
				{
					var rest     = text.Substring(at);
					var expected = MarkdownInlines.ParseInlines(rest, new InlineContext(rest))[0];
					var position = at;

					Assert.True(MarkdownInlines.TryParseInline(text, ref position, context, out var token), $"Example {example.Number}: nothing read at {at}.");
					Assert.Equal((expected.Kind, expected.Start + at, expected.Length, expected.Literal), (token.Kind, token.Start, token.Length, token.Literal));
					Assert.Equal(token.Start + token.Length, position);

					positions++;
				}
			}
		}

		Assert.True(positions > 5_000, $"Only {positions} positions.");
	}

	[Theory]
	// Whitespace inside is one space, and none at either end.
	[InlineData("  Foo \t\n  Bar ",  "foo bar")]
	// Full case folding: the characters that fold to more than one.
	[InlineData("Stra\u00DFe",       "strasse")]
	[InlineData("STRA\u1E9EE",       "strasse")]
	[InlineData("\uFB01x",           "fix")]
	[InlineData("\u0130",            "i\u0307")]
	[InlineData("\u1F88",            "\u1F00\u03B9")]
	// Simple folding, outside the Basic Multilingual Plane too.
	[InlineData("\u03A3\u03C2",      "\u03C3\u03C3")]
	[InlineData("\u212A",            "k")]
	[InlineData("\U00010400",        "\U00010428")]
	// Escapes are matched as written.
	[InlineData("a\\]",              "a\\]")]
	public void A_label_is_matched_by_its_common_form(string label, string key)
	{
		Assert.Equal(key, LinkLabels.Normalized(label));
	}

	[Theory]
	[InlineData("[Stra\u00DFe]\n\n[STRASSE]: /u",    "<p><a href=\"/u\">Stra\u00DFe</a></p>\n")]
	[InlineData("[\uFB01]\n\n[FI]: /u",               "<p><a href=\"/u\">\uFB01</a></p>\n")]
	// A definition's label and a link's text are both labels: whitespace over a line ending too.
	[InlineData("[a\nb]\n\n[A  B]: /u",               "<p><a href=\"/u\">a\nb</a></p>\n")]
	public void A_link_finds_its_definition_by_the_common_form(string markdown, string html)
	{
		Assert.Equal(html, Rendered(markdown));
	}

	/// <summary>
	/// A link's text is its label only where it could be one, at most 999 characters: one longer
	/// names no definition, even where its common form is that of one.
	/// </summary>
	[Fact]
	public void A_link_text_longer_than_a_label_names_no_definition()
	{
		var longest = "a" + new string(' ', 997) + "b";
		var longer  = "a" + new string(' ', 998) + "b";

		Assert.Equal($"<p><a href=\"/u\">{longest}</a></p>\n", Rendered($"[{longest}]\n\n[a b]: /u"));
		Assert.Equal($"<p>[{longer}]</p>\n", Rendered($"[{longer}]\n\n[a b]: /u"));
	}

	/// <summary>
	/// A label of nothing but whitespace is no label, so <c>[ ]</c> after a link's text is no full
	/// reference and no collapsed one: the text is a shortcut, and the brackets after it are text.
	/// </summary>
	/// <remarks>
	/// This is the specification's wording read literally. The reference implementations read this
	/// input otherwise, and not alike: one takes the blank brackets as part of the link, another
	/// makes no link at all.
	/// </remarks>
	[Fact]
	public void A_blank_label_after_a_link_text_leaves_it_a_shortcut()
	{
		Assert.Equal("<p><a href=\"/u\">a</a>[ ]</p>\n", Rendered("[a][ ]\n\n[a]: /u"));
	}

	/// <summary>
	/// U+0000 is the replacement character before anything reads it: a destination holds it as any
	/// other character and writes its UTF-8, and a label of it is the label of the replacement.
	/// </summary>
	[Theory]
	[InlineData("[a](#\0)",                  "<p><a href=\"#%EF%BF%BD\">a</a></p>\n")]
	[InlineData("[a]\n\n[a]: #\0",            "<p><a href=\"#%EF%BF%BD\">a</a></p>\n")]
	[InlineData("[\uFFFD]\n\n[\0]: /u",        "<p><a href=\"/u\">\uFFFD</a></p>\n")]
	[InlineData("a\0b",                      "<p>a\uFFFDb</p>\n")]
	public void U0000_is_read_as_the_replacement_character(string markdown, string html)
	{
		Assert.Equal(html, Rendered(markdown));
	}

	[Theory]
	// Text, code and raw HTML give their text, escaped; a line break a space; emphasis and links
	// inside, and images inside, their own inlines' text.
	[InlineData("![a `b` <i>c</i>](/u)",     "<p><img src=\"/u\" alt=\"a b &lt;i&gt;c&lt;/i&gt;\" /></p>\n")]
	[InlineData("![a\nb  \nc](/u)",          "<p><img src=\"/u\" alt=\"a b c\" /></p>\n")]
	[InlineData("![*a* [b](/v) ![c](/w)](/u)", "<p><img src=\"/u\" alt=\"a b c\" /></p>\n")]
	[InlineData("![a &amp; \"b\"](/u \"t\")", "<p><img src=\"/u\" alt=\"a &amp; &quot;b&quot;\" title=\"t\" /></p>\n")]
	public void An_image_writes_the_plain_text_of_its_description(string markdown, string html)
	{
		Assert.Equal(html, Rendered(markdown));
	}

	/// <summary>
	/// Brackets nested as deep as the text is long: links make one link, the innermost, since no
	/// link holds another; images nest, and are read, mapped and written with no stack the text
	/// decides the depth of, the outermost the one element written.
	/// </summary>
	[Theory]
	[InlineData("[a",  "<p>[a[a",                  1, 0, 4)]
	[InlineData("![a", "<p><img src=\"b\" alt=\"aa", 0, 1, Depth + 3)]
	public void Brackets_nested_as_deep_as_the_text_is_long_are_no_stack_overflow(string opener, string start, int links, int images, int depth)
	{
		var markdown = string.Concat(Enumerable.Repeat(opener, Depth)) + string.Concat(Enumerable.Repeat("](b)", Depth));
		var document = MarkdownParser.Parse(markdown);
		var html     = HtmlRenderer.Render(document);

		Assert.StartsWith(start, html, StringComparison.Ordinal);
		Assert.Equal(links, Count(html, "<a "));
		Assert.Equal(images, Count(html, "<img "));
		Assert.Equal(depth, Deepest(document));
	}

	const int Depth = 32_000;

	/// <summary>The deepest a node of the tree lies, the document at one.</summary>
	static int Deepest(Node root)
	{
		var deepest = 0;
		var pending = new List<(Node Node, int Depth)> { (root, 1) };

		while (pending.Count > 0)
		{
			var (node, depth) = pending[^1];

			pending.RemoveAt(pending.Count - 1);

			deepest = Math.Max(deepest, depth);

			foreach (var child in node.Children)
				pending.Add((child, depth + 1));
		}

		return deepest;
	}

	static int Count(string text, string what)
	{
		var count = 0;

		for (var at = text.IndexOf(what, StringComparison.Ordinal); at >= 0; at = text.IndexOf(what, at + what.Length, StringComparison.Ordinal))
			count++;

		return count;
	}

	static string Rendered(string markdown)
	{
		return HtmlRenderer.Render(MarkdownParser.Parse(markdown));
	}
}
