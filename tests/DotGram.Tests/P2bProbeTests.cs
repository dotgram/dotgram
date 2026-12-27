using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Throwaway measurements, never merged: the methods with the scan call off, with the give-back of a scanned call keeping
/// the position, and the diagnostic model with a look behind recording in two ways, each held to the base methods over
/// the bounded-exhaustive set, the pinned rows and the web corpus. Raw outputs go to <c>P2B_PROBE_OUT</c>.
/// </summary>
[Collection(typeof(RefusalParityTests.WebGraphReaders))]
public sealed class P2bProbeTests
{
	sealed record Entry(string Corpus, string Label, string Host, string Method, IReadOnlyList<string> Inputs, Func<RefusalParityMatrix.Build?> Compile)
	{
		public Func<Assembly, object>? Context { get; init; }
	}

	static string Output()
	{
		var directory = Environment.GetEnvironmentVariable("P2B_PROBE_OUT") ?? Path.Combine(Path.GetTempPath(), "p2b-probe");

		Directory.CreateDirectory(directory);

		return directory;
	}

	static IEnumerable<Entry> Exhaustive()
	{
		var inputs = RefusalParityExhaustive.Inputs(5);

		foreach (var seed in new[] { 1, 2, 3, 4 })
		{
			var random = new Random(seed * 7919 + 1);

			for (var draw = 1; draw <= 5; draw++)
			{
				var grammar = ReferenceDifferentialTests.Generate(random);

				yield return new Entry("exhaustive", $"seed {seed} draw {draw}", "Grammar", "ParseStart", inputs,
					() => RefusalParityMatrix.Compile(grammar, RefusalParityMatrix.Methods));
			}
		}
	}

	static IEnumerable<Entry> Pinned()
	{
		foreach (var (name, row) in RefusalParityRowsTests.Rows.OrderBy(static one => one.Key, StringComparer.Ordinal))
			yield return new Entry("pinned", name, "Grammar", row.Method, [row.Input],
				() => RefusalParityMatrix.Compile(row.Grammar, RefusalParityMatrix.Methods));
	}

	static IEnumerable<Entry> Web(int most)
	{
		RefusalParityMatrix.Build? build = null;

		RefusalParityMatrix.Build? Package()
		{
			return build ??= RefusalParityMatrix.Package(Path.Combine("src", "DotGram.Web"), RefusalParityMatrix.Methods);
		}

		foreach (var entry in RefusalParity.Web)
			yield return new Entry("web", $"{entry.File}.{entry.Method}", entry.Host, entry.Method,
				RefusalParityCorpus.Spread(RefusalParity.Inputs(entry.Seeds, 5000), most), Package);
	}

	/// <summary>The packages the matrix reads over characters, where they ship over kinds: the reading the model reads.</summary>
	static IEnumerable<Entry> Packages(int most)
	{
		var builds = new Dictionary<string, Func<RefusalParityMatrix.Build?>>(StringComparer.Ordinal);

		foreach (var entry in RefusalParity.Packages.Where(static one => one.OverCharacters && !one.Directory.Contains("Finance", StringComparison.Ordinal)))
		{
			if (!builds.TryGetValue(entry.Directory, out var compile))
			{
				RefusalParityMatrix.Build? build = null;
				var directory = entry.Directory;

				builds[directory] = compile = () => build ??= RefusalParityMatrix.Package(directory, RefusalParityMatrix.Methods, overCharacters: true);
			}

			yield return new Entry("packages", $"{entry.Host[(entry.Host.LastIndexOf('.') + 1)..]}.{entry.Method}", entry.Host, entry.Method,
				RefusalParityCorpus.Spread(RefusalParity.Inputs(entry.Seeds, 5000), most), compile) { Context = entry.Context };
		}
	}

	/// <summary>Every static field of that name in the assembly, nested types included.</summary>
	static List<FieldInfo> Fields(Assembly assembly, string name)
	{
		return [.. assembly.GetTypes()
			.Select(type => type.GetField(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
			.Where(static one => one is not null)
			.Select(static one => one!)];
	}

	static long Sum(List<FieldInfo> fields)
	{
		return fields.Sum(static one => (long)one.GetValue(null)!);
	}

	static readonly List<string> Images = [];

	/// <summary>What every entry's methods answer through every form, one line a cell; with the give-back counts.</summary>
	static List<string> Cells(IReadOnlyList<Entry> entries, bool gaveKeeps, List<string>? gave)
	{
		var lines  = new List<string>();
		var builds = new Dictionary<Func<RefusalParityMatrix.Build?>, RefusalParityMatrix.Build?>();

		foreach (var entry in entries)
		{
			if (!builds.TryGetValue(entry.Compile, out var build))
			{
				builds[entry.Compile] = build = entry.Compile();
				Images.Add($"{entry.Corpus}\t{entry.Label}\t{build?.Image.Length ?? -1}");
			}

			if (build is null)
			{
				lines.Add($"{entry.Corpus}\t{entry.Label}\t-\t-\tnot compiled");

				continue;
			}

			var context = new System.Runtime.Loader.AssemblyLoadContext("p2b-probe", isCollectible: true);

			try
			{
				using var stream = new MemoryStream(build.Image, writable: false);

				var assembly = context.LoadFromStream(stream);
				var keeps    = Fields(assembly, "ProbeGaveKeeps_DotGram");
				var calls    = Fields(assembly, "ProbeGaveCalls_DotGram");
				var moved    = Fields(assembly, "ProbeGaveMoved_DotGram");
				var starved  = Fields(assembly, "ProbeGaveStarved_DotGram");

				foreach (var one in keeps)
					one.SetValue(null, gaveKeeps);

				var host = assembly.GetType(entry.Host)!;

				foreach (var input in entry.Inputs)
				{
					var ascii = input.All(static c => c < 0x80);
					var (c0, m0, s0) = (Sum(calls), Sum(moved), Sum(starved));

					var told = entry.Context is { } make ? () => make(assembly) : (Func<object>?)null;

					foreach (var cell in RefusalParityMatrix.Ask(host, build.Plans[entry.Host], input, [null, 1], entry.Method, told))
					{
						if (cell.Ran != RefusalParityMatrix.Methods)
							continue;

						if (!ascii && (cell.Form.Contains("Byte", StringComparison.Ordinal) || cell.Form.Contains("Stream", StringComparison.Ordinal) ||
							cell.Form.Contains("ReadOnlyMemory", StringComparison.Ordinal)))
							continue;

						lines.Add($"{entry.Corpus}\t{entry.Label}\t{RefusalParity.Escape(input)}\t{cell.Form}\t{cell.Success}\t{cell.Outcome}\t{cell.Position}\t{RefusalParity.Escape(cell.Error ?? "")}");
					}

					if (gave is not null)
						gave.Add($"{entry.Corpus}\t{entry.Label}\t{RefusalParity.Escape(input)}\t{Sum(calls) - c0}\t{Sum(moved) - m0}\t{Sum(starved) - s0}\t{(keeps.Count > 0 ? "gave" : "no gave")}");
				}
			}
			finally
			{
				context.Unload();
			}
		}

		return lines;
	}

	static IReadOnlyList<Entry> Corpus(string name, int most)
	{
		return name switch
		{
			"exhaustive" => [.. Exhaustive()],
			"pinned"     => [.. Pinned()],
			"packages"   => [.. Packages(most)],
			_            => [.. Web(most)],
		};
	}

	static string Compare(string what, List<string> base_, List<string> variant)
	{
		var differing = new List<string>();

		for (var i = 0; i < Math.Max(base_.Count, variant.Count); i++)
		{
			var one = i < base_.Count ? base_[i] : "(none)";
			var two = i < variant.Count ? variant[i] : "(none)";

			if (!string.Equals(one, two, StringComparison.Ordinal))
				differing.Add($"BASE    {one}\nVARIANT {two}");
		}

		return $"{what}: {base_.Count} cells compared, {differing.Count} differing\n" + string.Join("\n", differing.Take(10)) + "\n";
	}

	/// <summary>2a and 2b: base against the scan call off and against the give-back keeping the position.</summary>
	[Theory]
	[InlineData("exhaustive")]
	[InlineData("pinned")]
	[InlineData("web")]
	[InlineData("packages")]
	public void Scan_off_and_gave_keeping_the_position(string corpus)
	{
		var directory = Output();
		var entries   = Corpus(corpus, 1000);
		var gave      = new List<string>();
		var base_     = Cells(entries, gaveKeeps: false, gave);
		var keeping   = Cells(entries, gaveKeeps: true, null);

		Environment.SetEnvironmentVariable("DOTGRAM_PROBE_NOSCAN", "1");

		List<string> scanless;

		try
		{
			scanless = Cells(Corpus(corpus, 1000), gaveKeeps: false, null);
		}
		finally
		{
			Environment.SetEnvironmentVariable("DOTGRAM_PROBE_NOSCAN", null);
		}

		File.WriteAllLines(Path.Combine(directory, $"{corpus}.base.tsv"), base_);
		File.WriteAllLines(Path.Combine(directory, $"{corpus}.gavekeeps.tsv"), keeping);
		File.WriteAllLines(Path.Combine(directory, $"{corpus}.noscan.tsv"), scanless);
		File.WriteAllLines(Path.Combine(directory, $"{corpus}.gave-counts.tsv"), gave);

		var moves = gave.Select(static one => one.Split('\t')).Where(static one => one.Length == 7).ToList();
		var report = Compare($"{corpus} 2a scan off", base_, scanless) + Compare($"{corpus} 2b gave keeps", base_, keeping) +
			$"{corpus} gave: {moves.Count} inputs, {moves.Sum(static one => long.Parse(one[3], System.Globalization.CultureInfo.InvariantCulture))} calls, " +
			$"{moves.Sum(static one => long.Parse(one[4], System.Globalization.CultureInfo.InvariantCulture))} calls moved the position back, " +
			$"{moves.Sum(static one => long.Parse(one[5], System.Globalization.CultureInfo.InvariantCulture))} put the ran-out flag back, " +
			$"{moves.Count(static one => one[4] != "0")} inputs with a position moved back, " +
			$"{entries.Select(static one => one.Label).Distinct().Count()} entries\n";

		File.WriteAllLines(Path.Combine(directory, $"{corpus}.images.tsv"), Images);
		File.WriteAllText(Path.Combine(directory, $"{corpus}.report.txt"), report);
		Assert.Fail(report);
	}

	/// <summary>2c: the model with a look behind recording as a quiet record and as an ordinary empty place, against base methods.</summary>
	[Theory]
	[InlineData("exhaustive")]
	[InlineData("pinned")]
	[InlineData("web")]
	[InlineData("packages")]
	public void Behind_quiet_against_an_empty_place(string corpus)
	{
		var directory = Output();
		var entries   = Corpus(corpus, 1000);
		var methods   = Cells(entries, gaveKeeps: false, null)
			.Select(static one => one.Split('\t'))
			.Where(static one => one.Length == 8 && one[3].StartsWith("Try", StringComparison.Ordinal) && one[3].EndsWith("(String)", StringComparison.Ordinal))
			.GroupBy(static one => (one[1], one[2]))
			.ToDictionary(static one => one.Key, static one => one.First());
		var lines   = new List<string>();
		var counts  = new SortedDictionary<string, int>(StringComparer.Ordinal);
		var graphs  = new Dictionary<Func<RefusalParityMatrix.Build?>, RefusalParityMatrix.Build?>();

		void Count(string key)
		{
			counts[key] = counts.GetValueOrDefault(key) + 1;
		}

		foreach (var entry in entries)
		{
			if (!graphs.TryGetValue(entry.Compile, out var build))
				graphs[entry.Compile] = build = entry.Compile();

			if (build is null || !build.Graphs.TryGetValue(entry.Host, out var graph))
				continue;

			var rule = RefusalParity.Published(graph, entry.Method);

			foreach (var input in entry.Inputs)
			{
				if (!methods.TryGetValue((entry.Label, RefusalParity.Escape(input)), out var cell))
					continue;

				var answers = new DiagnosticModel.Answer?[3];
				var unread  = false;

				for (var variant = 0; variant < 3; variant++)
				{
					DiagnosticModel.BehindRecords.Value = variant;

					try
					{
						answers[variant] = DiagnosticModel.Read(graph, rule, input);
					}
					catch (DiagnosticModel.CannotInterpret)
					{
						unread = true;
					}
					finally
					{
						DiagnosticModel.BehindRecords.Value = 0;
					}
				}

				if (unread)
				{
					Count($"{corpus}\tmodel cannot read");

					continue;
				}

				Count($"{corpus}\tmodel reads");

				// The cells where a look behind's record stands at the furthest place, in either variant.
				var behind = answers.Skip(1).Any(static answer => !answer!.IsSuccess && answer.Records.Any(one =>
					one.Place is Node.Behind && one.Position == answer.Position &&
					one.Fate is not (DiagnosticModel.Fate.LookHeld or DiagnosticModel.Fate.Unnamed)));

				if (!behind)
					continue;

				Count($"{corpus}\tbehind at the furthest place");

				var names = new[] { "nothing (today)", "quiet", "empty place" };

				for (var variant = 0; variant < 3; variant++)
				{
					var answer = answers[variant]!;
					var shapes = RefusalParity.Differences(answer, bool.Parse(cell[4]), cell[5], long.Parse(cell[6], System.Globalization.CultureInfo.InvariantCulture), cell[7].Length == 0 ? null : cell[7], out _);

					Count($"{corpus}\t{names[variant]}\t{(shapes.Count == 0 ? "equals base" : "differs from base")}");

					if (shapes.Count > 0)
						lines.Add($"{corpus}\t{entry.Label}\t{RefusalParity.Escape(input)}\t{names[variant]}\tbase: {cell[5]}@{cell[6]} {cell[7]}\tmodel: {RefusalParity.Escape(answer.ToString())}\t{string.Join(", ", shapes)}");
				}
			}
		}

		File.WriteAllLines(Path.Combine(directory, $"{corpus}.behind.tsv"), lines);

		var report = string.Join("\n", counts.Select(static one => $"{one.Key}\t{one.Value}")) + "\n" + string.Join("\n", lines.Take(30)) + "\n";

		File.WriteAllText(Path.Combine(directory, $"{corpus}.behind-report.txt"), report);
		Assert.Fail(report);
	}

	/// <summary>2e: which hosts' composed grammars hold a recovery, and which machines read each host's publications as the build compiles them.</summary>
	[Fact]
	public void Inventory()
	{
		var lines = new List<string>();

		foreach (var grammar in ExponentialRepetitionTests.Grammars(SourceRoot.Directory).OrderBy(static one => one.Name, StringComparer.Ordinal))
		{
			foreach (var lexical in grammar.Modes.Distinct())
			{
				try
				{
					var graph = ExponentialRepetitionTests.Built(grammar, lexical, out _);

					var behinds = graph.Bodies.Values.Concat(graph.Trivia.Values).SelectMany(NodeWalk.Descendants).Count(static one => one is Node.Behind);
					var glues   = graph.Bodies.Values.SelectMany(NodeWalk.Descendants).Count(static one => one is Node.Glue);

					if (behinds + glues > 0)
						lines.Add($"behind\t{grammar.Name}\t{(lexical ? "kinds" : "characters")}\t{behinds} behind\t{glues} glue");

					if (graph.Recoveries.Count > 0)
						lines.Add($"recover\t{grammar.Name}\t{(lexical ? "kinds" : "characters")}\t{graph.Recoveries.Count}\t{string.Join(", ", grammar.Included.Select(static one => one.Name))}");
				}
				catch (Exception error)
				{
					lines.Add($"not built\t{grammar.Name}\t{error.GetType().Name}");
				}
			}
		}

		foreach (var package in new[] { "DotGram.Web", "DotGram.Sql", "DotGram.ExpressionLanguage", "DotGram.Finance", "DotGram.Markdown", "DotGram.QueryLanguage" })
		{
			RefusalParityMatrix.Build build;

			try
			{
				build = RefusalParityMatrix.Package(Path.Combine("src", package), RefusalParityMatrix.Flat);
			}
			catch (Exception error)
			{
				lines.Add($"package\t{package}\tnot compiled: {error.GetType().Name}: {error.Message.Split('\n')[0]}");

				continue;
			}

			foreach (var (host, plans) in build.Plans.OrderBy(static one => one.Key, StringComparer.Ordinal))
				foreach (var machine in plans)
					lines.Add($"machine\t{host}\t{machine.Strategy}\t{machine.Name}\t{string.Join(" ", machine.Publications.Select(static one => one.MethodName))}");

			foreach (var (host, graph) in build.Graphs.OrderBy(static one => one.Key, StringComparer.Ordinal))
				lines.Add($"host\t{host}\trecoveries {graph.Recoveries.Count}\tover kinds {build.OverKinds.Contains(host)}");
		}

		File.WriteAllLines(Path.Combine(Output(), "inventory.tsv"), lines);
		Assert.Fail(string.Join("\n", lines.Take(400)));
	}
}
