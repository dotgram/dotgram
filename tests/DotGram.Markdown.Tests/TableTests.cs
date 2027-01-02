using System;
using System.Linq;
using System.Reflection;

using DotGram.Markdown.Tests.Gfm;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>
/// GitHub's tables where the specification's examples say nothing: where a table begins and ends
/// among the other blocks, what a row's cells are, and where each node of a table stands.
/// </summary>
public sealed class TableTests
{
	const string Head = "<table>\n<thead>\n<tr>\n<th>a</th>\n</tr>\n</thead>\n";

	[Theory]
	[InlineData("| a |\n| - |\n",          "<p>| a |\n| - |</p>\n")]
	[InlineData("foo\n| a |\n| - |\n",     "<p>foo\n| a |\n| - |</p>\n")]
	public void Without_tables_a_table_is_a_paragraph(string markdown, string html)
	{
		Assert.Equal(html, Rendered(markdown, tables: false));
	}

	[Theory]
	[InlineData("foo\n| a |\n| - |\n",             "<p>foo</p>\n" + Head + "</table>\n")]
	[InlineData("# h\n| a |\n| - |\n",             "<h1>h</h1>\n" + Head + "</table>\n")]
	[InlineData("| a |\n| - |\n| b |\n\nc\n",      Head + "<tbody>\n<tr>\n<td>b</td>\n</tr>\n</tbody>\n</table>\n<p>c</p>\n")]
	[InlineData("| a |\n| - |\n|\n",               Head + "</table>\n<p>|</p>\n")]
	[InlineData("| a |\n| - |\n    code\n",        Head + "</table>\n<pre><code>code\n</code></pre>\n")]
	[InlineData("| a |\n| - |\n```\nx\n```\n",     Head + "</table>\n<pre><code>x\n</code></pre>\n")]
	[InlineData("| a |\n| - |\n# h\n",             Head + "</table>\n<h1>h</h1>\n")]
	[InlineData("| a |\n| - |\n***\n",             Head + "</table>\n<hr />\n")]
	[InlineData("| a |\n| - |\n<x>\n",             Head + "</table>\n<x>\n")]
	[InlineData("| a |\n| - |\n===\n",             Head + "<tbody>\n<tr>\n<td>===</td>\n</tr>\n</tbody>\n</table>\n")]
	public void A_table_begins_and_ends_among_the_other_blocks(string markdown, string html)
	{
		Assert.Equal(html, Rendered(markdown, tables: true));
	}

	[Theory]
	[InlineData("a\n---\n",            "<h2>a</h2>\n")]
	[InlineData("a\n    | - |\n",      "<p>a\n| - |</p>\n")]
	[InlineData("a\n- | -\n",          "<p>a\n- | -</p>\n")]
	[InlineData("a | b\n| - |\n",      "<p>a | b\n| - |</p>\n")]
	[InlineData("    | a |\n| - |\n",  "<pre><code>| a |\n</code></pre>\n<p>| - |</p>\n")]
	public void A_line_that_is_something_else_is_no_delimiter_row(string markdown, string html)
	{
		Assert.Equal(html, Rendered(markdown, tables: true));
	}

	[Theory]
	[InlineData("a",              new[] { "a" })]
	[InlineData("| a |",          new[] { "a" })]
	[InlineData("a | b",          new[] { "a", "b" })]
	[InlineData("| a | b |  ",    new[] { "a", "b" })]
	[InlineData("| |",            new[] { "" })]
	[InlineData("||",             new[] { "" })]
	[InlineData("|a||b|",         new[] { "a", "", "b" })]
	[InlineData("| a \\| b |",    new[] { "a \\| b" })]
	[InlineData("| a \\\\| b |",  new[] { "a \\\\| b" })]
	[InlineData("a \\|",          new[] { "a \\|" })]
	public void A_row_is_split_into_its_cells(string row, string[] cells)
	{
		var delimiter = "|" + string.Join("|", cells.Select(static _ => "-")) + "|";
		var text      = row + "\n" + delimiter + "\n";
		var document  = MarkdownParser.Parse(text, tables: true);
		var table     = Assert.IsType<Table>(Assert.Single(document.Content));
		var head      = Assert.IsType<TableHead>(table.Content[0]);
		var header    = Assert.IsType<TableRow>(Assert.Single(head.Content));

		Assert.Equal(cells, header.Content.Select(cell => text.Substring(cell.Start, cell.Length)));
	}

	[Fact]
	public void Columns_are_aligned_as_the_delimiter_row_says()
	{
		var html = Rendered("a|b|c|d\n-|:-|-:|:-:\n", tables: true);

		Assert.Contains("<th>a</th>\n<th align=\"left\">b</th>\n<th align=\"right\">c</th>\n<th align=\"center\">d</th>\n", html, StringComparison.Ordinal);
	}

	/// <summary>
	/// Every node of the specification's table examples, and of tables whose cells hold escaped pipes,
	/// stands inside its parent, after the node before it and on the characters it was read from; a
	/// cell on its text, and a code span with an escaped pipe on its backticks.
	/// </summary>
	[Theory]
	[InlineData("| f\\|oo  |\n| ------ |\n| b `\\|` az |\n| b **\\|** im |")]
	[InlineData("| `a\\|` | \\| |\n|-|-|\n| x\\|y\\| | z |\n")]
	[InlineData("a | b\r\n-- | --\r\n\r\nc")]
	[InlineData("| a |\n| - |\n| b | c |\n|\n")]
	public void Every_node_of_a_table_stands_where_it_was_read(string text)
	{
		var document = MarkdownParser.Parse(text, tables: true);

		Assert.Contains(document.Content, static block => block is Table);

		SpanTests.Check(text, document);

		foreach (var cell in Cells(document))
		{
			var covered = text.Substring(cell.Start, cell.Length);

			Assert.Equal(covered.Trim(' ', '\t'), covered);
			Assert.DoesNotContain('\n', covered);

			if (cell.Content.Count > 0)
			{
				Assert.Equal(cell.Start, cell.Content[0].Start);
				Assert.Equal(cell.End, cell.Content[^1].End);
			}
		}
	}

	[Fact]
	public void Every_node_of_the_specification_s_table_examples_stands_where_it_was_read()
	{
		var examples = GfmExamples.Extensions.Where(static example => example.Extension == "table").ToList();

		Assert.Equal(8, examples.Count);

		foreach (var example in examples)
			SpanTests.Check(example.Example.Markdown, MarkdownParser.Parse(example.Example.Markdown, tables: true));
	}

	[Fact]
	public void A_cell_s_escaped_pipe_in_a_code_span_is_a_pipe_and_the_span_is_the_source_s()
	{
		const string text = "| a `\\|` b |\n| - |\n";

		var cell = Cells(MarkdownParser.Parse(text, tables: true)).First();
		var code = Assert.Single(cell.Content.OfType<Code>());

		Assert.Equal("|", code.Literal);
		Assert.Equal("`\\|`", text.Substring(code.Start, code.Length));
	}

	/// <summary>
	/// Both publications of the block grammar, with tables and without, are read by the methods the
	/// generator writes per rule and not by its shared automaton, which reads several times more
	/// slowly: the automaton's entry is a method of its own, which the class has only where some
	/// publication is read by it. A guard handed a value a rule built, in a grammar where a
	/// construction asks for the whole input, takes the grammar off the methods.
	/// </summary>
	[Fact]
	public void Both_publications_of_the_block_grammar_are_read_by_methods()
	{
		const BindingFlags Declared = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;

		var methods = typeof(MarkdownBlocks).GetMethods(Declared).Select(static method => method.Name).ToHashSet(StringComparer.Ordinal);

		Assert.Contains("RecWhole_DotGram_Document", methods);
		Assert.DoesNotContain("Recognize_DotGram", methods);
	}

	static TableCell[] Cells(Document document)
	{
		return
		[
			.. document.Content
				.OfType<Table>()
				.SelectMany(static table => table.Content)
				.SelectMany(static part => part.Children)
				.SelectMany(static row => row.Children)
				.Cast<TableCell>(),
		];
	}

	static string Rendered(string markdown, bool tables)
	{
		return HtmlRenderer.Render(MarkdownParser.Parse(markdown, tables: tables));
	}
}
