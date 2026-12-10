using System.Text;

namespace LayoutDsl;

/// <summary>
/// Re-aligns pictures. A picture that parses is drawn again from its grid: every column as wide as
/// its widest cell, every row as high as its tallest, boundaries and junctions where the cells
/// differ. A picture refused only because boundaries are a column or two off is first snapped: each
/// group of nearly aligned boundaries moves to where most of it already stands.
/// </summary>
public static class Formatter
{
	public static (string Text, List<Diagnostic> Diagnostics) Format(string text)
	{
		text = ExpandTabs(text);

		var document = Compiler.Compile(text);

		if (document.HasErrors)
		{
			var snapped = Snap(text, document);

			if (snapped is null)
				return (text, document.Diagnostics);

			var again = Compiler.Compile(snapped);

			if (again.HasErrors)
				return (text, document.Diagnostics);

			text     = snapped;
			document = again;
		}

		var result = new StringBuilder();
		var at     = 0;

		foreach (var layout in document.Layouts.OrderBy(l => l.PictureStart))
		{
			if (layout.HasComments || layout.Columns.Length == 0)
				continue;

			result.Append(text, at, layout.PictureStart - at);
			result.Append(Draw(layout));
			at = layout.PictureEnd;
		}

		result.Append(text, at, text.Length - at);

		return (result.ToString(), document.Diagnostics);
	}

	static string ExpandTabs(string text)
	{
		var result = new StringBuilder();
		var column = 0;

		foreach (var c in text)
		{
			if (c == '\t')
			{
				var width = 4 - column % 4;

				result.Append(' ', width);
				column += width;
			}
			else
			{
				result.Append(c);
				column = c == '\n' ? 0 : column + 1;
			}
		}

		return result.ToString();
	}

	/// <summary>Moves each boundary character to the column most of its neighbours within two columns stand in.</summary>
	static string? Snap(string text, LayoutDocument document)
	{
		var result = new StringBuilder();
		var at     = 0;

		foreach (var layout in document.Layouts.OrderBy(l => l.PictureStart))
		{
			if (layout.PictureEnd <= layout.PictureStart)
				continue;

			var lines = text[layout.PictureStart..layout.PictureEnd].Split('\n');
			var width = lines.Max(l => l.Length) + 2;
			var grid  = lines.Select(l => l.PadRight(width).ToCharArray()).ToArray();

			var counts = new SortedDictionary<int, int>();

			foreach (var row in grid)
			{
				for (var x = 0; x < width; x++)
				{
					if (row[x] is '|' or ':' or '+')
						counts[x] = counts.GetValueOrDefault(x) + 1;
				}
			}

			var target = new Dictionary<int, int>();
			var keys   = counts.Keys.ToList();

			for (var i = 0; i < keys.Count;)
			{
				var j = i;

				while (j + 1 < keys.Count && keys[j + 1] - keys[j] <= 1)
					j++;

				var group = keys.GetRange(i, j - i + 1);
				var best  = group.OrderByDescending(x => counts[x]).ThenBy(x => x).First();

				foreach (var x in group)
					target[x] = best;

				i = j + 1;
			}

			foreach (var row in grid)
			{
				var moves = Enumerable.Range(0, width).Where(x => row[x] is '|' or ':' or '+' && target[x] != x).ToList();

				foreach (var x in moves)
				{
					var c    = row[x];
					var rule = x > 0 && row[x - 1] is '-' or '=' || x + 1 < width && row[x + 1] is '-' or '=';
					var to   = target[x];

					if (row[to] != ' ' && row[to] is not '-' and not '=')
						return null;

					row[x]  = rule ? (row[x - 1] is '-' or '=' ? row[x - 1] : row[x + 1]) : ' ';
					row[to] = c;
				}
			}

			var columns = target.Values.Distinct().ToList();

			foreach (var row in grid)
				SnapRuleEnds(row, columns);

			result.Append(text, at, layout.PictureStart - at);
			result.Append(string.Join("\n", grid.Select(r => new string(r).TrimEnd())));
			at = layout.PictureEnd;
		}

		result.Append(text, at, text.Length - at);

		return result.ToString();
	}

	/// <summary>A rule that begins or ends a column or two from a boundary is made to meet it with a `+`.</summary>
	static void SnapRuleEnds(char[] row, List<int> columns)
	{
		var x0 = Array.FindIndex(row, c => c is '-' or '=');

		if (x0 < 0)
			return;

		var x1   = Array.FindLastIndex(row, c => c is '-' or '=' or '+' or '|' or ':');
		var fill = row[x0];

		foreach (var (end, step) in new[] { (x0, -1), (x1, 1) })
		{
			if (row[end] is '+' or '|' or ':')
				continue;

			var near = columns.Where(c => c != end && Math.Abs(c - end) <= 2).OrderBy(c => Math.Abs(c - end)).Cast<int?>().FirstOrDefault();

			if (near is null || Enumerable.Range(Math.Min(near.Value, end), Math.Abs(near.Value - end) + 1).Any(x => row[x] is not (' ' or '-' or '=')))
				continue;

			for (var x = Math.Min(near.Value, end); x <= Math.Max(near.Value, end); x++)
				row[x] = (near.Value - end) * step > 0 ? fill : ' ';

			row[near.Value] = '+';
		}
	}

	/// <summary>The canonical drawing of one grid.</summary>
	public static string Draw(GridLayout layout)
	{
		var columns = layout.Columns.Length;
		var rows    = layout.Rows.Length;
		var owner   = new int[rows, columns];
		var widths  = new int[columns];
		var heights = new int[rows];

		for (var i = 0; i < layout.Cells.Count; i++)
		{
			var cell = layout.Cells[i];

			for (var r = cell.Row; r < cell.Row + cell.RowSpan; r++)
			{
				for (var c = cell.Column; c < cell.Column + cell.ColumnSpan; c++)
					owner[r, c] = i;
			}
		}

		int Need(Cell cell)
		{
			return (cell.Column == 0 ? 0 : 1) + cell.Lines.DefaultIfEmpty("").Max(l => l.Length) + 1;
		}

		for (var c = 0; c < columns; c++)
			widths[c] = Math.Max(2, layout.Cells.Where(x => x.Column == c && x.ColumnSpan == 1).Select(Need).DefaultIfEmpty(2).Max());

		for (var r = 0; r < rows; r++)
			heights[r] = Math.Max(1, layout.Cells.Where(x => x.Row == r && x.RowSpan == 1).Select(x => x.Lines.Count).DefaultIfEmpty(1).Max());

		foreach (var cell in layout.Cells.Where(x => x.ColumnSpan > 1))
		{
			var have = Enumerable.Range(cell.Column, cell.ColumnSpan).Sum(c => widths[c]) + cell.ColumnSpan - 1;
			var last = cell.Column + cell.ColumnSpan - 1;

			widths[last] += Math.Max(0, Need(cell) - have);
		}

		foreach (var cell in layout.Cells.Where(x => x.RowSpan > 1))
		{
			var have = Enumerable.Range(cell.Row, cell.RowSpan).Sum(r => heights[r]) + cell.RowSpan - 1;
			var last = cell.Row + cell.RowSpan - 1;

			heights[last] += Math.Max(0, cell.Lines.Count - have);
		}

		var xs = new int[columns + 1];
		var ys = new int[rows + 1];

		for (var c = 0; c < columns; c++)
			xs[c + 1] = xs[c] + widths[c] + 1;

		for (var r = 0; r < rows; r++)
			ys[r + 1] = ys[r] + heights[r] + 1;

		var grid = Enumerable.Range(0, ys[rows] - 1).Select(_ => new string(' ', xs[columns] - 1).ToCharArray()).ToArray();

		bool Drag(bool betweenColumns, int index, int across)
		{
			return layout.Splitters.Any(s => s.BetweenColumns == betweenColumns && s.Index == index && across >= s.From && across <= s.To);
		}

		for (var c = 1; c < columns; c++)
		{
			for (var r = 0; r < rows; r++)
			{
				if (owner[r, c - 1] == owner[r, c])
					continue;

				for (var y = ys[r]; y < ys[r] + heights[r]; y++)
					grid[y][xs[c] - 1] = Drag(true, c, r) ? ':' : '|';
			}
		}

		for (var r = 1; r < rows; r++)
		{
			for (var c = 0; c < columns; c++)
			{
				if (owner[r - 1, c] == owner[r, c])
					continue;

				for (var x = xs[c]; x < xs[c] + widths[c]; x++)
					grid[ys[r] - 1][x] = Drag(false, r, c) ? '=' : '-';
			}

			for (var c = 1; c < columns; c++)
			{
				var up    = owner[r - 1, c - 1] != owner[r - 1, c];
				var down  = owner[r, c - 1] != owner[r, c];
				var left  = owner[r - 1, c - 1] != owner[r, c - 1];
				var right = owner[r - 1, c] != owner[r, c];
				var x     = xs[c] - 1;
				var y     = ys[r] - 1;

				grid[y][x] = (up, down, left, right) switch
				{
					(false, false, false, false) => ' ',
					(true, true, false, _) or (true, true, _, false) => grid[y - 1][x],
					(false, false, _, _) => Drag(false, r, c) ? '=' : '-',
					_ => '+',
				};
			}
		}

		foreach (var cell in layout.Cells)
		{
			var x = xs[cell.Column] + (cell.Column == 0 ? 0 : 1);

			for (var i = 0; i < cell.Lines.Count; i++)
				cell.Lines[i].CopyTo(0, grid[ys[cell.Row] + i], x, cell.Lines[i].Length);
		}

		return string.Join("\n", grid.Select(r => new string(r).TrimEnd()));
	}
}
