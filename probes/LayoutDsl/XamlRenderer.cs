using System.Globalization;
using System.Text;

namespace LayoutDsl;

/// <summary>
/// The same layout tree as a WPF/Avalonia <c>Grid</c>: tracks as column and row definitions, cells as
/// attached Grid properties, a draggable boundary as a <c>GridSplitter</c> in a track of its own.
/// Written for reading and for comparing with the HTML; not compiled or run here.
/// </summary>
public static class XamlRenderer
{
	public static string Render(LayoutDocument document)
	{
		var xaml = new StringBuilder();

		foreach (var root in document.Roots())
		{
			foreach (var variant in document.Variants(root))
			{
				xaml.Append(CultureInfo.InvariantCulture, $"<!-- {variant.Title}{(variant.Variant.Length == 0 ? "" : ": chosen by the host when the panel is " + variant.Variant + " (no media queries in XAML)")} -->\n");
				Write(document, variant, xaml, "", null, 0);
			}
		}

		return xaml.ToString();
	}

	static void Write(LayoutDocument document, GridLayout layout, StringBuilder xaml, string indent, string? place, int depth)
	{
		if (depth > 16)
			return;

		var splitColumns = layout.Splitters.Where(s => s.BetweenColumns).Select(s => s.Index).Distinct().Order().ToList();
		var splitRows    = layout.Splitters.Where(s => !s.BetweenColumns).Select(s => s.Index).Distinct().Order().ToList();

		// A gap between docked cells is a `*` track of its own.
		int Column(int c)
		{
			return c + splitColumns.Count(k => k <= c) + layout.ColumnGaps.Count(g => g <= c);
		}

		int Row(int r)
		{
			return r + splitRows.Count(k => k <= r) + layout.RowGaps.Count(g => g <= r);
		}

		var fillsWidth  = layout.Columns.Any(t => t.Kind == TrackKind.Fill) || layout.ColumnGaps.Count > 0;
		var fillsHeight = layout.Rows.Any(t => t.Kind == TrackKind.Fill) || layout.RowGaps.Count > 0;

		xaml.Append(CultureInfo.InvariantCulture, $"{indent}<Grid{place}{(fillsWidth ? "" : " HorizontalAlignment=\"Left\"")}{(fillsHeight ? "" : " VerticalAlignment=\"Top\"")}>\n");
		xaml.Append(CultureInfo.InvariantCulture, $"{indent}  <Grid.ColumnDefinitions>\n");

		for (var c = 0; c < layout.Columns.Length; c++)
		{
			if (layout.ColumnGaps.Contains(c))
				xaml.Append(CultureInfo.InvariantCulture, $"{indent}    <ColumnDefinition Width=\"*\" />  <!-- the gap between docked cells -->\n");

			if (splitColumns.Contains(c))
				xaml.Append(CultureInfo.InvariantCulture, $"{indent}    <ColumnDefinition Width=\"5\" />\n");

			xaml.Append(CultureInfo.InvariantCulture, $"{indent}    <ColumnDefinition{Size(layout.Columns[c], "Width")} />\n");
		}

		if (layout.ColumnGaps.Contains(layout.Columns.Length))
			xaml.Append(CultureInfo.InvariantCulture, $"{indent}    <ColumnDefinition Width=\"*\" />  <!-- the gap after the centred cells -->\n");

		xaml.Append(CultureInfo.InvariantCulture, $"{indent}  </Grid.ColumnDefinitions>\n{indent}  <Grid.RowDefinitions>\n");

		for (var r = 0; r < layout.Rows.Length; r++)
		{
			if (layout.RowGaps.Contains(r))
				xaml.Append(CultureInfo.InvariantCulture, $"{indent}    <RowDefinition Height=\"*\" />  <!-- the gap between docked cells -->\n");

			if (splitRows.Contains(r))
				xaml.Append(CultureInfo.InvariantCulture, $"{indent}    <RowDefinition Height=\"5\" />\n");

			xaml.Append(CultureInfo.InvariantCulture, $"{indent}    <RowDefinition{Size(layout.Rows[r], "Height")} />\n");
		}

		if (layout.RowGaps.Contains(layout.Rows.Length))
			xaml.Append(CultureInfo.InvariantCulture, $"{indent}    <RowDefinition Height=\"*\" />  <!-- the gap after the centred cells -->\n");

		xaml.Append(CultureInfo.InvariantCulture, $"{indent}  </Grid.RowDefinitions>\n");

		foreach (var cell in layout.Cells.Where(c => c.Id is not null))
		{
			var first   = Column(cell.Column);
			var top     = Row(cell.Row);
			var columns = Column(cell.Column + cell.ColumnSpan - 1) - first + 1;
			var rows    = Row(cell.Row + cell.RowSpan - 1) - top + 1;
			var at      = $" Grid.Row=\"{top}\" Grid.Column=\"{first}\"{(rows > 1 ? $" Grid.RowSpan=\"{rows}\"" : "")}{(columns > 1 ? $" Grid.ColumnSpan=\"{columns}\"" : "")}"
			            + Alignment(cell.Horizontal, "HorizontalAlignment", "Left", "Right") + Alignment(cell.Vertical, "VerticalAlignment", "Top", "Bottom");

			var nested = document.ResolveLayout(cell.Id!);

			if (nested is not null && document.Variants(nested).FirstOrDefault() is { } inner)
			{
				xaml.Append(CultureInfo.InvariantCulture, $"{indent}  <!-- {cell.Id}: layout {inner.Title} -->\n");
				Write(document, inner, xaml, indent + "  ", at, depth + 1);

				continue;
			}

			var type = document.Definitions.TryGetValue(cell.Id!, out var definition) ? definition.Target : "ContentControl";

			xaml.Append(CultureInfo.InvariantCulture, $"{indent}  <{type} x:Name=\"{cell.Id}\"{at} />\n");
		}

		foreach (var splitter in layout.Splitters)
		{
			var span = splitter.BetweenColumns
				? $"Grid.Column=\"{Column(splitter.Index) - 1}\" Grid.Row=\"{Row(splitter.From)}\" Grid.RowSpan=\"{Row(splitter.To) - Row(splitter.From) + 1}\" HorizontalAlignment=\"Stretch\""
				: $"Grid.Row=\"{Row(splitter.Index) - 1}\" Grid.Column=\"{Column(splitter.From)}\" Grid.ColumnSpan=\"{Column(splitter.To) - Column(splitter.From) + 1}\" VerticalAlignment=\"Stretch\"";

			xaml.Append(CultureInfo.InvariantCulture, $"{indent}  <GridSplitter {span} ResizeBehavior=\"PreviousAndNext\" />\n");
		}

		xaml.Append(CultureInfo.InvariantCulture, $"{indent}</Grid>\n");
	}

	static string Size(Track track, string what)
	{
		var size = track.Kind switch
		{
			TrackKind.Fixed => track.Amount.ToString(CultureInfo.InvariantCulture),
			TrackKind.Fill  => track.Amount == 1 ? "*" : track.Amount.ToString(CultureInfo.InvariantCulture) + "*",
			_               => "Auto",
		};

		return $" {what}=\"{size}\"" + (track.Min is null ? "" : $" Min{what}=\"{track.Min}\"") + (track.Max is null ? "" : $" Max{what}=\"{track.Max}\"");
	}

	static string Alignment(AxisSpec axis, string property, string start, string end)
	{
		return axis.SaysSize ? "" : axis.Align switch
		{
			Align.Start  => $" {property}=\"{start}\"",
			Align.End    => $" {property}=\"{end}\"",
			Align.Center => $" {property}=\"Center\"",
			_            => "",
		};
	}
}
