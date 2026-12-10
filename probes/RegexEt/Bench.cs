using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RegexEt;

public static partial class Program
{
	// The typical patterns of the comparison. The same texts are given to [GeneratedRegex] in
	// BenchGenerated.cs and, written as .Gram by emit-gram, to the dotgram generator.
	public static readonly (string Name, string Pattern, RegexOptions Options)[] BenchPatterns =
	[
		("Email",   @"[\w.+-]+@[\w-]+\.[\w.-]+",                                            RegexOptions.None),
		("Url",     @"https?://[^\s/$.?#][^\s]*",                                           RegexOptions.None),
		("Date",    @"\b\d{4}-\d{2}-\d{2}\b",                                               RegexOptions.None),
		("LogLine", @"^(\S+) \S+ (\S+) \[([^\]]+)\] ""(\w+) ([^ ""]*) [^""]*"" (\d{3}) (\d+|-)", RegexOptions.Multiline),
		("Csv",     @"(?:^|,)(""(?:[^""]|"""")*""|[^,\n]*)",                               RegexOptions.Multiline),
		("Nested",  @"(a+)+$",                                                              RegexOptions.None),
	];

	static string BenchText()
	{
		var builder = new StringBuilder();
		var random  = new Random(42);

		for (var i = 0; i < 3000; i++)
		{
			var day = random.Next(1, 29).ToString("00", CultureInfo.InvariantCulture);

			builder.Append(CultureInfo.InvariantCulture, $"203.0.113.{i % 250} - user{i} [10/Oct/2026:13:55:{i % 60:00} +0000] \"GET /items/{i}?page={i % 7} HTTP/1.1\" 200 {random.Next(100, 99999)}\n");
			builder.Append(CultureInfo.InvariantCulture, $"{i},\"Name, {i}\",plain text {i},2026-12-{day},mail: user.{i}+tag@example{i % 9}.com see https://example.org/p/{i}?q={i} ok\n");
		}

		return builder.ToString();
	}

	sealed class Engine(string name, Func<string, int> countAll, Func<string, int> firstMatch)
	{
		public string           Name       { get; } = name;
		public Func<string, int> CountAll  { get; } = countAll;
		public Func<string, int> FirstMatch { get; } = firstMatch;
	}

	static int CountNet(Regex regex, string text)
	{
		var count = 0;

		foreach (var _ in regex.EnumerateMatches(text))
			count++;

		return count;
	}

	static int CountEt(EtRegex regex, int[] captures, string text)
	{
		var count = 0;
		var at    = 0;

		while (at <= text.Length)
		{
			var index = regex.MatchAt(text, at, captures);

			if (index < 0)
				break;

			count++;
			at = captures[1] == captures[0] ? captures[1] + 1 : captures[1];
		}

		return count;
	}

	static (double Median, int Iterations) Time(Func<int> action, double targetMs = 150)
	{
		action();

		var iterations = 1;
		var clock      = Stopwatch.StartNew();

		action();

		var once = Math.Max(clock.Elapsed.TotalMilliseconds, 0.001);

		iterations = (int)Math.Clamp(targetMs / once, 1, 1_000_000);

		var samples = new List<double>();

		for (var round = 0; round < 7; round++)
		{
			clock.Restart();

			for (var i = 0; i < iterations; i++)
				action();

			samples.Add(clock.Elapsed.TotalMilliseconds * 1000 / iterations);
		}

		samples.Sort();

		return (samples[samples.Count / 2], iterations);
	}

	static List<Engine> Engines(string name, string pattern, RegexOptions options)
	{
		var interpreted     = new Regex(pattern, options);
		var compiled        = new Regex(pattern, options | RegexOptions.Compiled);
		var nonBacktracking = new Regex(pattern, options | RegexOptions.NonBacktracking);
		var generated       = BenchGenerated.Get(name);
		var et              = EtRegex.Create(pattern, options);
		var captures        = et.NewCaptures();
		var engines         = new List<Engine>
		{
			new("Interpreted",     t => CountNet(interpreted, t),     t => interpreted.Match(t).Index),
			new("Compiled",        t => CountNet(compiled, t),        t => compiled.Match(t).Index),
			new("NonBacktracking", t => CountNet(nonBacktracking, t), t => nonBacktracking.Match(t).Index),
			new("Generated",       t => CountNet(generated, t),       t => generated.Match(t).Index),
			new("ET",              t => CountEt(et, captures, t),     t => et.MatchAt(t, 0, captures)),
		};

		var gram = BenchGram.Get(name);

		if (gram != null)
			engines.Add(new("Gram (variant B)", gram.Value.CountAll, gram.Value.First));

		return engines;
	}

	// One engine on one pattern, the scan repeated: for `perf stat -e instructions:u`, with a run
	// of zero repetitions as the baseline (construction, the first scan, the runtime itself).
	static int BenchOne(string engineName, string patternName, int repetitions)
	{
		var text = BenchText();
		var (name, pattern, options) = BenchPatterns.First(p => p.Name == patternName);
		var engine = Engines(name, pattern, options).First(e => e.Name.StartsWith(engineName, StringComparison.Ordinal));
		var count  = engine.CountAll(text);

		for (var i = 0; i < repetitions; i++)
			count = engine.CountAll(text);

		Console.WriteLine(count);

		return 0;
	}

	static int Bench(string[] args)
	{
		if (args.Length == 4 && args[0] == "one")
			return BenchOne(args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture));

		var text = BenchText();

		Console.WriteLine($"text: {text.Length} chars, {text.Count(c => c == '\n')} lines; directional (shared machine), TieredPGO off");

		if (args.Length == 0 || args[0] == "construct")
			BenchConstruction();

		if (args.Length == 0 || args[0] == "scan")
			BenchScan(text);

		if (args.Length == 0 || args[0] == "nested")
			BenchNested();

		if (args.Length == 0 || args[0] == "ladder")
			BenchLadder();

		return 0;
	}

	static void BenchConstruction()
	{
		const string probe = "x john.doe@example.com 2026-12-09";

		Console.WriteLine();
		Console.WriteLine("construction and the first match on a short text, µs (median of 7): what a pattern costs before it is used");
		Console.WriteLine("ET parse = Regex.gram + resolver; ET total = parse + program + expression tree + Compile() + first call");
		Console.WriteLine($"{"pattern",-8} {"Interp.",9} {"Compiled",9} {"NonBackt.",9} {"ET parse",9} {"ET total",9}");

		foreach (var (name, pattern, options) in BenchPatterns)
		{
			var interp   = Time(() => new Regex(pattern, options).Match(probe).Index, 100).Median;
			var compiled = Time(() => new Regex(pattern, options | RegexOptions.Compiled).Match(probe).Index, 300).Median;
			var nonBack  = Time(() => new Regex(pattern, options | RegexOptions.NonBacktracking).Match(probe).Index, 100).Median;
			var parse    = Time(() => EtRegex.Parse(pattern, options).GetHashCode(), 100).Median;
			var total    = Time(() => EtRegex.Create(pattern, options).Match(probe).Index, 300).Median;

			Console.WriteLine($"{name,-8} {interp,9:F1} {compiled,9:F1} {nonBack,9:F1} {parse,9:F1} {total,9:F1}");
		}
	}

	static void BenchScan(string text)
	{
		Console.WriteLine();
		Console.WriteLine("all matches over the text, µs per scan (median of 7), and ns per match; the match count is checked against Interpreted");

		foreach (var (name, pattern, options) in BenchPatterns)
		{
			if (name == "Nested")
				continue;

			var engines  = Engines(name, pattern, options);
			var expected = engines[0].CountAll(text);

			Console.WriteLine($"{name} ({expected} matches)");

			foreach (var engine in engines)
			{
				var count = engine.CountAll(text);
				var (us, _) = Time(() => engine.CountAll(text));
				var note  = count == expected ? "" : $"  (counted {count})";

				Console.WriteLine($"  {engine.Name,-17} {us,10:F0} µs  {us * 1000 / Math.Max(expected, 1),8:F1} ns/match{note}");
			}
		}
	}

	static void BenchNested()
	{
		Console.WriteLine();
		Console.WriteLine("(a+)+$ on a{n}! — the catastrophic shape; µs for one Match, timeout 5 s");

		var (_, pattern, options) = BenchPatterns.First(p => p.Name == "Nested");
		var engines = Engines("Nested", pattern, options);

		foreach (var n in new[] { 10, 16, 20, 22, 24, 1000, 100_000 })
		{
			var input = new string('a', n) + "!";
			var line  = new StringBuilder($"  n={n,-7}");

			foreach (var engine in engines)
			{
				var backtracking = engine.Name is "Interpreted" or "Compiled" or "Generated" or "Gram (variant B)";

				if (backtracking && n > 24)
				{
					line.Append(CultureInfo.InvariantCulture, $" {engine.Name}=skipped");
					continue;
				}

				var clock = Stopwatch.StartNew();
				var index = engine.FirstMatch(input);
				var us    = clock.Elapsed.TotalMilliseconds * 1000;

				line.Append(CultureInfo.InvariantCulture, $" {engine.Name}={us:F0}µs");
				_ = index;
			}

			Console.WriteLine(line.ToString());
		}
	}

	// The shapes that are quadratic for a backtracker without a visited table, by input length.
	static void BenchLadder()
	{
		(string Pattern, Func<int, string> Input)[] rows =
		[
			(@"\s+$",          n => new string(' ', n) + "x"),
			(@"(\d+)-(\d+)x", n => string.Concat(Enumerable.Repeat("1-", n / 2))),
			(@"(\w+) (\w+)x", n => string.Concat(Enumerable.Repeat("a ", n / 2))),
		];

		Console.WriteLine();
		Console.WriteLine("quadratic shapes, ms for one Match (no match exists), by n");

		foreach (var (pattern, input) in rows)
		{
			var compiled = new Regex(pattern, RegexOptions.Compiled);
			var nonBack  = new Regex(pattern, RegexOptions.NonBacktracking);
			var et       = EtRegex.Create(pattern, RegexOptions.None);

			foreach (var n in new[] { 1000, 10_000, 100_000 })
			{
				var text  = input(n);
				var clock = Stopwatch.StartNew();
				var line  = new StringBuilder($"  {pattern,-14} n={n,-7}");

				if (n <= 10_000)
				{
					compiled.Match(text);
					line.Append(CultureInfo.InvariantCulture, $" Compiled={clock.Elapsed.TotalMilliseconds,8:F2}");
				}
				else
					line.Append("  Compiled=skipped");

				clock.Restart();
				nonBack.Match(text);
				line.Append(CultureInfo.InvariantCulture, $" NonBacktracking={clock.Elapsed.TotalMilliseconds,8:F2}");
				clock.Restart();
				et.Match(text);
				line.Append(CultureInfo.InvariantCulture, $" ET={clock.Elapsed.TotalMilliseconds,8:F2}");
				Console.WriteLine(line.ToString());
			}
		}
	}

	static int EmitGram(string directory)
	{
		Directory.CreateDirectory(directory);

		var writer  = new GramWriter();
		var hosts   = new StringBuilder();
		var written = new List<string>();

		hosts.Append("using System;\r\n\r\nusing DotGram;\r\n\r\nnamespace RegexEt;\r\n\r\n// Written by `emit-gram`: one class a pattern that .Gram can say.\r\n\r\n");

		foreach (var (name, pattern, options) in BenchPatterns)
		{
			string expression;

			try
			{
				expression = writer.Expression(Resolver.Parse(pattern, options).Root);
			}
			catch (NotSupportedException e)
			{
				Console.WriteLine($"{name}: not written: {e.Message}");
				continue;
			}

			var gram = $"// {pattern}\r\n// written from the resolved tree by emit-gram; captures are groups, nothing more.\r\n\r\nP = {expression}\r\n\r\nfind P\r\n";

			File.WriteAllText(Path.Combine(directory, name + ".gram"), gram);
			hosts.Append($"[Gram(\"Generated/{name}.gram\")]\r\npublic static partial class Gram{name};\r\n\r\n");
			written.Add(name);
			Console.WriteLine($"{name}: {expression}");
		}

		hosts.Append("public static partial class BenchGram\r\n{\r\n\tstatic partial void Register(System.Collections.Generic.Dictionary<string, (Func<string, int> CountAll, Func<string, int> First)> parsers)\r\n\t{\r\n");

		foreach (var name in written)
		{
			hosts.Append($"\t\tparsers[\"{name}\"] = (t => {{ var n = 0; foreach (var _ in Gram{name}.FindP(t)) n++; return n; }}, t => {{ foreach (var m in Gram{name}.FindP(t)) return (int)m.Position; return -1; }});\r\n");
		}

		hosts.Append("\t}\r\n}\r\n\r\n");
		hosts.Append("public static partial class GramSets\r\n{\r\n");

		foreach (var predicate in writer.Predicates)
			hosts.Append(predicate).Append("\r\n");

		hosts.Append("}\r\n");
		File.WriteAllText(Path.Combine(directory, "GramHosts.cs"), hosts.ToString());

		return 0;
	}
}
