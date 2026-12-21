using System;

namespace DotGram.Markdown;

/// <summary>
/// The inline phase's tokens: a leaf's text read into a flat run (<c>MarkdownInlines.gram</c>).
/// </summary>
[Gram]
static partial class MarkdownInlines;

/// <summary>What an inline token is.</summary>
enum InlineKind
{
	/// <summary>Text, as <see cref="InlineToken.Literal"/> says, or as written where it says nothing.</summary>
	Text,

	/// <summary>A code span, its content in <see cref="InlineToken.Literal"/>.</summary>
	Code,

	SoftBreak,

	LineBreak,

	/// <summary>A run of <c>*</c> or of <c>_</c>, which may open or close emphasis.</summary>
	Delimiters,
}

/// <summary>
/// One token of a leaf's text: what it is, where it stands in the text the inline phase read, and,
/// where it is not simply the characters it covers, what it stands for.
/// </summary>
readonly struct InlineToken(InlineKind kind, int start, int length, string? literal)
{
	public readonly InlineKind Kind    = kind;
	public readonly int        Start   = start;
	public readonly int        Length  = length;
	public readonly string?    Literal = literal;

	public static InlineToken Of(InlineKind kind, int start, int length)
	{
		return new InlineToken(kind, start, length, null);
	}

	/// <summary>Text that is the characters it covers.</summary>
	public static InlineToken Raw(int start, int length)
	{
		return new InlineToken(InlineKind.Text, start, length, null);
	}

	/// <summary>Text that stands for something else than what it covers: an escape, a reference.</summary>
	public static InlineToken Text(int start, int length, string literal)
	{
		return new InlineToken(InlineKind.Text, start, length, literal);
	}

	/// <summary>A named reference, of a name the table holds.</summary>
	public static InlineToken Named(int start, int length, string name)
	{
		return new InlineToken(InlineKind.Text, start, length, Entities.Find(name) ?? throw new ArgumentException(name, nameof(name)));
	}

	/// <summary>
	/// A code span, from what stands between its backtick runs: line endings read as spaces, and one
	/// space taken from each end where both ends have one and the content is not all spaces.
	/// </summary>
	public static InlineToken Code(int start, int length, string body)
	{
		var content = body.Replace('\n', ' ');

		if (content.Length >= 2 && content[0] == ' ' && content[^1] == ' ' && content.Trim(' ').Length > 0)
			content = content.Substring(1, content.Length - 2);

		return new InlineToken(InlineKind.Code, start, length, content);
	}
}
