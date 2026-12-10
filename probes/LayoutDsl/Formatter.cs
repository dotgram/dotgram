using System.Text;

namespace LayoutDsl;

/// <summary>
/// Re-aligns pictures. A picture that parses is drawn again from its grid: every column as wide as
/// its widest cell, every row as high as its tallest, boundaries and junctions where the cells
/// differ. A picture refused because a line was edited out of step is first re-aligned by the order
/// of its boundaries (the n-th boundary of a line goes over the n-th of the line next to it, however
/// far it moved); one refused because boundaries are a column or two off is snapped: each group of
/// nearly aligned boundaries moves to where most of it already stands.
/// </summary>
public static class Formatter
{
	public static (string Text, List<Diagnostic> Diagnostics) Format(string text)
	{
		text = ExpandTabs(text.Replace("\r\n", "\n", StringComparison.Ordinal));

		var document = Compiler.Compile(text);

		if (document.HasErrors)
		{
			var repaired = Repair(text, document);

			if (repaired is null)
				return (text, document.Diagnostics);

			(text, document) = repaired.Value;
		}

		var result = new StringBuilder();
		var at     = 0;

		foreach (var layout in document.Layouts.Where(l => !l.IsBand).OrderBy(l => l.PictureStart))
		{
			if (layout.HasComments || layout.Bands.Any(b => b.HasComments) || layout.Columns.Length == 0)
				continue;

			result.Append(text, at, layout.PictureStart - at);
			result.Append(Draw(layout));
			at = layout.PictureEnd;
		}

		result.Append(text, at, text.Length - at);

		return (result.ToString(), document.Diagnostics);
	}

	/// <summary>Re-alignment by order first, then snapping, then both; the first that the compiler accepts.</summary>
	static (string, LayoutDocument)? Repair(string text, LayoutDocument document)
	{
		var realigned = Rewrite(text, document, Realign);

		foreach (var candidate in new[] { realigned, Rewrite(text, document, Snap), realigned is null ? null : Rewrite(realigned, Compiler.Compile(realigned), Snap) })
		{
			if (candidate is null)
				continue;

			var again = Compiler.Compile(candidate);

			if (!again.HasErrors)
				return (candidate, again);
		}

		return null;
	}

	/// <summary>Applies a repair of picture lines to every picture of a text.</summary>
	static string? Rewrite(string text, LayoutDocument document, Func<string[], string[]?> repair)
	{
		var result = new StringBuilder();
		var at     = 0;

		foreach (var layout in document.Layouts.Where(l => !l.IsBand && l.PictureEnd > l.PictureStart).OrderBy(l => l.PictureStart))
		{
			var lines = repair(text[layout.PictureStart..layout.PictureEnd].Split('\n'));

			if (lines is null)
				return null;

			result.Append(text, at, layout.PictureStart - at);
			result.Append(string.Join("\n", lines.Select(l => l.TrimEnd())));
			at = layout.PictureEnd;
		}

		result.Append(text, at, text.Length - at);

		return result.ToString();
	}

	static bool IsBoundary(char c)
	{
		return c is '|' or ':' or '+';
	}

	static bool IsRule(char c)
	{
		return c is '-' or '=';
	}

	/// <summary>
	/// Re-alignment by order. Every boundary character joins the boundary it continues (same column,
	/// line after line, also across a rule); where two neighbouring lines both break off at the same
	/// number of places, the n-th of one joins the n-th of the other, and so does a junction that
	/// joins nothing with a boundary landing on its rule. Each joined boundary then gets one column,
	/// the least that leaves room for the text on its left on every line.
	/// </summary>
	static string[]? Realign(string[] source)
	{
		var width  = source.Max(l => l.Length) + 1;
		var grid   = source.Select(l => l.PadRight(width).ToCharArray()).ToArray();
		var height = grid.Length;
		var ids    = new Dictionary<(int, int), int>();
		var parent = new List<int>();

		int Find(int a)
		{
			while (parent[a] != a)
				a = parent[a] = parent[parent[a]];

			return a;
		}

		void Union(int a, int b)
		{
			parent[Find(a)] = Find(b);
		}

		for (var y = 0; y < height; y++)
		{
			for (var x = 0; x < width; x++)
			{
				if (IsBoundary(grid[y][x]))
				{
					ids[(y, x)] = parent.Count;
					parent.Add(parent.Count);
				}
			}
		}

		bool At(int y, int x)
		{
			return y >= 0 && y < height && x >= 0 && x < width && IsBoundary(grid[y][x]);
		}

		foreach (var ((y, x), id) in ids)
		{
			if (At(y + 1, x))
				Union(id, ids[(y + 1, x)]);
			else if (y + 2 < height && IsRule(grid[y + 1][x]) && At(y + 2, x))
				Union(id, ids[(y + 2, x)]);
		}

		for (var y = 0; y + 1 < height; y++)
		{
			var downs = Enumerable.Range(0, width).Where(x => grid[y][x] is '|' or ':' && grid[y + 1][x] is not ('-' or '=') && !At(y + 1, x)).ToList();
			var ups   = Enumerable.Range(0, width).Where(x => grid[y + 1][x] is '|' or ':' && grid[y][x] is not ('-' or '=') && !At(y, x)).ToList();

			if (downs.Count > 0 && downs.Count == ups.Count)
			{
				for (var i = 0; i < downs.Count; i++)
					Union(ids[(y, downs[i])], ids[(y + 1, ups[i])]);
			}
		}

		for (var y = 0; y < height; y++)
		{
			var orphans = Enumerable.Range(0, width).Where(x => grid[y][x] == '+' && !At(y - 1, x) && !At(y + 1, x)).ToList();

			foreach (var other in new[] { y - 1, y + 1 })
			{
				if (orphans.Count == 0 || other < 0 || other >= height)
					continue;

				var landings = Enumerable.Range(0, width).Where(x => grid[other][x] is '|' or ':' && IsRule(grid[y][x])).ToList();

				if (landings.Count == orphans.Count)
				{
					for (var i = 0; i < orphans.Count; i++)
						Union(ids[(y, orphans[i])], ids[(other, landings[i])]);

					orphans.Clear();
				}
			}
		}

		// Each line as text, boundaries and the segments between them.
		var lines = new List<(List<int> Classes, List<char> Marks, List<string> Texts, List<char> Rules)>();

		foreach (var (row, y) in grid.Select((r, y) => (r, y)))
		{
			var classes = new List<int>();
			var marks   = new List<char>();
			var texts   = new List<string>();
			var rules   = new List<char>();
			var from    = 0;

			for (var x = 0; x <= width; x++)
			{
				if (x < width && !IsBoundary(row[x]))
					continue;

				var segment = new string(row, from, x - from);
				var rule    = segment.FirstOrDefault(IsRule);

				texts.Add(rule != default && segment.Trim().All(c => IsRule(c)) ? "" : segment.Trim());
				rules.Add(rule != default && segment.Trim().All(c => IsRule(c)) ? rule : ' ');

				if (x < width)
				{
					classes.Add(Find(ids[(y, x)]));
					marks.Add(row[x]);
				}

				from = x + 1;
			}

			lines.Add((classes, marks, texts, rules));
		}

		// The least column of each boundary that leaves room on every line; a boundary that has to
		// stand left of itself on some line (orders that disagree) cannot be placed.
		var column = new Dictionary<int, int>();

		foreach (var c in lines.SelectMany(l => l.Classes).Distinct())
			column[c] = 0;

		for (var pass = 0; ; pass++)
		{
			if (pass > column.Count + 2)
				return null;

			var changed = false;

			foreach (var line in lines)
			{
				for (var i = 0; i < line.Classes.Count; i++)
				{
					var left = i == 0 ? 0 : column[line.Classes[i - 1]] + 2;
					var need = left + line.Texts[i].Length + (line.Texts[i].Length > 0 ? 1 : 0);

					if (i > 0)
						need = Math.Max(need, column[line.Classes[i - 1]] + 2);

					if (column[line.Classes[i]] < need)
					{
						column[line.Classes[i]] = need;
						changed = true;
					}
				}
			}

			if (!changed)
				break;
		}

		var total  = lines.Max(l => l.Classes.Count == 0 ? l.Texts[0].Length : column[l.Classes[^1]] + 2 + l.Texts[^1].Length) + 1;
		var result = new string[height];

		for (var y = 0; y < height; y++)
		{
			var (classes, marks, texts, rules) = lines[y];
			var row = new string(' ', total).ToCharArray();

			for (var i = 0; i <= classes.Count; i++)
			{
				var from = i == 0 ? 0 : column[classes[i - 1]] + 1;
				var to   = i == classes.Count ? total : column[classes[i]];

				if (rules[i] != ' ')
				{
					for (var x = from; x < to; x++)
						row[x] = rules[i];
				}
				else if (texts[i].Length > 0)
				{
					texts[i].CopyTo(0, row, i == 0 ? 0 : from + 1, texts[i].Length);
				}

				if (i < classes.Count)
					row[column[classes[i]]] = marks[i];
			}

			result[y] = new string(row).TrimEnd();
		}

		return result;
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

	/// <summary>Moves each boundary character to the column most of its neighbours within one column stand in.</summary>
	static string[]? Snap(string[] lines)
	{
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

		return [.. grid.Select(r => new string(r))];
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
		if (layout.Bands.Count > 0)
		{
			var drawn = layout.Bands.Select(Draw).ToList();
			var width = drawn.Max(d => d.Split('\n').Max(l => l.Length));
			var text  = new StringBuilder(drawn[0]);

			for (var i = 1; i < drawn.Count; i++)
			{
				var rule = layout.Splitters.Any(s => !s.BetweenColumns && s.Index == i) ? '=' : '-';

				text.Append('\n').Append(rule, width).Append('\n').Append(drawn[i]);
			}

			return text.ToString();
		}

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
