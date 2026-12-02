using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Sql.PostgreSql;
using DotGram.Sql.Standard;
using DotGram.Sql.TransactSql;

using Xunit;

using Ast = DotGram.Sql.Ast;

namespace DotGram.Sql.Tests;

/// <summary>
/// The internal entries every SQL grammar publishes beside the ones it had: a value, a data type, a search condition
/// and a text of statements where a dialect had none, and T-SQL's expression and search condition at each level of the
/// language. Each is held to what it reads and what it refuses, and the same literal or type read by two dialects is
/// one tree.
/// </summary>
public sealed class EntrySetTests
{
	static readonly string[] Levels = ["100", "110", "120", "130", "140", "150", "160", "170"];

	// ── T-SQL: Value ────────────────────────────────────────────────────────────

	[Theory]
	[InlineData("1",         "1",       Ast.NumericLiteralKind.DecimalInteger)]
	[InlineData("-1.5",      "-1.5",    Ast.NumericLiteralKind.Decimal)]
	[InlineData("- 1.5",     "-1.5",    Ast.NumericLiteralKind.Decimal)]
	[InlineData("+2",        "+2",      Ast.NumericLiteralKind.DecimalInteger)]
	[InlineData("1e5",       "1e5",     Ast.NumericLiteralKind.Approximate)]
	[InlineData("2e",        "2e",      Ast.NumericLiteralKind.Approximate)]
	[InlineData(".5",        ".5",      Ast.NumericLiteralKind.Decimal)]
	[InlineData("$10.12",    "$10.12",  Ast.NumericLiteralKind.Money)]
	[InlineData("-$10.12",   "-$10.12", Ast.NumericLiteralKind.Money)]
	[InlineData("$-10",      "$-10",    Ast.NumericLiteralKind.Money)]
	[InlineData(" /* a */ 1 -- b", "1", Ast.NumericLiteralKind.DecimalInteger)]
	public void A_TSql_number_is_one_literal_with_its_sign(string input, string text, Ast.NumericLiteralKind kind)
	{
		Assert.Equal(new Ast.LiteralValue.Numeric(text, kind), TSqlValue(input));
	}

	[Theory]
	[InlineData("'a'",      "'a'",      Ast.StringLiteralKind.Character)]
	[InlineData("'it''s'",  "'it''s'",  Ast.StringLiteralKind.Character)]
	[InlineData("N'a'",     "'a'",      Ast.StringLiteralKind.National)]
	[InlineData("n'a'",     "'a'",      Ast.StringLiteralKind.National)]
	public void A_TSql_string_is_a_literal(string input, string text, Ast.StringLiteralKind kind)
	{
		Assert.Equal(new Ast.LiteralValue.String(text, kind), TSqlValue(input));
	}

	[Fact]
	public void A_TSql_binary_string_and_null_are_literals()
	{
		Assert.Equal(new Ast.LiteralValue.Binary("0A") { ZeroX = true }, TSqlValue("0x0A"));
		Assert.Equal(new Ast.LiteralValue.Binary("") { ZeroX = true }, TSqlValue("0x"));
		Assert.Equal(new Ast.LiteralValue.Null(), TSqlValue("NULL"));
		Assert.Equal(new Ast.LiteralValue.Null(), TSqlValue("null"));
	}

	/// <summary>
	/// An expression is not a value, nor are the standard's literals SQL Server does not write: a bit string, a typed
	/// date, time or timestamp, an interval, a truth value.
	/// </summary>
	[Theory]
	[InlineData("")]
	[InlineData("1+1")]
	[InlineData("-x")]
	[InlineData("@v")]
	[InlineData("(0)")]
	[InlineData("CAST(1 AS int)")]
	[InlineData("- -1")]
	[InlineData("-'a'")]
	[InlineData("-0x0A")]
	[InlineData("'a' 'b'")]
	[InlineData("1 2")]
	[InlineData("B'01'")]
	[InlineData("X'0A'")]
	[InlineData("DATE '2020-01-01'")]
	[InlineData("TIME '10:00'")]
	[InlineData("TIMESTAMP '2020-01-01 10:00'")]
	[InlineData("INTERVAL '1' DAY")]
	[InlineData("TRUE")]
	[InlineData("NULLX")]
	public void A_TSql_value_refuses_what_is_not_one_literal(string input)
	{
		using var reading = Build.Over(input, false);

		Assert.False(TransactSqlParser.Located.TryParseSyntaxValue(input).IsSuccess);
	}

	// ── T-SQL: DataType ─────────────────────────────────────────────────────────

	[Theory]
	[InlineData("INT")]
	[InlineData("int")]
	[InlineData("VARCHAR(10)")]
	[InlineData("nvarchar(max)")]
	[InlineData("DECIMAL(18,2)")]
	[InlineData("national character varying(5)")]
	[InlineData("[int]")]
	[InlineData("sys.int")]
	[InlineData("dbo.MyType")]
	[InlineData("xml")]
	[InlineData("xml(CONTENT dbo.schemas)")]
	[InlineData("VECTOR(3, float32)")]
	[InlineData("geography")]
	[InlineData("double precision")]
	public void A_TSql_data_type_reads_as_a_cast_target_does(string input)
	{
		var cast = (Ast.Expression.Cast)TransactSqlParser.ParseExpression("CAST(1 AS " + input + ")");

		Assert.Equal(cast.Target, TSqlType(input));
	}

	/// <summary>
	/// A column's <c>DECIMAL(MAX)</c> is no type elsewhere, and a type the common tree has no place for yet is refused
	/// once it has been read, not thrown and not handed back as an extension.
	/// </summary>
	[Theory]
	[InlineData("",                    0)]
	[InlineData("1",                   0)]
	[InlineData("DECIMAL(MAX)",        8)]
	[InlineData("char(max)",           5)]
	[InlineData("INT INT",             4)]
	[InlineData("VECTOR(3, foo)",      14)]
	public void A_TSql_data_type_refuses_what_is_no_type(string input, int position)
	{
		using var reading = Build.Over(input, false);

		var read = TransactSqlParser.Located.TryParseSyntaxDataType(input);

		Assert.False(read.IsSuccess);
		Assert.Equal(position, read.Position);
	}

	[Fact]
	public void A_TSql_type_with_no_place_on_the_tree_says_so()
	{
		const string input = "VECTOR(3, foo)";

		using var reading = Build.Over(input, false);

		var read = TransactSqlParser.Located.TryParseSyntaxDataType(input);

		Assert.False(read.IsSuccess);
		Assert.Contains("Expected a data type the tree has a place for.", read.Error, StringComparison.Ordinal);
	}

	// ── T-SQL: levels ───────────────────────────────────────────────────────────

	[Fact]
	public void Every_TSql_level_publishes_an_expression_and_a_search_condition()
	{
		foreach (var level in Levels)
		{
			Assert.True(TSqlExpression("a + 1", level).IsSuccess, level);
			Assert.True(TSqlCondition("a = 1 AND b <> 2", level).IsSuccess, level);
		}
	}

	/// <summary>
	/// <c>WITHIN GROUP</c> arrived at 110 and <c>REGEXP_LIKE</c> at 170: refused below, read from there on, through either
	/// entry; the entry that names no level reads both.
	/// </summary>
	[Theory]
	[InlineData("STRING_AGG(a, ',') WITHIN GROUP (ORDER BY a)",                 "STRING_AGG(a, ',') WITHIN GROUP (ORDER BY a) = 'x'", "110")]
	[InlineData("CASE WHEN REGEXP_LIKE(a, 'b') THEN 1 END",                     "REGEXP_LIKE(a, 'b')",                                "170")]
	public void A_TSql_level_reads_what_arrived_by_then(string expression, string condition, string since)
	{
		foreach (var level in Levels)
		{
			var reads = string.CompareOrdinal(level, since) >= 0;

			Assert.True(reads == TSqlExpression(expression, level).IsSuccess, $"{level}: {expression}");
			Assert.True(reads == TSqlCondition(condition, level).IsSuccess, $"{level}: {condition}");
		}

		Assert.True(TSqlExpression(expression, null).IsSuccess);
		Assert.True(TSqlCondition(condition, null).IsSuccess);
	}

	[Theory]
	[InlineData("STRING_AGG(a, ',') WITHIN GROUP (ORDER BY a)")]
	[InlineData("dbo.f(@v) + [b] * 2")]
	public void A_TSql_level_builds_the_tree_the_entry_with_no_level_builds(string input)
	{
		var all = TSqlExpression(input, null).Value;

		Assert.Equal(all, TSqlExpression(input, "170").Value);
		Assert.Equal(TransactSqlParser.ParseExpression(input), TSqlExpression(input, "170").Value);
	}

	[Fact]
	public void Within_group_and_regexp_like_turn_at_their_levels()
	{
		Assert.False(TSqlExpression("STRING_AGG(a, ',') WITHIN GROUP (ORDER BY a)", "100").IsSuccess);
		Assert.True(TSqlExpression("STRING_AGG(a, ',') WITHIN GROUP (ORDER BY a)", "110").IsSuccess);
		Assert.False(TSqlCondition("REGEXP_LIKE(a, 'b')", "160").IsSuccess);
		Assert.True(TSqlCondition("REGEXP_LIKE(a, 'b')", "170").IsSuccess);
	}

	// ── SQL-92 ──────────────────────────────────────────────────────────────────

	[Theory]
	[InlineData("",                                       0)]
	[InlineData(";",                                      0)]
	[InlineData(";;",                                     0)]
	[InlineData("SELECT a FROM t",                        1)]
	[InlineData("SELECT a FROM t;",                       1)]
	[InlineData(";SELECT a FROM t;;",                     1)]
	[InlineData("SELECT a FROM t; SELECT b FROM u ORDER BY b", 2)]
	[InlineData("SELECT a FROM t;; ; SELECT b FROM u;",   2)]
	public void A_Sql92_text_is_direct_selects_and_empty_statements(string input, int count)
	{
		var read = Sql92Parser.TryParseSql(input);

		Assert.True(read.IsSuccess, read.IsSuccess ? null : read.Error);
		Assert.Equal(count, read.Value.Length);

		var pieces = input.Split(';').Select(static one => one.Trim()).Where(static one => one.Length > 0).ToArray();

		Assert.Equal(pieces.Select(static one => Sql92Parser.ParseSelect(one)), read.Value);
	}

	[Theory]
	[InlineData("SELECT a FROM t SELECT b FROM u")]
	[InlineData("UPDATE t SET a = 1")]
	[InlineData("SELECT a FROM t; x")]
	public void A_Sql92_text_refuses_what_is_no_direct_select(string input)
	{
		Assert.False(Sql92Parser.TryParseSql(input).IsSuccess);
	}

	[Theory]
	[InlineData("1")]
	[InlineData("-1.5")]
	[InlineData("+1E5")]
	[InlineData("'a'")]
	[InlineData("_latin1'a'")]
	[InlineData("N'a'")]
	[InlineData("B'0101'")]
	[InlineData("X'0A'")]
	[InlineData("DATE '2020-01-01'")]
	[InlineData("TIME '10:00:00'")]
	[InlineData("TIMESTAMP '2020-01-01 10:00:00'")]
	[InlineData("INTERVAL -'1' DAY")]
	[InlineData("NULL")]
	public void A_Sql92_value_is_one_literal(string input)
	{
		var read = Sql92Parser.TryParseValue(input);

		Assert.True(read.IsSuccess, read.IsSuccess ? null : read.Error);

		if (read.Value is not (Ast.LiteralValue.Null or Ast.LiteralValue.Numeric))
			Assert.Equal(read.Value, Sql92Parser.ParseValueExpression(input));
	}

	[Theory]
	[InlineData("")]
	[InlineData("1+1")]
	[InlineData("-x")]
	[InlineData("(1)")]
	[InlineData("- -1")]
	[InlineData("-'a'")]
	[InlineData("TRUE")]
	[InlineData("$1")]
	[InlineData("0x0A")]
	[InlineData("CAST(1 AS INT)")]
	public void A_Sql92_value_refuses_what_is_not_one_literal(string input)
	{
		Assert.False(Sql92Parser.TryParseValue(input).IsSuccess);
	}

	[Theory]
	[InlineData("INT")]
	[InlineData("VARCHAR(10)")]
	[InlineData("DECIMAL(18,2)")]
	[InlineData("BIT VARYING(8)")]
	[InlineData("NATIONAL CHARACTER VARYING(5)")]
	[InlineData("TIMESTAMP(3) WITH TIME ZONE")]
	[InlineData("INTERVAL DAY TO SECOND")]
	public void A_Sql92_data_type_reads_as_a_cast_target_does(string input)
	{
		var cast = (Ast.Expression.Cast)Sql92Parser.ParseValueExpression("CAST(1 AS " + input + ")");

		Assert.Equal(cast.Target, Sql92Parser.ParseDataType(input));
	}

	[Theory]
	[InlineData("")]
	[InlineData("int4")]
	[InlineData("VARCHAR(MAX)")]
	[InlineData("BOOLEAN")]
	public void A_Sql92_data_type_refuses_what_is_no_type(string input)
	{
		Assert.False(Sql92Parser.TryParseDataType(input).IsSuccess);
	}

	// ── PostgreSQL ──────────────────────────────────────────────────────────────

	[Theory]
	[InlineData("a = 1 AND b")]
	[InlineData("a + 1")]
	[InlineData("x IS NOT DISTINCT FROM y")]
	public void A_PostgreSql_search_condition_is_the_expression_reading(string input)
	{
		Assert.Equal(PostgreSqlParser.ParseExpression(input), PostgreSqlParser.ParseSearchCondition(input));
		Assert.Equal(PostgreSqlParser.Located.ParseExpression(input), PostgreSqlParser.Located.ParseSearchCondition(input));
	}

	[Theory]
	[InlineData("int")]
	[InlineData("int[]")]
	[InlineData("character varying(10)")]
	[InlineData("double precision")]
	[InlineData("numeric(18,2)")]
	[InlineData("timestamp(3) with time zone")]
	[InlineData("interval day to second")]
	[InlineData("public.my_type")]
	public void A_PostgreSql_data_type_reads_as_a_cast_target_does(string input)
	{
		var cast = (Ast.Expression.Cast)PostgreSqlParser.ParseExpression("CAST(1 AS " + input + ")");

		Assert.Equal(cast.Target, PostgreSqlParser.ParseDataType(input));
	}

	[Fact]
	public void A_PostgreSql_data_type_reads_setof()
	{
		Assert.Equal(new Ast.DataType.SetOf(PostgreSqlParser.ParseDataType("int")), PostgreSqlParser.ParseDataType("SETOF int"));
	}

	[Theory]
	[InlineData("")]
	[InlineData("1")]
	[InlineData("int int")]
	public void A_PostgreSql_data_type_refuses_what_is_no_type(string input)
	{
		Assert.False(PostgreSqlParser.TryParseDataType(input).IsSuccess);
	}

	// ── Across dialects ─────────────────────────────────────────────────────────

	/// <summary>The same literal or type, read by every dialect that publishes the entry, is one tree.</summary>
	[Theory]
	[InlineData("1")]
	[InlineData("-1.5")]
	[InlineData("'a'")]
	[InlineData("NULL")]
	public void A_literal_is_one_tree_in_every_dialect(string input)
	{
		var standard = SqlStandardParser.ParseValue(input);

		Assert.Equal(standard, TSqlValue(input));
		Assert.Equal(standard, Sql92Parser.ParseValue(input));
	}

	[Theory]
	[InlineData("INT")]
	[InlineData("VARCHAR(10)")]
	[InlineData("DECIMAL(18,2)")]
	public void A_type_is_one_tree_in_every_dialect(string input)
	{
		var standard = SqlStandardParser.ParseDataType(input);

		Assert.Equal(standard, TSqlType(input));
		Assert.Equal(standard, Sql92Parser.ParseDataType(input));
		Assert.Equal(standard, PostgreSqlParser.ParseDataType(input));
	}

	// ── Reading T-SQL's internal entries ────────────────────────────────────────

	static Ast.LiteralValue TSqlValue(string input)
	{
		using var reading = Build.Over(input, false);

		var read = TransactSqlParser.Located.TryParseSyntaxValue(input);

		Assert.True(read.IsSuccess, read.IsSuccess ? null : read.Error);

		return read.Value;
	}

	static Ast.DataType TSqlType(string input)
	{
		using var reading = Build.Over(input, false);

		var read = TransactSqlParser.Located.TryParseSyntaxDataType(input);

		Assert.True(read.IsSuccess, read.IsSuccess ? null : read.Error);

		return read.Value;
	}

	static TransactSqlParser.Match<Ast.Expression> TSqlExpression(string input, string? level)
	{
		using var reading = Build.Over(input, false);

		return level switch
		{
			null  => TransactSqlParser.Located.TryParseSyntaxExpression(input),
			"100" => TransactSqlParser.Located.TryParseSyntaxExpression100(input),
			"110" => TransactSqlParser.Located.TryParseSyntaxExpression110(input),
			"120" => TransactSqlParser.Located.TryParseSyntaxExpression120(input),
			"130" => TransactSqlParser.Located.TryParseSyntaxExpression130(input),
			"140" => TransactSqlParser.Located.TryParseSyntaxExpression140(input),
			"150" => TransactSqlParser.Located.TryParseSyntaxExpression150(input),
			"160" => TransactSqlParser.Located.TryParseSyntaxExpression160(input),
			"170" => TransactSqlParser.Located.TryParseSyntaxExpression170(input),
			_     => throw new ArgumentOutOfRangeException(nameof(level)),
		};
	}

	static TransactSqlParser.Match<Ast.Expression> TSqlCondition(string input, string? level)
	{
		using var reading = Build.Over(input, false);

		return level switch
		{
			null  => TransactSqlParser.Located.TryParseSyntaxSearchCondition(input),
			"100" => TransactSqlParser.Located.TryParseSyntaxSearchCondition100(input),
			"110" => TransactSqlParser.Located.TryParseSyntaxSearchCondition110(input),
			"120" => TransactSqlParser.Located.TryParseSyntaxSearchCondition120(input),
			"130" => TransactSqlParser.Located.TryParseSyntaxSearchCondition130(input),
			"140" => TransactSqlParser.Located.TryParseSyntaxSearchCondition140(input),
			"150" => TransactSqlParser.Located.TryParseSyntaxSearchCondition150(input),
			"160" => TransactSqlParser.Located.TryParseSyntaxSearchCondition160(input),
			"170" => TransactSqlParser.Located.TryParseSyntaxSearchCondition170(input),
			_     => throw new ArgumentOutOfRangeException(nameof(level)),
		};
	}
}
