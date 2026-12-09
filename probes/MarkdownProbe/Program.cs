using System.Diagnostics;
using System.Text.Json;

using MdProbe;

if (args.Length >= 2 && args[0] == "spec")
{
	return Spec(args[1], args.Length > 2 && args[2] == "-v");
}

if (args.Length >= 1 && args[0] == "patho")
{
	return Patho(args.Length > 1 ? args[1] : null);
}

if (args.Length >= 1 && args[0] == "one")
{
	Console.Write(Md.ToHtml(File.ReadAllText(args[1])));
	return 0;
}

if (args.Length >= 2 && args[0] == "repro")
{
	foreach (var n in new[] { 4, 8, 12, 16, 20, 24 })
	{
		var input = string.Concat(Enumerable.Repeat("ab ", n));
		var sw    = Stopwatch.StartNew();
		var ok    = args[1] == "plain" ? ReproPlain.TryParseB(input).IsSuccess : ReproParam.TryParseB(input).IsSuccess;

		Console.WriteLine($"{args[1]} n={n} ok={ok} {sw.Elapsed.TotalMilliseconds:F1}ms");

		if (sw.Elapsed.TotalSeconds > 5)
		{
			break;
		}
	}

	return 0;
}

Console.Error.WriteLine("usage: spec <spec.json> [-v] | patho [name] | one <file>");
return 2;

static int Spec(string path, bool verbose)
{
	var examples = JsonSerializer.Deserialize<List<Example>>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
	var bySection = new List<(string Section, int Pass, int Total, List<int> Failed)>();
	var passTotal = 0;

	foreach (var group in examples.GroupBy(e => e.Section))
	{
		var pass   = 0;
		var failed = new List<int>();

		foreach (var e in group)
		{
			string actual;

			if (Environment.GetEnvironmentVariable("MD_SKIP") is { } skip && skip.Split(',').Contains(e.Number.ToString()))
			{
				failed.Add(-e.Number);
				continue;
			}

			if (Environment.GetEnvironmentVariable("MD_TRACE") == "1")
			{
				Console.Error.WriteLine("#" + e.Number);
			}

			try
			{
				actual = Md.ToHtml(e.Markdown);
			}
			catch (Exception ex)
			{
				actual = "EXCEPTION " + ex.GetType().Name + ": " + ex.Message;
			}

			if (actual == e.Html)
			{
				pass++;
			}
			else
			{
				failed.Add(e.Number);

				if (verbose)
				{
					Console.WriteLine($"--- #{e.Number} {e.Section}\n[md]\n{e.Markdown}[expected]\n{e.Html}[actual]\n{actual}");
				}
			}
		}

		passTotal += pass;
		bySection.Add((group.Key, pass, group.Count(), failed));
	}

	foreach (var s in bySection)
	{
		Console.WriteLine($"{s.Pass,4}/{s.Total,-4} {s.Section,-45} fail: {string.Join(",", s.Failed)}");
	}

	Console.WriteLine($"{passTotal,4}/{examples.Count} total");
	return 0;
}

// The shapes of cmark's pathological tests, scaled: time per size, to read growth.
static int Patho(string? only)
{
	var cases = new (string Name, Func<int, string> Make)[]
	{
		("nested strong emph",     n => Repeat("*a **a ", n) + "b" + Repeat(" a** a*", n)),
		("many emph closers",      n => "a" + Repeat(" a_", n)),
		("many emph openers",      n => Repeat("_a ", n) + "b"),
		("many link closers",      n => "a" + Repeat("]", n)),
		("mismatched openers",     n => Repeat("*a_ ", n)),
		("openers and closers",    n => Repeat("a**b c* ", n)),
		("emph rule of 3",         n => "a***" + Repeat("*b**c", n)),
		("backticks",              n => string.Concat(Enumerable.Range(1, n / 40).Select(i => "e" + new string('`', i)))),
		("unclosed backtick runs", n => Repeat("`a ", n)),
		("nested block quotes",    n => Repeat("> ", n / 16) + "a\n"),
		("nested quotes lines",    n => Repeat("> ", n / 16) + "a\n" + Repeat("b\n", n / 16)),
		("long paragraph",         n => Repeat("abc def ghi\n", n)),
		("many quote lines",       n => Repeat("> a\n", n)),
		("spaces before eol",      n => "a" + new string(' ', n) + "b\n"),
		("atx spaces",             n => "# a" + new string(' ', n) + "b\n"),
	};

	foreach (var (name, make) in cases)
	{
		if (only != null && !name.Contains(only, StringComparison.Ordinal))
		{
			continue;
		}

		Console.Write($"{name,-24} len@32000={make(32000).Length,-9}");

		double previous = 0;

		foreach (var n in new[] { 1000, 2000, 4000, 8000, 16000, 32000 })
		{
			var input = make(n);
			var sw    = Stopwatch.StartNew();
			var ok    = true;

			try
			{
				Md.ToHtml(input);
			}
			catch (Exception ex)
			{
				ok = false;
				Console.Write($" n={n}:{ex.GetType().Name}");
			}

			sw.Stop();

			if (!ok)
			{
				break;
			}

			var ms = sw.Elapsed.TotalMilliseconds;

			Console.Write(previous > 0 ? $" {ms,8:F1}ms(x{ms / previous:F1})" : $" {ms,8:F1}ms");
			previous = ms;

			if (ms > 20000)
			{
				Console.Write(" stop");
				break;
			}
		}

		Console.WriteLine();
	}

	return 0;
}

static string Repeat(string s, int n)
{
	return string.Concat(Enumerable.Repeat(s, n));
}

sealed record Example([property: System.Text.Json.Serialization.JsonPropertyName("example")] int Number, string Section, string Markdown, string Html);
