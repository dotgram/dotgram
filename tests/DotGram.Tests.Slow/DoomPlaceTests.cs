using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

using DotGram.Grammar.Emit;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The places of the grammars in the repository (<c>Machine.Doom.cs</c>): the rules a refusal could read
/// the same continuation through once for every reading of the nest below them, as the carriers report
/// names them. Held to the list below, so that a place appearing or going is seen; and none in a grammar
/// that works today. And the rules that would be places were their readings not shown to end apart
/// (<c>Machine.Doom.Apart.cs</c>), held to a list of their own, so that what the showing takes out is seen too.
/// </summary>
/// <remarks>
/// Generated and not compiled, through the same generator a build runs, with the full report. That
/// no machine over kinds is looked at is held in DotGram.Tests, beside the generations of the
/// grammars read over a lexer that it already makes (<c>MemoUnitTableTests</c>).
/// </remarks>
public sealed class DoomPlaceTests
{
	/// <summary>The projects whose grammars are read over characters, each with a host its generation must write.</summary>
	static readonly MemoUnitGrammars.Shipped[] Projects =
	[
		new("Web",           "DotGram.Web",           null,               "Rfc5322"),
		new("Cli",           "DotGram.Cli",           "CommandLine.gram", "CommandLine"),
		new("Examples",      "DotGram.Examples",      null,               "GramGrammar",        ["examples/DotGram.Examples"]),
		new("Tape",          "DotGram.Examples.Tape", null,               "Calculator.Tape",
			["tests/DotGram.Examples.Tape", "examples/DotGram.Examples/Expressions/CalculatorExample.cs", "examples/DotGram.Examples/Languages/FilterExample.cs"]),
		new("Calculators",   "DotGram.Tests",         null,               "StrengthCalculator", ["tests/DotGram.Tests/Calculators"]),
		new("Compatibility", "DotGram.Compatibility", null,               "Settings",           ["tests/DotGram.Compatibility"]),
		new("Benchmarks",    "DotGram.Benchmarks",    null,               "Climbing",           ["benchmarks/DotGram.Benchmarks/Ladders.cs"]),
	];

	/// <summary>
	/// Every place there is, a line a machine: the grammar, then the report's own line. A change here is a
	/// change to which rules a refusal can read again, and is made on purpose or not at all.
	/// </summary>
	static readonly string[] Pinned =
	[
		"DotGram.Examples.Formats.XmlParser: ParseXml [whole]: 2: Content, Element",
		"DotGram.Examples.Languages.Filter.Tape: ParseFilter [whole]: 1: Expr",
		"DotGram.Examples.Languages.GramGrammar: ParseFile [whole]: 31: AllTest, Alternative, AnyTest, AnyTest_Settled, " +
			"Argument, Body, Captured, Glued, Guard, GuardBody, Marking, Namespace, OneTest, Operand, Prefixed, Primary, " +
			"Quantified, QuantifiedCore, QuantifiedCore_Settled, Rebinding_Settled, Rebindings, Recovery, RefOrCall, " +
			"Reference_Settled, Sequence, TestLeft, TestRight, Type, TypeArgs, Value, With",
		"DotGram.Web.Rfc5322: ParseStrictAddrSpec [whole]: 2: Ccontent_With1, Comment_With1",
		"DotGram.Web.Rfc5322: ParseStrictAddressList [whole]: 2: Ccontent_With4, Comment_With4",
		"DotGram.Web.Rfc5322: ParseStrictMailbox [whole]: 2: Ccontent_With2, Comment_With2",
		"DotGram.Web.Rfc5322: ParseStrictMailboxList [whole]: 2: Ccontent_With3, Comment_With3",
	];

	/// <summary>
	/// Every rule that opens a way and reaches itself, the same way: the places as they are found before the
	/// readings are looked at (<c>Machine.KeepsPlacesEndingApart</c>). What is here and not above is a rule
	/// whose readings were shown to end apart; one going from above without having been here is a different
	/// change, to what recurs.
	/// </summary>
	static readonly string[] Recurring =
	[
		"DotGram.Benchmarks.Climbing: Climbed [whole]: 1: Expr",
		"DotGram.Compatibility.Settings: Nested [whole]: 1: Nest",
		"DotGram.Examples.Expressions.Calculator.Tape: BuildTree [whole]: 1: Expr_With3",
		"DotGram.Examples.Expressions.Calculator.Tape: EvaluateDecimal [whole]: 1: Expr_With2",
		"DotGram.Examples.Expressions.Calculator.Tape: EvaluateInt [whole]: 1: Expr_With1",
		"DotGram.Examples.Formats.XmlParser: ParseXml [whole]: 2: Content, Element",
		"DotGram.Examples.Languages.Filter.Tape: ParseFilter [whole]: 1: Expr",
		"DotGram.Examples.Languages.GramGrammar: ParseFile [whole]: 31: AllTest, Alternative, AnyTest, AnyTest_Settled, " +
			"Argument, Body, Captured, Glued, Guard, GuardBody, Marking, Namespace, OneTest, Operand, Prefixed, Primary, " +
			"Quantified, QuantifiedCore, QuantifiedCore_Settled, Rebinding_Settled, Rebindings, Recovery, RefOrCall, " +
			"Reference_Settled, Sequence, TestLeft, TestRight, Type, TypeArgs, Value, With",
		"DotGram.Tests.Calculators.OneRuleParser: Read [whole]: 1: Expr",
		"DotGram.Tests.Calculators.StrengthCalculator: Evaluate [whole]: 1: Expr",
		"DotGram.Web.Rfc5322: ParseAddressList, ParseMailboxList, ParseMailbox, ParseAddrSpec [whole]: 2: Ccontent, Comment",
		"DotGram.Web.Rfc5322: ParseStrictAddrSpec [whole]: 2: Ccontent_With1, Comment_With1",
		"DotGram.Web.Rfc5322: ParseStrictAddressList [whole]: 2: Ccontent_With4, Comment_With4",
		"DotGram.Web.Rfc5322: ParseStrictMailbox [whole]: 2: Ccontent_With2, Comment_With2",
		"DotGram.Web.Rfc5322: ParseStrictMailboxList [whole]: 2: Ccontent_With3, Comment_With3",
	];

	/// <summary>
	/// The grammars that work today, by the end of their names: a place in one of them is a price their
	/// parses would pay, and is refused here before the list above is looked at.
	/// </summary>
	static readonly string[] Working =
	[
		".Json", ".JsonParser", ".Rfc8259", ".CommandLine", ".MarkdownParser", ".Markdown",
	];

	[Fact]
	public void The_places_are_the_pinned_ones()
	{
		var found = Found(whole: false);

		var working = found
			.Where(static line => Working.Any(end => line.Substring(0, line.IndexOf(':')).EndsWith(end, StringComparison.Ordinal)))
			.ToList();

		Assert.True(working.Count == 0, "A grammar that works has a place:\n" + string.Join("\n", working));

		var pinned = Pinned.OrderBy(static line => line, StringComparer.Ordinal).ToList();

		Assert.True(
			found.SequenceEqual(pinned),
			"The places moved.\nNew:\n" + string.Join("\n", found.Except(pinned)) + "\nGone:\n" + string.Join("\n", pinned.Except(found)));
	}

	[Fact]
	public void The_rules_that_recur_are_the_pinned_ones()
	{
		var found  = Found(whole: true);
		var pinned = Recurring.OrderBy(static line => line, StringComparer.Ordinal).ToList();

		Assert.True(
			found.SequenceEqual(pinned),
			"The rules that recur moved.\nNew:\n" + string.Join("\n", found.Except(pinned)) + "\nGone:\n" + string.Join("\n", pinned.Except(found)));
	}

	/// <summary>
	/// The sites lines of every project, in order: the places, or with <paramref name="whole"/> the rules that
	/// recur, those whose readings end apart among them.
	/// </summary>
	static List<string> Found(bool whole)
	{
		var found = new List<string>();
		var told  = new StrongBox<int>();

		Machine.DoomAnalysesTold             = told;
		Machine.KeepsPlacesEndingApart.Value = whole;

		try
		{
			foreach (var project in Projects)
				found.AddRange(Sites(MemoUnitGrammars.Generate(project, units: null, reported: true)));
		}
		finally
		{
			Machine.DoomAnalysesTold             = null;
			Machine.KeepsPlacesEndingApart.Value = false;
		}

		// The count reaches the generator's work on whatever thread it ran.
		Assert.True(told.Value > 0, "No machine over characters was looked at for places.");

		found.Sort(StringComparer.Ordinal);

		return found;
	}

	/// <summary>The sites lines of every report a generation wrote, each after the name of its grammar.</summary>
	static IEnumerable<string> Sites(MemoUnitGrammars.Generated generated)
	{
		var reports = generated.Output.SyntaxTrees
			.Where(static tree => tree.FilePath.EndsWith(".DotGramReportDetail.g.cs", StringComparison.Ordinal));

		foreach (var tree in reports)
		{
			var grammar = "";

			foreach (var line in tree.ToString().Split('\n').Select(static line => line.TrimEnd('\r').TrimStart('\uFEFF')))
			{
				if (line.StartsWith("// DotGram: ", StringComparison.Ordinal))
					grammar = line.Substring("// DotGram: ".Length).Split(',')[0];
				else if (line.StartsWith("// sites ", StringComparison.Ordinal))
					yield return $"{grammar}: {line.Substring("// sites ".Length)}";
			}
		}
	}
}
