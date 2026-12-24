using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

using DotGram.Grammar.Emit;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The units of the memo of failures in the grammars that ship and are read over tokens
/// (<c>Machine.MemoUnits.cs</c>): how many of each kind the analysis finds, how each is keyed, which
/// the reader writes a bit for, and what that adds to the generated parser. Printed, a table a
/// grammar; and held to what the analysis promises of every grammar.
/// </summary>
/// <remarks>
/// Generated and not compiled: the table is the analysis's, said in the report a build may ask for.
/// </remarks>
public sealed class MemoUnitTableTests(ITestOutputHelper output)
{
	public static TheoryData<string> Grammars()
	{
		return [.. MemoUnitGrammars.All.Select(static one => one.Name)];
	}

	[Theory]
	[MemberData(nameof(Grammars))]
	public void A_shipped_token_grammar_has_its_units_tabled(string name)
	{
		var grammar = MemoUnitGrammars.Named(name);
		var told    = new StrongBox<int>();

		Machine.DoomAnalysesTold = told;

		MemoUnitGrammars.Generated plain;
		MemoUnitGrammars.Generated with;

		try
		{
			plain = MemoUnitGrammars.Generate(grammar, units: null);
			with  = MemoUnitGrammars.Generate(grammar, units: 0, reported: true);
		}
		finally
		{
			Machine.DoomAnalysesTold = null;
		}

		// A package of this grammar alone compiles whole, as its build compiles it: the slow tests run what they compile,
		// and a source the package's build adds that the compilation lacks shows here, on a push.
		if (MemoUnitGrammars.All.Count(one => one.Package == grammar.Package) == 1)
			Assert.Empty(plain.Output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static one => one.Severity == DiagnosticSeverity.Error).Take(20));

		// Read over a lexer, every machine of the parser is over kinds: none is looked at for places
		// (Machine.Doom.cs), not walked and not reported. The_count_of_place_analyses_reaches_the_generator
		// shows the count is not zero for want of counting.
		Assert.Equal(0, told.Value);
		Assert.DoesNotContain(with.Report, static line => line.StartsWith("sites ", StringComparison.Ordinal));

		var report = with.Report.Where(static line => line.StartsWith("unit", StringComparison.Ordinal)).ToList();
		var units  = report.Where(static line => line.StartsWith("unit ", StringComparison.Ordinal)).Select(Unit.Read).ToList();
		var text   = new StringBuilder();

		// The parser as it is beside the one with the bits: what the bits cost in text.
		var bare  = with.Parser;
		var added = Encoding.UTF8.GetByteCount(bare) - Encoding.UTF8.GetByteCount(plain.Parser);

		text.AppendLine(CultureInfo.InvariantCulture, $"## {name}");
		text.AppendLine();
		text.AppendLine(CultureInfo.InvariantCulture, $"Generated parser: {Encoding.UTF8.GetByteCount(plain.Parser):N0} bytes without the units, {Encoding.UTF8.GetByteCount(bare):N0} with ({added:+#,0;-#,0;0}, {100.0 * added / Encoding.UTF8.GetByteCount(plain.Parser):F2} %).");
		text.AppendLine();
		text.AppendLine("| Kind | units | plain | with start | not remembered | strength in key | written | characters added |");
		text.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|");

		foreach (var kind in new[] { "Entry", "Rule", "Alternative", "Option", "Turn", "InPlace" })
		{
			var of = units.Where(unit => unit.Kind == kind).ToList();

			text.AppendLine(CultureInfo.InvariantCulture,
				$"| {kind} | {of.Count} | {of.Count(static unit => unit.Key == "plain")} | {of.Count(static unit => unit.Key == "with start")} | " +
				$"{of.Count(static unit => unit.Key == "not")} | {of.Count(static unit => unit.Strength)} | {of.Count(static unit => unit.Written == "method")} | {of.Sum(static unit => unit.Added)} |");
		}

		text.AppendLine();
		text.AppendLine("Not remembered, by reason: " + Counted(units.Where(static unit => unit.Key == "not").Select(static unit => unit.Why)));
		text.AppendLine("Not written, by reason: " + Counted(units.Where(static unit => unit.Kind != "Entry" && unit.Written != "method").Select(static unit => unit.Written)));
		text.AppendLine("Read by a guard, a selector or a back-reference, from what the rule handed: " + Counted(units.SelectMany(static unit => unit.Handed)));
		text.AppendLine();

		foreach (var line in report)
			text.AppendLine(line);

		output.WriteLine(text.ToString());

		if (Environment.GetEnvironmentVariable("MEMO_UNIT_TABLES") is { Length: > 0 } directory)
		{
			Directory.CreateDirectory(directory);
			File.WriteAllText(Path.Combine(directory, name.Replace(':', '-') + ".md"), text.ToString());
		}

		// With no units asked for the parser is what it was, and says nothing of them.
		Assert.DoesNotContain("ways.Unit", plain.Parser, StringComparison.Ordinal);
		Assert.NotEmpty(report);

		// A unit that is not remembered says why; one keyed with its rule's start says what it reads; and none of those is written.
		Assert.All(units.Where(static unit => unit.Key == "not"), static unit => Assert.False(string.IsNullOrEmpty(unit.Why), unit.Line));
		Assert.All(units.Where(static unit => unit.Key == "with start"), static unit => Assert.NotEmpty(unit.Handed));
		Assert.All(units.Where(static unit => unit.Key == "not"), static unit => Assert.NotEqual("method", unit.Written));

		// Every bit the reader wrote is asked where its method begins and set where it fails, once each.
		var written = units.Count(static unit => unit.Written == "method");

		// A parser with several readings writes each machine's again, so the count is of the report's machines at least.
		Assert.True(Occurrences(bare, "ways.UnitFailed(") >= written, $"{written} units written, {Occurrences(bare, "ways.UnitFailed(")} asked.");
		Assert.Equal(Occurrences(bare, "ways.UnitFailed("), Occurrences(bare, "if (unitCredit < 0) UnitFail("));
	}

	/// <summary>
	/// The count the theory above holds at zero counts where there is something to count: a grammar
	/// read over characters with a way back, through the same generator.
	/// </summary>
	[Fact]
	public void The_count_of_place_analyses_reaches_the_generator()
	{
		var told = new StrongBox<int>();

		Machine.DoomAnalysesTold = told;

		try
		{
			GeneratorDriverTests.RunGenerator(
				"[DotGram.Gram(\"Nest = '(' & Nest & ')' | '(' & ')'\\nparse Nest as Read\")] public partial class Parser;");
		}
		finally
		{
			Machine.DoomAnalysesTold = null;
		}

		Assert.True(told.Value > 0, "No machine over characters was looked at for places.");
	}

	static string Counted(IEnumerable<string?> items)
	{
		var counted = items.GroupBy(static one => one ?? "in place", StringComparer.Ordinal)
			.OrderByDescending(static group => group.Count()).ThenBy(static group => group.Key, StringComparer.Ordinal)
			.Select(static group => $"{group.Key} {group.Count()}")
			.ToList();

		return counted.Count == 0 ? "none." : string.Join("; ", counted) + ".";
	}

	static int Occurrences(string text, string what)
	{
		var count = 0;

		for (var at = text.IndexOf(what, StringComparison.Ordinal); at >= 0; at = text.IndexOf(what, at + what.Length, StringComparison.Ordinal))
			count++;

		return count;
	}

	/// <summary>One unit as the report says it, its facts between bars.</summary>
	sealed record Unit(string Line, string Kind, string Key, bool Strength, string? Why, IReadOnlyList<string> Handed, string? Written, int Added)
	{
		public static Unit Read(string line)
		{
			var facts = line.Split(" | ");

			return new Unit(
				line,
				facts[2],
				facts[4],
				facts[5].Length > 0,
				facts[6].Length > 0 ? facts[6] : null,
				facts[7].Length > 0 ? facts[7].Split(", ") : [],
				facts[8].Length > 0 ? facts[8] : null,
				int.Parse(facts[9], CultureInfo.InvariantCulture));
		}
	}
}
