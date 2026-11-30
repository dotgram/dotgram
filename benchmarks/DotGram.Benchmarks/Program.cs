using System;

using BenchmarkDotNet.Running;

using DotGram.Handwritten;
using DotGram.Sql;
using DotGram.Sql.Standard;

namespace DotGram.Benchmarks;

/// <summary>
/// Runs the benchmarks. <c>dotnet run -c Release --project benchmarks/DotGram.Benchmarks</c>.
/// </summary>
/// <remarks>
/// A separate project from the tests, and not run by CI. A number from a shared runner is
/// a number about the runner, and a test suite that fails when a machine is busy is a
/// test suite people learn to ignore.
/// </remarks>
static class Program
{
	/// <summary>Runs this program again with the same arguments and one more environment variable, its output passed through; the child's exit code.</summary>
	static int Again(string[] args, string variable, string value)
	{
		var host  = Environment.ProcessPath!;
		var start = new System.Diagnostics.ProcessStartInfo(host) { UseShellExecute = false };

		if (System.IO.Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
			start.ArgumentList.Add(typeof(Program).Assembly.Location);

		foreach (var argument in args)
			start.ArgumentList.Add(argument);

		start.Environment[variable] = value;

		using var process = System.Diagnostics.Process.Start(start)!;

		process.WaitForExit();

		return process.ExitCode;
	}

	/// <summary>The minutes of a --limit, or null.</summary>
	static double? LimitOf(string[] args)
	{
		var at = Array.IndexOf(args, "--limit");

		return at >= 0 && at + 1 < args.Length && double.TryParse(args[at + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var minutes) ? minutes : null;
	}

	static void Main(string[] args)
	{
		// A timing run announces itself for as long as it runs, and says when it ends (StandWindow.cs): one file in the temp directory, read before anything else is timed.
		using var window = args.Length > 0 && args[0] is "--stand" or "--stand-paired" or "--stand-first" or "--stand-held" or "--stand-held-whole" or "linearity" or "linearity-refused"
			? Stand.AnnounceWindow(LimitOf(args), string.Join(' ', args))
			: null;

		if (args.Length >= 1 && args[0] == "--m1")
		{
			M1.Run(args);

			return;
		}

		// `--load-order` first, and first for a reason: it checks what the process has loaded, so
		// every line of work above it is a chance for something to load the assembly it asks
		// about. It prints whether that happened (see LoadOrder.cs) rather than trusting this
		// placement. DotGram.Tests runs it and reports what it said.
		if (args.Length == 1 && args[0] == "--load-order")
		{
			Environment.ExitCode = LoadOrder.Run();

			return;
		}

		// `--stand [directory] [--rebuild]` is where every generated parser stands against the
		// hand-written one it is measured by, in one run, written down where two runs can be
		// compared with `--stand-compare before.json after.json`. `--rebuild` rebuilds every
		// grammar-hosting project first, so the generator's reports are this build's; left out,
		// a row with no report says so and why instead of the table quietly coming up short.
		// `--stand-first` is the fresh process a first call is taken in, and is started by
		// `--stand` itself. See Stand.cs.
		if (args.Length >= 1 && args[0] == "--stand")
		{
			var rest      = args.Skip(1).ToList();
			var rebuild   = rest.Remove("--rebuild");
			var only      = (string?)null;
			var against   = (string?)null;
			var flag      = rest.IndexOf("--only");

			// `--only a,b` keeps the rows whose id contains any of the pieces, and takes neither
			// first calls, nor the streamed run, nor the generator's reports: a short look at some
			// rows, for an experiment or a second look at what a full run flagged.
			if (flag >= 0)
			{
				only = rest[flag + 1];

				rest.RemoveRange(flag, 2);
			}

			// `--against previous.json` is the base the generator's time is held to; without it,
			// the newest benchmarks/results/stand-*.json is.
			flag = rest.IndexOf("--against");

			if (flag >= 0)
			{
				against = rest[flag + 1];

				rest.RemoveRange(flag, 2);
			}

			// `--repeat N` takes the run N times, each in a process of its own, and reports the
			// median of those whose control held.
			var repeat = 1;

			flag = rest.IndexOf("--repeat");

			if (flag >= 0)
			{
				repeat = int.Parse(rest[flag + 1]);

				rest.RemoveRange(flag, 2);
			}

			// Fewer than Stand.MinimumKept runs can never keep enough for a median (StandRepeat.cs, Pool):
			// refuse at once rather than run any of them only to hit the same refusal afterward.
			if (repeat > 1 && repeat < Stand.MinimumKept)
				Stand.Refuse(3, $"--repeat {repeat}: fewer than {Stand.MinimumKept} runs can never keep {Stand.MinimumKept}, and the stand refuses to quote a median from fewer than that (benchmarks/README.md, \"Medians, not runs\"). Ask for --repeat {Stand.MinimumKept} or more.");

			// `--limit minutes` stops a `--repeat` at the announced end of a window: a run in progress is
			// killed, and the runs finished before it are what is reported.
			double? limit = null;

			flag = rest.IndexOf("--limit");

			if (flag >= 0)
			{
				limit = double.Parse(rest[flag + 1], System.Globalization.CultureInfo.InvariantCulture);

				rest.RemoveRange(flag, 2);
			}

			if (repeat > 1)
				Stand.Repeat(rest.FirstOrDefault(), rebuild, only, against, repeat, limit);
			else
				Stand.Run(rest.FirstOrDefault(), rebuild, only, against);

			return;
		}

		// `--stand-gate now.json previous.json` prints what the gate would say of two results
		// already taken, without a run.
		if (args.Length == 3 && args[0] == "--stand-gate")
		{
			Stand.Gate(args[1], args[2]);

			return;
		}

		// `tsql-loop plain|located [every|short|medium|long] [rounds]` reads the T-SQL corpus with one
		// reading alone, for a profiler; without a slice it reads the corpus entire, as it always did
		// (no dashes: dotTrace takes those for its own). See TsqlLoop.cs.
		if (args.Length >= 2 && args[0] == "tsql-loop")
		{
			var sized  = args.Length > 2 && !int.TryParse(args[2], out _);
			var slice  = sized ? args[2] : ScriptDomBenchmarks.Every;
			var rounds = args.Length > (sized ? 3 : 2) ? int.Parse(args[sized ? 3 : 2]) : 300;

			TsqlLoop.Run(args[1], slice, rounds);

			return;
		}

		// `sql-loop generated|hand [calls]` reads SQL:2023's select20 with one reading alone, for a
		// profiler, the same way. See SqlLoop.cs.
		if (args.Length >= 2 && args[0] == "sql-loop")
		{
			SqlLoop.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 2_000_000);

			return;
		}

		// `stock-slope` reads the stock count at four sizes, by hand and generated, for the shape of the curve.
		if (args.Length == 1 && args[0] == "stock-slope")
		{
			StockSlope.Run();

			return;
		}

		// `linearity` times every parser that reads a long input at three sizes and prints the exponent of
		// each step; above 1.2 it is flagged. Rough, without a window. See StandLinearity.cs.
		if (args.Length == 1 && args[0] == "linearity")
		{
			Stand.Linearity();
			Console.WriteLine();
			Environment.ExitCode = Stand.RefusedLinearity() == 0 ? 0 : 1;

			return;
		}

		// `linearity-refused [part of a parser or a shape] [--baseline]` times a refusal after a growing head at sizes a quarter apart, under a budget, and flags an exponent above 1.10
		// (an accepted input is held to 1.2); the exit code is 1 when a series is a defect or a fault of the series. See StandRefusals.cs.
		if (args.Length is >= 1 and <= 3 && args[0] == "linearity-refused")
		{
			var rest     = args.Skip(1).ToList();
			var baseline = rest.Remove("--baseline");

			Environment.ExitCode = Stand.RefusedLinearity(rest.Count > 0 ? rest[0] : null, baseline) == 0 ? 0 : 1;

			return;
		}

		// `--stand-check` holds every row's readings to one another and times nothing.
		if (args.Length == 1 && args[0] == "--stand-check")
		{
			Stand.Check();

			return;
		}

		// `--stand-retained dir [dir ...] [--only a,b]` prints what each side's parser still holds after it has read a row's input, beside the bytes a call allocates (D97). Times nothing.
		if (args.Length >= 2 && args[0] == "--stand-retained")
		{
			var rest  = args.Skip(1).ToList();
			var only  = (string?)null;
			var index = rest.IndexOf("--only");

			if (index >= 0)
			{
				only = rest[index + 1];

				rest.RemoveRange(index, 2);
			}

			Stand.PairedRetained([.. rest], only);

			return;
		}

		// `--stand-paired-check beforeDir afterDir [--only a,b]` is `--stand-check` for a pair.
		if (args.Length is 3 or 5 && args[0] == "--stand-paired-check")
		{
			Stand.PairedCheck(args[1], args[2], args.Length == 5 && args[3] == "--only" ? args[4] : null);

			return;
		}

		if (args.Length == 3 && args[0] == "--stand-first")
		{
			Stand.First(args[1], args[2]);

			return;
		}

		if (args.Length == 3 && args[0] == "--stand-compare")
		{
			Stand.Compare(args[1], args[2]);

			return;
		}

		// `--stand-paired beforeDir afterDir [directory] [--only substring]` times two builds
		// against each other in one process — each build's generated parsers loaded from its
		// own directory into an isolated AssemblyLoadContext, alternated round-robin the same
		// way `--stand` alternates hand and generated. `--only` keeps rows whose id contains
		// the substring, for a second, cheaper look at one row a full run already flagged.
		// It caught a real regression a two-process `--stand-compare` read as noise
		// (2026-09-18, Q7.3's Fix44 stream form). See Stand.Paired.
		// `--repeat N` takes it N times in processes of their own and reports medians; `--first`
		// takes the first call of each reading in a fresh process instead, and nothing else.
		if (args.Length >= 3 && args[0] == "--stand-paired")
		{
			var rest  = args.Skip(1).ToList();
			var only  = (string?)null;
			var first = rest.Remove("--first");
			var flag  = rest.IndexOf("--only");

			if (flag >= 0)
			{
				only = rest[flag + 1];

				rest.RemoveRange(flag, 2);
			}

			var repeat = 1;

			flag = rest.IndexOf("--repeat");

			if (flag >= 0)
			{
				repeat = int.Parse(rest[flag + 1]);

				rest.RemoveRange(flag, 2);
			}

			// Fewer than Stand.MinimumKept runs can never keep enough for a median (StandRepeat.cs, Pool):
			// refuse at once rather than run any of them only to hit the same refusal afterward.
			if (repeat > 1 && repeat < Stand.MinimumKept)
				Stand.Refuse(3, $"--repeat {repeat}: fewer than {Stand.MinimumKept} runs can never keep {Stand.MinimumKept}, and the stand refuses to quote a median from fewer than that (benchmarks/README.md, \"Medians, not runs\"). Ask for --repeat {Stand.MinimumKept} or more.");

			double? limit = null;

			flag = rest.IndexOf("--limit");

			if (flag >= 0)
			{
				limit = double.Parse(rest[flag + 1], System.Globalization.CultureInfo.InvariantCulture);

				rest.RemoveRange(flag, 2);
			}

			// The A/A of the parent (D50) is taken with the pair on the rows the order named: `--only` names both, `--aa-only a,b` names the rows of the A/A alone
			// (a subset of the pair's), and `--no-aa` is the order declining it. A general run that names no rows takes none, and its report says so.
			var declined = rest.Remove("--no-aa");
			var aaFlag   = rest.IndexOf("--aa-only");
			var aaRows   = only;

			if (aaFlag >= 0)
			{
				aaRows = rest[aaFlag + 1];

				rest.RemoveRange(aaFlag, 2);
			}

			var directory = rest.Count > 2 ? rest[2] : null;
			var sameSides = string.Equals(Path.GetFullPath(rest[0]), Path.GetFullPath(rest[1]), StringComparison.OrdinalIgnoreCase);
			var aaOn      = !declined && aaRows is not null && !sameSides;
			var aaNote    = sameSides ? "" : declined ? "**No A/A of the parent was taken with this pair: the order declined it (`--no-aa`).** No row of it is quoted as an effect without one."
				: aaRows is null ? "**No A/A of the parent was taken with this pair: the order named no rows, so it is a general run.** No row of it is quoted as an effect." : "";

			if (first)
				Stand.PairedFirstCalls(rest[0], rest[1], directory, only);
			else if (repeat > 1)
				Stand.RepeatPaired(rest[0], rest[1], directory, only, repeat, limit, withAa: aaOn, aaRows: aaRows, aaNote: aaNote);
			else
				Stand.Paired(rest[0], rest[1], directory, only);

			return;
		}

		// `--stand-held beforeDir afterDir [--repeat N]`: what each side's stream form holds while it is walked.
		if (args.Length is 3 or 5 && args[0] == "--stand-held")
		{
			Stand.HeldPaired(args[1], args[2], args.Length == 5 && args[3] == "--repeat" ? int.Parse(args[4]) : 3);

			return;
		}

		// `--el-terms dir...` reads the expression language's tape at a thousand terms in each directory's build, unpinned:
		// a rough figure for a bisection on a busy machine, good for an eightfold effect and for nothing finer.
		// `--el-rows dir...` is the same for terms100 and ladder, the builds of every directory read in the same rounds.
		// `--rough-examples beforeDir afterDir` reads five of the examples' entry points at each side's build in the same
		// rounds, unpinned: a rough figure, for a change confined to examples the stand has no row for.
		if (args.Length == 3 && args[0] == "--rough-examples")
		{
			Stand.RoughExamples(args[1], args[2]);

			return;
		}

		// `--fix-hot dir text|bytes seconds` reads an order over and over through one entry point of the side's FIX parser, for
		// the JIT's own account of what it made of it (DOTNET_JitStdOutFile with DOTNET_JitDisasmSummary or JitDisasm).
		if (args.Length == 4 && args[0] == "--fix-hot")
		{
			Stand.FixHot(args[1], args[2], double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture));

			return;
		}

		if (args.Length >= 2 && args[0] == "--el-rows")
		{
			Stand.ElRows(args[1..]);

			return;
		}

		if (args.Length >= 2 && args[0] == "--el-terms")
		{
			Stand.ElTerms(args[1..]);

			return;
		}

		// `--stand-held-whole beforeDir afterDir [--repeat N]`: what the whole-stream forms of FIX hold while they read.
		if (args.Length is 3 or 5 && args[0] == "--stand-held-whole")
		{
			Stand.HeldWholePaired(args[1], args[2], args.Length == 5 && args[3] == "--repeat" ? int.Parse(args[4]) : 3);

			return;
		}

		if (args.Length == 4 && args[0] == "--stand-held-whole-one")
		{
			Stand.HeldWholeOne(args[1], args[2], args[3]);

			return;
		}

		if (args.Length == 4 && args[0] == "--stand-held-one")
		{
			Stand.HeldOne(args[1], args[2], args[3]);

			return;
		}

		if (args.Length == 5 && args[0] == "--stand-paired-first")
		{
			Stand.PairedFirst(args[1], args[2], args[3], args[4]);

			return;
		}

		// `--big` is not a benchmark either: it reads one search condition at five sizes,
		// up to a few megabytes, and prints what each parse took and allocated. What it is
		// for is the shape of the curve rather than the numbers — a ratio that holds at
		// sixty-four predicates and does not at a hundred thousand is a different fact
		// about the parser than either measurement alone. See benchmarks/README.md.
		// `--feed` is not a benchmark either: it reads one feed at two sizes and prints what
		// the process held while it did. What it is for is the claim that a streamed parse
		// costs what a record costs rather than what the file does, which is a statement
		// about the difference between two runs and not about either number.
		//
		// The input is made as it is read and never held, so what is measured is the parse
		// and not somebody's ability to produce twenty gigabytes of disk. See
		// benchmarks/README.md.
		if (args.Length >= 1 && args[0] == "--feed")
		{
			var sizes = args.Length > 1
				? args.Skip(1).Select(long.Parse).ToArray()
				: [40_000_000L, 600_000_000L];

			Console.WriteLine($"{"rows",15}  {"read",10}  {"seconds",8}  {"managed peak",13}  {"working set",12}");

			foreach (var rows in sizes)
			{
				var clock = System.Diagnostics.Stopwatch.StartNew();
				var made  = new MadeFeed(rows);
				var seen  = 0L;
				var peak  = 0L;

				foreach (var part in Feed.ParseFeed(made))
				{
					seen++;

					// Sampled rather than watched: asking for it costs more than the parse
					// does at this rate, and the high-water mark is what the claim is about.
					if ((seen & 0xFFFFF) == 0)
						peak = Math.Max(peak, GC.GetTotalMemory(false));
				}

				Console.WriteLine(
					$"{seen,15:N0}  {made.Characters / 1024.0 / 1024.0 / 1024.0,7:N2} GiB  {clock.Elapsed.TotalSeconds,8:N1}  " +
					$"{peak / 1024.0 / 1024.0,9:N1} MiB  {Environment.WorkingSet / 1024.0 / 1024.0,8:N1} MiB");
			}

			return;
		}

		if (args.Length > 0 && args[0] == "--big")
		{
			foreach (var terms in new[] { 1_000, 10_000, 50_000, 100_000, 200_000 })
			{
				var text = string.Join(
					" AND ", Enumerable.Range(0, terms).Select(i => "a" + i + " = " + i));

				Console.WriteLine($"{terms:N0} predicates, {text.Length / 1024.0 / 1024.0:N2} MB of text");

				foreach (var (name, what) in new (string Name, Func<string, bool> What)[]
				{
					("tape",      static one => TapeSql.TryParseSearchCondition(one).IsSuccess),
					("immediate", static one => Sql92Parser.TryParseSearchCondition(one).IsSuccess),
				})
				{
					// Warmed, because the first parse on a thread builds the buffers it will
					// then keep, and the best of several, because a collection lands where it
					// lands.
					for (var warm = 0; warm < 3; warm++)
						what(text);

					var best   = double.MaxValue;
					var bytes  = 0L;
					var passes = 0;
					var read   = false;

					for (var round = 0; round < 5; round++)
					{
						var collected = GC.CollectionCount(0);
						var before    = GC.GetAllocatedBytesForCurrentThread();
						var watch     = System.Diagnostics.Stopwatch.StartNew();

						read = what(text);

						watch.Stop();

						if (watch.Elapsed.TotalMilliseconds >= best)
							continue;

						best   = watch.Elapsed.TotalMilliseconds;
						bytes  = GC.GetAllocatedBytesForCurrentThread() - before;
						passes = GC.CollectionCount(0) - collected;
					}

					Console.WriteLine(
						$"  {name,-10} {best,8:N1} ms  {bytes / 1024.0 / 1024.0,8:N1} MB  " +
						$"{passes,3} gen0  {(read ? "read" : "REFUSED")}");
				}
			}

			return;
		}

		// `--spin [seconds] [input] [immediate]` is not a benchmark either: it reads one SQL
		// input over and over, long enough for a profiler to attach and sample. Which input
		// is an index into SqlComparisonBenchmarks.Inputs, and `immediate` reads it by the
		// shipped parser, on the immediate carrier, instead of by the tape copy, so the two
		// profiles can be read against each other.
		if (args.Length > 0 && args[0] == "--spin")
		{
			var seconds = args.Length > 1 && int.TryParse(args[1], out var given) ? given : 20;
			var which   = args.Length > 2 && int.TryParse(args[2], out var index) ? index : 4;
			var immediately = args.Length > 3 && args[3] == "immediate";
			var text    = SqlComparisonBenchmarks.Inputs[which];
			var until   = DateTime.UtcNow.AddSeconds(seconds);
			var read    = 0;

			while (DateTime.UtcNow < until)
				for (var i = 0; i < 2000; i++)
					read += immediately ? Sql92Parser.TryParseSearchCondition(text).IsSuccess ? 1 : 0 :
					                      TapeSql.TryParseSearchCondition(text).IsSuccess ? 1 : 0;

			Console.WriteLine($"{read:N0} parses of \"{text}\"");

			return;
		}

		// `--elspin [seconds] [input] [hand|immediate]` is `--spin` for the expression
		// language: one input read over and over, long enough for a profiler to sample.
		// See ExpressionAgainst.cs for the inputs, by index.
		if (args.Length > 0 && args[0] == "--elspin")
		{
			var seconds = args.Length > 1 && int.TryParse(args[1], out var given) ? given : 20;
			var which   = args.Length > 2 && int.TryParse(args[2], out var index) ? index : 7;

			ExpressionAgainst.Spin(seconds, which, args.Length > 3 ? args[3] : "tape");

			return;
		}

		// `--depth N` is not a benchmark: it is one run that either prints `ok` or takes
		// the process with it, so that a caller can walk N up and find where nesting stops
		// being possible. See Nesting.cs.
		if (args.Length == 2 && args[0] == "--depth" && int.TryParse(args[1], out var depth))
		{
			Console.WriteLine(Nesting.Reads(depth) ? "ok" : "no match");

			return;
		}

		// `--alloc` is not a benchmark either: it asks the runtime what a parse allocates
		// and prints the answer. See Allocation.cs.
		if (args.Length == 1 && args[0] == "--alloc")
		{
			Allocation.Report();

			return;
		}

		// `--sql2023-stack` is not a benchmark either: it prints what SQL:2023's SearchCondition
		// costs a level of nesting to refuse, tape carrier beside immediate. See Sql2023Stack.cs.
		// It runs under DOTNET_TieredCompilation=0 (Sql2023Stack's remarks say why): a process
		// started without the variable runs the tool again in one with it; a caller who sets it
		// gets what was set, and the first line says which.
		if (args.Length == 1 && args[0] == "--sql2023-stack")
		{
			if (Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") is not { Length: > 0 } tiering)
			{
				Environment.ExitCode = Again(args, "DOTNET_TieredCompilation", "0");

				return;
			}

			Console.WriteLine($"DOTNET_TieredCompilation={tiering}{(tiering == "0" ? ": optimized code from the first call, no tier 0" : "")}.");
			Sql2023Stack.Run();

			return;
		}

		// `--hot [seconds] [input]` is not a benchmark either: it runs the URL grammar in
		// a loop long enough for a profiler to attach to and get a line-by-line breakdown
		// from. Named alone, one input is what a profile about that input has to run. See
		// HotLoop.cs.
		if (args.Length >= 1 && args[0] == "--hot")
		{
			var seconds = args.Length >= 2 && int.TryParse(args[1], out var given) ? given : 10;
			var which   = args.Length >= 3 ? args[2] : "both";

			HotLoop.Run(seconds, which);

			return;
		}

		// `--slope [parses]` is not a benchmark either, and is the one that answers "why":
		// one shape of predicate at two lengths, timed in a loop per reading, with the
		// difference over the count being what one more of that shape costs. A ratio over a
		// whole input mixes a fixed cost, a shape mixture and a size; a slope is one shape.
		// Run it under DOTNET_TieredCompilation=0 — with tiering on, three hundred warm-up
		// parses still leave part of the reading at tier 0 and the rows move by half between
		// runs. See SqlSlope.cs.
		// `--ladders [parses]` is not a benchmark either: one arithmetic language written
		// twice — a rule a level, and one rule with binding powers (§4.3.1) — over the same
		// inputs, so that what climbing is worth is known before a grammar is rewritten to
		// use it. See Ladders.cs.
		// `--engine [path] [version] [shown]` puts the same corpus to SQL Server itself,
		// which is the only source here that is not somebody's reading of the language.
		// `SET PARSEONLY ON` asks it whether a statement is syntax, compiling nothing and
		// needing no schema. Four cells come out and three of them say something: the work
		// list with an authority behind it, a defect here where this reads what the engine
		// will not, and a finding about ScriptDom where it reads what the engine will not.
		// Needs a server on the machine, and says so where there is none. See Engine.cs.
		// `--standard production [file]` puts each line of a file to the ISO BNF of SQL:2023, read by
		// an Earley recognizer: the standard's authority, as `--engine` is T-SQL's. See Standard.cs
		// and StandardOracle.cs. `~production` instead writes each tree the grammar builds with
		// SqlWriter and reads it back, which is the writer's oracle.
		if (args.Length >= 2 && args[0] == "--standard")
		{
			Standard.Run(args[1], args.Length > 2 ? args[2] : null);

			return;
		}

		// `--bnf-gram [file]` writes the same BNF as a `.gram` skeleton — every production under its
		// own name — for the standard's grammar to be written from. See BnfGram.cs.
		if (args.Length >= 1 && args[0] == "--bnf-gram")
		{
			BnfGram.Run(args.Length > 1 ? args[1] : null);

			return;
		}

		// `--levels [path] [shown]` asks every compatibility level from 100 to 170 about every
		// statement and keeps the ones whose answer moves: what a level gates on a server
		// that has one parser. See CompatibilityLevels.cs.
		if (args.Length >= 1 && args[0] == "--levels")
		{
			var rest  = args.Skip(1).ToArray();
			var named = rest.Length >= 1 && (rest[0].Contains('/') || rest[0].Contains('\\'));
			var first = named ? 1 : 0;

			CompatibilityLevels.Run(
				named ? rest[0] : null,
				rest.Length > first && int.TryParse(rest[first], out var few) ? few : 2);

			return;
		}

		// `--syntax sql-docs [output]` gathers every syntax block of Microsoft's T-SQL reference
		// from a clone of MicrosoftDocs/sql-docs into the file beside TransactSql.gram. Not a
		// measurement: the specification the grammar is written from, kept where the grammar
		// is. See SyntaxBlocks.cs.
		if (args.Length >= 2 && args[0] == "--syntax")
		{
			SyntaxBlocks.Run(args[1], args.Length >= 3 ? args[2] : null);
			return;
		}

		// `--carriers [output]` is not a benchmark: it gathers what the last build with
		// `-p:DotGramReportGeneration=full` said about each grammar's carrier — which one `Auto`
		// took, and why a grammar is on the tape — into docs/carriers.md. See Carriers.cs.
		if (args.Length >= 1 && args[0] == "--carriers")
		{
			Carriers.Run(args.Length > 1 ? args[1] : null);

			return;
		}

		// `--coverage sql-docs [output]` asks the engine and this grammar about every example of
		// Microsoft's T-SQL reference, at every level, and writes up how much of each page is
		// read beside the grammar's documentation: the map of what is left of the language,
		// where `--engine` is a map of one corpus. Needs a server, as `--engine` does. See
		// Coverage.cs.
		if (args.Length >= 2 && args[0] == "--coverage")
		{
			Coverage.Run(args[1], args.Length >= 3 ? args[2] : null);
			return;
		}

		if (args.Length >= 1 && args[0] == "--engine")
		{
			var rest  = args.Skip(1).ToArray();
			var named = rest.Length >= 1 && (rest[0].Contains('/') || rest[0].Contains('\\'));
			var first = named ? 1 : 0;

			Engine.Run(
				named ? rest[0] : null,
				rest.Length > first ? rest[first] : "170",
				rest.Length > first + 1 && int.TryParse(rest[first + 1], out var few) ? few : 1);

			return;
		}

		// `--speed [path] [version] [rounds]` is the other half of the comparison `--kinds`
		// makes: not what the two parsers read but how long they take about it, over the
		// statements both of them read and round-robin so that the ratio survives a machine
		// that is not idle. Three rows, because ScriptDom's lexer and ScriptDom's tree are
		// not the same work and neither is what this grammar builds. See Speed.cs.
		// `--roundtrip [path] [version]` asks whether the tree says what the text said: the
		// original through ScriptDom's printer, and the original through this grammar, this
		// writer and then ScriptDom's printer, held against each other. See RoundTrip.cs.
		if (args.Length >= 1 && args[0] == "--roundtrip")
		{
			var rest  = args.Skip(1).ToArray();
			var named = rest.Length >= 1 && (rest[0].Contains('/') || rest[0].Contains('\\'));
			var first = named ? 1 : 0;

			RoundTrip.Run(
				named ? rest[0] : null,
				rest.Length > first ? rest[first] : "180",
				rest.Length > first + 1 ? rest[first + 1] : null,
				rest.Length > first + 2 && int.TryParse(rest[first + 2], out var shown) ? shown : 2);

			return;
		}

		// `--prepare [name] [rounds]` asks what a parse costs before it has read anything:
		// the shortest input each grammar accepts against one worth parsing, and the first
		// call of all beside them. See Preparation.cs.
		if (args.Length >= 1 && args[0] == "--prepare")
		{
			var rest = args.Skip(1).ToArray();

			Preparation.Run(rest.Length >= 1 ? rest[0] : null);

			return;
		}

		if (args.Length >= 1 && args[0] == "--speed")
		{
			var rest  = args.Skip(1).ToArray();
			var named = rest.Length >= 1 && (rest[0].Contains('/') || rest[0].Contains('\\'));
			var first = named ? 1 : 0;

			Speed.Run(
				named ? rest[0] : null,
				rest.Length > first ? rest[first] : "170",
				rest.Length > first + 1 && int.TryParse(rest[first + 1], out var many) ? many : 7);

			return;
		}

		// `--kinds [path] [version] [shown]` is the same corpus read the other way round: it
		// asks ScriptDom to split each file into statements, which is the one thing only a
		// T-SQL parser can do, and tallies what this dialect makes of each kind. What comes
		// out is a work list ordered by how often the corpus needs the thing, and a count of
		// the opposite defect — a statement read here as a query and called something else
		// there. See Kinds.cs.
		if (args.Length >= 1 && args[0] == "--kinds")
		{
			var rest  = args.Skip(1).ToArray();
			var named = rest.Length >= 1 && (rest[0].Contains('/') || rest[0].Contains('\\'));
			var first = named ? 1 : 0;

			Kinds.Run(
				named ? rest[0] : null,
				rest.Length > first ? rest[first] : "170",
				rest.Length > first + 1 && int.TryParse(rest[first + 1], out var few) ? few : 1);

			return;
		}

		// `--split [path] [version] [shown]` holds where ParseSql cuts a file into statements
		// against where ScriptDom does, which is what every other corpus count is cut by: the
		// files read whole on both sides, whether each statement begins at the same place,
		// and where this grammar stopped on the files it did not read. See Split.cs.
		if (args.Length >= 1 && args[0] == "--split")
		{
			var rest  = args.Skip(1).ToArray();
			var named = rest.Length >= 1 && (rest[0].Contains('/') || rest[0].Contains('\\'));
			var first = named ? 1 : 0;

			Split.Run(
				named ? rest[0] : null,
				rest.Length > first ? rest[first] : "170",
				rest.Length > first + 1 && int.TryParse(rest[first + 1], out var few) ? few : 2);

			return;
		}

		// `--corpus [path] [shown]` is not a benchmark at all: it reads somebody else's
		// `.sql` files, cuts the query-shaped statements out of them and says what each
		// parser makes of each, grouping the refusals by what stood where the reading
		// stopped. Every other test here was written beside the grammar it tests; this one
		// was not. Without a path it reads the copy in `tests/Corpus/ScriptDom`, which is
		// ScriptDom's own suite kept byte for byte. See Corpus.cs.
		if (args.Length >= 1 && args[0] == "--corpus-all")
		{
			Corpus.RunAll(
				args.Length >= 2 && !int.TryParse(args[1], out _) ? args[1] : null,
				args.Length > 1 && int.TryParse(args[^1], out var many) ? many : 2);

			return;
		}

		if (args.Length >= 1 && args[0] == "--corpus")
		{
			var named = args.Length >= 2 && !int.TryParse(args[1], out _);
			var at    = named ? 2 : 1;

			Corpus.Run(
				named ? args[1] : null,
				args.Length > at && int.TryParse(args[at], out var some) ? some : 2);

			return;
		}

		// `--pg-corpus <dir> [groups] [each]`: PostgreSQL's regression suite, cut as psql cuts it and read by
		// PostgreSqlParser; the four cells per file and the refusals by the statement's first words. See PgCorpus.cs.
		if (args.Length >= 2 && args[0] == "--pg-corpus")
		{
			PgCorpus.Report(
				args[1],
				args.Length >= 3 && int.TryParse(args[2], out var groups) ? groups : 12,
				args.Length >= 4 && int.TryParse(args[3], out var each) ? each : 3);

			return;
		}

		if (args.Length >= 1 && args[0] == "--ladders")
		{
			Ladders.Run(args.Length >= 2 && int.TryParse(args[1], out var over) ? over : 401);

			return;
		}

		if (args.Length >= 1 && args[0] == "--slope")
		{
			SqlSlope.Run(args.Length >= 2 && int.TryParse(args[1], out var reads) ? reads : 201);

			return;
		}

		// `--el [rounds] [iterations]` is the same for the expression language: the two
		// readings of its grammar against the hand-written parser in HandExpression.cs,
		// round-robin, after checking that all three read the same language. See
		// ExpressionAgainst.cs.
		if (args.Length >= 1 && args[0] == "--el")
		{
			var rounds     = args.Length >= 2 && int.TryParse(args[1], out var turns) ? turns : 7;
			var iterations = args.Length >= 3 && int.TryParse(args[2], out var runs)  ? runs  : 20_000;

			ExpressionAgainst.Run(rounds, iterations);

			return;
		}

		// `--elbytes [iterations]` is `--bytes` for the expression language: what one parse
		// allocates in each of the three readings. An allocation is a fact where a time is a
		// measurement, so it is the cheaper question and comes first. See
		// ExpressionAgainst.Bytes.
		if (args.Length >= 1 && args[0] == "--elbytes")
		{
			ExpressionAgainst.Bytes(args.Length >= 2 && int.TryParse(args[1], out var counted) ? counted : 2000);

			return;
		}

		// `--against [rounds] [iterations]` is not a benchmark either: it measures the URL
		// comparison round-robin instead of one method at a time, so that the ratios hold
		// on a machine that is not idle. See Against.cs.
		if (args.Length >= 1 && args[0] == "--against")
		{
			var rounds     = args.Length >= 2 && int.TryParse(args[1], out var many) ? many : 9;
			var iterations = args.Length >= 3 && int.TryParse(args[2], out var each) ? each : 200_000;

			Against.Run(rounds, iterations);

			return;
		}

		// A stand form no branch above took (a mistyped option, more arguments than the form counts) is a failure, not BenchmarkDotNet's usage with an exit code of 0.
		if (args.Length > 0 && args[0].StartsWith("--stand", StringComparison.Ordinal))
		{
			Console.Error.WriteLine($"{args[0]}: no such form of the stand with {args.Length - 1} arguments.");

			Environment.ExitCode = 2;

			return;
		}

		BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
	}
}
