using System.Globalization;
using System.Net;
using System.Text;

namespace LayoutDsl;

/// <summary>
/// The layout tree as HTML and CSS grid: one grid container per layout, the picture's cells as
/// <c>grid-template-areas</c>, a variant for a wider panel as a container query on the panel (not
/// on the screen), and a draggable splitter as a handle that rewrites one track.
/// </summary>
public static class HtmlRenderer
{
	/// <summary>Where a wider picture starts: a host setting, not part of the language.</summary>
	static readonly Dictionary<string, int> Breakpoints = new() { ["regular"] = 600, ["wide"] = 1024 };

	public static string Render(LayoutDocument document, string title, IReadOnlyDictionary<string, string>? describe = null)
	{
		var css  = new StringBuilder();
		var body = new StringBuilder();

		foreach (var name in document.Layouts.Select(l => l.Name).Distinct())
			WriteCss(document, name, css);

		foreach (var root in document.Roots())
		{
			body.Append(CultureInfo.InvariantCulture, $"<section><h2>{Html(root.Length == 0 ? "(main)" : root)}</h2><div class=\"frames\">\n");

			foreach (var (frame, label) in new[] { ("phone", "phone, 390 px"), ("tablet", "panel, 720 px"), ("desktop", "desktop, 1200 px") })
			{
				body.Append(CultureInfo.InvariantCulture, $"<figure class=\"frame {frame}\"><figcaption>{label}</figcaption><div class=\"lx-root\">\n");
				WriteLayout(document, root, null, body, describe, 0);
				body.Append("</div></figure>\n");
			}

			body.Append("</div></section>\n");
		}

		var diagnostics = string.Join("\n", document.Diagnostics.Select(d => d.Format(title, document.Text)));

		return $$"""
			<!doctype html>
			<html lang="en">
			<head>
			<meta charset="utf-8">
			<meta name="viewport" content="width=device-width, initial-scale=1">
			<title>{{Html(title)}}</title>
			<style>
			body { font: 14px/1.35 system-ui, sans-serif; margin: 16px; background: #f4f4f2; color: #222; }
			h1 { font-size: 18px; } h2 { font-size: 15px; margin: 24px 0 8px; }
			.frames { display: flex; gap: 16px; flex-wrap: wrap; align-items: flex-start; }
			.frame { margin: 0; background: #fff; border: 1px solid #999; border-radius: 6px; overflow: hidden; }
			.frame figcaption { font-size: 11px; color: #666; padding: 2px 6px; border-bottom: 1px solid #ddd; }
			.frame.phone { width: 390px; height: 700px; }
			.frame.tablet { width: 720px; height: 560px; }
			.frame.desktop { width: 1200px; height: 560px; }
			.lx-root { container: lxroot / inline-size; width: 100%; height: calc(100% - 20px); }
			.lx-root > .lx-g { width: 100%; height: 100%; }
			.lx-g { display: grid; min-width: 0; min-height: 0; box-sizing: border-box; }
			.lx-i { min-width: 0; min-height: 0; box-sizing: border-box; }
			.lx-leaf { overflow: auto; margin: 2px; padding: 4px 6px; border: 1px dashed #8aa; border-radius: 4px; background: #eef5f6; }
			.lx-id { font-weight: 600; } .lx-type { display: block; color: #557; font-size: 12px; }
			.lx-split { z-index: 2; background: #c9c9c9; touch-action: none; }
			.lx-split:hover { background: #6a9; }
			.lx-split-col { justify-self: end; width: 6px; margin-right: -3px; cursor: col-resize; }
			.lx-split-row { align-self: end; height: 6px; margin-bottom: -3px; cursor: row-resize; }
			pre { background: #fff; border: 1px solid #ccc; padding: 8px; overflow: auto; font-size: 13px; }
			{{css}}
			</style>
			</head>
			<body>
			<h1>{{Html(title)}}</h1>
			{{body}}
			<h2>Source</h2>
			<pre>{{Html(document.Text)}}</pre>
			{{(diagnostics.Length > 0 ? "<h2>Diagnostics</h2><pre>" + Html(diagnostics) + "</pre>" : "")}}
			<script>
			// A draggable splitter resizes the track beside it that does not fill; the size is kept in a
			// custom property of that grid, so another width class keeps its own picture.
			for (const handle of document.querySelectorAll('.lx-split')) {
			  handle.addEventListener('pointerdown', down => {
			    const grid = handle.parentElement, columns = handle.dataset.axis === 'col';
			    const sizes = getComputedStyle(grid)[columns ? 'gridTemplateColumns' : 'gridTemplateRows'].split(' ').map(parseFloat);
			    const useB = handle.dataset.aFill === '1' && handle.dataset.bFill !== '1';
			    const index = +(useB ? handle.dataset.b : handle.dataset.a), variable = useB ? handle.dataset.bv : handle.dataset.av;
			    const sign = useB ? -1 : 1, from = sizes[index];
			    const min = +(useB ? handle.dataset.bMin : handle.dataset.aMin) || 24, max = +(useB ? handle.dataset.bMax : handle.dataset.aMax) || 1e6;
			    handle.setPointerCapture(down.pointerId);
			    const move = e => {
			      const delta = (columns ? e.clientX - down.clientX : e.clientY - down.clientY) * sign;
			      grid.style.setProperty(handle.dataset.prefix + variable, Math.max(min, Math.min(max, from + delta)) + 'px');
			    };
			    handle.addEventListener('pointermove', move);
			    handle.addEventListener('pointerup', () => handle.removeEventListener('pointermove', move), { once: true });
			  });
			}
			</script>
			</body>
			</html>
			""";
	}

	static void WriteCss(LayoutDocument document, string name, StringBuilder css)
	{
		var variants = document.Variants(name).ToList();
		var ids      = variants.SelectMany(v => v.Cells).Select(c => c.Id).OfType<string>().Distinct().ToList();
		var layout   = Class(name);

		foreach (var variant in variants)
		{
			if (variant.Columns.Length == 0)
				continue;

			var inner  = new StringBuilder();
			var prefix = $"--lx-{layout}-{(variant.Variant.Length == 0 ? "base" : variant.Variant)}-";
			var areas  = new string[variant.Rows.Length, variant.Columns.Length];

			foreach (var cell in variant.Cells)
			{
				for (var r = cell.Row; r < cell.Row + cell.RowSpan; r++)
				{
					for (var c = cell.Column; c < cell.Column + cell.ColumnSpan; c++)
						areas[r, c] = cell.Id is null ? "." : "a-" + cell.Id;
				}
			}

			// A gap between docked cells (nothing fills that way) is an empty track of its own; a cell
			// that spans over it covers it.
			var columns  = WithGaps(variant.Columns.Select((t, i) => Track(t, prefix + "c" + i)).ToList(), variant.ColumnGaps);
			var rowSizes = WithGaps(variant.Rows.Select((t, i) => Track(t, prefix + "r" + i)).ToList(), variant.RowGaps);

			string Area(int r, int c)
			{
				return areas[r, c] ?? ".";
			}

			// A gap takes the area of the tracks on both sides of it when they hold one cell, and is
			// empty otherwise (or at an edge).
			string Covering(int[] rs, int[] cs)
			{
				var found = rs.SelectMany(r => cs.Select(c => Area(r, c))).Distinct().ToList();

				return found.Count == 1 ? found[0] : ".";
			}

			var columnSlots = Slots(variant.Columns.Length, variant.ColumnGaps);
			var rows        = Slots(variant.Rows.Length, variant.RowGaps)
				.Select(rs => "\"" + string.Join(" ", columnSlots.Select(cs => Covering(rs, cs))) + "\"");

			inner.Append(CultureInfo.InvariantCulture, $".lx-L-{layout} {{\n");
			inner.Append(CultureInfo.InvariantCulture, $"  grid-template-columns: {string.Join(" ", columns)};\n");
			inner.Append(CultureInfo.InvariantCulture, $"  grid-template-rows: {string.Join(" ", rowSizes)};\n");
			inner.Append(CultureInfo.InvariantCulture, $"  grid-template-areas:\n    {string.Join("\n    ", rows)};\n");

			// No track fills: the grid takes the size of its content instead of spreading it.
			inner.Append(CultureInfo.InvariantCulture, $"  justify-content: {(variant.Columns.Any(t => t.Kind == TrackKind.Fill) || variant.ColumnGaps.Count > 0 ? "normal" : "start")};\n");
			inner.Append(CultureInfo.InvariantCulture, $"  align-content: {(variant.Rows.Any(t => t.Kind == TrackKind.Fill) || variant.RowGaps.Count > 0 ? "normal" : "start")};\n}}\n");

			foreach (var id in ids)
			{
				var cell = variant.Cells.FirstOrDefault(c => c.Id == id);

				if (cell is null)
				{
					inner.Append(CultureInfo.InvariantCulture, $".lx-L-{layout} > .lx-i-{layout}-{id} {{ display: none; }}\n");

					continue;
				}

				var display = document.ResolveLayout(id) is null ? "block" : "grid";

				inner.Append(CultureInfo.InvariantCulture,
					$".lx-L-{layout} > .lx-i-{layout}-{id} {{ display: {display}; grid-area: a-{id}; justify-self: {Self(cell.Horizontal)}; align-self: {Self(cell.Vertical)};{MinSize(cell)} }}\n");
			}

			foreach (var other in variants.Where(v => v != variant))
				inner.Append(CultureInfo.InvariantCulture, $".lx-L-{layout} > .lx-s-{layout}-{Key(other)} {{ display: none; }}\n");

			inner.Append(CultureInfo.InvariantCulture, $".lx-L-{layout} > .lx-s-{layout}-{Key(variant)} {{ display: block; }}\n");

			if (variant.Variant.Length == 0)
				css.Append(inner);
			else
				css.Append(CultureInfo.InvariantCulture, $"@container lxroot (min-width: {Breakpoints[variant.Variant]}px) {{\n{inner}}}\n");
		}
	}

	/// <summary>The track sizes with an empty share in front of each gap's track (or at the end).</summary>
	static List<string> WithGaps(List<string> tracks, List<int> gaps)
	{
		foreach (var gap in gaps.OrderDescending())
			tracks.Insert(gap, "minmax(0, 1fr)");

		return tracks;
	}

	/// <summary>The tracks of the drawn grid in order: a track of the picture, or a gap with the tracks on either side of it.</summary>
	static List<int[]> Slots(int count, List<int> gaps)
	{
		var slots = new List<int[]>();

		for (var i = 0; i <= count; i++)
		{
			if (gaps.Contains(i))
				slots.Add(i > 0 && i < count ? [i - 1, i] : []);

			if (i < count)
				slots.Add([i]);
		}

		return slots;
	}

	static string Key(GridLayout variant)
	{
		return variant.Variant.Length == 0 ? "base" : variant.Variant;
	}

	static void WriteLayout(LayoutDocument document, string name, string? itemClass, StringBuilder html,
		IReadOnlyDictionary<string, string>? describe, int depth)
	{
		if (depth > 16)
			return;

		var layout   = Class(name);
		var variants = document.Variants(name).ToList();
		var ids      = variants.SelectMany(v => v.Cells).Select(c => c.Id).OfType<string>().Distinct().ToList();

		html.Append(CultureInfo.InvariantCulture, $"<div class=\"lx-g lx-L-{layout}{(itemClass is null ? "" : " lx-i " + itemClass)}\">\n");

		foreach (var id in ids)
		{
			var nested = document.ResolveLayout(id);

			if (nested is not null)
			{
				WriteLayout(document, nested, $"lx-i-{layout}-{id}", html, describe, depth + 1);

				continue;
			}

			// The placeholder shows the type alone, so that a column sized by its content is sized by a
			// short word; the arguments are in the tooltip.
			var (type, full) = document.Definitions.TryGetValue(id, out var definition) ? (definition.Target, definition.Describe())
				: describe is not null && describe.TryGetValue(id, out var member) ? (member, member) : ("(placeholder)", "not defined");

			html.Append(CultureInfo.InvariantCulture,
				$"<div class=\"lx-i lx-leaf lx-i-{layout}-{id}\" title=\"{Html(full)}\"><span class=\"lx-id\">{Html(id)}</span><span class=\"lx-type\">{Html(type)}</span></div>\n");
		}

		foreach (var variant in variants)
		{
			var prefix = $"--lx-{layout}-{Key(variant)}-";

			foreach (var splitter in variant.Splitters)
			{
				var tracks = splitter.BetweenColumns ? variant.Columns : variant.Rows;
				var a      = tracks[splitter.Index - 1];
				var b      = tracks[splitter.Index];
				var axis   = splitter.BetweenColumns ? "col" : "row";
				var along  = splitter.BetweenColumns ? variant.ColumnGaps : variant.RowGaps;
				var across = splitter.BetweenColumns ? variant.RowGaps : variant.ColumnGaps;
				var left   = Shift(splitter.Index - 1, along);
				var right  = Shift(splitter.Index, along);
				var from   = Shift(splitter.From, across);
				var to     = Shift(splitter.To, across);
				var place  = splitter.BetweenColumns
					? $"grid-column: {left + 1} / {left + 2}; grid-row: {from + 1} / {to + 2};"
					: $"grid-row: {left + 1} / {left + 2}; grid-column: {from + 1} / {to + 2};";

				html.Append(CultureInfo.InvariantCulture,
					$"<div class=\"lx-split lx-split-{axis} lx-s-{layout}-{Key(variant)}\" style=\"{place}\" data-axis=\"{axis}\" data-prefix=\"{prefix}{axis[0]}\" " +
					$"data-a=\"{left}\" data-b=\"{right}\" data-av=\"{splitter.Index - 1}\" data-bv=\"{splitter.Index}\" data-a-fill=\"{(a.Kind == TrackKind.Fill ? 1 : 0)}\" data-b-fill=\"{(b.Kind == TrackKind.Fill ? 1 : 0)}\" " +
					$"data-a-min=\"{a.Min}\" data-a-max=\"{a.Max}\" data-b-min=\"{b.Min}\" data-b-max=\"{b.Max}\"></div>\n");
			}
		}

		html.Append("</div>\n");
	}

	static int Shift(int track, List<int> gaps)
	{
		return track + gaps.Count(g => g <= track);
	}

	/// <summary>
	/// One meaning on both platforms, the desktop's: content clamped to its bounds (`Auto` with
	/// `MinWidth`/`MaxWidth`) is `fit-content(max)` here, the least size held by the element; a share
	/// with a least size is `minmax(min, share)`. A share has no upper bound (the compiler refuses one).
	/// </summary>
	static string Track(Track track, string variable)
	{
		var min = track.Min is null ? null : track.Min + "px";
		var max = track.Max is null ? null : track.Max + "px";

		var css = track.Kind switch
		{
			TrackKind.Fill                      => $"minmax({min ?? "0"}, {track.Amount.ToString(CultureInfo.InvariantCulture)}fr)",
			TrackKind.Fixed                     => track.Amount.ToString(CultureInfo.InvariantCulture) + "px",
			_ when max is not null              => $"fit-content({max})",
			_ when min is not null              => $"minmax({min}, auto)",
			_                                   => "auto",
		};

		return $"var({variable}, {css})";
	}

	/// <summary>The least size a cell set on its own track, held by its element (CSS has no least size for `fit-content`).</summary>
	static string MinSize(Cell cell)
	{
		return (cell.Horizontal.Min is { } w ? $" min-width: {w}px;" : "") + (cell.Vertical.Min is { } h ? $" min-height: {h}px;" : "");
	}

	/// <summary>A cell that sizes its track fills it: the size is the element's. Otherwise the marker places it.</summary>
	static string Self(AxisSpec axis)
	{
		return axis.SaysSize ? "stretch" : axis.Align switch { Align.Start => "start", Align.End => "end", Align.Center => "center", _ => "stretch" };
	}

	static string Class(string name)
	{
		return name.Length == 0 ? "main" : name;
	}

	static string Html(string text)
	{
		return WebUtility.HtmlEncode(text);
	}
}
