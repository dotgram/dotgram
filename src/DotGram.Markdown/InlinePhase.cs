using System;
using System.Collections.Generic;
using System.Text;

namespace DotGram.Markdown;

/// <summary>
/// The inline phase of one leaf: its segments joined into a text, the text read into tokens
/// (<c>MarkdownInlines.gram</c>), the tokens' brackets made into links and images and their runs
/// paired into emphasis (<see cref="BracketPass"/>, <see cref="EmphasisPass"/>), and every node's
/// span mapped from the joined text back to the source.
/// </summary>
/// <remarks>
/// <para>
/// The joined text is the segments with a line feed between each two. A character of a segment
/// maps to the character of the source it was taken from; the line feed after a segment stands for
/// everything the segments leave out between that segment's end and the next one's start — the
/// line ending, and the indentation or a container's prefix on the next line — so a node that ends
/// with it ends where the next segment begins.
/// </para>
/// <para>
/// At the top level of a document the mapping is almost the identity. It is here because a leaf
/// inside a container has the container's prefix between its lines, and the inline phase is not to
/// change when containers arrive.
/// </para>
/// </remarks>
static class InlinePhase
{
	/// <summary>
	/// The inline nodes of a leaf whose text is <paramref name="segments"/> of <paramref name="source"/>,
	/// spanned in <paramref name="source"/>; a reference is looked up in <paramref name="definitions"/>.
	/// </summary>
	public static List<Node> Read(
		string                                      source,
		Segment[]                                   segments,
		Dictionary<string,LinkReferenceDefinition>  definitions,
		ParseCounters?                              counters)
	{
		var text    = Joined(source, segments);
		var context = new InlineContext(text, counters);
		var tokens  = MarkdownInlines.ParseInlines(text, context);
		var nodes   = BracketPass.Run(text, tokens, context, definitions, counters);

		Map(nodes, segments, counters);

		return nodes;
	}

	/// <summary>The segments' characters, a line feed between each two.</summary>
	public static string Joined(string source, Segment[] segments)
	{
		if (segments.Length == 1)
			return source.Substring(segments[0].Start, segments[0].Length);

		var text = new StringBuilder();

		for (var index = 0; index < segments.Length; index++)
		{
			if (index > 0)
				text.Append('\n');

			text.Append(source, segments[index].Start, segments[index].Length);
		}

		return text.ToString();
	}

	/// <summary>
	/// Every node's span, read in the joined text, set to the span of the source it stands for. The
	/// nodes are taken in document order, in which their starts never go back, so the segment of a
	/// start is found by moving forward from the last one; an end is found from its start's
	/// segment by a search that doubles its step, which is one step where a node ends in the line it
	/// began on.
	/// </summary>
	static void Map(List<Node> nodes, Segment[] segments, ParseCounters? counters)
	{
		var offsets = new int[segments.Length];

		for (var index = 1; index < segments.Length; index++)
			offsets[index] = offsets[index - 1] + segments[index - 1].Length + 1;

		var steps   = 0L;
		var segment = 0;
		var pending = new List<(List<Node> Nodes, int Index)> { (nodes, 0) };

		while (pending.Count > 0)
		{
			var (siblings, index) = pending[^1];

			if (index == siblings.Count)
			{
				pending.RemoveAt(pending.Count - 1);

				continue;
			}

			pending[^1] = (siblings, index + 1);

			var node  = siblings[index];
			var start = node.Start;
			var end   = node.End;

			while (segment + 1 < segments.Length && offsets[segment + 1] <= start)
			{
				segment++;
				steps++;
			}

			var last = node.Length == 0 ? segment : Containing(offsets, segment, end - 1, ref steps);

			node.Start = segments[segment].Start + (start - offsets[segment]);

			if (node.Length > 0)
			{
				// The line feed after a segment's last character reaches to where the next segment begins.
				var feed = end - 1 == offsets[last] + segments[last].Length;

				node.Length = (feed ? segments[last + 1].Start : segments[last].Start + (end - 1 - offsets[last]) + 1) - node.Start;
			}

			steps++;

			if (node is ParentNode parent)
				pending.Add((parent.Content, 0));
			else if (node is Image image)
				pending.Add((image.Description, 0));
		}

		if (counters is not null)
			counters.MappingSteps += steps;
	}

	/// <summary>The segment the joined text's <paramref name="position"/> belongs to, its line feed included, from <paramref name="from"/> on.</summary>
	static int Containing(int[] offsets, int from, int position, ref long steps)
	{
		var low  = from;
		var step = 1;

		// Gallop to a segment that begins past the position, then halve back to the one before it.
		while (low + step < offsets.Length && offsets[low + step] <= position)
		{
			low  += step;
			step *= 2;
			steps++;
		}

		var high = Math.Min(low + step, offsets.Length) - 1;

		while (low < high)
		{
			var middle = low + (high - low + 1) / 2;

			if (offsets[middle] <= position)
				low = middle;
			else
				high = middle - 1;

			steps++;
		}

		return low;
	}
}
