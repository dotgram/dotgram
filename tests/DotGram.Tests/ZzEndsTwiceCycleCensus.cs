using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

// Scratch prototype census: the exact streamed-part walk against the current one. Not for main.
public sealed class ZzEndsTwiceCycleCensus
{
	static string LogDir => Environment.GetEnvironmentVariable("ENDSTWICE_OUT") ?? "/ramdisk/tmp/endstwice-cycle";

	static string Stream4(int levels)
	{
		var o = new StringBuilder();

		for (var i = 0; i < levels; i++)
			o.Append($"R{i} = 'a' & R{i + 1} | 'b' & R{i + 1}\n");

		o.Append($"R{levels} = ['c'..'z']* & ['c'..'z']* & ';' | '(' & R0 & ')'\n");
		o.Append("Item : @string = R0 => @(\"x\")\n");
		o.Append("Start : @string[] = Item* & eof\n");
		o.Append("parse Start stream");

		return o.ToString();
	}

	[Fact]
	public void Ladder()
	{
		var lines = new List<string>();

		foreach (var exact in new[] { true, false })
			foreach (var levels in new[] { 4, 6, 8, 10, 12, 14, 32, 64, 128 })
			{
				if (!exact && levels > 12)
					continue;

				var graph = DeterminismWalkTests.Graph(Stream4(levels));
				var start = graph.Rules.First(static one => one.Name == "Start");
				var r0    = graph.Rules.First(static one => one.Name == "R0");

				Retention.ExactWalk.Value = exact;

				var watch = Stopwatch.StartNew();
				var why   = Retention.StreamedParse(graph, start);

				watch.Stop();

				Retention.EndsTwice(new Node.Call(r0, []), FollowSets.Continuation.End, graph, null, true, out var walked, exact);

				lines.Add($"{(exact ? "exact" : "current")}\tL={levels}\t{watch.Elapsed.TotalMilliseconds:F0} ms\twalked(R0,End)={walked}\twidest={Retention.LastWidest.Value}\t{(why is null ? "streams" : why)}");
				Retention.ExactWalk.Value = false;
			}

		Directory.CreateDirectory(LogDir);
		File.WriteAllLines(Path.Combine(LogDir, "ladder.txt"), lines);
	}

	sealed class Tally
	{
		public int Grammars, Unread, Same, ExactOnly, CurrentOnly, Widest;
		public readonly List<string> Lines = [];
	}

	static void Compare(string text, Tally tally)
	{
		RecognitionGraph graph;

		try
		{
			graph = DeterminismWalkTests.Graph(text);
		}
		catch (Exception)
		{
			tally.Unread++;

			return;
		}

		tally.Grammars++;

		var follows = FollowSets.Of(graph);
		var made    = new[] { FollowSets.Continuation.All, FollowSets.Continuation.End, Ends(';'), Ends('a'), Ends('x'), Ends(')') };

		foreach (var rule in graph.Rules.ToList())
		{
			if (!graph.Bodies.TryGetValue(rule, out var body))
				continue;

			var continuations = follows.TryGetValue(rule, out var own) ? made.Append(own) : made;
			var seam          = FollowSets.SeamOf(rule, graph);
			var questions     = new List<Node> { new Node.Call(rule, []), body };

			if (body is Node.Sequence(var parts))
				questions.AddRange(parts);

			foreach (var question in questions)
				foreach (var following in continuations)
				{
					bool exact, current;

					try
					{
						exact   = Retention.EndsTwice(question, following, graph, seam, true, out _, exact: true);
						tally.Widest = Math.Max(tally.Widest, Retention.LastWidest.Value);
						current = Retention.EndsTwice(question, following, graph, seam, true, out _);
					}
					catch (Exception e)
					{
						tally.Lines.Add($"THROW {rule.Name}: {e.GetType().Name}");

						continue;
					}

					if (exact == current)
						tally.Same++;
					else if (exact)
					{
						tally.ExactOnly++;

						if (tally.Lines.Count < 40)
							tally.Lines.Add($"EXACT-ONLY {rule.Name}: {question} under {following.Plain}\n{text}\n");
					}
					else
					{
						tally.CurrentOnly++;
						tally.Lines.Add($"CURRENT-ONLY {rule.Name}: {question} under {following.Plain}\n{text}\n");
					}
				}
		}
	}

	static FollowSets.Continuation Ends(char c)
	{
		var only = FirstSets.First.Chars([new CharRange(c, c)]);

		return new FollowSets.Continuation(only, only);
	}

	[Fact]
	public void Differential()
	{
		var tally = new Tally();

		var seeds = int.Parse(Environment.GetEnvironmentVariable("ENDSTWICE_SEEDS") ?? "600");
		var words = Environment.GetEnvironmentVariable("ENDSTWICE_WORDS") == "1";
		var skip  = (Environment.GetEnvironmentVariable("ENDSTWICE_SKIP") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();

		Directory.CreateDirectory(LogDir);

		var from  = int.Parse(Environment.GetEnvironmentVariable("ENDSTWICE_FROM") ?? "0");

		for (var seed = from; seed < seeds; seed++)
		{
			var text = DeterminismWalkTests.Random(new Random(seed), words) + "\nparse Start";

			File.WriteAllText(Path.Combine(LogDir, "differential-progress.txt"), $"{seed}\n{text}");

			if (skip.Contains(seed))
				continue;

			Compare(text, tally);
			File.WriteAllLines(
				Path.Combine(LogDir, $"differential-{from}.txt"),
				[$"seeds {from}..{seed} grammars={tally.Grammars} unread={tally.Unread} same={tally.Same} exactOnly={tally.ExactOnly} currentOnly={tally.CurrentOnly} widest={tally.Widest}", .. tally.Lines]);
		}

		foreach (var text in DeterminismWalkTests.Adversarial())
			Compare(text + "\nparse Start", tally);

		foreach (var levels in new[] { 2, 3, 5 })
			Compare(Stream4(levels), tally);

		Directory.CreateDirectory(LogDir);
		File.WriteAllLines(
			Path.Combine(LogDir, $"differential-{from}.txt"),
			[$"grammars={tally.Grammars} unread={tally.Unread} same={tally.Same} exactOnly={tally.ExactOnly} currentOnly={tally.CurrentOnly} widest={tally.Widest}", .. tally.Lines]);

		Assert.Equal(0, tally.CurrentOnly);
	}

	static IEnumerable<(string Source, string Text)> Sources()
	{
		var root = Environment.GetEnvironmentVariable("CENSUS_ROOT")!;
		var raw  = new Regex("\"\"\"\\r?\\n(.*?)\\r?\\n\\s*\"\"\"", RegexOptions.Singleline);

		foreach (var dir in new[] { root, "/work/repos/SchematicFormula/src", "/work/repos/AspectGenerator/Source/FilterV2", "/work/repos/engineering-lab/src/Lab.Jq" })
		{
			if (!Directory.Exists(dir))
				continue;

			foreach (var file in Directory.EnumerateFiles(dir, "*.gram", SearchOption.AllDirectories))
				if (!file.Contains("/obj/") && !file.Contains("/bin/"))
					yield return ("gram:" + (dir == root ? "dotgram" : Path.GetFileName(dir)), File.ReadAllText(file));
		}

		if (Directory.Exists("/work/docs/dotgram/reviews/0.4.0-triage"))
			foreach (var file in Directory.EnumerateFiles("/work/docs/dotgram/reviews/0.4.0-triage", "*.cs", SearchOption.AllDirectories))
				foreach (Match m in raw.Matches(File.ReadAllText(file)))
					yield return ("triage", m.Groups[1].Value);

		foreach (var sub in new[] { "tests", "examples", "src", "benchmarks" })
		{
			var dir = Path.Combine(root, sub);

			if (!Directory.Exists(dir))
				continue;

			foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
			{
				if (file.Contains("ZzEndsTwice") || file.Contains("/obj/") || file.Contains("/bin/"))
					continue;

				foreach (Match m in raw.Matches(File.ReadAllText(file)))
					yield return (sub + "-cs", m.Groups[1].Value);
			}
		}

		var plain = new Regex("\"((?:[^\"\\\\\\n]|\\\\.)*)\"");

		foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "tests"), "*.cs", SearchOption.AllDirectories))
		{
			if (file.Contains("ZzEndsTwice") || file.Contains("/obj/") || file.Contains("/bin/"))
				continue;

			foreach (var line in File.ReadAllLines(file))
				foreach (Match m in plain.Matches(line))
				{
					var text = m.Groups[1].Value.Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\");

					if (text.Contains('\n') && text.Contains("parse", StringComparison.Ordinal))
						yield return ("tests-strings", text);
				}
		}

		var fence = new Regex("```dotgram\\r?\\n(.*?)```", RegexOptions.Singleline);

		foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories))
			foreach (Match m in fence.Matches(File.ReadAllText(file)))
				yield return ("docs", m.Groups[1].Value);
	}

	[Fact]
	public void Census()
	{
		var seen   = new HashSet<string>();
		var tally  = new SortedDictionary<string, int[]>();
		var lines  = new List<string>();
		var watch  = Stopwatch.StartNew();
		var walks  = new Tally();
		var timeEx = TimeSpan.Zero;
		var timeCu = TimeSpan.Zero;

		foreach (var (source, text) in Sources())
		{
			if (!seen.Add(text))
				continue;

			if (!tally.TryGetValue(source, out var t))
				tally[source] = t = new int[6];

			t[0]++;

			RecognitionGraph graph;

			try
			{
				graph = DeterminismWalkTests.Graph(text);
			}
			catch (Exception)
			{
				t[1]++;

				continue;
			}

			var published = graph.Publications.Select(static p => p.Rule).ToHashSet();

			foreach (var rule in graph.Rules.ToList())
			{
				if (!graph.Bodies.ContainsKey(rule) || !graph.Types.TryGetValue(rule, out var type) || !graph.Language.IsSequence(type))
					continue;

				string? current, exact;

				try
				{
					var clock = Stopwatch.StartNew();

					Retention.ExactWalk.Value = false;
					current = Retention.StreamedParse(graph, rule);
					timeCu += clock.Elapsed;
					clock.Restart();
					Retention.ExactWalk.Value = true;
					exact = Retention.StreamedParse(graph, rule);
					timeEx += clock.Elapsed;
				}
				catch (Exception e)
				{
					lines.Add($"THROW [{source}] {rule.Name}: {e.GetType().Name}");

					continue;
				}
				finally
				{
					Retention.ExactWalk.Value = false;
				}

				t[2]++;

				if (published.Contains(rule))
					t[3]++;

				if (current != exact)
				{
					t[4]++;

					if (published.Contains(rule))
						t[5]++;

					lines.Add($"DIFF [{source}] {rule.Name} published={published.Contains(rule)}\n  current: {current ?? "streams"}\n  exact:   {exact ?? "streams"}\n  {text.Replace("\n", "\n  ")}\n");
				}
			}

			Compare(text, walks);
		}

		var report = new List<string> { "source\tgrammars\tunread\tsequence-rules\tpublished\tdiffer\tdiffer-published" };

		foreach (var (k, v) in tally)
			report.Add($"{k}\t{string.Join('\t', v)}");

		report.Add($"walk-level: grammars={walks.Grammars} same={walks.Same} exactOnly={walks.ExactOnly} currentOnly={walks.CurrentOnly} widest={walks.Widest}");
		report.Add($"StreamedParse time: current {timeCu.TotalMilliseconds:F0} ms, exact {timeEx.TotalMilliseconds:F0} ms; total {watch.Elapsed.TotalSeconds:F0} s");

		Directory.CreateDirectory(LogDir);
		File.WriteAllLines(Path.Combine(LogDir, "census.txt"), [.. report, "", .. lines, "", "WALK-LEVEL DIFFS", .. walks.Lines]);
	}
	static readonly string[] Shapes =
	[
		// Recursion through an optional tail: the inner call is followed by 'b', the outer by what follows the part.
		"R0 = 'x' & R0 & 'b'? | \"ab\" | \"a\"\nItem : @string = R0 => @(\"x\")\nStart : @string[] = Item* & eof\nparse Start stream",
		// The same, unfolded once: the inner call is a copy of the rule.
		"R0 = 'x' & Q0 & 'b'? | \"ab\" | \"a\"\nQ0 = 'x' & R0 & 'b'? | \"ab\" | \"a\"\nItem : @string = R0 => @(\"x\")\nStart : @string[] = Item* & eof\nparse Start stream",
		// Parentheses: the inner call is followed by ')'.
		"R0 = 'x' & R1 & (\"a)\" | \"a\")\nR1 = 'y' | '(' & R0 & ')'\nItem : @string = R0 => @(\"x\")\nStart : @string[] = Item* & eof\nparse Start stream",
		"R0 = 'x' & R1 & (\"a)\" | \"a\")\nR1 = 'y' | '(' & Q0 & ')'\nQ0 = 'x' & Q1 & (\"a)\" | \"a\")\nQ1 = 'y' | '(' & R0 & ')'\nItem : @string = R0 => @(\"x\")\nStart : @string[] = Item* & eof\nparse Start stream",
		// Without recursion at all, the same choice before ')'.
		"R0 = 'x' & R1 & (\"a)\" | \"a\")\nR1 = 'y' | '(' & 'x' & 'y' & (\"a)\" | \"a\") & ')'\nItem : @string = R0 => @(\"x\")\nStart : @string[] = Item* & eof\nparse Start stream",
	];

	[Fact]
	public void Hand_shapes()
	{
		var lines = new List<string>();

		foreach (var text in Shapes)
		{
			var graph = DeterminismWalkTests.Graph(text);
			var start = graph.Rules.First(static one => one.Name == "Start");

			Retention.ExactWalk.Value = false;
			var current = Retention.StreamedParse(graph, start);
			Retention.ExactWalk.Value = true;
			var exact = Retention.StreamedParse(graph, start);
			Retention.ExactWalk.Value = false;

			lines.Add($"{text}\n  current: {current ?? "streams"}\n  exact:   {exact ?? "streams"}\n");
		}

		Directory.CreateDirectory(LogDir);
		File.WriteAllLines(Path.Combine(LogDir, "shapes.txt"), lines);
	}
	[Fact]
	public void Ladder_generation()
	{
		var lines = new List<string>();
		var max   = int.Parse(Environment.GetEnvironmentVariable("ENDSTWICE_CURRENT_MAX") ?? "12");

		foreach (var exact in new[] { true, false })
			foreach (var levels in new[] { 6, 8, 10, 12, 14, 20, 32 })
			{
				if (!exact && levels > max)
					continue;

				Retention.ExactWalk.Value = exact;

				var watch  = Stopwatch.StartNew();
				var result = DotGram.Grammar.GramCompiler.Compile(Stream4(levels), new DotGram.Grammar.GramCompilerOptions
				{
					ClassName      = "Grammar",
					SymbolResolver = DotGram.Grammar.PermissiveSymbolResolver.Instance,
					CSharpScanner  = DotGram.Language.RoslynCSharpScanner.Instance,
				});

				watch.Stop();
				Retention.ExactWalk.Value = false;

				var info = result.Diagnostics.Where(static d => d.Id == "GRAM5001").Select(static d => d.Message).FirstOrDefault();

				lines.Add($"{(exact ? "exact" : "current")}\tL={levels}\t{watch.Elapsed.TotalSeconds:F2} s\terrors={result.Diagnostics.Count(static d => d.Severity == DotGram.Grammar.GramSeverity.Error)}\tGRAM5001={(info ?? "none")}\tsources={result.Sources.Count}");
				Directory.CreateDirectory(LogDir);
				File.WriteAllLines(Path.Combine(LogDir, "ladder-generation.txt"), lines);
			}
	}
}
