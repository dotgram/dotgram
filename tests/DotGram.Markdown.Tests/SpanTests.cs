using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DotGram.Markdown.Tests.CommonMark;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>
/// Where every node of the tree says it stands in the text: inside the text, inside its parent and
/// after the node before it, and on the characters it was read from.
/// </summary>
public sealed class SpanTests
{
	public static TheoryData<int> Examples()
	{
		return [.. SpecExamples.All.Select(static example => example.Number)];
	}

	[Theory]
	[MemberData(nameof(Examples))]
	public void Every_node_of_an_example_stands_where_it_was_read(int number)
	{
		var text     = SpecExamples.All[number - 1].Markdown;
		var document = MarkdownParser.Parse(text);

		Assert.Equal(0, document.Start);
		Assert.Equal(text.Length, document.Length);

		Check(text, document);

		foreach (var block in document.Content)
		{
			if (block is not LeafBlock leaf)
				continue;

			foreach (var segment in leaf.Segments)
			{
				Assert.InRange(segment.Start, leaf.Start, leaf.End);
				Assert.InRange(segment.End, segment.Start, leaf.End);
				Assert.DoesNotContain('\n', text.Substring(segment.Start, segment.Length));
				Assert.DoesNotContain('\r', text.Substring(segment.Start, segment.Length));
			}
		}
	}

	/// <summary>
	/// A leaf's lines handed to the inline phase with a prefix before each, as a container will have
	/// them: every node stands where the same node stands without the prefixes, moved by the prefixes
	/// before it, and a node that ends with a line's end reaches to where the next line's text begins.
	/// </summary>
	[Fact]
	public void The_inline_phase_maps_through_gaps_between_the_lines()
	{
		string[] prefixes = ["> ", ">   > ", "    ", ""];

		var leaves = 0;

		foreach (var example in SpecExamples.All)
		{
			if (example.NeedsContainers)
				continue;

			var plain = MarkdownParser.Parse(example.Markdown);

			if (plain.Content is not [Paragraph paragraph])
				continue;

			var segments = paragraph.Segments;
			var source   = new StringBuilder();
			var shifted  = new Segment[segments.Length];

			for (var index = 0; index < segments.Length; index++)
			{
				source.Append(prefixes[index % prefixes.Length]);
				shifted[index] = new Segment(source.Length, segments[index].Length);
				source.Append(example.Markdown, segments[index].Start, segments[index].Length).Append("\r\n");
			}

			var gapped = InlinePhase.Read(source.ToString(), shifted, plain.Definitions, null);

			Compare(example.Number, segments, paragraph.Content, shifted, gapped);
			leaves++;
		}

		Assert.True(leaves > 100, $"Only {leaves} examples are a single paragraph.");
	}

	static void Compare(int number, Segment[] segments, List<Node> plain, Segment[] shifted, List<Node> gapped)
	{
		Assert.Equal(plain.Count, gapped.Count);

		for (var index = 0; index < plain.Count; index++)
		{
			var one   = plain[index];
			var other = gapped[index];

			Assert.Equal(one.Kind, other.Kind);

			var start = Moved(segments, shifted, one.Start);
			var end   = Moved(segments, shifted, one.End);

			Assert.True(start == other.Start, $"Example {number}: a {one.Kind} begins at {other.Start}, not {start}.");
			Assert.True(end == other.End, $"Example {number}: a {one.Kind} ends at {other.End}, not {end}.");

			if (one is Text { } plainText && other is Text { } gappedText)
				Assert.Equal(plainText.Literal, gappedText.Literal);

			if (one is HtmlInline { } plainHtml && other is HtmlInline { } gappedHtml)
				Assert.Equal(plainHtml.Literal, gappedHtml.Literal);

			if (one is Link { } plainLink && other is Link { } gappedLink)
			{
				Assert.Equal(plainLink.Destination, gappedLink.Destination);
				Assert.Equal(plainLink.Title, gappedLink.Title);
			}

			if (one is Image { } plainImage && other is Image { } gappedImage)
			{
				Assert.Equal(plainImage.Destination, gappedImage.Destination);
				Assert.Equal(plainImage.Title, gappedImage.Title);
			}

			Compare(number, segments, [.. one.Children], shifted, [.. other.Children]);
		}
	}

	/// <summary>
	/// A position of the plain text where the shifted segments put it: moved with the segment it is
	/// in or at the end of. No node begins or ends between two segments, where the line ending and
	/// the next line's indentation stand: one that ends with a line's end ends where the next begins.
	/// </summary>
	static int Moved(Segment[] segments, Segment[] shifted, int position)
	{
		for (var index = segments.Length - 1; index >= 0; index--)
		{
			if (position >= segments[index].Start)
				return shifted[index].Start + (position - segments[index].Start);
		}

		return position;
	}

	/// <summary>Every node inside the text and its parent, after its elder sibling, and on the characters it says.</summary>
	static void Check(string text, Node root)
	{
		var pending = new List<Node> { root };

		while (pending.Count > 0)
		{
			var node = pending[^1];

			pending.RemoveAt(pending.Count - 1);

			Assert.InRange(node.Start, 0, text.Length);
			Assert.InRange(node.End, node.Start, text.Length);

			var before = node.Start;

			foreach (var child in node.Children)
			{
				Assert.True(child.Start >= before, $"A {child.Kind} at {child.Start} begins before {before}, inside a {node.Kind} at {node.Start}.");
				Assert.True(child.End <= node.End, $"A {child.Kind} ends at {child.End}, past its {node.Kind}'s end at {node.End}.");

				before = child.End;

				pending.Add(child);
			}

			var covered = text.Substring(node.Start, node.Length);

			switch (node)
			{
				case Text { } plain when plain.Literal.Length == node.Length && !covered.Contains('&') && !covered.Contains('\\'):
					Assert.Equal(plain.Literal, covered);
					break;

				case Code:
					Assert.True(covered[0] == '`' && covered[^1] == '`', $"A code span covers '{covered}'.");
					break;

				case Emphasis:
					Assert.True(covered[0] is '*' or '_' && covered[^1] == covered[0], $"Emphasis covers '{covered}'.");
					break;

				case Strong:
					Assert.True(covered.Length >= 4 && covered[0] is '*' or '_' && covered[1] == covered[0] && covered[^1] == covered[0] && covered[^2] == covered[0], $"Strong emphasis covers '{covered}'.");
					break;

				// An autolink covers its angle brackets, and its text what stands between them.
				case Link when covered[0] == '<':
					Assert.True(covered[^1] == '>' && node.Children is [Text { } inner] && inner.Start == node.Start + 1 && inner.End == node.End - 1, $"An autolink covers '{covered}'.");
					break;

				// A link of brackets covers them and what follows them, a destination and a title
				// between parentheses or a label between brackets; its text lies between the first two.
				case Link:
					Assert.True(covered[0] == '[' && covered[^1] is ')' or ']', $"A link covers '{covered}'.");
					Assert.True(node.Children.Count == 0 || node.Children[0].Start > node.Start, $"A link's text begins at its bracket, in '{covered}'.");
					break;

				case Image:
					Assert.True(covered.StartsWith("![", StringComparison.Ordinal) && covered[^1] is ')' or ']', $"An image covers '{covered}'.");
					Assert.True(node.Children.Count == 0 || node.Children[0].Start > node.Start + 1, $"An image's description begins at its bracket, in '{covered}'.");
					break;

				// Raw HTML on one line is the characters it covers; over several, its lines as the leaf joins them.
				case HtmlInline html:
					Assert.True(covered[0] == '<' && covered[^1] == '>', $"Raw HTML covers '{covered}'.");

					if (!covered.Contains('\n'))
						Assert.Equal(html.Literal, covered);

					break;

				case SoftBreak:
					Assert.True(covered.Contains('\n') || covered.Contains('\r'), $"A soft break covers '{covered}'.");
					break;

				case LineBreak:
					Assert.True(covered[0] is ' ' or '\\' && (covered.Contains('\n') || covered.Contains('\r')), $"A hard break covers '{covered}'.");
					break;
			}
		}
	}
}
