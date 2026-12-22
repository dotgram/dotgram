using System;

using DotGram.Sql.Ast;

namespace DotGram.Sql;

/// <summary>
/// A parser of one dialect of SQL at one version: the same seven entries in every dialect, each building the common
/// tree (<c>DotGram.Sql.Ast</c>). Made by <see cref="SqlParser"/>; immutable, and safe to share between threads.
/// </summary>
/// <remarks>
/// <para>
/// Each entry has two forms here, the whole text and a window of a text; the others — from a position, answering only
/// whether it is read, and throwing — are the extension methods of <see cref="SqlParserExtensions"/>, which read
/// through these two.
/// </para>
/// <para>
/// The whole text is read to its end, spacing and comments after the value included, or refused where the reading
/// stops.
/// </para>
/// <para>
/// A window is read from its start and need not be read to its end: <see cref="SqlMatch{T}.Length"/> says how much of
/// it the value was read from. A refusal is answered, not thrown, but for a text nested deeper than the parser's
/// <see cref="SqlParserLimits"/> allow, which throws <see cref="InsufficientExecutionStackException"/>; an exception
/// thrown by code the reading calls passes through.
/// </para>
/// <para>
/// The names are the same in every dialect, and what an entry reads is the dialect's own: each entry's table says
/// what it reads where.
/// </para>
/// <para>
/// A type written outside DotGram.Sql may implement it — a decorator that logs, or a stand-in for a test — and hands
/// each form to what it wraps: the extension methods then read as they read on the parser wrapped. Members may be added
/// in a minor release before 1.0, and a member added breaks every such type until it implements it.
/// </para>
/// </remarks>
internal interface ISqlParser
{
	/// <summary>
	/// The dialect this parser reads.
	/// </summary>
	SqlDialect Dialect { get; }

	/// <summary>
	/// The version this parser reads: a value of the dialect's version enum, the one it stands for where the parser was
	/// asked for <c>Latest</c>.
	/// </summary>
	Enum Version { get; }

	/// <summary>
	/// How this parser reads.
	/// </summary>
	SqlParserOptions Options { get; }

	// Both forms of a script take what it is given last, optional: a call that leaves it out picks the form by the
	// arguments it does pass, so what the rule guards against, an optional parameter added later to an overload that
	// shipped, cannot happen between forms declared together.
#pragma warning disable RS0026

	/// <summary>
	/// Reads the whole text as a script, as a client sends it.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <param name="script">What the script is given: its name, variables and the files it may include; for T-SQL.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <remarks>What each dialect reads: <see cref="TryParseScript(string, int, int, ScriptOptions)"/>.</remarks>
	SqlMatch<Batch[]> TryParseScript(string text, ScriptOptions? script = null);

	/// <summary>
	/// Reads a script, as a client sends it: batches, each a text of statements.
	/// </summary>
	/// <param name="text">The text the window is in.</param>
	/// <param name="at">Where the window begins.</param>
	/// <param name="length">How long the window is.</param>
	/// <param name="script">What the script is given: its name, variables and the files it may include; for T-SQL.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException">The window is not inside the text.</exception>
	/// <remarks>
	/// The whole window is read, or a refusal says where it stops.
	/// <list type="table">
	/// <listheader><term>Dialect</term><description>Reads</description></listheader>
	/// <item><term>T-SQL</term><description>A sqlcmd script: <c>GO</c> lines, <c>:setvar</c>, <c>:r</c>, <c>$(name)</c>, cut as <see cref="SqlScript.Read"/> cuts it; each batch read as <see cref="TryParseSql(string, int, int)"/> reads it, at this parser's level.</description></item>
	/// <item><term>Standard, PostgreSQL</term><description>Plain SQL, sent in one go: one batch of what <see cref="TryParseSql(string, int, int)"/> reads. An empty text is no batch; spacing or a comment alone is one batch of no statements.</description></item>
	/// </list>
	/// Positions are offsets into <paramref name="text"/>; in a T-SQL batch where a variable was substituted, its
	/// <see cref="Batch.Source"/> maps them back. A window that is not the whole text is cut as a script of its own,
	/// and still answers in <paramref name="text"/>'s positions: the batches, their spans and their
	/// <see cref="Batch.Source"/> are windows of <paramref name="text"/>.
	/// </remarks>
	SqlMatch<Batch[]> TryParseScript(string text, int at, int length, ScriptOptions? script = null);

#pragma warning restore RS0026

	/// <summary>
	/// Reads the whole text as a text of statements.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <remarks>What each dialect reads: <see cref="TryParseSql(string, int, int)"/>.</remarks>
	SqlMatch<Statement[]> TryParseSql(string text);

	/// <summary>
	/// Reads a text of statements: what a program sends the server in one call.
	/// </summary>
	/// <param name="text">The text the window is in.</param>
	/// <param name="at">Where the window begins.</param>
	/// <param name="length">How long the window is.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException">The window is not inside the text.</exception>
	/// <remarks>
	/// <list type="table">
	/// <listheader><term>Dialect</term><description>Reads</description></listheader>
	/// <item><term>T-SQL</term><description>A batch, as the server reads it at this parser's level: a <c>GO</c> there is a word.</description></item>
	/// <item><term>SQL:2023</term><description>Statements separated by semicolons.</description></item>
	/// <item><term>SQL-92</term><description>Direct <c>SELECT</c>s separated by semicolons.</description></item>
	/// <item><term>PostgreSQL</term><description>Statements separated by semicolons, as the server reads a simple query.</description></item>
	/// </list>
	/// </remarks>
	SqlMatch<Statement[]> TryParseSql(string text, int at, int length);

	/// <summary>
	/// Reads the whole text as one statement.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <remarks>What each dialect reads: <see cref="TryParseStatement(string, int, int)"/>.</remarks>
	SqlMatch<Statement> TryParseStatement(string text);

	/// <summary>
	/// Reads one statement.
	/// </summary>
	/// <param name="text">The text the window is in.</param>
	/// <param name="at">Where the window begins.</param>
	/// <param name="length">How long the window is.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException">The window is not inside the text.</exception>
	/// <remarks>
	/// <list type="table">
	/// <listheader><term>Dialect</term><description>Reads</description></listheader>
	/// <item><term>T-SQL</term><description>A statement of any kind at this parser's level, with the semicolons after it.</description></item>
	/// <item><term>SQL:2023</term><description>A statement of any kind.</description></item>
	/// <item><term>SQL-92</term><description>A direct <c>SELECT</c> only: the grammar reads queries.</description></item>
	/// <item><term>PostgreSQL</term><description>A statement of any kind, with an optional semicolon.</description></item>
	/// </list>
	/// </remarks>
	SqlMatch<Statement> TryParseStatement(string text, int at, int length);

	/// <summary>
	/// Reads the whole text as a search condition.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <remarks>What each dialect reads: <see cref="TryParseSearchCondition(string, int, int)"/>.</remarks>
	SqlMatch<Expression> TryParseSearchCondition(string text);

	/// <summary>
	/// Reads a search condition: what stands after <c>WHERE</c>.
	/// </summary>
	/// <param name="text">The text the window is in.</param>
	/// <param name="at">Where the window begins.</param>
	/// <param name="length">How long the window is.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException">The window is not inside the text.</exception>
	/// <remarks>
	/// <list type="table">
	/// <listheader><term>Dialect</term><description>Reads</description></listheader>
	/// <item><term>T-SQL</term><description>A search condition at this parser's level.</description></item>
	/// <item><term>SQL:2023, SQL-92</term><description>The standard's search condition.</description></item>
	/// <item><term>PostgreSQL</term><description>An expression, as <see cref="TryParseExpression(string, int, int)"/> reads it: PostgreSQL's grammar does not tell a condition from a value.</description></item>
	/// </list>
	/// </remarks>
	SqlMatch<Expression> TryParseSearchCondition(string text, int at, int length);

	/// <summary>
	/// Reads the whole text as a value expression.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <remarks>What each dialect reads: <see cref="TryParseExpression(string, int, int)"/>.</remarks>
	SqlMatch<Expression> TryParseExpression(string text);

	/// <summary>
	/// Reads a value expression.
	/// </summary>
	/// <param name="text">The text the window is in.</param>
	/// <param name="at">Where the window begins.</param>
	/// <param name="length">How long the window is.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException">The window is not inside the text.</exception>
	/// <remarks>
	/// <list type="table">
	/// <listheader><term>Dialect</term><description>Reads</description></listheader>
	/// <item><term>T-SQL</term><description>A value expression at this parser's level.</description></item>
	/// <item><term>SQL:2023, SQL-92</term><description>The standard's value expression.</description></item>
	/// <item><term>PostgreSQL</term><description>An expression (<c>a_expr</c>).</description></item>
	/// </list>
	/// A default as a catalogue stores it — <c>((0))</c>, <c>'x'::text</c> — is an expression, not a value.
	/// </remarks>
	SqlMatch<Expression> TryParseExpression(string text, int at, int length);

	/// <summary>
	/// Reads the whole text as one literal.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <remarks>What each dialect reads: <see cref="TryParseValue(string, int, int)"/>.</remarks>
	SqlMatch<LiteralValue> TryParseValue(string text);

	/// <summary>
	/// Reads one literal as the dialect writes it, a sign on a number and <c>NULL</c> included; not an expression, so
	/// <c>1+1</c>, <c>-x</c>, <c>(0)</c> and <c>CAST(…)</c> are refused.
	/// </summary>
	/// <param name="text">The text the window is in.</param>
	/// <param name="at">Where the window begins.</param>
	/// <param name="length">How long the window is.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException">The window is not inside the text.</exception>
	/// <remarks>
	/// <list type="table">
	/// <listheader><term>Dialect</term><description>Reads</description></listheader>
	/// <item><term>T-SQL</term><description>A signed number (money's <c>$</c> included), <c>'…'</c>, <c>N'…'</c>, <c>0x…</c>, <c>NULL</c>; at every level alike.</description></item>
	/// <item><term>SQL:2023</term><description>A signed number, the string kinds, binary, <c>DATE</c>/<c>TIME</c>/<c>TIMESTAMP '…'</c>, <c>INTERVAL</c>, <c>TRUE</c>/<c>FALSE</c>/<c>UNKNOWN</c>, <c>NULL</c>.</description></item>
	/// <item><term>SQL-92</term><description>A signed number, a string, a national string, a bit or hex string, a date, time or timestamp, an interval, <c>NULL</c>.</description></item>
	/// <item><term>PostgreSQL</term><description>A signed number, a string in any of its forms, a bit string, <c>TRUE</c>/<c>FALSE</c>, <c>NULL</c>, and a typed constant (<c>int '1'</c>, <c>INTERVAL '1' DAY</c>).</description></item>
	/// </list>
	/// </remarks>
	SqlMatch<LiteralValue> TryParseValue(string text, int at, int length);

	/// <summary>
	/// Reads the whole text as a data type.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <remarks>What each dialect reads: <see cref="TryParseDataType(string, int, int)"/>.</remarks>
	SqlMatch<DataType> TryParseDataType(string text);

	/// <summary>
	/// Reads a data type, as a cast's target is written.
	/// </summary>
	/// <param name="text">The text the window is in.</param>
	/// <param name="at">Where the window begins.</param>
	/// <param name="length">How long the window is.</param>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException">The window is not inside the text.</exception>
	/// <remarks>
	/// <list type="table">
	/// <listheader><term>Dialect</term><description>Reads</description></listheader>
	/// <item><term>T-SQL</term><description>A type wherever one stands, at every level alike; not a column's <c>DECIMAL(MAX)</c>, and a type the common tree has no place for yet is refused. The type carries no span, whatever <see cref="SqlParserOptions.Locations"/> says.</description></item>
	/// <item><term>SQL:2023, SQL-92</term><description>The standard's data type.</description></item>
	/// <item><term>PostgreSQL</term><description>A type name, arrays and <c>SETOF</c> included.</description></item>
	/// </list>
	/// </remarks>
	SqlMatch<DataType> TryParseDataType(string text, int at, int length);
}

/// <summary>
/// A parser of SQL Server's T-SQL at one compatibility level.
/// </summary>
/// <remarks>
/// Members may be added in a minor release before 1.0, which breaks a type written outside DotGram.Sql that implements
/// it.
/// </remarks>
internal interface ITransactSqlParser : ISqlParser
{
	/// <summary>
	/// The level this parser reads; the newest one where it was asked for <see cref="TransactSqlVersion.Latest"/>.
	/// </summary>
	new TransactSqlVersion Version { get; }
}

/// <summary>
/// A parser of one edition of the SQL standard.
/// </summary>
/// <remarks>
/// Members may be added in a minor release before 1.0, which breaks a type written outside DotGram.Sql that implements
/// it. Its trees carry no span: the
/// standard's grammars have no located reading yet, so <see cref="SqlParserOptions.Locations"/> changes nothing here.
/// </remarks>
internal interface IStandardSqlParser : ISqlParser
{
	/// <summary>
	/// The edition this parser reads; the newest one where it was asked for <see cref="StandardSqlVersion.Latest"/>.
	/// </summary>
	new StandardSqlVersion Version { get; }
}

/// <summary>
/// A parser of PostgreSQL's SQL.
/// </summary>
/// <remarks>
/// Members may be added in a minor release before 1.0, which breaks a type written outside DotGram.Sql that implements
/// it.
/// </remarks>
internal interface IPostgreSqlParser : ISqlParser
{
	/// <summary>
	/// The version this parser reads.
	/// </summary>
	new PostgreSqlVersion Version { get; }
}
