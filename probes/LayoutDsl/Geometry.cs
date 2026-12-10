namespace LayoutDsl;

/// <summary>A cell found in the picture: its rectangle of tracks and the tokens inside it.</summary>
public sealed class Region
{
	public int X0 { get; set; }

	public int Y0 { get; set; }

	public int X1 { get; set; }

	public int Y1 { get; set; }

	public int Count { get; set; }

	/// <summary>The content tokens inside, by picture line, top to bottom.</summary>
	public SortedDictionary<int, List<PicToken>> Lines { get; } = [];
}

/// <summary>
/// The two-dimensional half of the language: the columns of the tokens a line was read into make a
/// grid of characters, the boundary characters cut it into rectangles, and the edges of the
/// rectangles are the tracks.
/// </summary>
/// <remarks>
/// Strict: a boundary that does not run straight, a rule that stops inside a cell, a junction with
/// nothing to join, are errors with the character they are about. Where a boundary one or two
/// columns away would have made the picture right, the message says "shifted" and names both.
/// </remarks>
public static class Geometry
{
	const string WallChars = "|:-=+";

	public static bool IsWall(char c)
	{
		return WallChars.Contains(c, StringComparison.Ordinal);
	}

	static bool IsVertical(char c)
	{
		return c is '|' or ':' or '+';
	}

	static bool IsHorizontal(char c)
	{
		return c is '-' or '=';
	}

	public sealed class Result
	{
		public List<Region> Regions { get; } = [];

		public List<int> ColumnStarts { get; } = [];

		public List<int> RowStarts { get; } = [];

		public List<Splitter> Splitters { get; } = [];
	}

	public static Result? Build(string text, LineSyntax[] lines, GridLayout layout, List<Diagnostic> diagnostics)
	{
		var first = Array.FindIndex(lines, l => l.Tokens.Length > 0);
		var last  = Array.FindLastIndex(lines, l => l.Tokens.Length > 0);

		if (first < 0)
		{
			diagnostics.Add(new(Severity.Error, "LX0001", "The picture is empty.", layout.Offset, 1));

			return null;
		}

		var rows   = lines[first..(last + 1)];
		var indent = rows.Where(l => l.Tokens.Length > 0).Min(l => l.Tokens[0].Offset - l.Start);
		var height = rows.Length;
		var width  = rows.SelectMany(l => l.Tokens.Select(t => t.Offset - l.Start - indent + t.Text.Length)).DefaultIfEmpty(0).Max();
		var chars  = new char[height][];
		var start  = new int[height];

		for (var y = 0; y < height; y++)
		{
			chars[y] = new string(' ', width).ToCharArray();
			start[y] = rows[y].Start + indent;

			foreach (var token in rows[y].Tokens)
			{
				var x = token.Offset - start[y];

				for (var i = 0; i < token.Text.Length; i++)
					chars[y][x + i] = token.Text[i];
			}

			var end      = text.IndexOf('\n', rows[y].Start);
			var original = end < 0 ? text[rows[y].Start..] : text[rows[y].Start..end];

			layout.Source.Add(original.TrimEnd('\r'));

			if (original.Contains("//", StringComparison.Ordinal))
				layout.HasComments = true;
		}

		int Offset(int y, int x)
		{
			return start[y] + x;
		}

		var errors = diagnostics.Count;

		ExtendRaggedRules(chars, width);
		CheckVerticals(chars, width, height, Offset, diagnostics);
		CheckRules(chars, width, height, Offset, diagnostics);

		if (diagnostics.Skip(errors).Any(d => d.Severity == Severity.Error))
			return null;

		var result = new Result();

		FindRegions(chars, width, height, rows, start, result, Offset, diagnostics);

		if (diagnostics.Skip(errors).Any(d => d.Severity == Severity.Error))
			return null;

		result.ColumnStarts.AddRange(result.Regions.Select(r => r.X0).Distinct().Order());
		result.RowStarts.AddRange(result.Regions.Select(r => r.Y0).Distinct().Order());

		// Two boundaries in neighbouring columns (or two rules on neighbouring lines) in different
		// parts of the picture make a track no cell can stand in: one of them is shifted.
		for (var k = 1; k < result.ColumnStarts.Count; k++)
		{
			var x = result.ColumnStarts[k] - 1;

			if (result.ColumnStarts[k] - result.ColumnStarts[k - 1] == 1)
			{
				var y = Enumerable.Range(0, height).First(y => chars[y][x] is '|' or ':' or '+');

				diagnostics.Add(new(Severity.Error, "LX0010",
					$"Column shifted: this `{chars[y][x]}` is one column from the boundary at column {x} elsewhere in the picture; line them up, or set them further apart.",
					Offset(y, x), 1));
			}
		}

		for (var k = 1; k < result.RowStarts.Count; k++)
		{
			if (result.RowStarts[k] - result.RowStarts[k - 1] == 1)
			{
				var y = result.RowStarts[k] - 1;
				var x = Array.FindIndex(chars[y], c => c is '-' or '=');

				diagnostics.Add(new(Severity.Error, "LX0015",
					"Row shifted: this rule is one line from a rule elsewhere in the picture; line them up, or set them further apart.",
					Offset(y, Math.Max(0, x)), 1));
			}
		}

		if (diagnostics.Skip(errors).Any(d => d.Severity == Severity.Error))
			return null;

		FindSplitters(chars, width, height, result);

		return result;
	}

	/// <summary>
	/// The right edge of a picture is ragged: a rule followed by nothing but spaces runs to the edge.
	/// </summary>
	static void ExtendRaggedRules(char[][] chars, int width)
	{
		foreach (var row in chars)
		{
			var end = Array.FindLastIndex(row, c => c != ' ');

			if (end < 0 || !IsHorizontal(row[end]))
				continue;

			var fill = Array.FindLast(row, IsHorizontal);

			for (var x = end + 1; x < width; x++)
				row[x] = fill;
		}
	}

	static void CheckVerticals(char[][] chars, int width, int height, Func<int, int, int> offset, List<Diagnostic> diagnostics)
	{
		var reported = new HashSet<(int, int, int)>();

		for (var y = 0; y < height; y++)
		{
			for (var x = 0; x < width; x++)
			{
				var c = chars[y][x];

				if (c is '|' or ':')
				{
					foreach (var ny in new[] { y - 1, y + 1 })
					{
						if (ny < 0 || ny >= height || IsWall(chars[ny][x]))
							continue;

						// A rule that misses this boundary by a column is the rule's mistake, said there.
						if (x > 0 && IsHorizontal(chars[ny][x - 1]) || x + 1 < width && IsHorizontal(chars[ny][x + 1]))
							continue;

						var near = Near(chars[ny], x, width);

						if (near >= 0)
						{
							if (reported.Add((Math.Min(y, ny), Math.Min(x, near), Math.Max(x, near))))
							{
								var shift = Math.Abs(near - x);
								var side  = near > x ? "left" : "right";

								diagnostics.Add(new(Severity.Error, "LX0010",
									$"Column shifted: this `{c}` is {shift} column{(shift == 1 ? "" : "s")} {side} of the `{chars[ny][near]}` on the line {(ny < y ? "above" : "below")}; a boundary runs straight down.",
									offset(y, x), 1));
							}
						}
						else
						{
							diagnostics.Add(new(Severity.Error, "LX0011",
								$"The boundary `{c}` ends inside a cell: continue it to a rule (`-`, `=`) or to the edge of the picture.",
								offset(y, x), 1));
						}
					}
				}
				else if (c == '+')
				{
					var up   = y > 0 && IsVertical(chars[y - 1][x]);
					var down = y + 1 < height && IsVertical(chars[y + 1][x]);

					if (up || down)
						continue;

					var near = y > 0 ? Near(chars[y - 1], x, width) : -1;

					if (near < 0 && y + 1 < height)
						near = Near(chars[y + 1], x, width);

					diagnostics.Add(near >= 0
						? new(Severity.Error, "LX0010", $"Column shifted: this junction `+` is {Math.Abs(near - x)} column(s) away from the boundary it joins.", offset(y, x), 1)
						: new(Severity.Error, "LX0012", "The junction `+` has no boundary above or below it.", offset(y, x), 1));
				}
			}
		}
	}

	/// <summary>A vertical boundary one or two columns from <paramref name="x"/> on a line, or -1.</summary>
	static int Near(char[] row, int x, int width)
	{
		foreach (var d in new[] { 1, -1, 2, -2 })
		{
			var nx = x + d;

			if (nx >= 0 && nx < width && row[nx] is '|' or ':')
				return nx;
		}

		return -1;
	}

	static void CheckRules(char[][] chars, int width, int height, Func<int, int, int> offset, List<Diagnostic> diagnostics)
	{
		for (var y = 0; y < height; y++)
		{
			var x = 0;

			while (x < width)
			{
				if (!IsWall(chars[y][x]))
				{
					x++;

					continue;
				}

				var x0 = x;

				while (x < width && IsWall(chars[y][x]))
					x++;

				var x1 = x - 1;

				if (!Enumerable.Range(x0, x1 - x0 + 1).Any(i => IsHorizontal(chars[y][i])))
					continue;

				if (x0 > 0 && !Joins(chars, height, y, x0))
					Report(chars, height, y, x0, offset, diagnostics, "begins");

				if (x1 < width - 1 && !Joins(chars, height, y, x1))
					Report(chars, height, y, x1, offset, diagnostics, "ends");
			}
		}
	}

	/// <summary>Whether a rule's end at (y, x) meets a boundary that crosses its line there.</summary>
	static bool Joins(char[][] chars, int height, int y, int x)
	{
		return IsVertical(chars[y][x]) && (y > 0 && IsVertical(chars[y - 1][x]) || y + 1 < height && IsVertical(chars[y + 1][x]));
	}

	static void Report(char[][] chars, int height, int y, int x, Func<int, int, int> offset, List<Diagnostic> diagnostics, string verb)
	{
		foreach (var d in new[] { 0, 1, -1, 2, -2 })
		{
			var b = x + d;

			foreach (var ny in new[] { y - 1, y + 1 })
			{
				if (ny < 0 || ny >= height || b < 0 || b >= chars[ny].Length || chars[ny][b] is not ('|' or ':'))
					continue;

				diagnostics.Add(d == 0
					? new(Severity.Error, "LX0016",
						$"The boundary `{chars[ny][b]}` on the line {(ny < y ? "above" : "below")} meets the rule here: write `+` (or the boundary's own character) where they meet.",
						offset(y, x), 1)
					: new(Severity.Error, "LX0010",
						$"Column shifted: the rule {verb} {Math.Abs(d)} column{(Math.Abs(d) == 1 ? "" : "s")} off the boundary `{chars[ny][b]}` on the line {(ny < y ? "above" : "below")}.",
						offset(y, x), 1));

				return;
			}
		}

		diagnostics.Add(new(Severity.Error, "LX0014",
			$"The rule {verb} inside a cell: {(verb == "begins" ? "start" : "end")} it at a boundary (`+`) or at the edge of the picture.",
			offset(y, x), 1));
	}

	static void FindRegions(char[][] chars, int width, int height, LineSyntax[] rows, int[] start, Result result,
		Func<int, int, int> offset, List<Diagnostic> diagnostics)
	{
		var seen  = new bool[height, width];
		var stack = new Stack<(int, int)>();

		for (var y0 = 0; y0 < height; y0++)
		{
			for (var x0 = 0; x0 < width; x0++)
			{
				if (seen[y0, x0] || IsWall(chars[y0][x0]))
					continue;

				var region = new Region { X0 = x0, Y0 = y0, X1 = x0, Y1 = y0 };

				seen[y0, x0] = true;
				stack.Push((y0, x0));

				while (stack.Count > 0)
				{
					var (y, x) = stack.Pop();

					region.Count++;
					region.X0 = Math.Min(region.X0, x);
					region.X1 = Math.Max(region.X1, x);
					region.Y0 = Math.Min(region.Y0, y);
					region.Y1 = Math.Max(region.Y1, y);

					foreach (var (ny, nx) in new[] { (y - 1, x), (y + 1, x), (y, x - 1), (y, x + 1) })
					{
						if (ny >= 0 && ny < height && nx >= 0 && nx < width && !seen[ny, nx] && !IsWall(chars[ny][nx]))
						{
							seen[ny, nx] = true;
							stack.Push((ny, nx));
						}
					}
				}

				foreach (var y in Enumerable.Range(region.Y0, region.Y1 - region.Y0 + 1))
				{
					foreach (var token in rows[y].Tokens)
					{
						var x = token.Offset - start[y];

						if (token.Kind != PicKind.Wall && x >= region.X0 && x <= region.X1)
						{
							if (!region.Lines.TryGetValue(y, out var list))
								region.Lines[y] = list = [];

							list.Add(token);
						}
					}
				}

				if (region.Count != (region.X1 - region.X0 + 1) * (region.Y1 - region.Y0 + 1))
				{
					var at = region.Lines.Count > 0 ? region.Lines.First().Value[0].Offset : offset(region.Y0, region.X0);

					diagnostics.Add(new(Severity.Error, "LX0013",
						"This cell is not a rectangle: a boundary or a rule around it is missing or does not line up.", at, 1));
				}

				result.Regions.Add(region);
			}
		}
	}

	static void FindSplitters(char[][] chars, int width, int height, Result result)
	{
		var columns = new HashSet<(int Index, int Row)>();
		var rows    = new HashSet<(int Index, int Column)>();

		for (var y = 0; y < height; y++)
		{
			for (var x = 0; x < width; x++)
			{
				if (chars[y][x] == ':' && x > 0 && x + 1 < width && !IsWall(chars[y][x - 1]) && !IsWall(chars[y][x + 1]))
				{
					var index = result.ColumnStarts.IndexOf(x + 1);

					if (index > 0)
						columns.Add((index, Last(result.RowStarts, y)));
				}
				else if (chars[y][x] == '=' && y > 0 && y + 1 < height && !IsWall(chars[y - 1][x]) && !IsWall(chars[y + 1][x]))
				{
					var index = result.RowStarts.IndexOf(y + 1);

					if (index > 0)
						rows.Add((index, Last(result.ColumnStarts, x)));
				}
			}
		}

		foreach (var group in columns.GroupBy(c => c.Index))
			result.Splitters.AddRange(Runs(group.Select(g => g.Row)).Select(r => new Splitter(true, group.Key, r.From, r.To)));

		foreach (var group in rows.GroupBy(c => c.Index))
			result.Splitters.AddRange(Runs(group.Select(g => g.Column)).Select(r => new Splitter(false, group.Key, r.From, r.To)));
	}

	static int Last(List<int> starts, int at)
	{
		return starts.FindLastIndex(s => s <= at);
	}

	static IEnumerable<(int From, int To)> Runs(IEnumerable<int> values)
	{
		var sorted = values.Distinct().Order().ToList();
		var from   = sorted[0];

		for (var i = 1; i <= sorted.Count; i++)
		{
			if (i == sorted.Count || sorted[i] != sorted[i - 1] + 1)
			{
				yield return (from, sorted[i - 1]);

				if (i < sorted.Count)
					from = sorted[i];
			}
		}
	}
}
