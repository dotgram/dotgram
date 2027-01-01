using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using DotGram.Markdown.Tests.CommonMark;

using Xunit;

namespace DotGram.Markdown.Tests.Gfm;

/// <summary>
/// The examples of GitHub's extensions held to their lines of <c>status.txt</c>, read with every
/// extension the parser has on, and CommonMark's examples held to read the same with them on as off.
/// </summary>
/// <remarks>
/// <para>
/// A line is <c>number | section | state</c>: <c>pass</c>; <c>containers</c> where the expected
/// HTML holds a block quote or a list, decided from the HTML; or <c>open</c> and the extension the
/// example waits for, the one its fence names. The two examples tagged <c>disabled</c> have no line:
/// they are left out as the reference implementation's runner leaves them out.
/// </para>
/// <para>
/// <c>DOTGRAM_WRITE_MARKDOWN_STATUS=1</c> writes the file from what the parser does instead of
/// testing it, as it writes CommonMark's.
/// </para>
/// </remarks>
public sealed class GfmStatusTests(ITestOutputHelper output)
{
	const string WriteVariable = "DOTGRAM_WRITE_MARKDOWN_STATUS";

	const string Pass       = "pass";
	const string Containers = "containers";
	const string Open       = "open ";

	static string StatusPath => Path.Combine(SourceRoot.Directory, "tests", "DotGram.Markdown.Tests", "Gfm", "status.txt");

	[Fact]
	public void The_specification_is_the_copy_taken()
	{
		Assert.Equal(GfmExamples.Sha256, GfmExamples.Hash());
	}

	[Fact]
	public void The_specification_has_its_24_extension_examples_among_672()
	{
		var extensions = GfmExamples.Extensions
			.GroupBy(static example => example.Extension)
			.ToDictionary(static group => group.Key, static group => group.Count());

		Assert.Equal(672, GfmExamples.Count);
		Assert.Equal(24, GfmExamples.Extensions.Count);
		Assert.Equal(8, extensions["table"]);
		Assert.Equal(2, extensions["strikethrough"]);
		Assert.Equal(11, extensions["autolink"]);
		Assert.Equal(1, extensions["tagfilter"]);
		Assert.Equal(2, extensions[GfmExamples.Disabled]);
		Assert.Equal(8, GfmExamples.Extensions.Count(static example => example.Example.Section == "Tables (extension)"));
	}

	[Fact]
	public void Every_extension_example_is_as_its_status_line_says()
	{
		var states = ActualStates();

		if (Environment.GetEnvironmentVariable(WriteVariable) is { Length: > 0 })
		{
			Write(states);

			return;
		}

		var lines  = Read();
		var faults = new List<string>();

		foreach (var (example, state) in states)
		{
			if (!lines.TryGetValue(example.Example.Number, out var line))
				faults.Add($"{example.Example.Number} ({example.Example.Section}) has no line.");
			else if (line.Section != example.Example.Section)
				faults.Add($"{example.Example.Number} is in {example.Example.Section}, and its line says {line.Section}.");
			else if (line.State != state)
				faults.Add($"{example.Example.Number} ({example.Example.Section}) is '{state}', and its line says '{line.State}'.");
		}

		foreach (var number in lines.Keys.Where(number => states.All(one => one.Example.Example.Number != number)))
			faults.Add($"{number} is no example of an extension the runner reads.");

		Assert.True(
			faults.Count == 0,
			$"status.txt disagrees with the parser in {faults.Count} places; where the parser is right, write the file " +
			$"again with {WriteVariable}=1 dotnet test --project tests/DotGram.Markdown.Tests -c Release --filter-class DotGram.Markdown.Tests.Gfm.GfmStatusTests:\n" +
			string.Join("\n", faults));
	}

	/// <summary>
	/// Tables change nothing CommonMark's examples say: none of them is a table, and none of their
	/// paragraphs is interrupted by one.
	/// </summary>
	[Fact]
	public void CommonMark_examples_read_the_same_with_tables()
	{
		var different = SpecExamples.All
			.Where(static example => Rendered(example.Markdown, tables: false) != Rendered(example.Markdown, tables: true))
			.Select(static example => example.Number)
			.ToList();

		Assert.True(different.Count == 0, $"With tables on, CommonMark's examples {string.Join(", ", different)} read otherwise.");
	}

	/// <summary>The table a reviewer reads: per extension, what passes, what waits for containers and what is open.</summary>
	[Fact]
	public void The_table_per_extension()
	{
		var states = ActualStates();
		var table  = new StringBuilder();

		table.Append("| Section | pass | containers | open | total |\n");
		table.Append("| --- | ---: | ---: | ---: | ---: |\n");

		foreach (var section in states.Select(static one => one.Example.Example.Section).Distinct())
		{
			var rows = states.Where(one => one.Example.Example.Section == section).ToList();

			table.Append(
				$"| {section} | {rows.Count(static one => one.State == Pass)} | {rows.Count(static one => one.State == Containers)} | " +
				$"{rows.Count(static one => one.State.StartsWith(Open, StringComparison.Ordinal))} | {rows.Count} |\n");
		}

		output.WriteLine(table.ToString());
	}

	/// <summary>Each example the runner reads and the state its result gives it.</summary>
	static List<(GfmExample Example, string State)> ActualStates()
	{
		var result = new List<(GfmExample, string)>();

		foreach (var example in GfmExamples.Extensions)
		{
			if (example.Extension == GfmExamples.Disabled)
				continue;

			var passes = Rendered(example.Example.Markdown, tables: true) == example.Example.Html;

			string state;

			if (example.Example.NeedsContainers)
				state = passes ? "passes, and needs containers" : Containers;
			else
				state = passes ? Pass : Open + example.Extension;

			result.Add((example, state));
		}

		return result;
	}

	static string Rendered(string markdown, bool tables)
	{
		try
		{
			return HtmlRenderer.Render(MarkdownParser.Parse(markdown, tables: tables));
		}
		catch (Exception exception)
		{
			return $"{exception.GetType().Name}: {exception.Message}";
		}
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

	static void Write(List<(GfmExample Example, string State)> states)
	{
		var header = File.Exists(StatusPath)
			? File.ReadAllLines(StatusPath).TakeWhile(static line => line.Length == 0 || line[0] == '#').ToList()
			: [];

		var text = new StringBuilder();

		foreach (var line in header)
			text.Append(line).Append("\r\n");

		foreach (var (example, state) in states)
			text.Append($"{example.Example.Number} | {example.Example.Section} | {state}\r\n");

		File.WriteAllText(StatusPath, text.ToString());
	}
}
