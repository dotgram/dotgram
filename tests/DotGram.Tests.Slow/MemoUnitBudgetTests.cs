using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// How much work the readings of honest texts make, held against the budgets a reading could be
/// armed by (<c>Machine.MemoUnits.cs</c>): for every text of a shipped token grammar's tests, the
/// entries of the rules that probe the stack that each reading of it made, a token of its input;
/// and for the budgets 4, 8, 16, 32 and 64 the share of readings that would pass them and begin to
/// remember. Printed, a table a grammar: what a budget is chosen from.
/// </summary>
/// <remarks>
/// The parsers are compiled to count and to remember nothing, so what is counted is the work of
/// today's reader. A text is read through every publication of its parser that takes it, since a
/// test's text was written for one of them and which is not said beside it; the readings of a text
/// a publication refuses are tabled apart, a text handed to the wrong entry among them.
/// </remarks>
public sealed class MemoUnitBudgetTests(ITestOutputHelper output)
{
	static readonly int[] Budgets = [4, 8, 16, 32, 64];

	[Theory]
	[InlineData("T-SQL")]
	[InlineData("SQL:2023")]
	[InlineData("SQL-92")]
	[InlineData("PostgreSQL")]
	[InlineData("QL")]
	[InlineData("EL")]
	public void The_work_of_honest_readings_is_tabled_against_the_budgets(string name)
	{
		var (parser, entries, texts) = Corpus(name);

		var readings = new List<(int Work, int Tokens)>();
		var accepted = new List<(int Work, int Tokens)>();
		var refused  = new List<(int Work, int Tokens)>();

		Hook(parser.Assembly, (work, tokens) => readings.Add((work, tokens)));

		try
		{
			foreach (var text in texts)
				foreach (var entry in entries)
				{
					readings.Clear();

					var match = entry.Invoke(null, [text])!;

					((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)! ? accepted : refused).AddRange(readings);
				}
		}
		finally
		{
			Hook(parser.Assembly, null);
		}

		var table = new StringBuilder();

		table.AppendLine(CultureInfo.InvariantCulture, $"## {name}: {texts.Count:N0} texts through {entries.Count} {(entries.Count == 1 ? "entry" : "entries")}");
		table.AppendLine();
		table.AppendLine("| Readings | count | tokens, median | tokens, most | entries a token: median | 99th | most | " + string.Join(" | ", Budgets.Select(static budget => $"armed at {budget}")) + " |");
		table.AppendLine("|---|---:|---:|---:|---:|---:|---:|" + string.Concat(Budgets.Select(static _ => "---:|")));
		table.AppendLine(Row("of a text accepted", accepted));
		table.AppendLine(Row("of a text refused", refused));

		output.WriteLine(table.ToString());

		if (Environment.GetEnvironmentVariable("MEMO_UNIT_TABLES") is { Length: > 0 } directory)
		{
			Directory.CreateDirectory(directory);
			File.WriteAllText(Path.Combine(directory, "budget-" + name.Replace(':', '-') + ".md"), table.ToString());
		}

		Assert.NotEmpty(accepted);
		Assert.Contains(accepted, static reading => reading.Work > 0);
	}

	/// <summary>
	/// The nests the memo of failures is for, beside the honest texts: brackets a hundred and four hundred deep,
	/// closed and left open, through every publication of a SQL parser. What a deep reading costs a token today,
	/// and so which budgets such a reading would pass.
	/// </summary>
	[Theory]
	[InlineData("T-SQL")]
	[InlineData("SQL:2023")]
	[InlineData("SQL-92")]
	[InlineData("PostgreSQL")]
	public void The_work_of_deep_nests_is_tabled_against_the_budgets(string name)
	{
		var (parser, _, _) = Corpus(name);

		var entries  = Entries(parser, FailureMemoEqualityTests.Publications(parser));
		var readings = new List<(int Work, int Tokens)>();
		var table    = new StringBuilder();

		table.AppendLine(CultureInfo.InvariantCulture, $"## {name}: nests of brackets");
		table.AppendLine();
		table.AppendLine("| Text | entry | accepted | readings | tokens | entries a token, the reading that made most | " + string.Join(" | ", Budgets.Select(static budget => $"armed at {budget}")) + " |");
		table.AppendLine("|---|---|---|---:|---:|---:|" + string.Concat(Budgets.Select(static _ => "---|")));

		Hook(parser.Assembly, (work, tokens) => readings.Add((work, tokens)));

		try
		{
			foreach (var depth in new[] { 100, 400 })
				foreach (var (label, text) in new[]
				{
					($"{depth} deep, closed", new string('(', depth) + "a = 1" + new string(')', depth)),
					($"{depth} deep, open", new string('(', depth) + "a = 1"),
					($"{depth} deep, a comparison after", new string('(', depth) + "a" + new string(')', depth) + " = 1"),
					($"{depth} deep, a value alone", new string('(', depth) + "a" + new string(')', depth)),
				})
				{
					foreach (var entry in entries)
					{
						readings.Clear();

						var match = entry.Invoke(null, [text])!;

						// Only where the nest is the entry's to read: an entry that refuses it at its first token says
						// nothing, and one whose rules never come back to themselves counts nothing.
						if (readings.Count == 0 || readings.Max(static one => one.Work) < depth)
							continue;

						var most = readings.OrderByDescending(static one => (double)one.Work / one.Tokens).First();

						table.AppendLine(string.Create(CultureInfo.InvariantCulture,
							$"| {label} | {entry.Name} | {match.GetType().GetProperty("IsSuccess")!.GetValue(match)} | {readings.Count} | {most.Tokens - 1} | {(double)most.Work / most.Tokens:F2} | ") +
							string.Join(" | ", Budgets.Select(budget => most.Work > (long)budget * most.Tokens ? "yes" : "no")) + " |");
					}
				}
		}
		finally
		{
			Hook(parser.Assembly, null);
		}

		output.WriteLine(table.ToString());

		if (Environment.GetEnvironmentVariable("MEMO_UNIT_TABLES") is { Length: > 0 } directory)
		{
			Directory.CreateDirectory(directory);
			File.WriteAllText(Path.Combine(directory, "budget-nests-" + name.Replace(':', '-') + ".md"), table.ToString());
		}
	}

	static string Row(string what, List<(int Work, int Tokens)> readings)
	{
		if (readings.Count == 0)
			return $"| {what} | 0 | | | | | |" + string.Concat(Budgets.Select(static _ => " |"));

		var ratios = readings.Select(static one => (double)one.Work / one.Tokens).OrderBy(static one => one).ToList();
		var tokens = readings.Select(static one => one.Tokens).OrderBy(static one => one).ToList();

		return string.Create(CultureInfo.InvariantCulture,
			$"| {what} | {readings.Count:N0} | {tokens[tokens.Count / 2] - 1} | {tokens[^1] - 1} | {ratios[ratios.Count / 2]:F2} | {ratios[(int)(ratios.Count * 0.99)]:F2} | {ratios[^1]:F2} | ") +
			string.Join(" | ", Budgets.Select(budget =>
			{
				var armed = readings.Count(one => one.Work > (long)budget * one.Tokens);

				return string.Create(CultureInfo.InvariantCulture, $"{armed} ({100.0 * armed / readings.Count:F2} %)");
			})) + " |";
	}

	/// <summary>A grammar's parser compiled to count, the entries a text is read through, and the texts of its tests.</summary>
	static (Type Parser, List<MethodInfo> Entries, List<string> Texts) Corpus(string name)
	{
		var tests = Path.Combine(SourceRoot.Directory, "tests");

		switch (name)
		{
			case "QL":
			{
				var parser = MemoUnitEqualityTests.Loaded(MemoUnitGrammars.Generate(MemoUnitGrammars.Query, units: null, measured: true)).GetType("DotGram.QueryLanguage.QlGrammar")!;

				return (parser, Entries(parser, FailureMemoEqualityTests.Publications(parser)), MemoUnitEqualityTests.Literals(Path.Combine(tests, "DotGram.QueryLanguage.Tests")));
			}

			case "EL":
			{
				var parser = MemoUnitEqualityTests.Loaded(MemoUnitGrammars.Generate(MemoUnitGrammars.Expression, units: null, measured: true)).GetType("DotGram.ExpressionLanguage.ExpressionParser")!;

				return (
					parser,
					Entries(parser, ["TryParse"]),
					[.. MemoUnitEqualityTests.Literals(Path.Combine(tests, "DotGram.Tests", "ExpressionLanguage")).Where(static text => text.Contains("=>", StringComparison.Ordinal))]);
			}
		}

		var (grammar, prefix) = name switch
		{
			"T-SQL"    => (SqlVariants.TransactSql, "TransactSql"),
			"SQL:2023" => (SqlVariants.Standard, "SqlStandard"),
			"SQL-92"   => (SqlVariants.Sql92, "Sql92"),
			_          => (SqlVariants.PostgreSql, "PostgreSql"),
		};

		var sql   = SqlVariants.Parser(grammar, "off", memo: true, counts: false, immediate: true, measured: true);
		var texts = FailureMemoEqualityTests.Harvested(prefix).Where(static text => text.Length > 0).ToList();

		// T-SQL's corpus is statements, and its tests' texts whatever their entry reads.
		if (grammar == SqlVariants.TransactSql)
			return (sql, Entries(sql, [SqlVariants.Entry(grammar, "TryParseStatement")]), [.. FailureMemoEqualityTests.Statements(), .. texts]);

		return (sql, Entries(sql, FailureMemoEqualityTests.Publications(sql)), texts);
	}

	static List<MethodInfo> Entries(Type parser, IEnumerable<string> names)
	{
		return [.. names.Select(name => parser.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, binder: null, [typeof(string)], modifiers: null)!)];
	}

	/// <summary>What every reading of the assembly's parsers tells at its end: the entries it made, and the tokens of its input and one.</summary>
	static void Hook(Assembly assembly, Action<int, int>? told)
	{
		var hooks = assembly.GetTypes()
			.Select(static type => type.GetField("UnitsMeasured", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
			.Where(static field => field is not null)
			.ToList();

		Assert.NotEmpty(hooks);

		foreach (var hook in hooks)
			hook!.SetValue(null, told);
	}
}
