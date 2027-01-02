using System;

namespace DotGram.Markdown;

/// <summary>
/// A CommonMark text read into its tree: the block phase over the whole text, then the inline
/// phase over each paragraph and heading. The link reference definitions stay in the tree where
/// they were written, and are gathered by their labels into the document's table before any
/// inline is read, since a link may name a definition written after it.
/// </summary>
static class MarkdownParser
{
	/// <summary>The tree of <paramref name="text"/>, every span in it a span of the text as given.</summary>
	/// <remarks>
	/// U+0000 is read as U+FFFD, the replacement character, as the specification asks of the input
	/// before anything else reads it: a block, a link destination or a label sees the replacement,
	/// never the control character. One UTF-16 unit stands for one, so no span moves, and a text
	/// without U+0000 is not copied.
	/// </remarks>
	public static Document Parse(string text, ParseCounters? counters = null)
	{
		text = text.Replace('\0', '\uFFFD');

		var document = new Document(0, text.Length);

		// Every line the block phase reads ends in a line ending. One added after the last line
		// moves nothing, so the spans read in the longer text are spans of this one, but for the
		// last block's, which is cut back to the end of the text.
		var lines = text.Length == 0 || text[^1] is '\n' or '\r' ? text : text + "\n";

		foreach (var block in MarkdownBlocks.ParseDocument(lines))
		{
			if (block.End > text.Length)
				block.Length = text.Length - block.Start;

			// A label defined twice is the first definition's.
			if (block is LinkReferenceDefinition definition && !document.Definitions.ContainsKey(definition.Key))
				document.Definitions.Add(definition.Key, definition);

			document.Content.Add(block);
		}

		foreach (var block in document.Content)
		{
			if (block is LeafBlock leaf && leaf.Segments.Length > 0)
				leaf.Content.AddRange(InlinePhase.Read(text, leaf.Segments, document.Definitions, counters));
		}

		return document;
	}
}

/// <summary>
/// What the passes written in C# did, counted, so that a test can hold the work to the size of
/// the input: a pass whose steps grow faster than its input is the defect, whatever a clock says.
/// </summary>
sealed class ParseCounters
{
	/// <summary>The runs of <c>*</c> and <c>_</c> the emphasis pass visited.</summary>
	public long EmphasisSteps;

	/// <summary>
	/// The tokens the bracket pass visited or passed over after a link, and the characters of the
	/// labels it looked up.
	/// </summary>
	public long BracketSteps;

	/// <summary>The nodes and segments the inline phase stepped over to map spans to the source.</summary>
	public long MappingSteps;

	/// <summary>The nodes the renderer wrote.</summary>
	public long RenderSteps;

	/// <summary>
	/// The characters the inline phase indexed and the lookups it made in its indexes, to find where
	/// a code span, an HTML comment, instruction, CDATA section or declaration, and a bare link
	/// destination end.
	/// </summary>
	public long SearchSteps;
}
