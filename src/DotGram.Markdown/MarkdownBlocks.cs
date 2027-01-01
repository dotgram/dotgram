using System;
using System.Collections.Generic;
using System.Text;

namespace DotGram.Markdown;

/// <summary>
/// The block phase: a text read into its leaf blocks (<c>MarkdownBlocks.gram</c>).
/// </summary>
/// <remarks>
/// A paragraph or a heading comes out with its content as <see cref="Segment"/>s, where the text of
/// each of its lines stands in the original; its inlines are read from them afterwards
/// (<see cref="InlinePhase"/>).
/// <para>
/// The grammar is read by methods, on the immediate carrier, which is named so that the build says
/// so if the grammar ever stops being one it can carry; a test holds the methods
/// (<c>BlockReaderTests</c>). A guard handed a value the grammar built, where a construction asks
/// for the input, would put the grammar back on the jump machine: the paragraph's guard is handed
/// its text alone (<see cref="OnlyDefinitions"/>).
/// </para>
/// </remarks>
[GramInclude(typeof(MarkdownHtml), Alias = "Html")]
[Gram(Carrier = GramCarrier.Immediate)]
static partial class MarkdownBlocks
{
	/// <summary>
	/// An ATX heading, its level the length of its opening sequence and its text the words after it
	/// but a closing sequence: a last word of nothing but <c>#</c>, which is never the first word
	/// after the opening, since that has the gap before it a closing sequence needs.
	/// </summary>
	static Node NewAtx(string input, string opening, SourceSpan? content, SourceSpan span)
	{
		if (content is not { } text)
			return new Heading(span.Start, span.Length, opening.Length, []);

		var start = text.Start;
		var end   = text.End;
		var word  = end;

		while (word > start && input[word - 1] == '#')
			word--;

		if (word == start || input[word - 1] is ' ' or '\t')
		{
			end = word;

			while (end > start && input[end - 1] is ' ' or '\t')
				end--;
		}

		Segment[] segments = end > start ? [new Segment(start, end - start)] : [];

		return new Heading(span.Start, span.Length, opening.Length, segments);
	}

	/// <summary>
	/// A paragraph, or a setext heading of <paramref name="level"/> where the paragraph had an
	/// underline (0 where it had none), after the link reference definitions it begins with: the
	/// definitions, then what is left of it, if anything is.
	/// </summary>
	/// <remarks>
	/// What is left begins on the line after the last definition, and its span with that line's
	/// indentation, as a paragraph's does.
	/// </remarks>
	static Node[] NewParagraph(string input, SourceSpan[] lines, int level, SourceSpan span)
	{
		var segments    = Segments(input, lines);
		var definitions = Definitions(input, segments, out var rest);

		if (rest == segments.Length)
			return [.. definitions];

		var start = span.Start;

		if (rest > 0)
		{
			start = segments[rest].Start;

			while (input[start - 1] is ' ' or '\t')
				start--;

			var remaining = new Segment[segments.Length - rest];

			Array.Copy(segments, rest, remaining, 0, remaining.Length);

			segments = remaining;
		}

		Node leaf = level == 0
			? new Paragraph(start, span.End - start, segments)
			: new Heading(start, span.End - start, level, segments);

		definitions.Add(leaf);

		return [.. definitions];
	}

	/// <summary>
	/// Whether a paragraph's lines are link reference definitions and nothing else, given the
	/// paragraph's <paramref name="text"/> so far: its lines, each with its indentation and its line
	/// ending.
	/// </summary>
	/// <remarks>
	/// The lines are found again in the text rather than handed over as the paragraph read them: a
	/// guard handed a value the grammar built would keep the grammar from being read by methods.
	/// </remarks>
	static bool OnlyDefinitions(string text)
	{
		var lines = new List<SourceSpan>();
		var index = 0;

		while (index < text.Length)
		{
			while (text[index] is ' ' or '\t')
				index++;

			var start = index;

			while (text[index] is not '\n' and not '\r')
				index++;

			lines.Add(new SourceSpan(start, index - start));

			index += text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;
		}

		if (text[lines[0].Start] != '[')
			return false;

		Definitions(text, Segments(text, [.. lines]), out var rest);

		return rest == lines.Count;
	}

	/// <summary>
	/// A paragraph's lines as the segments the inline phase reads: each line's text after its
	/// indentation, the last one's without the spaces and tabs at its end, which belong to no
	/// inline. Those before the end of an earlier line stay, since two spaces there make a hard
	/// line break.
	/// </summary>
	static Segment[] Segments(string input, SourceSpan[] lines)
	{
		var segments = new Segment[lines.Length];

		for (var index = 0; index < lines.Length; index++)
			segments[index] = new Segment(lines[index].Start, lines[index].Length);

		var last = segments[^1];
		var end  = last.End;

		while (end > last.Start && input[end - 1] is ' ' or '\t')
			end--;

		segments[^1] = new Segment(last.Start, end - last.Start);

		return segments;
	}

	/// <summary>
	/// The link reference definitions <paramref name="segments"/> begin with, and in
	/// <paramref name="rest"/> the first segment none of them holds.
	/// </summary>
	/// <remarks>
	/// <para>
	/// They are read from the segments' text joined as the inline phase joins it, by the inline
	/// grammar's own entries for a label, a destination and a title: a label, a colon, a
	/// destination, and a title, each part after spaces and tabs among which at most one line
	/// ending stands, and nothing after the definition on its line but spaces and tabs. A title
	/// with something after it on its line is no title; where it began on a line of its own, the
	/// definition is the destination's alone and ends with the destination's line, and otherwise
	/// there is no definition.
	/// </para>
	/// <para>
	/// The first text that is no definition ends them. Each definition ends a line, so the next
	/// begins a segment. A label or a title left open reads at most to the end of the paragraph,
	/// once a paragraph: a title can fail only before a line that begins with its quote, and such a
	/// line begins no definition.
	/// </para>
	/// </remarks>
	static List<Node> Definitions(string input, Segment[] segments, out int rest)
	{
		var definitions = new List<Node>();

		rest = 0;

		if (input[segments[0].Start] != '[')
			return definitions;

		var text     = InlinePhase.Joined(input, segments);
		var context  = new InlineContext(text);
		var offsets  = new int[segments.Length];
		var position = 0;

		for (var index = 1; index < segments.Length; index++)
			offsets[index] = offsets[index - 1] + segments[index - 1].Length + 1;

		while (position < text.Length && text[position] == '[')
		{
			var start = position;

			if (!MarkdownInlines.TryParseLinkLabel(text, ref position, out var label) ||
				position == text.Length ||
				text[position] != ':')
				break;

			position = Whitespace(text, position + 1);

			if (!MarkdownInlines.TryParseLinkDestination(text, ref position, context, out var destination))
				break;

			var end    = position;
			var next   = LineEnd(text, position);
			var title  = (string?)null;
			var titled = Whitespace(text, position);

			if (titled > position &&
				MarkdownInlines.TryParseLinkTitle(text, ref titled, out var read) &&
				LineEnd(text, titled) is var after and >= 0)
			{
				title = read;
				end   = titled;
				next  = after;
			}

			if (next < 0)
				break;

			// The definition begins in the segment of `rest`, the first one no earlier definition
			// holds, and ends in it or a later one.
			var last = rest;

			while (last + 1 < segments.Length && offsets[last + 1] < end)
				last++;

			var first  = segments[rest].Start + start - offsets[rest];
			var ending = segments[last].Start + end - offsets[last];

			definitions.Add(new LinkReferenceDefinition(first, ending - first, label, destination, title));

			position = next + 1;
			rest     = last;

			while (rest < segments.Length && offsets[rest] < position)
				rest++;
		}

		return definitions;
	}

	/// <summary>
	/// Past the spaces and tabs at <paramref name="position"/>, at most one line ending among them.
	/// </summary>
	internal static int Whitespace(string text, int position)
	{
		while (position < text.Length && text[position] is ' ' or '\t')
			position++;

		if (position < text.Length && text[position] == '\n')
		{
			position++;

			while (position < text.Length && text[position] is ' ' or '\t')
				position++;
		}

		return position;
	}

	/// <summary>
	/// Where the line ends that has nothing but spaces and tabs left at <paramref name="position"/>, or -1.
	/// </summary>
	static int LineEnd(string text, int position)
	{
		while (position < text.Length && text[position] is ' ' or '\t')
			position++;

		return position == text.Length || text[position] == '\n' ? position : -1;
	}

	/// <summary>
	/// A fenced code block: its info string, trimmed, with its escapes and references resolved, and
	/// its lines each with as much of the fence's indentation taken from its start as it has.
	/// </summary>
	/// <remarks>
	/// The indentation is taken in columns: a tab that reaches past what is taken leaves the
	/// columns past it as spaces.
	/// </remarks>
	static Node NewFenced(string indent, string info, string body, SourceSpan span)
	{
		var literal = new StringBuilder(body.Length);
		var index   = 0;

		while (index < body.Length)
		{
			var column = 0;

			while (column < indent.Length && index < body.Length && body[index] is ' ' or '\t')
			{
				var width = body[index] == ' ' ? 1 : 4 - column % 4;

				if (column + width > indent.Length)
				{
					literal.Append(' ', column + width - indent.Length);
					index++;

					break;
				}

				column += width;
				index++;
			}

			index = Line(literal, body, index);
		}

		return new CodeBlock(
			span.Start,
			span.Length,
			MarkdownInlines.TryParseLiteral(info.Trim(' ', '\t')).Value,
			literal.ToString());
	}

	/// <summary>Lines as they were written, each ending in a line feed whatever ended it.</summary>
	static string Lines(string text)
	{
		var literal = new StringBuilder(text.Length);
		var index   = 0;

		while (index < text.Length)
			index = Line(literal, text, index);

		return literal.ToString();
	}

	/// <summary>
	/// The line of <paramref name="text"/> at <paramref name="index"/> appended with a line feed for its
	/// line ending, and where the next line begins.
	/// </summary>
	static int Line(StringBuilder literal, string text, int index)
	{
		var end = index;

		while (end < text.Length && text[end] is not '\n' and not '\r')
			end++;

		literal.Append(text, index, end - index).Append('\n');

		if (end < text.Length && text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n')
			end++;

		return end + 1;
	}
}
