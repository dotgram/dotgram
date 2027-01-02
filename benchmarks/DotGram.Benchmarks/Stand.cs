using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using DotGram.ExpressionLanguage;
using DotGram.Finance.Fix;
using DotGram.Finance.Fix.Fix44;
using DotGram.Handwritten;
using DotGram.Handwritten.Fix;
using DotGram.Sql.Standard;

using Ast = DotGram.Sql.Ast;

namespace DotGram.Benchmarks;

/// <summary>
/// Where every generated parser stands against the hand-written one it is measured by, in one
/// run: time and allocation a parse, the first call in a fresh process, what a streamed parse
/// holds, and what the generator took to write each parser (docs/internal/design/architecture-decisions.md,
/// Q7.4 and Q7.6).
/// </summary>
/// <remarks>
/// <para>
/// <c>--stand [directory]</c> writes <c>stand.md</c> and <c>stand.json</c> there, by default into
/// a directory of its own under <c>/ramdisk/build/dotgram/stand</c>, a RAM disk where losing a result
/// costs nothing. <c>--stand-compare before.json after.json</c> puts two runs side by side.
/// <c>--rebuild</c> rebuilds every grammar-hosting project first, so the generator's reports are
/// this build's rather than whatever an earlier incremental one left; left out, a row missing
/// its report is named and why, rather than the table silently coming up short.
/// </para>
/// <para>
/// Nothing is timed until both parsers of a row have answered the same (D1). The process runs
/// on the stand's processors, put there by taskset (D147), and a row of plain arithmetic
/// is timed in every round beside the parsers: two runs whose control rows differ were taken
/// on different machines, whatever the clock says. Runs are compared by their ratios to the
/// hand-written parsers, which a slower machine moves on both sides alike.
/// </para>
/// </remarks>
static partial class Stand
{
	/// <summary>
	/// One way of reading a row's input, which answers a number so that nothing it does can be
	/// optimized away.
	/// </summary>
	sealed record Reading(string Name, Func<int> Run);

	/// <summary>
	/// One input, read the hand-written way first and by every generated reading after it — or,
	/// where no hand-written parser of the format exists (the web's), by the generated one first,
	/// which is then the base every ratio is taken against.
	/// </summary>
	/// <param name="Disagreement">Null where every reading answers the same; otherwise what differs.</param>
	sealed record Workload(string Family, string Name, Reading[] Readings, Func<string?> Disagreement)
	{
		public string Id => Family + "/" + Name;
	}

	/// <summary>One round's time and, beside it, what the collector did during it.</summary>
	sealed record RoundSample(double Nanoseconds, int Gen0, int Gen1, int Gen2);

	sealed record Timed(string Reading, double Nanoseconds, double Bytes, int Warmup, RoundSample[] Rounds);

	sealed record Row(string Id, Timed[] Readings, double HandSpread, Dictionary<string, string>? Ranges = null);

	sealed record FirstCall(string Id, string Reading, double Milliseconds);

	sealed record Held(string Reading, double Kilobytes, long Fields);

	sealed record Generated(string Host, int Rules, long Bytes, double Milliseconds, DateTime Written);

	sealed record Result(
		string      Commit,
		string      Machine,
		string      Runtime,
		DateTime    Taken,
		bool        Pinned,
		double      Control,
		Row[]       Rows,
		FirstCall[] FirstCalls,
		Held[]      Streamed,
		Generated[] Generation,
		string[]    MissingGeneration,
		string?     Placement = null);

	// Picked 2026-09-18 against 7/25 (the original, most rows at 60-120% spread), 9/75 (closer
	// to clearing every row but 4x the run, over budget) and this one, which keeps the run under
	// 2x. Two rows resisted every Rounds/SampleMs combination on their own: sql/arithmetic and
	// el/interpolation, both still mid-JIT-tier-promotion at the fixed three-sample warmup this
	// used to be — see WarmUntilStable, which fixed most of it (see docs/internal/design/stand-2026-09-18.md,
	// "sql/arithmetic: open" for what tuning alone could not).
	const int Rounds   = 8;
	const int SampleMs = 40;

	static int _sink;

	// ── Running ─────────────────────────────────────────────────────────────────

	public static void Run(string? directory, bool rebuild, string? only = null, string? against = null)
	{
		var pinned = Pin();
		var root   = Root();
		var output = directory ?? DefaultDirectory();

		Directory.CreateDirectory(output);

		if (rebuild)
			Rebuild(root);

		var workloads = Agreed();

		if (only is not null)
		{
			workloads = Only(workloads, only);

			if (workloads.Length == 0)
				throw new ArgumentException($"No row has an id containing '{only}'.");
		}

		Console.WriteLine($"{workloads.Length} rows, every reading agreeing. Timing {Rounds} rounds.");

		var controls = new List<double>();
		var rows     = new List<Row>();

		foreach (var workload in workloads)
		{
			rows.Add(Measure(workload, controls));
			Console.WriteLine(Describe(rows[^1]));
		}

		var result = new Result(
			Commit(root),
			Environment.MachineName,
			System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
			DateTime.Now,
			pinned,
			Median(controls),
			[.. rows],
			only is null ? FirstCalls(workloads) : [],
			only is null ? Streamed() : [],
			only is null ? Generation(root) : [],
			only is null ? MissingGeneration(root) : [],
			_placement);

		var report = Markdown(result) + (only is null ? GenerationGate(result, root, against) : "");

		File.WriteAllText(Path.Combine(output, "stand.json"), JsonSerializer.Serialize(result, Json));
		File.WriteAllText(Path.Combine(output, "stand.md"), report);

		Console.WriteLine();
		Console.WriteLine(report);
		Console.WriteLine($"Written to {output}");
	}

	/// <summary>
	/// Every row, with its readings held to one another. Nothing is timed, so it is the check to
	/// make after writing a row and before asking anyone for a quiet machine.
	/// </summary>
	public static void Check()
	{
		Console.WriteLine($"{Agreed().Length} rows, every reading agreeing.");
	}

	/// <summary>The rows of a pair held to what they say, both sides, and to one another; nothing is timed and nothing is pinned.</summary>
	public static void PairedCheck(string beforeDir, string afterDir, string? only)
	{
		PairedFixContent(beforeDir, afterDir);
		var workloads = Only(
			PairedWorkloads(new PairedSide("before", beforeDir), new PairedSide("after", afterDir)).ToArray(),
			only);

		// Even with no filter: a side that loaded nothing would otherwise be timed as a clean pass.
		if (workloads.Length == 0)
			throw new InvalidOperationException("no rows to measure at all, which is a fault of the stand rather than of the call.");

		foreach (var workload in workloads)
			Check(workload);

		Console.WriteLine($"{workloads.Length} rows, every reading of both sides agreeing.");
	}

	/// <summary>What <see cref="GenerationGate"/> says of a result already taken, against another.</summary>
	public static void Gate(string now, string against)
	{
		Console.WriteLine(GenerationGate(JsonSerializer.Deserialize<Result>(File.ReadAllText(now), Json)!, null, against));
	}

	/// <summary>Whether a row's id contains any of the comma-separated pieces of an `--only`.</summary>
	/// <summary>The rows an <c>--only</c> keeps, refusing where it keeps none.</summary>
	/// <remarks>
	/// <para>
	/// A filter that matched nothing used to run the whole machinery over an empty set, print
	/// <b>"0 rows, every reading agreeing"</b> — which reads as a pass — and then die inside the
	/// JSON writer on a ratio of positive infinity taken over no rows at all. Both halves of that
	/// say the same thing: an empty selection is never what the caller asked for, and the run that
	/// reports it is not a run that succeeded.
	/// </para>
	/// <para>
	/// The case that found it is worth the message it prints: <c>--only web/</c> matched nothing
	/// because a paired side loads <c>DotGram.Web</c> only <c>if (File.Exists(...))</c>, and the
	/// folders had no <c>DotGram.Web.dll</c>. <b>A missing assembly silently removes a whole family</b>
	/// rather than failing, so "matched nothing" is far more often a side that was built short than
	/// a filter that was typed wrong. The message names both, and lists the families that are there.
	/// </para>
	/// </remarks>
	static Workload[] Only(Workload[] workloads, string? only)
	{
		if (only is null)
			return workloads;

		var kept = workloads.Where(one => Matches(one.Id, only)).ToArray();

		if (kept.Length == 0)
			throw new InvalidOperationException(
				$"--only '{only}' matched none of the {workloads.Length} rows, so nothing would be " +
				"measured and an empty run is not a run that passed. Either the filter names no row, or a " +
				"side is missing the assembly a whole family needs: a paired side loads DotGram.Web and the " +
				"examples only if those files are in its folder. The families present are " +
				$"{string.Join(", ", workloads.Select(one => one.Family).Distinct().OrderBy(name => name, StringComparer.Ordinal))}.");

		return kept;
	}

	static bool Matches(string id, string only)
	{
		return only.Split(',').Any(piece => id.Contains(piece, StringComparison.Ordinal));
	}

	/// <summary>
	/// Before a row is timed: each reading on its own does what the row says (a row whose name says
	/// "refused" is refused by every reading, any other is accepted by every one), and then the readings agree.
	/// The first "good" stock count was a thousand lines that both parsers refused, and nothing said so.
	/// </summary>
	static void Check(Workload workload)
	{
		// The row's own diagnosis comes with the refusal, and did not: Unasserted threw first, so a strict
		// FIX row that broke a schema rule said "a reading refuses it" and never said WHICH rule, which is the
		// one thing the layer has to say. A check of the row can itself throw on input a reading refuses, so
		// what it throws is reported rather than replacing the message that was about to be given.
		if (Unasserted(workload) is { } wrong)
			throw new InvalidOperationException($"{workload.Id}: a reading does not do what the row says.\n{wrong}{Diagnosis(workload)}");

		if (workload.Disagreement() is { } disagreement)
			throw new InvalidOperationException($"{workload.Id}: the readings disagree, so no ratio would mean anything.\n{disagreement}");
	}

	/// <summary>What the row says about itself when a reading has already failed, or nothing where it says nothing.</summary>
	static string Diagnosis(Workload workload)
	{
		try
		{
			return workload.Disagreement() is { } why ? "\n" + why : "";
		}
		catch (Exception refused)
		{
			return $"\n  and the row's own check throws on it: {refused.GetType().Name}: {refused.Message}";
		}
	}

	/// <summary>An empty input is read to nothing: the slope's first row answers zero and is still an acceptance.</summary>
	static string? Unasserted(Workload workload)
	{
		var refuses = workload.Name.Contains("refused", StringComparison.Ordinal);
		var empty   = workload.Name.Contains("slope-0", StringComparison.Ordinal);

		foreach (var reading in workload.Readings)
		{
			var accepted = reading.Run() != 0 || empty;

			if (accepted == refuses)
				return $"  the {reading.Name} reading {(accepted ? "accepts" : "refuses")} it, and the row says it {(refuses ? "refuses" : "accepts")}";
		}

		return null;
	}

	static Workload[] Agreed()
	{
		var workloads = Workloads();

		foreach (var workload in workloads)
			Check(workload);

		return workloads;
	}

	/// <summary>
	/// The child a first call is taken in: a fresh process, which reads one row once.
	/// </summary>
	public static void First(string id, string reading)
	{
		Pin();

		var workload = Array.Find(Workloads(), one => one.Id == id)
			?? throw new ArgumentException($"No row {id}.");
		var run      = Array.Find(workload.Readings, one => one.Name == reading)
			?? throw new ArgumentException($"{id} has no reading {reading}.");
		var watch    = Stopwatch.StartNew();

		_sink = run.Run();

		Console.WriteLine(watch.Elapsed.TotalMilliseconds.ToString("R", CultureInfo.InvariantCulture));
	}

	public static void Compare(string before, string after)
	{
		var a = JsonSerializer.Deserialize<Result>(File.ReadAllText(before), Json)!;
		var b = JsonSerializer.Deserialize<Result>(File.ReadAllText(after), Json)!;

		Console.WriteLine($"before {a.Commit}, {a.Taken:yyyy-MM-dd HH:mm}, control {a.Control:F1} ns");
		Console.WriteLine($"after  {b.Commit}, {b.Taken:yyyy-MM-dd HH:mm}, control {b.Control:F1} ns ({Change(a.Control, b.Control)})");
		Console.WriteLine();
		Console.WriteLine("| row | reading | before /base | after /base | change | before B | after B |");
		Console.WriteLine("| --- | --- | ---: | ---: | ---: | ---: | ---: |");

		foreach (var row in b.Rows)
		{
			var old = Array.Find(a.Rows, one => one.Id == row.Id);

			if (old is null)
				continue;

			foreach (var reading in row.Readings.Skip(1))
			{
				var was = Array.Find(old.Readings, one => one.Reading == reading.Reading);

				if (was is null)
					continue;

				var then = was.Nanoseconds / old.Readings[0].Nanoseconds;
				var now  = reading.Nanoseconds / row.Readings[0].Nanoseconds;

				Console.WriteLine(
					$"| {row.Id} | {reading.Reading} | {then:F2}x | {now:F2}x | {Change(then, now)} | {was.Bytes:F0} | {reading.Bytes:F0} |");
			}
		}
	}

	static string Change(double before, double after)
	{
		return (after / before - 1).ToString("+0.0%;-0.0%;0.0%", CultureInfo.InvariantCulture);
	}

	// ── What is read ────────────────────────────────────────────────────────────

	static Workload[] Workloads()
	{
		var order          = "8=FIX.4.4\u00019=65\u000135=D\u000111=ORDER\u000155=ABC\u000154=1\u000160=20260915-12:00:00\u000138=100\u000140=2\u000144=12.50\u000110=000\u0001";
		var orderMalformed = order.Replace("\u000140=2\u0001", "\u000140X=2\u0001");

		return
		[
			.. Fix("One",        "55=ABC\u0001", 1, regex: true),
			.. Fix("Order",      order, 11, regex: true),
			.. Fix("BinaryMany", string.Concat(Enumerable.Repeat("95=3\u000196=a\u0001b\u0001", 64)), 128),
			.. Fix("Orders128",  string.Concat(Enumerable.Repeat(order, 128)), 11 * 128, regex: true),

			// Q7.2 (expr-2d, 2026-09-18): a malformed field late in the message, not the
			// first one — the recovery rule catches it mid-message, past what already read.
			.. Fix("OrderMalformed", orderMalformed, 11, 1),

			// An order carrying RawData, read by the grammar the package is held against (tests/DotGram.Finance.Fix44):
			// its data rules are guards over their own extent, written into the field that reads them, at every block
			// and every octet of the data. The package's own reader reads data otherwise, so only this row holds them.
			.. Fix44GrammarForms("Fix44Raw10", FixRawOrder(10)),
			.. Fix44GrammarForms("Fix44Raw1000", FixRawOrder(1000)),

			// D13 (Igor, 2026-09-18): the same field repeated N times, string form only, so a
			// least-squares fit over these six points separates a parse's fixed cost from what
			// one more field adds — "initialization against a field" (performance-3f).
			//
			// A third reading, "ideal" (performance-ff, 2026-09-18): IdealFixParser, the least a
			// reader of plain text fields can do. It is an ideal, not a reference (D1), and it
			// hands anything but plain text fields to HandFixParser, so it belongs on these rows
			// alone — never on one with binary fields or errors.
			//
			// And a regular expression, twice, as "regex-lesser": the split into tag and value and
			// nothing else, so much less work than a parse that it is only a floor to look up at.
			.. FixSlopeCounts.Select(n => FixForm(
				$"slope-{n}.text",
				() => HandFixParser.Parse(FixSlopeText(n)),
				() => FixParser.ParseFields(FixSlopeText(n)),
				() => IdealFixParser.Parse(FixSlopeText(n)),
				FixSlopeText(n),
				(n, 0))),

			// The same fields read from bytes already in memory (performance-ff's C2, .bytes forms).
			.. FixSlopeCounts.Select(n => FixForm(
				$"slope-{n}.bytes",
				() => HandFixParser.Parse(FixSlopeBytes(n)),
				() => FixParser.ParseFields(FixSlopeBytes(n)),
				expected: (n, 0))),

			// And through a stream over them, the windowed form (performance-ff's buffered reader with recover).
			.. FixSlopeCounts.Select(n => FixForm(
				$"slope-{n}.stream",
				() => HandFixParser.Parse(new MemoryStream(FixSlopeBytes(n), false)),
				() => FixParser.ReadFields(new MemoryStream(FixSlopeBytes(n), false)),
				expected: (n, 0))),

			// The web's formats (architect for Igor, 2026-09-18): generated, and a regular
			// expression where one can be written honestly. Their base is the generated reading.
			.. WebWorkloads(),

			// T-SQL against ScriptDom, which is the base of these rows (architect for Igor, 2026-09-18).
			.. TsqlWorkloads(),
			Tsql("comment", SqlWithComments),

			// PostgreSQL, the generated reading as its own base: directional rows from the first slice that reads a query.
			.. PgsqlWorkloads(),

			// The public door against the generated entry it wraps, on the same statements, so that the gateway's own cost is on the record.
			.. FacadeWorkloads(),

			// A stock count, hand and generated (finance-24, for performance-ff's C2).
			.. FeedWorkloads(),

			// The FIX message layer: Parse and Build of a NewOrderSingle, generated alone.
			.. FixMessageWorkloads(),

			// The same layer of the other two versions, and a 5.0 report whose groups nest three deep.
			.. FixVersionWorkloads(),

			Expression("floor",         "(int x) => x"),
			Expression("ladder",        "(int x, int y) => (x + y) * 3 - x / 5"),
			Expression("nest7",         "(int x) => (((((((x)))))))"),
			Expression("block",         "(int x) => { x += 1; x *= 2; return x; }"),
			Expression("try",           "using System; (int n) => { int r = 0; try { r = 10 / n; } catch (DivideByZeroException e) { r = -1; } catch (Exception e) { r = -2; } r }"),
			Expression("loop",          "(int n) => { int sum = 0; for (int i = 0; i < n; i++) { sum += i; } sum }"),
			Expression("overloads",     "(int x) => System.Math.Max(x, 1)"),
			Expression("string",        "(int x) => \"a plain string literal, with no escape in it\""),
			Expression("raw",           "(int x) => \"\"\"a raw string literal, with \"quotes\" in it\"\"\""),
			Expression("raw7",          "(int x) => \"\"\"\"\"\"\"a raw string literal, with \"\"\"\"\"quotes\"\"\"\"\" in it\"\"\"\"\"\"\""),
			Expression("interpolation", "(int x) => $\"{x,5:D3} and {x + 1}\""),
			Expression("untyped",       "using System.Linq; (int[] a) => a.Select(n => n * 2).Sum()"),

			// Q7.2: refused, not merely a construct not yet handled — an incomplete
			// expression, early and late, so the fast/quiet path's cost on a refusal is on
			// the record before and after it starts skipping what an accepted reading needs.
			Expression("refused-early", "(int x) => x +"),
			Expression("refused-late",  "(int x) => x + 1 + 2 + 3 + 4 + 5 + 6 + 7 + 8 + 9 + 10 +"),

			Sql<Ast.LiteralValue, Ast.LiteralValue>("literal", "1", SqlStandardParser.TryParseValue, HandSqlStandard.TryParseValue, TapeSqlStandard.TryParseValue),
			Sql<Ast.Expression, Ast.Expression>("value1", "1", SqlStandardParser.TryParseExpression, HandSqlStandard.TryParseExpression, TapeSqlStandard.TryParseExpression),
			Sql<Ast.Expression, Ast.Expression>("arithmetic", "(a + b) * c - d / 5", SqlStandardParser.TryParseExpression, HandSqlStandard.TryParseExpression, TapeSqlStandard.TryParseExpression),
			Sql<Ast.Expression, Ast.Expression>("nest8", "((((((((a))))))))", SqlStandardParser.TryParseExpression, HandSqlStandard.TryParseExpression, TapeSqlStandard.TryParseExpression),
			Sql<Ast.Expression, Ast.Expression>("condition1", "a = 1", SqlStandardParser.TryParseSearchCondition, HandSqlStandard.TryParseSearchCondition, TapeSqlStandard.TryParseSearchCondition),
			Sql<Ast.Expression, Ast.Expression>("condition", "x = 1 AND y IS NOT NULL OR z BETWEEN 1 AND 2", SqlStandardParser.TryParseSearchCondition, HandSqlStandard.TryParseSearchCondition, TapeSqlStandard.TryParseSearchCondition),
			Sql<Ast.Statement, Ast.Statement>("select1", "SELECT a FROM t;", SqlStandardParser.TryParseStatement, HandSqlStandard.TryParseStatement, TapeSqlStandard.TryParseStatement),
			Sql<Ast.Statement, Ast.Statement>("select20", "SELECT " + string.Join(", ", Enumerable.Range(0, 20).Select(i => "a" + i)) + " FROM t WHERE a0 = 1;", SqlStandardParser.TryParseStatement, HandSqlStandard.TryParseStatement, TapeSqlStandard.TryParseStatement),
			Sql<Ast.Statement, Ast.Statement>("values", "VALUES (1);", SqlStandardParser.TryParseStatement, HandSqlStandard.TryParseStatement, TapeSqlStandard.TryParseStatement),
			Sql<Ast.Statement, Ast.Statement>("comment", SqlWithComments + ";", SqlStandardParser.TryParseStatement, HandSqlStandard.TryParseStatement, TapeSqlStandard.TryParseStatement),
			Sql<Ast.Expression, Ast.Expression>("conditions100", SqlConditions(100), SqlStandardParser.TryParseSearchCondition, HandSqlStandard.TryParseSearchCondition, TapeSqlStandard.TryParseSearchCondition),
			Sql<Ast.Expression, Ast.Expression>("conditions1000", SqlConditions(1000), SqlStandardParser.TryParseSearchCondition, HandSqlStandard.TryParseSearchCondition, TapeSqlStandard.TryParseSearchCondition),
			Sql<Ast.Statement, Ast.Statement>("statement-create", "CREATE TABLE t (a INT NOT NULL, b VARCHAR(20) DEFAULT 'x', PRIMARY KEY (a));", SqlStandardParser.TryParseStatement, HandSqlStandard.TryParseStatement, TapeSqlStandard.TryParseStatement),
			Sql<Ast.Statement[], Ast.Statement[]>("script", SqlScript, SqlStandardParser.TryParseSql, HandSqlStandard.TryParseSql, TapeSqlStandard.TryParseSql),

			// Q7.2: a select refused near its end, not at the first token — HandSqlStandard's
			// TryParse exposes no position, so agreement here is accept/refuse only (expr-2d,
			// 2026-09-18); a row where either side accepts is still a disagreement.
			SqlRefused<Ast.Statement, Ast.Statement>(
				"refused-late", "SELECT a, b, c FROM t WHERE a = 1 AND b = 2 AND c = ;", SqlStandardParser.TryParseStatement, HandSqlStandard.TryParseStatement, TapeSqlStandard.TryParseStatement),

			// SQL-92: the shipped parser (immediate) against the tape copy of the same grammar, on the rows its
			// carrier was priced on. The accepted rows and then the refusals, named so that the stand expects
			// them refused: early, at the first token the grammar cannot place; late, after a long accepted
			// prefix whose constructions the immediate carrier has already run; a stray token after a whole
			// query; a condition of a hundred predicates cut after the ninety-first's operator.
			Sql92("literal", "42", Sql92Parser.TryParseValueExpression, TapeSql.TryParseValueExpression),
			Sql92("arithmetic", Sql92Arithmetic, Sql92Parser.TryParseValueExpression, TapeSql.TryParseValueExpression),
			Sql92("condition", SqlConditions(100), Sql92Parser.TryParseSearchCondition, TapeSql.TryParseSearchCondition),
			Sql92("select1", "SELECT a FROM t", Sql92Parser.TryParseSelect, TapeSql.TryParseSelect),
			Sql92("select20", Sql92Columns(20), Sql92Parser.TryParseSelect, TapeSql.TryParseSelect),
			Sql92("join", Sql92Join, Sql92Parser.TryParseSelect, TapeSql.TryParseSelect),
			Sql92("refused-early", "SELECT a, b FROM", Sql92Parser.TryParseSelect, TapeSql.TryParseSelect),
			Sql92("refused-late", "SELECT a, b, c FROM t WHERE a = 1 AND b = 2 AND c = ", Sql92Parser.TryParseSelect, TapeSql.TryParseSelect),
			Sql92("refused-stray", Sql92Join + " )", Sql92Parser.TryParseSelect, TapeSql.TryParseSelect),
			Sql92("refused-cut90", SqlConditions(90) + " AND a90 =", Sql92Parser.TryParseSearchCondition, TapeSql.TryParseSearchCondition),
		];
	}

	/// <summary>A join as people write one, for the SQL-92 rows: two tables, a condition on each, an order.</summary>
	const string Sql92Join = "SELECT c.CustomerId, c.Name, o.OrderId, o.Total FROM Customers AS c INNER JOIN Orders AS o ON o.CustomerId = c.CustomerId WHERE o.Total > 100 AND c.Region = 'EU' ORDER BY o.Total DESC";

	/// <summary>Twenty copies of one arithmetic expression joined by +, for the SQL-92 rows: a long value expression and no predicate.</summary>
	static readonly string Sql92Arithmetic = string.Join(" + ", Enumerable.Repeat("a + b * (c - d) / e + f * g - h * (i + j) / k", 20));

	/// <summary>A SELECT of <paramref name="columns"/> columns from one table with one predicate, for the SQL-92 rows (no semicolon: SQL-92's Select reads none).</summary>
	static string Sql92Columns(int columns)
	{
		return "SELECT " + string.Join(", ", Enumerable.Range(0, columns).Select(static i => "a" + i)) + " FROM t WHERE a0 = 1";
	}

	/// <summary>The field counts D13's slope rows fit a line over.</summary>
	/// <summary>
	/// A query with a line comment after each part, the comments long enough to be most of the text:
	/// what a lexer's search for the end of a comment, or a loop over its characters, is timed on.
	/// </summary>
	const string SqlWithComments =
		"SELECT a, -- the first column, which carries the name of the customer and is read on every row of the report below\n" +
		"b, -- the second column, which carries the total of the order the customer placed last, in the currency of the ledger\n" +
		"c\n" +
		"FROM t -- the table of orders, one row for each order line and one for each shipment made against the line\n" +
		"WHERE a = 1 -- only the orders of the year still open in the ledger, and none that were cancelled after they shipped";

	/// <summary>A text of three statements, each ended by its semicolon: what <c>ParseSql</c> is timed on.</summary>
	const string SqlScript = "SELECT a, b FROM t WHERE a = 1; INSERT INTO t (a, b) VALUES (1, 'x'); UPDATE t SET b = 'y' WHERE a = 1;";

	/// <summary>
	/// A search condition of <paramref name="predicates"/> predicates joined by AND: the input on which the
	/// SQL:2023 parser was quadratic in time and in allocation (164 MB a call at a thousand), which no row
	/// of the stand held enough of a list to show.
	/// </summary>
	static string SqlConditions(int predicates)
	{
		return string.Join(" AND ", Enumerable.Range(0, predicates).Select(static i => "a" + i + " = 1"));
	}

	static readonly int[] FixSlopeCounts = [0, 1, 2, 4, 8, 16];

	static byte[] FixSlopeBytes(int fields)
	{
		return Encoding.Latin1.GetBytes(FixSlopeText(fields));
	}

	static string FixSlopeText(int fields)
	{
		return string.Concat(Enumerable.Repeat("55=ABC\u0001", fields));
	}

	/// <summary>
	/// A NewOrderSingle whose RawData (95, 96) is <paramref name="size"/> bytes, with a body length and a checksum
	/// that hold.
	/// </summary>
	static string FixRawOrder(int size)
	{
		var data = new string(Enumerable.Range(0, size).Select(static i => (char)('A' + i % 26)).ToArray());
		var body = "35=D\u000149=SENDER\u000156=TARGET\u000134=12\u000152=20260101-12:00:00.000\u000111=ORD-1\u000121=1\u000155=MSFT\u0001" +
			"54=1\u000160=20260101-12:00:00\u000138=100\u000140=2\u000144=412.25\u000159=0\u0001" +
			$"95={size}\u000196={data}\u0001" +
			"58=some free text here\u0001";
		var all  = $"8=FIX.4.4\u00019={body.Length}\u0001" + body;
		var sum  = Encoding.Latin1.GetBytes(all).Sum(static one => one) % 256;

		return all + $"10={sum:D3}\u0001";
	}

	/// <summary>One FIX input read by the FIX 4.4 grammar the package is held against, as a string and as bytes.</summary>
	static IEnumerable<Workload> Fix44GrammarForms(string name, string text)
	{
		var bytes = Encoding.Latin1.GetBytes(text);

		yield return FixForm(name + ".text", () => HandFixParser.Parse(text), () => Fix44Parser.Parse(text));
		yield return FixForm(name + ".bytes", () => HandFixParser.Parse(bytes), () => Fix44Parser.Parse(bytes));
	}

	/// <summary>
	/// One FIX input three ways: a string, bytes already in memory, and a stream read lazily.
	/// </summary>
	static IEnumerable<Workload> Fix(string name, string text, int fields, int invalid = 0, bool regex = false)
	{
		var bytes = Encoding.Latin1.GetBytes(text);

		yield return FixForm(name + ".text",
			() => HandFixParser.Parse(text),
			() => FixParser.ParseFields(text),
			regexText: regex ? text : null,
			expected: (fields, invalid));

		yield return FixForm(name + ".bytes",
			() => HandFixParser.Parse(bytes),
			() => FixParser.ParseFields(bytes),
			expected: (fields, invalid));

		yield return FixForm(name + ".stream",
			() => HandFixParser.Parse(new MemoryStream(bytes, false)),
			() => FixParser.ReadFields(new MemoryStream(bytes, false)),
			expected: (fields, invalid));
	}

	/// <summary>
	/// What the input of a FIX row says of itself, held to each reading on its own: how many fields it has and
	/// how many of them are invalid. Two readings agreeing that an input has no fields at all proved nothing.
	/// </summary>
	static string? FixNotWhatItSays(string name, (int Fields, int Invalid) expected, (string Reading, Func<IEnumerable<FixField>> Read)[] readings)
	{
		foreach (var (reading, read) in readings)
		{
			var fields  = read().ToArray();
			var invalid = fields.Count(static one => one is FixField.Invalid);

			if (fields.Length != expected.Fields || invalid != expected.Invalid)
				return $"  {name}: the {reading} reading finds {fields.Length} fields, {invalid} invalid, and the row says {expected.Fields}, {expected.Invalid}";
		}

		return null;
	}

	static Workload FixForm(
		string name,
		Func<IEnumerable<FixField>> hand,
		Func<IEnumerable<FixField>> generated,
		Func<IEnumerable<FixField>>? ideal = null,
		string? regexText = null,
		(int Fields, int Invalid)? expected = null)
	{
		var readings = new List<Reading>
		{
			new("hand", () => Count(hand())),
			new("generated", () => Count(generated())),
		};

		if (ideal is not null)
			readings.Add(new Reading("ideal", () => Count(ideal())));

		if (regexText is not null)
		{
			readings.Add(new Reading("regex-lesser", () => FixRegex(FixSplit.Interpreted.Value, regexText)));
			readings.Add(new Reading("regex-compiled-lesser", () => FixRegex(FixSplit.Compiled.Value, regexText)));
		}

		return new Workload(
			"fix",
			name,
			[.. readings],
			() => Differ(hand().Select(Describe), generated().Select(Describe))
				?? (ideal is null ? null : Differ(hand().Select(Describe), ideal().Select(Describe))?.Replace("generated", "ideal    "))
				?? (regexText is null ? null : FixRegexDisagreement(regexText, hand(), FixSplit.Compiled.Value))
				?? (expected is null ? null : FixNotWhatItSays(name, expected.Value, [("hand", hand), ("generated", generated), .. ideal is null ? Array.Empty<(string, Func<IEnumerable<FixField>>)>() : [("ideal", ideal)]])));

		static int Count(IEnumerable<FixField> fields)
		{
			var count = 0;

			foreach (var field in fields)
				count += field.Tag;

			return count;
		}

		static string Describe(FixField field)
		{
			return field is FixField.Invalid invalid
				? $"Invalid:{invalid.Position}:{invalid.Length}:{invalid.RawText}"
				: field.GetType().Name + JsonSerializer.Serialize(field, field.GetType());
		}
	}

	static readonly System.Reflection.Assembly Caller = typeof(Stand).Assembly;

	/// <summary>
	/// One expression, read by hand, on the tape and, where it can be, by the immediate carrier.
	/// </summary>
	/// <remarks>
	/// Every reading gets a state of its own, as a caller's parse would, and pays for it alike.
	/// Since performance-3f's item c (140f07e4, 2026-09-18), the immediate carrier reads an
	/// untyped lambda the way the tape does; before that it built the body ahead of its types
	/// and threw where the tape read (D3, D8), which is why <paramref name="immediate"/> still
	/// exists for a row that needs to leave it out again.
	/// </remarks>
	static Workload Expression(string name, string text, bool immediate = true)
	{
		var readings = new List<Reading>
		{
			new("hand", () => Read(HandExpression.TryParseLambda)),
			new("tape", () => TapeExpression.Reads(text, Caller) ? 1 : 0),
		};

		if (immediate)
			readings.Add(new Reading("immediate", () => ImmediateExpression.Reads(text, Caller) ? 1 : 0));

		return new Workload("el", name, [.. readings], Disagreement);

		int Read(Func<string, ExpressionParser.State, ExpressionParser.Match<System.Linq.Expressions.LambdaExpression>> read)
		{
			return read(text, new ExpressionParser.State(Caller) { Text = text }).IsSuccess ? 1 : 0;
		}

		string? Disagreement()
		{
			var hand = ExpressionCorpus.Answer(text, HandExpression.TryParseLambda, new ExpressionParser.State(Caller) { Text = text });
			var tape = TapeExpression.Answer(text, Caller);

			if (hand != tape)
				return $"  hand {hand}\n  tape {tape}";

			if (!immediate)
				return null;

			var eager = ImmediateExpression.Answer(text, Caller);

			return eager == tape ? null : $"  tape      {tape}\n  immediate {eager}";
		}
	}

	delegate bool HandRead<T>(string input, out T value);

	/// <summary>
	/// One SQL:2023 production over one input, by hand and by the generated parser, which must
	/// also accept it: a row that times two refusals says nothing about reading SQL.
	/// </summary>
	/// <param name="tape">
	/// The same entry of the grammar compiled on the tape (<c>TapeSqlStandard</c>): the carrier the
	/// shipped parser was on until 2026-10-06, kept so that the stand reads what the immediate carrier
	/// bought and costs on every row. Null where no such method exists for this entry; a row given one gets
	/// a third reading and its tree is held to the shipped parser's the same way that is held to hand's.
	/// </param>
	static Workload Sql<TGenerated, THand>(
		string name, string text, Func<string, SqlStandardParser.Match<TGenerated>> generated, HandRead<THand> hand,
		Func<string, TapeSqlStandard.Match<TGenerated>>? tape = null)
	{
		var readings = new List<Reading>
		{
			new("hand",      () => hand(text, out _) ? 1 : 0),
			new("generated", () => generated(text).IsSuccess ? 1 : 0),
		};

		if (tape is not null)
			readings.Add(new Reading("tape", () => tape(text).IsSuccess ? 1 : 0));

		return new Workload("sql", name, [.. readings], Disagreement);

		string? Disagreement()
		{
			var match = generated(text);

			if (!match.IsSuccess)
				return "  the generated parser refuses it";

			if (!hand(text, out var value))
				return "  the hand-written parser refuses it";

			var expected = Standard.Dump(match.Value);
			var actual   = Standard.Dump(value);

			if (expected != actual)
				return $"  generated {expected}\n  by hand   {actual}";

			if (tape is null)
				return null;

			var recorded = tape(text);

			if (!recorded.IsSuccess)
				return "  the tape carrier refuses it";

			var actualTape = Standard.Dump(recorded.Value);

			return actualTape == expected ? null : $"  generated {expected}\n  tape      {actualTape}";
		}
	}

	/// <summary>
	/// One SQL:2023 production over an input both sides must refuse. HandSqlStandard's
	/// <c>TryParse</c> exposes no position or diagnostic to check against (Q7.2, expr-2d,
	/// 2026-09-18), so agreement here is accept/refuse alone — a row where either side
	/// accepts is a disagreement, the same as <see cref="Sql{TGenerated, THand}"/> the other
	/// way around.
	/// </summary>
	static Workload SqlRefused<TGenerated, THand>(
		string name, string text, Func<string, SqlStandardParser.Match<TGenerated>> generated, HandRead<THand> hand,
		Func<string, TapeSqlStandard.Match<TGenerated>>? tape = null)
	{
		var readings = new List<Reading>
		{
			new("hand",      () => hand(text, out _) ? 1 : 0),
			new("generated", () => generated(text).IsSuccess ? 1 : 0),
		};

		if (tape is not null)
			readings.Add(new Reading("tape", () => tape(text).IsSuccess ? 1 : 0));

		return new Workload("sql", name, [.. readings], Disagreement);

		string? Disagreement()
		{
			var byGenerated = generated(text).IsSuccess;
			var byHand      = hand(text, out _);
			var byTape      = tape?.Invoke(text).IsSuccess ?? false;

			return byGenerated || byHand || byTape
				? $"  expected all to refuse; generated {(byGenerated ? "accepted" : "refused")}, hand {(byHand ? "accepted" : "refused")}" +
					(tape is null ? "" : $", tape {(byTape ? "accepted" : "refused")}")
				: null;
		}
	}

	/// <summary>
	/// One SQL-92 entry over an input, read by the shipped parser (carried immediately) and by the benchmarks' tape
	/// copy of the same grammar (<see cref="TapeSql"/>). SQL-92 has no hand-written parser, so the shipped reading is
	/// the base its ratios are taken against, as a web row's is. The two readings must agree: on the tree, written
	/// out, where both accept; on the position and the message where both refuse.
	/// </summary>
	static Workload Sql92<T>(string name, string text, Func<string, Sql92Parser.Match<T>> generated, Func<string, TapeSql.Match<T>> tape)
	{
		return new Workload(
			"sql92",
			name,
			[
				new Reading("generated", () => generated(text).IsSuccess ? 1 : 0),
				new Reading("tape",      () => tape(text).IsSuccess ? 1 : 0),
			],
			Disagreement);

		string? Disagreement()
		{
			var byGenerated = generated(text);
			var byTape      = tape(text);

			if (byGenerated.IsSuccess != byTape.IsSuccess)
				return $"  generated {(byGenerated.IsSuccess ? "accepted" : "refused")}, tape {(byTape.IsSuccess ? "accepted" : "refused")}";

			if (!byGenerated.IsSuccess)
				return byGenerated.Position == byTape.Position && byGenerated.Error == byTape.Error
					? null
					: $"  generated refused at {byGenerated.Position}: {byGenerated.Error}\n  tape      refused at {byTape.Position}: {byTape.Error}";

			var expected = Sql92Written(byGenerated.Value);
			var actual   = Sql92Written(byTape.Value);

			return expected == actual ? null : $"  generated {expected}\n  tape      {actual}";
		}
	}

	/// <summary>A SQL-92 tree written back as text, by the writer of the tree it is (DotGram.Sql.Ast, SqlWriter).</summary>
	static string Sql92Written<T>(T value)
	{
		return value switch
		{
			DotGram.Sql.Ast.ISqlNode node => DotGram.Sql.SqlWriter.Write(node),
			_                             => value?.ToString() ?? "null",
		};
	}

	// ── Paired: two builds, one process ─────────────────────────────────────────

	/// <summary>
	/// One build's generated parsers, loaded from its own directory into an isolated
	/// <see cref="AssemblyLoadContext"/> so two builds' same-named types can coexist in one
	/// process and be timed alternating, round-robin (2026-09-18, architect, after this
	/// caught a real regression a two-process comparison read as noise: Q7.3's Fix44 stream
	/// form). Reflection touches only the generated side; the hand-written side stays this
	/// process's own statically-referenced one, since a paired compare targets a generator
	/// change and the hand parsers do not move with it (D1).
	/// </summary>
	sealed class PairedSide
	{
		readonly Type _sql;
		readonly Type _sql92;
		readonly Type _elTape;
		readonly Type _elImmediate;
		// Each reading's own state: a type of the assembly the reading is in, which is not the package's for the
		// reading the side has in a fixture (TapeFixture, ImmediateFixture).
		readonly Type _elTapeState;
		readonly Type _elImmediateState;
		// The package's own class, whichever reading it carries: what the scanner rows read.
		readonly Type _elPackage;
		// Null where the side has no unified FixParser at all (v0.1.0: 93 per-message parsers, no
		// door to reflect on): the side then has no FIX rows, but every other family still reads
		// (finance-fo, this optionality). The `Fix`/`FixOptions`/`FixMessages` properties below are
		// the non-null accessors every FIX-reading method uses, and they throw if asked without
		// `HasFix` having been checked first -- the same contract `HasFixVersions` already carries
		// for FIX 4.2 and 5.0 SP2.
		readonly Type? _fix;
		readonly Type? _fixOptions;
		readonly Type? _fixMessages;
		readonly Type? _fixParseMode;
		readonly Type? _fixParseOptions;
		readonly Type? _fix42;
		readonly Type? _fix42Context;
		readonly Type? _fix50;
		readonly Type? _fix50Context;
		// The FIX 4.4 grammar the package is held against (tests/DotGram.Finance.Fix44), where the side carries it.
		readonly Type? _fix44Grammar;
		readonly Type? _stock;
		readonly Type? _uri;
		readonly Type _tsql;
		readonly Type? _json;
		readonly Type? _config;

		/// <summary>Whether the side was given DotGram.Benchmarks.dll, and so has the document grammar to read.</summary>
		public bool HasConfig => _config is not null;

		/// <summary>
		/// Whether the side has the other two FIX versions -- 4.2 since d0aeaeaf (2026-09-24), 5.0 SP2 since
		/// f787f18b (2026-09-25). A side older than those loses their rows rather than failing the pair: 4.4's
		/// rows are what every side has.
		/// </summary>
		public bool HasFixVersions => _fix42 is not null && _fix42Context is not null && _fix50 is not null && _fix50Context is not null;

		/// <summary>Whether the side has a unified FixParser to read at all (v0.1.0 had 93 per-message parsers instead, and none).</summary>
		public bool HasFix => _fix is not null;

		/// <summary>Whether the side carries the FIX 4.4 grammar the package is held against: sides built before it was referenced do not.</summary>
		public bool HasFix44Grammar => _fix44Grammar is not null;

		/// <summary>The unified FIX door; throws where <see cref="HasFix"/> was not asked first.</summary>
		Type Fix => _fix ?? throw new InvalidOperationException("this side has no FIX reader, and HasFix was not asked");

		/// <summary>The FIX field context/options type; throws where <see cref="HasFix"/> was not asked first.</summary>
		Type FixOptions => _fixOptions ?? throw new InvalidOperationException("this side has no FIX reader, and HasFix was not asked");

		/// <summary>The FIX message layer type; throws where <see cref="HasFix"/> was not asked first.</summary>
		Type FixMessages => _fixMessages ?? throw new InvalidOperationException("this side has no FIX reader, and HasFix was not asked");

		/// <summary>Whether the side was given DotGram.Examples, and so has a stock count to read.</summary>
		public bool HasStock => _stock is not null;

		/// <summary>The types whose thread-static pools <see cref="PoolReadout"/> reads for the rows of a family ("sql", "tsql", "el", "fix", "web").</summary>
		public Type[] PoolRoots(string family)
		{
			return family switch
			{
				"el" => [_elTape, _elImmediate],
				"tsql" => [_tsql],
				"sql92" => [_sql92],
				"fix" => _fix is null ? [] : new[] { _fix, (_fix.Assembly.GetType("DotGram.Finance.Fix.Fix44.FixGrammar") ?? _fix.Assembly.GetType("DotGram.Finance.Fix.FixGrammar")) }.OfType<Type>().ToArray(),
				"web" => new[] { _json, _uri }.OfType<Type>().ToArray(),
				_ => [_sql],
			};
		}

		/// <summary>Whether the side was given DotGram.Web, and so has URLs and JSON to read.</summary>
		public bool HasWeb => _uri is not null;

		/// <summary>"before" or "after", for a message.</summary>
		public string Name { get; }

		public PairedSide(string name, string directory)
		{
			Name = name;
			directory = Path.GetFullPath(directory);

			var alc = new AssemblyLoadContext(name, isCollectible: false);

			alc.Resolving += (context, requested) =>
			{
				var path = Path.Combine(directory, requested.Name + ".dll");

				return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
			};

			Type Load(string assembly, string type)
			{
				return Find(assembly, type) ?? throw new InvalidOperationException($"{name}: {type} not found in {assembly}");
			}

			Type? Find(string assembly, string type)
			{
				return alc.LoadFromAssemblyPath(Path.Combine(directory, assembly + ".dll")).GetType(type);
			}

			_sql         = Load("DotGram.Sql", "DotGram.Sql.Standard.SqlStandardParser");
			_sql92       = Load("DotGram.Sql", "DotGram.Sql.Standard.Sql92Parser");
			_tsql        = Load("DotGram.Sql", "DotGram.Sql.TransactSql.TransactSqlParser");
			_elPackage   = Load("DotGram.ExpressionLanguage", "DotGram.ExpressionLanguage.ExpressionParser");
			// Three layouts, each read so that "tape" and "immediate" name the same two readings on either side of a
			// pair. Since the package moved to the immediate carrier it is that reading, and the tape's is in a fixture
			// (TapeFixture). Before that the package was the tape's, and the immediate reading was in a fixture
			// (ImmediateFixture) or, earlier still, nested in the package itself. Each state is taken from the assembly
			// its reading is in, since a fixture carries every type of the language again under the same names.
			if (File.Exists(Path.Combine(directory, TapeFixture + ".dll")))
			{
				_elTape      = Load(TapeFixture, "DotGram.ExpressionLanguage.ExpressionParser+Tape");
				_elImmediate = _elPackage;
			}
			else
			{
				_elTape      = _elPackage;
				_elImmediate = File.Exists(Path.Combine(directory, ImmediateFixture + ".dll"))
					? Load(ImmediateFixture, "DotGram.ExpressionLanguage.ExpressionParser+Immediate")
					: Load("DotGram.ExpressionLanguage", "DotGram.ExpressionLanguage.ExpressionParser+Immediate");
			}

			_elTapeState      = StateOf(_elTape);
			_elImmediateState = StateOf(_elImmediate);

			Type StateOf(Type reading)
			{
				return reading.Assembly.GetType("DotGram.ExpressionLanguage.ExpressionParser+State")
					?? throw new InvalidOperationException($"{name}: DotGram.ExpressionLanguage.ExpressionParser+State not found in {reading.Assembly.GetName().Name}");
			}
			// Only a side that was given DotGram.Finance.dll at all has FIX to read: v0.1.0's FIX package predates
			// the file (93 per-message parsers, no unified door), so a pair against it built without it must not
			// even try to load it -- `Find`/`Load` above call LoadFromAssemblyPath unconditionally, and that
			// throws FileNotFoundException on a missing file, same as `Load` throws on a missing type. Guarded
			// (this optionality, finance-fo) the same way DotGram.Web and DotGram.Examples already are below: a
			// side without it has no FIX rows and every other family still reads, rather than the whole pairing
			// refusing before `--only` is even applied.
			if (File.Exists(Path.Combine(directory, "DotGram.Finance.dll")))
			{
				_fix         = Find("DotGram.Finance", "DotGram.Finance.Fix.Fix44.FixParser") ?? Find("DotGram.Finance", "DotGram.Finance.Fix.FixParser");
				// The context since 2026-09-22 (D136: the options and the schema are one value); FixFieldOptions before it.
				_fixOptions  = (Find("DotGram.Finance", "DotGram.Finance.Fix.Fix44.Fix44Context") ?? Find("DotGram.Finance", "DotGram.Finance.Fix.Fix44Context")) ?? Find("DotGram.Finance", "DotGram.Finance.Fix.Fix44.FixFieldOptions") ?? Find("DotGram.Finance", "DotGram.Finance.Fix.FixFieldOptions");
				// The message layer was its own internal class until 2026-09-23; since then its calls are the door's own, which form 4 already reads.
				_fixMessages = (Find("DotGram.Finance", "DotGram.Finance.Fix.Fix44.FixMessages") ?? Find("DotGram.Finance", "DotGram.Finance.Fix.FixMessages") ?? _fix);
				// Three forms of the FIX message layer (finance-9a, 2026-09-20): (1) FixParseMode is a parameter; (2) no mode, FixParseOptions still there and a plain overload (2d3373f6); (3) no mode and no FixParseOptions, the
				// settings are Fix44Context, an optional parameter after the first (main): the entry is found with the mode, plain, or with Fix44Context after the first parameter, in that order.
				var finance = alc.LoadFromAssemblyPath(Path.Combine(directory, "DotGram.Finance.dll"));

				_fixParseMode    = (finance.GetType("DotGram.Finance.Fix.Fix44.FixParseMode") ?? finance.GetType("DotGram.Finance.Fix.FixParseMode"));
				_fixParseOptions = (finance.GetType("DotGram.Finance.Fix.Fix44.FixParseOptions") ?? finance.GetType("DotGram.Finance.Fix.FixParseOptions"));

				// FIX 4.2 and FIX 5.0 SP2, each its own generated reader over its own schema (d0aeaeaf, f787f18b). A side
				// older than those has neither, and the rows that read them are left out of the pair.
				_fix42        = finance.GetType("DotGram.Finance.Fix.Fix42.FixParser");
				_fix42Context = finance.GetType("DotGram.Finance.Fix.Fix42.Fix42Context");
				_fix50        = finance.GetType("DotGram.Finance.Fix.Fix50.FixParser");
				_fix50Context = finance.GetType("DotGram.Finance.Fix.Fix50.Fix50Context");
			}

			_fix44Grammar = File.Exists(Path.Combine(directory, "DotGram.Finance.Fix44.dll"))
				? Find("DotGram.Finance.Fix44", "DotGram.Finance.Fix.Fix44.Fix44Parser")
				: null;

			// Only a side that was given DotGram.Web has URLs and JSON to read.
			// A side without this file loses every web row and says nothing: `--only web/` then matches no
			// row at all, which `Only` now refuses rather than reporting as a clean empty run
			// (performance-9f, 2026-09-25). Making a short side an error here rather than a silent
			// omission is the real fix and is not done: a pair of Finance alone is a legitimate pair.
			if (File.Exists(Path.Combine(directory, "DotGram.Web.dll")))
			{
				_uri  = Load("DotGram.Web", "DotGram.Web.UriReference");
				_json = Load("DotGram.Web", "DotGram.Web.JsonValue");
			}

			// Only a side that was given DotGram.Benchmarks has the document grammar (Documents.cs) to read.
			_config = File.Exists(Path.Combine(directory, "DotGram.Benchmarks.dll"))
				? Load("DotGram.Benchmarks", "DotGram.Benchmarks.Config")
				: null;

			// Only a side that was given DotGram.Examples has a stock count to read, and the file alone does
			// not say so: v0.1.0 has DotGram.Examples.dll without DotGram.Examples.Feeds.StockCountReader (added
			// later), so the type is looked up with `Find`, not the throwing `Load`, the same optionality FIX
			// and Web already have above.
			_stock = File.Exists(Path.Combine(directory, "DotGram.Examples.dll"))
				? Find("DotGram.Examples", "DotGram.Examples.Feeds.StockCountReader")
				: null;
		}

		/// <summary>
		/// This side's SQL:2023 entry, the first of <paramref name="methods"/> (names apart by <c>|</c>) it
		/// has, by reflection: an entry renamed between the two builds is read under either name.
		/// </summary>
		public Func<int> Sql(string methods, string text)
		{
			var call = SqlEntry(methods) ?? throw new InvalidOperationException($"SqlStandardParser.{methods}(string) not found");

			return () => IsSuccess(call.Invoke(null, [text])!);
		}

		/// <summary>This side's SQL-92 entry <paramref name="method"/>, by reflection: whether it read the text.</summary>
		public Func<int> Sql92(string method, string text)
		{
			var call = _sql92.GetMethod(method, [typeof(string)])
				?? throw new InvalidOperationException($"Sql92Parser.{method}(string) not found");

			return () => IsSuccess(call.Invoke(null, [text])!);
		}

		/// <summary>Whether this side has any of <paramref name="methods"/> (names apart by <c>|</c>).</summary>
		public bool HasSql(string methods)
		{
			return SqlEntry(methods) is not null;
		}

		/// <summary>The public <c>TryParse*(string)</c> entries of this side's SQL:2023 parser, for a message.</summary>
		public string SqlEntries()
		{
			return string.Join(", ", _sql.GetMethods(BindingFlags.Static | BindingFlags.Public).Where(static one => one.Name.StartsWith("TryParse", StringComparison.Ordinal) && one.GetParameters() is [{ ParameterType.Name: "String" }]).Select(static one => one.Name).Distinct().Order(StringComparer.Ordinal));
		}

		MethodInfo? SqlEntry(string methods)
		{
			return methods.Split('|').Select(method => _sql.GetMethod(method, [typeof(string)])).FirstOrDefault(static one => one is not null);
		}

		/// <summary>
		/// The quiet form of this side's SQL:2023 parser, <c>bool Try{Rule}(string, out value)</c> (expr's dba87a9e), by
		/// reflection; null where the side has none.
		/// </summary>
		public Func<int>? SqlBool(string rule, string text)
		{
			var names = rule.Split('|');
			var call = _sql.GetMethods(BindingFlags.Static | BindingFlags.Public).FirstOrDefault(one => names.Contains(one.Name)
				&& one.ReturnType == typeof(bool) && one.GetParameters() is [{ ParameterType.Name: "String" }, { IsOut: true }]);

			return call is null ? null : () => (bool)call.Invoke(null, [text, null])! ? 1 : 0;
		}

		/// <summary>The quiet form of this side's expression parser, <c>bool TryParseLambda(string, State, out value)</c>, by reflection; null where the side has none.</summary>
		public Func<int>? ElBool(string rule, string text, bool immediate)
		{
			var type      = immediate ? _elImmediate : _elTape;
			var stateType = immediate ? _elImmediateState : _elTapeState;
			var call = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(one => one.Name == rule
				&& one.ReturnType == typeof(bool) && one.GetParameters() is [{ ParameterType.Name: "String" }, var state, { IsOut: true }] && state.ParameterType == stateType);

			if (call is null)
				return null;

			var ctor = stateType.GetConstructor([typeof(Assembly)]) ?? throw new InvalidOperationException("ExpressionParser.State(Assembly) not found");
			var textProperty = stateType.GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
				?? throw new InvalidOperationException("ExpressionParser.State.Text not found");

			return () =>
			{
				var state = ctor.Invoke([typeof(Stand).Assembly]);

				textProperty.SetValue(state, text);

				return (bool)call.Invoke(null, [text, state, null])! ? 1 : 0;
			};
		}

		/// <summary>
		/// A script read a statement at a time, <c>TransactSqlParser.TryParseStatement(string, int at)</c> in a loop from the end
		/// of the last match: how many statements it read. The positional form tokenizes the whole input on every call.
		/// </summary>
		public Func<int> TsqlScript(string text)
		{
			var call = _tsql.GetMethod("TryParseStatement", [typeof(string), typeof(int)])
				?? throw new InvalidOperationException("TransactSqlParser.TryParseStatement(string, int) not found");
			PropertyInfo? success = null, position = null, length = null;

			return () =>
			{
				var at    = 0;
				var count = 0;

				while (at < text.Length)
				{
					var match = call.Invoke(null, [text, at])!;

					success  ??= match.GetType().GetProperty("IsSuccess");
					position ??= match.GetType().GetProperty("Position");
					length   ??= match.GetType().GetProperty("Length");

					if (!(bool)success!.GetValue(match)!)
						break;

					count++;
					at = Convert.ToInt32(position!.GetValue(match)) + Convert.ToInt32(length!.GetValue(match));

					while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == ';'))
						at++;
				}

				return count;
			};
		}

		/// <summary>
		/// The same script read through the bool positional form, <c>bool TryParseStatement(string input, ref int at, out Statement value)</c>:
		/// null where the side has none. <c>at</c> is moved to the end of what was read.
		/// </summary>
		public Func<int>? TsqlScriptBool(string text)
		{
			var call = _tsql.GetMethods(BindingFlags.Static | BindingFlags.Public).FirstOrDefault(one => one.Name == "TryParseStatement"
				&& one.ReturnType == typeof(bool) && one.GetParameters() is [{ ParameterType.Name: "String" }, { ParameterType.IsByRef: true, ParameterType.Name: "Int32&" }, { IsOut: true }]);

			if (call is null)
				return null;

			return () =>
			{
				var at    = 0;
				var count = 0;

				while (at < text.Length)
				{
					var arguments = new object?[] { text, at, null };

					if (!(bool)call.Invoke(null, arguments)!)
						break;

					count++;
					at = (int)arguments[1]!;

					while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == ';'))
						at++;
				}

				return count;
			};
		}

		/// <summary>Whether this side has the positional (or, with <paramref name="window"/>, the window) form of any of <paramref name="methods"/>.</summary>
		public bool HasSqlPositional(bool tsql, string methods, bool window)
		{
			Type[] parameters = window ? [typeof(string), typeof(int), typeof(int)] : [typeof(string), typeof(int)];

			return methods.Split('|').Any(one => (tsql ? _tsql : _sql).GetMethod(one, parameters) is not null);
		}

		/// <summary>
		/// The positional <c>(string, at)</c> or window <c>(string, at, length)</c> form of a rule of the SQL:2023 or the T-SQL parser, by
		/// reflection: whether it read the statement that begins at <paramref name="at"/>.
		/// </summary>
		public Func<int> SqlPositional(bool tsql, string method, string text, int at, int? length)
		{
			Type[] parameters = length is null ? [typeof(string), typeof(int)] : [typeof(string), typeof(int), typeof(int)];
			var call = method.Split('|').Select(one => (tsql ? _tsql : _sql).GetMethod(one, parameters)).FirstOrDefault(static one => one is not null)
				?? throw new InvalidOperationException($"{method}(string, int{(length is null ? "" : ", int")}) not found");
			object[] arguments = length is null ? [text, at] : [text, at, length.Value];

			return () => IsSuccess(call.Invoke(null, arguments)!);
		}

		/// <summary>
		/// The token scanner of a parser ("sql", "tsql" or "el"), looped over a text: how many tokens it found.
		/// Null where the side predates the scanner (v0.1.0: none of the three parsers had one), the same trade
		/// <see cref="SqlBool"/>/<see cref="ElBool"/>/<see cref="TsqlScriptBool"/> already make for their own later forms.
		/// </summary>
		public Func<int>? Scan(string parser, string text)
		{
			var type   = parser switch { "tsql" => _tsql, "el" => _elPackage, _ => _sql };
			var method = type.GetMethod("Scan", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

			if (method is null)
				return null;

			var scan = (ScanFunction)Delegate.CreateDelegate(typeof(ScanFunction), method);

			return () => ScanCount(scan, text);
		}

		/// <summary>
		/// A form of <c>FixMessages</c> over one strict wire message: "parse-stream" and "parse-reader" (<c>Parse(Stream | TextReader, mode, size)</c>),
		/// "read-stream" and "read-reader" (<c>ReadMessages</c>, lazy, over <paramref name="messages"/> messages), and "parse-span"
		/// (<c>Parse(ReadOnlySpan&lt;char&gt;, mode)</c>, through a dynamic method, since a span cannot be handed to <c>Invoke</c>).
		/// </summary>
		public Func<int> FixMessagesForm(string form, string wire, int messages)
		{
			var text = string.Concat(Enumerable.Repeat(wire, messages));
			var one  = Encoding.Latin1.GetBytes(wire);
			var many = Encoding.Latin1.GetBytes(text);

			if (form == "parse-span")
			{
				// Form 5: the door takes no span, so a caller holding one copies it into a string
				// first, as the span overload used to do inside; the copy is part of what is timed.
				if (Fix.GetMethod("ParseMessage", [typeof(string), FixOptions]) is { } stringDoor
					&& Fix.GetMethod("ParseMessage", [typeof(ReadOnlySpan<char>), FixOptions]) is null)
				{
					var validateCopy = FixValidate();

					return () => Checked(stringDoor.Invoke(null, [wire.AsSpan().ToString(), null]), validateCopy) is null ? 0 : 1;
				}

				var (target, spanKind) = FixMessagesEntry("Parse", [typeof(ReadOnlySpan<char>)]);
				var call           = SpanCall(target);
				var validateSpan   = spanKind == FixEntry.Mode ? null : FixValidate();

				return () => Checked(call(wire), validateSpan) is null ? 0 : 1;
			}

			var parse = form.StartsWith("parse", StringComparison.Ordinal);
			var input = form.EndsWith("stream", StringComparison.Ordinal) ? typeof(Stream) : typeof(TextReader);
			var (entry, kind) = FixMessagesEntry(parse ? "Parse" : "ReadMessages", [input, typeof(int)]);
			var strict   = kind == FixEntry.Mode ? FixStrictMode() : null;
			var validate = kind == FixEntry.Mode ? null : FixValidate();

			return () =>
			{
				var source = input == typeof(Stream) ? (object)new MemoryStream(parse ? one : many, false) : new StringReader(parse ? wire : text);
				var result = entry.Invoke(null, kind switch { FixEntry.Mode => [source, strict, 4096], FixEntry.FieldOptions => [source, null, 4096], FixEntry.Door => [source, null, FixMaxMessageLength()], FixEntry.Context => [source, null], _ => [source, 4096] });

				if (parse)
					return Checked(result, validate) is null ? 0 : 1;

				var count = 0;

				foreach (var message in (IEnumerable)result!)
				{
					Checked(message, validate);
					count++;
				}

				return count;
			};
		}

		/// <summary>
		/// A form of FIX 4.2 or FIX 5.0 SP2 over one wire: "parse-string" is the string door alone and
		/// "strict-string" is that door and then <c>Validate</c> against the version's own default schema, the two
		/// acts a session performs. One for a message read (and, in the strict form, accepted) and zero for none.
		/// </summary>
		/// <remarks>
		/// The context is passed as null so that the door takes its own default, which is what a consumer who
		/// names no schema gets; the strict form hands <c>Validate</c> the context's <c>Default</c>, since that
		/// call has no optional parameter to leave out.
		/// </remarks>
		public Func<int> FixVersionForm(string version, string form, string wire)
		{
			var parser  = version == "42" ? _fix42 : _fix50;
			var context = version == "42" ? _fix42Context : _fix50Context;

			if (parser is null || context is null)
				throw new InvalidOperationException($"this side has no FIX {version} reader, and HasFixVersions was not asked");

			var door = parser.GetMethod("ParseMessage", [typeof(string), context])
				?? throw new InvalidOperationException($"FIX {version}: ParseMessage(string, context) not found");

			if (form == "parse-string")
				return () => door.Invoke(null, [wire, null]) is null ? 0 : 1;

			var message  = parser.Assembly.GetType("DotGram.Finance.Fix.Fix" + version + ".FixMessage")
				?? throw new InvalidOperationException($"FIX {version}: FixMessage not found");
			var validate = message.GetMethod("Validate", [context])
				?? throw new InvalidOperationException($"FIX {version}: FixMessage.Validate(context) not found");
			var schema   = context.GetProperty("Default", BindingFlags.Static | BindingFlags.Public)?.GetValue(null)
				?? throw new InvalidOperationException($"FIX {version}: the context has no Default");

			return () => door.Invoke(null, [wire, null]) is { } one && Valid(validate.Invoke(one, [schema])) ? 1 : 0;
		}

		// What a side's Validate answers, in either of its shapes: whether nothing was found (the earlier one),
		// or what was, empty when nothing.
		static bool Valid(object? answer)
		{
			return answer is bool valid ? valid : answer is ICollection { Count: 0 };
		}

		/// <summary>
		/// The entry of <c>FixMessages</c> named <paramref name="name"/> taking <paramref name="plain"/>: where this side still has <c>FixParseMode</c> (before D53/D69) the one that takes
		/// the mode after its first parameter, which is what those sides always measured, and where it does not the one without it.
		/// </summary>
		(MethodInfo Method, FixEntry Kind) FixMessagesEntry(string name, Type[] plain)
		{
			Type[] Inserted(Type extra)
			{
				var one = new Type[plain.Length + 1];

				one[0] = plain[0];
				one[1] = extra;

				Array.Copy(plain, 1, one, 2, plain.Length - 1);

				return one;
			}

			if (_fixParseMode is not null && FixMessages.GetMethod(name, Inserted(_fixParseMode)) is { } withMode)
				return (withMode, FixEntry.Mode);

			// Form 4 (finance-fc, 4219b316): the public door is FixParser (ParseMessage, ReadMessage, ReadMessages), FixMessages is internal behind it. A consumer calls the door, so where the side has it the door is what is read.
			var doorName = name == "Parse" ? (plain[0] == typeof(string) || plain[0] == typeof(ReadOnlySpan<char>) ? "ParseMessage" : "ReadMessage") : name;

			if (Fix.GetMethod(doorName, Inserted(FixOptions)) is { } door)
				return (door, FixEntry.Door);

			// The length of a message is the context's, so the streaming forms of the door have no parameter for it.
			if (plain.Length == 2 && Fix.GetMethod(doorName, [plain[0], FixOptions]) is { } contextDoor)
				return (contextDoor, FixEntry.Context);

			if (FixMessages.GetMethod(name, plain) is { } direct)
				return (direct, FixEntry.Plain);

			if (FixMessages.GetMethod(name, Inserted(FixOptions)) is { } withOptions)
				return (withOptions, FixEntry.FieldOptions);

			throw new InvalidOperationException($"FixMessages.{name}({string.Join(", ", plain.Select(static one => one.Name))}) not found: not with FixParseMode (form 1), as FixParser.{doorName} with Fix44Context after the first parameter (form 4), plain (form 2), or as FixMessages with Fix44Context after the first parameter (form 3)");
		}

		/// <summary>
		/// Which overload of the message layer a side has: with the mode (strict), plain, with Fix44Context after the first parameter (passed as null) on FixMessages, or the same on FixParser (the door, ParseMessage / ReadMessage /
		/// ReadMessages), whose last parameter of the streaming forms is the length of a message, not the size of a buffer: <see cref="FixMaxMessageLength"/>.
		/// </summary>
		enum FixEntry { Mode, Plain, FieldOptions, Door, Context }

		/// <summary>FixParser.DefaultMaxMessageLength of a side that has the door: the value the streaming forms are called with, as a consumer that names none calls them.</summary>
		int FixMaxMessageLength()
		{
			return (int)Fix.GetField("DefaultMaxMessageLength", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
		}

		/// <summary>Strict, the first member of the enum: what the old sides were always asked for.</summary>
		object FixStrictMode()
		{
			return Enum.ToObject(_fixParseMode!, 0);
		}

		/// <summary>
		/// On a side with no <c>FixParseMode</c> the strict parse is gone and its schema check is <c>FixMessage.Validate()</c>: the nearest work to what the other side does in one call
		/// is the parse and then this, so that is what a row of the message layer measures there (the header of a pair says so). Null where a side has none.
		/// </summary>
		Func<object, object?>? FixValidate()
		{
			var message  = (FixMessages.Assembly.GetType("DotGram.Finance.Fix.Fix44.FixMessage") ?? FixMessages.Assembly.GetType("DotGram.Finance.Fix.FixMessage"));
			var validate = message?.GetMethod("Validate", Type.EmptyTypes);
			var parameter = System.Linq.Expressions.Expression.Parameter(typeof(object));

			if (validate is not null)
				return System.Linq.Expressions.Expression.Lambda<Func<object, object?>>(
					System.Linq.Expressions.Expression.Convert(System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Convert(parameter, message!), validate), typeof(object)),
					parameter).Compile();

			// Form 5 (2026-09-22): the schema is a context passed in, Validate(Fix44Context), and a consumer
			// that names none holds a message to Fix44Context.Default. That is what this side is asked, so
			// that a pair of form 4 against form 5 compares parse-and-check with parse-and-check.
			var context = (FixMessages.Assembly.GetType("DotGram.Finance.Fix.Fix44.Fix44Context") ?? FixMessages.Assembly.GetType("DotGram.Finance.Fix.Fix44Context"));
			var withContext = context is null ? null : message?.GetMethod("Validate", [context]);

			if (withContext is null)
				return null;

			var standard = System.Linq.Expressions.Expression.Property(null, context!.GetProperty("Default", BindingFlags.Public | BindingFlags.Static)!);

			return System.Linq.Expressions.Expression.Lambda<Func<object, object?>>(
				System.Linq.Expressions.Expression.Convert(System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Convert(parameter, message!), withContext, standard), typeof(object)),
				parameter).Compile();
		}

		static object? Checked(object? message, Func<object, object?>? validate)
		{
			if (message is not null)
				validate?.Invoke(message);

			return message;
		}

		/// <summary>FixParser.Parse(ReadOnlySpan&lt;char&gt;) of this side, through a dynamic method: how many fields it read.</summary>
		public Func<int> FixSpan(string text)
		{
			var target = Fix.GetMethod("Parse", [typeof(ReadOnlySpan<char>), FixOptions]) ?? Fix.GetMethod("ParseFields", [typeof(ReadOnlySpan<char>), FixOptions]);

			// Form 5: no span overload, so the span is copied into a string by the caller, as the
			// overload used to do inside; the copy is part of what is timed.
			if (target is null)
			{
				var door = Fix.GetMethod("ParseFields", [typeof(string), FixOptions])
					?? throw new InvalidOperationException("FixParser.Parse or ParseFields (ReadOnlySpan<char> | string, Fix44Context) not found");

				return () => ((Array)door.Invoke(null, [text.AsSpan().ToString(), null])!).Length;
			}

			var call   = SpanCall(target);

			return () => ((Array)call(text)!).Length;
		}

		/// <summary>
		/// FeedReader.TryParseFeed(TextReader) of this side (DotGram.Examples), by a compiled call: 1 where it accepted, 0 where
		/// it refused.
		/// </summary>
		public Func<int> FeedReader(string text)
		{
			var owner  = (_stock ?? throw new InvalidOperationException("The side has no DotGram.Examples.dll")).Assembly.GetType("DotGram.Examples.Feeds.FeedReader")
				?? throw new InvalidOperationException("FeedReader not found");
			var call   = owner.GetMethod("TryParseFeed", [typeof(TextReader)]) ?? throw new InvalidOperationException("FeedReader.TryParseFeed(TextReader) not found");
			var input  = System.Linq.Expressions.Expression.Parameter(typeof(string), "text");
			var reader = System.Linq.Expressions.Expression.New(typeof(StringReader).GetConstructor([typeof(string)])!, input);
			var read   = System.Linq.Expressions.Expression.Lambda<Func<string, bool>>(
				System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Call(call, reader), "IsSuccess"), input).Compile();

			return () => read(text) ? 1 : 0;
		}

		/// <summary>StreamingFeedReader.Read(TextReader) of this side (DotGram.Examples), walked: how many parts it yielded.</summary>
		public Func<int> StreamingFeed(string text)
		{
			var owner = (_stock ?? throw new InvalidOperationException("The side has no DotGram.Examples.dll")).Assembly.GetType("DotGram.Examples.Feeds.StreamingFeedReader")
				?? throw new InvalidOperationException("StreamingFeedReader not found");
			var call  = owner.GetMethod("Read", [typeof(TextReader)]) ?? throw new InvalidOperationException("StreamingFeedReader.Read(TextReader) not found");

			return () =>
			{
				var count = 0;

				foreach (var part in (IEnumerable)call.Invoke(null, [new StringReader(text)])!)
					count++;

				return count;
			};
		}

		/// <summary>A static method taking a span of chars first, as a delegate over a string: the other parameters are null, or the enum's zero.</summary>
		static Func<string, object?> SpanCall(MethodInfo target)
		{
			var asSpan  = typeof(MemoryExtensions).GetMethod(nameof(MemoryExtensions.AsSpan), [typeof(string)])!;
			var dynamic = new System.Reflection.Emit.DynamicMethod("span", typeof(object), [typeof(string)], typeof(Stand).Module, skipVisibility: true);
			var il      = dynamic.GetILGenerator();

			il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
			il.Emit(System.Reflection.Emit.OpCodes.Call, asSpan);

			foreach (var parameter in target.GetParameters().Skip(1))
			{
				if (parameter.ParameterType.IsEnum)
					il.Emit(System.Reflection.Emit.OpCodes.Ldc_I4_0);
				else
					il.Emit(System.Reflection.Emit.OpCodes.Ldnull);
			}

			il.Emit(System.Reflection.Emit.OpCodes.Call, target);

			if (target.ReturnType.IsValueType)
				il.Emit(System.Reflection.Emit.OpCodes.Box, target.ReturnType);

			il.Emit(System.Reflection.Emit.OpCodes.Ret);

			return (Func<string, object?>)dynamic.CreateDelegate(typeof(Func<string, object?>));
		}

		/// <summary>TransactSqlParser.TryParseStatement(string) of this side, by reflection: whether it read the statement.</summary>
		public Func<int> Tsql(string text)
		{
			var call = _tsql.GetMethod("TryParseStatement", [typeof(string)])
				?? throw new InvalidOperationException("TransactSqlParser.TryParseStatement(string) not found");

			return () => IsSuccess(call.Invoke(null, [text])!);
		}

		public Func<int> El(string method, string text, bool immediate)
		{
			var type      = immediate ? _elImmediate : _elTape;
			var stateType = immediate ? _elImmediateState : _elTapeState;
			var call = type.GetMethod(method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
				null, [typeof(string), stateType], null)
				?? throw new InvalidOperationException($"{type.Name}.{method}(string, State) not found");
			var ctor = stateType.GetConstructor([typeof(Assembly)])
				?? throw new InvalidOperationException("ExpressionParser.State(Assembly) not found");
			var textProperty = stateType.GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
				?? throw new InvalidOperationException("ExpressionParser.State.Text not found");

			return () =>
			{
				var state = ctor.Invoke([typeof(Stand).Assembly]);

				textProperty.SetValue(state, text);

				return IsSuccess(call.Invoke(null, [text, state])!);
			};
		}

		/// <summary>
		/// The whole-stream form of this side's FIX parser, <c>FixGrammar.ParseFields(Stream | TextReader, context)</c>, by
		/// reflection over the internal grammar class: it reads everything and returns the array.
		/// </summary>
		public Func<object, object> FixWhole(bool textReader)
		{
			var grammar = (Fix.Assembly.GetType("DotGram.Finance.Fix.Fix44.FixGrammar") ?? Fix.Assembly.GetType("DotGram.Finance.Fix.FixGrammar")) ?? throw new InvalidOperationException("FixGrammar not found");
			var context = grammar.GetNestedType("FixReading", BindingFlags.Public | BindingFlags.NonPublic) ?? grammar.GetNestedType("Fix44Context", BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidOperationException("FixGrammar.FixReading not found");
			var options = (FixOptions.GetProperty("Default", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) ?? FixOptions.GetField("Default", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
			var make    = context.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, [FixOptions]) ?? throw new InvalidOperationException("Fix44Context(Fix44Context) not found");
			var method  = grammar.GetMethod("ParseFields", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null,
				[textReader ? typeof(TextReader) : typeof(Stream), context, typeof(int?), typeof(int?)], null)
				?? throw new InvalidOperationException("FixGrammar.ParseFields(Stream | TextReader, context, int?, int?) not found");

			return input => method.Invoke(null, [input, make.Invoke([options]), null, null])!;
		}

		/// <summary>
		/// The lazy form of this side's FIX grammar over memory, <c>FixGrammar.ReadFields(string | ReadOnlyMemory&lt;byte&gt;, context)</c>
		/// (the architect and performance-ff, 2026-09-19: over a string the yield publication is run by the engine, over a stream by
		/// methods, and the one that is read more often is the slow one), by reflection over the internal grammar class. Null where
		/// the side has no such publication.
		/// </summary>
		public Func<int>? FixYieldMemory(bool memory, byte[] bytes, string text)
		{
			var grammar = (Fix.Assembly.GetType("DotGram.Finance.Fix.Fix44.FixGrammar") ?? Fix.Assembly.GetType("DotGram.Finance.Fix.FixGrammar")) ?? throw new InvalidOperationException("FixGrammar not found");
			var context = grammar.GetNestedType("FixReading", BindingFlags.Public | BindingFlags.NonPublic) ?? grammar.GetNestedType("Fix44Context", BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidOperationException("FixGrammar.FixReading not found");
			var options = (FixOptions.GetProperty("Default", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) ?? FixOptions.GetField("Default", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
			var make    = context.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, [FixOptions]) ?? throw new InvalidOperationException("Fix44Context(Fix44Context) not found");
			var method  = grammar.GetMethod("ReadFields", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null,
				[memory ? typeof(ReadOnlyMemory<byte>) : typeof(string), context], null);

			if (method is null)
				return null;

			object input = memory ? new ReadOnlyMemory<byte>(bytes) : text;

			return FixCount(() => method.Invoke(null, [input, make.Invoke([options])])!);
		}

		/// <summary>The whole-stream form (<see cref="FixWhole"/>) over the bytes or the text, its fields' tags summed as every FIX row does.</summary>
		public Func<int> FixWholeCount(bool textReader, byte[] bytes, string text)
		{
			var parse = FixWhole(textReader);

			return FixCount(() => parse(textReader ? new StringReader(text) : new MemoryStream(bytes, false)));
		}

		/// <summary><c>DotGram.Examples.{type}.{method}(string)</c> of this side, by reflection, its result left unread: 1 when it returned.</summary>
		public Func<int> Example(string type, string method, string text)
		{
			// The examples' types, and the benchmarks' own (Levels) from a side that was given DotGram.Benchmarks.dll.
			var owner = new[] { _stock, _config }.Where(static one => one is not null).SelectMany(static one => one!.Assembly.GetTypes())
				.FirstOrDefault(one => one.Name == type && one.Namespace!.StartsWith("DotGram.", StringComparison.Ordinal))
				?? throw new InvalidOperationException($"{type} not found in the side's Examples or Benchmarks");
			var call = owner.GetMethod(method, [typeof(string)])
				?? throw new InvalidOperationException($"{type}.{method}(string) not found");

			return () => call.Invoke(null, [text]) is null ? 0 : 1;
		}

		/// <summary>RecoveringFeedReader.Read(string) of this side, by reflection: how many lines it read, the ones it rejected among them.</summary>
		public Func<int> RecoveringFeed(string text)
		{
			var owner = (_stock ?? throw new InvalidOperationException("The side has no DotGram.Examples.dll")).Assembly.GetType("DotGram.Examples.Feeds.RecoveringFeedReader")
				?? throw new InvalidOperationException("RecoveringFeedReader not found");
			var call = owner.GetMethod("Read", [typeof(string)])
				?? throw new InvalidOperationException("RecoveringFeedReader.Read(string) not found");

			return () => ((System.Collections.ICollection)call.Invoke(null, [text])!).Count;
		}

		/// <summary>Config.Read(string) of this side, by reflection: how many settings it read.</summary>
		public Func<int> ConfigRead(string text)
		{
			var call = (_config ?? throw new InvalidOperationException("The side has no DotGram.Benchmarks.dll")).GetMethod("Read", [typeof(string)])
				?? throw new InvalidOperationException("Config.Read(string) not found");

			return () => ((Array)call.Invoke(null, [text])!).Length;
		}

		/// <summary>UriReference.TryParse(string, out UriReference) of this side, by reflection: whether it read the text.</summary>
		public Func<int> WebUrl(string text)
		{
			return WebTryParse(_uri, "UriReference", text);
		}

		/// <summary>
		/// The pairs of a Cookie field read by this side's RFC 6265 parser over a <see cref="TextReader"/>, by reflection: how
		/// many it handed over, or -1 where it refused. Null for a side whose parser has no such form.
		/// </summary>
		public Func<int>? WebCookiesReader(string text)
		{
			var owner = (_uri ?? throw new InvalidOperationException("The side has no DotGram.Web.dll")).Assembly.GetType("DotGram.Web.Rfc6265");
			var call  = owner?.GetMethod("ParseCookies", BindingFlags.Public | BindingFlags.Static, [typeof(TextReader)]);

			return call is null ? null : () => CookiesRead(call, text);
		}

		/// <summary>What <see cref="WebCookiesReader"/> counts, with the reading's refusal as 0, as every refused row reads.</summary>
		internal static int CookiesRead(MethodInfo call, string text)
		{
			var count = 0;

			try
			{
				foreach (var _ in (System.Collections.IEnumerable)call.Invoke(null, [new StringReader(text)])!)
					count++;
			}
			catch (FormatException)
			{
				return 0;
			}

			return count;
		}

		/// <summary>
		/// <c>DotGram.Web.{type}.{method}(string, out ...)</c> of this side, by reflection: whether it read the text.
		/// </summary>
		public Func<int> WebTry(string type, string method, string text)
		{
			var owner = (_uri ?? throw new InvalidOperationException("The side has no DotGram.Web.dll")).Assembly.GetType("DotGram.Web." + type)
				?? throw new InvalidOperationException($"DotGram.Web.{type} not found");
			var call = owner.GetMethods()
				.FirstOrDefault(one => one.Name == method && one.GetParameters() is [{ ParameterType.Name: "String" }, { IsOut: true }]);

			if (call is not null)
				return () => (bool)call.Invoke(null, [text, null])! ? 1 : 0;

			// A format with no non-throwing text form (JSON Patch): its Parse, refused when it throws.
			var parse = owner.GetMethod(method, [typeof(string)]) ?? throw new InvalidOperationException($"DotGram.Web.{type}.{method}(string) not found");

			return () =>
			{
				try
				{
					return parse.Invoke(null, [text]) is null ? 0 : 1;
				}
				catch (TargetInvocationException)
				{
					return 0;
				}
			};
		}

		/// <summary>JsonValue.TryParse(string, out JsonValue) of this side, by reflection: whether it read the text.</summary>
		public Func<int> WebJson(string text)
		{
			return WebTryParse(_json, "JsonValue", text);
		}

		static Func<int> WebTryParse(Type? type, string name, string text)
		{
			var call = (type ?? throw new InvalidOperationException("The side has no DotGram.Web.dll")).GetMethods()
				.First(one => one.Name == "TryParse" && one.GetParameters() is [{ ParameterType.Name: "String" }, { IsOut: true }])
				?? throw new InvalidOperationException($"{name}.TryParse(string, out) not found");

			return () => (bool)call.Invoke(null, [text, null])! ? 1 : 0;
		}

		/// <summary>StockCountReader.TryParseCount(string) of this side, by reflection: the match it returns.</summary>
		public Func<object> StockText(string text)
		{
			var call = (_stock ?? throw new InvalidOperationException("The side has no DotGram.Examples.dll")).GetMethod("TryParseCount", [typeof(string)])
				?? throw new InvalidOperationException("StockCountReader.TryParseCount(string) not found");

			return () => call.Invoke(null, [text])!;
		}

		/// <summary>StockCountReader.TryParseCount(TextReader, int?, int?) over a StringReader, with the buffer size given (null: the default).</summary>
		public Func<object> StockReader(string text, int? bufferSize)
		{
			var call = (_stock ?? throw new InvalidOperationException("The side has no DotGram.Examples.dll")).GetMethod("TryParseCount", [typeof(TextReader), typeof(int?), typeof(int?)])
				?? throw new InvalidOperationException("StockCountReader.TryParseCount(TextReader, int?, int?) not found");

			return () => call.Invoke(null, [new StringReader(text), bufferSize, null])!;
		}

		/// <summary>Whether a match was a success, and the total and the number of lines of what it read.</summary>
		public static (bool Ok, int Total, int Lines) StockSummary(object match)
		{
			var type = match.GetType();

			if (!(bool)type.GetProperty("IsSuccess")!.GetValue(match)!)
				return (false, 0, 0);

			var value = type.GetProperty("Value")!.GetValue(match)!;
			var lines = (System.Collections.ICollection)value.GetType().GetProperty("Lines")!.GetValue(value)!;

			return (true, (int)value.GetType().GetProperty("Total")!.GetValue(value)!, lines.Count);
		}

		/// <summary>FixMessages.Parse of a wire message, strict, by reflection: what it read, as 1.</summary>
		public Func<int> FixMessageParse(string wire)
		{
			var (call, kind) = FixMessagesEntry("Parse", [typeof(string)]);
			var strict   = kind == FixEntry.Mode ? FixStrictMode() : null;
			var validate = kind == FixEntry.Mode ? null : FixValidate();

			return () => Checked(call.Invoke(null, kind switch { FixEntry.Mode => [wire, strict], FixEntry.FieldOptions or FixEntry.Door or FixEntry.Context => [wire, null], _ => [wire] }), validate) is null ? 0 : 1;
		}

		/// <summary>FixMessages.Build over the fields this side's FixParser reads from the wire, by reflection.</summary>
		public Func<int> FixMessageBuild(string wire)
		{
			var fields = FixCall("Parse", [typeof(string), FixOptions], [wire, null]);
			var array  = typeof(Enumerable).GetMethod(nameof(Enumerable.ToArray))!.MakeGenericMethod((Fix.Assembly.GetType("DotGram.Finance.Fix.Fix44.FixField") ?? Fix.Assembly.GetType("DotGram.Finance.Fix.FixField"))!);
			var build  = Fix.GetMethod("BuildMessage", [typeof(string), array.ReturnType, FixOptions])
				?? (_fixParseOptions is null ? null : FixMessages.GetMethod("Build", [typeof(string), array.ReturnType, _fixParseOptions]))
				?? FixMessages.GetMethod("Build", [typeof(string), array.ReturnType])
				?? FixMessages.GetMethod("Build", [typeof(string), array.ReturnType, FixOptions])
				?? throw new InvalidOperationException("FixParser.BuildMessage, or FixMessages.Build(string, FixField[]) with FixParseOptions, plain, or with Fix44Context, not found");
			var withOptions = build.GetParameters().Length == 3;

			return () => build.Invoke(null, withOptions ? [wire, array.Invoke(null, [fields()]), null] : [wire, array.Invoke(null, [fields()])]) is null ? 0 : 1;
		}

		/// <summary>FixParser.ParseLog (the `|`-separated log form) of this side: "text", "bytes", or "stream" (the yield form over a stream).</summary>
		public Func<int> FixLog(string form, string text)
		{
			var bytes = Encoding.Latin1.GetBytes(text);

			// Form 3 of the message layer has no ParseLog at all: the framing is a value, Fix44Context.WithLogFraming, passed to Parse (finance-9a, 2026-09-20).
			if (Fix.GetMethod("ParseLog", [typeof(string), FixOptions]) is null && (FixOptions.GetProperty("Log", BindingFlags.Public | BindingFlags.Static) ?? FixOptions.GetProperty("WithLogFraming", BindingFlags.Public | BindingFlags.Static))?.GetValue(null) is { } log)
			{
				return form switch
				{
					"bytes"  => FixCount(FixCall("Parse", [typeof(byte[]), FixOptions], [bytes, log])),
					"stream" => FixCount(() => FixCall("Parse", [typeof(Stream), FixOptions, typeof(int), typeof(int?)], [new MemoryStream(bytes, false), log, 4096, null])()),
					_        => FixCount(FixCall("Parse", [typeof(string), FixOptions], [text, log])),
				};
			}

			return form switch
			{
				"bytes"  => FixCount(FixCall("ParseLog", [typeof(byte[]), FixOptions], [bytes, null])),
				"stream" => FixCount(() => FixCall("ParseLog", [typeof(Stream), FixOptions, typeof(int), typeof(int?)], [new MemoryStream(bytes, false), null, 4096, null])()),
				_        => FixCount(FixCall("ParseLog", [typeof(string), FixOptions], [text, null])),
			};
		}

		public Func<int> FixText(string text)
		{
			return FixCount(FixCall("Parse", [typeof(string), FixOptions], [text, null]));
		}

		public Func<int> FixBytes(byte[] bytes)
		{
			return FixCount(FixCall("Parse", [typeof(byte[]), FixOptions], [bytes, null]));
		}

		/// <summary>Fix44Parser.Parse(string) of the FIX 4.4 grammar on this side: the fields' tags summed.</summary>
		public Func<int> Fix44GrammarText(string text)
		{
			var parse = Fix44GrammarParser.GetMethod("Parse", [typeof(string)]) ?? throw new InvalidOperationException("Fix44Parser.Parse(string) not found");

			return FixCount(() => parse.Invoke(null, [text])!);
		}

		/// <summary>Fix44Parser.Parse(byte[]) of the FIX 4.4 grammar on this side: the fields' tags summed.</summary>
		public Func<int> Fix44GrammarBytes(byte[] bytes)
		{
			var parse = Fix44GrammarParser.GetMethod("Parse", [typeof(byte[])]) ?? throw new InvalidOperationException("Fix44Parser.Parse(byte[]) not found");

			return FixCount(() => parse.Invoke(null, [bytes])!);
		}

		Type Fix44GrammarParser => _fix44Grammar ?? throw new InvalidOperationException("this side has no FIX 4.4 grammar, and HasFix44Grammar was not asked");

		/// <summary>FixParser.Parse(TextReader) of this side, the yield form over a reader: the fields' tags summed.</summary>
		public IEnumerable<object> FixYieldReaderFields(TextReader input, int? maxRetained = null)
		{
			return (IEnumerable<object>)((IEnumerable)FixCall("Parse", [typeof(TextReader), FixOptions, typeof(int), typeof(int?)], [input, null, 4096, maxRetained])()).Cast<object>();
		}

		public Func<int> FixYieldReader(string text)
		{
			return FixCount(() =>
			FixCall("Parse", [typeof(TextReader), FixOptions, typeof(int), typeof(int?)], [new StringReader(text), null, 4096, null])());
		}

		/// <summary>
		/// Every field of the text read by this side's FIX parser, serialized: what it built, not how many it found (the critic, 2026-09-19).
		/// <paramref name="form"/> is "text", "bytes" or "stream".
		/// </summary>
		public string[] FixFields(string form, string text)
		{
			var bytes  = Encoding.Latin1.GetBytes(text);
			var fields = form switch
			{
				"bytes"  => FixCall("Parse", [typeof(byte[]), FixOptions], [bytes, null])(),
				"stream" => FixCall("Parse", [typeof(Stream), FixOptions, typeof(int), typeof(int?)], [new MemoryStream(bytes, false), null, 4096, null])(),
				_        => FixCall("Parse", [typeof(string), FixOptions], [text, null])(),
			};

			return [.. ((IEnumerable)fields).Cast<object>().Select(DescribeFixField)];
		}

		Func<int> FixCountPlaceholder()
		{
			return () => 0;
		}

		public Func<int> FixStream(byte[] bytes)
		{
			return FixCount(() =>
			FixCall("Parse", [typeof(Stream), FixOptions, typeof(int), typeof(int?)], [new MemoryStream(bytes, false), null, 4096, null])());
		}

		/// <summary>The stream form of this side, as the lazy sequence it returns, for a held-memory reading.</summary>
		public IEnumerable FixStreamFields(Stream stream, int? maxRetained = null)
		{
			return (IEnumerable)FixCall("Parse", [typeof(Stream), FixOptions, typeof(int), typeof(int?)], [stream, null, 4096, maxRetained])();
		}

		Func<object> FixCall(string method, Type[] parameters, object?[] arguments)
		{
			// The field readers were Parse; since finance-fc's 4219b316 they are ParseFields (memory) and ReadFields (a reader or a stream).
			var reader = parameters[0] == typeof(TextReader) || parameters[0] == typeof(Stream);
			var call   = Fix.GetMethod(method, parameters)
				?? (method == "Parse" ? Fix.GetMethod(reader ? "ReadFields" : "ParseFields", parameters) : null);

			// Since 2026-09-23 a reader's buffer and its bound are the context's, InitialBufferSize and MaxFieldLength,
			// and ReadFields takes the reader and the context alone.
			if (call is null && reader && parameters.Length == 4 && Fix.GetMethod(method == "Parse" ? "ReadFields" : method, [parameters[0], FixOptions]) is { } two)
			{
				return () =>
				{
					var context = arguments[1] is { } given
						? FixOptions.GetMethod("<Clone>$")!.Invoke(given, null)!
						: Activator.CreateInstance(FixOptions)!;

					FixOptions.GetProperty("InitialBufferSize")!.SetValue(context, arguments[2]);

					if (arguments[3] is int limit)
						FixOptions.GetProperty("MaxFieldLength")!.SetValue(context, limit);

					return two.Invoke(null, [arguments[0], context])!;
				};
			}

			if (call is null)
				throw new InvalidOperationException($"FixParser.{method} (or its successor ParseFields / ReadFields) not found for the given parameters");

			return () => call.Invoke(null, arguments)!;
		}

		/// <summary>
		/// Sums the fields' tags, the same reading <see cref="FixForm"/> takes — by reflection,
		/// since the field is this side's own <c>FixField</c>, not the process's.
		/// </summary>
		static Func<int> FixCount(Func<object> read)
		{
			PropertyInfo? tagProperty = null;

			return () =>
			{
				var count = 0;

				foreach (var field in (IEnumerable)read())
				{
					tagProperty ??= field.GetType().GetProperty("Tag") ?? throw new InvalidOperationException("FixField.Tag not found");
					count += (int)tagProperty.GetValue(field)!;
				}

				return count;
			};
		}

		static int IsSuccess(object match)
		{
			var property = match.GetType().GetProperty("IsSuccess") ?? throw new InvalidOperationException("Match<T>.IsSuccess not found");

			return (bool)property.GetValue(match)! ? 1 : 0;
		}
	}

	static bool HandAccepts(string method, string text)
	{
		var call = typeof(HandSqlStandard).GetMethod(method, BindingFlags.Static | BindingFlags.Public)
			?? throw new InvalidOperationException($"HandSqlStandard.{method} not found");

		return (bool)call.Invoke(null, [text, null])!;
	}

	/// <summary>
	/// The same rows <see cref="Workloads"/> times, read from two builds instead of one
	/// process's own — same texts (kept in both places; update together), same families.
	/// SQL's agreement drops the tree comparison <see cref="Sql{TGenerated, THand}"/> makes
	/// (an AST type from one ALC is not the AST type from another): accept/refuse against
	/// this process's own hand parser is what both sides are held to here, same as
	/// <see cref="SqlRefused{TGenerated, THand}"/> already settles for a refusal.
	/// </summary>
	static Workload[] PairedWorkloads(PairedSide before, PairedSide after)
	{
		_skipped.Clear();

		var rows = PairedRows(before, after);

		SqlRowsAllSkipped(rows);

		return rows;
	}

	static Workload[] PairedRows(PairedSide before, PairedSide after)
	{
		var order          = "8=FIX.4.4\u00019=65\u000135=D\u000111=ORDER\u000155=ABC\u000154=1\u000160=20260915-12:00:00\u000138=100\u000140=2\u000144=12.50\u000110=000\u0001";
		var orderMalformed = order.Replace("\u000140=2\u0001", "\u000140X=2\u0001");
		var binaryMany     = string.Concat(Enumerable.Repeat("95=3\u000196=a\u0001b\u0001", 64));
		var orders128      = string.Concat(Enumerable.Repeat(order, 128));

		// A side with no unified FixParser (v0.1.0: 93 per-message parsers, no door) produces no FIX rows rather
		// than refusing the whole pairing (this optionality, finance-fo): the same trade `HasStock`/`HasWeb`/
		// `HasConfig` already make for their libraries below.
		var hasFix = before.HasFix && after.HasFix;

		return
		[
			.. hasFix ? PairedFix("One", "55=ABC\u0001", before, after) : [],
			.. hasFix ? PairedFix("Order", order, before, after) : [],
			.. hasFix ? PairedFix("BinaryMany", binaryMany, before, after) : [],
			.. hasFix ? PairedFix("Orders128", orders128, before, after) : [],
			.. hasFix ? PairedFix("OrderMalformed", orderMalformed, before, after) : [],

			// D13: same rows as Workloads(), text and bytes forms.
			.. !hasFix ? [] : FixSlopeCounts.Select(n => PairedFixForm(
				$"slope-{n}.text",
				() => HandFixParser.Parse(FixSlopeText(n)),
				before.FixText(FixSlopeText(n)),
				after.FixText(FixSlopeText(n)))),

			.. !hasFix ? [] : FixSlopeCounts.Select(n => PairedFixForm(
				$"slope-{n}.bytes",
				() => HandFixParser.Parse(FixSlopeBytes(n)),
				before.FixBytes(FixSlopeBytes(n)),
				after.FixBytes(FixSlopeBytes(n)))),

			.. !hasFix ? [] : FixSlopeCounts.Select(n => PairedFixForm(
				$"slope-{n}.stream",
				() => HandFixParser.Parse(new MemoryStream(FixSlopeBytes(n), false)),
				before.FixStream(FixSlopeBytes(n)),
				after.FixStream(FixSlopeBytes(n)))),

			.. hasFix ? PairedFixMessages(before, after) : [],

			// The FIX 4.4 grammar's data rules, on a side that carries the grammar (Fix44GrammarForms).
			.. before.HasFix44Grammar && after.HasFix44Grammar ? PairedFix44Grammar("Fix44Raw10", FixRawOrder(10), before, after) : [],
			.. before.HasFix44Grammar && after.HasFix44Grammar ? PairedFix44Grammar("Fix44Raw1000", FixRawOrder(1000), before, after) : [],

			// The largest size of each linearity series, held before and after like any row: a change that makes a parser
			// superlinear shows here, in the pair of the commit that does it, and not a day later in `linearity`.
			// (The FIX rows of this family are skipped inside PairedSweeps itself where either side has no FixParser.)
			.. PairedSweeps(before, after),

			// The published forms no row read (docs/internal/design/stand-coverage-2026-09-19.md): positional and window, the token scanner, FixMessages'
			// streams, readers and lazy reading, a span, the streaming feed.
			// (PairedForms itself skips the fixmsg and fix/Order.span rows where either side has no FixParser.)
			.. PairedForms(before, after),

			// FIX's log forms: the separator is `|` between spaces, and the way opened at it is what performance-ff's 55c46da6 removes.
			.. hasFix ? PairedFixLog(before, after) : [],

			// The quiet form beside the match (expr's dba87a9e): only where the after side has it.
			.. PairedBool(before, after),
			.. PairedCliffs(before, after),

			// Nesting deep enough to pay for a cost quadratic in depth, at two depths so the exponent is
			// readable inside one run (StandNesting.cs). Nothing else here nests past seven levels.
			.. PairedNesting(before, after),
			.. PairedRetention(before, after),

			// The whole-stream forms, FixGrammar.ParseFields(Stream | TextReader): the yield form `.stream` is another driver.
			.. hasFix ? PairedWholeStreams(before, after) : [],

			// The rows of the libraries a side was not given are left out: a pair of Finance alone is a pair of FIX.
			.. (before.HasStock && after.HasStock ? PairedFeeds(before, after) : []),
			.. (before.HasStock && after.HasStock ? PairedRecovering(before, after) : []),

			.. (before.HasWeb && after.HasWeb ? PairedWeb(before, after) : []),
			.. (before.HasWeb && after.HasWeb ? PairedWebParsers(before, after) : []),

			// The document grammar of the benchmarks project: the one grammar that is neither a library's nor an example's.
			.. (before.HasConfig && after.HasConfig ? PairedConfig(before, after) : []),

			PairedExpression("floor",         "(int x) => x", before, after),
			PairedExpression("ladder",        "(int x, int y) => (x + y) * 3 - x / 5", before, after),
			PairedExpression("nest7",         "(int x) => (((((((x)))))))", before, after),
			PairedExpression("block",         "(int x) => { x += 1; x *= 2; return x; }", before, after),
			PairedExpression("try",           "using System; (int n) => { int r = 0; try { r = 10 / n; } catch (DivideByZeroException e) { r = -1; } catch (Exception e) { r = -2; } r }", before, after),
			PairedExpression("loop",          "(int n) => { int sum = 0; for (int i = 0; i < n; i++) { sum += i; } sum }", before, after),
			// The linearity family's chain, at the sizes where a walk of the log from its start shows: a term is `+ x`.
			PairedExpression("terms100",      "(int x) => x" + string.Concat(Enumerable.Repeat(" + x", 100)), before, after),
			PairedExpression("terms1000",     "(int x) => x" + string.Concat(Enumerable.Repeat(" + x", 1000)), before, after),
			PairedExpression("overloads",     "(int x) => System.Math.Max(x, 1)", before, after),
			PairedExpression("string",        "(int x) => \"a plain string literal, with no escape in it\"", before, after),
			PairedExpression("raw",           "(int x) => \"\"\"a raw string literal, with \"quotes\" in it\"\"\"", before, after),
			PairedExpression("raw7",          "(int x) => \"\"\"\"\"\"\"a raw string literal, with \"\"\"\"\"quotes\"\"\"\"\" in it\"\"\"\"\"\"\"", before, after),
			PairedExpression("interpolation", "(int x) => $\"{x,5:D3} and {x + 1}\"", before, after),
			PairedExpression("untyped",       "using System.Linq; (int[] a) => a.Select(n => n * 2).Sum()", before, after, immediate: false),
			PairedExpression("refused-early", "(int x) => x +", before, after),
			PairedExpression("refused-late",  "(int x) => x + 1 + 2 + 3 + 4 + 5 + 6 + 7 + 8 + 9 + 10 +", before, after),

			.. PairedSql("literal", "TryParseValue|TryParseLiteral", "TryParseValue", "1", before, after),
			.. PairedSql("comment", "TryParseStatement", "TryParseStatement", SqlWithComments + ";", before, after),
			.. PairedSql("conditions100", "TryParseSearchCondition", "TryParseSearchCondition", SqlConditions(100), before, after),
			.. PairedSql("conditions1000", "TryParseSearchCondition", "TryParseSearchCondition", SqlConditions(1000), before, after),
			PairedTsql("comment", SqlWithComments, before, after),

			// The ordinary statements the stand reads against ScriptDom, side against side.
			.. TsqlRows.Select(row => PairedTsql(row.Name, row.Text, before, after)),

			.. PairedSql("value1", "TryParseExpression|TryParseValueExpression", "TryParseExpression", "1", before, after),
			.. PairedSql("arithmetic", "TryParseExpression|TryParseValueExpression", "TryParseExpression", "(a + b) * c - d / 5", before, after),
			.. PairedSql("nest8", "TryParseExpression|TryParseValueExpression", "TryParseExpression", "((((((((a))))))))", before, after),
			.. PairedSql("condition1", "TryParseSearchCondition", "TryParseSearchCondition", "a = 1", before, after),
			.. PairedSql("condition", "TryParseSearchCondition", "TryParseSearchCondition", "x = 1 AND y IS NOT NULL OR z BETWEEN 1 AND 2", before, after),
			.. PairedSql("select1", "TryParseStatement|TryParseDirectSQLStatement", "TryParseStatement", "SELECT a FROM t;", before, after),
			.. PairedSql("select20", "TryParseStatement|TryParseDirectSQLStatement", "TryParseStatement", "SELECT " + string.Join(", ", Enumerable.Range(0, 20).Select(i => "a" + i)) + " FROM t WHERE a0 = 1;", before, after),
			.. PairedSql("values", "TryParseStatement|TryParseDirectSQLStatement", "TryParseStatement", "VALUES (1);", before, after),
			.. PairedSql("statement-create", "TryParseStatement|TryParseDirectSQLStatement", "TryParseStatement", "CREATE TABLE t (a INT NOT NULL, b VARCHAR(20) DEFAULT 'x', PRIMARY KEY (a));", before, after),
			.. PairedSql("script", "TryParseSql", "TryParseSql", SqlScript, before, after),
			.. PairedSql("refused-late", "TryParseStatement|TryParseDirectSQLStatement", "TryParseStatement", "SELECT a, b, c FROM t WHERE a = 1 AND b = 2 AND c = ;", before, after),

			// SQL-92, side against side, on the rows of the plain stand (Workloads): the accepted ones and the
			// refusals, early, late, stray and cut.
			PairedSql92("literal", "TryParseValueExpression", "42", before, after),
			PairedSql92("arithmetic", "TryParseValueExpression", Sql92Arithmetic, before, after),
			PairedSql92("condition", "TryParseSearchCondition", SqlConditions(100), before, after),
			PairedSql92("select1", "TryParseSelect", "SELECT a FROM t", before, after),
			PairedSql92("select20", "TryParseSelect", Sql92Columns(20), before, after),
			PairedSql92("join", "TryParseSelect", Sql92Join, before, after),
			PairedSql92("refused-early", "TryParseSelect", "SELECT a, b FROM", before, after),
			PairedSql92("refused-late", "TryParseSelect", "SELECT a, b, c FROM t WHERE a = 1 AND b = 2 AND c = ", before, after),
			PairedSql92("refused-stray", "TryParseSelect", Sql92Join + " )", before, after),
			PairedSql92("refused-cut90", "TryParseSearchCondition", SqlConditions(90) + " AND a90 =", before, after),
		];
	}

	/// <summary>
	/// A row of SQL-92, side against side: each build's shipped parser, with this process's own build of the
	/// same grammar on the tape (<see cref="TapeSql"/>) as the base the ratios are taken against, SQL-92 having
	/// no hand-written parser. The three must agree on accepting or refusing the text.
	/// </summary>
	static Workload PairedSql92(string name, string method, string text, PairedSide before, PairedSide after)
	{
		var tape = typeof(TapeSql).GetMethod(method, [typeof(string)])
			?? throw new InvalidOperationException($"TapeSql.{method}(string) not found");
		var isSuccess = tape.ReturnType.GetProperty("IsSuccess") ?? throw new InvalidOperationException("TapeSql.Match<T>.IsSuccess not found");
		var byTape   = new Func<int>(() => (bool)isSuccess.GetValue(tape.Invoke(null, [text]))! ? 1 : 0);
		var byBefore = before.Sql92(method, text);
		var byAfter  = after.Sql92(method, text);

		return new Workload(
			"sql92",
			name,
			[
				new Reading("tape",   byTape),
				new Reading("before", byBefore),
				new Reading("after",  byAfter),
			],
			() =>
			{
				var t = byTape() == 1;
				var b = byBefore() == 1;
				var a = byAfter() == 1;

				return t == b && b == a
					? null
					: $"  tape {(t ? "accepted" : "refused")}, before {(b ? "accepted" : "refused")}, after {(a ? "accepted" : "refused")}";
			});
	}

	static IEnumerable<Workload> PairedFix44Grammar(string name, string text, PairedSide before, PairedSide after)
	{
		var bytes = Encoding.Latin1.GetBytes(text);

		yield return PairedFixForm(name + ".text", () => HandFixParser.Parse(text), before.Fix44GrammarText(text), after.Fix44GrammarText(text));
		yield return PairedFixForm(name + ".bytes", () => HandFixParser.Parse(bytes), before.Fix44GrammarBytes(bytes), after.Fix44GrammarBytes(bytes));
	}

	static IEnumerable<Workload> PairedFix(string name, string text, PairedSide before, PairedSide after)
	{
		var bytes = Encoding.Latin1.GetBytes(text);

		yield return PairedFixForm(name + ".text", () => HandFixParser.Parse(text), before.FixText(text), after.FixText(text));
		yield return PairedFixForm(name + ".bytes", () => HandFixParser.Parse(bytes), before.FixBytes(bytes), after.FixBytes(bytes));
		yield return PairedFixForm(name + ".stream", () => HandFixParser.Parse(new MemoryStream(bytes, false)), before.FixStream(bytes), after.FixStream(bytes));
	}

	/// <summary>
	/// Agreement here is the fields' tags summed, not the field-by-field comparison
	/// <see cref="FixForm"/> makes — the same trade as <see cref="PairedSql"/>, for the same
	/// cross-ALC reason.
	/// </summary>
	/// <summary>
	/// The message layer's Parse and Build of a NewOrderSingle, before and after, with this tree's own
	/// FixMessages as the control where the hand parser is elsewhere. The first reading is called
	/// "hand" because the paired report's ratios are taken against it; it is not a hand-written layer.
	/// </summary>
	static IEnumerable<Workload> PairedFixMessages(PairedSide before, PairedSide after)
	{
		var wire = FixMessageWire();

		yield return PairedFixMessage("Order.parse", () => FixParser.ParseMessage(wire) is null ? 0 : 1, before.FixMessageParse(wire), after.FixMessageParse(wire));
		yield return PairedFixMessage("Order.build", () => FixParser.BuildMessage(wire, [.. FixParser.ParseFields(wire)]) is null ? 0 : 1, before.FixMessageBuild(wire), after.FixMessageBuild(wire));
	}

	static Workload PairedFixMessage(string name, Func<int> control, Func<int> before, Func<int> after)
	{
		return new Workload(
			"fixmsg",
			name,
			[new Reading("control", control), new Reading("before", before), new Reading("after", after)],
			() => control() == 1 && before() == 1 && after() == 1
				? null
				: $"  every side must read the wire: control {control()}, before {before()}, after {after()}");
	}

	static Workload PairedFixForm(string name, Func<IEnumerable<FixField>> hand, Func<int> before, Func<int> after)
	{
		return new Workload(
			"fix",
			name,
			[new Reading("hand", () => Count(hand())), new Reading("before", before), new Reading("after", after)],
			Disagreement);

		string? Disagreement()
		{
			var h = Count(hand());
			var b = before();
			var a = after();

			return h == b && b == a ? null : $"  hand {h}, before {b}, after {a}";
		}

		static int Count(IEnumerable<FixField> fields)
		{
			var count = 0;

			foreach (var field in fields)
				count += field.Tag;

			return count;
		}
	}

	static Workload PairedExpression(string name, string text, PairedSide before, PairedSide after, bool immediate = true)
	{
		var readings = new List<Reading>
		{
			new("hand",   () => HandExpression.TryParseLambda(text, new ExpressionParser.State(Caller) { Text = text }).IsSuccess ? 1 : 0),
			new("before", before.El("TryParseLambda", text, immediate: false)),
			new("after",  after.El("TryParseLambda", text, immediate: false)),
		};

		if (immediate)
		{
			readings.Add(new Reading("before-immediate", before.El("TryParseLambda", text, immediate: true)));
			readings.Add(new Reading("after-immediate",  after.El("TryParseLambda", text, immediate: true)));
		}

		return new Workload("el", name, [.. readings], Disagreement);

		string? Disagreement()
		{
			var hand = HandExpression.TryParseLambda(text, new ExpressionParser.State(Caller) { Text = text }).IsSuccess;
			var b    = before.El("TryParseLambda", text, false)() == 1;
			var a    = after.El("TryParseLambda", text, false)() == 1;

			if (hand != b || b != a)
				return $"  hand {(hand ? "accepted" : "refused")}, before {(b ? "accepted" : "refused")}, after {(a ? "accepted" : "refused")}";

			if (!immediate)
				return null;

			var bi = before.El("TryParseLambda", text, true)() == 1;
			var ai = after.El("TryParseLambda", text, true)() == 1;

			return bi == ai ? null : $"  before-immediate {(bi ? "accepted" : "refused")}, after-immediate {(ai ? "accepted" : "refused")}";
		}
	}

	/// <summary>
	/// T-SQL of two builds against each other, with ScriptDom as the control the hand parser is elsewhere.
	/// A row named as a refusal is one both sides refuse, as the stand expects of it (Unasserted).
	/// </summary>
	static Workload PairedTsql(string name, string text, PairedSide before, PairedSide after)
	{
		var expected = !name.Contains("refused", StringComparison.Ordinal);

		return new Workload(
			"tsql",
			name,
			[
				new Reading("scriptdom", () => ScriptDomAccepts(text) ? 1 : 0),
				new Reading("before", before.Tsql(text)),
				new Reading("after",  after.Tsql(text)),
			],
			() => (before.Tsql(text)() == 1) == expected && (after.Tsql(text)() == 1) == expected
				? null
				: $"  a side {(expected ? "refuses" : "accepts")} the statement");
	}

	/// <summary>
	/// A row of SQL:2023, side against side. <paramref name="method"/> names the entry, or several names
	/// apart by <c>|</c> where the entry was renamed (the first a side has is read); a side that has none of
	/// them has no such row, and the pair leaves it out, as it does a FIX row of a side without FIX, but not unseen:
	/// the row, the side and the entries that side does have are printed and written in the report, since a row
	/// left out because an entry was renamed reads the same as one that never existed. A run that would leave out
	/// every one of the SQL:2023 rows stops instead: it measured nothing of them.
	/// </summary>
	static readonly List<string> _skipped = [];

	static IEnumerable<Workload> PairedSql(string name, string method, string hand, string text, PairedSide before, PairedSide after)
	{
		foreach (var side in new[] { before, after })
		{
			if (!side.HasSql(method))
			{
				var message = $"sql/{name}: row skipped, no entry {method.Replace("|", " or ")} on the {side.Name} side, which has {side.SqlEntries()}";

				_skipped.Add(message);
				Console.Error.WriteLine(message);

				yield break;
			}
		}

		var byBefore = before.Sql(method, text);
		var byAfter  = after.Sql(method, text);

		yield return new Workload(
			"sql",
			name,
			[
				new Reading("hand",   () => HandAccepts(hand, text) ? 1 : 0),
				new Reading("before", byBefore),
				new Reading("after",  byAfter),
			],
			Disagreement);

		string? Disagreement()
		{
			var byHand = HandAccepts(hand, text);
			var b      = byBefore() == 1;
			var a      = byAfter() == 1;

			return byHand == b && b == a
				? null
				: $"  hand {(byHand ? "accepted" : "refused")}, before {(b ? "accepted" : "refused")}, after {(a ? "accepted" : "refused")}";
		}
	}

	/// <summary>
	/// Runs <see cref="PairedWorkloads"/> and writes <c>paired.md</c>: hand, before and after
	/// in one table, the same control and pinning as <c>--stand</c>. <paramref name="only"/>
	/// keeps rows whose id contains it, for a cheaper rerun of one row a full run flagged.
	/// </summary>
	public static void Paired(string beforeDir, string afterDir, string? directory, string? only = null)
	{
		var pinned = Pin();
		PairedFixContent(beforeDir, afterDir);
		var output = directory ?? DefaultDirectory();

		Directory.CreateDirectory(output);

		var before = new PairedSide("before", beforeDir);
		var after  = new PairedSide("after", afterDir);

		var workloads = Only(PairedWorkloads(before, after), only);

		// Even with no filter: a side that loaded nothing would otherwise be timed as a clean pass.
		if (workloads.Length == 0)
			throw new InvalidOperationException("no rows to measure at all, which is a fault of the stand rather than of the call.");

		foreach (var workload in workloads)
			Check(workload);

		Console.WriteLine($"{workloads.Length} rows, every reading agreeing. Timing {Rounds} rounds.");

		var controls = new List<double>();
		var rows     = new List<Row>();

		foreach (var workload in workloads)
		{
			rows.Add(Measure(workload, controls));
			Console.WriteLine(Describe(rows[^1]));
		}

		var text = PairedMarkdown(pinned, Median(controls), [.. rows], SideNote(beforeDir, afterDir));

		File.WriteAllText(Path.Combine(output, "paired.md"), text);
		File.WriteAllText(Path.Combine(output, "paired.json"), JsonSerializer.Serialize(new Taken(Median(controls), [.. rows], _placement, [.. _skipped.Distinct()]), Json));

		Console.WriteLine();
		Console.WriteLine(text);
		Console.WriteLine($"Written to {output}");
	}

	/// <summary>
	/// What the two sides of a pair are, from the <c>build.txt</c> that <c>benchmarks/Build-Side.ps1</c> writes into a side's folder (its commit and the
	/// build properties it was given): a pair of two branches of one commit differs by those properties and nothing else, and the report says so.
	/// Empty where a folder has no such file.
	/// </summary>
	/// <summary>
	/// Which form of the FIX message layer this side's DotGram.Finance is in, read from the names in the assembly's metadata strings: 1 has FixParseMode (a parameter, strict), 2 has no mode but still
	/// FixParseOptions, 3 has neither (the settings are Fix44Context, an optional parameter), 4 is 3 with the public door on FixParser (ParseMessage, ReadMessage, ReadMessages; FixMessages internal). The stand's binder asks each form what it can answer; a pair of two forms compares two readings.
	/// </summary>
	static int FixForm(string directory)
	{
		var path = Path.Combine(directory, "DotGram.Finance.dll");

		if (!File.Exists(path))
			return 0;

		var bytes = File.ReadAllBytes(path);

		return bytes.AsSpan().IndexOf("FixParseMode"u8) >= 0 ? 1 : bytes.AsSpan().IndexOf("FixParseOptions"u8) >= 0 ? 2 : bytes.AsSpan().IndexOf("TryReadMessage"u8) >= 0 ? 4 : 3;
	}

	static string FixModeNote(string beforeDir, string afterDir)
	{
		var before = FixForm(beforeDir);
		var after  = FixForm(afterDir);

		// Form 1 reads strict inside the parse; forms 2, 3 and 4 have no such parse and are read as the parse plus FixMessage.Validate(), the nearest work and not identical to it.
		return before == after ? "" : $" **The FIX message rows (fixmsg/) compare two different readings: the before side is in form {before} and the after side in form {after} of the message layer (1: FixParseMode is a parameter and the parse is strict, the schema checked inside it; 2, 3 and 4: there is no mode, and the side is read as the parse plus FixMessage.Validate(), the nearest work to what the strict parse did, and not identical to it; 4 is called through FixParser, whose streaming forms take the length of a message where the others take the size of a buffer). A difference there is the price of the move, not a speed.**";
	}
	/// <summary>
	/// The JIT's tiering modes this process ran under, as the environment set them (DOTNET_TieredCompilation, DOTNET_TieredPGO, DOTNET_TC_QuickJitForLoops, DOTNET_OSR_HitLimit, DOTNET_ReadyToRun): a report of a time names them as it names the commit,
	/// because a row measured in the quickly-compiled code and one measured in the optimized code are two different numbers (expr measured a factor of three, 2026-09-20). Unset means the runtime's default (tiered, PGO on).
	/// </summary>
	static string JitNote()
	{
		static string Setting(string name)
		{
			return Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? $"{name}={value}" : $"{name} unset";
		}

		return "JIT: " + string.Join(", ", new[] { "DOTNET_TieredCompilation", "DOTNET_TieredPGO", "DOTNET_TC_QuickJitForLoops", "DOTNET_ReadyToRun" }.Select(Setting)) + " (unset is the runtime's default: tiered compilation on, dynamic PGO on; a row is warmed to a stable reading before it is timed).";
	}

	static string SideNote(string beforeDir, string afterDir)
	{
		static string Read(string directory)
		{
			var path = Path.Combine(directory, "build.txt");

			return File.Exists(path) ? string.Join(", ", File.ReadAllLines(path).Where(static line => line.Length > 0)) : "no build.txt";
		}

		static string Line(string directory, string key)
		{
			var path = Path.Combine(directory, "build.txt");

			return File.Exists(path) ? File.ReadAllLines(path).FirstOrDefault(line => line.StartsWith(key + " ", StringComparison.Ordinal)) ?? "" : "";
		}

		var before = Read(beforeDir);
		var after  = Read(afterDir);

		if (before == "no build.txt" && after == "no build.txt")
			return (FixModeNote(beforeDir, afterDir) + ElImmediateNote(beforeDir, afterDir)).TrimStart();

		var note = $"Sides: before ({before}); after ({after}). (The check that the two emitted different code applies to two sides of one commit given different properties; its silence says nothing about two commits.)";

		// Two sides given different properties that emitted the same code are not a pair of branches: no generator read the property.
		var propertiesBefore = Line(beforeDir, "properties");
		var propertiesAfter  = Line(afterDir, "properties");

		if (propertiesBefore != propertiesAfter && Line(beforeDir, "emitted").Length > 0 && Line(beforeDir, "emitted") == Line(afterDir, "emitted"))
			note += " **THE TWO SIDES EMITTED THE SAME CODE (byte for byte, worktree paths aside) although their properties differ: the generator read none of them, and this is not a pair of two branches.**";

		return note + FixModeNote(beforeDir, afterDir) + ElImmediateNote(beforeDir, afterDir);
	}

	/// <summary>The assembly the expression language's immediate reading was read from while the package was the tape's: tests/DotGram.ExpressionLanguage.Immediate.</summary>
	const string ImmediateFixture = "DotGram.ExpressionLanguage.Immediate";

	/// <summary>The assembly the expression language's tape reading is read from since the package moved to the immediate carrier: tests/DotGram.ExpressionLanguage.Tape.</summary>
	const string TapeFixture = "DotGram.ExpressionLanguage.Tape";

	/// <summary>
	/// A pair whose two sides read one of the expression language's readings from different places: the package on one side and a
	/// fixture on the other. A fixture is an assembly of its own, with every static cache of the language again, so a reading there
	/// warms nothing the package's reading has warmed and the other way round: a cold or first-call figure of those rows is not
	/// comparable across such a pair. A warmed one is.
	/// </summary>
	static string ElImmediateNote(string beforeDir, string afterDir)
	{
		var note = "";

		foreach (var reading in new[] { "tape", "immediate" })
		{
			var before = Where(beforeDir, reading);
			var after  = Where(afterDir, reading);

			if (before != after)
				note += $" **The expression language's {reading} rows (before-{reading}, after-{reading}) read that reading from two places: the before side from {before}, the after side from {after}. Static caches are per assembly, so a cold or first-call figure of those rows is not comparable across this pair; a warmed one is.**";
		}

		return note;

		// Where a side's reading is, as PairedSide finds it.
		static string Where(string directory, string reading)
		{
			if (File.Exists(Path.Combine(directory, TapeFixture + ".dll")))
				return reading == "tape" ? TapeFixture : "the package";

			if (reading == "tape")
				return "the package";

			return File.Exists(Path.Combine(directory, ImmediateFixture + ".dll")) ? ImmediateFixture : "the package";
		}
	}

	/// <summary>The A/A of the parent for one row: the median change of its build against itself, and the range over the runs; empty where the row was not in the A/A.</summary>
	static string AaCell(Dictionary<string, Row> aa, string id, string suffix)
	{
		if (!aa.TryGetValue(id, out var row))
			return "";

		var before = row.Readings.FirstOrDefault(one => one.Reading == "before" + suffix);
		var after  = row.Readings.FirstOrDefault(one => one.Reading == "after" + suffix);

		return before is null || after is null ? "" : $"{Change(before.Nanoseconds, after.Nanoseconds)} {(row.Ranges is { } ranges && ranges.TryGetValue(suffix, out var range) ? range : "")}";
	}

	/// <summary>Stops a run in which a side lacks every entry the SQL:2023 rows read, which is a stand that does not know the side's names.</summary>
	static void SqlRowsAllSkipped(Workload[] workloads)
	{
		if (_skipped.Count > 0 && !workloads.Any(static one => one.Family == "sql" && !one.Name.Contains('.')))
			throw new InvalidOperationException("every SQL:2023 row was skipped:" + Environment.NewLine + string.Join(Environment.NewLine, _skipped));
	}

	static string PairedMarkdown(bool pinned, double control, Row[] rows, string sides = "", Dictionary<string, Row>? aa = null)
	{
		var text = new StringBuilder();

		text.AppendLine(CultureInfo.InvariantCulture, $"# Paired stand, {DateTime.Now:yyyy-MM-dd HH:mm}");
		text.AppendLine();
		text.AppendLine(CultureInfo.InvariantCulture,
			$"{Environment.MachineName}, {(pinned ? _placement : "NOT pinned")}, control {control:F1} ns.");
		text.AppendLine();
		text.AppendLine(CultureInfo.InvariantCulture, $"This binary, and the libraries it holds as the control, was built from {BinaryCommit()}. {JitNote()}");
		text.AppendLine();

		if (sides.Length > 0)
		{
			text.AppendLine(sides);
			text.AppendLine();
		}

		if (_skipped.Count > 0)
		{
			text.AppendLine("**Rows skipped, a side having no entry for them:**");
			text.AppendLine();

			foreach (var one in _skipped.Distinct())
				text.AppendLine(CultureInfo.InvariantCulture, $"- {one}");

			text.AppendLine();
		}

		if (rows.Any(static row => row.Id.EndsWith(".bool", StringComparison.Ordinal) || row.Id.Contains(".bool", StringComparison.Ordinal)))
		{
			text.AppendLine("**The rows named `.bool` compare two APIs, not two commits: `before` is the Match form of the before side and `after` the bool form of the after side (`StandBool.cs`), so their difference is the price of the Match form against the bool form. It is there in an A/A of one build and in a pair of commits that have nothing to do with it, and it is not an effect of the commit under test.**");
			text.AppendLine();
		}

		text.AppendLine("The base of a row is what every ratio is over, and its name says what it is: `hand` is a hand-written parser (`DotGram.Handwritten`), `scriptdom` is Microsoft's parser, `control` is this process's own build of the same generated parser, held constant so that the two sides are compared and nothing is claimed against a hand-written one, and `tape` is this process's own build of the same grammar on the tape (SQL-92, whose shipped parser is carried immediately and has no hand-written one).");
		text.AppendLine();
		text.AppendLine("The last two columns are what a reader a month later cannot get from a message: **the base's spread between the runs** (how much the machine's speed varied from one run to the next; a row with a large one had a disturbed run, and its medians are read with the range beside them) and the **change of each run** (the smallest and the largest, and how many of the runs were positive).");
		text.AppendLine();
		if (aa is not null)
		{
			text.AppendLine("The last column is the **A/A of the parent** taken in the same slot, on the same rows: the parent's build against itself, its median change and its range over the runs. What the stand says of a row when nothing changed; a change is read as its excess over it (D50).");
			text.AppendLine();
		}

		text.AppendLine("| row | reading | base | base ns | before ns | before/base | after ns | after/base | change | before B | after B | base spread | change over the runs |" + (aa is null ? "" : " A/A of the parent |"));
		text.AppendLine("| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |" + (aa is null ? "" : " --- |"));

		foreach (var row in rows)
		{
			var hand = row.Readings[0];

			foreach (var reading in row.Readings.Where(static one => one.Reading.StartsWith("before", StringComparison.Ordinal)))
			{
				var suffix = reading.Reading["before".Length..];
				var after  = row.Readings.First(one => one.Reading == "after" + suffix);
				var name   = row.Id.EndsWith(".bool", StringComparison.Ordinal) ? "match-vs-bool" : suffix.Length == 0 ? "generated" : suffix.TrimStart('-');
				var aaCell = aa is null ? "" : $" {AaCell(aa, row.Id, suffix)} |";

				text.AppendLine(CultureInfo.InvariantCulture,
					$"| {row.Id} | {name} | {hand.Reading} | {hand.Nanoseconds:F1} | {reading.Nanoseconds:F1} | {reading.Nanoseconds / hand.Nanoseconds:F2}x | " +
					$"{after.Nanoseconds:F1} | {after.Nanoseconds / hand.Nanoseconds:F2}x | {Change(reading.Nanoseconds, after.Nanoseconds)} | {reading.Bytes:F0} | {after.Bytes:F0} | {row.HandSpread:P0} | {(row.Ranges is { } ranges && ranges.TryGetValue(suffix, out var range) ? range : "")} |{aaCell}");
			}
		}

		return text.ToString();
	}

	static string? Differ(IEnumerable<string> hand, IEnumerable<string> generated)
	{
		var a = hand.ToArray();
		var b = generated.ToArray();

		for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
			if (a[i] != b[i])
				return $"  field {i}\n  hand      {a[i]}\n  generated {b[i]}";

		return a.Length == b.Length ? null : $"  hand read {a.Length} fields, generated {b.Length}";
	}

	// ── Timing ──────────────────────────────────────────────────────────────────

	/// <summary>
	/// Every reading of a row, warmed until stable, then timed round-robin with the order
	/// turned every round, and the control timed between rounds. A round a generation 1 or 2
	/// collection fell inside is not a reading of the parser but of the collector, so it is
	/// redone rather than kept (D4: on a few hundred iterations, one such pause dominates the
	/// round's average outright). Every round is kept, not only its median — gen0/1/2 deltas
	/// beside it — so a row that turns out bimodal (2026-09-18: sql/arithmetic, el/interpolation)
	/// is visible in the json without a second, diagnostic-only run.
	/// </summary>
	/// <summary>
	/// Which reading is taken k-th in a round: the readings rotate by one place each round, and every n rounds the order is reversed, so that over 2n rounds every reading
	/// has stood in every place the same number of times. It used to be forward in one round and reversed in the next, which for three readings (the base, before, after)
	/// puts `before` in the middle of every round and `after` at the two ends: the position of a reading was then a difference between the sides, and the A/A of one build
	/// against itself read a few percent apart (D50, 2026-09-20). Measured with an A/A of one build after the change.
	/// </summary>
	static int InRound(int round, int k, int n)
	{
		var place = (k + round % n) % n;

		return (round / n) % 2 == 0 ? place : n - 1 - place;
	}

	static Row Measure(Workload workload, List<double> controls)
	{
		var iterations = Iterations(workload.Readings[0].Run);
		var warmups    = new int[workload.Readings.Length];

		// A sample is as many calls as take SampleMs of the base reading, which a reading much slower than
		// it (the stock count's generated parser is 50-90x the hand one on a thousand lines) would take
		// seconds over, eight times a round for five runs. It takes at most four times the calls it would
		// need for a sample of its own: within 4x of the base nothing changes, beyond it the sample is a
		// few times SampleMs long and no more.
		var each = workload.Readings.Select((reading, i) => i == 0 ? iterations : Math.Min(iterations, 4 * Iterations(reading.Run))).ToArray();

		// The control is a yardstick for the machine, so it is read after the tiered JIT has
		// settled: in a run of one row the first samples were tier 0 code (138 ns against 30).
		if (controls.Count == 0)
			WarmUntilStable(Control, ControlIterations);

		for (var i = 0; i < workload.Readings.Length; i++)
			warmups[i] = WarmUntilStable(workload.Readings[i].Run);

		var taken  = workload.Readings.Select(_ => new List<RoundSample>()).ToArray();
		var redone = 0;

		// At least Rounds rounds, and a multiple of 2n so that every reading stands in every place equally (InRound).
		var rounds = (Rounds + 2 * workload.Readings.Length - 1) / (2 * workload.Readings.Length) * 2 * workload.Readings.Length;

		for (var round = 0; round < rounds; round++)
		{
			controls.Add(Time(Control, ControlIterations));

			for (var k = 0; k < workload.Readings.Length; k++)
			{
				var i = InRound(round, k, workload.Readings.Length);

				taken[i].Add(TimeSteady(workload.Readings[i].Run, each[i], ref redone));
			}
		}

		if (redone > 0)
			Console.WriteLine($"  {workload.Id}: {redone} round(s) redone after a gen1/gen2 collection");

		var hand = taken[0].Select(static one => one.Nanoseconds).ToList();

		return new Row(
			workload.Id,
			[.. workload.Readings.Select((reading, i) => new Timed(
				reading.Name, Median(taken[i].Select(static one => one.Nanoseconds).ToList()), Allocated(reading.Run),
				warmups[i], [.. taken[i]]))],
			(hand.Max() - hand.Min()) / Median(hand));
	}

	const double WarmupCapSeconds = 2.0;

	/// <summary>
	/// Warms a reading until two consecutive samples agree within 5%, capped at
	/// <see cref="WarmupCapSeconds"/> — a fixed three-sample warmup left sql/arithmetic and
	/// el/interpolation still mid-JIT-tier-promotion in some runs (2026-09-18, architect: the
	/// stand keeps re-JITting new methods as later rows start, which resets the tiering
	/// call-counting delay for whichever row is warming up). Returns how many samples that
	/// took, kept beside the row's timings.
	/// </summary>
	static int WarmUntilStable(Func<int> run, int iterations = 0)
	{
		var watch    = Stopwatch.StartNew();
		var previous = double.NaN;
		var samples  = 0;

		while (watch.Elapsed.TotalSeconds < WarmupCapSeconds)
		{
			var elapsed = Time(run, iterations > 0 ? iterations : Iterations(run));

			samples++;

			if (!double.IsNaN(previous) && Math.Abs(elapsed - previous) / ((elapsed + previous) / 2) <= 0.05)
				return samples;

			previous = elapsed;
		}

		return samples;
	}

	const int MaxRetries = 5;

	/// <summary>
	/// One round's time and what the collector did during it, redone up to
	/// <see cref="MaxRetries"/> times when a generation 1 or 2 collection ran during it — gen0
	/// is left alone: it is part of ordinary allocation cost, not the rare pause this filters
	/// out. The gen0/1/2 counts kept are the winning attempt's, not the discarded ones'.
	/// </summary>
	static RoundSample TimeSteady(Func<int> run, int iterations, ref int redone)
	{
		for (var attempt = 0; ; attempt++)
		{
			var gen0    = GC.CollectionCount(0);
			var gen1    = GC.CollectionCount(1);
			var gen2    = GC.CollectionCount(2);
			var elapsed = Time(run, iterations);
			var d0      = GC.CollectionCount(0) - gen0;
			var d1      = GC.CollectionCount(1) - gen1;
			var d2      = GC.CollectionCount(2) - gen2;

			if ((d1 == 0 && d2 == 0) || attempt == MaxRetries - 1)
				return new RoundSample(elapsed, d0, d1, d2);

			redone++;
		}
	}

	/// <summary>
	/// How many calls make a sample of <see cref="SampleMs"/> of the hand-written reading, which
	/// the generated readings then take longer over.
	/// </summary>
	static int Iterations(Func<int> run)
	{
		for (var iterations = 1; ; iterations *= 2)
		{
			var watch = Stopwatch.StartNew();

			for (var i = 0; i < iterations; i++)
				_sink += run();

			if (watch.ElapsedMilliseconds >= SampleMs || iterations >= 1 << 24)
				return iterations;
		}
	}

	static double Time(Func<int> run, int iterations)
	{
		var watch = Stopwatch.StartNew();
		var sink  = 0;

		for (var i = 0; i < iterations; i++)
			sink += run();

		watch.Stop();
		_sink += sink;

		return watch.Elapsed.TotalMilliseconds * 1e6 / iterations;
	}

	/// <summary>
	/// Warmed the same way <see cref="WarmUntilStable"/> warms the timing reading, and for the
	/// same reason: allocation itself differs between JIT tiers (boxing and closures tier 0
	/// keeps and tier 1 removes), and a single warm-up call left this reading at whatever tier
	/// the background compiler had reached when this row's turn came — which depends on how
	/// many OTHER rows' methods were queued ahead of it in the same process, not on this row's
	/// own call count. A run of many rows and a run of one row read the same call at two
	/// different tiers this way: `el/untyped`, 2026-09-27, 16,232 B in a run of forty-odd rows
	/// against 24,512 B measured alone (architect, chasing a "step" in that column across two
	/// yardstick runs that turned out to be this, not a product change). Warmed to two
	/// consecutive samples agreeing within 5%, capped the same as <see cref="WarmUntilStable"/>.
	/// </summary>
	static double Allocated(Func<int> run)
	{
		const int calls = 64;

		var watch    = Stopwatch.StartNew();
		var previous = double.NaN;
		var sample   = 0.0;

		do
		{
			var before = GC.GetAllocatedBytesForCurrentThread();

			for (var i = 0; i < calls; i++)
				_sink += run();

			sample = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)calls;

			if (!double.IsNaN(previous) && (sample == previous || Math.Abs(sample - previous) / ((sample + previous) / 2) <= 0.05))
				return sample;

			previous = sample;
		}
		while (watch.Elapsed.TotalSeconds < WarmupCapSeconds);

		return sample;
	}

	const int ControlIterations = 200_000;

	static readonly ulong[] ControlData = [.. Enumerable.Range(1, 64).Select(static i => (ulong)i * 0x9E3779B97F4A7C15UL)];

	/// <summary>
	/// Arithmetic over a small array, no allocation and no call: what the machine itself does
	/// in a nanosecond, which is what two runs must agree on before their parsers are compared.
	/// </summary>
	static int Control()
	{
		var hash = 14695981039346656037UL;

		foreach (var value in ControlData)
			hash = (hash ^ value) * 1099511628211UL;

		return (int)hash;
	}

	static double Median(List<double> values)
	{
		var ordered = values.Order().ToArray();

		return ordered.Length == 0
			? double.NaN
			: ordered.Length % 2 == 1
				? ordered[ordered.Length / 2]
				: (ordered[ordered.Length / 2 - 1] + ordered[ordered.Length / 2]) / 2;
	}

	// ── The first call ──────────────────────────────────────────────────────────

	static readonly string[] FirstRows = ["fix/One.text", "fix/One.bytes", "el/floor", "sql/literal", "sql/select20", "fixmsg/Order44.strict"];

	const int FirstRuns = 3;

	/// <summary>
	/// The first parse in a fresh process, readings alternated across processes, the median of
	/// three: what loading, type initialization and the JIT cost before a parse is warm. It
	/// excludes starting the process, which is the same for both.
	/// </summary>
	static FirstCall[] FirstCalls(Workload[] workloads)
	{
		var calls = new List<FirstCall>();

		foreach (var id in FirstRows)
		{
			var workload = Array.Find(workloads, one => one.Id == id);

			if (workload is null)
				continue;

			var taken = workload.Readings.Select(_ => new List<double>()).ToArray();

			for (var run = 0; run < FirstRuns; run++)
				for (var k = 0; k < workload.Readings.Length; k++)
				{
					var i = run % 2 == 0 ? k : workload.Readings.Length - 1 - k;

					taken[i].Add(Child(id, workload.Readings[i].Name));
				}

			for (var i = 0; i < workload.Readings.Length; i++)
				calls.Add(new FirstCall(id, workload.Readings[i].Name, Median(taken[i])));
		}

		return [.. calls];
	}

	static double Child(string id, string reading)
	{
		var host  = Environment.ProcessPath!;
		var start = new ProcessStartInfo(host)
		{
			RedirectStandardOutput = true,
			UseShellExecute        = false,
		};

		// Run as `dotnet DotGram.Benchmarks.dll`, the process is the host, and the child needs
		// the assembly named again.
		if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
			start.ArgumentList.Add(typeof(Stand).Assembly.Location);

		start.ArgumentList.Add("--stand-first");
		start.ArgumentList.Add(id);
		start.ArgumentList.Add(reading);

		using var process = Process.Start(start)!;

		var text = process.StandardOutput.ReadToEnd();

		process.WaitForExit();

		return double.Parse(text.Trim(), CultureInfo.InvariantCulture);
	}

	// ── What a streamed parse holds ─────────────────────────────────────────────

	const long StreamedFields = 2_000_000;

	/// <summary>
	/// FIX read lazily from a stream made as it is read, so that nothing but the parser can hold
	/// it: the highest live heap seen, above what was live before.
	/// </summary>
	/// <remarks>
	/// Live means after a full collection: the heap between collections holds what was allocated
	/// since the last one, which says how often the collector runs and not what the parser keeps.
	/// A full collection is dear, so it is taken every 262,144 fields, eight times a run.
	/// </remarks>
	static Held[] Streamed()
	{
		return
		[
			Hold("hand",      stream => HandFixParser.Parse(stream)),
			Hold("generated", stream => FixParser.ReadFields(stream)),
		];

		static Held Hold(string reading, Func<Stream, IEnumerable<FixField>> parse)
		{
			GC.Collect();
			GC.WaitForPendingFinalizers();
			GC.Collect();

			var floor  = GC.GetTotalMemory(true);
			var peak   = floor;
			var fields = 0L;

			foreach (var field in parse(new MadeFix(StreamedFields)))
			{
				fields++;

				if ((fields & 0x3FFFF) == 0)
					peak = Math.Max(peak, GC.GetTotalMemory(true));
			}

			return new Held(reading, (peak - floor) / 1024.0, fields);
		}
	}

	/// <summary>
	/// FIX wire fields made as they are read and never kept: ordinary fields with a length and
	/// data pair among them whose payload holds the separator.
	/// </summary>
	sealed class MadeFix(long fields) : Stream
	{
		static readonly byte[] Chunk = Encoding.Latin1.GetBytes("55=ABC\u000144=12.50\u000195=3\u000196=a\u0001b\u000138=100\u0001");

		const int ChunkFields = 4;

		readonly long _length = fields / ChunkFields * Chunk.Length;
		long          _position;

		public override bool CanRead  => true;
		public override bool CanSeek  => false;
		public override bool CanWrite => false;
		public override long Length   => _length;

		public override long Position
		{
			get => _position;
			set => throw new NotSupportedException();
		}

		public override int Read(byte[] buffer, int offset, int count)
		{
			return Read(buffer.AsSpan(offset, count));
		}

		public override int Read(Span<byte> buffer)
		{
			var count = (int)Math.Min(buffer.Length, _length - _position);

			for (var i = 0; i < count; i++)
				buffer[i] = Chunk[(int)((_position + i) % Chunk.Length)];

			_position += count;

			return count;
		}

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin)
		{
			throw new NotSupportedException();
		}

		public override void SetLength(long value)
		{
			throw new NotSupportedException();
		}

		public override void Write(byte[] buffer, int offset, int count)
		{
			throw new NotSupportedException();
		}
	}

	// ── What the generator took ─────────────────────────────────────────────────

	/// <summary>How far a host's generation time may move from the previous base before it is named.</summary>
	const double GenerationTolerance = 0.20;

	/// <summary>
	/// A host that moved by less than this is not named however large the ratio: a grammar that
	/// takes 4 ms and then 6 is not news.
	/// </summary>
	const double GenerationFloorMilliseconds = 100;

	/// <summary>
	/// The generator's time per host, held to the previous base's: every host that moved by more
	/// than <see cref="GenerationTolerance"/> is named on a line of its own, and a run with
	/// nothing to name says that it compared. A commit that made the generator 20 times slower on
	/// T-SQL (2026-09-18, 4 s to 86 s) was not noticed for an afternoon; this is the line that
	/// would have caught it in the first run after it.
	/// </summary>
	static string GenerationGate(Result now, string? root, string? against)
	{
		var text = new StringBuilder();

		text.AppendLine();
		text.AppendLine("Generator time against the previous base, as history: the milliseconds move with the machine (the morning's base, rebuilt that evening, read 22-39% higher), so the gate to quote is `benchmarks/Gate-Generation.ps1`, which rebuilds the base alternately with the head in one run and holds their ratio:");
		text.AppendLine();

		var path = against ?? PreviousBase(root);

		if (path is null || !File.Exists(path))
		{
			text.AppendLine("Nothing to compare with: no `--against`, and no benchmarks/results/stand-*.json.");

			return text.ToString();
		}

		var was = JsonSerializer.Deserialize<Result>(File.ReadAllText(path), Json)!;

		if (now.Generation.Length == 0 || was.Generation.Length == 0)
		{
			text.AppendLine(CultureInfo.InvariantCulture, $"Nothing to compare: {(now.Generation.Length == 0 ? "this run" : $"the base {Path.GetFileName(path)}")} has no generator report. Use `--rebuild`.");

			return text.ToString();
		}

		var named    = new List<string>();
		var compared = 0;

		foreach (var one in now.Generation)
		{
			var before = Array.Find(was.Generation, other => other.Host == one.Host);

			if (before is null)
			{
				named.Add($"{one.Host}: new, {one.Milliseconds:F0} ms");

				continue;
			}

			compared++;

			var change = one.Milliseconds / before.Milliseconds - 1;

			if (Math.Abs(change) > GenerationTolerance && Math.Abs(one.Milliseconds - before.Milliseconds) >= GenerationFloorMilliseconds)
				named.Add(string.Create(CultureInfo.InvariantCulture, $"{one.Host}: {before.Milliseconds:F0} ms to {one.Milliseconds:F0} ms ({change:+0%;-0%})"));
		}

		foreach (var gone in was.Generation)
			if (Array.Find(now.Generation, other => other.Host == gone.Host) is null)
				named.Add($"{gone.Host}: was {gone.Milliseconds:F0} ms, no report now");

		text.AppendLine(CultureInfo.InvariantCulture,
			$"Base {Path.GetFileName(path)} ({was.Commit}, {was.Taken:yyyy-MM-dd HH:mm}); {compared} hosts compared, tolerance {GenerationTolerance:P0} and {GenerationFloorMilliseconds:F0} ms.");
		text.AppendLine();

		if (named.Count == 0)
			text.AppendLine("None moved by more than that.");

		foreach (var line in named)
			text.AppendLine("- DEVIATION " + line);

		return text.ToString();
	}

	/// <summary>The newest result kept in the repository, by name, which carries its date.</summary>
	static string? PreviousBase(string? root)
	{
		var directory = root is null ? null : Path.Combine(root, "benchmarks", "results");

		return directory is not null && Directory.Exists(directory)
			? Directory.GetFiles(directory, "stand-*.json").OrderBy(static one => one, StringComparer.Ordinal).LastOrDefault()
			: null;
	}

	// `34d00d33` (2026-09-20) split the summary a plain build writes from the detail a
	// `-p:DotGramReportGeneration=full` one does, and dropped the trailing `, mode=...` from the
	// summary line: this regex kept asking for it and matched nothing from that commit on, so
	// `--stand --rebuild` has been reporting "None found" ever since. Mode is the detail file's,
	// not this one's — a plain `-t:Rebuild` (what Rebuild() below runs) never asks for it.
	static readonly Regex Summary = new(
		@"DotGram: (?<host>[^,]+), (?<rules>\d+) normalized rules?, (?<bytes>\d+) bytes UTF-8 C#, (?<ms>[\d.]+) ms generation",
		RegexOptions.CultureInvariant);

	/// <summary>
	/// The generator's own report on every grammar the last build of this tree compiled: rules,
	/// bytes of C# and milliseconds. As fresh as that build, which is why each says when it was
	/// written.
	/// </summary>
	static Generated[] Generation(string? root)
	{
		if (root is null)
			return [];

		var found = new Dictionary<string, Generated>(StringComparer.Ordinal);

		foreach (var directory in ReportProjects(root).Select(project => ReportFolder(root, project)))
		{
			if (!Directory.Exists(directory))
				continue;

			foreach (var file in Directory.EnumerateFiles(directory, "*.DotGramReport.g.cs", SearchOption.AllDirectories))
			{
				var match = Summary.Match(File.ReadAllText(file));

				if (!match.Success)
					continue;

				var written = File.GetLastWriteTime(file);
				var host    = match.Groups["host"].Value;

				if (found.TryGetValue(host, out var known) && known.Written >= written)
					continue;

				found[host] = new Generated(
					host,
					int.Parse(match.Groups["rules"].Value, CultureInfo.InvariantCulture),
					long.Parse(match.Groups["bytes"].Value, CultureInfo.InvariantCulture),
					double.Parse(match.Groups["ms"].Value, CultureInfo.InvariantCulture),
					written);
			}
		}

		return [.. found.Values.OrderByDescending(static one => one.Bytes)];
	}

	/// <summary>
	/// Every project under src/ and examples/ that hosts a grammar, found the same way the
	/// generator's report requires: a reference to <c>DotGram.csproj</c> built as an analyzer.
	/// A hand-written project (DotGram.Handwritten) or one without a grammar of its own is not
	/// in this list, and neither is anything under tests/ or benchmarks/ — Generation() never
	/// looks there either.
	/// </summary>
	static string[] ReportProjects(string root)
	{
		var projects = new List<string>();

		foreach (var top in new[] { "src", "examples" })
		{
			var directory = Path.Combine(root, top);

			if (!Directory.Exists(directory))
				continue;

			foreach (var project in Directory.EnumerateFiles(directory, "*.csproj", SearchOption.AllDirectories))
			{
				var text = File.ReadAllText(project);

				if (text.Contains("DotGram.csproj", StringComparison.Ordinal) &&
				    text.Contains("OutputItemType=\"Analyzer\"", StringComparison.Ordinal))
					projects.Add(project);
			}
		}

		return [.. projects];
	}

	/// <summary>
	/// Where a project's build leaves its intermediate files, and so the generator's reports: its folder under <c>.build/obj</c>, or, in a
	/// tree from before the build output moved there, the project's own folder.
	/// </summary>
	static string ReportFolder(string root, string project)
	{
		var moved = Path.Combine(root, ".build", "obj", Path.GetFileNameWithoutExtension(project));

		return Directory.Exists(moved) ? moved : Path.GetDirectoryName(project)!;
	}

	/// <summary>
	/// Rebuilds every grammar-hosting project, so the reports Generation() reads are this
	/// build's: DotGram.targets deletes the old ones before CoreCompile runs, and an
	/// incremental build that found nothing to recompile leaves none behind.
	/// </summary>
	/// <remarks>
	/// Node reuse and the compiler server carry an earlier process's rights into a directory
	/// this session made, which reads as "access denied" and not as a stale build; both are
	/// turned off for the same reason the generator's own profiling harness turns them off.
	/// </remarks>
	static void Rebuild(string? root)
	{
		if (root is null)
			throw new InvalidOperationException("--rebuild found no repository root (no DotGram.slnx above this process).");

		var projects = ReportProjects(root);

		Console.WriteLine($"Rebuilding {projects.Length} grammar-hosting projects for fresh generator reports...");

		foreach (var project in projects)
		{
			Console.WriteLine($"  {Path.GetFileNameWithoutExtension(project)}");

			var start = new ProcessStartInfo("dotnet")
			{
				UseShellExecute = false,
			};

			start.ArgumentList.Add("build");
			start.ArgumentList.Add(project);
			start.ArgumentList.Add("-c");
			start.ArgumentList.Add("Release");
			start.ArgumentList.Add("-t:Rebuild");
			start.ArgumentList.Add("-v:quiet");
			start.ArgumentList.Add("-m:1");
			start.ArgumentList.Add("-nodeReuse:false");
			start.ArgumentList.Add("-p:UseSharedCompilation=false");

			start.EnvironmentVariables["MSBUILDDISABLENODEREUSE"] = "1";

			using var process = Process.Start(start)!;

			process.WaitForExit();

			if (process.ExitCode != 0)
				throw new InvalidOperationException($"Rebuilding {project} exited {process.ExitCode}.");
		}
	}

	/// <summary>
	/// Grammar-hosting projects whose directory holds no report from the last build: either the
	/// build skipped them (nothing to recompile, incrementally) or it has not run since
	/// DotGram.targets last deleted their reports. <c>--rebuild</c> is what closes this list.
	/// </summary>
	static string[] MissingGeneration(string? root)
	{
		if (root is null)
			return [];

		var missing = new List<string>();

		foreach (var project in ReportProjects(root))
		{
			var directory = ReportFolder(root, project);

			if (!Directory.Exists(directory) || !Directory.EnumerateFiles(directory, "*.DotGramReport.g.cs", SearchOption.AllDirectories).Any())
				missing.Add(Path.GetFileNameWithoutExtension(project));
		}

		return [.. missing.Order(StringComparer.Ordinal)];
	}

	// ── Where and on what ───────────────────────────────────────────────────────

	/// <summary>Where this process runs, in the words the header of a run uses; written by <see cref="Pin"/>.</summary>
	static string _placement = "NOT pinned";

	/// <summary>
	/// On Linux the stand does not pin itself: <c>Process.ProcessorAffinity</c> pins only the main thread there, and the processes a run starts would not inherit it. It is started under
	/// <c>taskset</c> (<c>benchmarks/Run-Announced.ps1</c>, D147) and reads back where it was put; it counts as pinned when the kernel allows it fewer processors than are online. The priority
	/// cannot be raised without privilege, and is not tried. On Windows it pins itself to logical processors 0 to 15 at high priority, where the machine has them (D4).
	/// </summary>
	static bool Pin()
	{
		try
		{
			if (OperatingSystem.IsLinux())
			{
				var allowed = File.ReadLines("/proc/self/status").FirstOrDefault(static line => line.StartsWith("Cpus_allowed_list:", StringComparison.Ordinal))?["Cpus_allowed_list:".Length..].Trim();
				var online  = File.ReadAllText("/sys/devices/system/cpu/online").Trim();
				var pinned  = allowed is not null && allowed != online;

				_placement = pinned ? $"processors {allowed} (taskset), default priority" : $"NOT pinned (processors {allowed})";

				if (!pinned)
					Console.Error.WriteLine("Not pinned: start a timing through benchmarks/Run-Announced.ps1, which puts it on the stand's processors with taskset (D147). Its numbers are not to be quoted.");

				return pinned;
			}

			var process = Process.GetCurrentProcess();

			if (Environment.ProcessorCount >= 16 && OperatingSystem.IsWindows())
				process.ProcessorAffinity = 0xFFFF;

			process.PriorityClass = ProcessPriorityClass.High;

			if (Environment.ProcessorCount >= 16)
				_placement = "pinned to 0-15, high priority";

			return Environment.ProcessorCount >= 16;
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or PlatformNotSupportedException or IOException)
		{
			return false;
		}
	}

	/// <summary>
	/// The repository the reports and the previous base are read from: the one this program was built in,
	/// or the one <c>DOTGRAM_ROOT</c> names — a copy of the binaries kept elsewhere (a RAM disk, so that
	/// a build in the tree cannot move them under a run) has no repository above it to find.
	/// </summary>
	static string? Root()
	{
		if (Environment.GetEnvironmentVariable("DOTGRAM_ROOT") is { Length: > 0 } named && File.Exists(Path.Combine(named, "DotGram.slnx")))
			return named;

		for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
			if (File.Exists(Path.Combine(directory.FullName, "DotGram.slnx")))
				return directory.FullName;

		return null;
	}

	/// <summary>
	/// The commit this binary was built from, the source revision the SDK embeds in the informational version of the assembly: a measurement is of
	/// that, whatever the tree it is run in has moved on to (a binary has no date that shows it). Eight characters.
	/// </summary>
	internal static string BinaryCommit()
	{
		var version = typeof(Stand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
		var plus    = version.IndexOf('+');

		return plus < 0 ? "unknown" : version[(plus + 1)..Math.Min(version.Length, plus + 9)];
	}

	/// <summary>The commit the binary was built from and, only where the tree it is run in is at another, that tree's.</summary>
	static string Commit(string? root)
	{
		var built = BinaryCommit();

		if (root is null)
			return built;

		var head  = Git(root, "rev-parse --short HEAD");
		var dirty = Git(root, "status --porcelain --untracked-files=no");
		var tree  = dirty.Length > 0 ? head + "+changes" : head;

		return head.Length >= 7 && built.StartsWith(head[..7], StringComparison.Ordinal) ? (dirty.Length > 0 ? built + "+changes" : built) : $"{built} (run in a tree at {tree})";
	}

	static string Git(string root, string arguments)
	{
		try
		{
			var start = new ProcessStartInfo("git", $"-C \"{root}\" {arguments}")
			{
				RedirectStandardOutput = true,
				UseShellExecute        = false,
			};

			using var process = Process.Start(start)!;

			var text = process.StandardOutput.ReadToEnd().Trim();

			process.WaitForExit();

			return text;
		}
		catch (System.ComponentModel.Win32Exception)
		{
			return "?";
		}
	}

	static string DefaultDirectory()
	{
		// Never the SSD (D147): DOTGRAM_SCRATCH, /ramdisk/build/dotgram on this machine, the temp directory elsewhere; the same rule as benchmarks/WindowLib.ps1.
		var scratch = Environment.GetEnvironmentVariable("DOTGRAM_SCRATCH") is { Length: > 0 } named ? named
			: Directory.Exists("/ramdisk") ? "/ramdisk/build/dotgram"
			: Path.Combine(Path.GetTempPath(), "dotgram");

		return Path.Combine(scratch, "stand", DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
	}

	// ── Writing it down ─────────────────────────────────────────────────────────

	static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

	static string Describe(Row row)
	{
		var hand = row.Readings[0].Nanoseconds;
		var text = new StringBuilder($"{row.Id,-22}");
		var @base = row.Readings[0].Reading;

		foreach (var reading in row.Readings)
			text.Append(CultureInfo.InvariantCulture, $" {reading.Reading} {reading.Nanoseconds,10:F1} ns");

		foreach (var reading in row.Readings.Skip(1))
			text.Append(CultureInfo.InvariantCulture, $"  {reading.Reading}/{@base} {reading.Nanoseconds / hand:F2}x");

		return text.ToString();
	}

	static string Markdown(Result result)
	{
		var text = new StringBuilder();

		text.AppendLine(CultureInfo.InvariantCulture, $"# Stand, {result.Commit}, {result.Taken:yyyy-MM-dd HH:mm}");
		text.AppendLine();
		text.AppendLine(CultureInfo.InvariantCulture,
			$"{result.Machine}, {result.Runtime}, {(result.Pinned ? _placement : "NOT pinned")}, control {result.Control:F1} ns.");
		text.AppendLine();
		var references = result.Rows.Any(static row => row.Readings.Any(static one => one.Reading.StartsWith("reference", StringComparison.Ordinal)));

		// One table per base: the hand-written reading where there is one, and the generated one
		// on the rows of a format nobody wrote a parser of by hand (the web's).
		if (references)
		{
			text.AppendLine("A `reference-*` reading is another library's reader over the same text. The row's check holds it to what the generated parser does: both accept the input, or, on a `refused` row, both refuse it. It says how fast that reader is here, and not what this grammar costs against a hand-written reader; it has no ratio.");
			text.AppendLine();
		}

		foreach (var group in result.Rows.GroupBy(static row => row.Readings[0].Reading))
		{
			var @base = group.Key;

			if (@base != "hand")
			{
				text.AppendLine();
				text.AppendLine($"Rows with no hand-written parser, so the base is the {@base} reading:");
				text.AppendLine();
			}

			text.AppendLine($"| row | {@base} ns | reading | ns | /{@base} | {@base} B | B | {@base} spread |");
			text.AppendLine("| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: |");

			foreach (var row in group)
			{
				var first = row.Readings[0];

				if (row.Readings.Length == 1)
					text.AppendLine(CultureInfo.InvariantCulture,
						$"| {row.Id} | {first.Nanoseconds:F1} | — (N/A) | | | {first.Bytes:F0} | | {row.HandSpread:P0} |");

				foreach (var reading in row.Readings.Skip(1))
					text.AppendLine(CultureInfo.InvariantCulture,
						$"| {row.Id} | {first.Nanoseconds:F1} | {reading.Reading} | {reading.Nanoseconds:F1} | {(reading.Reading.StartsWith("reference", StringComparison.Ordinal) ? "reference" : $"{reading.Nanoseconds / first.Nanoseconds:F2}x")} | {first.Bytes:F0} | {reading.Bytes:F0} | {row.HandSpread:P0} |");
			}
		}

		// A run of some rows (`--only`) has no first calls, no streamed run and no reports to show.
		if (result.FirstCalls.Length == 0 && result.Streamed.Length == 0 && result.Generation.Length == 0 && result.MissingGeneration.Length == 0)
			return text.ToString();

		text.AppendLine();
		text.AppendLine("First call in a fresh process, median of three:");
		text.AppendLine();
		text.AppendLine("| row | reading | ms |");
		text.AppendLine("| --- | --- | ---: |");

		foreach (var call in result.FirstCalls)
			text.AppendLine(CultureInfo.InvariantCulture, $"| {call.Id} | {call.Reading} | {call.Milliseconds:F2} |");

		if (result.FirstCalls.Any(static call => call.Id == "fixmsg/Order44.strict"))
		{
			text.AppendLine();
			text.AppendLine("**`fixmsg/Order44.strict`, `reference-QuickFIXn`: its first call includes building the data dictionary (`new DataDictionary(path)` reads FIX44.xml, about a megabyte), and it is the cost of starting to use that reader, paid once per process and not per message.** An application that reads a million messages spreads it to nothing; dividing this number by ours reads as \"a hundred times faster\" and is the wrong quantity. The generated reading's first call builds no dictionary: its dictionary is compiled into the code and its 447 slots are filled as they are asked.");
		}

		text.AppendLine();
		text.AppendLine(CultureInfo.InvariantCulture, $"Held while {StreamedFields:N0} FIX fields are read lazily from a stream:");
		text.AppendLine();

		foreach (var held in result.Streamed)
			text.AppendLine(CultureInfo.InvariantCulture, $"- {held.Reading}: {held.Kilobytes:F1} KB above the floor, {held.Fields:N0} fields");

		text.AppendLine();
		text.AppendLine("What the generator took, from the last build's reports:");
		text.AppendLine();

		// A build that compiled nothing leaves no report: DotGram.targets deletes the old ones before
		// every compile, so that only this compiler's are printed, and a skipped compile writes none.
		if (result.Generation.Length == 0)
			text.AppendLine("None found: the last build compiled no grammar. Rebuild the projects (`-t:Rebuild`, or `--stand --rebuild`) to have them.");
		else
		{
			text.AppendLine("| host | rules | MB of C# | ms | written |");
			text.AppendLine("| --- | ---: | ---: | ---: | --- |");

			foreach (var one in result.Generation)
				text.AppendLine(CultureInfo.InvariantCulture,
					$"| {one.Host} | {one.Rules} | {one.Bytes / 1024.0 / 1024.0:F2} | {one.Milliseconds:F0} | {one.Written:yyyy-MM-dd HH:mm} |");
		}

		if (result.MissingGeneration.Length > 0)
		{
			text.AppendLine();
			text.AppendLine(
				"No report from the last build (compile skipped it, or nothing has recompiled it since " +
				"DotGram.targets last deleted the old one) — rebuild with `-t:Rebuild`, or `--stand --rebuild`:");
			text.AppendLine();

			foreach (var project in result.MissingGeneration)
				text.AppendLine($"- {project}");
		}

		return text.ToString();
	}
}
