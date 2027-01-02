using System;
using System.Collections.Generic;
using System.Text;

namespace DotGram.Markdown;

/// <summary>
/// The kinds of node a document is read into, named as CommonMark's own document type definition
/// names them, and the link reference definition, which that leaves out of the tree.
/// </summary>
enum NodeKind
{
	Document,
	Paragraph,
	Heading,
	ThematicBreak,
	CodeBlock,
	HtmlBlock,
	LinkReferenceDefinition,
	Text,
	Code,
	Emphasis,
	Strong,
	Link,
	HtmlInline,
	SoftBreak,
	LineBreak,
	Table,
	TableHead,
	TableBody,
	TableRow,
	TableCell,
}

/// <summary>
/// A node of the tree, and where it stands in the text it was read from.
/// </summary>
/// <remarks>
/// Every node carries its span in the original text, line endings and all as they were written:
/// <see cref="Start"/> and <see cref="Length"/> count characters of that text, and a child lies
/// inside its parent, after the child before it.
/// </remarks>
abstract class Node(NodeKind kind, int start, int length)
{
	public NodeKind Kind { get; } = kind;

	/// <summary>Where the node begins in the original text.</summary>
	public int Start { get; set; } = start;

	/// <summary>How many characters of the original text it covers.</summary>
	public int Length { get; set; } = length;

	/// <summary>One past its last character.</summary>
	public int End => Start + Length;

	/// <summary>Its children, in order; empty for a node that has none.</summary>
	public virtual IReadOnlyList<Node> Children => [];
}

/// <summary>A node with children.</summary>
abstract class ParentNode(NodeKind kind, int start, int length) : Node(kind, start, length)
{
	public List<Node> Content { get; } = [];

	public override IReadOnlyList<Node> Children => Content;
}

/// <summary>A whole text, its blocks one after another.</summary>
sealed class Document(int start, int length) : ParentNode(NodeKind.Document, start, length)
{
	/// <summary>
	/// The text's link reference definitions by their labels' common form
	/// (<see cref="LinkReferenceDefinition.Key"/>): where two labels match, the first definition.
	/// </summary>
	public Dictionary<string, LinkReferenceDefinition> Definitions { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// A run of the source a leaf block's inline content is made of: one line of it, without the
/// indentation before it (and, inside a container, without the container's prefix).
/// </summary>
readonly struct Segment(int start, int length)
{
	public readonly int Start  = start;
	public readonly int Length = length;

	public int End => Start + Length;
}

/// <summary>
/// A block whose content is inline text: a paragraph or a heading.
/// </summary>
/// <remarks>
/// The content reaches the inline phase as <see cref="Segments"/>, one a line, which join with a
/// line feed between each two into the text the inlines are read from. Every span an inline node
/// gets is mapped back through them, so that it is a span of the original text however much was
/// left out between the lines.
/// </remarks>
abstract class LeafBlock(NodeKind kind, int start, int length, Segment[] segments) : ParentNode(kind, start, length)
{
	public Segment[] Segments { get; } = segments;
}

sealed class Paragraph(int start, int length, Segment[] segments) : LeafBlock(NodeKind.Paragraph, start, length, segments);

/// <summary>An ATX or a setext heading, of level 1 to 6.</summary>
sealed class Heading(int start, int length, int level, Segment[] segments) : LeafBlock(NodeKind.Heading, start, length, segments)
{
	public int Level { get; } = level;
}

sealed class ThematicBreak(int start, int length) : Node(NodeKind.ThematicBreak, start, length);

/// <summary>An indented or fenced code block: its lines as they are shown, each ending in a line feed.</summary>
sealed class CodeBlock(int start, int length, string? info, string literal) : Node(NodeKind.CodeBlock, start, length)
{
	/// <summary>A fenced block's info string, <c>null</c> for an indented one.</summary>
	public string? Info { get; } = info;

	public string Literal { get; } = literal;
}

/// <summary>
/// An HTML block: its lines as they were written, each ending in a line feed, which the HTML is
/// given unescaped.
/// </summary>
sealed class HtmlBlock(int start, int length, string literal) : Node(NodeKind.HtmlBlock, start, length)
{
	public string Literal { get; } = literal;
}

/// <summary>
/// A link reference definition: a label, and the destination and title a link of that label
/// takes. It writes nothing of its own.
/// </summary>
sealed class LinkReferenceDefinition(int start, int length, string label, string destination, string? title)
	: Node(NodeKind.LinkReferenceDefinition, start, length)
{
	/// <summary>The label as written between its brackets.</summary>
	public string Label { get; } = label;

	/// <summary>The destination, its escapes and character references resolved.</summary>
	public string Destination { get; } = destination;

	/// <summary>The title, its escapes and character references resolved; <c>null</c> where there is none.</summary>
	public string? Title { get; } = title;

	/// <summary>
	/// The label's common form, which two labels that match share: every run of whitespace one
	/// space, none at either end, and the letters' case folded.
	/// </summary>
	/// <remarks>
	/// The case is folded a character at a time, through upper case and back to lower, which
	/// leaves out the few foldings that change a character's length (<c>ß</c> and <c>SS</c>).
	/// </remarks>
	public string Key { get; } = NormalizedLabel(label);

	static string NormalizedLabel(string label)
	{
		var key   = new StringBuilder(label.Length);
		var space = false;

		foreach (var character in label)
		{
			if (character is ' ' or '\t' or '\n' or '\r')
			{
				space = key.Length > 0;

				continue;
			}

			if (space)
				key.Append(' ');

			space = false;

			key.Append(char.ToLowerInvariant(char.ToUpperInvariant(character)));
		}

		return key.ToString();
	}
}

/// <summary>Text, its escapes and references resolved.</summary>
sealed class Text(int start, int length, string literal) : Node(NodeKind.Text, start, length)
{
	public string Literal { get; } = literal;
}

/// <summary>A code span: what stands between its backtick runs, line endings read as spaces.</summary>
sealed class Code(int start, int length, string literal) : Node(NodeKind.Code, start, length)
{
	public string Literal { get; } = literal;
}

sealed class Emphasis(int start, int length) : ParentNode(NodeKind.Emphasis, start, length);

sealed class Strong(int start, int length) : ParentNode(NodeKind.Strong, start, length);

/// <summary>A link, its destination as written once escapes and references are resolved, before it is encoded for a URL.</summary>
sealed class Link(int start, int length, string destination) : ParentNode(NodeKind.Link, start, length)
{
	public string Destination { get; } = destination;
}

/// <summary>Raw HTML in a paragraph or a heading: a tag, a comment, an instruction, a declaration or a CDATA section, written out as it stands.</summary>
sealed class HtmlInline(int start, int length, string literal) : Node(NodeKind.HtmlInline, start, length)
{
	public string Literal { get; } = literal;
}

sealed class SoftBreak(int start, int length) : Node(NodeKind.SoftBreak, start, length);

sealed class LineBreak(int start, int length) : Node(NodeKind.LineBreak, start, length);

/// <summary>
/// A table, GitHub's extension: its head, the header row, and its body, where it has rows after
/// the delimiter row, the two parts HTML writes it in.
/// </summary>
sealed class Table(int start, int length) : ParentNode(NodeKind.Table, start, length);

sealed class TableHead(int start, int length) : ParentNode(NodeKind.TableHead, start, length);

sealed class TableBody(int start, int length) : ParentNode(NodeKind.TableBody, start, length);

/// <summary>A row of a table, from its first character to its last: as many cells as the header row has.</summary>
sealed class TableRow(int start, int length) : ParentNode(NodeKind.TableRow, start, length);

/// <summary>How a column's cells are aligned, as its cell of the delimiter row says with its colons.</summary>
enum TableAlignment
{
	None,
	Left,
	Center,
	Right,
}

/// <summary>
/// A cell of a table: its text without the spaces around it, read into inlines as a paragraph's
/// is; a cell its row had too few for is empty, where the row ends.
/// </summary>
/// <remarks>
/// A pipe in the text is a cell's own where a backslash stands before it, and the inlines are
/// read with that backslash left out, in code spans as everywhere else.
/// </remarks>
sealed class TableCell(int start, int length, bool header, TableAlignment alignment, Segment[] segments)
	: LeafBlock(NodeKind.TableCell, start, length, segments)
{
	/// <summary>Whether the cell is the header row's.</summary>
	public bool Header { get; } = header;

	public TableAlignment Alignment { get; } = alignment;
}
