using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RegexEt;

// Variant B: a resolved pattern written as .Gram text, for the source generator to compile at
// build time. Only what .Gram can say is written; the rest is refused with the reason.
public sealed class GramWriter
{
	readonly List<string> _predicates = [];

	public List<string> Predicates => _predicates;

	public string Expression(Node node)
	{
		switch (node)
		{
			case EmptyNode:
				return "none";
			case SetNode set:
				return Set(set.Set);
			case ConcatNode concat:
				var parts = new List<string>();

				foreach (var item in concat.Items)
				{
					var text = Expression(item);

					parts.Add(item is AlternateNode ? text : text);
				}

				return string.Join(" & ", parts);
			case AlternateNode alternate:
				var branches = new List<string>();

				foreach (var item in alternate.Items)
					branches.Add(Expression(item));

				return "(" + string.Join(" | ", branches) + ")";
			case LoopNode loop:
				if (loop.Lazy)
					throw new NotSupportedException("lazy quantifier");

				var body       = Expression(loop.Body);
				var quantifier = (loop.Min, loop.Max) switch
				{
					(0, int.MaxValue) => "*",
					(1, int.MaxValue) => "+",
					(0, 1)            => "?",
					var (min, max) when min == max     => "{" + min + "}",
					var (min, max) when max == int.MaxValue => "{" + min + ",}",
					var (min, max)    => "{" + min + "," + max + "}",
				};

				return "(" + body + ")" + quantifier;
			case CaptureNode capture:
				if (capture.Uncapture >= 0)
					throw new NotSupportedException("balancing group");

				return "(" + Expression(capture.Body) + ")";
			case AtomicNode atomic:
				return "{ " + Expression(atomic.Body) + " }";
			case LookNode look:
				if (look.Behind)
					throw new NotSupportedException("look behind");

				return (look.Negative ? "?!(" : "?=(") + Expression(look.Body) + ")";
			case AnchorNode anchor:
				return anchor.Kind switch
				{
					AnchorKind.Beginning   => "@GramAnchors.Beginning",
					AnchorKind.Bol         => "@GramAnchors.Bol",
					AnchorKind.End         => "eof",
					AnchorKind.EndZ        => "@GramAnchors.EndZ",
					AnchorKind.Eol         => "@GramAnchors.Eol",
					AnchorKind.Boundary    => "@GramAnchors.Boundary",
					AnchorKind.NonBoundary => "@GramAnchors.NonBoundary",
					_                      => throw new NotSupportedException("\\G"),
				};
			case BackReferenceNode:
				throw new NotSupportedException("back reference");
			default:
				throw new NotSupportedException("condition");
		}
	}

	static string Char(char c)
	{
		if (c >= ' ' && c <= '~' && c != '\'' && c != '\\')
			return "'" + c + "'";

		return "'\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture) + "'";
	}

	static string Ranges(List<(char Low, char High)> ranges)
	{
		var parts = new List<string>();

		foreach (var (low, high) in ranges)
			parts.Add(low == high ? Char(low) : Char(low) + ".." + Char(high));

		return string.Join(" | ", parts);
	}

	string Set(CharSet set)
	{
		var ranges = set.Ranges();

		if (ranges.Count == 1 && ranges[0].Low == ranges[0].High)
			return Char(ranges[0].Low);

		if (set.GramText != null)
			return set.GramText;

		if (ranges.Count <= 12)
			return "[" + Ranges(ranges) + "]";

		var complement = new List<(char Low, char High)>();
		var next       = 0;

		foreach (var (low, high) in ranges)
		{
			if (low > next)
				complement.Add(((char)next, (char)(low - 1)));

			next = high + 1;
		}

		if (next <= 0xFFFF)
			complement.Add(((char)next, '￿'));

		if (complement.Count <= 12)
			return "[^ " + Ranges(complement) + "]";

		// A predicate over the set's bitmap, written beside the grammar.
		var name    = "S" + _predicates.Count;
		var builder = new StringBuilder();

		builder.Append("\tstatic readonly ulong[] " + name + "Bits = Decode(\"");
		builder.Append(Convert.ToBase64String(System.Runtime.InteropServices.MemoryMarshal.AsBytes<ulong>(set.Bits).ToArray()));
		builder.Append("\");\r\n\r\n");
		builder.Append("\tpublic static bool " + name + "(char c)\r\n\t{\r\n\t\treturn (" + name + "Bits[c >> 6] & (1UL << (c & 63))) != 0;\r\n\t}\r\n");
		_predicates.Add(builder.ToString());

		return "[@GramSets." + name + "]";
	}
}
