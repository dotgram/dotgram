using System;
using System.Collections.Generic;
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
			case SoftBreak:            WriteSoftBreak(html);                         break;
			case LineBreak:            WriteLineBreak(html);                         break;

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

	static void WriteSoftBreak(StringBuilder html)
	{
		html.Append('\n');
	}

	static void WriteLineBreak(StringBuilder html)
	{
		html.Append("<br />\n");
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
