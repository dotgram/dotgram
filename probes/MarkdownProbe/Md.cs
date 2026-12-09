using System.Globalization;
using System.Text;

using DotGram;

namespace MdProbe;

public abstract record Block;

public sealed record Heading(int Level, string Raw) : Block;

public sealed record Paragraph(string Raw) : Block;

public sealed record ThematicBreak : Block;

public sealed record CodeBlock(string Text) : Block;

public sealed record BlockQuote(Block[] Children) : Block;

public abstract record Inline;

public sealed record Text(string Value) : Inline;

public sealed record CodeSpan(string Value) : Inline;

public sealed record HardBreak : Inline;

public sealed record SoftBreak : Inline;

public sealed record Emph(bool Strong, Inline[] Children) : Inline;

public sealed record DelimRun(char Char, int Length, bool CanOpen, bool CanClose) : Inline;

[Gram(Carrier = GramCarrier.Deferred)]
public static partial class Markdown
{
	// Zero-width: the delimiter run containing `pos` may open (left-flanking, with the `_` rule).
	static bool CanOpen(ReadOnlySpan<char> input, ref int pos)
	{
		return Md.Flank(input, pos, opener: true);
	}

	static bool CanClose(ReadOnlySpan<char> input, ref int pos)
	{
		return Md.Flank(input, pos, opener: false);
	}
}

public static class Md
{
	public static Block Quote(string inner)
	{
		return new BlockQuote(Markdown.ParseDocument(inner));
	}

	public static Block Leaf(string[] lines, int underline)
	{
		var raw = string.Join("\n", lines).TrimEnd(' ', '\t');

		if (underline == 0)
		{
			return new Paragraph(raw);
		}

		return new Heading(underline, raw);
	}

	public static Inline Code(string body)
	{
		var text = body.Replace('\n', ' ');

		if (text.Length >= 2 && text[0] == ' ' && text[^1] == ' ' && text.Trim(' ').Length > 0)
		{
			text = text.Substring(1, text.Length - 2);
		}

		return new CodeSpan(text);
	}

	public static bool Flank(ReadOnlySpan<char> input, int pos, bool opener)
	{
		if (pos >= input.Length || input[pos] is not ('*' or '_'))
		{
			return false;
		}

		var c     = input[pos];
		var start = pos;
		var end   = pos;

		while (start > 0 && input[start - 1] == c)
		{
			start--;
		}

		while (end < input.Length && input[end] == c)
		{
			end++;
		}

		var run = (DelimRun)Delim(input, start, end - start);

		return opener ? run.CanOpen : run.CanClose;
	}

	public static Inline Delim(ReadOnlySpan<char> input, int start, int length)
	{
		var c      = input[start];
		var before = start > 0 ? input[start - 1] : '\n';
		var after  = start + length < input.Length ? input[start + length] : '\n';

		var left  = !IsSpace(after) && (!IsPunct(after) || IsSpace(before) || IsPunct(before));
		var right = !IsSpace(before) && (!IsPunct(before) || IsSpace(after) || IsPunct(after));

		bool open;
		bool close;

		if (c == '*')
		{
			open  = left;
			close = right;
		}
		else
		{
			open  = left && (!right || IsPunct(before));
			close = right && (!left || IsPunct(after));
		}

		return new DelimRun(c, length, open, close);
	}

	static bool IsSpace(char c)
	{
		return c is ' ' or '\t' or '\n' or '\f' or '\r' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;
	}

	static bool IsPunct(char c)
	{
		switch (CharUnicodeInfo.GetUnicodeCategory(c))
		{
			case UnicodeCategory.ConnectorPunctuation:
			case UnicodeCategory.DashPunctuation:
			case UnicodeCategory.OpenPunctuation:
			case UnicodeCategory.ClosePunctuation:
			case UnicodeCategory.InitialQuotePunctuation:
			case UnicodeCategory.FinalQuotePunctuation:
			case UnicodeCategory.OtherPunctuation:
			case UnicodeCategory.MathSymbol:
			case UnicodeCategory.CurrencySymbol:
			case UnicodeCategory.ModifierSymbol:
			case UnicodeCategory.OtherSymbol:
				return true;
			default:
				return false;
		}
	}

	// ---- Rendering ------------------------------------------------------------------------

	public static string ToHtml(string markdown)
	{
		var text = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\0', '�');

		if (text.Length > 0 && text[^1] != '\n')
		{
			text += "\n";
		}

		var sb = new StringBuilder();

		RenderBlocks(Markdown.ParseDocument(text), sb);

		return sb.ToString();
	}

	static void RenderBlocks(Block[] blocks, StringBuilder sb)
	{
		foreach (var block in blocks)
		{
			switch (block)
			{
				case Heading h:
					sb.Append("<h").Append(h.Level).Append('>');
					RenderInlines(h.Raw, sb);
					sb.Append("</h").Append(h.Level).Append(">\n");
					break;

				case Paragraph p:
					sb.Append("<p>");
					RenderInlines(p.Raw, sb);
					sb.Append("</p>\n");
					break;

				case ThematicBreak:
					sb.Append("<hr />\n");
					break;

				case CodeBlock c:
					sb.Append("<pre><code>").Append(Escape(c.Text)).Append("</code></pre>\n");
					break;

				case BlockQuote q:
					sb.Append("<blockquote>\n");
					RenderBlocks(q.Children, sb);
					sb.Append("</blockquote>\n");
					break;
			}
		}
	}

	public static readonly bool Peg = Environment.GetEnvironmentVariable("MD_PEG") == "1";

	public static void RenderInlines(string raw, StringBuilder sb)
	{
		if (Peg)
		{
			RenderPeg(Markdown.ParsePInlines(raw), sb);
			return;
		}

		var nodes = Emphasis.Process(Markdown.ParseInlines(raw));

		RenderNodes(nodes, sb);
	}

	static void RenderPeg(Inline[] inlines, StringBuilder sb)
	{
		foreach (var inline in inlines)
		{
			switch (inline)
			{
				case Text t:
					sb.Append(Escape(t.Value));
					break;

				case CodeSpan c:
					sb.Append("<code>").Append(Escape(c.Value)).Append("</code>");
					break;

				case HardBreak:
					sb.Append("<br />\n");
					break;

				case SoftBreak:
					sb.Append('\n');
					break;

				case Emph e:
					sb.Append(e.Strong ? "<strong>" : "<em>");
					RenderPeg(e.Children, sb);
					sb.Append(e.Strong ? "</strong>" : "</em>");
					break;
			}
		}
	}

	static void RenderNodes(Emphasis.Node? node, StringBuilder sb)
	{
		for (; node != null; node = node.Next)
		{
			switch (node.Kind)
			{
				case Emphasis.Kind.Text:
					sb.Append(Escape(node.Text));
					break;

				case Emphasis.Kind.Code:
					sb.Append("<code>").Append(Escape(node.Text)).Append("</code>");
					break;

				case Emphasis.Kind.Hard:
					sb.Append("<br />\n");
					break;

				case Emphasis.Kind.Soft:
					sb.Append('\n');
					break;

				case Emphasis.Kind.Em:
					sb.Append("<em>");
					RenderNodes(node.Child, sb);
					sb.Append("</em>");
					break;

				case Emphasis.Kind.Strong:
					sb.Append("<strong>");
					RenderNodes(node.Child, sb);
					sb.Append("</strong>");
					break;
			}
		}
	}

	public static string Escape(string s)
	{
		return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
	}
}
