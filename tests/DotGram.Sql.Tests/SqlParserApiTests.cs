using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

using DotGram.Sql.PostgreSql;
using DotGram.Sql.Standard;
using DotGram.Sql.TransactSql;

using Xunit;

using Ast = DotGram.Sql.Ast;

using static DotGram.Sql.Tests.SqlParserApiTests;

namespace DotGram.Sql.Tests;

/// <summary>
/// <see cref="SqlParser"/>: one parser per dialect and version, the same entries in every dialect. Each entry is held
/// to the reading it wraps — the same tree, the same spans where it locates, a refusal at the same place saying the
/// same — and the gateway to what it promises of versions, options and arguments.
/// </summary>
public sealed class SqlParserApiTests(ITestOutputHelper output)
{
	static readonly SqlParserOptions Located = new() { Locations = true };

	// ── T-SQL against the readings it wraps ─────────────────────────────────

	// The walks of the corpus through every level are SqlParserApiCorpusTests, below, cut into parts that run beside
	// each other.

	/// <summary>Every file of the corpus read as a script, at the newest and the oldest level, plain and located.</summary>
	[Fact]
	public void TSql_scripts_answer_as_the_static_entries_do()
	{
		var compared = 0;

		foreach (var level in new[] { TransactSqlVersion.Sql2008, TransactSqlVersion.Sql2025 })
		{
			var number = ((int)level).ToString(System.Globalization.CultureInfo.InvariantCulture);

			foreach (var locate in new[] { false, true })
			{
				var parser = SqlParser.TransactSql(level, locate ? Located : null);
				var script = Static(locate ? typeof(TransactSqlParser.Located) : typeof(TransactSqlParser), "TryParseScript" + number);

				foreach (var file in CorpusFiles())
				{
					var text = File.ReadAllText(file);

					Same(script(text), parser.TryParseScript(text), locate, file);
					compared++;
				}
			}
		}

		output.WriteLine($"{compared} scripts compared");

		Assert.True(compared > 4_000, $"{compared} scripts compared");
	}

	/// <summary>A level refuses what its static entry refuses: <c>WITHIN GROUP</c> arrived at 110.</summary>
	[Fact]
	public void A_TSql_level_refuses_what_arrived_after_it()
	{
		const string text = "SELECT STRING_AGG(a, ',') WITHIN GROUP (ORDER BY a) FROM t";

		Assert.False(SqlParser.TransactSql(TransactSqlVersion.Sql2008).TryParseStatement(text).IsSuccess);
		Assert.False(TransactSqlParser.TryParseStatement100(text).IsSuccess);
		Assert.True(SqlParser.TransactSql(TransactSqlVersion.Sql2012).TryParseStatement(text).IsSuccess);
		Assert.True(SqlParser.TransactSql().TryParseStatement(text).IsSuccess);
		Assert.False(SqlParser.TransactSql(TransactSqlVersion.Sql2008).TryParseExpression("STRING_AGG(a, ',') WITHIN GROUP (ORDER BY a)").IsSuccess);
	}

	/// <summary>The newest level, 170, is what a parser asked for none reads, and what it says it reads.</summary>
	[Fact]
	public void Latest_is_the_newest_level()
	{
		var parser = SqlParser.TransactSql();

		Assert.Equal(TransactSqlVersion.Sql2025, parser.Version);
		Assert.Equal(TransactSqlVersion.Sql2025, ((ISqlParser)parser).Version);
		Assert.Same(parser, SqlParser.TransactSql(TransactSqlVersion.Sql2025));
		Assert.Equal(SqlDialect.TransactSql, parser.Dialect);
		Assert.Same(SqlParserOptions.Default, parser.Options);
	}

	// ── Outcomes ─────────────────────────────────────────────────────────────

	/// <summary>
	/// Each outcome of each dialect's reading is the gateway's outcome of the same name, whatever either enum numbers it.
	/// </summary>
	[Theory]
	[InlineData("TransactSql", "SELECT 1",            "Success")]
	[InlineData("TransactSql", "SELECT 1 FROM",       "Incomplete")]
	[InlineData("TransactSql", "SELECT 1 FROM )",     "NoMatch")]
	[InlineData("StandardSql", "SELECT 1 FROM t",     "Success")]
	[InlineData("StandardSql", "SELECT 1 FROM",       "Incomplete")]
	[InlineData("StandardSql", "SELECT 1 FROM )",     "NoMatch")]
	[InlineData("Sql92",       "SELECT a FROM t",     "Success")]
	[InlineData("Sql92",       "SELECT a FROM",       "Incomplete")]
	[InlineData("Sql92",       "SELECT a FROM )",     "NoMatch")]
	[InlineData("PostgreSql",  "SELECT 1",            "Success")]
	[InlineData("PostgreSql",  "SELECT 1 FROM",       "Incomplete")]
	[InlineData("PostgreSql",  "SELECT 1 FROM )",     "NoMatch")]
	public void Each_outcome_is_the_one_of_the_same_name(string dialect, string text, string outcome)
	{
		var (old, parser) = dialect switch
		{
			"TransactSql" => (Box(TransactSqlParser.TryParseStatement170(text)), SqlParser.TransactSql()),
			"StandardSql" => (Box(SqlStandardParser.TryParseStatement(text)), SqlParser.StandardSql()),
			"Sql92"       => (Box(Sql92Parser.TryParseSelect(text)), SqlParser.StandardSql(StandardSqlVersion.Sql92)),
			_             => (Box(PostgreSqlParser.TryParseStatement(text)), (ISqlParser)SqlParser.PostgreSql()),
		};

		var match = parser.TryParseStatement(text);

		Assert.Equal(outcome, old.Outcome);
		Assert.Equal(outcome, match.Outcome.ToString());
	}

	/// <summary>
	/// A string literal of the standard's the text ends inside of — plain, national, binary, Unicode, or after a
	/// character set's introducer — is unfinished: the statement wants more input, at the end of the text (§7.5).
	/// One whose rest is refused with text left is read again as the shorter tokens over characters would give — the
	/// <c>X</c> a name — and the statement is refused at the string after it.
	/// </summary>
	[Theory]
	[InlineData("SELECT 'abc",         "Incomplete", 11)]
	[InlineData("SELECT N'abc",        "Incomplete", 12)]
	[InlineData("SELECT X'ab",         "Incomplete", 11)]
	[InlineData("SELECT U&'abc",       "Incomplete", 13)]
	[InlineData("SELECT _latin1'abc",  "Incomplete", 18)]
	[InlineData("SELECT N'abc' FROM t", "Success",   0)]
	[InlineData("SELECT X'ab' FROM t",  "Success",   0)]
	[InlineData("SELECT X'zz' FROM t",  "NoMatch",   8)]
	public void A_standard_string_the_text_ends_inside_of_is_unfinished(string text, string outcome, long position)
	{
		var answer = Box(SqlStandardParser.TryParseStatement(text));

		Assert.Equal(outcome, answer.Outcome);
		Assert.Equal(position, answer.Position);
	}

	// ── Errors ───────────────────────────────────────────────────────────────

	/// <summary>
	/// A refusal's text is not built until it is read: a refused reading allocates no more than the static entry's
	/// refusal does, give or take the one small object that holds what the reading held; asking for the text costs it.
	/// </summary>
	[Fact]
	public void A_refusal_builds_no_text_until_asked()
	{
		const string text  = "SELECT a, b FROM t WHERE a = 1 AND b IN (1, 2, ) ORDER BY a";
		const int    times = 400;

		var parser = SqlParser.TransactSql(TransactSqlVersion.Sql2025);

		for (var warm = 0; warm < 20; warm++)
		{
			_ = TransactSqlParser.TryParseSql170(text);
			_ = parser.TryParseSql(text).Error;
		}

		// Each reading is counted on its own, the three side by side, and the medians of the differences are held to the
		// bounds. The current thread's count is not exact across a collection another thread starts: in a process where
		// other tests allocate, a reading that allocates the same every time now and then counts up to 1.2 KB less or
		// 1.3 KB more, and three loops summed one after another took that in unevenly - 57 bytes a reading once in the
		// whole suite, where alone it is 40 every time. A promotion by the JIT that lands inside the readings moves the
		// three together here, where loops one after another read it in one loop and not in the next.
		var heldOver  = new long[times];
		var askedOver = new long[times];

		for (var i = 0; i < times; i++)
		{
			var start = GC.GetAllocatedBytesForCurrentThread();

			_ = TransactSqlParser.TryParseSql170(text);

			var afterOld = GC.GetAllocatedBytesForCurrentThread();

			_ = parser.TryParseSql(text);

			var afterHeld = GC.GetAllocatedBytesForCurrentThread();

			_ = parser.TryParseSql(text).Error;

			var afterAsked = GC.GetAllocatedBytesForCurrentThread();

			heldOver[i]  = (afterHeld  - afterOld)  - (afterOld  - start);
			askedOver[i] = (afterAsked - afterHeld) - (afterHeld - afterOld);
		}

		Array.Sort(heldOver);
		Array.Sort(askedOver);

		var held  = heldOver[times / 2];
		var asked = askedOver[times / 2];
		var error = parser.TryParseSql(text).Error!;

		Assert.InRange(held, 0, 48);
		Assert.True(asked >= 2 * error.Length, $"asking allocated {asked} bytes a reading for '{error}'");
	}

	/// <summary>
	/// <c>Parse</c> throws the refusal <c>TryParse</c> answers, at its position, with the message the static entry's
	/// exception says.
	/// </summary>
	[Theory]
	[InlineData("SELECT 1 FROM )")]
	[InlineData("SELECT 1 FROM")]
	[InlineData("SELECT * FROM t WHERE")]
	public void Parse_throws_what_TryParse_answers(string text)
	{
		var parser  = SqlParser.TransactSql();
		var match   = parser.TryParseSql(text);
		var thrown  = Assert.Throws<SqlParseException>(() => parser.ParseSql(text));
		var old     = Assert.Throws<FormatException>(() => TransactSqlParser.ParseSql170(text));

		Assert.False(match.IsSuccess);
		Assert.Equal(match.Position, thrown.Position);
		Assert.Equal(old.Message, thrown.Message);
		Assert.IsAssignableFrom<FormatException>(thrown);
	}

	/// <summary>
	/// A refusal where any statement could have begun names the first hundred things that would have fit and counts
	/// the rest: the message once named every word a T-SQL statement begins with, 19,590 characters. Said by the rule,
	/// it names what the places where the parse stopped name, under a hundred things, and the cut is not reached; it is
	/// bounded either way. The position is exact.
	/// </summary>
	[Fact]
	public void A_refusal_where_any_statement_could_begin_is_bounded()
	{
		var text  = string.Concat(Enumerable.Repeat("IF 1 = 1 SELECT 1 ELSE ", 2048)) + "SELECT 2 )";
		var match = SqlParser.TransactSql().TryParseScript(text);

		Assert.False(match.IsSuccess);
		Assert.Equal(text.Length - 1, match.Position);
		Assert.Matches(@"^Expected .+(, \u2026 and [0-9]+ more)?\.$", match.Error);
		Assert.True(match.Error!.Length < 4000, match.Error.Length + " characters");
	}

	/// <summary>The static script entries the gateway reads through still say which argument is null.</summary>
	[Fact]
	public void The_static_script_entries_check_their_text()
	{
		Assert.Throws<ArgumentNullException>(() => TransactSqlParser.TryParseScript(null!));
		Assert.Throws<ArgumentNullException>(() => TransactSqlParser.TryParseScript170(null!));
		Assert.Throws<ArgumentNullException>(() => TransactSqlParser.Located.TryParseScript(null!));
		Assert.Throws<ArgumentNullException>(() => TransactSqlParser.ParseScript(null!));
	}

	[Fact]
	public void Arguments_are_checked()
	{
		var parser = SqlParser.TransactSql();

		Assert.Throws<ArgumentNullException>(() => parser.TryParseSql((string)null!));
		Assert.Throws<ArgumentNullException>(() => parser.TryParseSql(null!, 0, 0));
		Assert.Throws<ArgumentNullException>(() => parser.TryParseStatement((string)null!, out _));
		Assert.Throws<ArgumentNullException>(() => ((ISqlParser)null!).ParseSql("SELECT 1"));
		Assert.Throws<ArgumentNullException>(() => ((ISqlParser)null!).TryParseSql("SELECT 1", out _));
		Assert.Throws<ArgumentNullException>(() => ((ISqlParser)null!).TryParseSql("SELECT 1", 0));
		Assert.Throws<ArgumentNullException>(() => parser.TryParseSql((ScriptBatch)null!));
		Assert.Throws<ArgumentOutOfRangeException>(() => parser.TryParseSql("SELECT 1", -1, 1));
		Assert.Throws<ArgumentOutOfRangeException>(() => parser.TryParseSql("SELECT 1", 9, 0));
		Assert.Throws<ArgumentOutOfRangeException>(() => parser.TryParseSql("SELECT 1", 2, 7));
		Assert.Throws<ArgumentOutOfRangeException>(() => parser.TryParseSql("SELECT 1", 9));
		Assert.Throws<ArgumentOutOfRangeException>(() => parser.TryParseExpression("1", 0, -1));
	}

	// ── The forms of an entry ───────────────────────────────────────────────

	/// <summary>
	/// A window is read from its start and need not reach its end; from a position reads as a window to the text's end;
	/// the whole text is read to its end or refused.
	/// </summary>
	[Fact]
	public void The_forms_read_a_window_a_position_and_the_whole_text()
	{
		var parser = SqlParser.TransactSql(options: Located);
		var text   = "xx SELECT a FROM t )";

		var window = parser.TryParseStatement(text, 3, 15);

		Assert.True(window.IsSuccess);
		Assert.Equal(3, window.Position);
		Assert.Equal(15, window.Length);
		Assert.Equal(3, window.Value.Span.At);
		Assert.Equal(18, window.ReadingEnd);

		var from = parser.TryParseStatement(text, 3);

		Assert.True(from.IsSuccess);
		Assert.Equal(window.Value, from.Value);

		Assert.False(parser.TryParseStatement(text).IsSuccess);
		Assert.False(parser.TryParseStatement(text, out _));
		Assert.True(parser.TryParseStatement("SELECT a FROM t", out var value));
		Assert.Equal(window.Value, value);
		Assert.Equal(window.Value, parser.ParseStatement("SELECT a FROM t"));
	}

	/// <summary>
	/// A cut batch read through any parser: its window to the end, none for spacing and comments, a refusal where the
	/// reading stops short — as the static entry reads it.
	/// </summary>
	[Theory]
	[InlineData("SELECT 1\nGO\nSELECT 2 /* c */\nGO\n  -- only\nGO\nSELECT 3 4\n")]
	[InlineData("PRINT 'a'\nGO 2\n\nGO\nSELECT\n")]
	public void A_cut_batch_reads_as_the_static_entry_reads_it(string script)
	{
		var parser = SqlParser.TransactSql(TransactSqlVersion.Sql2025);

		foreach (var batch in SqlScript.Read(script).Batches)
		{
			Same(Box(TransactSqlParser.TryParseSql170(batch)), parser.TryParseSql(batch), false, batch.ToString());

			if (parser.TryParseSql(batch).IsSuccess)
				Assert.Equal(TransactSqlParser.ParseSql170(batch), parser.ParseSql(batch));
		}
	}

	/// <summary>The script's own options go to the cutter: a variable the script does not set itself.</summary>
	[Fact]
	public void A_TSql_script_takes_its_options()
	{
		var parser  = SqlParser.TransactSql();
		var options = new ScriptOptions { Variables = new Dictionary<string, string> { ["t"] = "dbo.t" }, SourceName = "a.sql" };
		var batches = parser.ParseScript("SELECT a FROM $(t)\nGO\n", options);

		Assert.Single(batches);
		Assert.Equal(TransactSqlParser.ParseStatement170("SELECT a FROM dbo.t"), Assert.Single(batches[0].Statements));
		Assert.Equal("a.sql", batches[0].Source!.Locate(0, 1).Source);
	}

	/// <summary>
	/// A script in a window of a larger text answers in the text's positions, in every dialect: its batches are windows of
	/// the text, their located spans and its refusal are where the text has them, and they are what the same script read
	/// as a text of its own says, moved by where the window begins.
	/// </summary>
	[Theory]
	[InlineData("TransactSql", "SELECT a FROM t\nGO\n  -- only\nGO\nSELECT b FROM u /* c */\n", "SELECT a FROM t\nGO\nSELECT FROM\n")]
	[InlineData("StandardSql", "SELECT a FROM t; SELECT b FROM u /* c */ ", "SELECT a FROM t; SELECT FROM")]
	[InlineData("Sql92",       "SELECT a FROM t; SELECT b FROM u ", "SELECT a FROM t; SELECT FROM")]
	[InlineData("PostgreSql",  "SELECT a FROM t; SELECT b FROM u /* c */ ", "SELECT a FROM t; SELECT FROM")]
	public void A_script_window_answers_in_the_text_s_positions(string dialect, string accepted, string refused)
	{
		var parser = dialect switch
		{
			"TransactSql" => SqlParser.TransactSql(options: Located),
			"StandardSql" => SqlParser.StandardSql(options: Located),
			"Sql92"       => SqlParser.StandardSql(StandardSqlVersion.Sql92, Located),
			_             => (ISqlParser)SqlParser.PostgreSql(options: Located),
		};

		const string before = "SELECT x FROM before;\nGO\n";
		const string after  = "\nGO\nSELECT y FROM after";

		var text   = before + accepted + after;
		var alone  = parser.ParseScript(accepted);
		var window = parser.TryParseScript(text, before.Length, accepted.Length);

		Assert.True(window.IsSuccess, window.Error);
		Assert.Equal(before.Length, window.Position);
		Assert.Equal(accepted.Length, window.Length);
		Assert.Equal(alone, window.Value);
		Assert.Equal(alone.Length, window.Value.Length);

		for (var i = 0; i < alone.Length; i++)
		{
			var source = window.Value[i].Source!;

			Assert.Same(text, source.Text);
			Assert.Equal(alone[i].Source!.At + before.Length, source.At);
			Assert.Equal(alone[i].Source!.ToString(), source.ToString());
			Assert.Equal(Moved(Spans(alone[i]), before.Length), Spans(window.Value[i]));
		}

		var refusal = parser.TryParseScript(refused);
		var inside  = parser.TryParseScript(before + refused + after, before.Length, refused.Length);

		Assert.False(refusal.IsSuccess);
		Assert.False(inside.IsSuccess);
		Assert.Equal(refusal.Position + before.Length, inside.Position);
		Assert.Equal(refusal.Error, inside.Error);
	}

	static List<SqlSpan> Moved(List<SqlSpan> spans, int by)
	{
		return spans.Select(span => span.IsKnown ? span with { At = span.At + by, GapStart = span.GapStart + by } : span).ToList();
	}

	/// <summary>
	/// A batch of a window that a variable was substituted in begins at the window too: its text is the caller's from
	/// there, and positions in it go back to where they were written in the whole text.
	/// </summary>
	[Fact]
	public void A_substituted_batch_of_a_window_begins_at_the_window()
	{
		const string before = "-- x\nGO\n";
		const string script = "SELECT a FROM $(t)\n";

		var parser  = SqlParser.TransactSql(options: Located);
		var options = new ScriptOptions { Variables = new Dictionary<string, string> { ["t"] = "dbo.t" } };
		var text    = before + script + "GO\nSELECT 2";
		var window  = parser.TryParseScript(text, before.Length, script.Length, options);

		Assert.True(window.IsSuccess, window.Error);

		var batch  = Assert.Single(window.Value);
		var source = batch.Source!;

		Assert.False(source.IsVerbatim);
		Assert.Equal("SELECT a FROM dbo.t\n", source.ToString());
		Assert.Equal(0, source.At);
		Assert.Equal(before.Length, source.Locate(0, 6).Span.At);
		Assert.Equal(text.IndexOf("$(t)", StringComparison.Ordinal), source.Locate(source.ToString().IndexOf("dbo", StringComparison.Ordinal), 0).Span.At);
		Assert.Equal(TransactSqlParser.ParseStatement170("SELECT a FROM dbo.t"), Assert.Single(batch.Statements));

		var refused = before + "SELECT FROM $(t)\n";
		var alone   = parser.TryParseScript("SELECT FROM $(t)\n", options);
		var inside  = parser.TryParseScript(refused + "GO\n", before.Length, refused.Length - before.Length, options);

		Assert.False(inside.IsSuccess);
		Assert.Equal(alone.Position + before.Length, inside.Position);
		Assert.Equal(alone.Error, inside.Error);
	}

	// ── Plain SQL as a script ───────────────────────────────────────────────

	/// <summary>
	/// Off T-SQL a script is one batch of what <c>Sql</c> reads; an empty text is none, and spacing or a comment alone
	/// one batch of no statements.
	/// </summary>
	[Theory]
	[InlineData("StandardSql")]
	[InlineData("Sql92")]
	[InlineData("PostgreSql")]
	public void A_plain_script_is_one_batch(string dialect)
	{
		var parser = Plain(dialect);
		var text   = "SELECT a FROM t; SELECT b FROM u";
		var one    = Assert.Single(parser.ParseScript(text));

		Assert.Equal(parser.ParseSql(text), one.Statements.ToArray());
		Assert.Null(one.Go);
		Assert.True(one.Source!.IsVerbatim);
		Assert.Equal(1, one.Source.Count);
		Assert.Null(one.Source.Separator);
		Assert.Equal(text, one.Source.ToString());

		Assert.Empty(parser.ParseScript(""));
		Assert.Empty(Assert.Single(parser.ParseScript("  /* c */ ")).Statements);
	}

	// ── The gateway ─────────────────────────────────────────────────────────

	[Fact]
	public void Get_by_dialect_hands_out_the_newest_version()
	{
		Assert.Same(SqlParser.TransactSql(), SqlParser.Get(SqlDialect.TransactSql));
		Assert.Same(SqlParser.StandardSql(), SqlParser.Get(SqlDialect.StandardSql));
		Assert.Same(SqlParser.PostgreSql(), SqlParser.Get(SqlDialect.PostgreSql));
		Assert.Equal(StandardSqlVersion.Sql2023, SqlParser.Get(SqlDialect.StandardSql).Version);
		Assert.Equal(PostgreSqlVersion.Latest, SqlParser.Get(SqlDialect.PostgreSql).Version);

		Assert.Throws<ArgumentException>(() => SqlParser.Get(SqlDialect.Unknown));
		Assert.Throws<ArgumentException>(() => SqlParser.Get((SqlDialect)99));
	}

	[Theory]
	[InlineData(TransactSqlVersion.Sql2008, SqlDialect.TransactSql, TransactSqlVersion.Sql2008)]
	[InlineData(TransactSqlVersion.Sql2016, SqlDialect.TransactSql, TransactSqlVersion.Sql2016)]
	[InlineData(TransactSqlVersion.Latest,  SqlDialect.TransactSql, TransactSqlVersion.Sql2025)]
	[InlineData(StandardSqlVersion.Sql92,   SqlDialect.StandardSql, StandardSqlVersion.Sql92)]
	[InlineData(StandardSqlVersion.Latest,  SqlDialect.StandardSql, StandardSqlVersion.Sql2023)]
	[InlineData(PostgreSqlVersion.Latest,   SqlDialect.PostgreSql,  PostgreSqlVersion.Latest)]
	public void Get_by_version_names_the_dialect_and_the_version(object version, SqlDialect dialect, object answered)
	{
		var parser = SqlParser.Get((Enum)version);

		Assert.Equal(dialect, parser.Dialect);
		Assert.Equal(answered, parser.Version);
	}

	[Fact]
	public void Get_by_version_refuses_what_is_no_version()
	{
		Assert.Throws<ArgumentNullException>(() => SqlParser.Get((Enum)null!));
		Assert.Throws<ArgumentException>(() => SqlParser.Get(SqlDialect.TransactSql as Enum));
		Assert.Throws<ArgumentException>(() => SqlParser.Get(DayOfWeek.Monday));
		Assert.Throws<ArgumentOutOfRangeException>(() => SqlParser.Get((TransactSqlVersion)105));
		Assert.Throws<ArgumentOutOfRangeException>(() => SqlParser.TransactSql((TransactSqlVersion)105));
		Assert.Throws<ArgumentOutOfRangeException>(() => SqlParser.StandardSql((StandardSqlVersion)1999));
		Assert.Throws<ArgumentOutOfRangeException>(() => SqlParser.PostgreSql((PostgreSqlVersion)18));
	}

	/// <summary>The class's example: a version named in a configuration, read back by <see cref="Enum.Parse(Type, string, bool)"/>.</summary>
	[Theory]
	[InlineData(typeof(TransactSqlVersion), "Sql2016", SqlDialect.TransactSql)]
	[InlineData(typeof(TransactSqlVersion), "sql2025", SqlDialect.TransactSql)]
	[InlineData(typeof(StandardSqlVersion), "Sql92",   SqlDialect.StandardSql)]
	[InlineData(typeof(PostgreSqlVersion),  "Latest",  SqlDialect.PostgreSql)]
	public void A_configured_version_round_trips(Type type, string configured, SqlDialect dialect)
	{
		var version = (Enum)Enum.Parse(type, configured, ignoreCase: true);
		var parser  = SqlParser.Get(version);

		Assert.Equal(dialect, parser.Dialect);
		Assert.Equal(version, parser.Version);
		Assert.Equal(parser.Version, Enum.Parse(type, parser.Version.ToString()));
		Assert.True(parser.ParseStatement("SELECT a FROM t WHERE b = 1") is Ast.Statement.Select);
	}

	/// <summary>
	/// The parser with default options is made once a dialect and version; other options, even equal ones, make a new
	/// one, which keeps them.
	/// </summary>
	[Fact]
	public void Default_options_share_one_parser_and_others_make_their_own()
	{
		Assert.Same(SqlParser.TransactSql(TransactSqlVersion.Sql2016), SqlParser.TransactSql(TransactSqlVersion.Sql2016, SqlParserOptions.Default));
		Assert.NotSame(SqlParser.TransactSql(TransactSqlVersion.Sql2016), SqlParser.TransactSql(TransactSqlVersion.Sql2016, new SqlParserOptions()));
		Assert.Same(Located, SqlParser.TransactSql(options: Located).Options);
		Assert.Same(SqlParser.StandardSql(StandardSqlVersion.Sql92), SqlParser.StandardSql(StandardSqlVersion.Sql92));
		Assert.Same(SqlParser.PostgreSql(), SqlParser.PostgreSql());
		Assert.Throws<ArgumentNullException>(() => new SqlParserOptions { Limits = null! });
		Assert.Throws<ArgumentOutOfRangeException>(() => SqlParserLimits.Default.WithMaxExtraStacks(-1));
		Assert.Equal(3, SqlParserLimits.Default.WithMaxExtraStacks(3).MaxExtraStacks);
		Assert.Equal(int.MaxValue, SqlParserLimits.Default.MaxExtraStacks);
	}

	/// <summary>PostgreSQL's value is read as its grammar's Value reads one, and a call is refused.</summary>
	[Fact]
	public void A_PostgreSql_value_is_read()
	{
		Assert.Equal(new Ast.LiteralValue.Null(), SqlParser.PostgreSql().ParseValue("NULL"));
		Assert.True(SqlParser.PostgreSql().TryParseValue("int '1'").IsSuccess);
		Assert.False(SqlParser.PostgreSql().TryParseValue("f(1)").IsSuccess);
	}

	// ── Helpers ─────────────────────────────────────────────────────────────

	/// <summary>A reading's answer, of whichever generated type, as the tests compare it.</summary>
	internal sealed record Answer(bool IsSuccess, object? Value, long Position, string? Error, string Outcome);

	internal static Answer Box(object match)
	{
		var type = match.GetType();

		object? Get(string name)
		{
			return type.GetProperty(name)!.GetValue(match);
		}

		var success = (bool)Get("IsSuccess")!;

		return new Answer(success, success ? Get("Value") : null, Convert.ToInt64(Get("Position")), (string?)Get("Error"), Get("Outcome")!.ToString()!);
	}

	/// <summary>Holds the gateway's answer to the static one: the same verdict, tree and spans, or the same refusal.</summary>
	internal static bool Same<T>(Answer old, SqlMatch<T> match, bool locate, string what)
	{
		Assert.True(old.IsSuccess == match.IsSuccess, $"{what}: {old.IsSuccess} against {match.IsSuccess} ({old.Error ?? match.Error})");
		Assert.Equal(old.Outcome, match.Outcome.ToString());

		if (!match.IsSuccess)
		{
			Assert.True(old.Position == match.Position, $"{what}: refused at {old.Position} against {match.Position}");
			Assert.Equal(old.Error, match.Error);

			return false;
		}

		Assert.Equal(old.Value, match.Value);

		var spans = Spans(match.Value!);

		Assert.Equal(Spans(old.Value!), spans);

		if (!locate)
			Assert.DoesNotContain(spans, static span => span.IsKnown);

		return true;
	}

	internal static List<SqlSpan> Spans(object tree)
	{
		var spans = new List<SqlSpan>();

		foreach (var root in tree is System.Collections.IEnumerable many and not string ? many.Cast<object>() : [tree])
		{
			if (root is Ast.Batch batch)
			{
				foreach (var statement in batch.Statements)
					SqlWalker.Walk(statement, node => { spans.Add(node.Span); return true; });
			}
			else
			{
				SqlWalker.Walk((ISqlSpan)root, node => { spans.Add(node.Span); return true; });
			}
		}

		return spans;
	}

	/// <summary>The items of a sequence that fall to one of so many parts: every item to exactly one part, by its index.</summary>
	internal static IEnumerable<T> InPart<T>(IEnumerable<T> items, int part, int parts)
	{
		return items.Where((_, index) => index % parts == part);
	}

	/// <summary>A static entry of one string, public or internal, by name.</summary>
	internal static Func<string, Answer> Static(Type door, string name)
	{
		var method = door.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)])!;

		return text => Box(method.Invoke(null, [text])!);
	}

	/// <summary>An internal reading of T-SQL's located door, as its public entries read it.</summary>
	internal static Answer Reading(string text, bool locate, string name, bool carry)
	{
		var method = typeof(TransactSqlParser.Located).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)])!;

		using var reading = Build.Over(text, locate);

		var read = Box(method.Invoke(null, [text])!);

		if (carry && read.IsSuccess)
			return read with { Value = Build.Carried((Ast.Expression)read.Value!, locate) };

		return read;
	}

	static ISqlParser Plain(string dialect)
	{
		return dialect switch
		{
			"StandardSql" => SqlParser.StandardSql(),
			"Sql92"       => SqlParser.StandardSql(StandardSqlVersion.Sql92),
			_             => SqlParser.PostgreSql(),
		};
	}

	static IEnumerable<string> CorpusFiles()
	{
		var root = Path.GetFullPath(Path.Combine(Here(), "..", "Corpus", "ScriptDom"));

		return Directory.GetFiles(root, "*.sql", SearchOption.AllDirectories).OrderBy(static file => file, StringComparer.Ordinal);
	}

	internal static IEnumerable<string> CorpusBatches()
	{
		foreach (var file in CorpusFiles())
		{
			foreach (var batch in SqlScript.Read(File.ReadAllText(file)).Batches)
				yield return batch.ToString();
		}
	}

	static string Here([System.Runtime.CompilerServices.CallerFilePath] string here = "")
	{
		return Path.GetDirectoryName(here)!;
	}
}
/// <summary>
/// The T-SQL gateway against the readings it wraps over the whole ScriptDom corpus, cut into <see cref="Parts"/> parts.
/// A class's tests run one after another and a whole walk took over a minute, so each part is a class of its own, which
/// xUnit runs beside the others; the parts together read every text a whole walk reads.
/// </summary>
public abstract class SqlParserApiCorpusTests(ITestOutputHelper output, int part)
{
	/// <summary>How many parts the corpus is cut into: one class each, below.</summary>
	const int Parts = 8;

	static readonly TransactSqlVersion[] Levels =
	[
		TransactSqlVersion.Sql2008, TransactSqlVersion.Sql2012, TransactSqlVersion.Sql2014, TransactSqlVersion.Sql2016,
		TransactSqlVersion.Sql2017, TransactSqlVersion.Sql2019, TransactSqlVersion.Sql2022, TransactSqlVersion.Sql2025,
	];

	static readonly SqlParserOptions Located = new() { Locations = true };

	/// <summary>Types the corpus writes rarely or never, and some that are no type: a column's, one the tree has no place for.</summary>
	static readonly string[] Written =
	[
		"INT", "VARCHAR(10)", "nvarchar(max)", "DECIMAL(18,2)", "national character varying(5)", "[int]", "sys.int", "dbo.MyType",
		"xml", "xml(CONTENT dbo.schemas)", "VECTOR(3, float32)", "geography", "double precision", "DECIMAL(MAX)", "char(max)",
		"INT INT", "VECTOR(3, foo)", "1", "",
	];

	/// <summary>The expressions, literals and types the corpus is written with: gathered once, and cut by every part.</summary>
	static readonly Lazy<(List<string> Expressions, List<string> Literals, List<string> Types)> Harvest = new(Gather);

	/// <summary>
	/// Every batch of the ScriptDom corpus, whole and cut short, through <c>Sql</c> and <c>Statement</c> at every level,
	/// plain and located, answers what the level's static entry answers.
	/// </summary>
	[Fact]
	public void TSql_statements_answer_as_the_static_entries_do()
	{
		var texts    = InPart(CorpusBatches(), part, Parts).SelectMany(static text => new[] { text, text.Substring(0, text.Length * 3 / 5) }).ToList();
		var compared = 0;
		var accepted = 0;

		foreach (var level in Levels)
		{
			var number = ((int)level).ToString(System.Globalization.CultureInfo.InvariantCulture);

			foreach (var locate in new[] { false, true })
			{
				var parser    = SqlParser.TransactSql(level, locate ? Located : null);
				var door      = locate ? typeof(TransactSqlParser.Located) : typeof(TransactSqlParser);
				var sql       = Static(door, "TryParseSql" + number);
				var statement = Static(door, "TryParseStatement" + number);

				foreach (var text in texts)
				{
					accepted += Same(sql(text), parser.TryParseSql(text), locate, text) ? 1 : 0;
					accepted += Same(statement(text), parser.TryParseStatement(text), locate, text) ? 1 : 0;
					compared += 2;
				}
			}
		}

		output.WriteLine($"part {part} of {Parts}: {compared} readings compared, {accepted} accepted");

		Assert.True(compared > 150_000 / Parts, $"{compared} readings compared");
		Assert.True(accepted > 40_000 / Parts, $"{accepted} readings accepted");
	}

	/// <summary>
	/// The expressions, search conditions, literals and types the corpus is written with, through their entries at
	/// every level, plain and located, against the internal readings of the same rules.
	/// </summary>
	[Fact]
	public void TSql_expressions_values_and_types_answer_as_their_readings_do()
	{
		var (expressions, literals, types) = Harvest.Value;

		Assert.True(expressions.Count > 1_500, $"{expressions.Count} expressions");
		Assert.True(literals.Count > 400, $"{literals.Count} literals");
		Assert.True(types.Count > 40, $"{types.Count} types");

		var sample   = InPart(expressions, part, Parts).ToList();
		var compared = 0;

		foreach (var locate in new[] { false, true })
		{
			foreach (var level in Levels)
			{
				var parser = SqlParser.TransactSql(level, locate ? Located : null);
				var number = ((int)level).ToString(System.Globalization.CultureInfo.InvariantCulture);

				foreach (var text in sample)
				{
					Same(Reading(text, locate, "TryParseSyntaxExpression" + number, carry: true), parser.TryParseExpression(text), locate, text);
					Same(Reading(text, locate, "TryParseSyntaxSearchCondition" + number, carry: true), parser.TryParseSearchCondition(text), locate, text);
					compared += 2;
				}
			}

			var latest = SqlParser.TransactSql(TransactSqlVersion.Latest, locate ? Located : null);

			foreach (var text in InPart(literals.Concat(expressions.Take(500)), part, Parts))
			{
				Same(Reading(text, locate, "TryParseSyntaxValue", carry: false), latest.TryParseValue(text), locate, text);
				compared++;
			}

			foreach (var text in InPart(types.Concat(expressions.Take(500)), part, Parts))
			{
				Same(Reading(text, locate, "TryParseSyntaxDataType", carry: false), latest.TryParseDataType(text), locate, text);
				compared++;
			}
		}

		output.WriteLine($"part {part} of {Parts}: {expressions.Count} expressions, {literals.Count} literals, {types.Count} types; {compared} readings compared");

		Assert.True(compared > 50_000 / Parts, $"{compared} readings compared");
	}

	/// <summary>What the corpus writes as an expression, a literal and the target of a cast, each once and in order.</summary>
	static (List<string> Expressions, List<string> Literals, List<string> Types) Gather()
	{
		var expressions = new SortedSet<string>(StringComparer.Ordinal);
		var literals    = new SortedSet<string>(StringComparer.Ordinal);
		var types       = new SortedSet<string>(Written, StringComparer.Ordinal);

		foreach (var text in CorpusBatches())
		{
			var read = TransactSqlParser.Located.TryParseSql170(text);

			if (!read.IsSuccess)
				continue;

			foreach (var statement in read.Value)
			{
				SqlWalker.Walk(statement, node =>
				{
					if (node.Span is { IsKnown: true } span)
					{
						var written = text.Substring(span.At, span.Length);

						if (node is Ast.LiteralValue)
							literals.Add(written);
						else if (node is Ast.Expression)
							expressions.Add(written);

						// A cast's target, the one place the corpus writes a type that a span can find.
						if (node is Ast.Expression.Cast && written.LastIndexOf(" AS ", StringComparison.OrdinalIgnoreCase) is var at and > 0 && written.EndsWith(")", StringComparison.Ordinal))
							types.Add(written.Substring(at + 4, written.Length - at - 5).Trim());
					}

					return true;
				});
			}
		}

		return (expressions.ToList(), literals.ToList(), types.ToList());
	}
}

/// <inheritdoc cref="SqlParserApiCorpusTests"/>
public sealed class SqlParserApiCorpusTests0(ITestOutputHelper output) : SqlParserApiCorpusTests(output, 0);

/// <inheritdoc cref="SqlParserApiCorpusTests"/>
public sealed class SqlParserApiCorpusTests1(ITestOutputHelper output) : SqlParserApiCorpusTests(output, 1);

/// <inheritdoc cref="SqlParserApiCorpusTests"/>
public sealed class SqlParserApiCorpusTests2(ITestOutputHelper output) : SqlParserApiCorpusTests(output, 2);

/// <inheritdoc cref="SqlParserApiCorpusTests"/>
public sealed class SqlParserApiCorpusTests3(ITestOutputHelper output) : SqlParserApiCorpusTests(output, 3);

/// <inheritdoc cref="SqlParserApiCorpusTests"/>
public sealed class SqlParserApiCorpusTests4(ITestOutputHelper output) : SqlParserApiCorpusTests(output, 4);

/// <inheritdoc cref="SqlParserApiCorpusTests"/>
public sealed class SqlParserApiCorpusTests5(ITestOutputHelper output) : SqlParserApiCorpusTests(output, 5);

/// <inheritdoc cref="SqlParserApiCorpusTests"/>
public sealed class SqlParserApiCorpusTests6(ITestOutputHelper output) : SqlParserApiCorpusTests(output, 6);

/// <inheritdoc cref="SqlParserApiCorpusTests"/>
public sealed class SqlParserApiCorpusTests7(ITestOutputHelper output) : SqlParserApiCorpusTests(output, 7);
