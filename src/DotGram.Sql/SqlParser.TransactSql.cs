using System;

using DotGram.Sql.TransactSql;

using Ast     = DotGram.Sql.Ast;
using Located = DotGram.Sql.TransactSql.TransactSqlParser.Located;

namespace DotGram.Sql;

// T-SQL at one level, read through TransactSqlParser's located door whether or not it locates: whether it does is the
// reading's own flag (Build.Over), and its limits are this instance's, handed into each call by the generated forms
// that take them. Each entry chooses the level's publication by a switch over the level this instance was made for:
// one jump, no delegate to call through and none to allocate. A value and a data type read alike at every level.
sealed class TransactSqlDialectParser : SqlParserCore, ITransactSqlParser
{
	readonly TransactSqlVersion _version;

	readonly bool _locate;

	readonly TransactSqlParser.ParserLimits _limits;

	/// <summary>How a batch of a script is read at this level: made once, so that a script allocates no delegate.</summary>
	readonly Func<ScriptBatch, TransactSqlParser.Match<Ast.Statement[]>> _batch;

	readonly Func<string, int, int, TransactSqlParser.Match<Ast.Statement[]>> _window;

	readonly Func<string, TransactSqlParser.Match<Ast.Statement[]>> _whole;

	/// <summary>T-SQL at <paramref name="version"/>, a level and never <see cref="TransactSqlVersion.Latest"/>, read as <paramref name="options"/> say.</summary>
	internal TransactSqlDialectParser(TransactSqlVersion version, SqlParserOptions options)
		: base(options)
	{
		_version = version;
		_locate  = options.Locations;
		_limits  = options.Limits.MaxExtraStacks == 0
			? TransactSqlParser.ParserLimits.Default
			: TransactSqlParser.ParserLimits.Default.WithMaxExtraStacks(options.Limits.MaxExtraStacks);
		_window  = CarriedSql;
		_whole   = CarriedSql;
		_batch   = CarriedBatch;
	}

	public override SqlDialect Dialect => SqlDialect.TransactSql;

	public TransactSqlVersion Version => _version;

	protected override Enum VersionValue => _version;

	// ── Script ───────────────────────────────────────────────────────────────

	/// <remarks>
	/// A window is cut as a script of its own, and answers in the text's positions, as every batch of it does.
	/// </remarks>
	internal override SqlMatch<Ast.Batch[]> WindowScript(string text, int at, int length, ScriptOptions? script)
	{
		return Answer(TransactSqlParser.Script(text, at, length, script, _batch));
	}

	internal override SqlMatch<Ast.Batch[]> WholeScript(string text, ScriptOptions? script)
	{
		return Answer(TransactSqlParser.Script(text, 0, text.Length, script, _batch));
	}

	internal override SqlMatch<Ast.Statement[]> ReadBatch(ScriptBatch batch)
	{
		return Answer(CarriedBatch(batch));
	}

	TransactSqlParser.Match<Ast.Statement[]> CarriedBatch(ScriptBatch batch)
	{
		return TransactSqlParser.Batch(batch, _window, _whole);
	}

	// ── Sql, Statement, SearchCondition, Expression: at this level ──────────

	internal override SqlMatch<Ast.Statement[]> WindowSql(string text, int at, int length)
	{
		return Answer(CarriedSql(text, at, length));
	}

	internal override SqlMatch<Ast.Statement[]> WholeSql(string text)
	{
		return Answer(CarriedSql(text));
	}

	/// <summary>A window of statements at this level, as the static entries hand it back: what a script's batch is read by.</summary>
	TransactSqlParser.Match<Ast.Statement[]> CarriedSql(string text, int at, int length)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxSql100(_limits, text, at, length),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxSql110(_limits, text, at, length),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxSql120(_limits, text, at, length),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxSql130(_limits, text, at, length),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxSql140(_limits, text, at, length),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxSql150(_limits, text, at, length),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxSql160(_limits, text, at, length),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxSql170(_limits, text, at, length),
		};

		return TransactSqlParser.Carried(read, _locate);
	}

	/// <summary>A whole text of statements at this level, as the static entries hand it back.</summary>
	TransactSqlParser.Match<Ast.Statement[]> CarriedSql(string text)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxSql100(_limits, text),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxSql110(_limits, text),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxSql120(_limits, text),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxSql130(_limits, text),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxSql140(_limits, text),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxSql150(_limits, text),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxSql160(_limits, text),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxSql170(_limits, text),
		};

		return TransactSqlParser.Carried(read, _locate);
	}

	internal override bool WholeSql(string text, out Ast.Statement[] value)
	{
		using var reading = Build.Over(text, _locate);

		Build.Statement[] old;

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxSql100(_limits, text, out old),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxSql110(_limits, text, out old),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxSql120(_limits, text, out old),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxSql130(_limits, text, out old),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxSql140(_limits, text, out old),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxSql150(_limits, text, out old),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxSql160(_limits, text, out old),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxSql170(_limits, text, out old),
		};

		return TransactSqlParser.Carried(read, old, _locate, out value);
	}

	internal override SqlMatch<Ast.Statement> WindowStatement(string text, int at, int length)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxStatement100(_limits, text, at, length),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxStatement110(_limits, text, at, length),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxStatement120(_limits, text, at, length),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxStatement130(_limits, text, at, length),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxStatement140(_limits, text, at, length),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxStatement150(_limits, text, at, length),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxStatement160(_limits, text, at, length),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxStatement170(_limits, text, at, length),
		};

		return Answer(TransactSqlParser.Carried(read, _locate));
	}

	internal override SqlMatch<Ast.Statement> WholeStatement(string text)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxStatement100(_limits, text),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxStatement110(_limits, text),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxStatement120(_limits, text),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxStatement130(_limits, text),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxStatement140(_limits, text),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxStatement150(_limits, text),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxStatement160(_limits, text),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxStatement170(_limits, text),
		};

		return Answer(TransactSqlParser.Carried(read, _locate));
	}

	internal override bool WholeStatement(string text, out Ast.Statement value)
	{
		using var reading = Build.Over(text, _locate);

		Build.Statement old;

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxStatement100(_limits, text, out old),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxStatement110(_limits, text, out old),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxStatement120(_limits, text, out old),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxStatement130(_limits, text, out old),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxStatement140(_limits, text, out old),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxStatement150(_limits, text, out old),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxStatement160(_limits, text, out old),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxStatement170(_limits, text, out old),
		};

		return TransactSqlParser.Carried(read, old, _locate, out value);
	}

	internal override SqlMatch<Ast.Expression> WindowSearchCondition(string text, int at, int length)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition100(_limits, text, at, length),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition110(_limits, text, at, length),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition120(_limits, text, at, length),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition130(_limits, text, at, length),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition140(_limits, text, at, length),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition150(_limits, text, at, length),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition160(_limits, text, at, length),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition170(_limits, text, at, length),
		};

		return Answer(TransactSqlParser.Carried(read, _locate));
	}

	internal override SqlMatch<Ast.Expression> WholeSearchCondition(string text)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition100(_limits, text),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition110(_limits, text),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition120(_limits, text),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition130(_limits, text),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition140(_limits, text),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition150(_limits, text),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition160(_limits, text),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition170(_limits, text),
		};

		return Answer(TransactSqlParser.Carried(read, _locate));
	}

	internal override bool WholeSearchCondition(string text, out Ast.Expression value)
	{
		using var reading = Build.Over(text, _locate);

		Ast.Expression old;

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition100(_limits, text, out old),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition110(_limits, text, out old),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition120(_limits, text, out old),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition130(_limits, text, out old),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition140(_limits, text, out old),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition150(_limits, text, out old),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition160(_limits, text, out old),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition170(_limits, text, out old),
		};

		return TransactSqlParser.Carried(read, old, _locate, out value);
	}

	internal override SqlMatch<Ast.Expression> WindowExpression(string text, int at, int length)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxExpression100(_limits, text, at, length),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxExpression110(_limits, text, at, length),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxExpression120(_limits, text, at, length),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxExpression130(_limits, text, at, length),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxExpression140(_limits, text, at, length),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxExpression150(_limits, text, at, length),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxExpression160(_limits, text, at, length),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxExpression170(_limits, text, at, length),
		};

		return Answer(TransactSqlParser.Carried(read, _locate));
	}

	internal override SqlMatch<Ast.Expression> WholeExpression(string text)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxExpression100(_limits, text),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxExpression110(_limits, text),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxExpression120(_limits, text),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxExpression130(_limits, text),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxExpression140(_limits, text),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxExpression150(_limits, text),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxExpression160(_limits, text),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxExpression170(_limits, text),
		};

		return Answer(TransactSqlParser.Carried(read, _locate));
	}

	internal override bool WholeExpression(string text, out Ast.Expression value)
	{
		using var reading = Build.Over(text, _locate);

		Ast.Expression old;

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxExpression100(_limits, text, out old),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxExpression110(_limits, text, out old),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxExpression120(_limits, text, out old),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxExpression130(_limits, text, out old),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxExpression140(_limits, text, out old),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxExpression150(_limits, text, out old),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxExpression160(_limits, text, out old),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxExpression170(_limits, text, out old),
		};

		return TransactSqlParser.Carried(read, old, _locate, out value);
	}

	// ── From a position, as the static positional entries read: tokens as the whole text has them ──

	internal override SqlMatch<Ast.Statement[]> FromSql(string text, int at)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxSql100(_limits, text, at),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxSql110(_limits, text, at),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxSql120(_limits, text, at),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxSql130(_limits, text, at),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxSql140(_limits, text, at),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxSql150(_limits, text, at),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxSql160(_limits, text, at),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxSql170(_limits, text, at),
		};

		return Answer(TransactSqlParser.Carried(read, _locate));
	}

	internal override SqlMatch<Ast.Statement> FromStatement(string text, int at)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxStatement100(_limits, text, at),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxStatement110(_limits, text, at),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxStatement120(_limits, text, at),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxStatement130(_limits, text, at),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxStatement140(_limits, text, at),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxStatement150(_limits, text, at),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxStatement160(_limits, text, at),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxStatement170(_limits, text, at),
		};

		return Answer(TransactSqlParser.Carried(read, _locate));
	}

	internal override SqlMatch<Ast.Expression> FromSearchCondition(string text, int at)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition100(_limits, text, at),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition110(_limits, text, at),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition120(_limits, text, at),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition130(_limits, text, at),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition140(_limits, text, at),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition150(_limits, text, at),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition160(_limits, text, at),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxSearchCondition170(_limits, text, at),
		};

		return Answer(TransactSqlParser.Carried(read, _locate));
	}

	internal override SqlMatch<Ast.Expression> FromExpression(string text, int at)
	{
		using var reading = Build.Over(text, _locate);

		var read = _version switch
		{
			TransactSqlVersion.Sql2008 => Located.LimitedTry_DotGram_ParseSyntaxExpression100(_limits, text, at),
			TransactSqlVersion.Sql2012 => Located.LimitedTry_DotGram_ParseSyntaxExpression110(_limits, text, at),
			TransactSqlVersion.Sql2014 => Located.LimitedTry_DotGram_ParseSyntaxExpression120(_limits, text, at),
			TransactSqlVersion.Sql2016 => Located.LimitedTry_DotGram_ParseSyntaxExpression130(_limits, text, at),
			TransactSqlVersion.Sql2017 => Located.LimitedTry_DotGram_ParseSyntaxExpression140(_limits, text, at),
			TransactSqlVersion.Sql2019 => Located.LimitedTry_DotGram_ParseSyntaxExpression150(_limits, text, at),
			TransactSqlVersion.Sql2022 => Located.LimitedTry_DotGram_ParseSyntaxExpression160(_limits, text, at),
			_                          => Located.LimitedTry_DotGram_ParseSyntaxExpression170(_limits, text, at),
		};

		return Answer(TransactSqlParser.Carried(read, _locate));
	}

	internal override SqlMatch<Ast.LiteralValue> FromValue(string text, int at)
	{
		using var reading = Build.Over(text, _locate);

		return Answer(Located.LimitedTry_DotGram_ParseSyntaxValue(_limits, text, at));
	}

	internal override SqlMatch<Ast.DataType> FromDataType(string text, int at)
	{
		using var reading = Build.Over(text, _locate);

		return Answer(Located.LimitedTry_DotGram_ParseSyntaxDataType(_limits, text, at));
	}

	// ── Value, DataType: every level alike ───────────────────────────────────

	internal override SqlMatch<Ast.LiteralValue> WindowValue(string text, int at, int length)
	{
		using var reading = Build.Over(text, _locate);

		return Answer(Located.LimitedTry_DotGram_ParseSyntaxValue(_limits, text, at, length));
	}

	internal override SqlMatch<Ast.LiteralValue> WholeValue(string text)
	{
		using var reading = Build.Over(text, _locate);

		return Answer(Located.LimitedTry_DotGram_ParseSyntaxValue(_limits, text));
	}

	internal override bool WholeValue(string text, out Ast.LiteralValue value)
	{
		using var reading = Build.Over(text, _locate);

		return Located.LimitedTry_DotGram_ParseSyntaxValue(_limits, text, out value);
	}

	internal override SqlMatch<Ast.DataType> WindowDataType(string text, int at, int length)
	{
		using var reading = Build.Over(text, _locate);

		return Answer(Located.LimitedTry_DotGram_ParseSyntaxDataType(_limits, text, at, length));
	}

	internal override SqlMatch<Ast.DataType> WholeDataType(string text)
	{
		using var reading = Build.Over(text, _locate);

		return Answer(Located.LimitedTry_DotGram_ParseSyntaxDataType(_limits, text));
	}

	internal override bool WholeDataType(string text, out Ast.DataType value)
	{
		using var reading = Build.Over(text, _locate);

		return Located.LimitedTry_DotGram_ParseSyntaxDataType(_limits, text, out value);
	}

	// ── The answer ───────────────────────────────────────────────────────────

	/// <summary>
	/// A reading's answer as the gateway gives it: a refusal holds what the reading held, and builds no text.
	/// </summary>
	static SqlMatch<T> Answer<T>(TransactSqlParser.Match<T> read)
	{
		if (read.IsSuccess)
			return SqlMatch<T>.Matched(read.Value, (int)read.Position, read.Length, (int)read.ReadingEnd);

		return SqlMatch<T>.Refused(Outcome(read.Outcome), (int)read.Position, read.Held_DotGram());
	}

	/// <summary>The generated parser's outcome by its name: the two enums need not number their members alike.</summary>
	internal static SqlOutcome Outcome(TransactSqlParser.Outcome outcome)
	{
		switch (outcome)
		{
			case TransactSqlParser.Outcome.Success: return SqlOutcome.Success;
			case TransactSqlParser.Outcome.NoMatch: return SqlOutcome.NoMatch;
			case TransactSqlParser.Outcome.Starved: return SqlOutcome.Starved;
			default:                                throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null);
		}
	}
}
