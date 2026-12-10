using System.Text;

namespace LayoutDsl;

// layout check <file>            diagnostics; exit 1 on an error
// layout html  <file> <out>      HTML page with the layout in three panel widths
// layout xaml  <file>            WPF/Avalonia Grid to standard output
// layout fmt   <file>            the file re-aligned, to standard output
// layout tree  <file>            the layout tree (the intermediate representation) as text
// layout run   <data> <out>      all of the above for every file in a folder, and an index page
//
// A .cs file is searched for layout literals (CSharpCheck); anything else is a layout document or a
// bare picture.
public static class Program
{
	public static int Main(string[] args)
	{
		if (args.Length < 2)
		{
			Console.Error.WriteLine("usage: layout check|html|xaml|fmt|tree|run <file|folder> [out]");

			return 2;
		}

		var command = args[0];
		var path    = args[1];

		switch (command)
		{
			case "run":
				return Run(path, args.Length > 2 ? args[2] : Path.Combine(path, "out"));

			case "fmt":
			{
				var (text, diagnostics) = Formatter.Format(File.ReadAllText(path));

				Console.Write(text);

				foreach (var d in diagnostics)
					Console.Error.WriteLine(d.Format(path, text));

				return diagnostics.Any(d => d.Severity == Severity.Error) ? 1 : 0;
			}

			default:
			{
				var text = File.ReadAllText(path);

				if (path.EndsWith(".cs", StringComparison.Ordinal))
				{
					var found = CSharpCheck.Check(path, text);

					foreach (var message in found.SelectMany(f => f.Messages))
						Console.WriteLine(message);

					return found.Any(f => f.Messages.Any(m => m.Contains(": error ", StringComparison.Ordinal))) ? 1 : 0;
				}

				var document = Compiler.Compile(text);

				foreach (var d in document.Diagnostics)
					Console.WriteLine(d.Format(path, text));

				if (command == "html" && args.Length > 2)
					File.WriteAllText(args[2], HtmlRenderer.Render(document, Path.GetFileName(path)));
				else if (command == "xaml")
					Console.Write(XamlRenderer.Render(document));
				else if (command == "tree")
					Console.Write(Tree(document));

				return document.HasErrors ? 1 : 0;
			}
		}
	}

	static int Run(string folder, string output)
	{
		Directory.CreateDirectory(output);

		var index    = new StringBuilder("<!doctype html><html><head><meta charset=\"utf-8\"><title>Layout probe</title></head><body><h1>Layout probe</h1><ul>\n");
		var failures = 0;

		foreach (var file in Directory.GetFiles(folder).Order(StringComparer.Ordinal))
		{
			var name = Path.GetFileName(file);
			var text = File.ReadAllText(file);
			var log  = new StringBuilder();

			if (name.EndsWith(".cs", StringComparison.Ordinal))
			{
				foreach (var found in CSharpCheck.Check(name, text))
				{
					foreach (var message in found.Messages)
						log.AppendLine(message);

					var page = Path.ChangeExtension(name, null) + "-" + found.Title.Split(' ')[^1] + ".html";

					File.WriteAllText(Path.Combine(output, page), HtmlRenderer.Render(found.Document, name + ", " + found.Title, found.Members));
					index.Append($"<li><a href=\"{page}\">{name}: {found.Title}</a></li>\n");
				}
			}
			else if (name.EndsWith(".layout", StringComparison.Ordinal))
			{
				var document = Compiler.Compile(text);

				foreach (var d in document.Diagnostics)
					log.AppendLine(d.Format(name, text));

				var stem = Path.ChangeExtension(name, null);

				File.WriteAllText(Path.Combine(output, stem + ".html"), HtmlRenderer.Render(document, name));
				index.Append($"<li><a href=\"{stem}.html\">{name}</a>{(document.HasErrors ? " (refused)" : "")}</li>\n");

				if (!document.HasErrors)
				{
					File.WriteAllText(Path.Combine(output, stem + ".xaml"), XamlRenderer.Render(document));
					File.WriteAllText(Path.Combine(output, stem + ".tree.txt"), Tree(document));
				}

				var (formatted, _) = Formatter.Format(text);

				if (formatted != text)
				{
					File.WriteAllText(Path.Combine(output, stem + ".formatted.layout"), formatted);

					// What the formatter writes is accepted, means the same, and formats to itself.
					var again = Compiler.Compile(formatted);

					if (!again.HasErrors && (Tree(again) != Tree(document) && !document.HasErrors || Formatter.Format(formatted).Text != formatted))
					{
						failures++;
						Console.WriteLine($"UNEXPECTED: formatting {name} changed its meaning or is not stable");
					}

					Console.WriteLine(again.HasErrors ? $"note: {name} is refused after formatting too" : document.HasErrors ? $"note: {name} is repaired by the formatter" : "");
				}

				// A file named error-* is meant to be refused; any other is meant to be accepted.
				if (document.HasErrors != name.StartsWith("error-", StringComparison.Ordinal))
				{
					failures++;
					Console.WriteLine($"UNEXPECTED: {name} {(document.HasErrors ? "refused" : "accepted")}");
				}
			}
			else
			{
				continue;
			}

			File.WriteAllText(Path.Combine(output, Path.ChangeExtension(name, null) + ".diagnostics.txt"), log.ToString());
			Console.Write(log);
		}

		index.Append("</ul></body></html>\n");
		File.WriteAllText(Path.Combine(output, "index.html"), index.ToString());

		return failures == 0 ? 0 : 1;
	}

	/// <summary>The layout tree as text: what every renderer reads.</summary>
	public static string Tree(LayoutDocument document)
	{
		var tree = new StringBuilder();

		foreach (var layout in document.Layouts)
		{
			tree.AppendLine($"layout {layout.Title}");
			tree.AppendLine($"  columns: {string.Join(" | ", layout.Columns.Select(Compiler.Describe))}");
			tree.AppendLine($"  rows:    {string.Join(" | ", layout.Rows.Select(Compiler.Describe))}");

			foreach (var cell in layout.Cells.OrderBy(c => c.Row).ThenBy(c => c.Column))
			{
				var what = cell.Id is null ? "(empty)" : document.ResolveLayout(cell.Id) is { } nested ? $"{cell.Id} -> layout {nested}"
					: document.Definitions.TryGetValue(cell.Id, out var definition) ? $"{cell.Id} : {definition.Describe()}" : cell.Id;

				tree.AppendLine($"  [{cell.Row},{cell.Column}] span {cell.RowSpan}x{cell.ColumnSpan}  {what}  h:{cell.Horizontal.Align} v:{cell.Vertical.Align}");
			}

			foreach (var gap in layout.ColumnGaps)
			{
				tree.AppendLine(gap < layout.Columns.Length
					? $"  the remainder goes in before column {gap} (nothing fills across)"
					: $"  the remainder goes in after column {gap - 1} (nothing fills across)");
			}

			foreach (var gap in layout.RowGaps)
			{
				tree.AppendLine(gap < layout.Rows.Length
					? $"  the remainder goes in before row {gap} (nothing fills down)"
					: $"  the remainder goes in after row {gap - 1} (nothing fills down)");
			}

			foreach (var splitter in layout.Splitters)
				tree.AppendLine($"  splitter between {(splitter.BetweenColumns ? "columns" : "rows")} {splitter.Index - 1} and {splitter.Index}, across {splitter.From}..{splitter.To}");
		}

		return tree.ToString();
	}
}
