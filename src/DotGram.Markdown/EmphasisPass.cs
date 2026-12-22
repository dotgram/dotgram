using System;
using System.Collections.Generic;
using System.Globalization;

namespace DotGram.Markdown;

/// <summary>
/// Emphasis and strong emphasis, paired over a leaf's tokens by the delimiter stack of the
/// specification's appendix ("process emphasis"): for each run that may close, the nearest run below
/// it that may open, with the rule of three, and a bottom per kind of closer below which no opener
/// is looked for again.
/// </summary>
/// <remarks>
/// <para>
/// Whether a run may open or close is decided here and not in the grammar, from the characters on
/// either side of it in the leaf's text, by code point: a character outside the Basic Multilingual
/// Plane is one character, and whitespace and punctuation are as the specification defines them —
/// whitespace the <c>Zs</c> category and tab, line feed, form feed and carriage return, punctuation
/// the <c>P</c> and <c>S</c> categories.
/// </para>
/// <para>
/// The work is linear in the number of runs: every closer that finds no opener raises the bottom
/// for its kind to itself, so the runs below are not looked at again by a closer of that kind.
/// <see cref="ParseCounters.EmphasisSteps"/> counts the runs visited.
/// </para>
/// </remarks>
static class EmphasisPass
{
	/// <summary>A node of the leaf's inline list while it is being paired: siblings linked both ways, children as a sublist.</summary>
	sealed class Item(NodeKind kind, int start, int length, string? literal)
	{
		public NodeKind Kind     = kind;
		public int      Start    = start;
		public int      Length   = length;
		public string?  Literal  = literal;
		public int      Previous = -1;
		public int      Next     = -1;
		public int      First    = -1;
	}

	/// <summary>A run of <c>*</c> or <c>_</c> on the stack, its item's length what is left of it.</summary>
	sealed class Delimiter(int item, char character, int original, bool canOpen, bool canClose)
	{
		public readonly int  Item      = item;
		public readonly char Character = character;
		public readonly int  Original  = original;
		public readonly bool CanOpen   = canOpen;
		public readonly bool CanClose  = canClose;
		public int           Previous  = -1;
		public int           Next      = -1;
	}

	/// <summary>The inline nodes of a leaf whose text is <paramref name="text"/>, their spans in that text.</summary>
	public static List<Node> Run(string text, InlineToken[] tokens, ParseCounters? counters)
	{
		var items      = new List<Item>(tokens.Length);
		var delimiters = new List<Delimiter>();

		for (var index = 0; index < tokens.Length; index++)
		{
			var token = tokens[index];
			var item  = new Item(KindOf(token.Kind), token.Start, token.Length, token.Literal);

			item.Previous = index - 1;
			item.Next     = index + 1 < tokens.Length ? index + 1 : -1;

			items.Add(item);

			if (token.Kind == InlineKind.Delimiters)
			{
				var delimiter = Classified(text, index, token);

				delimiter.Previous = delimiters.Count - 1;

				if (delimiters.Count > 0)
					delimiters[^1].Next = delimiters.Count;

				delimiters.Add(delimiter);
			}
		}

		var head  = items.Count > 0 ? 0 : -1;
		var steps = 0L;

		head = Pair(items, delimiters, head, ref steps);

		if (counters is not null)
			counters.EmphasisSteps += steps;

		return Built(text, items, head);
	}

	static NodeKind KindOf(InlineKind kind)
	{
		return kind switch
		{
			InlineKind.Code      => NodeKind.Code,
			InlineKind.SoftBreak => NodeKind.SoftBreak,
			InlineKind.LineBreak => NodeKind.LineBreak,
			InlineKind.Autolink  => NodeKind.Link,
			InlineKind.Html      => NodeKind.HtmlInline,
			_                    => NodeKind.Text,
		};
	}

	/// <summary>Whether a run may open and whether it may close, from the characters on either side of it.</summary>
	static Delimiter Classified(string text, int item, InlineToken token)
	{
		var character = text[token.Start];
		var before    = token.Start - 1;
		var after     = token.Start + token.Length;

		// A character before the run that is a surrogate pair is read whole, from its first half.
		if (before >= 1 && char.IsLowSurrogate(text[before]) && char.IsHighSurrogate(text[before - 1]))
			before--;

		// The start and the end of the text are whitespace, as the line ending that stands there is.
		var spaceBefore       = before < 0 || IsWhitespace(text, before);
		var spaceAfter        = after >= text.Length || IsWhitespace(text, after);
		var punctuationBefore = before >= 0 && IsPunctuation(text, before);
		var punctuationAfter  = after < text.Length && IsPunctuation(text, after);

		var left  = !spaceAfter && (!punctuationAfter || spaceBefore || punctuationBefore);
		var right = !spaceBefore && (!punctuationBefore || spaceAfter || punctuationAfter);

		if (character == '*')
			return new Delimiter(item, character, token.Length, left, right);

		// An underscore inside a word neither opens nor closes.
		return new Delimiter(item, character, token.Length, left && (!right || punctuationBefore), right && (!left || punctuationAfter));
	}

	static bool IsWhitespace(string text, int index)
	{
		return text[index] is '\t' or '\n' or '\f' or '\r' || CharUnicodeInfo.GetUnicodeCategory(text, index) == UnicodeCategory.SpaceSeparator;
	}

	static bool IsPunctuation(string text, int index)
	{
		switch (CharUnicodeInfo.GetUnicodeCategory(text, index))
		{
			case UnicodeCategory.ConnectorPunctuation:
			case UnicodeCategory.DashPunctuation:
			case UnicodeCategory.OpenPunctuation:
			case UnicodeCategory.ClosePunctuation:
			case UnicodeCategory.InitialQuotePunctuation:
			case UnicodeCategory.FinalQuotePunctuation:
			case UnicodeCategory.OtherPunctuation:
			case UnicodeCategory.MathSymbol:
			case UnicodeCategory.CurrencySymbol:
			case UnicodeCategory.ModifierSymbol:
			case UnicodeCategory.OtherSymbol:
				return true;

			default:
				return false;
		}
	}

	/// <summary>Pairs the runs, wrapping what stands between an opener and its closer; returns the list's new head.</summary>
	static int Pair(List<Item> items, List<Delimiter> delimiters, int head, ref long steps)
	{
		// The bottom per kind of closer: its character, its original length modulo 3 and whether it
		// may open too, which is what the rule of three reads. An opener is looked for only above it,
		// that is among the runs made after the one it names; -1 is the bottom of the stack.
		var bottoms = new int[2 * 3 * 2];

		for (var index = 0; index < bottoms.Length; index++)
			bottoms[index] = -1;

		var current = delimiters.Count > 0 ? 0 : -1;

		while (current >= 0)
		{
			steps++;

			var closer = delimiters[current];

			if (!closer.CanClose)
			{
				current = closer.Next;

				continue;
			}

			var kind   = (closer.Character == '_' ? 6 : 0) + closer.Original % 3 * 2 + (closer.CanOpen ? 1 : 0);
			var bottom = bottoms[kind];
			var opener = closer.Previous;

			while (opener > bottom)
			{
				steps++;

				var candidate = delimiters[opener];

				if (candidate.Character == closer.Character && candidate.CanOpen && !Odd(candidate, closer))
					break;

				opener = candidate.Previous;
			}

			if (opener <= bottom)
			{
				bottoms[kind] = closer.Previous;

				var next = closer.Next;

				if (!closer.CanOpen)
					Remove(delimiters, current);

				current = next;

				continue;
			}

			var open       = delimiters[opener];
			var openItem   = items[open.Item];
			var closeItem  = items[closer.Item];
			var used       = openItem.Length >= 2 && closeItem.Length >= 2 ? 2 : 1;
			var wrapStart  = openItem.Start + openItem.Length - used;
			var wrapEnd    = closeItem.Start + used;
			var wrap       = new Item(used == 2 ? NodeKind.Strong : NodeKind.Emphasis, wrapStart, wrapEnd - wrapStart, null);
			var wrapIndex  = items.Count;

			openItem.Length  -= used;
			closeItem.Start  += used;
			closeItem.Length -= used;

			// What stood between the two runs becomes the wrap's children.
			if (openItem.Next != closer.Item)
			{
				wrap.First = openItem.Next;

				items[openItem.Next].Previous = -1;
				items[closeItem.Previous].Next = -1;
			}

			wrap.Previous      = open.Item;
			wrap.Next          = closer.Item;
			openItem.Next      = wrapIndex;
			closeItem.Previous = wrapIndex;

			items.Add(wrap);

			// The runs between the two are inside the wrap now, and can pair with nothing outside it.
			open.Next       = current;
			closer.Previous = opener;

			if (openItem.Length == 0)
			{
				head = Unlinked(items, open.Item, head);

				Remove(delimiters, opener);
			}

			if (closeItem.Length == 0)
			{
				head = Unlinked(items, closer.Item, head);

				var next = closer.Next;

				Remove(delimiters, current);

				current = next;
			}
		}

		return head;
	}

	/// <summary>The rule of three: a run that may both open and close pairs with no run whose lengths add up to a multiple of three, unless both are.</summary>
	static bool Odd(Delimiter opener, Delimiter closer)
	{
		return (opener.CanClose || closer.CanOpen) &&
			(opener.Original + closer.Original) % 3 == 0 &&
			!(opener.Original % 3 == 0 && closer.Original % 3 == 0);
	}

	static int Unlinked(List<Item> items, int index, int head)
	{
		var item = items[index];

		if (item.Previous >= 0)
			items[item.Previous].Next = item.Next;
		else
			head = item.Next;

		if (item.Next >= 0)
			items[item.Next].Previous = item.Previous;

		return head;
	}

	static void Remove(List<Delimiter> delimiters, int index)
	{
		var delimiter = delimiters[index];

		if (delimiter.Previous >= 0)
			delimiters[delimiter.Previous].Next = delimiter.Next;

		if (delimiter.Next >= 0)
			delimiters[delimiter.Next].Previous = delimiter.Previous;
	}

	/// <summary>The nodes of the paired list, walked with a stack of its own: emphasis may nest as deep as the text is long.</summary>
	static List<Node> Built(string text, List<Item> items, int head)
	{
		var result  = new List<Node>();
		var pending = new List<(int Item, List<Node> Into)> { (head, result) };

		while (pending.Count > 0)
		{
			var (index, into) = pending[^1];

			pending.RemoveAt(pending.Count - 1);

			if (index < 0)
				continue;

			var item = items[index];

			pending.Add((item.Next, into));

			switch (item.Kind)
			{
				case NodeKind.Emphasis:
				case NodeKind.Strong:
					var parent = item.Kind == NodeKind.Strong ? (ParentNode)new Strong(item.Start, item.Length) : new Emphasis(item.Start, item.Length);

					into.Add(parent);
					pending.Add((item.First, parent.Content));
					break;

				case NodeKind.Code:
					into.Add(new Code(item.Start, item.Length, item.Literal!));
					break;

				case NodeKind.SoftBreak:
					into.Add(new SoftBreak(item.Start, item.Length));
					break;

				case NodeKind.LineBreak:
					into.Add(new LineBreak(item.Start, item.Length));
					break;

				// An autolink's text is what stands between its angle brackets, as written.
				case NodeKind.Link:
					var link = new Link(item.Start, item.Length, item.Literal!);

					link.Content.Add(new Text(item.Start + 1, item.Length - 2, text.Substring(item.Start + 1, item.Length - 2)));
					into.Add(link);
					break;

				case NodeKind.HtmlInline:
					into.Add(new HtmlInline(item.Start, item.Length, text.Substring(item.Start, item.Length)));
					break;

				default:
					into.Add(new Text(item.Start, item.Length, item.Literal ?? text.Substring(item.Start, item.Length)));
					break;
			}
		}

		return result;
	}
}
