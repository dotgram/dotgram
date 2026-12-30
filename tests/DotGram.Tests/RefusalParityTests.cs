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
[Collection(typeof(WebGraphReaders))]
public sealed class RefusalParityTests
{
	/// <summary>
	/// The classes that read the web package's graphs (<see cref="WebGraph"/>), one after another: a graph is shared, and
	/// a machine built of it fills the graph's caches, which are not written by two threads at once.
	/// </summary>
	[CollectionDefinition]
	public sealed class WebGraphReaders;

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
	/// Grammars with a word boundary, which is read as a look behind and ahead of a literal, and with a glue (<c>~</c>), over
	/// characters: read by every machine through every form over every input of at most five characters, each with the
	/// outcome and the place the model gives; the messages may only improve on the ratchet, each grammar's under its name.
	/// </summary>
	[Theory]
	[InlineData("word boundary", "wordboundary = ['a'..'c']\ntrivia = { ' '* }\nStart = (\"ab\" | 'c' & Word)* & eof\nWord = { ['a'..'c']+ }\nparse Start\n")]
	[InlineData("glue", "trivia = { ' '* }\nStart = (Pair | 'c')* & eof\nPair = 'a' ~ 'b' | 'a' & 'a'\nparse Start\n")]
	public void Grammars_with_a_word_boundary_or_a_glue_answer_as_the_model(string name, string grammar)
	{
		var builds = RefusalParityMatrix.Machines.Select(machine => RefusalParityMatrix.Compile(grammar, machine)).ToList();

		Assert.All(builds, static build => Assert.NotNull(build));

		var entry  = new RefusalParityCorpus.Entry("Grammar", "ParseStart", []);
		var inputs = RefusalParityExhaustive.Inputs(longest: 5);
		var result = RefusalParityCorpus.Read(
			name, [.. builds.Select(static build => build!)], [entry], _ => inputs, [null, 1], holdToModel: true, RefusalParityCorpus.Empty());

		if (RefusalParity.ReportDirectory() is { } directory)
			File.WriteAllLines(Path.Combine(directory, $"RefusalParity.ratchet.{name.Replace(' ', '-')}.tsv"), RefusalParityCorpus.Lines(result.Counts));

		TestContext.Current.TestOutputHelper?.WriteLine($"{result.Cells} cells");

		Assert.True(result.Cells > 0);
		Assert.True(result.Broken.Count == 0, string.Join("\n", result.Broken));

		var moved = RefusalParityCorpus.Moved(result.Counts);

		Assert.True(moved.Count == 0, string.Join("\n", moved));
	}

	/// <summary>
	/// The shape of an expression language over characters, with words of rules one inside the other: a recursive
	/// <c>Value</c> with words of its own, an <c>Identifier</c> with words inside it, a rule that only forwards a call,
	/// and a block whose lines have words of their own beside the closing brace. The methods say what the model says in
	/// every cell, message included: over every input of at most five of the grammar's characters, and over longer
	/// ones with each of their beginnings. The second grammar's trivia is a call of a rule, spacing or a comment, which
	/// the grammar also calls outside its trivia: what the trivia begins with is named only where the input ran out,
	/// never by a place beside it.
	/// </summary>
	[Theory]
	[InlineData("spacing", "{}a;+() ", "'n'", "trivia = { ' '* }")]
	[InlineData("comment", "{}a;+#%!", "Lexical.Comment", "using Lexical;\nnamespace Lexical\n{\n\ttrivia = none\n\tSeparator = (Comment | ' ')+\n\tComment = '#' & [^ '!']* & '!'\n}\ntrivia = { Separator? }")]
	public void The_methods_say_as_the_model_words_of_rules_one_inside_the_other(string name, string alphabet, string noted, string trivia)
	{
		const string rules = """
			Start = Head? & Block & eof
			Head = Signed? & 'k' | 'm' & ';' | 'n' & ';' | 'o' & ';' | 'q' & ';'
			Signed = '+' & ';'
			Block = '{' & Line* & '}'
			Line on fail "Expected a statement or '}'." = Item & ';' | Block | '%' & @NOTED@
			Item = Value
			Value on fail "Expected an expression." = Operand & ('+' & Operand)*
			Operand = Identifier | '(' & Value & ')'
			Identifier on fail "Expected a name." = { ['a'..'c']+ }
			parse Start
			""";

		var grammar = trivia + "\n" + rules.Replace("@NOTED@", noted);

		var builds = new[] { RefusalParityMatrix.Methods, RefusalParityMatrix.Flat }
			.Select(machine => RefusalParityMatrix.Compile(grammar, machine)).ToList();

		Assert.All(builds, static build => Assert.NotNull(build));

		var inputs = new List<string> { "" };
		var last   = new List<string> { "" };

		for (var length = 1; length <= 5; length++)
		{
			last = last.SelectMany(stem => alphabet.Select(letter => stem + letter)).ToList();

			inputs.AddRange(last);
		}

		foreach (var longer in new[] { "{ a; (b + c); { a + (a); } }", "{ ((a)) + b; ; }", "{ a + ; }", "{ { a b } }", "{ #x! a; #! b }", "{ a; #x", "{ %#! z", "{ % n }" })
			for (var length = 6; length <= longer.Length; length++)
				inputs.Add(longer.Substring(0, length));

		var entry  = new RefusalParityCorpus.Entry("Grammar", "ParseStart", []);
		var result = RefusalParityCorpus.Read(
			"expression shape " + name, [.. builds.Select(static build => build!)], [entry], _ => inputs, [null, 1], holdToModel: true,
			RefusalParityCorpus.Empty());

		var methods = result.Rows.Where(static row => row.Contains("\t" + RefusalParityMatrix.Methods + "\t", StringComparison.Ordinal)).ToList();
		var unread  = result.Counts.Keys.Where(static key => key.Contains("cannot read", StringComparison.Ordinal) ||
			key.Contains(RefusalParityMatrix.Methods + "\tforms word otherwise", StringComparison.Ordinal)).ToList();

		Assert.True(result.Cells > 0);
		Assert.True(result.Broken.Count == 0, string.Join("\n", result.Broken));
		Assert.True(methods.Count == 0, $"{methods.Count} inputs:\n" + string.Join("\n", methods.Take(30)));
		Assert.True(unread.Count == 0, string.Join("\n", unread));
		Assert.Contains(result.Counts, static one => one.Key.EndsWith("\trefused\t", StringComparison.Ordinal) && one.Value > 1000);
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
		var words  = new List<string> { Wording.Header };
		var all    = new Wording();

		foreach (var entry in RefusalParity.Web)
		{
			var graph   = WebGraphs.Value[entry.File];
			var rule    = RefusalParity.Published(graph, entry.Method);
			var method  = typeof(DotGram.Web.Rfc9110).Assembly.GetType(entry.Host, throwOnError: true)!.GetMethod("Try" + entry.Method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)])!;
			var counts  = new int[6 + RefusalParity.Shapes.Length];
			var worded  = new Wording();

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

				worded.Opener(model);
				all.Opener(model);

				var shapes = RefusalParity.Differences(model, shipped.Success, shipped.Outcome, shipped.Position, shipped.Error, out var space);

				if (shapes.Count == 0)
					continue;

				counts[3]++;
				counts[4] += space ? 1 : 0;

				worded.Changed(entry.File + "." + entry.Method, model, shipped.Error);
				all.Changed(entry.File + "." + entry.Method, model, shipped.Error);

				foreach (var shape in shapes)
					counts[5 + Array.IndexOf(RefusalParity.Shapes, shape)]++;

				rows.Add($"{entry.File}.{entry.Method}\t{RefusalParity.Escape(input)}\t{RefusalParity.Escape($"{shipped.Outcome}@{shipped.Position} {shipped.Error}")}\t{RefusalParity.Escape(model.ToString())}\t{string.Join(", ", shapes)}{(space ? ", spacing" : "")}");
			}

			lines.Add($"{entry.File}.{entry.Method}\t" + Columns(counts));
			words.Add($"{entry.File}.{entry.Method}\t" + worded);

			for (var i = 0; i < counts.Length; i++)
				totals[i] += counts[i];
		}

		lines.Add("total\t" + Columns(totals));
		words.Add("total\t" + all);

		if (report is not null)
		{
			File.WriteAllLines(Path.Combine(report, "refusal-census.tsv"), lines);
			File.WriteAllLines(Path.Combine(report, "refusal-census-rows.tsv"), rows);
			File.WriteAllLines(Path.Combine(report, "refusal-census-wording.tsv"), words);
		}

		foreach (var line in lines.Concat(words))
			TestContext.Current.TestOutputHelper?.WriteLine(line);


		Assert.True(totals[2] > 0, "the model interpreted nothing");
	}

	/// <summary>
	/// How the messages the model words otherwise read, against the shipped ones: how many, how many distinct texts, how
	/// many begin with spacing, how many name a quote first and then what a quoted text reads (a class or a backslash)
	/// without the quote last, how many order the items both name (spacing aside) otherwise; and, over every refusal the
	/// model interpreted, how many name <c>'('</c> (the opening of a comment in the mail grammars), and where it stands
	/// in the list (1-based, of how many).
	/// </summary>
	sealed class Wording
	{
		public const string Header = "entry\tchanged\tdistinct texts\tspacing first\tquote before quoted content\tcontent reordered\tname '('\t'(' first\twhere '(' stands";

		/// <summary>What a message names that is spacing, as its items are written.</summary>
		static readonly System.Text.RegularExpressions.Regex Spacing = new(
			@"^(Wsp|Ows|Fws|""\\r\\n""|' '|'\\t'|\[(?:'\\t'|' '|'\\n'|'\\r'|'\\t'\.\.'\\n'|\s|\|)+\])$");

		readonly HashSet<string> _texts = new(StringComparer.Ordinal);

		readonly SortedDictionary<string, int> _where = new(StringComparer.Ordinal);

		int _changed, _spacingFirst, _quoteFirst, _reordered, _opener, _openerFirst;

		public void Changed(string entry, DiagnosticModel.Answer model, string? shipped)
		{
			_changed++;
			_texts.Add($"{entry}\t{shipped}\t{model.Message}");

			var ours   = model.Expected;
			var theirs = RefusalParity.Items(shipped, model.Vocabulary);

			if (ours.Count > 0 && Spacing.IsMatch(ours[0]))
				_spacingFirst++;

			if (ours.Count > 1 && ours[0] == "'\"'" && ours[^1] != "'\"'" && ours.Skip(1).Any(static one => one.StartsWith('[') || one == "'\\\\'"))
				_quoteFirst++;

			if (ours.Count > 0 && theirs.Count > 0)
			{
				var common = theirs.Where(one => ours.Contains(one) && !Spacing.IsMatch(one)).ToList();

				if (!common.SequenceEqual(ours.Where(common.Contains)))
					_reordered++;
			}
		}

		public void Opener(DiagnosticModel.Answer model)
		{
			if (model.IsSuccess)
				return;

			var at = -1;

			for (var i = 0; i < model.Expected.Count; i++)
				if (model.Expected[i] == "'('")
					at = i;

			if (at < 0)
				return;

			_opener++;
			_openerFirst += at == 0 ? 1 : 0;

			var key = $"{at + 1} of {model.Expected.Count}";

			_where[key] = _where.TryGetValue(key, out var count) ? count + 1 : 1;
		}

		public override string ToString()
		{
			return $"{_changed}\t{_texts.Count}\t{_spacingFirst}\t{_quoteFirst}\t{_reordered}\t{_opener}\t{_openerFirst}\t" +
				string.Join(", ", _where.Select(static one => $"{one.Key}: {one.Value}"));
		}
	}
}
