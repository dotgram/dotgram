using System;
using System.Collections.Generic;

namespace DotGram.Markdown;

/// <summary>
/// The inline phase's tokens: a leaf's text read into a flat run (<c>MarkdownInlines.gram</c>).
/// </summary>
/// <remarks>
/// The immediate carrier is named so that the build says so if the grammar ever stops being one it
/// can carry: the deferred carrier reads this grammar about three times slower. A recognizer that
/// kept a value would be such a change, which is why the recognizers here only measure.
/// </remarks>
[GramInclude(typeof(MarkdownHtml), Alias = "Html")]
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

	/// <summary>The rest of an HTML comment, through the first <c>--&gt;</c> at or after <paramref name="position"/>.</summary>
	static bool CommentEnd(ParserInput<char> input, ref int position, InlineContext context)
	{
		return Through(input, ref position, context, InlineContext.CommentCloser);
	}

	/// <summary>The rest of a processing instruction, through the first <c>?&gt;</c>.</summary>
	static bool InstructionEnd(ParserInput<char> input, ref int position, InlineContext context)
	{
		return Through(input, ref position, context, InlineContext.InstructionCloser);
	}

	/// <summary>The rest of a CDATA section, through the first <c>]]&gt;</c>.</summary>
	static bool CdataEnd(ParserInput<char> input, ref int position, InlineContext context)
	{
		return Through(input, ref position, context, InlineContext.CdataCloser);
	}

	/// <summary>The rest of a declaration, through the first <c>&gt;</c>.</summary>
	static bool DeclarationEnd(ParserInput<char> input, ref int position, InlineContext context)
	{
		return Through(input, ref position, context, InlineContext.DeclarationCloser);
	}

	/// <summary>
	/// Past the first occurrence of a closer at or after <paramref name="position"/>, where that
	/// lies in the input; where none does, nothing is read.
	/// </summary>
	static bool Through(ParserInput<char> input, ref int position, InlineContext context, int closer)
	{
		var end = context.Through(position, closer);

		if (end < 0 || !input.Ensure(position, end - position))
			return false;

		position = end;

		return true;
	}

	/// <summary>
	/// A bare link destination: from <paramref name="position"/> to the first space or control
	/// character, or to a closing parenthesis that no opening one inside the destination matches,
	/// whichever comes first; refused where it would be empty, where it begins with <c>&lt;</c>, or
	/// where its parentheses do not balance at its end.
	/// </summary>
	/// <remarks>
	/// The context's index answers for its whole text, read from a position no backslash stands
	/// before, which is where every link and definition begins one. A window short of the text, or
	/// a destination begun after a backslash, is read through instead.
	/// </remarks>
	static bool BareDestination(ParserInput<char> input, ref int position, InlineContext context)
	{
		if (!input.Peek(position, out var first) || first == '<')
			return false;

		var indexed = input.Ensure(0, context.Length) &&
			!(position > 0 && input.Peek(position - 1, out var before) && before == '\\');
		var end = indexed ? context.BareDestinationEnd(position) : ReadDestination(input, position, context);

		if (end <= position)
			return false;

		position = end;

		return true;
	}

	/// <summary>A bare destination read from <paramref name="from"/> a character at a time, or -1.</summary>
	static int ReadDestination(ParserInput<char> input, int from, InlineContext context)
	{
		var depth = 0;
		var index = from;

		while (input.Peek(index, out var character) && !InlineContext.IsStop(character))
		{
			if (character == '\\' && input.Peek(index + 1, out var next) && InlineContext.IsAsciiPunctuation(next))
			{
				index += 2;

				continue;
			}

			if (character == '(')
				depth++;

			if (character == ')')
			{
				// At depth zero this parenthesis is not the destination's: it closes the link.
				if (depth == 0)
					break;

				depth--;
			}

			index++;
		}

		context.Count(index - from);

		// Above zero, a parenthesis is left open.
		return depth == 0 ? index : -1;
	}

	/// <summary>The text of <paramref name="span"/> with its escapes and references resolved.</summary>
	static string Resolved(string input, SourceSpan span)
	{
		return TryParseLiteral(input, span.Start, span.Length).Value;
	}

	static bool IsLabel(string label)
	{
		if (label.Length > 999)
			return false;

		foreach (var character in label)
		{
			if (character is not (' ' or '\t' or '\n'))
				return true;
		}

		return false;
	}

	/// <summary>Whether what a reference was read as is a character: a name that is none is read as nothing.</summary>
	static bool IsReference(string value)
	{
		return value.Length > 0;
	}

	/// <summary>What the body of a reference stands for, or nothing where it names no character.</summary>
	static string Referenced(string body)
	{
		return Entities.Reference(body) ?? "";
	}

	/// <summary>What the body of a reference stands for, or the reference as written where it names no character.</summary>
	static string ReferencedOrWritten(string body)
	{
		return Entities.Reference(body) ?? "&" + body;
	}

	/// <summary>What a backslash stands for: the punctuation after it, or itself where none follows.</summary>
	static string Escaped(string punctuation)
	{
		return punctuation.Length == 0 ? "\\" : punctuation;
	}

	/// <summary>The pieces of a destination, a title or a literal, one after another.</summary>
	static string Joined(string[] parts)
	{
		return string.Concat(parts);
	}

	/// <summary>A label of a domain in an email address is at most 63 characters long.</summary>
	static bool IsDomainLabel(string label)
	{
		return label.Length <= 63;
	}
}

/// <summary>
/// What the inline phase knows of a leaf's text before it reads it: where its backtick runs stand,
/// and, worked out when first asked, where the strings that close an HTML comment, an instruction, a
/// CDATA section and a declaration stand, and where a bare link destination beginning anywhere
/// would end.
/// </summary>
/// <remarks>
/// Each answer is a lookup, so a construct left open costs what its opener costs rather than a
/// reading of the rest of the leaf, and a leaf of such openers is read once whatever their number.
/// <see cref="ParseCounters.SearchSteps"/> counts the characters indexed and the lookups made.
/// </remarks>
sealed class InlineContext
{
	public const int CommentCloser     = 0;
	public const int InstructionCloser = 1;
	public const int CdataCloser       = 2;
	public const int DeclarationCloser = 3;

	static readonly string[] Closers = ["-->", "?>", "]]>", ">"];

	readonly string         _text;
	readonly ParseCounters? _counters;

	/// <summary>The starts of the text's backtick runs, each run as long as it goes, by their length, in order.</summary>
	readonly Dictionary<int, List<int>> _runs = new();

	/// <summary>The starts of each of <see cref="Closers"/> in the text, in order; <c>null</c> until first asked.</summary>
	readonly List<int>?[] _closers = new List<int>?[Closers.Length];

	/// <summary>
	/// For a bare destination, per position: the depth of parentheses before it, the next space or
	/// control character at or after it, and the next closing parenthesis that takes the depth below
	/// the depth there; <c>null</c> until first asked.
	/// </summary>
	int[]? _depths;
	int[]? _nextStop;
	int[]? _nextUnmatched;

	/// <summary>How long the text is.</summary>
	public int Length => _text.Length;

	public InlineContext(string text, ParseCounters? counters = null)
	{
		_text     = text;
		_counters = counters;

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

		Count(text.Length);
	}

	/// <summary>
	/// Where the first backtick run of exactly <paramref name="length"/> begins at or after
	/// <paramref name="from"/>, or -1. <paramref name="from"/> is where a run ended, so no run
	/// begins inside it.
	/// </summary>
	public int BacktickRun(int from, int length)
	{
		Count(1);

		if (!_runs.TryGetValue(length, out var starts))
			return -1;

		return First(starts, from);
	}

	/// <summary>Where the first occurrence of the closer at or after <paramref name="from"/> ends, or -1.</summary>
	public int Through(int from, int closer)
	{
		Count(1);

		var starts = _closers[closer];

		if (starts is null)
		{
			starts           = Occurrences(Closers[closer]);
			_closers[closer] = starts;
		}

		var found = First(starts, from);

		return found < 0 ? -1 : found + Closers[closer].Length;
	}

	/// <summary>
	/// Where a bare link destination beginning at <paramref name="from"/> ends, or -1 where its
	/// parentheses do not balance there.
	/// </summary>
	/// <remarks>
	/// The index is read from the start of the text, and a character is escaped there as it is
	/// read from <paramref name="from"/> where no backslash stands just before it.
	/// </remarks>
	public int BareDestinationEnd(int from)
	{
		Count(1);

		if (_depths is null || _nextStop is null || _nextUnmatched is null)
			IndexDestinations();

		var stop      = _nextStop![from];
		var unmatched = _nextUnmatched![from];

		// The parenthesis that closes the link comes first: the destination ends before it, balanced.
		if (unmatched < stop)
			return unmatched;

		return _depths![stop] == _depths[from] ? stop : -1;
	}

	/// <summary>
	/// The three tables a bare destination is looked up in, in two passes over the text: forward,
	/// the depth of unescaped parentheses before each position; backward, the next stop and, with a
	/// stack of the positions still waiting for a lower depth, the next position where the depth
	/// falls below each one's.
	/// </summary>
	void IndexDestinations()
	{
		var length    = _text.Length;
		var depths    = new int[length + 1];
		var stops     = new int[length + 1];
		var unmatched = new int[length + 1];
		var depth     = 0;
		var index     = 0;

		while (index < length)
		{
			var character = _text[index];

			depths[index] = depth;

			if (character == '\\' && index + 1 < length && IsAsciiPunctuation(_text[index + 1]))
			{
				depths[index + 1] = depth;
				index            += 2;

				continue;
			}

			if (character == '(')
				depth++;
			else if (character == ')')
				depth--;

			index++;
		}

		depths[length] = depth;
		stops[length]  = length;

		var waiting = new List<int>();

		for (index = length; index >= 0; index--)
		{
			if (index < length)
				stops[index] = IsStop(_text[index]) ? index : stops[index + 1];

			// A position whose depth is below this one's ends it; one that is not cannot end any
			// position before it either, which is why it leaves the stack.
			while (waiting.Count > 0 && depths[waiting[^1]] >= depths[index])
				waiting.RemoveAt(waiting.Count - 1);

			// The depth falls below this position's just after the parenthesis that closes it.
			unmatched[index] = waiting.Count > 0 ? waiting[^1] - 1 : length + 1;

			waiting.Add(index);
		}

		_depths        = depths;
		_nextStop      = stops;
		_nextUnmatched = unmatched;

		Count(2L * length);
	}

	/// <summary>A space or a control character, which no bare destination holds.</summary>
	public static bool IsStop(char character)
	{
		return character <= ' ' || character == '\u007F';
	}

	public static bool IsAsciiPunctuation(char character)
	{
		return character is >= '!' and <= '/' or >= ':' and <= '@' or >= '[' and <= '`' or >= '{' and <= '~';
	}

	List<int> Occurrences(string closer)
	{
		var starts = new List<int>();
		var index  = _text.IndexOf(closer, StringComparison.Ordinal);

		while (index >= 0)
		{
			starts.Add(index);

			index = _text.IndexOf(closer, index + 1, StringComparison.Ordinal);
		}

		Count(_text.Length);

		return starts;
	}

	/// <summary>The first of <paramref name="starts"/> at or after <paramref name="from"/>, or -1.</summary>
	static int First(List<int> starts, int from)
	{
		var found = starts.BinarySearch(from);

		if (found < 0)
			found = ~found;

		return found < starts.Count ? starts[found] : -1;
	}

	/// <summary>Adds <paramref name="steps"/> to <see cref="ParseCounters.SearchSteps"/>.</summary>
	public void Count(long steps)
	{
		if (_counters is not null)
			_counters.SearchSteps += steps;
	}

	/// <summary>
	/// Where a reading begins, for a refused text to be read again from it: what the context holds
	/// is a function of the text alone, whenever it is worked out, so there is nothing to keep.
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

	/// <summary>An autolink, its destination in <see cref="InlineToken.Literal"/> and its text what stands between the brackets.</summary>
	Autolink,

	/// <summary>Raw HTML, written out as it stands.</summary>
	Html,

	/// <summary>A <c>[</c>, which may open a link.</summary>
	LinkOpener,

	/// <summary>A <c>![</c>, which may open an image.</summary>
	ImageOpener,

	/// <summary>A <c>]</c>, which may close a link or an image.</summary>
	Closer,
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

	public static InlineToken SoftBreak(int start, int length)
	{
		return new InlineToken(InlineKind.SoftBreak, start, length, null);
	}

	public static InlineToken LineBreak(int start, int length)
	{
		return new InlineToken(InlineKind.LineBreak, start, length, null);
	}

	public static InlineToken Delimiters(int start, int length)
	{
		return new InlineToken(InlineKind.Delimiters, start, length, null);
	}

	public static InlineToken Html(int start, int length)
	{
		return new InlineToken(InlineKind.Html, start, length, null);
	}

	public static InlineToken LinkOpener(int start)
	{
		return new InlineToken(InlineKind.LinkOpener, start, 1, null);
	}

	public static InlineToken ImageOpener(int start)
	{
		return new InlineToken(InlineKind.ImageOpener, start, 2, null);
	}

	public static InlineToken Closer(int start)
	{
		return new InlineToken(InlineKind.Closer, start, 1, null);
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

	/// <summary>An autolink to <paramref name="destination"/>, as written, before it is encoded for a URL.</summary>
	public static InlineToken Autolink(int start, int length, string destination)
	{
		return new InlineToken(InlineKind.Autolink, start, length, destination);
	}

	/// <summary>An autolink to the email <paramref name="address"/>, whose destination is the address as a <c>mailto:</c> URI.</summary>
	public static InlineToken EmailAutolink(int start, int length, string address)
	{
		return new InlineToken(InlineKind.Autolink, start, length, "mailto:" + address);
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
