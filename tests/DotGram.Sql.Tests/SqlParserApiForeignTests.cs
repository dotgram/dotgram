using System;
using System.Collections.Generic;

using DotGram.Sql.Ast;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// An <see cref="ISqlParser"/> written outside DotGram.Sql — here a decorator that logs every call and hands it to one
/// of the package's parsers — reads every form as the parser it wraps: the whole forms through its whole members, the
/// window and positional forms through its window, and a batch of a cut script through both.
/// </summary>
public sealed class SqlParserApiForeignTests
{
	const string Text = "SELECT a FROM t WHERE b = 1 )";

	/// <summary>
	/// Each entry's whole text with a word left over after the value, so a reading that read only a window would read
	/// it and stop short; and the same value with only spacing and a comment after it.
	/// </summary>
	public static TheoryData<string, string, string, string> Entries()
	{
		var data = new TheoryData<string, string, string, string>();

		foreach (var dialect in new[] { "TransactSql", "StandardSql", "Sql92", "PostgreSql" })
		{
			data.Add(dialect, "Script",          "SELECT a FROM t )", "SELECT a FROM t -- c\n");
			data.Add(dialect, "Sql",             "SELECT a FROM t )", "SELECT a FROM t /* c */ ");
			data.Add(dialect, "Statement",       "SELECT a FROM t )", "SELECT a FROM t /* c */ ");
			data.Add(dialect, "SearchCondition", "b = 1 )",           "b = 1 /* c */ ");
			data.Add(dialect, "Expression",      "b + 1 )",           "b + 1 /* c */ ");
			data.Add(dialect, "Value",           "1 )",               "1 /* c */ ");
			data.Add(dialect, "DataType",        "int )",             "int /* c */ ");
		}

		return data;
	}

	/// <summary>
	/// A whole form called on the decorator reaches its whole member and answers as the parser wrapped: a word left over
	/// is refused where it stands, in every form, and spacing and a comment after the value are read.
	/// </summary>
	[Theory]
	[MemberData(nameof(Entries))]
	public void A_decorator_reads_the_whole_text_as_the_parser_it_wraps(string dialect, string entry, string refused, string read)
	{
		var inner  = Inner(dialect);
		var parser = new Logging(inner);

		var bare      = Whole(inner, entry, refused);
		var decorated = Whole(parser, entry, refused);

		Assert.False(bare.IsSuccess);
		Alike(bare, decorated);
		Assert.Equal(["TryParse" + entry + "(text)"], parser.Calls);

		var thrown = Assert.Throws<SqlParseException>(() => Parse(parser, entry, refused));

		Assert.Equal(bare.Position, thrown.Position);
		Assert.False(Answered(parser, entry, refused, out _));

		Assert.True(Whole(inner, entry, read).IsSuccess);
		Alike(Whole(inner, entry, read), Whole(parser, entry, read));
		Assert.True(Answered(inner, entry, read, out var expected));
		Assert.True(Answered(parser, entry, read, out var actual));
		Assert.Equal(expected, actual);
	}

	/// <summary>The case that read a window as the whole text: the word left over is refused where it stands.</summary>
	[Theory]
	[InlineData("TransactSql")]
	[InlineData("StandardSql")]
	[InlineData("Sql92")]
	[InlineData("PostgreSql")]
	public void A_word_left_over_is_refused_through_a_decorator(string dialect)
	{
		var parser = new Logging(Inner(dialect));

		var thrown = Assert.Throws<SqlParseException>(() => parser.ParseSql("SELECT a FROM t )"));

		Assert.Equal(16, thrown.Position);
	}

	/// <summary>A batch of a cut script reads through the decorator's window and whole members as on the parser wrapped.</summary>
	[Theory]
	[InlineData("TransactSql", "SELECT a FROM t\nGO\nSELECT b FROM u -- c\n")]
	[InlineData("TransactSql", "SELECT a FROM t\nGO\nSELECT b FROM u )\n")]
	[InlineData("StandardSql", "SELECT a FROM t\nGO\nSELECT b FROM u -- c\n")]
	[InlineData("StandardSql", "SELECT a FROM t\nGO\nSELECT b FROM u )\n")]
	[InlineData("Sql92", "SELECT a FROM t\nGO\nSELECT b FROM u -- c\n")]
	[InlineData("Sql92", "SELECT a FROM t\nGO\nSELECT b FROM u )\n")]
	[InlineData("PostgreSql", "SELECT a FROM t\nGO\nSELECT b FROM u -- c\n")]
	[InlineData("PostgreSql", "SELECT a FROM t\nGO\nSELECT b FROM u )\n")]
	public void A_decorator_reads_a_batch_as_the_parser_it_wraps(string dialect, string script)
	{
		var inner  = Inner(dialect);
		var parser = new Logging(inner);

		foreach (var batch in SqlScript.Read(script).Batches)
			Alike(inner.TryParseSql(batch), parser.TryParseSql(batch));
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
		var parser = new Logging(inner);
		var text   = "xx " + Text;

		Alike(inner.TryParseScript(text, 3), parser.TryParseScript(text, 3));
		Alike(inner.TryParseSql(text, 3), parser.TryParseSql(text, 3));
		Alike(inner.TryParseStatement(text, 3), parser.TryParseStatement(text, 3));
		Alike(inner.TryParseStatement(text, 3, 15), parser.TryParseStatement(text, 3, 15));
		Alike(inner.TryParseSearchCondition(text, 25), parser.TryParseSearchCondition(text, 25));
		Alike(inner.TryParseExpression(text, 25), parser.TryParseExpression(text, 25));
		Alike(inner.TryParseDataType("x int", 2), parser.TryParseDataType("x int", 2));
		Alike(inner.TryParseValue(text, 29), parser.TryParseValue(text, 29));
	}

	/// <summary>
	/// Each entry's texts, which go on past every place a window of them could end: a word, a string, a comment, a list
	/// in parentheses.
	/// </summary>
	public static TheoryData<string, string> Windows()
	{
		var data = new TheoryData<string, string>();

		foreach (var dialect in new[] { "TransactSql", "StandardSql", "Sql92", "PostgreSql" })
			foreach (var entry in new[] { "Script", "Sql", "Statement", "SearchCondition", "Expression", "Value", "DataType" })
				data.Add(dialect, entry);

		return data;
	}

	static readonly Dictionary<string, string[]> Windowed = new()
	{
		["Script"]          = ["SELECT a FROM t; SELECT 'x' -- c\n", "SELECT a FROM t\nGO\nSELECT b FROM u"],
		["Sql"]             = ["SELECT a, b FROM t WHERE c = 'it''s' /* c */", "SELECT a FROM t; SELECT 2"],
		["Statement"]       = ["SELECT a FROM t WHERE b IN (1, 2)", "INSERT INTO t VALUES (1, 'x')"],
		["SearchCondition"] = ["a = 1 AND b <> 'x' OR c IS NULL", "NOT (a < 10) AND b LIKE 'a%'"],
		["Expression"]      = ["a + 1.5e3 * (b - 2)", "CASE WHEN a = 1 THEN 'x' ELSE 'y' END"],
		["Value"]           = ["'it''s'", "12.5", "1e10"],
		["DataType"]        = ["varchar(10)", "numeric(5, 2)", "int"],
	};

	/// <summary>
	/// A window reads nothing past its end, wherever the end falls: every entry, from where the value begins after a word
	/// of its own, with the rest of the value and a stray tail after the window. The whole value in its window is the
	/// value the whole form reads of the value alone where that one reads it; any other window is refused at most at its
	/// end, or reads what fits in it, as a window may stop short of its end. On the package's parser and through a
	/// decorator of it, which answers the same.
	/// </summary>
	[Theory]
	[MemberData(nameof(Windows))]
	public void Every_entry_reads_only_its_window(string dialect, string entry)
	{
		var inner    = Inner(dialect);
		var parser   = new Logging(inner);
		var compared = 0;
		var wrong    = new List<string>();

		foreach (var value in Windowed[entry])
		{
			var text  = "xx " + value + " )";
			var alone = Whole(inner, entry, value);

			for (var length = 0; length <= value.Length; length++)
			{
				var window    = Window(inner, entry, text, 3, length);
				var decorated = Window(parser, entry, text, 3, length);
				var what      = $"{dialect} {entry} '{value[..length]}' of '{text}' at 3";

				if (!Same(window, decorated))
					wrong.Add($"{what}: {Said(window)}, through the decorator {Said(decorated)}");

				if (length == value.Length && alone.IsSuccess)
				{
					if (!Same(alone with { Position = 3 }, window))
						wrong.Add($"{what}: {Said(window)}, alone {Said(alone)}");
				}
				else if (window.IsSuccess ? window.Position != 3 || window.Length > length : window.Position > 3 + length)
				{
					wrong.Add($"{what}: {Said(window)}, past the window");
				}

				compared++;
			}
		}

		Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(20)));
		Assert.True(compared > 10, $"{compared} windows compared");
	}

	static bool Same(Answer expected, Answer actual)
	{
		return expected.Outcome == actual.Outcome && expected.Position == actual.Position && expected.Length == actual.Length &&
			expected.Error == actual.Error && Equal(expected.Value, actual.Value);
	}

	/// <summary>Two values as the tree holds them equal, a sequence item by item.</summary>
	static bool Equal(object? expected, object? actual)
	{
		if (expected is System.Collections.IEnumerable many and not string && actual is System.Collections.IEnumerable others)
			return many.Cast<object?>().SequenceEqual(others.Cast<object?>());

		return Equals(expected, actual);
	}

	static string Said(Answer answer)
	{
		return $"{answer.Outcome} at {answer.Position} for {answer.Length}: {answer.Error ?? Said(answer.Value)}";
	}

	static string Said(object? value)
	{
		return value is System.Collections.IEnumerable many and not string ? "[" + string.Join(", ", many.Cast<object?>()) + "]" : value?.ToString() ?? "null";
	}

	static Answer Window(ISqlParser parser, string entry, string text, int at, int length)
	{
		return entry switch
		{
			"Script"          => Boxed(parser.TryParseScript(text, at, length)),
			"Sql"             => Boxed(parser.TryParseSql(text, at, length)),
			"Statement"       => Boxed(parser.TryParseStatement(text, at, length)),
			"SearchCondition" => Boxed(parser.TryParseSearchCondition(text, at, length)),
			"Expression"      => Boxed(parser.TryParseExpression(text, at, length)),
			"Value"           => Boxed(parser.TryParseValue(text, at, length)),
			_                 => Boxed(parser.TryParseDataType(text, at, length)),
		};
	}

	static Answer Whole(ISqlParser parser, string entry, string text)
	{
		return entry switch
		{
			"Script"          => Boxed(parser.TryParseScript(text)),
			"Sql"             => Boxed(parser.TryParseSql(text)),
			"Statement"       => Boxed(parser.TryParseStatement(text)),
			"SearchCondition" => Boxed(parser.TryParseSearchCondition(text)),
			"Expression"      => Boxed(parser.TryParseExpression(text)),
			"Value"           => Boxed(parser.TryParseValue(text)),
			_                 => Boxed(parser.TryParseDataType(text)),
		};
	}

	static object Parse(ISqlParser parser, string entry, string text)
	{
		return entry switch
		{
			"Script"          => parser.ParseScript(text),
			"Sql"             => parser.ParseSql(text),
			"Statement"       => parser.ParseStatement(text),
			"SearchCondition" => parser.ParseSearchCondition(text),
			"Expression"      => parser.ParseExpression(text),
			"Value"           => parser.ParseValue(text),
			_                 => parser.ParseDataType(text),
		};
	}

	/// <summary>The form that answers only whether the text is read, and what was read.</summary>
	static bool Answered(ISqlParser parser, string entry, string text, out object? value)
	{
		bool read;

		switch (entry)
		{
			case "Script":
				read  = parser.TryParseScript(text, out Batch[]? batches);
				value = batches;
				break;

			case "Sql":
				read  = parser.TryParseSql(text, out Statement[]? statements);
				value = statements;
				break;

			case "Statement":
				read  = parser.TryParseStatement(text, out Statement? statement);
				value = statement;
				break;

			case "SearchCondition":
				read  = parser.TryParseSearchCondition(text, out Expression? condition);
				value = condition;
				break;

			case "Expression":
				read  = parser.TryParseExpression(text, out Expression? expression);
				value = expression;
				break;

			case "Value":
				read  = parser.TryParseValue(text, out LiteralValue? literal);
				value = literal;
				break;

			default:
				read  = parser.TryParseDataType(text, out DataType? type);
				value = type;
				break;
		}

		return read;
	}

	static Answer Boxed<T>(SqlMatch<T> match)
	{
		return new Answer(match.Outcome, match.Position, match.Length, match.Error, match.Value);
	}

	static void Alike(Answer expected, Answer actual)
	{
		Assert.Equal(expected.Outcome, actual.Outcome);
		Assert.Equal(expected.Position, actual.Position);
		Assert.Equal(expected.Length, actual.Length);
		Assert.Equal(expected.Error, actual.Error);
		Assert.Equal(expected.Value, actual.Value);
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

	/// <summary>What a whole form answered, whatever the entry reads.</summary>
	sealed record Answer(SqlOutcome Outcome, int Position, int Length, string? Error, object? Value)
	{
		public bool IsSuccess => Outcome == SqlOutcome.Success;
	}

	/// <summary>
	/// A decorator, as a user might write one to log calls: each call noted, then handed to the parser it wraps, the
	/// whole forms to its whole forms and the windows to its windows.
	/// </summary>
	sealed class Logging(ISqlParser inner) : ISqlParser
	{
		public List<string> Calls { get; } = [];

		public SqlDialect Dialect => inner.Dialect;

		public Enum Version => inner.Version;

		public SqlParserOptions Options => inner.Options;

		public SqlMatch<Batch[]> TryParseScript(string text, ScriptOptions? script = null)
		{
			Calls.Add("TryParseScript(text)");

			return inner.TryParseScript(text, script);
		}

		public SqlMatch<Batch[]> TryParseScript(string text, int at, int length, ScriptOptions? script = null)
		{
			Calls.Add("TryParseScript(text, at, length)");

			return inner.TryParseScript(text, at, length, script);
		}

		public SqlMatch<Statement[]> TryParseSql(string text)
		{
			Calls.Add("TryParseSql(text)");

			return inner.TryParseSql(text);
		}

		public SqlMatch<Statement[]> TryParseSql(string text, int at, int length)
		{
			Calls.Add("TryParseSql(text, at, length)");

			return inner.TryParseSql(text, at, length);
		}

		public SqlMatch<Statement> TryParseStatement(string text)
		{
			Calls.Add("TryParseStatement(text)");

			return inner.TryParseStatement(text);
		}

		public SqlMatch<Statement> TryParseStatement(string text, int at, int length)
		{
			Calls.Add("TryParseStatement(text, at, length)");

			return inner.TryParseStatement(text, at, length);
		}

		public SqlMatch<Expression> TryParseSearchCondition(string text)
		{
			Calls.Add("TryParseSearchCondition(text)");

			return inner.TryParseSearchCondition(text);
		}

		public SqlMatch<Expression> TryParseSearchCondition(string text, int at, int length)
		{
			Calls.Add("TryParseSearchCondition(text, at, length)");

			return inner.TryParseSearchCondition(text, at, length);
		}

		public SqlMatch<Expression> TryParseExpression(string text)
		{
			Calls.Add("TryParseExpression(text)");

			return inner.TryParseExpression(text);
		}

		public SqlMatch<Expression> TryParseExpression(string text, int at, int length)
		{
			Calls.Add("TryParseExpression(text, at, length)");

			return inner.TryParseExpression(text, at, length);
		}

		public SqlMatch<LiteralValue> TryParseValue(string text)
		{
			Calls.Add("TryParseValue(text)");

			return inner.TryParseValue(text);
		}

		public SqlMatch<LiteralValue> TryParseValue(string text, int at, int length)
		{
			Calls.Add("TryParseValue(text, at, length)");

			return inner.TryParseValue(text, at, length);
		}

		public SqlMatch<DataType> TryParseDataType(string text)
		{
			Calls.Add("TryParseDataType(text)");

			return inner.TryParseDataType(text);
		}

		public SqlMatch<DataType> TryParseDataType(string text, int at, int length)
		{
			Calls.Add("TryParseDataType(text, at, length)");

			return inner.TryParseDataType(text, at, length);
		}
	}
}
