using System;
using System.Collections.Generic;

namespace DotGram.Markdown;

/// <summary>
/// The constructions of the block grammar that are not in <c>MarkdownBlocks.cs</c>: a table's,
/// from the rows the grammar read, and the plain ones of the other blocks.
/// </summary>
/// <remarks>
/// <para>
/// A row is split into its cells as GitHub's reference implementation splits it: a pipe at its
/// start is left out, every pipe without a backslash before it ends a cell, and a last cell of
/// nothing but spaces after the last pipe is no cell; a backslash before a pipe keeps the pipe in
/// the cell, whatever stands before the backslash. A row without a pipe is one cell.
/// </para>
/// <para>
/// A cell's text is read into inlines where it stands in the source, as a paragraph's line is. One
/// that holds an escaped pipe is read from a copy without the backslashes before its pipes, which
/// a code span would otherwise keep, and the spans read in the copy are moved back to the source.
/// </para>
/// </remarks>
static partial class MarkdownBlocks
{
	/// <summary>
	/// Whether the header row and the delimiter row, spans of <paramref name="text"/>, which begins at
	/// <paramref name="start"/>, have as many cells, which a table's head must.
	/// </summary>
	static bool SameWidth(string text, int start, SourceSpan header, SourceSpan delimiter)
	{
		var cells = Cells(text, header.Start - start, header.End - start, null);

		return cells > 0 && cells == Cells(text, delimiter.Start - start, delimiter.End - start, null);
	}

	/// <summary>
	/// A table: the header row in its head, every other row in its body, each with as many cells as
	/// the header row, those past it left out and those it lacks empty, and each column aligned as
	/// its cell of the delimiter row says.
	/// </summary>
	static Node NewTable(string input, SourceSpan header, SourceSpan delimiter, SourceSpan[] rows, SourceSpan span)
	{
		var cells      = new List<(int Start, int End)>();
		var table      = new Table(span.Start, span.Length);
		var head       = new TableHead(header.Start, header.Length);
		var alignments = new TableAlignment[Cells(input, delimiter.Start, delimiter.End, cells)];

		for (var index = 0; index < alignments.Length; index++)
		{
			var (start, end) = cells[index];

			var left  = input[start] == ':';
			var right = input[end - 1] == ':';

			alignments[index] = left && right ? TableAlignment.Center
				: left  ? TableAlignment.Left
				: right ? TableAlignment.Right
				: TableAlignment.None;
		}

		head.Content.Add(NewRow(input, header, true, alignments, cells));
		table.Content.Add(head);

		if (rows.Length > 0)
		{
			var body = new TableBody(rows[0].Start, rows[^1].End - rows[0].Start);

			foreach (var row in rows)
				body.Content.Add(NewRow(input, row, false, alignments, cells));

			table.Content.Add(body);
		}

		return table;
	}

	/// <summary>A row of <paramref name="alignments"/>' width, <paramref name="cells"/> the list its cells are split into.</summary>
	static TableRow NewRow(string input, SourceSpan span, bool header, TableAlignment[] alignments, List<(int Start, int End)> cells)
	{
		var row   = new TableRow(span.Start, span.Length);
		var count = Math.Min(Cells(input, span.Start, span.End, cells), alignments.Length);

		for (var index = 0; index < count; index++)
		{
			var (start, end) = cells[index];

			Segment[] segments = end > start ? [new Segment(start, end - start)] : [];

			row.Content.Add(new TableCell(start, end - start, header, alignments[index], segments));
		}

		for (var index = count; index < alignments.Length; index++)
			row.Content.Add(new TableCell(span.End, 0, header, alignments[index], []));

		return row;
	}

	/// <summary>
	/// How many cells the row from <paramref name="start"/> to <paramref name="end"/> of
	/// <paramref name="text"/> has, and, where <paramref name="cells"/> is given, each cell's text
	/// without the spaces and tabs around it, in place of what the list held.
	/// </summary>
	static int Cells(string text, int start, int end, List<(int Start, int End)>? cells)
	{
		cells?.Clear();

		while (end > start && text[end - 1] is ' ' or '\t')
			end--;

		var position = start < end && text[start] == '|' ? start + 1 : start;
		var count    = 0;

		while (position < end)
		{
			var cell = position;

			while (position < end && text[position] != '|')
				position += text[position] == '\\' && position + 1 < end && text[position + 1] == '|' ? 2 : 1;

			count++;

			if (cells is not null)
			{
				var first = cell;
				var last  = position;

				while (first < last && text[first] is ' ' or '\t')
					first++;

				while (last > first && text[last - 1] is ' ' or '\t')
					last--;

				cells.Add((first, last));
			}

			// Past the pipe that ended the cell, if one did.
			position++;
		}

		return count;
	}

	/// <summary>
	/// The inlines of every cell of <paramref name="table"/>, read from <paramref name="source"/> and
	/// spanned in it.
	/// </summary>
	public static void ReadCells(string source, Table table, ParseCounters? counters)
	{
		foreach (var part in table.Content)
		{
			foreach (var row in part.Children)
			{
				foreach (var child in row.Children)
				{
					var cell = (TableCell)child;

					if (cell.Length == 0)
						continue;

					if (source.IndexOf("\\|", cell.Start, cell.Length, StringComparison.Ordinal) < 0)
						cell.Content.AddRange(InlinePhase.Read(source, cell.Segments, counters));
					else
						cell.Content.AddRange(Unescaped(source, cell, counters));
				}
			}
		}
	}

	/// <summary>
	/// The inlines of a cell that holds an escaped pipe, read from its text without the backslash
	/// before each pipe and spanned in <paramref name="source"/>: a character of the copy stands for
	/// the one it was copied from, an escaped pipe for the backslash and the pipe both.
	/// </summary>
	static List<Node> Unescaped(string source, TableCell cell, ParseCounters? counters)
	{
		var text    = new char[cell.Length];
		var origins = new int[cell.Length + 1];
		var length  = 0;

		for (var index = cell.Start; index < cell.End; index++)
		{
			origins[length] = index;

			if (source[index] == '\\' && index + 1 < cell.End && source[index + 1] == '|')
				index++;

			text[length++] = source[index];
		}

		origins[length] = cell.End;

		var copy    = new string(text, 0, length);
		var nodes   = InlinePhase.Read(copy, [new Segment(0, copy.Length)], counters);
		var steps   = 0L;
		var pending = new List<Node>(nodes);

		while (pending.Count > 0)
		{
			var node = pending[^1];

			pending.RemoveAt(pending.Count - 1);
			steps++;

			var start = origins[node.Start];

			node.Length = origins[node.End] - start;
			node.Start  = start;

			if (node is ParentNode parent)
				pending.AddRange(parent.Content);
		}

		if (counters is not null)
			counters.MappingSteps += steps;

		return nodes;
	}

	/// <summary>A paragraph or a setext heading of <paramref name="level"/>, where the paragraph had an underline.</summary>
	static Node[] NewParagraph(string input, SourceSpan[] lines, int? level, SourceSpan span)
	{
		return NewParagraph(input, lines, level ?? 0, span);
	}

	static Node NewThematicBreak(SourceSpan span)
	{
		return new ThematicBreak(span.Start, span.Length);
	}

	static Node NewHtmlBlock(string text, SourceSpan span)
	{
		return new HtmlBlock(span.Start, span.Length, Lines(text));
	}

	static Node NewIndented(string text, SourceSpan span)
	{
		return new CodeBlock(span.Start, span.Length, null, text);
	}

	/// <summary>A line of indented code as it is shown: what it holds past its indentation, and a line feed.</summary>
	static string WithLineFeed(string text)
	{
		return text + "\n";
	}
}
