using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

using DotGram.Grammar.Ir;

using Xunit;

namespace DotGram.Ir.Prototype;

/// <summary>
/// A probe: the Markdown block grammar lowered with what the tree lacks read as the probe reads it
/// (<see cref="IrLowering.Options.Supplied"/>), read by the evaluator under the C# parser's own host
/// code and by the printed TypeScript with the recording host, over the CommonMark examples.
/// </summary>
public sealed class MarkdownBlocksParityTests(ITestOutputHelper output)
{
	static readonly Assembly Markdown = Assembly.Load(new AssemblyName("DotGram.Markdown"));

	static readonly Type Blocks = Markdown.GetType("DotGram.Markdown.MarkdownBlocks", throwOnError: true)!;

	static readonly Type Span = Blocks.GetNestedType("SourceSpan", BindingFlags.NonPublic | BindingFlags.Public)!;

	static readonly Type NodeType = Markdown.GetType("DotGram.Markdown.Node", throwOnError: true)!;

	static object Call(string name, params object?[] arguments)
	{
		return Blocks.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, arguments)!;
	}

	static object New(string type, params object?[] arguments)
	{
		return Activator.CreateInstance(Markdown.GetType("DotGram.Markdown." + type, throwOnError: true)!, arguments)!;
	}

	static object SpanOf(object? start, object? end)
	{
		return Activator.CreateInstance(Span, (int)start!, (int)end! - (int)start!)!;
	}

	/// <summary>
	/// The block grammar's host: each construction and guard answered by the C# parser's own code over
	/// the values the tree built, carried beside the spelling the recording host gives them.
	/// </summary>
	sealed class BlocksHost(string input) : IIrHost
	{
		public List<string> Guards { get; } = [];

		public object? Construct(IrFragment fragment, object?[] arguments)
		{
			var values = arguments.Select(Unwrapped).ToArray();

			var value = fragment.Text switch
			{
				"(NewAtx(parserInput, opening, content, parserSpan))"                 => Call("NewAtx", input, values[0], values[1], SpanOf(values[2], values[3])),
				"(new ThematicBreak(parserSpan.Start, parserSpan.Length))"            => New("ThematicBreak", values[0], (int)values[1]! - (int)values[0]!),
				"(NewFenced(indent, info, body, parserSpan))"                         => Call("NewFenced", values[0], values[1], values[2], SpanOf(values[3], values[4])),
				"(new HtmlBlock(parserSpan.Start, parserSpan.Length, Lines(text)))"   => New("HtmlBlock", values[1], (int)values[2]! - (int)values[1]!, Call("Lines", values[0])),
				"(new CodeBlock(parserSpan.Start, parserSpan.Length, null, text))"    => New("CodeBlock", values[1], (int)values[2]! - (int)values[1]!, null, values[0]),
				"(text + \"\\n\")"                                                    => (string)values[0]! + "\n",
				"(\"\\n\")"                                                           => "\n",
				"(NewParagraph(parserInput, lines, level ?? 0, parserSpan))"          => Call("NewParagraph", input, Spans(values[0]), values[1] ?? 0, SpanOf(values[2], values[3])),
				"(1)"                                                                 => 1,
				"(2)"                                                                 => 2,
				"written: null"                                                       => null,
				"written: parserSpan"                                                 => SpanOf(values[0], values[1]),
				"sequence"                                                            => Flattened(values),
				_ when fragment.Text.StartsWith("join ", StringComparison.Ordinal)    => Joined(fragment.Text[5..], values),
				_                                                                     => throw new InvalidOperationException("No construction for " + fragment.Text),
			};

			return new Built(value, fragment.Name + "(" + string.Join(",", arguments.Select(Spelled)) + ")");
		}

		public bool Guard(IrFragment fragment, object?[] arguments)
		{
			if (fragment.Text != "(!OnlyDefinitions(parserText, parserSpan.Start, lines))")
				throw new InvalidOperationException("No guard for " + fragment.Text);

			var values = arguments.Select(Unwrapped).ToArray();
			var answer = !(bool)Call("OnlyDefinitions", values[1], values[2], Spans(values[0]));

			Guards.Add(Twin.GuardCall(fragment.Id, arguments.Select(Spelled)) + "=" + (answer ? "true" : "false"));

			return answer;
		}
	}

	static object? Unwrapped(object? value)
	{
		return value switch
		{
			Built built       => built.Value,
			object?[] items   => items.Select(Unwrapped).ToArray(),
			_                 => value,
		};
	}

	internal static string Spelled(object? value)
	{
		return value switch
		{
			Built built     => built.Spelled,
			object?[] items => "[" + string.Join(",", items.Select(Spelled)) + "]",
			_               => Twin.Canon(value),
		};
	}

	static Array Spans(object? lines)
	{
		var items = (object?[])lines!;
		var array = Array.CreateInstance(Span, items.Length);

		for (var i = 0; i < items.Length; i++)
			array.SetValue(items[i], i);

		return array;
	}

	/// <summary>Operands made one sequence: nothing left out, a sequence spread.</summary>
	static object?[] Flattened(IEnumerable values)
	{
		var all = new List<object?>();

		foreach (var value in values)
		{
			if (value is null)
				continue;

			if (value is IEnumerable many and not string)
				all.AddRange(Flattened(many));
			else
				all.Add(value);
		}

		return [.. all];
	}

	/// <summary>A join read from its shape: quoted text as written, a number the argument at that place, brackets a turn over lists.</summary>
	static string Joined(string shape, object?[] values)
	{
		var text = new StringBuilder();
		var at   = 0;

		Parts(shape, ref at, values, -1, text);

		return text.ToString();

		static void Parts(string shape, ref int at, object?[] values, int turn, StringBuilder text)
		{
			while (at < shape.Length && shape[at] != ']')
			{
				switch (shape[at])
				{
					case ' ':
						at++;
						break;

					case '"':
						var end = shape.IndexOf('"', at + 1);

						text.Append(shape, at + 1, end - at - 1);
						at = end + 1;
						break;

					case '[':
						at++;

						var from  = at;
						var turns = Turns(shape, from, values);

						for (var i = 0; i < turns; i++)
						{
							at = from;
							Parts(shape, ref at, values, i, text);
						}

						if (turns == 0)
							Skip(shape, ref at);

						at++;
						break;

					default:
						if (shape[at] == '~')
							at++;

						var digits = at;

						while (at < shape.Length && char.IsAsciiDigit(shape[at]))
							at++;

						var value = values[int.Parse(shape.AsSpan(digits, at - digits), CultureInfo.InvariantCulture)];

						if (turn >= 0 && value is object?[] perTurn)
							value = perTurn[turn];

						text.Append(value is object?[] many ? string.Concat(many.Select(static one => (string?)one)) : (string?)value);
						break;
				}
			}
		}

		// How many turns a bracket ran: the length of the first list it names.
		static int Turns(string shape, int from, object?[] values)
		{
			for (var at = from; at < shape.Length && shape[at] != ']'; at++)
			{
				if (!char.IsAsciiDigit(shape[at]) || char.IsAsciiDigit(shape[at - 1]))
					continue;

				var digits = at;

				while (char.IsAsciiDigit(shape[at]))
					at++;

				if (values[int.Parse(shape.AsSpan(digits, at - digits), CultureInfo.InvariantCulture)] is object?[] list)
					return list.Length;
			}

			return 0;
		}

		static void Skip(string shape, ref int at)
		{
			var depth = 0;

			while (shape[at] != ']' || depth > 0)
			{
				depth += shape[at] == '[' ? 1 : shape[at] == ']' ? -1 : 0;
				at++;
			}
		}
	}

	/// <summary>A node written out field by field, the same for the C# parser's and the tree's.</summary>
	static string Dump(object? value)
	{
		if (value is null)
			return "null";

		if (value is string text)
			return Twin.Quoted(text);

		if (value is IEnumerable many)
			return "[" + string.Join(",", many.Cast<object?>().Select(Dump)) + "]";

		var type = value.GetType();

		if (type.IsPrimitive)
			return Convert.ToString(value, CultureInfo.InvariantCulture)!;

		var members = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(static one => one.Name is not ("Children" or "Content" or "Definitions" or "End") && one.GetIndexParameters().Length == 0)
			.Select(one => one.Name + "=" + Dump(one.GetValue(value)))
			.Concat(type.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(one => one.Name + "=" + Dump(one.GetValue(value))))
			.Order(StringComparer.Ordinal);

		return type.Name + "{" + string.Join(",", members) + "}";
	}

	[Fact]
	public void TheBlocksReadAsTheCSharpParserReadsThem()
	{
		var grammar = File.ReadAllText(Path.Combine(Graphs.Repository, "src", "DotGram.Markdown", "MarkdownBlocks.gram")).ReplaceLineEndings("\n");
		var graph   = MarkdownCensusTests.Spliced(grammar, includesHtml: true);
		var program = IrLowering.Lower(graph, new IrLowering.Options(AsRecorded: true, Supplied: true));
		var report  = new StringBuilder();

		report.Append("unsupported kinds with the probe's readings: ")
			.Append(string.Join("; ", program.UnsupportedKinds.Select(static one => one.Value + "x " + one.Key))).Append('\n');
		report.Append("synthetic host functions: ")
			.Append(string.Join("; ", program.Fragments.Where(static one => one.Id >= 10_000).Select(static one => one.Name + " " + one.Rule + " `" + one.Text + "`"))).Append('\n');
		report.Append("plan asked ").Append(program.PlanAsked).Append(", missed ").Append(program.PlanMisses).Append('\n');

		foreach (var rule in graph.Rules.Where(static one => one.Name is "Document_Turn" or "ParagraphLines" or "Document"))
		{
			report.Append(rule.Name).Append(" members: ").Append(string.Join(", ", graph.Results[rule].Select(static one => one.Name + (one.IsSequence ? "[]" : "") + " joins(" + string.Join(",", one.Joins) + ")")));

			foreach (var node in DotGram.Grammar.Model.NodeWalk.Descendants(graph.Bodies[rule]).OfType<DotGram.Grammar.Model.Node.Construct>())
				report.Append(" | ").Append(node.How is DotGram.Grammar.Model.Construction.Sequence sequence ? "sequence taken(" + string.Join(",", sequence.Taken ?? ["null"]) + ")" : node.How is DotGram.Grammar.Model.Construction.Operand operand ? "operand(" + string.Join(",", operand.Captures) + ")" : node.How.ToString());

			report.Append('\n');
		}

		var entry = program.Entries["ParseDocument"];

		var opaque = program.Functions.Where(static one => MarkdownCensusTests.Opaques(one.Body).Any()).Select(static one => one.Name + ": " + string.Join("; ", MarkdownCensusTests.Opaques(one.Body))).ToList();

		Assert.True(opaque.Count == 0, report + string.Join("\n", opaque));

		var whole    = Blocks.GetMethod("TryParseDocument", BindingFlags.Public | BindingFlags.Static, [typeof(string)])!;
		var examples = MarkdownExamples();
		var inputs   = new List<string>();
		var expected = new List<string>();
		var answers  = new HashSet<string>(StringComparer.Ordinal);
		var apart    = new List<string>();
		var counts   = new SortedDictionary<string, int>(StringComparer.Ordinal);

		void Count(string what)
		{
			counts[what] = counts.TryGetValue(what, out var count) ? count + 1 : 1;
		}

		foreach (var example in examples)
		{
			var match    = whole.Invoke(null, [example])!;
			var type     = match.GetType();
			var accepted = (bool)type.GetProperty("IsSuccess")!.GetValue(match)!;
			var host     = new BlocksHost(example);

			IrOutcome outcome;

			try
			{
				outcome = new IrEvaluator(program, host).ParseQuietlyFirst("ParseDocument", example).Outcome;
			}
			catch (Exception thrown) when (thrown is IrStepsExceeded or IrContractViolation or InvalidOperationException or TargetInvocationException or InvalidCastException)
			{
				Count("evaluator threw");
				apart.Add($"{Twin.Quoted(example)}: the evaluator threw {thrown.GetType().Name}: {thrown.Message}");

				continue;
			}

			Count(accepted ? "accepted" : "refused");

			if (accepted != outcome.Accepted)
			{
				Count("verdict differs");
				apart.Add($"{Twin.Quoted(example)}: C# {(accepted ? "reads" : "refuses")}, the tree {(outcome.Accepted ? "reads" : "refuses at " + outcome.Position)}");

				continue;
			}

			if (!accepted)
				continue;

			var ours   = Dump(Flattened(new[] { Unwrapped(outcome.Value) }));
			var theirs = Dump(type.GetProperty("Value")!.GetValue(match));

			if (ours != theirs)
			{
				Count("value differs");
				apart.Add($"{Twin.Quoted(example)}: C# builds {theirs}, the tree {ours}");
			}

			if (inputs.Count == 40)
				report.Append("sample: ").Append(Twin.Quoted(example)).Append(" -> ").Append(theirs).Append("\nspelled: ").Append(Spelled(outcome.Value)).Append('\n');

			inputs.Add(example);
			expected.Add("A " + example.Length.ToString(CultureInfo.InvariantCulture) + " " + Spelled(outcome.Value));
			answers.UnionWith(host.Guards);
		}

		// The printed TypeScript, its recording host answering each guard as the C# code answered the evaluator.
		var printed = Slices.TypeScript("Markdown-Blocks", program, "ParseDocument", inputs, guardAnswers: answers.Order(StringComparer.Ordinal), frames: SliceFrames.None, said: true);

		Assert.Equal(inputs.Count, printed.Count);

		for (var i = 0; i < inputs.Count; i++)
		{
			if (printed[i].Head == expected[i])
			{
				Count("TypeScript agrees");

				continue;
			}

			Count("TypeScript differs");

			if (apart.Count < 60)
				apart.Add($"{Twin.Quoted(inputs[i])} in TypeScript: {printed[i].Head[..Math.Min(300, printed[i].Head.Length)]}, expected {expected[i][..Math.Min(300, expected[i].Length)]}");
		}

		report.Append("examples ").Append(examples.Count).Append('\n');

		foreach (var (what, count) in counts)
			report.Append("  ").Append(what).Append('\t').Append(count).Append('\n');

		foreach (var one in apart.Take(60))
			report.Append("  apart: ").Append(one.Length > 700 ? one[..700] + "…" : one).Append('\n');

		output.WriteLine(report.ToString());

		if (Environment.GetEnvironmentVariable("IR_REPORT") is { } folder)
			File.WriteAllText(Path.Combine(folder, "parity-Blocks.txt"), report.ToString());
	}

	/// <summary>The examples' Markdown, as the parser is handed them: ending in a line feed.</summary>
	static List<string> MarkdownExamples()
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
}
