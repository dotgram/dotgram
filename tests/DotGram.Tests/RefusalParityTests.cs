using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The shipped grammars refused, held to the diagnostic model: how many of the messages they say would change under the one
/// rule for what a refusal names, and why.
/// </summary>
public sealed class RefusalParityTests
{
	/// <summary>The graph of each grammar of the web package, by the class that hosts it.</summary>
	static readonly Lazy<Dictionary<string, RecognitionGraph>> WebGraphs = new(static () =>
	{
		var graphs = new Dictionary<string, RecognitionGraph>(StringComparer.Ordinal);

		foreach (var grammar in ExponentialRepetitionTests.Grammars(Path.Combine(SourceRoot.Directory, "src", "DotGram.Web")))
			if (grammar.Name.Split(':')[0] is var file && file.StartsWith("Rfc", StringComparison.Ordinal) && grammar.Modes.Contains(false))
				graphs.TryAdd(Path.GetFileNameWithoutExtension(file), ExponentialRepetitionTests.Built(grammar, lexical: false, out _));

		return graphs;
	});

	/// <summary>The web package compiled for each machine, once for the run.</summary>
	internal static readonly Lazy<RefusalParityMatrix.Build[]> WebBuilds = new(static () =>
		[.. RefusalParityMatrix.Machines.Select(static machine => RefusalParityMatrix.Package(Path.Combine("src", "DotGram.Web"), machine))]);

	/// <summary>
	/// Every publication of the web package read by methods, by the engine and by the flat machine, through every form, over
	/// a spread of the review harness's inputs: the outcome, the place and the value are one everywhere, and how the
	/// messages stand against the model and one another may only improve on the ratchet.
	/// </summary>
	[Fact]
	public void The_web_publications_answer_alike_on_every_machine_and_form()
	{
		var entries = RefusalParity.Web.Select(static one => new RefusalParityCorpus.Entry(one.Host, one.Method, one.Seeds)).ToList();
		var result  = RefusalParityCorpus.Read("main", WebBuilds.Value, entries, most: 150, bufferSizes: [null, 1]);

		if (RefusalParity.ReportDirectory() is { } directory)
		{
			File.WriteAllLines(Path.Combine(directory, "RefusalParity.ratchet.main.tsv"), RefusalParityCorpus.Lines(result.Counts));
			File.WriteAllLines(Path.Combine(directory, "refusal-matrix-rows.main.tsv"), result.Rows);
		}

		TestContext.Current.TestOutputHelper?.WriteLine($"{result.Cells} cells");

		Assert.True(result.Cells > 0);
		Assert.True(result.Broken.Count == 0, string.Join("\n", result.Broken));

		var moved = RefusalParityCorpus.Moved(result.Counts);

		Assert.True(moved.Count == 0, string.Join("\n", moved));
	}

	/// <summary>
	/// Grammars nobody wrote, a few of each of a fixed list of seeds, read by every machine through every form over every
	/// input of at most five characters, each with the outcome and the place the model gives; the messages may only improve
	/// on the ratchet. The slow suite sweeps more seeds, with the tables off as well.
	/// </summary>
	[Fact]
	public void Grammars_nobody_wrote_answer_as_the_model_on_every_short_input()
	{
		var result = RefusalParityCorpus.Empty();

		foreach (var seed in new[] { 1, 2, 3, 4 })
			result = RefusalParityExhaustive.Sweep("exhaustive", seed, draws: 5, [(true, true)], [null, 1, 2, 3], longest: 5, result);

		if (RefusalParity.ReportDirectory() is { } directory)
		{
			File.WriteAllLines(Path.Combine(directory, "RefusalParity.ratchet.exhaustive.tsv"), RefusalParityCorpus.Lines(result.Counts));
			File.WriteAllLines(Path.Combine(directory, "refusal-matrix-rows.exhaustive.tsv"), result.Rows);
		}

		TestContext.Current.TestOutputHelper?.WriteLine($"{result.Cells} cells");

		Assert.True(result.Cells > 0);
		Assert.True(result.Broken.Count == 0, string.Join("\n", result.Broken));

		var moved = RefusalParityCorpus.Moved(result.Counts);

		Assert.True(moved.Count == 0, string.Join("\n", moved));
	}

	/// <summary>
	/// Which rules read one lexeme, as the model tells it from docs/syntax.md §7.5 on its own, beside what the machines ask
	/// (<c>Machine.ReadsOneLexeme</c>), over every grammar of the repository read over characters. Every rule they tell
	/// apart is written to <c>CENSUS_REPORT</c> where it is set (<c>lexeme-classification.tsv</c>), and none may be: the
	/// rule is one classification, and a disagreement is a defect of one of the two.
	/// </summary>
	[Fact]
	public void The_model_and_the_machines_tell_the_same_rules_lexemes()
	{
		var rows = new List<string>();
		var told = 0;

		foreach (var grammar in ExponentialRepetitionTests.Grammars(Path.Combine(SourceRoot.Directory, "src")))
		{
			if (!grammar.Modes.Contains(false))
				continue;

			var graph   = ExponentialRepetitionTests.Built(grammar, lexical: false, out _);
			var machine = new DotGram.Grammar.Emit.Machine(graph, new DotGram.Grammar.Emit.ResultTypes(graph, "Grammar", null),
				new DotGram.Grammar.Emit.MachineSettings());
			var model   = DiagnosticModel.Lexemes.Of(graph);

			foreach (var rule in graph.Bodies.Keys.OrderBy(static one => one.Name, StringComparer.Ordinal))
			{
				told++;

				var ours   = model.Reads(rule);
				var theirs = machine.ReadsOneLexeme(rule);

				if (ours != theirs)
					rows.Add($"{grammar.Name}\t{rule.Name}\tmodel {(ours ? "lexeme" : "not")}\tmachines {(theirs ? "lexeme" : "not")}");
			}
		}

		if (RefusalParity.ReportDirectory() is { } directory)
			File.WriteAllLines(Path.Combine(directory, "lexeme-classification.tsv"), rows);

		foreach (var row in rows)
			TestContext.Current.TestOutputHelper?.WriteLine(row);

		Assert.True(told > 0);
		Assert.Empty(rows);
	}

	/// <summary>The graph of a grammar of the web package, by the class that hosts it.</summary>
	internal static RecognitionGraph WebGraph(string host)
	{
		return WebGraphs.Value[host];
	}

	/// <summary>What a shipped publication answers a text: its outcome, where, and what it says.</summary>
	static (bool Success, string Outcome, long Position, string? Error) Shipped(MethodInfo method, string input)
	{
		var match = method.Invoke(null, [input])!;
		var type  = match.GetType();

		return (
			(bool)type.GetProperty("IsSuccess")!.GetValue(match)!,
			type.GetProperty("Outcome")!.GetValue(match)!.ToString()!,
			Convert.ToInt64(type.GetProperty("Position")!.GetValue(match), System.Globalization.CultureInfo.InvariantCulture),
			(string?)type.GetProperty("Error")!.GetValue(match));
	}

	/// <summary>
	/// A census row's counts as the table lists them: the refusals the model could not interpret beside those it did, so
	/// that what changed is read against how many were asked.
	/// </summary>
	static string Columns(int[] counts)
	{
		return string.Join("\t", counts.Take(3).Append(counts[1] - counts[2]).Concat(counts.Skip(3)));
	}

	/// <summary>
	/// For each publication of the web package, how many of the messages it ships (the build as it is) the model words
	/// otherwise, split by shape, and how many of those begin to name spacing; beside them, how many refusals the model
	/// interpreted and how many it could not (a guard it cannot ask that the refusal depends on), which is what "changed"
	/// is out of. Written to <c>CENSUS_REPORT</c> where it is set, as <c>refusal-census.tsv</c> with the readings beside it
	/// in <c>refusal-census-rows.tsv</c>.
	/// </summary>
	[Fact]
	public void The_census_of_what_the_rule_would_change_in_the_web_messages()
	{
		var report = RefusalParity.ReportDirectory();
		var most   = report is null ? 300 : 5000;
		var lines  = new List<string> { "entry\treadings\trefused\tinterpreted\tnot interpreted\tchanged\tspacing\t" + string.Join("\t", RefusalParity.Shapes) + "\tguards taken to hold" };
		var rows   = new List<string> { "entry\tinput\tshipped\tmodel\tshapes" };
		var totals = new int[6 + RefusalParity.Shapes.Length];

		foreach (var entry in RefusalParity.Web)
		{
			var graph   = WebGraphs.Value[entry.File];
			var rule    = RefusalParity.Published(graph, entry.Method);
			var method  = typeof(DotGram.Web.Rfc9110).Assembly.GetType(entry.Host, throwOnError: true)!.GetMethod("Try" + entry.Method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)])!;
			var counts  = new int[6 + RefusalParity.Shapes.Length];

			foreach (var input in RefusalParity.Inputs(entry.Seeds, most))
			{
				var shipped = Shipped(method, input);

				counts[0]++;

				if (shipped.Success)
					continue;

				counts[1]++;

				// Where the reading meets a guard it cannot ask, it is read again taking the guard to hold, and counted only
				// where it then refuses at the place and with the outcome the shipped parser did: a guard that said no there
				// would have taken the reading elsewhere.
				DiagnosticModel.Answer model;

				try
				{
					model = DiagnosticModel.Read(graph, rule, input);
				}
				catch (DiagnosticModel.CannotInterpret)
				{
					try
					{
						model = DiagnosticModel.Read(graph, rule, input, guardsHold: true);
					}
					catch (DiagnosticModel.CannotInterpret)
					{
						continue;
					}

					if (model.IsSuccess || model.Position != shipped.Position || model.Outcome.ToString() != shipped.Outcome ||
						model.GuardsAssumedAt.Contains(model.Position))
						continue;
				}

				counts[2]++;
				counts[5 + RefusalParity.Shapes.Length] += model.Assumed ? 1 : 0;

				var shapes = RefusalParity.Differences(model, shipped.Success, shipped.Outcome, shipped.Position, shipped.Error, out var space);

				if (shapes.Count == 0)
					continue;

				counts[3]++;
				counts[4] += space ? 1 : 0;

				foreach (var shape in shapes)
					counts[5 + Array.IndexOf(RefusalParity.Shapes, shape)]++;

				rows.Add($"{entry.File}.{entry.Method}\t{RefusalParity.Escape(input)}\t{RefusalParity.Escape($"{shipped.Outcome}@{shipped.Position} {shipped.Error}")}\t{RefusalParity.Escape(model.ToString())}\t{string.Join(", ", shapes)}{(space ? ", spacing" : "")}");
			}

			lines.Add($"{entry.File}.{entry.Method}\t" + Columns(counts));

			for (var i = 0; i < counts.Length; i++)
				totals[i] += counts[i];
		}

		lines.Add("total\t" + Columns(totals));

		if (report is not null)
		{
			File.WriteAllLines(Path.Combine(report, "refusal-census.tsv"), lines);
			File.WriteAllLines(Path.Combine(report, "refusal-census-rows.tsv"), rows);
		}

		foreach (var line in lines)
			TestContext.Current.TestOutputHelper?.WriteLine(line);

		Assert.True(totals[2] > 0, "the model interpreted nothing");
	}
}
