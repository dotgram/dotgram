using System.Globalization;

namespace LayoutDsl;

/// <summary>From text to the layout tree: parse, cut each picture into cells, read the cells, size the tracks, resolve names.</summary>
public static class Compiler
{
	/// <summary>A whole document: layouts closed by `;` and definitions.</summary>
	public static LayoutDocument CompileDocument(string text)
	{
		var document = new LayoutDocument { Text = text };

		if (!CheckTabs(text, document))
			return document;

		var match = LayoutGrammar.TryParseDocument(text);

		if (!match.IsSuccess)
		{
			document.Diagnostics.Add(new(Severity.Error, "LX0000", match.Error ?? "Syntax error.", (int)match.Position, 1));

			return document;
		}

		foreach (var item in match.Value.Items)
		{
			if (item is DefinitionSyntax definition)
			{
				var value = definition.Value;
				var id    = definition.Name.Text;

				if (!document.Definitions.TryAdd(id, new(id, definition.Name.Offset, value.IsLayout, value.Name.Text, value.Name.Offset, value.Args)))
					document.Diagnostics.Add(new(Severity.Error, "LX0044", $"`{id}` is defined twice.", definition.Name.Offset, id.Length));
			}
		}

		foreach (var item in match.Value.Items)
		{
			if (item is LayoutSyntax layout)
				AddLayout(document, layout.Name, layout.Variant, layout.Offset, layout.Lines);
		}

		Resolve(document, bare: false);

		return document;
	}

	/// <summary>A bare picture, as a C# string literal or a CL property holds it: one unnamed layout.</summary>
	public static LayoutDocument CompilePicture(string text)
	{
		var document = new LayoutDocument { Text = text };

		if (!CheckTabs(text, document))
			return document;

		var match = LayoutGrammar.TryParsePicture(text);

		if (!match.IsSuccess)
		{
			document.Diagnostics.Add(new(Severity.Error, "LX0000", match.Error ?? "Syntax error.", (int)match.Position, 1));

			return document;
		}

		AddLayout(document, "", "", 0, match.Value);
		Resolve(document, bare: true);

		return document;
	}

	/// <summary>A document if the text declares a layout, a bare picture if not.</summary>
	public static LayoutDocument Compile(string text)
	{
		var firstWord = text.TrimStart().Split([' ', ':', '\n', '\r'], 2)[0];

		return firstWord == "Layout" || text.Contains("\nLayout", StringComparison.Ordinal) ? CompileDocument(text) : CompilePicture(text);
	}

	static bool CheckTabs(string text, LayoutDocument document)
	{
		var tab = text.IndexOf('\t', StringComparison.Ordinal);

		if (tab < 0)
			return true;

		document.Diagnostics.Add(new(Severity.Error, "LX0002",
			"A tab: a picture lines up by characters, and a tab is as wide as the editor says. Use spaces (the formatter expands tabs).", tab, 1));

		return false;
	}

	static void AddLayout(LayoutDocument document, string name, string variant, int offset, LineSyntax[] lines)
	{
		var layout = new GridLayout { Name = name, Variant = variant, Offset = offset };

		// The picture's text for the formatter: from its first line with something on it to the end of
		// its last; blank lines around it are left where they are.
		if (lines.FirstOrDefault(l => l.Tokens.Length > 0) is { } firstLine)
		{
			var end = document.Text.IndexOf('\n', lines.Last(l => l.Tokens.Length > 0).Start);

			layout.PictureStart = firstLine.Start;
			layout.PictureEnd   = end < 0 ? document.Text.Length : end;
		}

		if (document.Layouts.Any(l => l.Name == name && l.Variant == variant))
			document.Diagnostics.Add(new(Severity.Error, "LX0045", $"The layout {layout.Title} is declared twice.", offset, 6));

		var geometry = Geometry.Build(document.Text, lines, layout, document.Diagnostics);

		document.Layouts.Add(layout);

		if (geometry is null)
			return;

		foreach (var region in geometry.Regions)
			layout.Cells.Add(ReadCell(region, geometry, document.Diagnostics));

		layout.Splitters.AddRange(geometry.Splitters);

		layout.Columns = SizeTracks(layout, geometry.ColumnStarts.Count, horizontal: true, document.Diagnostics);
		layout.Rows    = SizeTracks(layout, geometry.RowStarts.Count, horizontal: false, document.Diagnostics);

		var duplicates = layout.Cells.Where(c => c.Id is not null).GroupBy(c => c.Id).Where(g => g.Count() > 1);

		foreach (var duplicate in duplicates)
		{
			var second = duplicate.Skip(1).First();

			document.Diagnostics.Add(new(Severity.Error, "LX0043",
				$"`{duplicate.Key}` stands in two cells of one layout; a name is one element in one place (a cell that spans is drawn without the boundary between).",
				second.Offset, duplicate.Key!.Length));
		}
	}

	static Cell ReadCell(Region region, Geometry.Result geometry, List<Diagnostic> diagnostics)
	{
		var cell = new Cell
		{
			Column     = geometry.ColumnStarts.IndexOf(region.X0),
			Row        = geometry.RowStarts.IndexOf(region.Y0),
			ColumnSpan = geometry.ColumnStarts.Count(x => x >= region.X0 && x <= region.X1),
			RowSpan    = geometry.RowStarts.Count(y => y >= region.Y0 && y <= region.Y1),
			Offset     = region.Lines.Count > 0 ? region.Lines.First().Value[0].Offset : -1,
		};

		var names = region.Lines.SelectMany(l => l.Value).Where(t => t.Kind is PicKind.Name or PicKind.Dot).ToList();

		foreach (var extra in names.Skip(1))
		{
			diagnostics.Add(new(Severity.Error, "LX0020",
				$"A second name in one cell: `{names[0].Text}` is already here. Draw a boundary between them.", extra.Offset, extra.Text.Length));
		}

		var headLine = names.Count > 0
			? region.Lines.First(l => l.Value.Contains(names[0])).Key
			: region.Lines.Count > 0 ? region.Lines.First().Key : -1;

		if (names.Count > 0 && names[0].Kind == PicKind.Name)
		{
			cell.Id     = names[0].Text;
			cell.Offset = names[0].Offset;
		}

		var verticalLines = 0;

		foreach (var (y, tokens) in region.Lines)
		{
			cell.Lines.Add(string.Join(" ", tokens.Select(t => t.Text)));

			var axis = y == headLine ? cell.Horizontal : cell.Vertical;

			if (y != headLine && tokens.Any(t => t.Kind is PicKind.Mark or PicKind.Size) && ++verticalLines == 2)
			{
				diagnostics.Add(new(Severity.Error, "LX0023",
					"A second line of markers in one cell: the name's line says the width, one line below or above it the height.", tokens[0].Offset, tokens[0].Text.Length));
			}

			ReadAxis(axis, tokens, diagnostics);
		}

		return cell;
	}

	static void ReadAxis(AxisSpec axis, List<PicToken> tokens, List<Diagnostic> diagnostics)
	{
		var fill   = false;
		double? weight = null;
		int? fixedSize = null;

		foreach (var token in tokens)
		{
			if (axis.Offset < 0 && token.Kind is PicKind.Mark or PicKind.Size)
				axis.Offset = token.Offset;

			if (token.Kind == PicKind.Mark)
			{
				axis.Align = token.Text switch { "<" => Align.Start, ">" => Align.End, _ => Align.Stretch };
				fill       = token.Text == "<>";
			}
			else if (token.Kind == PicKind.Size)
			{
				var text = token.Text;

				if (text.Contains("..", StringComparison.Ordinal))
				{
					var parts = text.Split("..");

					if (parts[0].Length == 0 && parts[1].Length == 0)
					{
						diagnostics.Add(new(Severity.Error, "LX0024", "`..` bounds nothing: write `120..`, `..300` or `120..300`.", token.Offset, 2));

						continue;
					}

					if (axis.Min is not null || axis.Max is not null)
						diagnostics.Add(new(Severity.Error, "LX0025", "A second pair of bounds for one track.", token.Offset, text.Length));

					axis.Min = parts[0].Length > 0 ? int.Parse(parts[0], CultureInfo.InvariantCulture) : null;
					axis.Max = parts[1].Length > 0 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : null;

					if (axis.Min > axis.Max)
						diagnostics.Add(new(Severity.Error, "LX0026", $"The least size {axis.Min} is more than the most {axis.Max}.", token.Offset, text.Length));
				}
				else if (text.EndsWith('*'))
				{
					if (weight is not null || fixedSize is not null)
						diagnostics.Add(new(Severity.Error, "LX0025", "A second size for one track.", token.Offset, text.Length));

					weight = text.Length == 1 ? 1 : double.Parse(text[..^1], CultureInfo.InvariantCulture);
				}
				else
				{
					if (weight is not null || fixedSize is not null)
						diagnostics.Add(new(Severity.Error, "LX0025", "A second size for one track.", token.Offset, text.Length));

					fixedSize = int.Parse(text, CultureInfo.InvariantCulture);
				}
			}
		}

		if (weight is not null && !fill)
		{
			diagnostics.Add(new(Severity.Error, "LX0021",
				"A share (`2*`) is a share of what is left, and only a filling cell takes one: write `<> 2*`.", axis.Offset, 1));
		}

		if (fixedSize is not null && fill)
		{
			diagnostics.Add(new(Severity.Error, "LX0022",
				"`<>` fills what is left and a fixed size does not: keep one of them (bounds are `<> 120..300`).", axis.Offset, 1));
		}

		if (fill)
		{
			axis.Kind   = TrackKind.Fill;
			axis.Amount = weight ?? 1;
		}
		else if (fixedSize is not null)
		{
			axis.Kind   = TrackKind.Fixed;
			axis.Amount = fixedSize.Value;
		}
	}

	/// <summary>
	/// A track takes its size from the cells that lie in it alone: a share if one of them fills, a
	/// fixed size if one says it, as large as its content if one is docked (`<`, `>`). A cell that
	/// spans says how it sits across its tracks; if it fills and none of them fills yet, the tracks
	/// among them that no single cell sized fill (narrower spans first). The rest are as large as
	/// their content.
	/// </summary>
	static Track[] SizeTracks(GridLayout layout, int count, bool horizontal, List<Diagnostic> diagnostics)
	{
		var word    = horizontal ? "column" : "row";
		var kinds   = new TrackKind?[count];
		var amounts = new double[count];
		var mins    = new int?[count];
		var maxes   = new int?[count];
		var by      = new Cell?[count];

		(int Index, int Span, AxisSpec Axis) Of(Cell cell)
		{
			return horizontal ? (cell.Column, cell.ColumnSpan, cell.Horizontal) : (cell.Row, cell.RowSpan, cell.Vertical);
		}

		foreach (var cell in layout.Cells)
		{
			var (i, span, axis) = Of(cell);

			if (span > 1)
				continue;

			var kind = axis.Kind ?? (axis.Align is Align.Start or Align.End ? TrackKind.Auto : null);

			mins[i]  = Max(mins[i], axis.Min);
			maxes[i] = MinOf(maxes[i], axis.Max);

			if (kind is null || kind == TrackKind.Auto && kinds[i] is not null)
				continue;

			if (kinds[i] is null or TrackKind.Auto)
			{
				kinds[i]   = kind;
				amounts[i] = axis.Amount;
				by[i]      = cell;
			}
			else if (kinds[i] != kind || amounts[i] != axis.Amount)
			{
				var said = Describe(new Track(kinds[i]!.Value, amounts[i], null, null));

				diagnostics.Add(new(Severity.Error, "LX0030",
					$"This {word} is sized twice: `{by[i]!.Id ?? "."}` already says {said}.", axis.Offset, 1));
			}
		}

		foreach (var cell in layout.Cells.Where(c => Of(c).Span > 1).OrderBy(c => Of(c).Span))
		{
			var (i, span, axis) = Of(cell);

			if (!axis.SaysSize)
				continue;

			if (axis.Kind != TrackKind.Fill || axis.Amount != 1 || axis.Min is not null || axis.Max is not null)
			{
				diagnostics.Add(new(Severity.Error, "LX0031",
					$"This cell spans {span} {word}s; a size belongs to a {word}, so write it in a cell that lies in one.", axis.Offset, 1));

				continue;
			}

			if (Enumerable.Range(i, span).Any(t => kinds[t] == TrackKind.Fill))
				continue;

			var free = Enumerable.Range(i, span).Where(t => kinds[t] is null).ToList();

			if (free.Count == 0)
			{
				diagnostics.Add(new(Severity.Warning, "LX0032",
					$"This cell fills, but every {word} it spans is docked or sized: it is as large as they are. A `<>` cell between them would take what is left.",
					axis.Offset, 2));
			}

			foreach (var t in free)
			{
				kinds[t]   = TrackKind.Fill;
				amounts[t] = 1;
			}
		}

		return [.. Enumerable.Range(0, count).Select(i => new Track(kinds[i] ?? TrackKind.Auto, amounts[i], mins[i], maxes[i]))];
	}

	static int? Max(int? a, int? b)
	{
		return a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);
	}

	static int? MinOf(int? a, int? b)
	{
		return a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);
	}

	public static string Describe(Track track)
	{
		var size = track.Kind switch
		{
			TrackKind.Fixed => track.Amount.ToString(CultureInfo.InvariantCulture),
			TrackKind.Fill  => "<> " + track.Amount.ToString(CultureInfo.InvariantCulture) + "*",
			_               => "auto",
		};

		if (track.Min is not null || track.Max is not null)
			size += " " + track.Min + ".." + track.Max;

		return size;
	}

	static void Resolve(LayoutDocument document, bool bare)
	{
		var used = new HashSet<string>(StringComparer.Ordinal);

		foreach (var group in document.Layouts.GroupBy(l => l.Name))
		{
			if (!group.Any(l => l.Variant.Length == 0))
			{
				var first = group.First();

				document.Diagnostics.Add(new(Severity.Error, "LX0046",
					$"`Layout {first.Name} when {first.Variant}` widens a layout that has no base: write `Layout {first.Name} :` first (the phone's picture).",
					first.Offset, 6));
			}
		}

		if (document.Layouts.Count(l => l.Name.Length == 0 && l.Variant.Length == 0) > 1)
			document.Diagnostics.Add(new(Severity.Error, "LX0047", "Two unnamed layouts: a file has one main layout.", document.Layouts[1].Offset, 6));

		foreach (var layout in document.Layouts)
		{
			foreach (var cell in layout.Cells.Where(c => c.Id is not null))
			{
				var id = cell.Id!;

				used.Add(id);

				if (document.Definitions.TryGetValue(id, out var definition))
				{
					if (definition.IsLayout && !document.Layouts.Any(l => l.Name == definition.Target))
					{
						document.Diagnostics.Add(new(Severity.Error, "LX0048",
							$"There is no layout `{definition.Target}`.", definition.TargetOffset, definition.Target.Length));
					}
				}
				else if (!bare && !document.Layouts.Any(l => l.Name == id))
				{
					document.Diagnostics.Add(new(Severity.Warning, "LX0040",
						$"`{id}` is neither defined nor a layout; drawn as a placeholder.", cell.Offset, id.Length));
				}
			}
		}

		foreach (var definition in document.Definitions.Values.Where(d => !used.Contains(d.Id)))
		{
			document.Diagnostics.Add(new(Severity.Warning, "LX0041",
				$"`{definition.Id}` is defined and stands in no picture.", definition.Offset, definition.Id.Length));
		}

		foreach (var layout in document.Layouts.Select(l => l.Name).Distinct())
		{
			var path = new List<string>();

			if (FindCycle(document, layout, path))
			{
				var at = document.Layouts.First(l => l.Name == layout).Offset;

				document.Diagnostics.Add(new(Severity.Error, "LX0042", "A layout contains itself: " + string.Join(" > ", path) + ".", at, 6));

				break;
			}
		}
	}

	static bool FindCycle(LayoutDocument document, string name, List<string> path)
	{
		if (path.Contains(name))
		{
			path.Add(name);

			return true;
		}

		path.Add(name);

		foreach (var layout in document.Layouts.Where(l => l.Name == name))
		{
			foreach (var cell in layout.Cells.Where(c => c.Id is not null))
			{
				if (document.ResolveLayout(cell.Id!) is { } nested && FindCycle(document, nested, path))
					return true;
			}
		}

		path.RemoveAt(path.Count - 1);

		return false;
	}
}
