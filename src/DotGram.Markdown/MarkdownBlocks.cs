using System;
using System.Text;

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

		return new CodeBlock(span.Start, span.Length, Resolved(info.Trim(' ', '\t')), literal.ToString());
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

	/// <summary>The line of <paramref name="text"/> at <paramref name="index"/> appended with a line feed for its line ending, and where the next line begins.</summary>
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

	/// <summary>
	/// A link reference definition. A title that runs over several lines keeps their line endings,
	/// as line feeds, without the indentation each later line begins with.
	/// </summary>
	static Node NewDefinition(string label, string destination, string? title, SourceSpan span)
	{
		if (title is not null)
		{
			var lines = new StringBuilder(title.Length);
			var index = 0;

			while (index < title.Length)
			{
				if (index > 0)
				{
					while (index < title.Length && title[index] is ' ' or '\t')
						index++;
				}

				index = Line(lines, title, index);
			}

			// Every line was given a line feed, the last too where the title ends before its line does.
			var ended = title.Length == 0 || title[^1] is '\n' or '\r';

			title = Resolved(lines.ToString(0, lines.Length - (ended ? 0 : 1)));
		}

		return new LinkReferenceDefinition(span.Start, span.Length, label, Resolved(destination), title);
	}

	/// <summary>A label's text: at most 999 characters, and not only whitespace.</summary>
	static bool IsLabel(string label)
	{
		if (label.Length > 999)
			return false;

		foreach (var character in label)
		{
			if (character is not (' ' or '\t' or '\n' or '\r'))
				return true;
		}

		return false;
	}

	/// <summary>Whether every parenthesis of a destination that is not escaped has its pair.</summary>
	static bool Balanced(string destination)
	{
		var depth = 0;

		for (var index = 0; index < destination.Length; index++)
		{
			switch (destination[index])
			{
				case '\\': index++;                 break;
				case '(':  depth++;                 break;
				case ')' when depth == 0: return false;
				case ')':  depth--;                 break;
			}
		}

		return depth == 0;
	}

	/// <summary>
	/// Text with its backslash escapes and its character references resolved, as an info string, a
	/// destination and a title are read: a backslash before ASCII punctuation stands for the
	/// punctuation, and a reference for its character.
	/// </summary>
	static string Resolved(string text)
	{
		if (text.IndexOf('\\') < 0 && text.IndexOf('&') < 0)
			return text;

		var literal = new StringBuilder(text.Length);
		var index   = 0;

		while (index < text.Length)
		{
			var character = text[index];

			if (character == '\\' && index + 1 < text.Length && IsAsciiPunctuation(text[index + 1]))
			{
				literal.Append(text[index + 1]);
				index += 2;

				continue;
			}

			if (character == '&' && Reference(text, index, out var length) is { } value)
			{
				literal.Append(value);
				index += length;

				continue;
			}

			literal.Append(character);
			index++;
		}

		return literal.ToString();
	}

	/// <summary>
	/// The character reference at <paramref name="start"/>, and how long it is: a name the table
	/// holds, at most seven decimal digits or six hexadecimal ones, each before a semicolon.
	/// </summary>
	static string? Reference(string text, int start, out int length)
	{
		length = 0;

		var index   = start + 1;
		var numeric = index < text.Length && text[index] == '#';
		var radix   = 10;

		if (numeric)
		{
			index++;

			if (index < text.Length && text[index] is 'x' or 'X')
			{
				radix = 16;
				index++;
			}
		}

		var first   = index;
		var longest = numeric ? (radix == 10 ? 7 : 6) : 32;

		while (index < text.Length && index - first < longest && IsReferenceCharacter(text[index], numeric, radix))
			index++;

		if (index == first || index >= text.Length || text[index] != ';')
			return null;

		var name  = text.Substring(first, index - first);
		var value = numeric ? Entities.Numeric(name, radix) : Entities.Find(name);

		length = index + 1 - start;

		return value;
	}

	static bool IsReferenceCharacter(char character, bool numeric, int radix)
	{
		if (character is >= '0' and <= '9')
			return true;

		if (numeric)
			return radix == 16 && character is >= 'a' and <= 'f' or >= 'A' and <= 'F';

		return character is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
	}

	static bool IsAsciiPunctuation(char character)
	{
		return character is >= '!' and <= '/' or >= ':' and <= '@' or >= '[' and <= '`' or >= '{' and <= '~';
	}
}
