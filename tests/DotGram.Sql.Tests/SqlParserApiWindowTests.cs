using System;
using System.Linq;
using System.Reflection;

using DotGram.Sql.PostgreSql;
using DotGram.Sql.Standard;
using DotGram.Sql.TransactSql;

using Xunit;

using Ast = DotGram.Sql.Ast;

using static DotGram.Sql.Tests.SqlParserApiTests;
using static DotGram.Sql.Tests.SqlParserApiWindowTests;

namespace DotGram.Sql.Tests;

/// <summary>
/// The gateway's readings inside a larger text: a window and a position against the static entries' own window and
/// positional forms, and a batch of plain SQL cut from a larger script against the static reading of its text alone.
/// </summary>
public sealed class SqlParserApiWindowTests(ITestOutputHelper output)
{
	static readonly SqlParserOptions Located = new() { Locations = true };

	/// <summary>
	/// Batches cut from a larger script — statements with a comment after them, a batch of nothing but a comment, one
	/// refused — read by the standard's and PostgreSQL's parsers as the static entry reads each batch's text alone: the
	/// same statements, their spans moved to where the batch begins, no statements for the comment, and the refusal at
	/// the same place in the batch saying the same.
	/// </summary>
	[Theory]
	[InlineData("StandardSql")]
	[InlineData("Sql92")]
	[InlineData("PostgreSql")]
	public void A_cut_batch_of_plain_SQL_reads_as_its_text_alone(string dialect)
	{
		const string script = "SELECT a FROM t\nGO\n  -- only a comment\nGO\nSELECT b FROM u /* after */ \nGO\nSELECT c FROM\nGO\nSELECT d FROM v; SELECT e FROM w\n";

		(ISqlParser parser, Func<string, Answer> old) = dialect switch
		{
			"StandardSql" => ((ISqlParser)SqlParser.StandardSql(options: Located), (Func<string, Answer>)(text => Box(SqlStandardParser.TryParseSql(text)))),
			"Sql92"       => (SqlParser.StandardSql(StandardSqlVersion.Sql92, Located), Static(typeof(Sql92Parser), "TryParseSql")),
			_             => ((ISqlParser)SqlParser.PostgreSql(options: Located), text => Box(PostgreSqlParser.Located.TryParseSql(text))),
		};

		var cut     = SqlScript.Read(script).Batches;
		var refused = 0;
		var empty   = 0;

		Assert.Equal(5, cut.Count);

		foreach (var batch in cut)
		{
			var alone = batch.ToString();
			var read  = parser.TryParseSql(batch);

			if (alone.Trim() is var trimmed && trimmed.StartsWith("--", StringComparison.Ordinal))
			{
				Assert.True(read.IsSuccess, read.Error);
				Assert.Empty(read.Value);
				empty++;

				continue;
			}

			var reference = old(alone);

			Assert.Equal(reference.IsSuccess, read.IsSuccess);

			if (!read.IsSuccess)
			{
				Assert.Equal(reference.Position + batch.At, read.Position);
				Assert.Equal(reference.Error, read.Error);
				refused++;

				continue;
			}

			Assert.Equal(reference.Value, read.Value);

			var moved = Spans(reference.Value!).Select(span => span.IsKnown ? span with { At = span.At + batch.At, GapStart = span.GapStart + batch.At } : span);

			Assert.Equal(moved, Spans(read.Value));
		}

		Assert.Equal(1, refused);
		Assert.Equal(1, empty);
	}

	/// <summary>
	/// Texts whose positions fall inside words, comments and strings as well as at their starts.
	/// </summary>
	static readonly string[] Positioned =
	[
		"SELECT 1", "-- c", "/* c */", "DATE '2020-01-01'", "x int", "1e5", "$10.5", "N'ab' + 'c''d'",
		"SELECT a FROM t WHERE b = 'x y' -- c\n AND c = 1", "CAST(1 AS int) + 2", "a = 1 OR b IN (1, 2)",
		"SELECT \"a b\" FROM t /* x */ ; SELECT 2", "INSERT INTO t VALUES (1, 'it''s')", "  SELECT  a  ",
	];

	/// <summary>
	/// From every position of every text, each entry of each dialect answers as the static positional entry of the same
	/// rule: a position inside a word, a comment or a string begins at the next word of the whole text, as the static
	/// one does, plain and located, at T-SQL's oldest and newest level.
	/// </summary>
	[Theory]
	[InlineData("TransactSql100")]
	[InlineData("TransactSql170")]
	[InlineData("StandardSql")]
	[InlineData("Sql92")]
	[InlineData("PostgreSql")]
	public void Every_position_answers_as_the_static_positional_entry(string dialect)
	{
		var compared = 0;

		foreach (var locate in new[] { false, true })
		{
			var (parser, door, names) = dialect switch
			{
				"TransactSql100" => ((ISqlParser)SqlParser.TransactSql(TransactSqlVersion.Sql2008, locate ? Located : null), typeof(TransactSqlParser.Located), TransactSqlNames("100")),
				"TransactSql170" => (SqlParser.TransactSql(TransactSqlVersion.Sql2025, locate ? Located : null), typeof(TransactSqlParser.Located), TransactSqlNames("170")),
				"StandardSql"    => (SqlParser.StandardSql(options: locate ? Located : null), typeof(SqlStandardParser), ["TryParseSql", "TryParseStatement", "TryParseSearchCondition", "TryParseExpression", "TryParseValue", "TryParseDataType"]),
				"Sql92"          => (SqlParser.StandardSql(StandardSqlVersion.Sql92, locate ? Located : null), typeof(Sql92Parser), ["TryParseSql", "TryParseSelect", "TryParseSearchCondition", "TryParseValueExpression", "TryParseValue", "TryParseDataType"]),
				_                => (SqlParser.PostgreSql(options: locate ? Located : null), locate ? typeof(PostgreSqlParser.Located) : typeof(PostgreSqlParser), new[] { "TryParseSql", "TryParseStatement", "TryParseSearchCondition", "TryParseExpression", "TryParseValue", "TryParseDataType" }),
			};

			var tsql = dialect.StartsWith("TransactSql", StringComparison.Ordinal);

			for (var entry = 0; entry < names.Length; entry++)
			{
				if (names[entry].Length == 0)
					continue;

				var old = Positional(door, names[entry]);

				foreach (var text in Positioned)
				{
					for (var at = 0; at <= text.Length; at++)
					{
						var reference = tsql ? TransactSqlReading(old, text, at, locate, carry: entry is 2 or 3) : old(text, at);
						var what      = $"{names[entry]} '{text}' at {at}";

						switch (entry)
						{
							case 0:  Same(reference, parser.TryParseSql(text, at), locate, what);             break;
							case 1:  Same(reference, parser.TryParseStatement(text, at), locate, what);       break;
							case 2:  Same(reference, parser.TryParseSearchCondition(text, at), locate, what); break;
							case 3:  Same(reference, parser.TryParseExpression(text, at), locate, what);      break;
							case 4:  Same(reference, parser.TryParseValue(text, at), locate, what);           break;
							default: Same(reference, parser.TryParseDataType(text, at), locate, what);        break;
						}

						compared++;
					}
				}
			}
		}

		output.WriteLine($"{compared} positional readings compared");

		Assert.True(compared > 2_000, $"{compared} positional readings compared");
	}

	/// <summary>T-SQL's readings at a level, through the located door's internal entries, as the gateway's are read.</summary>
	static string[] TransactSqlNames(string level)
	{
		return
		[
			"TryParseSyntaxSql" + level, "TryParseSyntaxStatement" + level, "TryParseSyntaxSearchCondition" + level,
			"TryParseSyntaxExpression" + level, "TryParseSyntaxValue", "TryParseSyntaxDataType",
		];
	}

	/// <summary>A T-SQL reading from a position, told its text and whether it locates, and its tree carried as the entries carry it.</summary>
	static Answer TransactSqlReading(Func<string, int, Answer> read, string text, int at, bool locate, bool carry)
	{
		using var reading = Build.Over(text, locate);

		var answer = read(text, at);

		if (!answer.IsSuccess)
			return answer;

		return answer.Value switch
		{
			Build.Statement[] many => answer with { Value = Build.Carried(many, locate) },
			Build.Statement one    => answer with { Value = Build.Carried(one, locate) },
			Ast.Expression value when carry => answer with { Value = Build.Carried(value, locate) },
			_ => answer,
		};
	}

	/// <summary>A static entry of a text and a position, public or internal, by name.</summary>
	internal static Func<string, int, Answer> Positional(Type door, string name)
	{
		var method = door.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string), typeof(int)])!;

		return (text, at) => Box(method.Invoke(null, [text, at])!);
	}

	/// <summary>A static entry of a window of a text, by name.</summary>
	internal static Func<string, int, int, Answer> Windowed(Type door, string name)
	{
		var method = door.GetMethod(name, BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(int), typeof(int)])!;

		return (text, at, length) => Box(method.Invoke(null, [text, at, length])!);
	}
}

/// <summary>
/// The gateway's windows and positions against the static forms over the whole ScriptDom corpus, cut into
/// <see cref="Parts"/> parts of its batches, a class each, below, which xUnit runs beside each other; the parts together
/// read every batch.
/// </summary>
public abstract class SqlParserApiWindowCorpusTests(ITestOutputHelper output, int part)
{
	/// <summary>How many parts the corpus is cut into.</summary>
	const int Parts = 4;

	static readonly SqlParserOptions Located = new() { Locations = true };

	const string Lead = "/* lead */ ";

	const string Tail = " ; )";

	/// <summary>
	/// Every batch of the ScriptDom corpus between a comment and a stray tail, read from where it begins through
	/// <c>Sql</c> and <c>Statement</c> at the oldest and the newest level, plain and located: from a position as the
	/// static positional entry reads it, and in a window of the batch as the static window entry reads it.
	/// </summary>
	[Fact]
	public void TSql_windows_and_positions_answer_as_the_static_forms_do()
	{
		var batches  = InPart(CorpusBatches(), part, Parts).ToList();
		var compared = 0;
		var accepted = 0;

		foreach (var level in new[] { TransactSqlVersion.Sql2008, TransactSqlVersion.Sql2025 })
		{
			var number = ((int)level).ToString(System.Globalization.CultureInfo.InvariantCulture);

			foreach (var locate in new[] { false, true })
			{
				var parser          = SqlParser.TransactSql(level, locate ? Located : null);
				var door            = locate ? typeof(TransactSqlParser.Located) : typeof(TransactSqlParser);
				var sqlFrom         = Positional(door, "TryParseSql" + number);
				var statementFrom   = Positional(door, "TryParseStatement" + number);
				var sqlWindow       = Windowed(door, "TryParseSql" + number);
				var statementWindow = Windowed(door, "TryParseStatement" + number);

				foreach (var batch in batches)
				{
					var text = Lead + batch + Tail;
					var at   = Lead.Length;

					accepted += Same(sqlFrom(text, at), parser.TryParseSql(text, at), locate, batch) ? 1 : 0;
					accepted += Same(statementFrom(text, at), parser.TryParseStatement(text, at), locate, batch) ? 1 : 0;
					accepted += Same(sqlWindow(text, at, batch.Length), parser.TryParseSql(text, at, batch.Length), locate, batch) ? 1 : 0;
					accepted += Same(statementWindow(text, at, batch.Length), parser.TryParseStatement(text, at, batch.Length), locate, batch) ? 1 : 0;
					compared += 4;
				}
			}
		}

		output.WriteLine($"part {part} of {Parts}: {batches.Count} batches; {compared} readings compared, {accepted} accepted");

		Assert.True(compared > 40_000 / Parts, $"{compared} readings compared");
		Assert.True(accepted > 40_000 / Parts, $"{accepted} readings accepted");
	}
}

/// <inheritdoc cref="SqlParserApiWindowCorpusTests"/>
public sealed class SqlParserApiWindowCorpusTests0(ITestOutputHelper output) : SqlParserApiWindowCorpusTests(output, 0);

/// <inheritdoc cref="SqlParserApiWindowCorpusTests"/>
public sealed class SqlParserApiWindowCorpusTests1(ITestOutputHelper output) : SqlParserApiWindowCorpusTests(output, 1);

/// <inheritdoc cref="SqlParserApiWindowCorpusTests"/>
public sealed class SqlParserApiWindowCorpusTests2(ITestOutputHelper output) : SqlParserApiWindowCorpusTests(output, 2);

/// <inheritdoc cref="SqlParserApiWindowCorpusTests"/>
public sealed class SqlParserApiWindowCorpusTests3(ITestOutputHelper output) : SqlParserApiWindowCorpusTests(output, 3);
