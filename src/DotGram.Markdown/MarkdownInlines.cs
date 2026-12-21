using System;
using System.Collections.Generic;

namespace DotGram.Markdown;

/// <summary>
/// The inline phase's tokens: a leaf's text read into a flat run (<c>MarkdownInlines.gram</c>).
/// </summary>
/// <remarks>
/// The immediate carrier is named so that the build says so if the grammar ever stops being one it
/// can carry: the deferred carrier reads this grammar about three times slower. A recognizer that
/// kept a value would be such a change, which is why <see cref="ClosedCodeSpan"/> only measures.
/// </remarks>
[Gram(Carrier = GramCarrier.Immediate)]
static partial class MarkdownInlines
{
	/// <summary>
	/// A code span: the backtick run at <paramref name="position"/> and the content up to the first
	/// later run of the same length, found in the context's index rather than by reading on. Where
	/// there is none, nothing is read, and the run is literal text.
	/// </summary>
	/// <remarks>
	/// Read by the grammar, a run with no closer would read to the end of the leaf before giving up,
	/// and a leaf of such runs, each of another length, would be read once for each of them.
	/// </remarks>
	static bool ClosedCodeSpan(ParserInput<char> input, ref int position, InlineContext context)
	{
		var length = 0;

		while (input.Peek(position + length, out var character) && character == '`')
			length++;

		var closer = length == 0 ? -1 : context.BacktickRun(position + length, length);

		if (closer < 0)
			return false;

		position = closer + length;

		return true;
	}
}

/// <summary>What the inline phase knows of a leaf's text before it reads it: where its backtick runs stand.</summary>
sealed class InlineContext
{
	/// <summary>The starts of the text's backtick runs, each run as long as it goes, by their length, in order.</summary>
	readonly Dictionary<int, List<int>> _runs = new();

	public InlineContext(string text)
	{
		var index = 0;

		while (index < text.Length)
		{
			if (text[index] != '`')
			{
				index++;

				continue;
			}

			var start = index;

			while (index < text.Length && text[index] == '`')
				index++;

			if (!_runs.TryGetValue(index - start, out var starts))
			{
				starts = new List<int>();

				_runs.Add(index - start, starts);
			}

			starts.Add(start);
		}
	}

	/// <summary>
	/// Where the first backtick run of exactly <paramref name="length"/> begins at or after
	/// <paramref name="from"/>, or -1. <paramref name="from"/> is where a run ended, so no run
	/// begins inside it.
	/// </summary>
	public int BacktickRun(int from, int length)
	{
		if (!_runs.TryGetValue(length, out var starts))
			return -1;

		var found = starts.BinarySearch(from);

		if (found < 0)
			found = ~found;

		return found < starts.Count ? starts[found] : -1;
	}

	/// <summary>
	/// Where a reading begins, for a refused text to be read again from it: the index is written
	/// before the reading and never by it, so there is nothing to keep.
	/// </summary>
	/// <remarks>
	/// With this pair the parser reads a leaf once, without recording what it would say of a refusal,
	/// and only a refused leaf twice; without it every leaf would be read recording.
	/// </remarks>
	public int Mark()
	{
		return 0;
	}

	/// <summary>Back to where <see cref="Mark"/> was taken, which nothing has moved from.</summary>
	public void Rollback(int mark)
	{
		_ = mark;
	}
}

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
	/// A code span, from its text, the two backtick runs included: what stands between them, line
	/// endings read as spaces, and one space taken from each end where both ends have one and the
	/// content is not all spaces.
	/// </summary>
	public static InlineToken Code(int start, string text)
	{
		var run = 0;

		while (text[run] == '`')
			run++;

		var content = text.Substring(run, text.Length - 2 * run).Replace('\n', ' ');

		if (content.Length >= 2 && content[0] == ' ' && content[^1] == ' ' && content.Trim(' ').Length > 0)
			content = content.Substring(1, content.Length - 2);

		return new InlineToken(InlineKind.Code, start, text.Length, content);
	}
}
