using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DotGram.Markdown;

/// <summary>
/// The tree written as the HTML the CommonMark specification's examples print: the other half of
/// the oracle the parser is held to.
/// </summary>
/// <remarks>
/// One method a kind of node, called on the way in and, for a node with children, on the way out.
/// The tree is walked with a stack of its own, since emphasis may nest as deep as a text is long.
/// </remarks>
static class HtmlRenderer
{
	public static string Render(Document document, ParseCounters? counters = null)
	{
		var html    = new StringBuilder();
		var pending = new List<(Node Node, bool Entering)> { (document, true) };
		var steps   = 0L;

		while (pending.Count > 0)
		{
			var (node, entering) = pending[^1];

			pending.RemoveAt(pending.Count - 1);
			steps++;

			Write(html, node, entering);

			if (!entering || node is not ParentNode parent)
				continue;

			pending.Add((node, false));

			for (var index = parent.Content.Count - 1; index >= 0; index--)
				pending.Add((parent.Content[index], true));
		}

		if (counters is not null)
			counters.RenderSteps += steps;

		return html.ToString();
	}

	static void Write(StringBuilder html, Node node, bool entering)
	{
		switch (node)
		{
			case Paragraph:            WriteParagraph(html, entering);               break;
			case Heading heading:      WriteHeading(html, heading, entering);        break;
			case ThematicBreak:        WriteThematicBreak(html);                     break;
			case CodeBlock codeBlock:  WriteCodeBlock(html, codeBlock);              break;
			case HtmlBlock htmlBlock:  WriteHtmlBlock(html, htmlBlock);              break;
			case Text text:            WriteText(html, text);                        break;
			case Code code:            WriteCode(html, code);                        break;
			case Emphasis:             WriteTag(html, "em", entering);               break;
			case Strong:               WriteTag(html, "strong", entering);           break;
			case Link link:            WriteLink(html, link, entering);              break;
			case HtmlInline inline:    html.Append(inline.Literal);                  break;
			case SoftBreak:            WriteSoftBreak(html);                         break;
			case LineBreak:            WriteLineBreak(html);                         break;
			case Image image:          WriteImage(html, image);                      break;

			// A definition writes nothing; the links that name it will write what it says.
			case LinkReferenceDefinition: break;
		}
	}

	static void WriteParagraph(StringBuilder html, bool entering)
	{
		html.Append(entering ? "<p>" : "</p>\n");
	}

	static void WriteHeading(StringBuilder html, Heading heading, bool entering)
	{
		html.Append(entering ? "<h" : "</h").Append(heading.Level).Append(entering ? ">" : ">\n");
	}

	static void WriteThematicBreak(StringBuilder html)
	{
		html.Append("<hr />\n");
	}

	/// <summary>A code block; a fenced one's info string gives its language, the first word of it.</summary>
	static void WriteCodeBlock(StringBuilder html, CodeBlock codeBlock)
	{
		html.Append("<pre><code");

		if (codeBlock.Info is { Length: > 0 } info)
		{
			var end = info.IndexOfAny([' ', '\t']);

			html.Append(" class=\"language-");
			Escape(html, end < 0 ? info : info.Substring(0, end));
			html.Append('"');
		}

		html.Append('>');
		Escape(html, codeBlock.Literal);
		html.Append("</code></pre>\n");
	}

	/// <summary>An HTML block, as it was written.</summary>
	static void WriteHtmlBlock(StringBuilder html, HtmlBlock htmlBlock)
	{
		html.Append(htmlBlock.Literal);
	}

	static void WriteText(StringBuilder html, Text text)
	{
		Escape(html, text.Literal);
	}

	static void WriteCode(StringBuilder html, Code code)
	{
		html.Append("<code>");
		Escape(html, code.Literal);
		html.Append("</code>");
	}

	static void WriteTag(StringBuilder html, string name, bool entering)
	{
		html.Append(entering ? "<" : "</").Append(name).Append('>');
	}

	static void WriteLink(StringBuilder html, Link link, bool entering)
	{
		if (!entering)
		{
			html.Append("</a>");

			return;
		}

		html.Append("<a href=\"");
		WriteUrl(html, link.Destination);
		html.Append('"');
		WriteTitle(html, link.Title);
		html.Append('>');
	}

	static void WriteTitle(StringBuilder html, string? title)
	{
		if (title is null)
			return;

		html.Append(" title=\"");
		Escape(html, title);
		html.Append('"');
	}

	/// <summary>
	/// An image, one element: its description is written as the plain text of its inlines, in the
	/// attribute of its text alternative.
	/// </summary>
	/// <remarks>
	/// The plain text is what the text, code spans and raw HTML of the description say, escaped, and
	/// a space for each line break, as cmark writes it; emphasis, links and images inside give their
	/// own inlines' text. The description is walked here with a stack of its own, and no image inside
	/// it is written again, so the text of nested images is walked once, by the outermost.
	/// </remarks>
	static void WriteImage(StringBuilder html, Image image)
	{
		html.Append("<img src=\"");
		WriteUrl(html, image.Destination);
		html.Append("\" alt=\"");

		var pending = new List<Node>();

		for (var index = image.Description.Count - 1; index >= 0; index--)
			pending.Add(image.Description[index]);

		while (pending.Count > 0)
		{
			var node = pending[^1];

			pending.RemoveAt(pending.Count - 1);

			switch (node)
			{
				case Text text:         Escape(html, text.Literal);   break;
				case Code code:         Escape(html, code.Literal);   break;
				case HtmlInline inline: Escape(html, inline.Literal); break;
				case SoftBreak:         html.Append(' ');             break;
				case LineBreak:         html.Append(' ');             break;

				default:
					for (var index = node.Children.Count - 1; index >= 0; index--)
						pending.Add(node.Children[index]);

					break;
			}
		}

		html.Append('"');
		WriteTitle(html, image.Title);
		html.Append(" />");
	}

	static void WriteSoftBreak(StringBuilder html)
	{
		html.Append('\n');
	}

	static void WriteLineBreak(StringBuilder html)
	{
		html.Append("<br />\n");
	}

	/// <summary>
	/// A destination as a URL in an attribute, as the reference implementations write it: ASCII
	/// letters and digits, the characters a URL keeps as they are, and a <c>%</c> before two
	/// hexadecimal digits stay; every other character is written as the percent-encoded bytes of its
	/// UTF-8 encoding, a lone surrogate as the replacement character's; and the result is escaped as
	/// text, which turns <c>&amp;</c> into <c>&amp;amp;</c>.
	/// </summary>
	static void WriteUrl(StringBuilder html, string destination)
	{
		var encoded = new StringBuilder(destination.Length);
		var bytes   = new byte[4];
		var index   = 0;

		while (index < destination.Length)
		{
			var character = destination[index];

			if (character < 0x80 && (char.IsLetterOrDigit(character) || ";/?:@&=+$,-_.!~*'()#".IndexOf(character) >= 0))
			{
				encoded.Append(character);
				index++;

				continue;
			}

			if (character == '%' && index + 2 < destination.Length && IsHex(destination[index + 1]) && IsHex(destination[index + 2]))
			{
				encoded.Append(destination, index, 3);
				index += 3;

				continue;
			}

			// A lone surrogate is encoded as the replacement character, which is what the encoding falls back to.
			var length = char.IsHighSurrogate(character) && index + 1 < destination.Length && char.IsLowSurrogate(destination[index + 1]) ? 2 : 1;
			var count  = Encoding.UTF8.GetBytes(destination, index, length, bytes, 0);

			for (var at = 0; at < count; at++)
				encoded.Append('%').Append(bytes[at].ToString("X2", CultureInfo.InvariantCulture));

			index += length;
		}

		Escape(html, encoded.ToString());
	}

	static bool IsHex(char character)
	{
		return character is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
	}

	/// <summary>Text as HTML: the four characters that mean something there escaped, and a NUL replaced, as the specification says.</summary>
	static void Escape(StringBuilder html, string text)
	{
		foreach (var character in text)
		{
			switch (character)
			{
				case '&':  html.Append("&amp;");  break;
				case '<':  html.Append("&lt;");   break;
				case '>':  html.Append("&gt;");   break;
				case '"':  html.Append("&quot;"); break;
				case '\0': html.Append('\uFFFD'); break;
				default:   html.Append(character); break;
			}
		}
	}
}
