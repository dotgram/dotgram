using System;
using System.Linq;
using System.Reflection;

using DotGram.Sql.PostgreSql;
using DotGram.Sql.Standard;
using DotGram.Sql.TransactSql;

using Xunit;

using static DotGram.Sql.Tests.SqlParserApiTests;

namespace DotGram.Sql.Tests;

/// <summary>
/// The gateway's readings inside a larger text: a window and a position against the static entries' own window and
/// positional forms, and a batch of plain SQL cut from a larger script against the static reading of its text alone.
/// </summary>
public sealed class SqlParserApiWindowTests(ITestOutputHelper output)
{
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
		var batches  = CorpusBatches().ToList();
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

		output.WriteLine($"{batches.Count} batches; {compared} readings compared, {accepted} accepted");

		Assert.True(compared > 40_000, $"{compared} readings compared");
		Assert.True(accepted > 40_000, $"{accepted} readings accepted");
	}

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

			var moved = Spans(reference.Value!).Select(span => span.Known ? span with { At = span.At + batch.At, GapStart = span.GapStart + batch.At } : span);

			Assert.Equal(moved, Spans(read.Value));
		}

		Assert.Equal(1, refused);
		Assert.Equal(1, empty);
	}

	/// <summary>A static entry of a text and a position, by name.</summary>
	static Func<string, int, Answer> Positional(Type door, string name)
	{
		var method = door.GetMethod(name, BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(int)])!;

		return (text, at) => Box(method.Invoke(null, [text, at])!);
	}

	/// <summary>A static entry of a window of a text, by name.</summary>
	static Func<string, int, int, Answer> Windowed(Type door, string name)
	{
		var method = door.GetMethod(name, BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(int), typeof(int)])!;

		return (text, at, length) => Box(method.Invoke(null, [text, at, length])!);
	}
}
