using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Rules with words of their own entered one inside the other at one place, which read nothing there: the outermost one's
/// words are said (docs/syntax.md §7.5). The rows are <see cref="RefusalParityRowsTests"/>'s, read here by the methods through
/// every form, a positional one beside them, with the memo of failures on and off: what a call recorded is told apart
/// from what stood before it even where the memo answers for the call.
/// </summary>
[Collection(typeof(RefusalParityTests.WebGraphReaders))]
public sealed class RefusalWordsTests
{
	public static IEnumerable<TheoryDataRow<string, bool>> Cases()
	{
		foreach (var name in RefusalParityRowsTests.Rows.Keys.Where(static one => one.StartsWith("words ", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
		{
			yield return new TheoryDataRow<string, bool>(name, false);
			yield return new TheoryDataRow<string, bool>(name, true);
		}
	}

	/// <summary>Every form of the methods says the row, the memo of failures on or off.</summary>
	[Theory]
	[MemberData(nameof(Cases), DisableDiscoveryEnumeration = true)]
	public void The_methods_say_the_outermost_words_with_the_memo_on_and_off(string name, bool memo)
	{
		var row     = RefusalParityRowsTests.Rows[name];
		var grammar = row.Grammar.Replace("parse Start", "positional parse Start", StringComparison.Ordinal);
		var options = RefusalParityMatrix.Options(RefusalParityMatrix.Methods);

		options.MemoiseFailures = memo;

		var result = GramCompiler.Compile(grammar, options);

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var image = EmittedCode.Image(result.Sources[0].Text, "Grammar", sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
		var build = new RefusalParityMatrix.Build(
			RefusalParityMatrix.Methods, true, true, image, new Dictionary<string, IReadOnlyList<MachinePlan>> { ["Grammar"] = result.Plan!.Machines })
		{
			Graphs = new Dictionary<string, RecognitionGraph> { ["Grammar"] = result.Graph! },
		};
		var said = new List<string>();

		CollectibleContext.Run(nameof(RefusalWordsTests), build.Image, assembly =>
		{
			foreach (var cell in RefusalParityMatrix.Ask(assembly, build, row.Input, [null, 1, 2]))
				if (cell.Ran == RefusalParityMatrix.Methods && cell.Read == row.Method)
					said.Add($"{cell.Form}: {Said(cell.Success, cell.Outcome, cell.Position, cell.Error)}");

			// The positional form, from the start: none of the rows reads anything, so it refuses where the whole one does.
			var host       = assembly.GetType("Grammar")!;
			var positional = host.GetMethod("Try" + row.Method, [typeof(string), typeof(int)])!;
			var match      = positional.Invoke(null, [row.Input, 0])!;
			var type       = match.GetType();

			said.Add("positional: " + Said(
				(bool)type.GetProperty("IsSuccess")!.GetValue(match)!,
				type.GetProperty("Outcome")!.GetValue(match)!.ToString()!,
				Convert.ToInt64(type.GetProperty("Position")!.GetValue(match), System.Globalization.CultureInfo.InvariantCulture),
				(string?)type.GetProperty("Error")!.GetValue(match)));
		});

		Assert.True(said.Count > 2, $"{name}: {said.Count} forms read");

		var at    = row.Said[row.Said.IndexOf('@', StringComparison.Ordinal)..];
		var wrong = said.Where(one => one[(one.IndexOf(": ", StringComparison.Ordinal) + 2)..] is var answer &&
			(answer.StartsWith('@') ? answer != at : answer != row.Said)).ToList();

		Assert.True(wrong.Count == 0, $"{name}, memo {(memo ? "on" : "off")}, the model: {row.Said}\n  " + string.Join("\n  ", wrong));
	}

	/// <summary>A refusal as a row says it; a form that throws tells no outcome, and says only the place and the words.</summary>
	static string Said(bool success, string outcome, long position, string? error)
	{
		if (success)
			return "ok";

		var told = outcome switch
		{
			"Incomplete" => "starved",
			"NoMatch"    => "no",
			_            => "",
		};

		return $"{told}@{position} {error}";
	}
}
