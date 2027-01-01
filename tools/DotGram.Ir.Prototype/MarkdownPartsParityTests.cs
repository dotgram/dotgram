using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;

using DotGram.Grammar.Ir;

using Xunit;

namespace DotGram.Ir.Prototype;

/// <summary>
/// A probe: the publications of the Markdown inline grammar that the tree lowers whole — a link's
/// title, a link's label and a literal text — read by the evaluator and by the printed TypeScript
/// with a hand-written host, held to the C# parser on texts cut out of the CommonMark examples.
/// </summary>
public sealed class MarkdownPartsParityTests(ITestOutputHelper output)
{
	static readonly Assembly Markdown = Assembly.Load(new AssemblyName("DotGram.Markdown"));

	static readonly Type Inlines = Markdown.GetType("DotGram.Markdown.MarkdownInlines", throwOnError: true)!;

	static readonly MethodInfo IsLabel = Inlines.GetMethod("IsLabel", BindingFlags.NonPublic | BindingFlags.Static)!;

	static readonly MethodInfo Reference = Markdown.GetType("DotGram.Markdown.Entities", throwOnError: true)!.GetMethod("Reference", BindingFlags.Public | BindingFlags.Static)!;

	/// <summary>The host of the three publications, answered by the C# parser's own code.</summary>
	sealed class PartsHost : IIrHost
	{
		public object? Construct(IrFragment fragment, object?[] arguments)
		{
			return fragment.Text switch
			{
				"(string.Concat(parts))"                    => string.Concat(((IEnumerable)arguments[0]!).Cast<object?>().Select(static one => (string)one!)),
				"(c.Length == 0 ? \"\\\\\" : c)"            => ((string)arguments[0]!).Length == 0 ? "\\" : arguments[0],
				"(Entities.Reference(body) ?? \"&\" + body)" => (string?)Reference.Invoke(null, [arguments[0]]) ?? "&" + (string)arguments[0]!,
				_                                           => throw new InvalidOperationException("No construction for " + fragment.Text),
			};
		}

		public bool Guard(IrFragment fragment, object?[] arguments)
		{
			return fragment.Text == "(IsLabel(label))"
				? (bool)IsLabel.Invoke(null, [arguments[0]])!
				: throw new InvalidOperationException("No guard for " + fragment.Text);
		}
	}

	/// <summary>The examples' Markdown, read as the Markdown tests read the specification: a fence of 32 backticks, the text, a dot, the HTML.</summary>
	static List<string> Examples()
	{
		var lines    = File.ReadAllText(Path.Combine(Graphs.Repository, "tests", "Corpus", "CommonMark", "spec.txt")).Split('\n');
		var fence    = new string('`', 32) + " example";
		var examples = new List<string>();

		for (var i = 0; i < lines.Length; i++)
		{
			if (lines[i] != fence)
				continue;

			var text = new StringBuilder();

			for (i++; lines[i] != "."; i++)
				text.Append(lines[i]).Append('\n');

			examples.Add(text.ToString().Replace('\u2192', '\t'));
		}

		return examples;
	}

	/// <summary>
	/// What each publication is read on: for a title or a label, the text from every character one may
	/// begin with to the end of its line and to where the C# parser's positional reading ends there;
	/// for a literal, every example whole and every line of each.
	/// </summary>
	static List<string> Inputs(string entry, List<string> examples)
	{
		var texts = new HashSet<string>(StringComparer.Ordinal) { "" };

		if (entry == "ParseLiteral")
		{
			foreach (var example in examples)
			{
				texts.Add(example);

				foreach (var line in example.Split('\n'))
					texts.Add(line);
			}

			return [.. texts.Order(StringComparer.Ordinal)];
		}

		var openers    = entry == "ParseLinkTitle" ? "\"'(" : "[";
		var positional = Inlines.GetMethod("Try" + entry, BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(int)])!;

		foreach (var example in examples)
		{
			for (var at = 0; at < example.Length; at++)
			{
				if (!openers.Contains(example[at]))
					continue;

				var end = example.IndexOf('\n', at);

				texts.Add(example[at..(end < 0 ? example.Length : end)]);
				texts.Add(example[at..Math.Min(example.Length, at + 120)]);

				var match = positional.Invoke(null, [example, at])!;

				if ((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!)
					texts.Add(example[at..(int)(long)match.GetType().GetProperty("Position")!.GetValue(match)!]);
			}
		}

		return [.. texts.Order(StringComparer.Ordinal)];
	}

	[Theory]
	[InlineData("ParseLinkTitle")]
	[InlineData("ParseLinkLabel")]
	[InlineData("ParseLiteral")]
	public void ThePartsReadAsTheCSharpParserReadsThem(string entry)
	{
		var graph   = MarkdownCensusTests.Spliced(File.ReadAllText(Path.Combine(Graphs.Repository, "src", "DotGram.Markdown", "MarkdownInlines.gram")).ReplaceLineEndings("\n"), includesHtml: true);
		var program = IrLowering.Lower(graph, new IrLowering.Options(AsRecorded: true));

		// The ids the hand-written host answers to.
		Assert.Equal("(string.Concat(parts))", program.Fragments.Single(static one => one.Name == "c20").Text);
		Assert.Equal("(IsLabel(label))", program.Fragments.Single(static one => one.Name == "g23").Text);
		Assert.Equal("(c.Length == 0 ? \"\\\\\" : c)", program.Fragments.Single(static one => one.Name == "c25").Text);
		Assert.Equal("(Entities.Reference(body) ?? \"&\" + body)", program.Fragments.Single(static one => one.Name == "c26").Text);

		WriteEntities();

		var rule   = graph.Publications.Single(one => one.MethodName == entry).Rule.Name;
		var whole  = Inlines.GetMethod("Try" + entry, BindingFlags.Public | BindingFlags.Static, [typeof(string)])!;
		var inputs = Inputs(entry, Examples());

		// The C# parser and the evaluator, under the C# parser's own host code.
		var expectedHeads = new List<string>();
		var evaluated     = new List<string>();
		var counts        = new Dictionary<string, int>(StringComparer.Ordinal);
		var apart         = new List<string>();

		void Count(string what)
		{
			counts[what] = counts.TryGetValue(what, out var count) ? count + 1 : 1;
		}

		foreach (var input in inputs)
		{
			var match    = whole.Invoke(null, [input])!;
			var type     = match.GetType();
			var accepted = (bool)type.GetProperty("IsSuccess")!.GetValue(match)!;
			var position = (int)(long)type.GetProperty("Position")!.GetValue(match)!;
			var outcome  = new IrEvaluator(program, new PartsHost()).ParseQuietlyFirst(entry, input).Outcome;
			var said     = outcome.Accepted
				? "A"
				: "R " + outcome.Position.ToString(CultureInfo.InvariantCulture) + " " + string.Join(" ¦ ", outcome.SaidSets.Select(index => RecorderContractTests.Set(program, index)));

			evaluated.Add(said);
			Count(accepted ? "accepted" : "refused");

			if (accepted != outcome.Accepted)
			{
				Count("verdict differs");
				apart.Add($"{Twin.Quoted(input)}: C# {(accepted ? "reads" : "refuses at " + position)}, the tree {said}");
				expectedHeads.Add("?");

				continue;
			}

			if (accepted)
			{
				var value = (string)type.GetProperty("Value")!.GetValue(match)!;

				if (value != (string?)outcome.Value)
				{
					Count("value differs");
					apart.Add($"{Twin.Quoted(input)}: C# builds {Twin.Quoted(value)}, the tree {Twin.Canon(outcome.Value)}");
				}

				expectedHeads.Add("A " + input.Length.ToString(CultureInfo.InvariantCulture) + " " + Twin.Quoted(value));

				continue;
			}

			expectedHeads.Add(said);

			if (position != outcome.Position)
			{
				Count("place differs");
				apart.Add($"{Twin.Quoted(input)}: C# refuses at {position}, the tree at {outcome.Position}");

				continue;
			}

			var expected = type.GetField("_expected", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(match);

			if (ShippedParityTests.SaysByRule(whole, expected))
			{
				Count("said by the rule");

				continue;
			}

			var tied = (string[][]?)type.GetField("_tied", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(match);
			var kept = RecordSiteParityTests.Kept(expected as string[], tied).ToString();
			var ours = new RecordSiteParityTests.Sets([.. outcome.SaidSets.Select(index => new[] { RecorderContractTests.Set(program, index) })]).ToString();

			if (kept != ours)
			{
				Count("sets differ");
				apart.Add($"{Twin.Quoted(input)}: at {position} C# lists {kept}, the tree {ours}");

				continue;
			}

			var error   = (string?)type.GetProperty("Error")!.GetValue(match);
			var message = Messages.Of(Messages.Sets(program, outcome), Messages.Otherwise(rule, outcome.Starved));

			if (error != message)
			{
				Count("message differs");
				apart.Add($"{Twin.Quoted(input)}: C# says {Twin.Quoted(error ?? "null")}, the tree {Twin.Quoted(message)}");
			}
		}

		// The printed TypeScript with the hand-written host: the value it builds where C# reads, and the
		// verdict, the place and the sets in order where it refuses, against the evaluator.
		// The functions the three publications never reach that hold what the tree does not lower print as a
		// set of nothing, which no reading reaches: the printers print no opaque statement.
		foreach (var function in program.Functions.Where(static one => MarkdownCensusTests.Opaques(one.Body).Any()))
			function.Body = new IrStmt.MatchSet([], false, 0);

		var printed = Slices.TypeScript("Markdown-" + entry, program, entry, inputs, host: "markdown-parts.ts", frames: SliceFrames.None, said: true);

		Assert.Equal(inputs.Count, printed.Count);

		for (var i = 0; i < inputs.Count; i++)
		{
			var head = printed[i].Head.StartsWith('A') ? printed[i].Head : RecorderContractTests.Printed(program, printed[i]);

			if (head != expectedHeads[i])
			{
				Count("TypeScript differs");
				apart.Add($"{Twin.Quoted(inputs[i])} in TypeScript: {head}, expected {expectedHeads[i]}");
			}
		}

		var report = new StringBuilder();

		report.Append(entry).Append(": inputs ").Append(inputs.Count).Append('\n');

		foreach (var (what, count) in counts.OrderBy(static one => one.Key, StringComparer.Ordinal))
			report.Append("  ").Append(what).Append('\t').Append(count).Append('\n');

		foreach (var one in apart.Take(40))
			report.Append("  apart: ").Append(one).Append('\n');

		output.WriteLine(report.ToString());

		if (Environment.GetEnvironmentVariable("IR_REPORT") is { } folder)
			File.WriteAllText(Path.Combine(folder, "parity-" + entry + ".txt"), report.ToString());
	}

	/// <summary>The C# table of named references as JSON, beside the hand-written host that reads it.</summary>
	static void WriteEntities()
	{
		var entities = Markdown.GetType("DotGram.Markdown.Entities", throwOnError: true)!;
		var count    = (int)entities.GetProperty("Count", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
		var at       = entities.GetMethod("At", BindingFlags.Public | BindingFlags.Static)!;
		var table    = new SortedDictionary<string, string>(StringComparer.Ordinal);

		for (var i = 0; i < count; i++)
		{
			var (name, value) = ((string, string))at.Invoke(null, [i])!;

			table[name] = value;
		}

		File.WriteAllText(Path.Combine(Slices.Hosts("ts"), "markdown-entities.json"), JsonSerializer.Serialize(table));
	}
}
