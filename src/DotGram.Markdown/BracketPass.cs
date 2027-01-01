using System;
using System.Collections.Generic;

namespace DotGram.Markdown;

/// <summary>
/// Links and images, found over a leaf's tokens by the bracket stack of the specification's
/// appendix ("look for link or image"), with emphasis paired inside and around them
/// (<see cref="EmphasisPass"/>): the pass that turns the tokens into the leaf's inline list.
/// </summary>
/// <remarks>
/// <para>
/// A <c>[</c> or a <c>![</c> goes on the stack; a <c>]</c> looks at the opener on top. After the
/// <c>]</c> it reads, in the leaf's text, an inline link's destination and title between
/// parentheses, or a reference's label, and looks the label up in the document's definitions; a
/// link with no label of its own, or an empty one, is looked up by its text. A link or an image
/// made, the runs of <c>*</c> and <c>_</c> in its text are paired and taken off the stack, so that
/// none of them pairs with one outside; and a link makes every link opener below it inactive, since
/// there are no links inside links. Images do not, and may hold links.
/// </para>
/// <para>
/// What was read after the <c>]</c> is the link's. The tokens the grammar read there are passed
/// over, and where one of them reaches past the end of what the link read, the text is read again
/// from that end, an inline at a time (<c>MarkdownInlines.TryParseInline</c>), until a reading ends
/// where a token of the first reading begins: from there on, the first reading is what a reading
/// from that end would have been.
/// </para>
/// <para>
/// The work is linear in the tokens: an opener is taken off the stack once, at its <c>]</c> or
/// never; the openers made inactive are those below a mark, not visited; the text of a link is read
/// as its label only for an opener with no bracket after it, and such texts do not overlap; and the
/// text is read again only forward. <see cref="ParseCounters.BracketSteps"/> counts the tokens
/// visited, those passed over, and the characters of the labels looked up.
/// </para>
/// </remarks>
static class BracketPass
{
	/// <summary>The most characters a link label holds between its brackets.</summary>
	const int LongestLabel = 999;

	/// <summary>A <c>[</c> or a <c>![</c> on the stack.</summary>
	sealed class Opener(int item, bool image, int content, int bottom)
	{
		/// <summary>Its item in the inline list: the bracket as text, for as long as it opens nothing.</summary>
		public readonly int  Item    = item;
		public readonly bool Image   = image;

		/// <summary>Where the text after the bracket begins.</summary>
		public readonly int  Content = content;

		/// <summary>The run on top of the delimiter stack when it was made, -1 for none: the runs above it are its text's.</summary>
		public readonly int  Bottom  = bottom;

		/// <summary>Whether a bracket has opened after it, which makes its text no link label.</summary>
		public bool          BracketAfter;
	}

	/// <summary>
	/// The inline nodes of a leaf whose text is <paramref name="text"/>, read into
	/// <paramref name="tokens"/>, their spans in that text; a reference is looked up in
	/// <paramref name="definitions"/>, by the labels' common form.
	/// </summary>
	public static List<Node> Run(
		string                                      text,
		InlineToken[]                               tokens,
		InlineContext                               context,
		Dictionary<string,LinkReferenceDefinition>  definitions,
		ParseCounters?                              counters)
	{
		var items      = new List<EmphasisPass.Item>(tokens.Length);
		var delimiters = new List<EmphasisPass.Delimiter>();
		var openers    = new List<Opener>();
		var head       = -1;
		var last       = -1;
		var top        = -1;
		var inactive   = 0;
		var steps      = 0L;
		var pairing    = 0L;
		var next       = 0;
		var again      = -1;

		while (true)
		{
			InlineToken token;

			if (again >= 0)
			{
				var position = again;

				// Something stands at every position short of the end, if only one character of text.
				MarkdownInlines.TryParseInline(text, ref position, context, out token);

				next  = Past(tokens, next, position, ref steps);
				again = Resumed(text, tokens, next, position);
			}
			else if (next < tokens.Length)
			{
				token = tokens[next++];
			}
			else
			{
				break;
			}

			steps++;

			switch (token.Kind)
			{
				case InlineKind.Delimiters:
					last = Appended(items, ref head, last, ItemOf(items, token));

					var delimiter = EmphasisPass.Classified(text, last, token);

					delimiter.Previous = top;

					if (top >= 0)
						delimiters[top].Next = delimiters.Count;

					top = delimiters.Count;

					delimiters.Add(delimiter);
					break;

				case InlineKind.LinkOpener:
				case InlineKind.ImageOpener:
					last = Appended(items, ref head, last, ItemOf(items, token));

					if (openers.Count > 0)
						openers[^1].BracketAfter = true;

					openers.Add(new Opener(last, token.Kind == InlineKind.ImageOpener, token.Start + token.Length, top));
					break;

				case InlineKind.Closer:
					var opener = openers.Count > 0 ? openers[^1] : null;
					var end    = -1;
					var target = "";
					var title  = (string?)null;

					// A link opener below a link is inactive, and closes nothing.
					if (opener is not null && (opener.Image || openers.Count - 1 >= inactive))
						end = Tail(text, token.Start, opener, context, definitions, out target, out title, ref steps);

					last = Appended(items, ref head, last, ItemOf(items, token));

					if (opener is not null)
						openers.RemoveAt(openers.Count - 1);

					if (end < 0)
					{
						inactive = Math.Min(inactive, openers.Count);

						break;
					}

					// The runs of the text are paired now, and none of them is left on the stack.
					head = EmphasisPass.Pair(items, delimiters, opener!.Bottom, top, head, ref pairing);
					top  = opener.Bottom;

					if (top >= 0)
						delimiters[top].Next = -1;

					last     = Made(items, ref head, opener, last, end, target, title);
					inactive = opener.Image ? Math.Min(inactive, openers.Count) : openers.Count;
					next     = Past(tokens, next, end, ref steps);
					again    = Resumed(text, tokens, next, end);
					break;

				default:
					last = Appended(items, ref head, last, ItemOf(items, token));
					break;
			}
		}

		head = EmphasisPass.Pair(items, delimiters, -1, top, head, ref pairing);

		if (counters is not null)
		{
			counters.BracketSteps  += steps;
			counters.EmphasisSteps += pairing;
		}

		return EmphasisPass.Built(text, items, head);
	}

	/// <summary>The item a token stands for; an autolink's, with its text, what stands between its angle brackets.</summary>
	static EmphasisPass.Item ItemOf(List<EmphasisPass.Item> items, InlineToken token)
	{
		switch (token.Kind)
		{
			case InlineKind.Code:      return new EmphasisPass.Item(NodeKind.Code, token.Start, token.Length, token.Literal);
			case InlineKind.SoftBreak: return new EmphasisPass.Item(NodeKind.SoftBreak, token.Start, token.Length, null);
			case InlineKind.LineBreak: return new EmphasisPass.Item(NodeKind.LineBreak, token.Start, token.Length, null);
			case InlineKind.Html:      return new EmphasisPass.Item(NodeKind.HtmlInline, token.Start, token.Length, null);

			case InlineKind.Autolink:
				var link = new EmphasisPass.Item(NodeKind.Link, token.Start, token.Length, token.Literal);

				link.First = items.Count;

				items.Add(new EmphasisPass.Item(NodeKind.Text, token.Start + 1, token.Length - 2, null));

				return link;

			default:
				return new EmphasisPass.Item(NodeKind.Text, token.Start, token.Length, token.Literal);
		}
	}

	/// <summary><paramref name="item"/> added after <paramref name="last"/>, the last item of the list; returns its index.</summary>
	static int Appended(List<EmphasisPass.Item> items, ref int head, int last, EmphasisPass.Item item)
	{
		item.Previous = last;

		if (last >= 0)
			items[last].Next = items.Count;
		else
			head = items.Count;

		items.Add(item);

		return items.Count - 1;
	}

	/// <summary>
	/// What makes the <c>]</c> at <paramref name="closer"/> close <paramref name="opener"/>: where
	/// the link ends, its destination and its title; or -1 where nothing after the <c>]</c> makes it
	/// a link.
	/// </summary>
	/// <remarks>
	/// An inline link is tried first, then a reference: a full one, whose label is looked up and, not
	/// found, makes no link; a collapsed one, <c>[]</c>, or a shortcut, which is the link's text
	/// alone, both looked up by that text. An opener with a bracket after it has a text that is no
	/// label, and no text longer than a label can be is looked up.
	/// </remarks>
	static int Tail(
		string                                      text,
		int                                         closer,
		Opener                                      opener,
		InlineContext                               context,
		Dictionary<string,LinkReferenceDefinition>  definitions,
		out string                                  destination,
		out string?                                 title,
		ref long                                    steps)
	{
		var after = closer + 1;
		var end   = Inline(text, after, context, out destination, out title);

		if (end >= 0)
			return end;

		var label = (string?)null;

		end = after;

		if (after < text.Length && text[after] == '[')
		{
			var position = after;

			if (MarkdownInlines.TryParseLinkLabel(text, ref position, out var written))
			{
				label = written;
				end   = position;
			}
			else if (after + 1 < text.Length && text[after + 1] == ']')
			{
				end = after + 2;
			}
		}

		if (label is null && !opener.BracketAfter && closer - opener.Content <= LongestLabel)
			label = text.Substring(opener.Content, closer - opener.Content);

		if (label is null)
			return -1;

		steps += label.Length;

		if (!definitions.TryGetValue(LinkLabels.Normalized(label), out var definition))
			return -1;

		destination = definition.Destination;
		title       = definition.Title;

		return end;
	}

	/// <summary>
	/// An inline link's tail at <paramref name="after"/>, just past the <c>]</c>: where it ends, just
	/// past its <c>)</c>, and its destination and title; or -1.
	/// </summary>
	/// <remarks>
	/// Between the parentheses: spaces and tabs, among which at most one line ending stands, before
	/// and after each part; a destination, which may be left out, where nothing but the <c>)</c>
	/// follows; and a title, only after such space.
	/// </remarks>
	static int Inline(string text, int after, InlineContext context, out string destination, out string? title)
	{
		destination = "";
		title       = null;

		if (after >= text.Length || text[after] != '(')
			return -1;

		var position = MarkdownBlocks.Whitespace(text, after + 1);

		if (position < text.Length && text[position] != ')')
		{
			if (!MarkdownInlines.TryParseLinkDestination(text, ref position, context, out var read))
				return -1;

			var gap = MarkdownBlocks.Whitespace(text, position);

			if (gap > position && MarkdownInlines.TryParseLinkTitle(text, ref gap, out var titled))
			{
				title = titled;
				gap   = MarkdownBlocks.Whitespace(text, gap);
			}

			destination = read;
			position    = gap;
		}

		if (position >= text.Length || text[position] != ')')
		{
			title = null;

			return -1;
		}

		return position + 1;
	}

	/// <summary>
	/// The link or image <paramref name="opener"/> and the <c>]</c> at <paramref name="closer"/> make,
	/// reaching to <paramref name="end"/>, in the place of the two brackets, what stood between them
	/// its children; returns its index, which is the list's last.
	/// </summary>
	static int Made(List<EmphasisPass.Item> items, ref int head, Opener opener, int closer, int end, string destination, string? title)
	{
		var open  = items[opener.Item];
		var kind  = opener.Image ? NodeKind.Image : NodeKind.Link;
		var made  = new EmphasisPass.Item(kind, open.Start, end - open.Start, destination) { Title = title };
		var index = items.Count;

		if (open.Next != closer)
		{
			made.First = open.Next;

			items[open.Next].Previous             = -1;
			items[items[closer].Previous].Next = -1;
		}

		made.Previous = open.Previous;

		if (open.Previous >= 0)
			items[open.Previous].Next = index;
		else
			head = index;

		items.Add(made);

		return index;
	}

	/// <summary>The first of <paramref name="tokens"/> from <paramref name="next"/> on that begins at or after <paramref name="position"/>.</summary>
	static int Past(InlineToken[] tokens, int next, int position, ref long steps)
	{
		while (next < tokens.Length && tokens[next].Start < position)
		{
			next++;
			steps++;
		}

		return next;
	}

	/// <summary>
	/// Where the text is to be read again, given that the reading has come to
	/// <paramref name="position"/> and <paramref name="next"/> is the first token at or after it:
	/// nowhere, -1, where that token begins there, or where the text ends there.
	/// </summary>
	static int Resumed(string text, InlineToken[] tokens, int next, int position)
	{
		var aligned = next < tokens.Length ? tokens[next].Start == position : position >= text.Length;

		return aligned ? -1 : position;
	}
}
