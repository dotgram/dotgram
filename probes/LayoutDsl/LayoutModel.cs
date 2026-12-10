namespace LayoutDsl;

// The intermediate representation: a layout is a grid (tracks on two axes and cells that cover
// rectangles of them) and a layout tree is layouts nested by reference. Every renderer reads only
// this; nothing here knows about characters or columns of text.

/// <summary>How an element sits in its cell along one axis.</summary>
public enum Align
{
	/// <summary>Nothing written: the element fills its cell.</summary>
	Stretch,

	/// <summary><c>&lt;</c> on the name's line (left), or <c>/\</c> on a line of its own (top).</summary>
	Start,

	/// <summary><c>&gt;</c> (right), or <c>\/</c> on a line of its own (bottom).</summary>
	End,

	/// <summary><c>&gt;&lt;</c>: in the middle, across or down.</summary>
	Center,
}

public enum TrackKind
{
	/// <summary>As large as what is in it.</summary>
	Auto,

	/// <summary>A size in device-independent pixels.</summary>
	Fixed,

	/// <summary>A share of the space left over (<c>&lt;&gt;</c>, weight 1 unless written).</summary>
	Fill,
}

/// <summary>A column or a row.</summary>
public sealed record Track(TrackKind Kind, double Amount, int? Min, int? Max);

/// <summary>What a cell says about one axis.</summary>
public sealed class AxisSpec
{
	public Align Align { get; set; }

	/// <summary>Null where the cell says nothing about the size of its track.</summary>
	public TrackKind? Kind { get; set; }

	public double Amount { get; set; }

	public int? Min { get; set; }

	public int? Max { get; set; }

	/// <summary>Where the marker or size was written, for messages.</summary>
	public int Offset { get; set; } = -1;

	public bool SaysSize
	{
		get { return Kind is not null || Min is not null || Max is not null; }
	}
}

public sealed class Cell
{
	/// <summary>The name in the cell; null for an empty cell (a spacer, or blank).</summary>
	public string? Id { get; set; }

	/// <summary>Where the name was written, or where the cell begins.</summary>
	public int Offset { get; set; }

	public int Row { get; set; }

	public int Column { get; set; }

	public int RowSpan { get; set; } = 1;

	public int ColumnSpan { get; set; } = 1;

	public AxisSpec Horizontal { get; } = new();

	public AxisSpec Vertical { get; } = new();

	/// <summary>The cell's text, re-joined, as the formatter writes it back.</summary>
	public List<string> Lines { get; } = [];
}

/// <summary>A boundary the user may drag: between track <see cref="Index"/> - 1 and <see cref="Index"/>.</summary>
public sealed record Splitter(bool BetweenColumns, int Index, int From, int To);

public sealed class GridLayout
{
	public required string Name { get; init; }

	/// <summary>"" for the base (the phone), "regular" or "wide" for a wider panel.</summary>
	public required string Variant { get; init; }

	public required int Offset { get; init; }

	public Track[] Columns { get; set; } = [];

	public Track[] Rows { get; set; } = [];

	public List<Cell> Cells { get; } = [];

	public List<Splitter> Splitters { get; } = [];

	/// <summary>The picture lines as written, for the renderer to show beside the result.</summary>
	public List<string> Source { get; } = [];

	public bool HasComments { get; set; }

	/// <summary>
	/// Where nothing fills across: the remainder goes in before each of these columns, in equal parts
	/// (the gaps between docked cells). An index equal to the number of columns is a gap after the last.
	/// </summary>
	public List<int> ColumnGaps { get; } = [];

	/// <summary>
	/// Whether a cell covers a gap. A gap between two columns is covered by a cell over both. A gap at
	/// an edge is covered by a cell that reaches that edge and covers the gap on the other side of the
	/// centred cells too, as a banner over the whole width does; the centred cell itself does not.
	/// </summary>
	public bool Covers(Cell cell, int gap)
	{
		var first = cell.Column;
		var last  = cell.Column + cell.ColumnSpan - 1;

		if (gap > 0 && gap < Columns.Length)
			return first < gap && gap <= last;

		var other = ColumnGaps.FirstOrDefault(g => g != gap, -1);

		if (gap == 0)
			return first == 0 && other >= 0 && (other == Columns.Length ? last == Columns.Length - 1 : last >= other);

		return last == Columns.Length - 1 && other >= 0 && (other == 0 ? first == 0 : first < other);
	}

	/// <summary>A band of another layout's picture, named after it; not written by the author.</summary>
	public bool IsBand { get; init; }

	/// <summary>The bands this layout's picture is cut into by full-width rules; empty when it is one grid.</summary>
	public List<GridLayout> Bands { get; } = [];

	/// <summary>The picture's text: from the start of its first line to the end of its last, the line break left out.</summary>
	public int PictureStart { get; set; }

	public int PictureEnd { get; set; }

	public string Title
	{
		get { return (Name.Length == 0 ? "(main)" : Name) + (Variant.Length == 0 ? "" : " when " + Variant); }
	}
}

public sealed record Definition(string Id, int Offset, bool IsLayout, string Target, int TargetOffset, ArgSyntax[] Args)
{
	public string Describe()
	{
		if (IsLayout)
			return "Layout " + Target;

		return Args.Length == 0 ? Target : Target + "(" + string.Join(", ", Args.Select(a => a.Name + ": " + a.Value)) + ")";
	}
}

public sealed class LayoutDocument
{
	public required string Text { get; init; }

	public List<GridLayout> Layouts { get; } = [];

	public Dictionary<string, Definition> Definitions { get; } = new(StringComparer.Ordinal);

	public List<Diagnostic> Diagnostics { get; } = [];

	public bool HasErrors
	{
		get { return Diagnostics.Any(d => d.Severity == Severity.Error); }
	}

	/// <summary>The layouts of one name, the base first.</summary>
	public IEnumerable<GridLayout> Variants(string name)
	{
		return Layouts.Where(l => l.Name == name).OrderBy(l => VariantOrder(l.Variant));
	}

	public static int VariantOrder(string variant)
	{
		return variant switch { "" => 0, "regular" => 1, _ => 2 };
	}

	/// <summary>Layouts no other layout places in a cell: what a renderer starts from.</summary>
	public IEnumerable<string> Roots()
	{
		var placed = new HashSet<string>(StringComparer.Ordinal);

		foreach (var layout in Layouts)
		{
			foreach (var cell in layout.Cells)
			{
				if (cell.Id is not null && ResolveLayout(cell.Id) is { } nested)
					placed.Add(nested);
			}
		}

		return Layouts.Select(l => l.Name).Distinct().Where(n => !placed.Contains(n));
	}

	/// <summary>The layout a cell name stands for, or null when it stands for an element.</summary>
	public string? ResolveLayout(string id)
	{
		if (Definitions.TryGetValue(id, out var definition))
			return definition.IsLayout ? definition.Target : null;

		return Layouts.Any(l => l.Name == id) ? id : null;
	}
}

public enum Severity
{
	Error,
	Warning,
}

public sealed record Diagnostic(Severity Severity, string Code, string Message, int Offset, int Length)
{
	public string Format(string file, string text)
	{
		var (line, column) = Position(text, Offset);

		return $"{file}({line},{column}): {(Severity == Severity.Error ? "error" : "warning")} {Code}: {Message}";
	}

	public static (int Line, int Column) Position(string text, int offset)
	{
		var line   = 1;
		var column = 1;

		for (var i = 0; i < offset && i < text.Length; i++)
		{
			if (text[i] == '\n')
			{
				line++;
				column = 1;
			}
			else
			{
				column++;
			}
		}

		return (line, column);
	}
}
