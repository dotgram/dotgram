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
/// <c>DOTGRAM_COUNTS</c>; for the engine, the records it walked over where it looks back), and what the layout
/// half did: lines worked out, prefixes tried, rules and trivia asked, characters the prefixes read. A rung is linear where doubling the input at most doubles them.
/// </remarks>
static class Ladders
{
	/// <param name="Refused">The input is one the grammar refuses: what a refusal costs is laddered too.</param>
	sealed record Case(string Name, string What, Func<int, string> Make, int[] Sizes, bool Refused = false);

	static string Repeat(string text, int count)
	{
		return new StringBuilder(text.Length * count).Insert(0, text, count).ToString();
	}

	/// <summary>Blocks nested by indentation: line i is <paramref name="step"/> * i spaces and 'if x:'.</summary>
	static string Nested(int count, int step = 1)
	{
		return string.Concat(Enumerable.Range(0, count).Select(i => new string(' ', step * i) + "if x:\n"));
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

	/// <summary>The Python cases, for the grammar without trivia and for the one with it: the same inputs.</summary>
	static Case[] PythonCases(string family)
	{
		return
		[
			new($"{family}: blocks nested by indentation", "line i is i spaces and 'if x:', then 'pass' (the input is n*n/2)", n => Nested(n) + new string(' ', n) + "pass\n", Wide),
			new($"{family}: comments at column 0 under n blocks", "n nested blocks, then n*n/8 lines of comment at column 0, then a statement in the innermost", n => Nested(n) + new string(' ', n) + "pass\n" + Repeat("# c\n", n * n / 8) + new string(' ', n) + "x\n", Wide),
			new($"{family}: comments, then back to column 0", "n nested blocks, then n*n/8 lines of comment at column 0, then a statement at column 0", n => Nested(n) + new string(' ', n) + "pass\n" + Repeat("# c\n", n * n / 8) + "x\n", Wide),
			new($"{family}: blank lines under n blocks", "n nested blocks, then n*n/8 blank lines, then a statement in the innermost", n => Nested(n) + new string(' ', n) + "pass\n" + Repeat("\n", n * n / 8) + new string(' ', n) + "x\n", Wide),
			new($"{family}: 20 blocks deep, n statements", "n statements under 20 blocks", n => Nested(20) + Repeat(new string(' ', 20) + "x = f(1, [2,\n3])  # says\n", n), Deep),
			new($"{family}: back to a column no block has", "n blocks nested by two columns, then a line at column 2n-1: refused", n => Nested(n, 2) + new string(' ', 2 * n) + "pass\n" + new string(' ', 2 * n - 1) + "x\n", Wide, Refused: true),
		];
	}

	static readonly Case[] Python       = PythonCases("python");
	static readonly Case[] PythonTrivia = PythonCases("pytrivia");

	static readonly Case[] Zero =
	[
		new("zero: an indent of no width", "n lines '=' that each open a section at its line's own column, then n lines", n => Repeat("=\n", n) + Repeat("x\n", n), Deep),
		new("zero: a prefix that only looks", "n lines '#' that each open a section of lines not beginning with '*', then n lines", n => Repeat("#\n", n) + Repeat("x\n", n), Deep),
		new("zero: two prefixes that only look, in turn", "n/2 pairs of lines '#' and '%', then n lines", n => Repeat("#\n%\n", n / 2) + Repeat("x\n", n), Deep),
		new("zero: all three kinds in turn", "n/3 triples of lines '=', '#' and '%', then n lines", n => Repeat("=\n#\n%\n", n / 3) + Repeat("x\n", n), Deep),
		new("zero: a line the sections refuse", "n lines '#', n lines, then a line beginning with '*': refused", n => Repeat("#\n", n) + Repeat("x\n", n) + "*\n", Deep, Refused: true),
	];

	/// <summary>A grammar of the probe in a reading: how it is run, and the parser its counters are read from.</summary>
	sealed record Runner(Reading Reading, Compiled Compiled, Func<string, (bool Accepted, Layout Layout)> Run);

	static Runner MarkdownRunner(string here, Reading reading, bool counts)
	{
		var parser = MdParser.Of(here, reading, counts, quiet: true);

		return new Runner(reading, parser.Compiled, text =>
		{
			var layout = parser.LayoutOf(new Shadow(text, 4));

			return (parser.Run(text, layout) is not null, layout);
		});
	}

	static Runner PythonRunner(string here, Reading reading, bool counts, bool trivia)
	{
		var parser = PyParser.Of(here, reading, counts, quiet: true, trivia: trivia);

		return new Runner(reading, parser.Compiled, text =>
		{
			var layout = parser.LayoutOf(text);

			return (parser.Run(text, layout) is not null, layout);
		});
	}

	static Runner ZeroRunner(string here, Reading reading, bool counts)
	{
		var grammar  = File.ReadAllText(Path.Combine(here, "Zero.gram"));
		var members  = File.ReadAllText(Path.Combine(here, "HostZero.cs.txt"));
		var compiled = Compiled.Of(grammar, "ZeroGrammar", members, reading, counts);
		var run      = compiled.Method<Func<string, Layout, bool>>("Run");
		var notStar  = compiled.Method<Func<string, int, int>>("NotStarAt");
		var notPlus  = compiled.Method<Func<string, int, int>>("NotPlusAt");

		return new Runner(reading, compiled, text =>
		{
			// The grammar's prefixes: indent, and two rules that only look.
			var layout = new Layout(text).Use([[Layout.Indent], [0], [1]], [position => notStar(text, position), position => notPlus(text, position)]);

			return (run(text, layout), layout);
		});
	}

	static (Case[] Cases, Func<Reading, bool, Runner> Make) Family(string here, string which)
	{
		if (which.StartsWith("pytrivia", StringComparison.Ordinal))
			return (PythonTrivia, (reading, counts) => PythonRunner(here, reading, counts, trivia: true));

		if (which.StartsWith("python", StringComparison.Ordinal))
			return (Python, (reading, counts) => PythonRunner(here, reading, counts, trivia: false));

		if (which.StartsWith("zero", StringComparison.Ordinal))
			return (Zero, (reading, counts) => ZeroRunner(here, reading, counts));

		return (Markdown, (reading, counts) => MarkdownRunner(here, reading, counts));
	}

	public static int Run(string here, string[] args)
	{
		var which         = args.Length > 0 ? args[0] : "";
		var (all, make)   = Family(here, which);
		var cases         = all.Where(one => which.Length == 0 || one.Name.Contains(which, StringComparison.Ordinal)).ToList();

		var counted = make(new Reading(true, DotGram.Grammar.CarrierKind.Immediate), true);
		var engine  = make(new Reading(false, DotGram.Grammar.CarrierKind.Deferred), true);
		var timed   = new[]
		{
			make(new Reading(true, DotGram.Grammar.CarrierKind.Immediate), false),
			make(new Reading(true, DotGram.Grammar.CarrierKind.Deferred), false),
			make(new Reading(false, DotGram.Grammar.CarrierKind.Deferred), false),
		};

		var bad = 0;

		if (Layout.Plain)
			Console.WriteLine("LAYOUT_PLAIN=1: every container is asked in turn at every line, and nothing is kept.");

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
				("layout: lines worked out", [], true),
				("layout: prefixes tried", [], true),
				("layout: rules asked", [], true),
				("layout: trivia asked of a line", [], true),
				("layout: characters prefixes read", [], true),
				("engine: its counters, summed", [], true),
			};

			const int First = 9;

			foreach (var parser in timed)
				rows.Add(($"ms, {parser.Reading}", [], false));

			foreach (var size in one.Sizes)
			{
				var text = one.Make(size);

				// Counted, by methods.
				counted.Compiled.Counters();

				var (accepted, layout) = Deeply(() => counted.Run(text));

				if (accepted == one.Refused)
				{
					Console.WriteLine($"  {(accepted ? "accepted" : "refused")} at {size}, which is not what the case is");
					bad++;

					break;
				}

				var counters = counted.Compiled.Counters();

				rows[0].Values.Add(text.Length);
				rows[1].Values.Add(layout.Deepest);
				rows[2].Values.Add(counters.Where(static pair => pair.Key.Contains("CountEntered", StringComparison.Ordinal)).Sum(static pair => pair.Value));
				rows[3].Values.Add(layout.Lines);
				rows[4].Values.Add(layout.Tries);
				rows[5].Values.Add(layout.Asks);
				rows[6].Values.Add(layout.Trivial);
				rows[7].Values.Add(layout.Read);

				// Counted, on the engine.
				engine.Compiled.Counters();

				var (onEngine, engineLayout) = Deeply(() => engine.Run(text));

				rows[8].Values.Add(engine.Compiled.Counters().Sum(static pair => pair.Value));

				if (onEngine != accepted || engineLayout.Lines != layout.Lines || engineLayout.Tries != layout.Tries || engineLayout.Asks != layout.Asks)
					rows[8] = (rows[8].Name + " (layout counts differ)", rows[8].Values, true);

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

					rows[First + index].Values.Add(best);
				}
			}

			Console.WriteLine($"{"",-36}" + string.Concat(one.Sizes.Select(static size => $"{"n=" + size,18}")));

			foreach (var (name, values, isCounted) in rows)
			{
				// A count that is nought at every rung says nothing.
				if (isCounted && values.All(static value => value == 0))
					continue;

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

				// Linear: a doubling of the input may at most double a count (where a case doubles n and its input grows fourfold, fourfold).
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
		var (all, make) = Family(here, args[0]);
		var one         = all.First(found => found.Name.Contains(args[0], StringComparison.Ordinal));
		var direct      = args.Length < 2 || args[1] != "engine";
		var counted     = make(new Reading(direct, DotGram.Grammar.CarrierKind.Immediate), true);

		foreach (var size in args.Skip(2).Select(static text => int.Parse(text, CultureInfo.InvariantCulture)))
		{
			var text = one.Make(size);

			counted.Compiled.Counters();

			var watch              = Stopwatch.StartNew();
			var (accepted, layout) = Deeply(() => counted.Run(text));
			var counters           = counted.Compiled.Counters();
			var top                = string.Join(", ", counters.OrderByDescending(static pair => pair.Value).Take(6).Select(static pair => $"{pair.Key.Replace("CountEntered_DotGram_", "")}={pair.Value}"));

			Console.WriteLine($"{one.Name} n={size} {(accepted ? "ok" : "REFUSED")} {watch.Elapsed.TotalMilliseconds:0.0} ms, entries {counters.Sum(static pair => pair.Value)}, layout lines {layout.Lines} tries {layout.Tries} asks {layout.Asks} trivia {layout.Trivial}; top: {top}");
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
