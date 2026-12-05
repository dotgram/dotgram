using System;

using DotGram.Sql.Ast;
using DotGram.Sql.PostgreSql;

namespace DotGram.Sql;

// PostgreSQL, through PostgreSqlParser's publications with this instance's limits handed into each call: the located
// door where the options ask for locations, the plain one otherwise. A search condition is an expression: the
// language does not tell the two apart.
sealed class PostgreSqlDialectParser : SqlParserCore, IPostgreSqlParser
{
	readonly bool _locate;

	readonly PostgreSqlParser.ParserLimits _limits;

	internal PostgreSqlDialectParser(SqlParserOptions options)
		: base(options)
	{
		_locate = options.Locations;
		_limits = options.Limits.MaxExtraStacks == 0
			? PostgreSqlParser.ParserLimits.Default
			: PostgreSqlParser.ParserLimits.Default.WithMaxExtraStacks(options.Limits.MaxExtraStacks);
	}

	public override SqlDialect Dialect => SqlDialect.PostgreSql;

	public PostgreSqlVersion Version => PostgreSqlVersion.Latest;

	protected override Enum VersionValue => PostgreSqlVersion.Latest;

	// ── Script: plain SQL, one batch ─────────────────────────────────────────

	internal override SqlMatch<Batch[]> WindowScript(string text, int at, int length, ScriptOptions? script)
	{
		return PlainScript(this, text, at, length, script);
	}

	internal override SqlMatch<Batch[]> WholeScript(string text, ScriptOptions? script)
	{
		return PlainScript(this, text, 0, text.Length, script);
	}

	internal override SqlMatch<Statement[]> ReadBatch(ScriptBatch batch)
	{
		return PlainBatch(this, batch);
	}

	// ── The entries ──────────────────────────────────────────────────────────

	internal override SqlMatch<Statement[]> WindowSql(string text, int at, int length)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseSql(_limits, text, at, length)
			: PostgreSqlParser.LimitedTry_DotGram_ParseSql(_limits, text, at, length));
	}

	internal override SqlMatch<Statement[]> WholeSql(string text)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseSql(_limits, text)
			: PostgreSqlParser.LimitedTry_DotGram_ParseSql(_limits, text));
	}

	internal override bool WholeSql(string text, out Statement[] value)
	{
		return _locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseSql(_limits, text, out value)
			: PostgreSqlParser.LimitedTry_DotGram_ParseSql(_limits, text, out value);
	}

	internal override SqlMatch<Statement> WindowStatement(string text, int at, int length)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseStatement(_limits, text, at, length)
			: PostgreSqlParser.LimitedTry_DotGram_ParseStatement(_limits, text, at, length));
	}

	internal override SqlMatch<Statement> WholeStatement(string text)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseStatement(_limits, text)
			: PostgreSqlParser.LimitedTry_DotGram_ParseStatement(_limits, text));
	}

	internal override bool WholeStatement(string text, out Statement value)
	{
		return _locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseStatement(_limits, text, out value)
			: PostgreSqlParser.LimitedTry_DotGram_ParseStatement(_limits, text, out value);
	}

	internal override SqlMatch<Expression> WindowSearchCondition(string text, int at, int length)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseSearchCondition(_limits, text, at, length)
			: PostgreSqlParser.LimitedTry_DotGram_ParseSearchCondition(_limits, text, at, length));
	}

	internal override SqlMatch<Expression> WholeSearchCondition(string text)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseSearchCondition(_limits, text)
			: PostgreSqlParser.LimitedTry_DotGram_ParseSearchCondition(_limits, text));
	}

	internal override bool WholeSearchCondition(string text, out Expression value)
	{
		return _locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseSearchCondition(_limits, text, out value)
			: PostgreSqlParser.LimitedTry_DotGram_ParseSearchCondition(_limits, text, out value);
	}

	internal override SqlMatch<Expression> WindowExpression(string text, int at, int length)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseExpression(_limits, text, at, length)
			: PostgreSqlParser.LimitedTry_DotGram_ParseExpression(_limits, text, at, length));
	}

	internal override SqlMatch<Expression> WholeExpression(string text)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseExpression(_limits, text)
			: PostgreSqlParser.LimitedTry_DotGram_ParseExpression(_limits, text));
	}

	internal override bool WholeExpression(string text, out Expression value)
	{
		return _locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseExpression(_limits, text, out value)
			: PostgreSqlParser.LimitedTry_DotGram_ParseExpression(_limits, text, out value);
	}

	internal override SqlMatch<LiteralValue> WindowValue(string text, int at, int length)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseValue(_limits, text, at, length)
			: PostgreSqlParser.LimitedTry_DotGram_ParseValue(_limits, text, at, length));
	}

	internal override SqlMatch<LiteralValue> WholeValue(string text)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseValue(_limits, text)
			: PostgreSqlParser.LimitedTry_DotGram_ParseValue(_limits, text));
	}

	internal override bool WholeValue(string text, out LiteralValue value)
	{
		return _locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseValue(_limits, text, out value)
			: PostgreSqlParser.LimitedTry_DotGram_ParseValue(_limits, text, out value);
	}

	internal override SqlMatch<DataType> WindowDataType(string text, int at, int length)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseDataType(_limits, text, at, length)
			: PostgreSqlParser.LimitedTry_DotGram_ParseDataType(_limits, text, at, length));
	}

	internal override SqlMatch<DataType> WholeDataType(string text)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseDataType(_limits, text)
			: PostgreSqlParser.LimitedTry_DotGram_ParseDataType(_limits, text));
	}

	internal override bool WholeDataType(string text, out DataType value)
	{
		return _locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseDataType(_limits, text, out value)
			: PostgreSqlParser.LimitedTry_DotGram_ParseDataType(_limits, text, out value);
	}

	// ── From a position, as the static positional entries read ──────────────

	internal override SqlMatch<Statement[]> FromSql(string text, int at)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseSql(_limits, text, at)
			: PostgreSqlParser.LimitedTry_DotGram_ParseSql(_limits, text, at));
	}

	internal override SqlMatch<Statement> FromStatement(string text, int at)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseStatement(_limits, text, at)
			: PostgreSqlParser.LimitedTry_DotGram_ParseStatement(_limits, text, at));
	}

	internal override SqlMatch<Expression> FromSearchCondition(string text, int at)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseSearchCondition(_limits, text, at)
			: PostgreSqlParser.LimitedTry_DotGram_ParseSearchCondition(_limits, text, at));
	}

	internal override SqlMatch<Expression> FromExpression(string text, int at)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseExpression(_limits, text, at)
			: PostgreSqlParser.LimitedTry_DotGram_ParseExpression(_limits, text, at));
	}

	internal override SqlMatch<LiteralValue> FromValue(string text, int at)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseValue(_limits, text, at)
			: PostgreSqlParser.LimitedTry_DotGram_ParseValue(_limits, text, at));
	}

	internal override SqlMatch<DataType> FromDataType(string text, int at)
	{
		return Answer(_locate
			? PostgreSqlParser.Located.LimitedTry_DotGram_ParseDataType(_limits, text, at)
			: PostgreSqlParser.LimitedTry_DotGram_ParseDataType(_limits, text, at));
	}

	// ── The answer ───────────────────────────────────────────────────────────

	/// <summary>
	/// A reading's answer as the gateway gives it: a refusal holds what the reading held, and builds no text. Where the
	/// reading ended is not tracked by this grammar's readings, and is not reckoned here.
	/// </summary>
	static SqlMatch<T> Answer<T>(PostgreSqlParser.Match<T> read)
	{
		if (read.IsSuccess)
			return SqlMatch<T>.Matched(read.Value, (int)read.Position, read.Length, -1);

		return SqlMatch<T>.Refused(Outcome(read.Outcome), (int)read.Position, read.Held_DotGram());
	}

	/// <summary>The generated parser's outcome by its name: the two enums need not number their members alike.</summary>
	internal static SqlOutcome Outcome(PostgreSqlParser.Outcome outcome)
	{
		switch (outcome)
		{
			case PostgreSqlParser.Outcome.Success: return SqlOutcome.Success;
			case PostgreSqlParser.Outcome.NoMatch: return SqlOutcome.NoMatch;
			case PostgreSqlParser.Outcome.Starved: return SqlOutcome.Starved;
			default:                               throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null);
		}
	}
}
