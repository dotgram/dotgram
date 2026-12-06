using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Sql.Ast;
using DotGram.Sql.PostgreSql;
using DotGram.Sql.Standard;
using DotGram.Sql.TransactSql;

using Xunit;

namespace DotGram.Sql.Tests;

// Inside the namespace, where they are asked before DotGram.Sql's own: the tree T-SQL builds, and the AST's dialect.
using Expression = DotGram.Sql.Ast.Expression;
using SqlDialect = DotGram.Sql.Ast.SqlDialect;

/// <summary>
/// A constant written as quoted text holds its value in <c>Text</c> and how it was written in a
/// <see cref="LiteralSpelling"/> outside equality: the reader of each dialect's forms, the equalities and
/// inequalities that follow, what each writer prints, and where a typed constant was written.
/// </summary>
public sealed class LiteralSpellingTests
{
	/// <summary>The text a string literal was written as: its spelling, or its value in quotes where it keeps none.</summary>
	internal static string Written(LiteralValue.String literal)
	{
		return literal.Spelling?.Written ?? (literal.National ? "N" : "") + QuotedText.Quote(literal.Text);
	}

	// ── PostgreSQL's reader ────────────────────────────────────────────────────

	/// <summary>Every escape of an escape string, and the forms around it, as the server reads them.</summary>
	[Theory]
	[InlineData("E'\\b\\f\\n\\r\\t'",      "\b\f\n\r\t")]
	[InlineData("E'\\101\\60'",             "A0")]
	[InlineData("E'\\501'",                 "A")]
	[InlineData("E'\\x41\\x4'",             "A\u0004")]
	[InlineData("E'\\xc3\\xa9'",            "é")]
	[InlineData("E'\\u00e9\\U0001F600'",    "é😀")]
	[InlineData("E'\\uD83D\\uDE00'",        "😀")]
	[InlineData("E'\\q\\\\\\''",            "q\\'")]
	[InlineData("E'it''s'",                 "it's")]
	[InlineData("E'\\x'",                   "x")]
	[InlineData("E'\\😀'",                   "😀")]
	[InlineData("E'a'\n'\\n'",              "a\n")]
	[InlineData("E'\\xc3'\n'\\xa9'",        "é")]
	[InlineData("E'a' -- c\n'b'",           "ab")]
	[InlineData("U&'\\0061\\+000062'",      "ab")]
	[InlineData("U&'\\D83D\\DE00'",         "😀")]
	[InlineData("U&'\\\\'",                 "\\")]
	[InlineData("U&'\\00'\n'61'",           "a")]
	[InlineData("$$a'b$$",                  "a'b")]
	[InlineData("$t$a$$b$t$",               "a$$b")]
	[InlineData("'a'\n\n  'b'",             "ab")]
	public void PostgreSQL_reads_a_strings_value(string written, string value)
	{
		Assert.Equal(value, QuotedText.String(SqlDialect.PostgreSql, written, null, out _, out _));
		Assert.Equal(value, Assert.IsType<LiteralValue.String>(PostgreSqlParser.ParseExpression(written)).Text);
	}

	/// <summary>
	/// Every character from 1 to 127 after a backslash, but the digits of an octal escape and the u of a Unicode one, as
	/// PostgreSQL 18 reads it: <c>\b \f \n \r \t \v</c> name their control characters, and every other stands for itself.
	/// </summary>
	[Fact]
	public void Every_single_escape_reads_as_the_server_reads_it()
	{
		for (var c = (char)1; c < 128; c++)
		{
			if (c is >= '0' and <= '7' or 'u' or 'U')
				continue;

			var expected = c switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', 'v' => '\v', _ => c };

			Assert.Equal(expected.ToString(), QuotedText.String(SqlDialect.PostgreSql, "E'\\" + c + "'", null, out _, out _));
		}
	}

	/// <summary>A Unicode string's own escape character applies to every part, and doubled stands for itself.</summary>
	[Theory]
	[InlineData("U&'!0061'", '!', "a")]
	[InlineData("U&'!0061'\n'!0062'", '!', "ab")]
	[InlineData("U&'!!\\'", '!', "!\\")]
	[InlineData("U&'#+000061'", '#', "a")]
	public void A_unicode_escape_names_its_character_in_every_part(string written, char escape, string value)
	{
		Assert.Equal(value, QuotedText.String(SqlDialect.PostgreSql, written, escape, out _, out _));

		var literal = Assert.IsType<LiteralValue.String>(PostgreSqlParser.ParseExpression($"{written} UESCAPE '{escape}'"));

		Assert.Equal(value, literal.Text);
		Assert.Equal(new LiteralSpelling(written, escape), literal.Spelling);
	}

	/// <summary>What the server refuses — bytes that are no UTF-8, a zero character, a lone surrogate, an escape that is none — is no string.</summary>
	[Theory]
	[InlineData("E'\\xff'")]
	[InlineData("E'\\777'")]
	[InlineData("E'\\xc3'")]
	[InlineData("E'\\xc3' 'x'")]
	[InlineData("E'\\0'")]
	[InlineData("E'\\x00'")]
	[InlineData("E'\\u0000'")]
	[InlineData("E'\\uD83D'")]
	[InlineData("E'\\uDE00'")]
	[InlineData("E'\\uD83D'\n'\\uDE00'")]
	[InlineData("E'\\U00110000'")]
	[InlineData("U&'\\0000'")]
	[InlineData("U&'\\D83D'")]
	[InlineData("U&'\\zzzz'")]
	[InlineData("E'\\u12'")]
	[InlineData("e'\\uzz'")]
	[InlineData("E'\\uD83D\\uzzzz'")]
	public void What_the_server_refuses_is_no_string(string written)
	{
		Assert.Null(QuotedText.String(SqlDialect.PostgreSql, written, null, out _, out _));
		Assert.False(PostgreSqlParser.TryParseExpression("SELECT " + written).IsSuccess);
	}

	/// <summary>The reader checks the whole text, as a writer hands it whatever a tree holds.</summary>
	[Theory]
	[InlineData("'a")]
	[InlineData("'a' 'b'")]
	[InlineData("'a'; DROP TABLE t; --'")]
	[InlineData("'a' /* */\n'b'")]
	[InlineData("$a$ b $b$")]
	[InlineData("$1$ b $1$")]
	[InlineData("$a$$a$a$")]
	[InlineData("$a$x$a$a$")]
	[InlineData("B'01'")]
	[InlineData("")]
	public void A_text_that_is_not_one_string_is_none(string written)
	{
		Assert.Null(QuotedText.String(SqlDialect.PostgreSql, written, null, out _, out _));
	}

	// ── Equality ───────────────────────────────────────────────────────────────

	/// <summary>
	/// One value in every form PostgreSQL reads is one tree, with one hash, under the semantic comparer; each form is a tree
	/// of its own under equality.
	/// </summary>
	[Fact]
	public void The_forms_of_one_string_are_equal_under_the_semantic_comparer()
	{
		string[] forms = ["'a'", "E'a'", "e'a'", "$$a$$", "$t$a$t$", "U&'\\0061'", "U&'!0061' UESCAPE '!'", "''\n'a'", "E'\\x61'"];

		var trees = forms.Select(static one => PostgreSqlParser.ParseExpression(one)).ToList();

		foreach (var tree in trees)
		{
			Assert.Equal(trees[0], tree, SqlComparer.Semantic);
			Assert.Equal(SqlComparer.Semantic.GetHashCode(trees[0]), SqlComparer.Semantic.GetHashCode(tree));
		}

		Assert.Equal(forms.Length, trees.Distinct().Count());
		Assert.NotEqual(PostgreSqlParser.ParseExpression("E'\\n'"), PostgreSqlParser.ParseExpression("'\\n'"), SqlComparer.Semantic);
		Assert.NotEqual(TransactSqlParser.ParseExpression("'a'"), PostgreSqlParser.ParseExpression("E'a'"));
		Assert.Equal(TransactSqlParser.ParseExpression("'a'"), PostgreSqlParser.ParseExpression("E'a'"), SqlComparer.Semantic);
		Assert.NotEqual(TransactSqlParser.ParseExpression("'a'"), TransactSqlParser.ParseExpression("N'a'"));
		Assert.NotEqual(TransactSqlParser.ParseExpression("'a'"), TransactSqlParser.ParseExpression("N'a'"), SqlComparer.Semantic);
		Assert.Equal(SqlStandardParser.ParseExpression("'ab'"), SqlStandardParser.ParseExpression("'a' -- c\n'b'"), SqlComparer.Semantic);
	}

	/// <summary>A binary string is its digits in either form; a date its string in any form; a typed constant is neither a string nor a cast.</summary>
	[Fact]
	public void Constants_compare_by_their_value()
	{
		// Each is its dialect's own form, which a literal holds no spelling for: one tree under either comparison.
		Assert.Equal(TransactSqlParser.ParseExpression("0x0A"), SqlStandardParser.ParseExpression("X'0A'"));
		Assert.NotEqual(TransactSqlParser.ParseExpression("0x0A"), TransactSqlParser.ParseExpression("0x0a"));
		Assert.Equal(TransactSqlParser.ParseExpression("0x0A"), TransactSqlParser.ParseExpression("0x0a"), SqlComparer.Semantic);
		Assert.NotEqual(TransactSqlParser.ParseExpression("0x0a"), SqlStandardParser.ParseExpression("x'0 A'"));
		Assert.Equal(TransactSqlParser.ParseExpression("0x0a"), SqlStandardParser.ParseExpression("x'0 A'"), SqlComparer.Semantic);
		Assert.Equal(SqlStandardParser.ParseExpression("DATE '2020-01-01'"), PostgreSqlParser.ParseExpression("DATE E'2020-01-01'"), SqlComparer.Semantic);
		Assert.Equal(SqlStandardParser.ParseExpression("INTERVAL '1' DAY"), PostgreSqlParser.ParseExpression("INTERVAL $$1$$ DAY"), SqlComparer.Semantic);

		var typed = PostgreSqlParser.ParseExpression("int '1'");

		Assert.IsType<LiteralValue.Typed>(typed);
		Assert.NotEqual(PostgreSqlParser.ParseExpression("'1'"), typed);
		Assert.NotEqual(PostgreSqlParser.ParseExpression("'1'::int"), typed);
		Assert.NotEqual(PostgreSqlParser.ParseExpression("int E'1'"), typed);
		Assert.Equal(PostgreSqlParser.ParseExpression("int E'1'"), typed, SqlComparer.Semantic);
		Assert.Equal(SqlComparer.Semantic.GetHashCode(typed), SqlComparer.Semantic.GetHashCode(PostgreSqlParser.ParseExpression("int E'1'")));
		Assert.NotEqual(PostgreSqlParser.ParseExpression("B'1111'"), PostgreSqlParser.ParseExpression("X'F'"), SqlComparer.Semantic);
		Assert.Equal(PostgreSqlParser.ParseExpression("X'1f'"), PostgreSqlParser.ParseExpression("X'1F'"), SqlComparer.Semantic);
	}

	/// <summary><c>N'a'</c> is a national string in every dialect, unequal to <c>'a'</c>, and each writer prints it so.</summary>
	[Fact]
	public void A_national_string_is_national_in_every_dialect()
	{
		var national = new LiteralValue.String("a", National: true);

		Assert.Equal(national, TransactSqlParser.ParseExpression("N'a'"));
		Assert.Equal(national, SqlStandardParser.ParseExpression("N'a'"));
		Assert.Equal(national, Sql92Parser.ParseValueExpression("N'a'"));
		Assert.Equal(national, PostgreSqlParser.ParseExpression("N'a'"));

		Assert.NotEqual(TransactSqlParser.ParseExpression("'a'"), TransactSqlParser.ParseExpression("N'a'"));
		Assert.NotEqual(SqlStandardParser.ParseExpression("'a'"), SqlStandardParser.ParseExpression("N'a'"));
		Assert.NotEqual(Sql92Parser.ParseValueExpression("'a'"), Sql92Parser.ParseValueExpression("N'a'"));
		Assert.NotEqual(PostgreSqlParser.ParseExpression("'a'"), PostgreSqlParser.ParseExpression("N'a'"));
		Assert.NotEqual(PostgreSqlParser.ParseExpression("nchar 'x'"), PostgreSqlParser.ParseExpression("N'x'"));

		Assert.Equal("N'a'", SqlWriter.Write(national));
		Assert.Equal("N'a'", TransactSqlWriter.Write(national));
		Assert.Equal("N'a'", PostgreSqlWriter.Write(national));
	}

	// ── Writers ────────────────────────────────────────────────────────────────

	/// <summary>Each dialect prints a spelling it reads back as the value, and the value in its own form otherwise.</summary>
	[Theory]
	[InlineData("E'a\\n'",          "E'a\\n'",          "'a\n'",          "'a\n'")]
	[InlineData("$$it's$$",         "$$it's$$",         "'it''s'",        "'it''s'")]
	[InlineData("U&'\\0061'",       "U&'\\0061'",       "'a'",            "U&'\\0061'")]
	[InlineData("n'a'",             "n'a'",             "N'a'",           "n'a'")]
	[InlineData("'a'\n'b'",         "'a'\n'b'",         "'ab'",           "'a'\n'b'")]
	public void A_writer_prints_a_spelling_it_reads_back(string input, string postgreSql, string transactSql, string standard)
	{
		var literal = PostgreSqlParser.ParseExpression(input);

		Assert.Equal(postgreSql, PostgreSqlWriter.Write(literal));
		Assert.Equal(transactSql, TransactSqlWriter.Write(literal));
		Assert.Equal(standard, SqlWriter.Write(literal));
	}

	/// <summary>Every literal of SQL:2023 and of SQL-92 prints back as it was written.</summary>
	[Theory]
	[InlineData("'a'", "both")]
	[InlineData("'it''s'", "both")]
	[InlineData("N'a'", "both")]
	[InlineData("n'a'", "both")]
	[InlineData("_latin1'abc'", "both")]
	[InlineData("X'0A'", "both")]
	[InlineData("x'0a'", "both")]
	[InlineData("B'0101'", "92")]
	[InlineData("b'01'", "92")]
	[InlineData("DATE '2020-01-01'", "both")]
	[InlineData("TIME '10:00:00'", "both")]
	[InlineData("INTERVAL -'1' DAY", "both")]
	[InlineData("'a' 'b'", "2023")]
	[InlineData("'a' -- c\n'b'", "2023")]
	[InlineData("'a' /* c */ 'b'", "2023")]
	[InlineData("U&'a\\0041'", "2023")]
	[InlineData("u&'a'", "2023")]
	[InlineData("U&'a\\0041'UESCAPE'\\'", "2023")]
	[InlineData("_latin1U&'a'", "2023")]
	[InlineData("x'0a 1B' '2c'", "2023")]
	public void A_standard_literal_prints_as_it_was_written(string text, string readers)
	{
		if (readers != "92")
			Assert.Equal(text, SqlWriter.Write(SqlStandardParser.ParseValue(text)));

		if (readers != "2023")
			Assert.Equal(text, SqlWriter.Write(Sql92Parser.ParseValue(text)));
	}

	/// <summary>
	/// A string another dialect wrote — <c>U&amp;'v'</c>, <c>E'v'</c>, <c>$$v$$</c> — or whose value no quote of its own delimits
	/// (<c>@v'</c>), at every place T-SQL's writer once refused it for its form: written in T-SQL's own form, it reads back
	/// as the same tree.
	/// </summary>
	[Theory]
	[InlineData("CREATE REMOTE SERVICE BINDING b TO SERVICE 'v' WITH USER = u")]
	[InlineData("CREATE EXTERNAL DATA SOURCE d WITH (LOCATION = 'v')")]
	[InlineData("CREATE EXTERNAL LIBRARY l FROM (CONTENT = 'v') WITH (LANGUAGE = 'v')")]
	[InlineData("ALTER EXTERNAL LIBRARY l SET (CONTENT = 'v') WITH (LANGUAGE = 'v')")]
	[InlineData("CREATE EXTERNAL LANGUAGE l FROM (CONTENT = 'v', FILE_NAME = 'v')")]
	[InlineData("CREATE ASYMMETRIC KEY k FROM FILE = 'v'")]
	[InlineData("CREATE CREDENTIAL c WITH IDENTITY = 'v'")]
	[InlineData("CREATE CRYPTOGRAPHIC PROVIDER p FROM FILE = 'v'")]
	[InlineData("ADD SIGNATURE TO p BY PASSWORD = 'v'")]
	[InlineData("CREATE AVAILABILITY GROUP ag1 FOR REPLICA ON 'v' WITH (ENDPOINT_URL = 'TCP://a:5022', AVAILABILITY_MODE = SYNCHRONOUS_COMMIT, FAILOVER_MODE = AUTOMATIC) LISTENER 'v' (WITH IP (('v', '255.255.255.0')), PORT = 60173)")]
	[InlineData("ALTER AVAILABILITY GROUP g RESTART LISTENER 'v'")]
	[InlineData("ALTER AVAILABILITY GROUP g REMOVE LISTENER 'v'")]
	[InlineData("CREATE JSON INDEX ix ON t (j) FOR ('v')")]
	[InlineData("SELECT a FROM t WHERE a = 'v'")]
	public void A_string_in_another_dialects_form_is_written_in_TSql_and_reads_back(string text)
	{
		var read     = TransactSqlParser.ParseStatement(text);
		var spelling = typeof(LiteralValue.String).GetProperty(nameof(LiteralValue.String.Spelling))!;
		var value    = typeof(LiteralValue.String).GetProperty(nameof(LiteralValue.String.Text))!;

		foreach (var form in new[] { "U&'v'", "E'v'", "$$v$$" })
		{
			var foreign = Spellings.With(read, spelling, new LiteralSpelling(form), out var found);
			var written = TransactSqlWriter.Write(foreign);

			Assert.True(found);
			Assert.DoesNotContain(form, written, StringComparison.Ordinal);
			Assert.Equal(read, TransactSqlParser.ParseStatement(written));
		}

		var unquoted = Spellings.With(read, value, "@v'", out _);

		Assert.Equal(unquoted, TransactSqlParser.ParseStatement(TransactSqlWriter.Write(unquoted)));
	}

	/// <summary>A binary string the standard wrote and a bit string's digits alone read back from each writer's own form.</summary>
	[Fact]
	public void Binary_and_bit_strings_read_back_from_each_writers_form()
	{
		var binary = new LiteralValue.Binary("01") { Spelling = new LiteralSpelling("X'01'") };

		Assert.Equal("0x01", TransactSqlWriter.Write(binary));
		Assert.Equal(binary, TransactSqlParser.ParseExpression(TransactSqlWriter.Write(binary)), SqlComparer.Semantic);
		Assert.Equal(binary, SqlStandardParser.ParseValue(SqlWriter.Write(binary)), SqlComparer.Semantic);

		var bits = new LiteralValue.BitString("0101");

		Assert.Equal(bits, Sql92Parser.ParseValue(SqlWriter.Write(bits)));
		Assert.Equal(bits, PostgreSqlParser.ParseExpression(PostgreSqlWriter.Write(bits)));
	}

	/// <summary>A dollar quote whose closing tag overlaps an earlier one is not printed: PostgreSQL would end the string there.</summary>
	[Fact]
	public void A_dollar_spelling_closed_early_is_not_printed()
	{
		var literal = new LiteralValue.String("$a") { Spelling = new LiteralSpelling("$a$$a$a$") };
		var written = PostgreSqlWriter.Write(literal);

		Assert.Equal("'$a'", written);
		Assert.Equal(literal, PostgreSqlParser.ParseExpression(written), SqlComparer.Semantic);
	}

	/// <summary>
	/// SQL Server reads a national string only after a capital N — `SELECT n'abc'` is the column n and the alias 'abc' — while
	/// it reads `0X0A` as `0x0A`: T-SQL's writer prints a small n as N and keeps either case of 0x.
	/// </summary>
	[Fact]
	public void TSqls_writer_prints_only_a_prefix_SQL_Server_reads()
	{
		var national = TransactSqlParser.ParseExpression("n'abc'");

		Assert.Equal("N'abc'", TransactSqlWriter.Write(national));
		Assert.Equal("n'abc'", PostgreSqlWriter.Write(national));
		Assert.Equal("0X0A", TransactSqlWriter.Write(TransactSqlParser.ParseExpression("0X0A")));
	}

	/// <summary>
	/// SQL Server drops a backslash before a line break inside a string (SQL Server 2025: <c>'a\⏎b'</c> and <c>'a\␍⏎b'</c>
	/// are <c>ab</c>, <c>'a\␍b'</c> is <c>a␍b</c>); T-SQL's reader does, and its writer keeps such a backslash in the value
	/// by a continuation after it, which the server reads back as the backslash.
	/// </summary>
	[Theory]
	[InlineData("'a\\\nb'", "ab")]
	[InlineData("'a\\\r\nb'", "ab")]
	[InlineData("'a\\\rb'", "a\rb")]
	[InlineData("N'x\\\n'", "x")]
	[InlineData("'a\\\\\n\nb'", "a\\\nb")]
	public void A_TSql_string_drops_a_backslash_before_a_line_break(string input, string value)
	{
		var read = Assert.IsType<LiteralValue.String>(TransactSqlParser.ParseExpression(input));

		Assert.Equal(value, read.Text);
		Assert.Equal(input, TransactSqlWriter.Write(read));
		Assert.Equal(read, TransactSqlParser.ParseExpression(TransactSqlWriter.Write(read with { Spelling = null })), SqlComparer.Semantic);
	}

	/// <summary>
	/// A single-quoted text T-SQL reads as a name is read as a string literal is: SQL Server 2025 names the column of
	/// <c>SELECT 1 AS 'a\⏎b'</c> <c>ab</c>. The writers keep a backslash before a line break in the name by a continuation.
	/// </summary>
	[Theory]
	[InlineData("SELECT 1 AS 'a\\\nb'", "ab")]
	[InlineData("SELECT 1 AS N'a\\\r\nb'", "ab")]
	[InlineData("SELECT 1 AS 'it''s'", "it's")]
	[InlineData("SELECT 1 AS 'a\\\\\n\nb'", "a\\\nb")]
	public void A_string_style_alias_reads_as_a_string_does(string text, string name)
	{
		var read  = TransactSqlParser.ParseStatement(text);
		var alias = Assert.IsType<SelectColumn.ExpressionItem>(((Query.Select)((Statement.Select)read).Query).Columns[0]).Alias!;

		Assert.Equal(name, alias.Text);
		Assert.Equal(read, TransactSqlParser.ParseStatement(TransactSqlWriter.Write(read)));
	}

	/// <summary>A filegroup and a group's name written as strings are read and written the same way.</summary>
	[Theory]
	[InlineData("CREATE QUEUE q ON 'f\\\ng'")]
	[InlineData("CREATE TABLE t (a INT) ON 'f\\\ng'")]
	[InlineData("CREATE WORKLOAD GROUP 'f\\\ng'")]
	public void A_string_style_place_reads_as_a_string_does(string text)
	{
		var read    = TransactSqlParser.ParseStatement(text);
		var written = TransactSqlWriter.Write(read);

		Assert.Contains("'fg'", written, StringComparison.Ordinal);
		Assert.Equal(read, TransactSqlParser.ParseStatement(written));
	}

	/// <summary>PostgreSQL's <c>E'a\\⏎b'</c> holds a backslash before a line break: T-SQL's writer keeps it, and SQL Server reads it back.</summary>
	[Fact]
	public void A_backslash_before_a_line_break_crosses_into_TSql()
	{
		var read    = PostgreSqlParser.ParseExpression("E'a\\\\\nb'");
		var written = TransactSqlWriter.Write(read);

		Assert.Equal("a\\\nb", ((LiteralValue.String)read).Text);
		Assert.Equal("'a\\\\\n\nb'", written);
		Assert.Equal(read, TransactSqlParser.ParseExpression(written), SqlComparer.Semantic);
	}

	/// <summary>
	/// SQL Server reads an odd count of binary digits with a zero in front (`0x123` is `0x0123`), continues a binary string
	/// after a backslash and a line feed or a carriage return and a line feed, and ends it at a backslash before a carriage
	/// return alone, dropping the backslash: `(0xA\␍)` is `0x0A`, `0xA\␍+0xB` is `0x0A0B`, and `0xA\␍B AS v` is refused.
	/// </summary>
	[Fact]
	public void A_TSql_binary_string_reads_as_SQL_Server_reads_it()
	{
		var odd = Assert.IsType<LiteralValue.Binary>(TransactSqlParser.ParseExpression("0x123"));

		Assert.Equal("0123", odd.Text);
		Assert.Equal(TransactSqlParser.ParseExpression("0x01"), TransactSqlParser.ParseExpression("0x1"), SqlComparer.Semantic);
		Assert.Equal("0x123", TransactSqlWriter.Write(odd));
		Assert.Equal("X'0123'", SqlWriter.Write(odd));
		Assert.Equal("0A0B", Assert.IsType<LiteralValue.Binary>(TransactSqlParser.ParseExpression("0x0A\\\r\n0B")).Text);
		Assert.False(TransactSqlParser.TryParseExpression("0x0A\\\r0B").IsSuccess);
		Assert.Equal(TransactSqlParser.ParseExpression("0x0A"), Assert.IsType<Expression.Parenthesized>(TransactSqlParser.ParseExpression("(0xA\\\r)")).Value, SqlComparer.Semantic);
		Assert.Equal(TransactSqlParser.ParseExpression("0x0A + 0x0B"), TransactSqlParser.ParseExpression("0xA\\\r+0xB"), SqlComparer.Semantic);
		Assert.Equal("0x0A + 0xB", TransactSqlWriter.Write(TransactSqlParser.ParseExpression("0xA\\\r+0xB")));
		Assert.False(TransactSqlParser.TryParseStatement("SELECT 0xA\\\rB AS v").IsSuccess);
		Assert.ThrowsAny<ArgumentException>(() => TransactSqlWriter.Write(new LiteralValue.Binary("123")));
	}

	/// <summary>A spelling left behind by a change to the text is not printed: the value is, in the dialect's form.</summary>
	[Fact]
	public void A_stale_spelling_prints_the_value()
	{
		var read  = Assert.IsType<LiteralValue.String>(PostgreSqlParser.ParseExpression("E'a'"));
		var stale = read with { Text = "b" };

		Assert.Equal("'b'", PostgreSqlWriter.Write(stale));
		Assert.Equal("N'b'", PostgreSqlWriter.Write(stale with { National = true }));
		Assert.Equal("X'0B'", SqlWriter.Write(new LiteralValue.Binary("0B") { Spelling = new LiteralSpelling("x'0a'") }));
		Assert.Equal("0x0B", TransactSqlWriter.Write(new LiteralValue.Binary("0B") { Spelling = new LiteralSpelling("0x0a") }));
		Assert.Equal("DATE '2021-01-01'", PostgreSqlWriter.Write(new LiteralValue.DateTime(DateTimeLiteralKind.Date, "2021-01-01") { Spelling = new LiteralSpelling("E'2020-01-01'") }));
	}

	/// <summary>A meaning a dialect cannot say, or would read as another node, is refused by its writer.</summary>
	[Theory]
	[InlineData("introduced string in T-SQL")]
	[InlineData("date in T-SQL")]
	[InlineData("interval in T-SQL")]
	[InlineData("bit string in T-SQL")]
	[InlineData("typed constant in T-SQL")]
	[InlineData("binary digits that are not hexits in T-SQL")]
	[InlineData("typed constant in the standard")]
	[InlineData("hexadecimal bit string in the standard")]
	[InlineData("introduced string in PostgreSQL")]
	[InlineData("binary string in PostgreSQL")]
	[InlineData("national introduced string in the standard")]
	[InlineData("zero character in PostgreSQL")]
	[InlineData("typed constant of a set in PostgreSQL")]
	[InlineData("typed constant of an array in PostgreSQL")]
	[InlineData("typed constant of an interval with a qualifier in PostgreSQL")]
	[InlineData("typed constant of a bare date in PostgreSQL")]
	[InlineData("typed constant of a type named date in PostgreSQL")]
	[InlineData("typed constant of a type named TIME in PostgreSQL")]
	[InlineData("typed constant of a type named timestamp in PostgreSQL")]
	[InlineData("typed constant of a type named interval in PostgreSQL")]
	[InlineData("typed constant of a user's type named date in PostgreSQL")]
	[InlineData("lone surrogate in PostgreSQL")]
	[InlineData("lone surrogate in a typed constant in PostgreSQL")]
	public void A_meaning_a_dialect_cannot_say_is_refused(string which)
	{
		var set  = new CharacterSetName(new QualifiedName(new Identifier("latin1")));
		var @int = new DataType.Numeric(NumericTypeKind.Integer) { KindSpelling = NumericTypeSpelling.Int };

		Func<ISqlNode, string> writer = which.EndsWith("T-SQL", StringComparison.Ordinal) ? TransactSqlWriter.Write
			: which.EndsWith("standard", StringComparison.Ordinal) ? SqlWriter.Write
			: PostgreSqlWriter.Write;

		ISqlNode node = which switch
		{
			"introduced string in T-SQL"                      => new LiteralValue.String("a", CharacterSet: set),
			"date in T-SQL"                                   => new LiteralValue.DateTime(DateTimeLiteralKind.Date, "2020-01-01"),
			"interval in T-SQL"                               => new LiteralValue.Interval("1", new IntervalQualifier(DateTimeField.Day)),
			"bit string in T-SQL"                             => new LiteralValue.BitString("01"),
			"typed constant in T-SQL"                         => new LiteralValue.Typed(@int, "1"),
			"binary digits that are not hexits in T-SQL"      => new LiteralValue.Binary("0X"),
			"typed constant in the standard"                  => new LiteralValue.Typed(@int, "1"),
			"hexadecimal bit string in the standard"          => new LiteralValue.BitString("F") { Hexadecimal = true },
			"introduced string in PostgreSQL"                 => new LiteralValue.String("a", CharacterSet: set),
			"binary string in PostgreSQL"                     => new LiteralValue.Binary("0A"),
			"national introduced string in the standard"      => new LiteralValue.String("a", true, set),
			"zero character in PostgreSQL"                    => new LiteralValue.String("a\0"),
			"typed constant of a set in PostgreSQL"           => new LiteralValue.Typed(new DataType.SetOf(@int), "1"),
			"typed constant of an array in PostgreSQL"        => new LiteralValue.Typed(new DataType.Array(@int) { Brackets = true }, "{1}"),
			"typed constant of an interval with a qualifier in PostgreSQL" => new LiteralValue.Typed(new DataType.Interval(new IntervalQualifier(DateTimeField.Day)), "1"),
			"typed constant of a bare date in PostgreSQL"     => new LiteralValue.Typed(new DataType.DateTime(DateTimeTypeKind.Date), "2020-01-01"),
			"typed constant of a type named date in PostgreSQL" => new LiteralValue.Typed(new DataType.Named(new QualifiedName(new Identifier("date")), []), "x"),
			"typed constant of a type named TIME in PostgreSQL" => new LiteralValue.Typed(new DataType.Named(new QualifiedName(new Identifier("TIME")), []), "x"),
			"typed constant of a type named timestamp in PostgreSQL" => new LiteralValue.Typed(new DataType.Named(new QualifiedName(new Identifier("timestamp")), []), "x"),
			"typed constant of a type named interval in PostgreSQL" => new LiteralValue.Typed(new DataType.Named(new QualifiedName(new Identifier("interval")), []), "x"),
			"typed constant of a user's type named date in PostgreSQL" => new LiteralValue.Typed(new DataType.UserDefined(new QualifiedName(new Identifier("date"))), "x"),
			"lone surrogate in PostgreSQL"                    => new LiteralValue.String("a\uD83D"),
			"lone surrogate in a typed constant in PostgreSQL" => new LiteralValue.Typed(@int, "\uDE00a"),
			_                                                 => throw new ArgumentOutOfRangeException(nameof(which)),
		};

		Assert.ThrowsAny<ArgumentException>(() => writer(node));
	}

	/// <summary>A typed constant reads back from what PostgreSQL's writer prints, its spelling with it.</summary>
	[Theory]
	[InlineData("int '1'")]
	[InlineData("int E'1'")]
	[InlineData("numeric(10, 2) $$1.5$$")]
	[InlineData("timestamptz 'now'")]
	[InlineData("INTERVAL(3) '1'")]
	[InlineData("TIME(2) U&'12:00'")]
	[InlineData("myschema.t 'x'")]
	[InlineData("nchar 'x'")]
	public void A_typed_constant_comes_back_spelled_alike(string input)
	{
		var read = PostgreSqlParser.ParseExpression(input);

		Assert.IsType<LiteralValue.Typed>(read);
		Assert.Equal(read, PostgreSqlParser.ParseExpression(PostgreSqlWriter.Write(read)));
	}

	// ── PostgreSQL's Value ─────────────────────────────────────────────────────

	/// <summary>
	/// PostgreSQL's <c>Value</c> reads every constant: a number under its sign, a string in any form, a bit string, a truth
	/// value, NULL, a date or an interval, and a typed constant; PostgreSQL's writer prints each back as the same tree, spelled
	/// alike.
	/// </summary>
	[Theory]
	[InlineData("1")]
	[InlineData("-1.5")]
	[InlineData("+0x1F")]
	[InlineData("- 1e10")]
	[InlineData("'a'")]
	[InlineData("E'a\\n'")]
	[InlineData("$$a$$")]
	[InlineData("U&'\\0061'")]
	[InlineData("N'a'")]
	[InlineData("B'01'")]
	[InlineData("X'1F'")]
	[InlineData("TRUE")]
	[InlineData("NULL")]
	[InlineData("DATE '2020-01-01'")]
	[InlineData("date $$2020-01-01$$")]
	[InlineData("INTERVAL '1' DAY")]
	[InlineData("INTERVAL(3) '1'")]
	[InlineData("int '1'")]
	[InlineData("numeric(10, 2) '1.5'")]
	[InlineData("myschema.t 'x'")]
	[InlineData("timestamptz E'now'")]
	public void PostgreSQLs_Value_reads_every_constant(string text)
	{
		var value = PostgreSqlParser.ParseValue(text);

		Assert.Equal(value, PostgreSqlParser.ParseValue(PostgreSqlWriter.Write(value)));

		if (text[0] is not ('-' or '+'))
			Assert.Equal(PostgreSqlParser.ParseExpression(text), value);
	}

	/// <summary>A signed number is one literal whose text is both, as the standard's <c>Value</c> reads it; what is no constant is refused.</summary>
	[Fact]
	public void PostgreSQLs_Value_reads_a_signed_number_and_nothing_but_a_constant()
	{
		Assert.Equal(new LiteralValue.Numeric("-1", NumericLiteralKind.DecimalInteger), PostgreSqlParser.ParseValue("-1"));
		Assert.Equal(SqlStandardParser.ParseValue("-1.5"), PostgreSqlParser.ParseValue("-1.5"));
		Assert.Equal(new LiteralValue.Numeric("+0x1F", NumericLiteralKind.HexInteger), PostgreSqlParser.ParseValue("+0x1F"));

		foreach (var text in new[] { "f(1)", "a", "1 + 1", "'1'::int", "-a", "-'1'", "CAST(1 AS int)", "1 x" })
			Assert.False(PostgreSqlParser.TryParseValue(text).IsSuccess, text);
	}

	// ── Where it was written ───────────────────────────────────────────────────

	/// <summary>A typed constant spans its type and its string, its type its own; the walker visits the type and nothing for the spelling.</summary>
	[Fact]
	public void A_typed_constant_spans_its_type_and_its_string()
	{
		const string text = "SELECT numeric(10, 2) E'1.5'";

		var typed = Assert.IsType<LiteralValue.Typed>(((Query.Select)((Statement.Select)PostgreSqlParser.Located.ParseStatement(text)).Query).Columns.OfType<SelectColumn.ExpressionItem>().Single().Expression);

		Assert.Equal("numeric(10, 2) E'1.5'", text.Substring(typed.Span.At, typed.Span.Length));
		Assert.Equal("numeric(10, 2)", text.Substring(typed.Type.Span.At, typed.Type.Span.Length));

		var visited = new List<string>();

		SqlWalker.Walk(typed, node =>
		{
			visited.Add(node.GetType().Name);

			return true;
		});

		Assert.Equal(["Typed", "Numeric"], visited.Take(2));
		Assert.DoesNotContain(nameof(LiteralSpelling), visited);
	}
}
