using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DotGram.Benchmarks;

static partial class Stand
{
	/// <summary>The stand's rows, for the construction-hold measurement: id and reading name.</summary>
	internal static IEnumerable<(string Id, string Reading, Func<int> Run)> M1Rows()
	{
		foreach (var workload in Workloads())
			foreach (var reading in workload.Readings)
				yield return (workload.Id, reading.Name, reading.Run);
	}
}

/// <summary>
/// Stopwatch harness of the construction-hold measurement: micro grammars and a throw-heavy refused input.
/// One process reads every row once (warm-up, then rounds) and prints one line per row; the caller starts it once per variant.
/// </summary>
static class M1
{
	sealed record Row(string Id, Func<int> Run);

	static IEnumerable<Row> Rows()
	{
		var tiny   = "  ( ( a ) )  ";
		var tinyNo = "  ( ( a )  ";
		yield return new("micro.TinyScalar.accepted", () => TinyScalar.TryParseDepth(tiny).IsSuccess ? 1 : 0);
		yield return new("micro.TinyScalar.refused",  () => TinyScalar.TryParseDepth(tinyNo).IsSuccess ? 1 : 0);

		var sum   = string.Join(' ', Enumerable.Range(100, 20).Select(i => i.ToString(CultureInfo.InvariantCulture)));
		var sumNo = sum + " x";
		yield return new("micro.Numbers.accepted", () => Numbers.TryParseSum(sum).IsSuccess ? 1 : 0);
		yield return new("micro.Numbers.refused",  () => Numbers.TryParseSum(sumNo).IsSuccess ? 1 : 0);

		var one    = "12345";
		var oneNo  = "12345x";
		var items  = string.Concat(Enumerable.Repeat("12345,", 20));
		var itemsNo = items + "x";
		yield return new("micro.StdNumberCost.Old.I.accepted",     () => StdNumberCost.Old.TryParseI(one).IsSuccess ? 1 : 0);
		yield return new("micro.StdNumberCost.Old.I.refused",      () => StdNumberCost.Old.TryParseI(oneNo).IsSuccess ? 1 : 0);
		yield return new("micro.StdNumberCost.Old.Items.accepted", () => StdNumberCost.Old.TryParseItems(items).IsSuccess ? 1 : 0);
		yield return new("micro.StdNumberCost.Old.Items.refused",  () => StdNumberCost.Old.TryParseItems(itemsNo).IsSuccess ? 1 : 0);
		yield return new("micro.StdNumberCost.New.I.accepted",     () => StdNumberCost.New.TryParseI(one).IsSuccess ? 1 : 0);
		yield return new("micro.StdNumberCost.New.Items.accepted", () => StdNumberCost.New.TryParseItems(items).IsSuccess ? 1 : 0);
		yield return new("micro.StdNumberCost.New.Items.refused",  () => StdNumberCost.New.TryParseItems(itemsNo).IsSuccess ? 1 : 0);

		var letters   = new string('x', 40);
		var lettersNo = letters + "1";
		yield return new("micro.CallCost.Inlined.accepted", () => CallCost.Inlined.TryParseStart(letters).IsSuccess ? 1 : 0);
		yield return new("micro.CallCost.Inlined.refused",  () => CallCost.Inlined.TryParseStart(lettersNo).IsSuccess ? 1 : 0);
		yield return new("micro.CallCost.Called.accepted",  () => CallCost.Called.TryParseStart(letters).IsSuccess ? 1 : 0);
		yield return new("micro.CallCost.Called.refused",   () => CallCost.Called.TryParseStart(lettersNo).IsSuccess ? 1 : 0);
		yield return new("micro.CallCost.Valued.accepted",  () => CallCost.Valued.TryParseStart(letters).IsSuccess ? 1 : 0);
		yield return new("micro.CallCost.Valued.refused",   () => CallCost.Valued.TryParseStart(lettersNo).IsSuccess ? 1 : 0);

		var jsonText = "{\"id\": 12345, \"name\": \"dotgram\", \"tags\": [\"a\", \"b\", \"c\"], \"nested\": {\"x\": 1.5, \"y\": null, \"z\": true}, \"list\": [1, 2, 3, 4, 5]}";
		var jsonNo   = jsonText[..^3] + "]";
		yield return new("example.JsonParser.accepted", () => DotGram.Examples.Formats.JsonParser.TryParseJson(jsonText).IsSuccess ? 1 : 0);
		yield return new("example.JsonParser.refused",  () => DotGram.Examples.Formats.JsonParser.TryParseJson(jsonNo).IsSuccess ? 1 : 0);
		yield return new("web.pointer.refused", () => DotGram.Web.JsonPointer.TryParse("/definitions/item/properties/0/a~2b/c~0d", out _) ? 1 : 0);
		yield return new("web.pointer.accepted", () => DotGram.Web.JsonPointer.TryParse("/definitions/item/properties/0/a~1b/c~0d", out _) ? 1 : 0);

		// Throw-heavy refused input: every item overflows int.Parse, and the text is refused at its end. Where a construction's exception
		// escapes, the first item throws; where it is held, every item may throw and be caught. Absolute times; the call is inside try/catch.
		foreach (var n in new[] { 1, 10, 1000, 100000 })
		{
			var text = string.Concat(Enumerable.Repeat("99999999999,", n)) + "x";

			yield return new($"throw.Items{n}.refused", () => Guarded(() => StdNumberCost.Old.TryParseItems(text).IsSuccess));
		}
	}

	static int Guarded(Func<bool> run)
	{
		try
		{
			return run() ? 1 : 0;
		}
		catch (Exception)
		{
			return 2;
		}
	}

	public static void Run(string[] args)
	{
		var only   = args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal) ? args[1] : "";
		var rounds = 9;
		var label  = Environment.GetEnvironmentVariable("M1_LABEL") ?? "?";

		if (args.Contains("--list"))
		{
			foreach (var (id, reading, _) in Stand.M1Rows())
				Console.WriteLine(id + "\t" + reading);

			return;
		}

		// The stand's rows: the generated readings only (hand, regex and reference readings are other parsers).
		var rows = args.Contains("--stand")
			? Stand.M1Rows().Where(r => r.Reading is "generated" or "immediate").Select(r => new Row(r.Id + "[" + r.Reading + "]", r.Run))
			: Rows();

		var file  = Environment.GetEnvironmentVariable("M1_ROWS");
		var exact = file is null ? null : System.IO.File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);

		foreach (var row in rows.Where(r => exact is null ? r.Id.Contains(only, StringComparison.Ordinal) : exact.Contains(r.Id)))
		{
			var outcome = row.Run();

			// Warm-up to tier 1.
			var warm = Stopwatch.StartNew();
			while (warm.ElapsedMilliseconds < 300)
				row.Run();

			// Iterations for about 40 ms a round.
			var probe = Stopwatch.StartNew();
			var count = 0;
			while (probe.ElapsedMilliseconds < 20)
			{
				row.Run();
				count++;
			}
			var iterations = Math.Max(1, (int)(count * 2L));

			var times = new List<double>();
			long bytes = 0;

			for (var r = 0; r < rounds; r++)
			{
				GC.Collect();
				var before = GC.GetAllocatedBytesForCurrentThread();
				var watch  = Stopwatch.StartNew();

				for (var i = 0; i < iterations; i++)
					row.Run();

				watch.Stop();
				bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
				times.Add(watch.Elapsed.TotalMilliseconds * 1e6 / iterations);
			}

			times.Sort();
			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{label}\t{row.Id}\t{outcome}\t{times[rounds / 2]:F1}\t{times[0]:F1}\t{times[^1]:F1}\t{bytes}"));
		}
	}
}
