using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace LayoutProbe;

/// <summary>
/// Counted ladders on nesting depth: an input built for a depth, the depth doubled from rung to rung, and what
/// a reading of it costs at each rung, counted where it can be counted and timed beside it.
/// </summary>
/// <remarks>
/// What is counted: the entries to rule methods (the generator's own counters, compiled in under
/// <c>DOTGRAM_COUNTS</c>), and what the layout half did: line breaks worked out, prefixes tried, characters the
/// prefixes read. A rung is linear where doubling the input at most doubles them.
/// </remarks>
static class Ladders
{
	sealed record Case(string Name, string What, Func<int, string> Make, int[] Sizes);

	static string Repeat(string text, int count)
	{
		return new StringBuilder(text.Length * count).Insert(0, text, count).ToString();
	}

	static readonly int[] Deep  = [250, 500, 1000, 2000, 4000, 8000];
	static readonly int[] Wide  = [125, 250, 500, 1000, 2000];

	static readonly Case[] Markdown =
	[
		new("quotes, one line", "n markers '> ' and a word", n => Repeat("> ", n) + "a\n", Deep),
		new("quotes, lazy lines", "n markers and a word, then n lines without any marker", n => Repeat("> ", n) + "a\n" + Repeat("b\n", n), Deep),
		new("quotes, 8 full lines", "8 lines of n markers each", n => Repeat(Repeat("> ", n) + "a\n", 8), Deep),
		new("items, one line", "n markers '- ' and a word", n => Repeat("- ", n) + "a\n", Deep),
		new("items, blank lines", "n markers and a word, then n blank lines, then a line indented 2n", n => Repeat("- ", n) + "a\n" + Repeat("\n", n) + Repeat("  ", n) + "b\n", Deep),
		new("quote/item, blank lines", "n pairs '> - ' and a word, then n lines of one '>'", n => Repeat("> - ", n) + "a\n" + Repeat(">\n", n), Deep),
		new("list nested by indentation", "line i is 2i spaces and '- x' (the input is n*n)", n => string.Concat(Enumerable.Range(0, n).Select(static i => new string(' ', 2 * i) + "- x\n")), Wide),
		new("50 quotes deep, n lines", "n lines under 50 markers", n => Repeat(Repeat("> ", 50) + "text\n", n), Deep),
	];

	static readonly Case[] Python =
	[
		new("python: blocks nested by indentation", "line i is i spaces and 'if x:', then 'pass' (the input is n*n/2)", n => string.Concat(Enumerable.Range(0, n).Select(static i => new string(' ', i) + "if x:\n")) + new string(' ', n) + "pass\n", Wide),
		new("python: comments at column 0 under n blocks", "n nested blocks, then n*n/8 lines of comment at column 0, then a statement", n => string.Concat(Enumerable.Range(0, n).Select(static i => new string(' ', i) + "if x:\n")) + new string(' ', n) + "pass\n" + Repeat("# c\n", n * n / 8) + "x\n", Wide),
		new("python: blank lines under n blocks", "n nested blocks, then n*n/8 blank lines, then a statement in the innermost", n => string.Concat(Enumerable.Range(0, n).Select(static i => new string(' ', i) + "if x:\n")) + new string(' ', n) + "pass\n" + Repeat("\n", n * n / 8) + new string(' ', n) + "x\n", Wide),
		new("python: 20 blocks deep, n statements", "n statements under 20 blocks", n => string.Concat(Enumerable.Range(0, 20).Select(static i => new string(' ', i) + "if x:\n")) + Repeat(new string(' ', 20) + "x = f(1, [2,\n3])\n", n), Deep),
	];

	/// <summary>A grammar of the probe in a reading: how it is run, and the parser its counters are read from.</summary>
	sealed record Runner(Reading Reading, Compiled Compiled, Func<string, Layout?> Run);

	static Runner MarkdownRunner(string here, Reading reading, bool counts)
	{
		var parser = MdParser.Of(here, reading, counts, quiet: true);

		return new Runner(reading, parser.Compiled, text =>
		{
			var layout = parser.LayoutOf(new Shadow(text, 4));

			return parser.Run(text, layout) is null ? null : layout;
		});
	}

	static Runner PythonRunner(string here, Reading reading, bool counts)
	{
		var parser = PyParser.Of(here, reading, counts, quiet: true);

		return new Runner(reading, parser.Compiled, text =>
		{
			var layout = new Layout(text);

			return parser.Run(text, layout) is null ? null : layout;
		});
	}

	public static int Run(string here, string[] args)
	{
		var which  = args.Length > 0 ? args[0] : "";
		var python = which.StartsWith("python", StringComparison.Ordinal);
		var cases  = (python ? Python : Markdown).Where(one => which.Length == 0 || one.Name.Contains(which, StringComparison.Ordinal)).ToList();

		Func<Reading, bool, Runner> make = python ? (reading, counts) => PythonRunner(here, reading, counts) : (reading, counts) => MarkdownRunner(here, reading, counts);

		var counted = make(new Reading(true, DotGram.Grammar.CarrierKind.Immediate), true);
		var engine  = make(new Reading(false, DotGram.Grammar.CarrierKind.Deferred), true);
		var timed   = new[]
		{
			make(new Reading(true, DotGram.Grammar.CarrierKind.Immediate), false),
			make(new Reading(true, DotGram.Grammar.CarrierKind.Deferred), false),
			make(new Reading(false, DotGram.Grammar.CarrierKind.Deferred), false),
		};

		var bad = 0;

		// Warm: the first readings pay for the JIT.
		foreach (var parser in timed)
			foreach (var one in cases)
				for (var run = 0; run < 3; run++)
				{
					var text = one.Make(one.Sizes[0]);

					Deeply(() => parser.Run(text));
				}

		foreach (var one in cases)
		{
			Console.WriteLine();
			Console.WriteLine($"## {one.Name}: {one.What}");

			var rows = new List<(string Name, List<double> Values, bool Counted)>
			{
				("characters", [], false),
				("containers deep", [], false),
				("methods: rule entries", [], true),
				("layout: line breaks worked out", [], true),
				("layout: prefixes tried", [], true),
				("layout: characters prefixes read", [], true),
				("engine: records passed over", [], true),
			};

			foreach (var parser in timed)
				rows.Add(($"ms, {parser.Reading}", [], false));

			foreach (var size in one.Sizes)
			{
				var text = one.Make(size);

				// Counted, by methods.
				counted.Compiled.Counters();

				var layout = Deeply(() => counted.Run(text));

				if (layout is null)
				{
					Console.WriteLine($"  refused at {size}");
					bad++;

					break;
				}

				var counters = counted.Compiled.Counters();

				rows[0].Values.Add(text.Length);
				rows[1].Values.Add(layout.Deepest);
				rows[2].Values.Add(counters.Where(static pair => pair.Key.Contains("CountEntered", StringComparison.Ordinal)).Sum(static pair => pair.Value));
				rows[3].Values.Add(layout.Lines);
				rows[4].Values.Add(layout.Tries);
				rows[5].Values.Add(layout.Read);

				// Counted, on the engine.
				engine.Compiled.Counters();

				var onEngine = Deeply(() => engine.Run(text));

				rows[6].Values.Add(engine.Compiled.Counters().Sum(static pair => pair.Value));

				if (onEngine is null || onEngine.Lines != layout.Lines || onEngine.Tries != layout.Tries)
					rows[6] = (rows[6].Name + " (layout counts differ)", rows[6].Values, true);

				for (var index = 0; index < timed.Length; index++)
				{
					var parser = timed[index];
					var best   = double.MaxValue;

					for (var run = 0; run < 5; run++)
					{
						var watch = Stopwatch.StartNew();

						Deeply(() => parser.Run(text));

						best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
					}

					rows[7 + index].Values.Add(best);
				}
			}

			Console.WriteLine($"{"",-36}" + string.Concat(one.Sizes.Select(static size => $"{"n=" + size,18}")));

			foreach (var (name, values, isCounted) in rows)
			{
				var line = new StringBuilder($"{name,-36}");

				for (var index = 0; index < values.Count; index++)
				{
					var value = values[index];
					var cell  = name.StartsWith("ms", StringComparison.Ordinal)
						? value.ToString("0.00", CultureInfo.InvariantCulture)
						: value.ToString("0", CultureInfo.InvariantCulture);

					if (index > 0 && values[index - 1] > 0)
						cell += " x" + (value / values[index - 1]).ToString("0.00", CultureInfo.InvariantCulture);

					line.Append(CultureInfo.InvariantCulture, $"{cell,18}");
				}

				Console.WriteLine(line.ToString());

				// Linear: a doubling of the input may at most double a count (the list nested by indentation doubles n, and its input grows fourfold).
				if (isCounted && values.Count >= 3)
				{
					var input = rows[0].Values;

					for (var index = 2; index < values.Count; index++)
						if (values[index - 1] > 0 && values[index] / values[index - 1] > 1.15 * input[index] / input[index - 1])
						{
							Console.WriteLine($"  NOT LINEAR: {name} grew x{values[index] / values[index - 1]:0.00} where the input grew x{input[index] / input[index - 1]:0.00}");
							bad++;

							break;
						}
				}
			}
		}

		return bad == 0 ? 0 : 1;
	}

	/// <summary>One case at the sizes given, a line a size as it is read: for looking at a rung that does not come back.</summary>
	public static int One(string here, string[] args)
	{
		var one     = Markdown.Concat(Python).First(found => found.Name.Contains(args[0], StringComparison.Ordinal));
		var direct  = args.Length < 2 || args[1] != "engine";
		var reading = new Reading(direct, DotGram.Grammar.CarrierKind.Immediate);
		var counted = one.Name.StartsWith("python", StringComparison.Ordinal) ? PythonRunner(here, reading, true) : MarkdownRunner(here, reading, true);

		foreach (var size in args.Skip(2).Select(static text => int.Parse(text, CultureInfo.InvariantCulture)))
		{
			var text = one.Make(size);

			counted.Compiled.Counters();

			var watch    = Stopwatch.StartNew();
			var layout   = Deeply(() => counted.Run(text));
			var counters = counted.Compiled.Counters();
			var top      = string.Join(", ", counters.OrderByDescending(static pair => pair.Value).Take(6).Select(static pair => $"{pair.Key.Replace("CountEntered_DotGram_", "")}={pair.Value}"));

			Console.WriteLine($"{one.Name} n={size} {(layout is null ? "REFUSED" : "ok")} {watch.Elapsed.TotalMilliseconds:0.0} ms, entries {counters.Sum(static pair => pair.Value)}, layout lines {layout?.Lines} tries {layout?.Tries}; top: {top}");
		}

		return 0;
	}

	/// <summary>Runs a reading on a thread with room for a deep tree of the probe's own: the generated reader takes its own stacks.</summary>
	public static T Deeply<T>(Func<T> read)
	{
		// Where a run asks for it, on the caller's own stack: to see the generated reader take stacks of its own.
		if (Environment.GetEnvironmentVariable("LAYOUT_MAIN") == "1")
			return read();

		T result = default!;
		Exception? thrown = null;

		var thread = new Thread(
			() =>
			{
				try
				{
					result = read();
				}
				catch (Exception caught)
				{
					thrown = caught;
				}
			},
			256 * 1024 * 1024);

		thread.Start();
		thread.Join();

		if (thrown is not null)
			throw new InvalidOperationException("The reading threw: " + thrown.GetType().Name + ": " + thrown.Message.Split('\n')[0], thrown);

		return result;
	}
}
