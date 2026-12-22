using System;

namespace DotGram.Markdown;

/// <summary>
/// HTML tags, read alike by the block and the inline phase (<c>MarkdownHtml.gram</c>): each
/// includes this grammar, and the block phase rebinds the one rule in which they differ.
/// </summary>
[Gram]
static partial class MarkdownHtml
{
}
