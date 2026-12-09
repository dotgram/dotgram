using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LayoutProbe;

/// <summary>A stretch of the text read: where it begins and how long it is.</summary>
public sealed record Seg(int Start, int Length);

/// <summary>A link reference definition read off the head of a paragraph.</summary>
public sealed record Def(int Start, Seg[] Label, Seg[] Dest, Seg[]? Title);

/// <summary>The lines of a paragraph that are not definitions, and the underline that makes them a heading (0 for none).</summary>
public sealed record TextPart(Seg[] Lines, int Underline);

/// <summary>A block of a Markdown document, as the block grammar builds it.</summary>
public sealed class Node
{
	public required string Name { get; init; }
	public required int    Start { get; init; }
	public required int    End { get; init; }

	public Seg[]  Lines { get; init; } = [];
	public Node[] Kids  { get; init; } = [];
	public Def[]  Defs  { get; init; } = [];

	/// <summary>A heading's level, a setext underline's (1 or 2).</summary>
	public int Level { get; init; }

	/// <summary>A fence's info string, an ATX heading's text.</summary>
	public Seg? Info { get; init; }

	/// <summary>A list item's marker: the bullet, or the number and its delimiter.</summary>
	public string? Bullet { get; init; }
	public string? Number { get; init; }
	public string? Delimiter { get; init; }
}

/// <summary>What the grammar's constructions call, and the flattening of a tree into the events it is compared by.</summary>
public static class Md
{
	static readonly Node[] None = [];

	public static Node Container(string name, int start, int length, Node[] kids)
	{
		return new Node { Name = name, Start = start, End = start + length, Kids = kids };
	}

	public static Node Bullet(int start, int length, string marker, Node[]? kids)
	{
		return new Node { Name = "Item", Start = start, End = start + length, Kids = kids ?? None, Bullet = marker.Trim(' ') };
	}

	public static Node Ordered(int start, int length, string marker, Node[]? kids)
	{
		var trimmed = marker.Trim(' ');

		return new Node
		{
			Name      = "Item",
			Start     = start,
			End       = start + length,
			Kids      = kids ?? None,
			Number    = trimmed.Substring(0, trimmed.Length - 1),
			Delimiter = trimmed.Substring(trimmed.Length - 1),
		};
	}

	public static Node List(int start, int length, Node[] items)
	{
		return new Node
		{
			Name      = "List",
			Start     = start,
			End       = start + length,
			Kids      = items,
			Bullet    = items[0].Bullet,
			Number    = items[0].Number,
			Delimiter = items[0].Delimiter,
		};
	}

	public static Node Lines(string name, int start, int length, Seg[] lines)
	{
		return new Node { Name = name, Start = start, End = start + length, Lines = lines };
	}

	public static Node Fence(int start, int length, Seg info, Seg[]? lines)
	{
		return new Node { Name = "Fence", Start = start, End = start + length, Lines = lines ?? [], Info = info };
	}

	public static Node Atx(int start, int length, int level, Seg? text)
	{
		return new Node { Name = "Heading", Start = start, End = start + length, Level = level, Info = text };
	}

	public static Node Break(int start, int length)
	{
		return new Node { Name = "Break", Start = start, End = start + length };
	}

	public static Node Leaf(int start, int length, Def[]? defs, TextPart? text)
	{
		return new Node
		{
			Name  = text is null ? "Defs" : text.Underline == 0 ? "Paragraph" : "Setext",
			Start = start,
			End   = start + length,
			Defs  = defs ?? [],
			Lines = text?.Lines ?? [],
			Level = text?.Underline ?? 0,
		};
	}

	// ---- events ---------------------------------------------------------------------------------

	/// <summary>
	/// The tree as flat events, in the form this probe and the line driver it is held to are both brought to
	/// before they are compared: open, line, close and def, with line numbers.
	/// </summary>
	public static List<object?[]> Events(Node[] roots, Layout layout, Shadow shadow)
	{
		var events = new List<object?[]>();

		foreach (var root in roots)
			Walk(root, layout, shadow, events);

		return events;
	}

	static void Walk(Node node, Layout layout, Shadow shadow, List<object?[]> events)
	{
		foreach (var def in node.Defs)
			events.Add(["def", Joined(def.Label, shadow), Joined(def.Dest, shadow), def.Title is null ? "" : Joined(def.Title, shadow), layout.LineOf(def.Start)]);

		if (node.Name == "Defs")
			return;

		object? attribute = node.Name switch
		{
			"Heading" => new object?[] { node.Level, node.Info is null ? "" : shadow.Said(node.Info.Start, node.Info.Length).Trim(' ', '\t') },
			"Setext"  => new object?[] { node.Level },
			"Fence"   => new object?[] { shadow.Said(node.Info!.Start, node.Info.Length) },
			"Item" or "List" => node.Bullet is not null ? new object?[] { "b", node.Bullet } : new object?[] { "o", node.Number, node.Delimiter },
			_ => null,
		};

		events.Add(["open", node.Name, layout.LineOf(node.Start), attribute]);

		var lines = node.Lines;
		var last  = layout.LineOf(node.End);

		if (node.Name == "Code")
		{
			// Blank lines at the end of an indented code block are not its text; the other side's are dropped the same way.
			var count = lines.Length;

			while (count > 0 && shadow.Said(lines[count - 1].Start, lines[count - 1].Length).Trim(' ', '\t').Length == 0)
				count--;

			lines = lines[..count];
			last  = count > 0 ? layout.LineOf(lines[count - 1].Start) : layout.LineOf(node.Start);
		}

		foreach (var line in lines)
			events.Add(["line", shadow.Said(line.Start, line.Length), layout.LineOf(line.Start)]);

		foreach (var kid in node.Kids)
			Walk(kid, layout, shadow, events);

		events.Add(["close", node.Name, node.Name is "Item" or "List" ? 0 : last]);
	}

	static string Joined(Seg[] pieces, Shadow shadow)
	{
		if (pieces.Length == 0)
			return "";

		if (pieces.Length == 1)
			return shadow.Said(pieces[0].Start, pieces[0].Length);

		var text = new StringBuilder();

		for (var index = 0; index < pieces.Length; index++)
		{
			if (index > 0)
				text.Append('\n');

			text.Append(shadow.Said(pieces[index].Start, pieces[index].Length));
		}

		return text.ToString();
	}

	static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

	public static string Serialized(object value)
	{
		return JsonSerializer.Serialize(value, Json);
	}

	public static string Number(double value)
	{
		return value.ToString("0.##", CultureInfo.InvariantCulture);
	}
}
