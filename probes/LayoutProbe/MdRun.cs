using System.Diagnostics;
using System.Text.Json;

namespace LayoutProbe;

/// <summary>The Markdown block grammar compiled in every reading, and what it is run over.</summary>
sealed class MdParser
{
	public required Reading Reading { get; init; }
	public required Compiled Compiled { get; init; }
	public required Func<string, Layout, Node[]?> Run { get; init; }
	public required Func<string, Layout, string> Why { get; init; }

	/// <summary>The grammar's <c>QuoteMark</c> and <c>End</c> read from a position: what the prefixes are made of, as the grammar wrote them.</summary>
	public required Func<string, int, int> QuoteRule { get; init; }
	public required Func<string, int, Layout, int> EndRule { get; init; }

	public static MdParser Of(string here, Reading reading, bool counts = false, bool quiet = false)
	{
		var grammar  = File.ReadAllText(Path.Combine(here, "Markdown.gram"));
		var members  = File.ReadAllText(Path.Combine(here, "HostMd.cs.txt"));
		var watch    = Stopwatch.StartNew();
		var compiled = Compiled.Of(grammar, "MdGrammar", members, reading, counts);

		if (!quiet)
		{
			Console.Error.WriteLine($"[{reading}] compiled in {watch.ElapsedMilliseconds} ms, {compiled.Source.Split('\n').Length} lines generated");

			foreach (var told in compiled.Told.Where(static one => !one.Contains(" Info: ", StringComparison.Ordinal)))
				Console.Error.WriteLine($"[{reading}]   {told}");
		}

		if (Environment.GetEnvironmentVariable("LAYOUT_SHOW") == "1")
			foreach (var method in compiled.Host.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static))
				if (method.Name.Contains("QuoteMark", StringComparison.Ordinal) && !method.Name.Contains("_DotGram", StringComparison.Ordinal))
					Console.Error.WriteLine("  " + method);

		return new MdParser
		{
			Reading  = reading,
			Compiled = compiled,
			Run      = compiled.Method<Func<string, Layout, Node[]?>>("Run"),
			Why      = compiled.Method<Func<string, Layout, string>>("Why"),
			QuoteRule = Environment.GetEnvironmentVariable("LAYOUT_SCANNER") == "1" ? QuoteMark : compiled.Method<Func<string, int, int>>("QuoteMarkAt"),
			EndRule   = compiled.Method<Func<string, int, Layout, int>>("EndAt"),
		};
	}

	/// <summary>The prefix of a block quote written by hand, as a scanner of the grammar's <c>QuoteMark</c> would read it: for a ladder that compares the two.</summary>
	public static int QuoteMark(string text, int position)
	{
		var at     = position;
		var spaces = 0;

		while (spaces < 3 && at < text.Length && text[at] == ' ')
		{
			at++;
			spaces++;
		}

		if (at >= text.Length || text[at] != '>')
			return -1;

		at++;

		if (at < text.Length && text[at] == ' ')
			at++;

		return at;
	}

	public Layout LayoutOf(Shadow shadow)
	{
		var layout = new Layout(shadow.Text);
		var quote  = QuoteRule;
		var end    = EndRule;

		// The grammar's prefixes: of a block quote (`QuoteMark`), of a list item (`BlankRest | indent`, the
		// first as its run of spaces and `End`), of indented code (`indent`).
		return layout.Use(
			[[0], [Layout.AfterSpaces(1), Layout.Indent], [Layout.Indent]],
			[position => quote(layout.Text, position), position => end(layout.Text, position, layout)]);
	}

	/// <summary>The events of a document, or null with the refusal where the grammar refuses it.</summary>
	public (List<object?[]>? Events, string? Refusal, Layout Layout) Events(string source)
	{
		var shadow = new Shadow(source.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\0', '�'), 4);
		var layout = LayoutOf(shadow);
		var nodes  = Run(shadow.Text, layout);

		if (nodes is null)
			return (null, Why(shadow.Text, LayoutOf(shadow)), layout);

		if (layout.Depth != 0 || layout.Open != 0)
			return (null, $"containers left open: depth {layout.Depth}, constructs {layout.Open}", layout);

		return (Md.Events(nodes, layout, shadow), null, layout);
	}
}

static class MdRun
{
	/// <summary>
	/// Reads a JSON array of documents (strings, or objects with a "markdown" member), parses each in every
	/// reading, holds the readings to one another, and writes the events of each document as JSON.
	/// </summary>
	public static int Docs(string here, string input, string output)
	{
		var documents = new List<string>();

		using (var json = JsonDocument.Parse(File.ReadAllText(input)))
			foreach (var one in json.RootElement.EnumerateArray())
				documents.Add(one.ValueKind == JsonValueKind.String ? one.GetString()! : one.GetProperty("markdown").GetString()!);

		string[]? first = null;
		var bad = 0;

		foreach (var reading in Reading.All)
		{
			var parser  = MdParser.Of(here, reading);
			var watch   = Stopwatch.StartNew();
			var results = new string[documents.Count];
			var refused = 0;
			long onLazy = 0, unopened = 0;

			for (var index = 0; index < documents.Count; index++)
			{
				List<object?[]>? events;
				string? refusal;

				try
				{
					(events, refusal, var layout) = parser.Events(documents[index]);

					onLazy   += layout.OpenedOnLazyLine;
					unopened += layout.Unopened;
				}
				catch (Exception thrown) when (thrown is InvalidOperationException or IndexOutOfRangeException)
				{
					(events, refusal) = (null, "THREW " + thrown.Message.Split('\n')[0]);

					if (refused == 0)
						Console.Error.WriteLine($"[{reading}] document {index + 1} {Md.Serialized(documents[index])}:\n{thrown.Message}");
				}

				if (events is null)
				{
					refused++;
					results[index] = Md.Serialized(new { refused = refusal });

					if (refused <= 5)
						Console.Error.WriteLine($"[{reading}] document {index + 1} refused: {refusal}");
				}
				else
				{
					results[index] = Md.Serialized(events);
				}
			}

			Console.Error.WriteLine($"[{reading}] {documents.Count} documents in {watch.ElapsedMilliseconds} ms, {refused} refused; containers opened on a lazy line: {onLazy}; of no width, not opened: {unopened}");

			if (first is null)
			{
				first = results;

				File.WriteAllText(output, "[\n" + string.Join(",\n", results) + "\n]\n");
			}
			else
			{
				var differ = Enumerable.Range(0, documents.Count).Where(index => results[index] != first[index]).ToList();

				if (differ.Count > 0)
				{
					bad++;

					Console.Error.WriteLine($"[{reading}] differs from [{Reading.All[0]}] on {differ.Count} documents, first {differ[0] + 1}:");
					Console.Error.WriteLine("  " + first[differ[0]]);
					Console.Error.WriteLine("  " + results[differ[0]]);
				}
				else
				{
					Console.Error.WriteLine($"[{reading}] the same events as [{Reading.All[0]}] on all {documents.Count}");
				}
			}

			bad += refused > 0 ? 1 : 0;
		}

		return bad == 0 ? 0 : 1;
	}
}
