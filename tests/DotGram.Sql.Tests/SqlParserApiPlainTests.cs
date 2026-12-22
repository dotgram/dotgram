using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using DotGram.Sql.PostgreSql;
using DotGram.Sql.Standard;

using Xunit;

using Ast = DotGram.Sql.Ast;

using static DotGram.Sql.Tests.SqlParserApiTests;

namespace DotGram.Sql.Tests;

/// <summary>
/// <see cref="SqlParser"/> over the dialects with no levels — SQL:2023, SQL-92 and PostgreSQL — held to the readings
/// it wraps: each entry, plain and asked for locations, answers what the dialect's static entry of the same rule
/// answers, the same tree and spans, or a refusal at the same place saying the same; and a script is one batch of what
/// the static <c>Sql</c> reads.
/// </summary>
/// <remarks>
/// Cut into <see cref="Parts"/> parts of the texts, a class each, below: a class's tests run one after another and a
/// whole walk took a minute, so xUnit runs the parts beside each other. The parts together read every text.
/// </remarks>
public abstract class SqlParserApiPlainTests(ITestOutputHelper output, int part)
{
	/// <summary>How many parts the texts are cut into.</summary>
	const int Parts = 8;

	static readonly SqlParserOptions Located = new() { Locations = true };

	/// <summary>The entries of a dialect: the gateway's name and the static entry it reads through.</summary>
	static readonly (string Entry, string Standard, string Sql92, string PostgreSql)[] Entries =
	[
		("Sql",             "TryParseSql",             "TryParseSql",             "TryParseSql"),
		("Statement",       "TryParseStatement",       "TryParseSelect",          "TryParseStatement"),
		("SearchCondition", "TryParseSearchCondition", "TryParseSearchCondition", "TryParseSearchCondition"),
		("Expression",      "TryParseExpression",      "TryParseValueExpression", "TryParseExpression"),
		("Value",           "TryParseValue",           "TryParseValue",           "TryParseValue"),
		("DataType",        "TryParseDataType",        "TryParseDataType",        "TryParseDataType"),
	];

	/// <summary>
	/// The strings of the standard's and SQL-92's tests, and every statement of the ScriptDom corpus cut at its
	/// semicolons, through every entry of SQL:2023 and SQL-92, plain and located (which locates nothing: the grammars
	/// have no located reading).
	/// </summary>
	[Theory]
	[InlineData(StandardSqlVersion.Sql2023)]
	[InlineData(StandardSqlVersion.Sql92)]
	public void Standard_entries_answer_as_the_static_entries_do(object asked)
	{
		var version = (StandardSqlVersion)asked;

		var all   = TestStrings(typeof(SqlStandardParserTests), typeof(SqlStandardTreeTests), typeof(SqlStandardEntryTests), typeof(Sql92ParserTests), typeof(Sql92TreeTests))
			.Concat(CorpusBatches().SelectMany(static batch => batch.Split(';')).Select(static piece => piece.Trim()).Where(static piece => piece.Length > 0))
			.Distinct(StringComparer.Ordinal)
			.ToList();
		var texts = InPart(all, part, Parts).ToList();
		var door  = version == StandardSqlVersion.Sql92 ? typeof(Sql92Parser) : typeof(SqlStandardParser);

		var (compared, accepted) = Compare(texts, locate => SqlParser.StandardSql(version, locate ? Located : null), locate => door,
			entry => version == StandardSqlVersion.Sql92 ? entry.Sql92 : entry.Standard);

		output.WriteLine($"part {part} of {Parts}: {texts.Count} of {all.Count} texts; {compared} readings compared, {accepted} accepted");

		Assert.True(all.Count > 8_000, $"{all.Count} texts");
		Assert.True(accepted > (version == StandardSqlVersion.Sql92 ? 1_000 : 5_000) / Parts, $"{accepted} readings accepted");

		foreach (var text in texts)
			Assert.DoesNotContain(Spans(SqlParser.StandardSql(version, Located).TryParseSql(text).Value ?? []), static span => span.Known);
	}

	/// <summary>
	/// The strings of PostgreSQL's tests and every statement of its regression corpus cut at its semicolons, through
	/// every entry PostgreSQL has, plain against the plain door and located against the located one.
	/// </summary>
	[Fact]
	public void PostgreSql_entries_answer_as_the_static_entries_do()
	{
		var root  = Path.GetFullPath(Path.Combine(Here(), "..", "Corpus", "PostgreSql", "sql"));
		var all   = TestStrings(typeof(PostgreSqlExpressionTests), typeof(PostgreSqlObjectTests), typeof(PostgreSqlTableTests), typeof(PostgreSqlLexicalTests))
			.Concat(Directory.GetFiles(root, "*.sql").OrderBy(static file => file, StringComparer.Ordinal)
				.SelectMany(static file => File.ReadAllText(file).Split(';'))
				.Select(static piece => piece.Trim())
				.Where(static piece => piece.Length > 0 && piece.Length < 4_000))
			.Distinct(StringComparer.Ordinal)
			.ToList();
		var texts = InPart(all, part, Parts).ToList();

		var (compared, accepted) = Compare(texts, locate => SqlParser.PostgreSql(options: locate ? Located : null),
			locate => locate ? typeof(PostgreSqlParser.Located) : typeof(PostgreSqlParser), entry => entry.PostgreSql);

		output.WriteLine($"part {part} of {Parts}: {texts.Count} of {all.Count} texts; {compared} readings compared, {accepted} accepted");

		Assert.True(all.Count > 10_000, $"{all.Count} texts");
		Assert.True(accepted > 10_000 / Parts, $"{accepted} readings accepted");
	}

	/// <summary>Every text through every entry the dialect has, plain and located, and as a script.</summary>
	static (int Compared, int Accepted) Compare(
		List<string> texts, Func<bool, ISqlParser> parser, Func<bool, Type> door, Func<(string Entry, string Standard, string Sql92, string PostgreSql), string> name)
	{
		var compared = 0;
		var accepted = 0;

		foreach (var locate in new[] { false, true })
		{
			var gateway = parser(locate);

			foreach (var entry in Entries)
			{
				if (name(entry) is not { Length: > 0 } method)
					continue;

				var old = Static(door(locate), method);

				foreach (var text in texts)
				{
					var reference = old(text);
					var same      = entry.Entry switch
					{
						"Sql"             => Same(reference, gateway.TryParseSql(text), locate, text),
						"Statement"       => Same(reference, gateway.TryParseStatement(text), locate, text),
						"SearchCondition" => Same(reference, gateway.TryParseSearchCondition(text), locate, text),
						"Expression"      => Same(reference, gateway.TryParseExpression(text), locate, text),
						"Value"           => Same(reference, gateway.TryParseValue(text), locate, text),
						_                 => Same(reference, gateway.TryParseDataType(text), locate, text),
					};

					// A script of plain SQL is one batch of what Sql reads.
					if (entry.Entry == "Sql")
					{
						var batches = reference.IsSuccess
							? reference with { Value = new[] { new Ast.Batch(SqlList.Own((Ast.Statement[])reference.Value!)) } }
							: reference;

						Same(batches, gateway.TryParseScript(text), locate, text);
						compared++;
					}

					compared++;
					accepted += same ? 1 : 0;
				}
			}
		}

		return (compared, accepted);
	}

	/// <summary>Every string the theories of these test classes are given first.</summary>
	static IEnumerable<string> TestStrings(params Type[] classes)
	{
		foreach (var type in classes)
			foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).OrderBy(static one => one.Name, StringComparer.Ordinal))
				foreach (var row in method.GetCustomAttributes<InlineDataAttribute>())
					if (row.Data is [string text, ..] && text.Length > 0)
						yield return text;
	}

	static string Here([System.Runtime.CompilerServices.CallerFilePath] string here = "")
	{
		return Path.GetDirectoryName(here)!;
	}
}

/// <inheritdoc cref="SqlParserApiPlainTests"/>
public sealed class SqlParserApiPlainTests0(ITestOutputHelper output) : SqlParserApiPlainTests(output, 0);

/// <inheritdoc cref="SqlParserApiPlainTests"/>
public sealed class SqlParserApiPlainTests1(ITestOutputHelper output) : SqlParserApiPlainTests(output, 1);

/// <inheritdoc cref="SqlParserApiPlainTests"/>
public sealed class SqlParserApiPlainTests2(ITestOutputHelper output) : SqlParserApiPlainTests(output, 2);

/// <inheritdoc cref="SqlParserApiPlainTests"/>
public sealed class SqlParserApiPlainTests3(ITestOutputHelper output) : SqlParserApiPlainTests(output, 3);

/// <inheritdoc cref="SqlParserApiPlainTests"/>
public sealed class SqlParserApiPlainTests4(ITestOutputHelper output) : SqlParserApiPlainTests(output, 4);

/// <inheritdoc cref="SqlParserApiPlainTests"/>
public sealed class SqlParserApiPlainTests5(ITestOutputHelper output) : SqlParserApiPlainTests(output, 5);

/// <inheritdoc cref="SqlParserApiPlainTests"/>
public sealed class SqlParserApiPlainTests6(ITestOutputHelper output) : SqlParserApiPlainTests(output, 6);

/// <inheritdoc cref="SqlParserApiPlainTests"/>
public sealed class SqlParserApiPlainTests7(ITestOutputHelper output) : SqlParserApiPlainTests(output, 7);
