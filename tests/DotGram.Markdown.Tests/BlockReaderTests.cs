using System;
using System.Reflection;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>
/// The block grammar is read by methods, a method a rule, and not by the jump machine, which reads
/// it several times slower: every entry of <c>MarkdownBlocks</c> goes through the generated reader.
/// </summary>
/// <remarks>
/// Told by the reader's own count of entries into <c>Document</c>, which the generated parsers keep
/// under DOTGRAM_COUNTS (defined by this library's project) and which only a grammar read by
/// methods has. The counters are static, so the test runs alone.
/// </remarks>
[Collection(typeof(Alone))]
public sealed class BlockReaderTests
{
	/// <summary>A text every kind of block the grammar reads stands in, a paragraph's guard called too.</summary>
	const string Text = "# a\n\n---\n\n```\nb\n```\n\n<div>\n\n    c\n\n[d]: /e\n===\n\nf\ng\n---\n";

	[Theory]
	[InlineData("ParseDocument")]
	[InlineData("TryParseDocument")]
	[InlineData("TryParseDocument, out")]
	public void An_entry_of_the_block_grammar_is_read_by_methods(string entry)
	{
		var reader = typeof(MarkdownBlocks).GetNestedType("Reader_DotGram", BindingFlags.NonPublic);

		Assert.True(reader is not null, "MarkdownBlocks has no reader: the grammar is no longer read by methods");

		var entered = reader.GetField("CountEntered_Document", BindingFlags.NonPublic | BindingFlags.Static);

		Assert.NotNull(entered);

		entered.SetValue(null, 0L);

		var read = entry switch
		{
			"ParseDocument"    => MarkdownBlocks.ParseDocument(Text).Length > 0,
			"TryParseDocument" => MarkdownBlocks.TryParseDocument(Text).IsSuccess,
			_                  => MarkdownBlocks.TryParseDocument(Text, out var blocks) && blocks.Length > 0,
		};

		Assert.True(read, entry);
		Assert.True((long)entered.GetValue(null)! > 0, $"{entry} does not read the document by the reader's methods");
	}
}
