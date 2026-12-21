using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using Xunit;

namespace DotGram.Markdown.Tests.CommonMark;

/// <summary>
/// Every example of the specification held to its line of <c>status.txt</c>: an example marked to
/// pass must pass, and one marked as waiting must not, so that the file says exactly what the parser
/// reads and its diff is what a change did.
/// </summary>
/// <remarks>
/// <para>
/// A line is <c>number | section | state</c>. The state is <c>pass</c>; <c>pass (no container rules
/// yet)</c> for one of the specification's examples of a line that looks like the start of a block
/// quote or a list item and is not one, which a parser without those rules passes by default and so
/// proves nothing yet; <c>containers</c> where the expected HTML holds a block quote or a list,
/// decided from the HTML; or <c>open</c> and the construct the example waits for.
/// </para>
/// <para>
/// <c>DOTGRAM_WRITE_MARKDOWN_STATUS=1</c> writes the file from what the parser does instead of
/// testing it. An example that stays open keeps the construct its line names; one newly open is
/// given one from what the example holds, or <c>unknown</c>, which the test refuses until a person
/// names it.
/// </para>
/// </remarks>
public sealed class StatusTests(ITestOutputHelper output)
{
	const string WriteVariable = "DOTGRAM_WRITE_MARKDOWN_STATUS";

	const string Pass          = "pass";
	const string FreePass      = "pass (no container rules yet)";
	const string Containers    = "containers";
	const string Open          = "open ";

	/// <summary>The constructs an example may wait for, each to come with a reading of its own.</summary>
	static readonly string[] Constructs =
	[
		"autolinks", "raw HTML", "links", "images", "fenced code", "HTML blocks", "reference definitions", "entities", "tabs",
	];

	/// <summary>
	/// The specification's examples of a line that only looks like the start of a block quote or a
	/// list item, and every other example of the sections on those two blocks whose HTML has neither.
	/// </summary>
	static readonly int[] LooksLikeAContainer =
		[1, 2, 3, 8, 10, 11, 51, 53, 54, 105, 119, 120, 231, 261, 266, 269, 272, 275, 285, 289, 304, 367];

	static readonly string[] ContainerSections = ["Block quotes", "List items", "Lists"];

	static string StatusPath => Path.Combine(SourceRoot.Directory, "tests", "DotGram.Markdown.Tests", "CommonMark", "status.txt");

	[Fact]
	public void The_specification_is_the_copy_taken()
	{
		Assert.Equal(SpecExamples.Sha256, SpecExamples.Hash());
	}

	[Fact]
	public void The_specification_has_its_652_examples_in_its_26_sections()
	{
		var examples = SpecExamples.All;

		Assert.Equal(652, examples.Count);
		Assert.Equal(26, examples.Select(static example => example.Section).Distinct().Count());
		Assert.Equal(112, examples.Count(static example => example.NeedsContainers));
	}

	[Fact]
	public void Every_example_is_as_its_status_line_says()
	{
		var states = ActualStates(Read());

		if (Environment.GetEnvironmentVariable(WriteVariable) is { Length: > 0 })
		{
			Write(states);

			return;
		}

		var lines  = Read();
		var faults = new List<string>();

		foreach (var (example, state, _) in states)
		{
			if (!lines.TryGetValue(example.Number, out var line))
			{
				faults.Add($"{example.Number} ({example.Section}) has no line.");

				continue;
			}

			if (line.Section != example.Section)
				faults.Add($"{example.Number} is in {example.Section}, and its line says {line.Section}.");

			if (line.State == state)
				continue;

			if (state.StartsWith(Open, StringComparison.Ordinal) && line.State.StartsWith(Open, StringComparison.Ordinal))
				continue;

			faults.Add($"{example.Number} ({example.Section}) is '{Short(state)}', and its line says '{line.State}'.");
		}

		foreach (var (number, line) in lines)
		{
			if (number < 1 || number > states.Count)
				faults.Add($"{number} is no example of the specification.");

			if (line.State.StartsWith(Open, StringComparison.Ordinal) && !Constructs.Contains(line.State.Substring(Open.Length)))
				faults.Add($"{number} waits for '{line.State.Substring(Open.Length)}', which is no construct a reading is to come with ({string.Join(", ", Constructs)}).");
		}

		Assert.True(
			faults.Count == 0,
			$"status.txt disagrees with the parser in {faults.Count} places; where the parser is right, write the file " +
			$"again with {WriteVariable}=1 dotnet test tests/DotGram.Markdown.Tests -c Release --filter StatusTests:\n" +
			string.Join("\n", faults));
	}

	/// <summary>The table a reviewer reads: per section, what passes, what waits for containers and what is open.</summary>
	[Fact]
	public void The_table_per_section()
	{
		var states = ActualStates(Read());
		var table  = new StringBuilder();

		table.Append("| Section | pass | of which no container rules yet | containers | open | total |\n");
		table.Append("| --- | ---: | ---: | ---: | ---: | ---: |\n");

		foreach (var section in states.Select(static one => one.Example.Section).Distinct())
			Row(table, section, states.Where(one => one.Example.Section == section).ToList());

		Row(table, "**All**", states);

		var free       = states.Count(static one => !one.Example.NeedsContainers);
		var passing    = states.Count(static one => one.State.StartsWith(Pass, StringComparison.Ordinal));
		var negatives  = states.Count(static one => one.State == FreePass);

		table.Append($"\n{passing} of the {free} examples without containers pass, {negatives} of them by having no container rules.\n");

		output.WriteLine(table.ToString());
	}

	static void Row(StringBuilder table, string section, List<(SpecExample Example, string State, string Html)> states)
	{
		var pass       = states.Count(static one => one.State.StartsWith(Pass, StringComparison.Ordinal));
		var free       = states.Count(static one => one.State == FreePass);
		var containers = states.Count(static one => one.State == Containers);
		var open       = states.Count(static one => one.State.StartsWith(Open, StringComparison.Ordinal));

		table.Append($"| {section} | {pass} | {free} | {containers} | {open} | {states.Count} |\n");
	}

	/// <summary>Each example, the state its result gives it, and the HTML the parser wrote.</summary>
	static List<(SpecExample Example, string State, string Html)> ActualStates(Dictionary<int, (string Section, string State)> lines)
	{
		var result = new List<(SpecExample, string, string)>();

		foreach (var example in SpecExamples.All)
		{
			var html   = Rendered(example.Markdown);
			var passes = html == example.Html;

			string state;

			if (example.NeedsContainers)
				state = Containers;
			else if (passes)
				state = IsNegative(example) ? FreePass : Pass;
			else if (lines.TryGetValue(example.Number, out var line) && line.State.StartsWith(Open, StringComparison.Ordinal))
				state = line.State;
			else
				state = Open + Construct(example);

			// A container example the parser passes is not as its line says either way.
			if (example.NeedsContainers && passes)
				state = "passes, and needs containers";

			result.Add((example, state, html));
		}

		return result;
	}

	static string Rendered(string markdown)
	{
		try
		{
			return HtmlRenderer.Render(MarkdownParser.Parse(markdown));
		}
		catch (Exception exception)
		{
			return $"{exception.GetType().Name}: {exception.Message}";
		}
	}

	static bool IsNegative(SpecExample example)
	{
		return LooksLikeAContainer.Contains(example.Number) || ContainerSections.Contains(example.Section);
	}

	/// <summary>A guess at what an example newly open waits for, from what it holds; a person checks it in the diff.</summary>
	static string Construct(SpecExample example)
	{
		var markdown = example.Markdown;

		switch (example.Section)
		{
			case "Fenced code blocks":         return "fenced code";
			case "HTML blocks":                return "HTML blocks";
			case "Link reference definitions": return "reference definitions";
			case "Links":                      return "links";
			case "Images":                     return "images";
			case "Autolinks":                  return "autolinks";
			case "Raw HTML":                   return "raw HTML";
		}

		if (Regex.IsMatch(markdown, @"(?m)^ {0,3}(```|~~~)"))
			return "fenced code";

		if (Regex.IsMatch(markdown, @"(?m)^ {0,3}\[[^\]]+\]:"))
			return "reference definitions";

		if (Regex.IsMatch(markdown, @"<[A-Za-z][A-Za-z0-9.+-]{1,31}:[^ <>]*>|<[^ <>@]+@[^ <>]+>"))
			return "autolinks";

		if (Regex.IsMatch(markdown, @"(?m)^ {0,3}<") && Regex.IsMatch(example.Html, @"(?m)^<(?!p>|h[1-6]>|pre>|hr />)"))
			return "HTML blocks";

		if (Regex.IsMatch(markdown, @"<[A-Za-z/!?]"))
			return "raw HTML";

		if (example.Html.Contains("<img", StringComparison.Ordinal))
			return "images";

		if (example.Html.Contains("<a ", StringComparison.Ordinal) || markdown.Contains("](", StringComparison.Ordinal))
			return "links";

		return "unknown";
	}

	static string Short(string state)
	{
		return state.StartsWith(Open, StringComparison.Ordinal) ? "open" : state;
	}

	static Dictionary<int, (string Section, string State)> Read()
	{
		var lines = new Dictionary<int, (string, string)>();

		if (!File.Exists(StatusPath))
			return lines;

		foreach (var raw in File.ReadAllLines(StatusPath))
		{
			if (raw.Length == 0 || raw[0] == '#')
				continue;

			var parts = raw.Split(" | ");

			lines[int.Parse(parts[0])] = (parts[1], parts[2]);
		}

		return lines;
	}

	static void Write(List<(SpecExample Example, string State, string Html)> states)
	{
		var header = File.Exists(StatusPath)
			? File.ReadAllLines(StatusPath).TakeWhile(static line => line.Length == 0 || line[0] == '#').ToList()
			: [];

		var text = new StringBuilder();

		foreach (var line in header)
			text.Append(line).Append("\r\n");

		foreach (var (example, state, _) in states)
			text.Append($"{example.Number} | {example.Section} | {state}\r\n");

		File.WriteAllText(StatusPath, text.ToString());
	}
}
