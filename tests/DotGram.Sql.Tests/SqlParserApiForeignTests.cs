using System;

using DotGram.Sql.Ast;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// An <see cref="ISqlParser"/> written outside DotGram.Sql — here a decorator that hands every call to one of the
/// package's parsers — gets the window and positional forms, which read through its window, and not the whole forms,
/// which need a whole reading only the package's parsers have: those throw rather than read a window as the whole.
/// </summary>
public sealed class SqlParserApiForeignTests
{
	const string Text = "SELECT a FROM t WHERE b = 1 )";

	[Theory]
	[InlineData("TransactSql")]
	[InlineData("StandardSql")]
	[InlineData("Sql92")]
	[InlineData("PostgreSql")]
	public void A_foreign_parser_has_no_whole_forms(string dialect)
	{
		var parser = new PassThrough(Inner(dialect));
		var batch  = SqlScript.Read("SELECT a FROM t\nGO\n").Batches[0];

		Assert.Throws<NotSupportedException>(() => parser.ParseScript(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseScript(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseScript(Text, out _));
		Assert.Throws<NotSupportedException>(() => parser.ParseSql(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseSql(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseSql(Text, out _));
		Assert.Throws<NotSupportedException>(() => parser.ParseStatement(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseStatement(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseStatement(Text, out _));
		Assert.Throws<NotSupportedException>(() => parser.ParseSearchCondition(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseSearchCondition(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseSearchCondition(Text, out _));
		Assert.Throws<NotSupportedException>(() => parser.ParseExpression(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseExpression(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseExpression(Text, out _));
		Assert.Throws<NotSupportedException>(() => parser.ParseValue(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseValue(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseValue(Text, out _));
		Assert.Throws<NotSupportedException>(() => parser.ParseDataType(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseDataType(Text));
		Assert.Throws<NotSupportedException>(() => parser.TryParseDataType(Text, out _));
		Assert.Throws<NotSupportedException>(() => parser.ParseSql(batch));
		Assert.Throws<NotSupportedException>(() => parser.TryParseSql(batch));

		var thrown = Assert.Throws<NotSupportedException>(() => parser.TryParseSql(Text));

		Assert.StartsWith("The whole-text forms need a parser from DotGram.Sql", thrown.Message, StringComparison.Ordinal);
	}

	/// <summary>The window and positional forms pass through to the parser decorated and answer what it answers.</summary>
	[Theory]
	[InlineData("TransactSql")]
	[InlineData("StandardSql")]
	[InlineData("Sql92")]
	[InlineData("PostgreSql")]
	public void A_foreign_parser_reads_windows_and_positions_through_its_window(string dialect)
	{
		var inner  = Inner(dialect);
		var parser = new PassThrough(inner);
		var text   = "xx " + Text;

		Alike(inner.TryParseScript(text, 3), parser.TryParseScript(text, 3));
		Alike(inner.TryParseSql(text, 3), parser.TryParseSql(text, 3));
		Alike(inner.TryParseStatement(text, 3), parser.TryParseStatement(text, 3));
		Alike(inner.TryParseStatement(text, 3, 15), parser.TryParseStatement(text, 3, 15));
		Alike(inner.TryParseSearchCondition(text, 25), parser.TryParseSearchCondition(text, 25));
		Alike(inner.TryParseExpression(text, 25), parser.TryParseExpression(text, 25));
		Alike(inner.TryParseDataType("x int", 2), parser.TryParseDataType("x int", 2));

		if (dialect == "PostgreSql")
			Assert.Throws<NotSupportedException>(() => parser.TryParseValue(text, 29));
		else
			Alike(inner.TryParseValue(text, 29), parser.TryParseValue(text, 29));
	}

	static void Alike<T>(SqlMatch<T> expected, SqlMatch<T> actual)
	{
		Assert.Equal(expected.Outcome, actual.Outcome);
		Assert.Equal(expected.Position, actual.Position);
		Assert.Equal(expected.Length, actual.Length);
		Assert.Equal(expected.Error, actual.Error);
		Assert.Equal(expected.Value, actual.Value);
	}

	static ISqlParser Inner(string dialect)
	{
		return dialect switch
		{
			"TransactSql" => SqlParser.TransactSql(),
			"StandardSql" => SqlParser.StandardSql(),
			"Sql92"       => SqlParser.StandardSql(StandardSqlVersion.Sql92),
			_             => SqlParser.PostgreSql(),
		};
	}

	/// <summary>A decorator, as a user might write one to log or count calls: everything handed to the parser it wraps.</summary>
	sealed class PassThrough(ISqlParser inner) : ISqlParser
	{
		public SqlDialect Dialect => inner.Dialect;

		public Enum Version => inner.Version;

		public SqlParserOptions Options => inner.Options;

		public SqlMatch<Batch[]> TryParseScript(string text, int at, int length, ScriptOptions? script = null)
		{
			return inner.TryParseScript(text, at, length, script);
		}

		public SqlMatch<Statement[]> TryParseSql(string text, int at, int length)
		{
			return inner.TryParseSql(text, at, length);
		}

		public SqlMatch<Statement> TryParseStatement(string text, int at, int length)
		{
			return inner.TryParseStatement(text, at, length);
		}

		public SqlMatch<Expression> TryParseSearchCondition(string text, int at, int length)
		{
			return inner.TryParseSearchCondition(text, at, length);
		}

		public SqlMatch<Expression> TryParseExpression(string text, int at, int length)
		{
			return inner.TryParseExpression(text, at, length);
		}

		public SqlMatch<LiteralValue> TryParseValue(string text, int at, int length)
		{
			return inner.TryParseValue(text, at, length);
		}

		public SqlMatch<DataType> TryParseDataType(string text, int at, int length)
		{
			return inner.TryParseDataType(text, at, length);
		}
	}
}
