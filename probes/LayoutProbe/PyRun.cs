using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace LayoutProbe;

/// <summary>A logical line of a Python source and the block indented under it.</summary>
public sealed record PyStatement(int Start, PyStatement[]? Body);

/// <summary>
/// The Python block grammar compiled in a reading: the one without trivia, which says by hand which lines
/// do not count, or the one with trivia, which leaves that to <c>newline</c>.
/// </summary>
sealed class PyParser
{
	public required Reading Reading { get; init; }
	public required Compiled Compiled { get; init; }
	public required Func<string, Layout, PyStatement[]?> Run { get; init; }
	public required Func<string, Layout, string> Why { get; init; }

	/// <summary>Whether the grammar's trivia reads a line whole, from a position: where the line ends, or -1. Null without trivia.</summary>
	public Func<string, int, int>? Whole { get; init; }

	public static PyParser Of(string here, Reading reading, bool counts = false, bool quiet = false, bool trivia = false)
	{
		var grammar  = File.ReadAllText(Path.Combine(here, trivia ? "PythonTrivia.gram" : "Python.gram"));
		var members  = File.ReadAllText(Path.Combine(here, trivia ? "HostPyTrivia.cs.txt" : "HostPy.cs.txt"));
		var watch    = Stopwatch.StartNew();
		var compiled = Compiled.Of(grammar, "PyGrammar", members, reading, counts);

		if (!quiet)
		{
			Console.Error.WriteLine($"[{reading}] compiled in {watch.ElapsedMilliseconds} ms, {compiled.Source.Split('\n').Length} lines generated");

			foreach (var told in compiled.Told.Where(static one => !one.Contains(" Info ", StringComparison.Ordinal)))
				Console.Error.WriteLine($"[{reading}]   {told}");
		}

		return new PyParser
		{
			Reading  = reading,
			Compiled = compiled,
			Run      = compiled.Method<Func<string, Layout, PyStatement[]?>>("Run"),
			Why      = compiled.Method<Func<string, Layout, string>>("Why"),
			Whole    = trivia ? compiled.Method<Func<string, int, int>>("WholeAt") : null,
		};
	}

	/// <summary>The containers of a reading of a text: told of the grammar's trivia where it has one.</summary>
	public Layout LayoutOf(string text)
	{
		var layout = new Layout(text);
		var whole  = Whole;

		return whole is null ? layout : layout.Skipping(position => whole(text, position));
	}

	/// <summary>
	/// What CPython's tokenizer does to indentation before it counts columns: a form feed sets the column
	/// back to nought, so what stands before the last one in a line's leading white space does not count.
	/// </summary>
	public static string Prepared(string source)
	{
		if (source.IndexOf('\f') < 0)
			return source;

		var text  = new StringBuilder(source.Length);
		var start = 0;

		while (start < source.Length)
		{
			var end = source.IndexOf('\n', start);

			if (end < 0)
				end = source.Length - 1;

			var lead = start;
			var last = -1;

			while (lead <= end && source[lead] is ' ' or '\t' or '\f')
			{
				if (source[lead] == '\f')
					last = lead;

				lead++;
			}

			text.Append(source, last + 1 > start ? last + 1 : start, end - (last + 1 > start ? last + 1 : start) + 1);

			start = end + 1;
		}

		return text.ToString();
	}

	/// <summary>Every logical line of a source: the line it begins on and how deep it is nested.</summary>
	public (List<int[]>? Lines, string? Refusal, Layout Layout) Lines(string source)
	{
		var shadow = new Shadow(Prepared(source), 8);
		var layout = LayoutOf(shadow.Text);
		var top    = Run(shadow.Text, layout);

		if (top is null)
			return (null, Why(shadow.Text, LayoutOf(shadow.Text)), layout);

		if (layout.Depth != 0 || layout.Open != 0)
			return (null, $"blocks left open: depth {layout.Depth}, constructs {layout.Open}", layout);

		var lines = new List<int[]>();
		var todo  = new Stack<(PyStatement[] Statements, int Index, int Depth)>();

		// A first statement that is indented stands in a block of its own.
		todo.Push((top, 0, top.Length > 0 && top[0].Start > layout.LineStart(top[0].Start) ? 1 : 0));

		while (todo.Count > 0)
		{
			var (statements, index, depth) = todo.Pop();

			if (index >= statements.Length)
				continue;

			var one = statements[index];

			lines.Add([layout.LineOf(one.Start), depth]);
			todo.Push((statements, index + 1, depth));

			if (one.Body is not null)
				todo.Push((one.Body, 0, depth + 1));
		}

		return (lines, null, layout);
	}
}

static class PyRun
{
	/// <summary>
	/// Reads a JSON array of Python sources, parses each in every reading, holds the readings to one
	/// another, and writes for each source its logical lines as [line, depth] pairs.
	/// </summary>
	public static int Docs(string here, string input, string output, string[] only, bool trivia = false)
	{
		var documents = new List<string>();

		using (var json = JsonDocument.Parse(File.ReadAllBytes(input)))
			foreach (var one in json.RootElement.EnumerateArray())
				documents.Add(one.GetString()!);

		string[]? first = null;
		var bad = 0;

		foreach (var reading in Reading.All)
		{
			if (only.Length > 0 && !only.Contains(reading.ToString()))
				continue;

			var parser  = PyParser.Of(here, reading, trivia: trivia);
			var watch   = Stopwatch.StartNew();
			var results = new string[documents.Count];
			var refused = 0;
			long read   = 0;
			long onLazy = 0;
			long asked  = 0;

			for (var index = 0; index < documents.Count; index++)
			{
				List<int[]>? lines;
				string? refusal;

				try
				{
					(lines, refusal, var layout) = Ladders.Deeply(() => parser.Lines(documents[index]));

					onLazy += layout.OpenedOnLazyLine;
					asked  += layout.Trivial;
				}
				catch (InvalidOperationException thrown)
				{
					(lines, refusal) = (null, "THREW " + thrown.Message.Split('\n')[0]);
				}

				read += documents[index].Length;

				if (lines is null)
				{
					refused++;
					results[index] = Md.Serialized(new { refused = refusal });

					if (refused <= 8)
						Console.Error.WriteLine($"[{reading}] source {index + 1} refused: {refusal}");
				}
				else
				{
					results[index] = Md.Serialized(lines);
				}
			}

			Console.Error.WriteLine($"[{reading}] {documents.Count} sources, {read} characters in {watch.ElapsedMilliseconds} ms, {refused} refused; blocks opened on a lazy line: {onLazy}; trivia asked of a line: {asked}");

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

					Console.Error.WriteLine($"[{reading}] differs from the first reading on {differ.Count} sources, first {differ[0] + 1}");
				}
				else
				{
					Console.Error.WriteLine($"[{reading}] the same lines as the first reading on all {documents.Count}");
				}
			}
		}

		return bad == 0 ? 0 : 1;
	}
}
