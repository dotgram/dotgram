using System;

namespace DotGram.Markdown;

/// <summary>
/// The block phase: a text read into its leaf blocks (<c>MarkdownBlocks.gram</c>).
/// </summary>
/// <remarks>
/// A paragraph or a heading comes out with its content as <see cref="Segment"/>s, where the text of
/// each of its lines stands in the original; its inlines are read from them afterwards
/// (<see cref="InlinePhase"/>).
/// </remarks>
[Gram]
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
	/// underline (0 where it had none).
	/// </summary>
	/// <remarks>
	/// Each line's text begins after its indentation; the last line's ends before the spaces and tabs
	/// at its end, which belong to no inline. Those before the end of an earlier line stay, since two
	/// spaces there make a hard line break.
	/// </remarks>
	static Node NewLeaf(string input, SourceSpan[] lines, int level, SourceSpan span)
	{
		var segments = new Segment[lines.Length];

		for (var index = 0; index < lines.Length; index++)
			segments[index] = new Segment(lines[index].Start, lines[index].Length);

		var last = segments[^1];
		var end  = last.End;

		while (end > last.Start && input[end - 1] is ' ' or '\t')
			end--;

		segments[^1] = new Segment(last.Start, end - last.Start);

		if (level == 0)
			return new Paragraph(span.Start, span.Length, segments);

		return new Heading(span.Start, span.Length, level, segments);
	}
}
