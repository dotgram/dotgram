using System;

using DotGram.Sql.Ast;

namespace DotGram.Sql;

// What every dialect's parser shares: the arguments checked once, before a dialect reads, and the forms of each entry
// the extension methods read through: the interface's two, and the faster ones they take on a parser of this package.
// A dialect's class says only how each form reads; whether a reading locates and the limits it holds the text to are
// the instance's, handed into each call, so nothing a process shares is read.
abstract class SqlParserCore(SqlParserOptions options) : ISqlParser
{
	public abstract SqlDialect Dialect { get; }

	Enum ISqlParser.Version => VersionValue;

	public SqlParserOptions Options { get; } = options;

	/// <summary>The version as a value of the dialect's enum.</summary>
	protected abstract Enum VersionValue { get; }

	public SqlMatch<Batch[]> TryParseScript(string text, ScriptOptions? script = null)
	{
		CheckText(text);

		return WholeScript(text, script);
	}

	public SqlMatch<Batch[]> TryParseScript(string text, int at, int length, ScriptOptions? script = null)
	{
		CheckWindow(text, at, length);

		return WindowScript(text, at, length, script);
	}

	public SqlMatch<Statement[]> TryParseSql(string text)
	{
		CheckText(text);

		return WholeSql(text);
	}

	public SqlMatch<Statement[]> TryParseSql(string text, int at, int length)
	{
		CheckWindow(text, at, length);

		return WindowSql(text, at, length);
	}

	public SqlMatch<Statement> TryParseStatement(string text)
	{
		CheckText(text);

		return WholeStatement(text);
	}

	public SqlMatch<Statement> TryParseStatement(string text, int at, int length)
	{
		CheckWindow(text, at, length);

		return WindowStatement(text, at, length);
	}

	public SqlMatch<Expression> TryParseSearchCondition(string text)
	{
		CheckText(text);

		return WholeSearchCondition(text);
	}

	public SqlMatch<Expression> TryParseSearchCondition(string text, int at, int length)
	{
		CheckWindow(text, at, length);

		return WindowSearchCondition(text, at, length);
	}

	public SqlMatch<Expression> TryParseExpression(string text)
	{
		CheckText(text);

		return WholeExpression(text);
	}

	public SqlMatch<Expression> TryParseExpression(string text, int at, int length)
	{
		CheckWindow(text, at, length);

		return WindowExpression(text, at, length);
	}

	public SqlMatch<LiteralValue> TryParseValue(string text)
	{
		CheckText(text);

		return WholeValue(text);
	}

	public SqlMatch<LiteralValue> TryParseValue(string text, int at, int length)
	{
		CheckWindow(text, at, length);

		return WindowValue(text, at, length);
	}

	public SqlMatch<DataType> TryParseDataType(string text)
	{
		CheckText(text);

		return WholeDataType(text);
	}

	public SqlMatch<DataType> TryParseDataType(string text, int at, int length)
	{
		CheckWindow(text, at, length);

		return WindowDataType(text, at, length);
	}

	// ── A window of the text ─────────────────────────────────────────────────

	internal abstract SqlMatch<Batch[]>      WindowScript         (string text, int at, int length, ScriptOptions? script);
	internal abstract SqlMatch<Statement[]>  WindowSql            (string text, int at, int length);
	internal abstract SqlMatch<Statement>    WindowStatement      (string text, int at, int length);
	internal abstract SqlMatch<Expression>   WindowSearchCondition(string text, int at, int length);
	internal abstract SqlMatch<Expression>   WindowExpression     (string text, int at, int length);
	internal abstract SqlMatch<LiteralValue> WindowValue          (string text, int at, int length);
	internal abstract SqlMatch<DataType>     WindowDataType       (string text, int at, int length);

	// ── From a position ──────────────────────────────────────────────────────

	internal abstract SqlMatch<Statement[]>  FromSql            (string text, int at);
	internal abstract SqlMatch<Statement>    FromStatement      (string text, int at);
	internal abstract SqlMatch<Expression>   FromSearchCondition(string text, int at);
	internal abstract SqlMatch<Expression>   FromExpression     (string text, int at);
	internal abstract SqlMatch<LiteralValue> FromValue          (string text, int at);
	internal abstract SqlMatch<DataType>     FromDataType       (string text, int at);

	// ── The whole text ───────────────────────────────────────────────────────

	internal abstract SqlMatch<Batch[]>      WholeScript         (string text, ScriptOptions? script);
	internal abstract SqlMatch<Statement[]>  WholeSql            (string text);
	internal abstract SqlMatch<Statement>    WholeStatement      (string text);
	internal abstract SqlMatch<Expression>   WholeSearchCondition(string text);
	internal abstract SqlMatch<Expression>   WholeExpression     (string text);
	internal abstract SqlMatch<LiteralValue> WholeValue          (string text);
	internal abstract SqlMatch<DataType>     WholeDataType       (string text);

	// ── The whole text, answering only whether it is read ───────────────────

	internal abstract bool WholeSql            (string text, out Statement[] value);
	internal abstract bool WholeStatement      (string text, out Statement value);
	internal abstract bool WholeSearchCondition(string text, out Expression value);
	internal abstract bool WholeExpression     (string text, out Expression value);
	internal abstract bool WholeValue          (string text, out LiteralValue value);
	internal abstract bool WholeDataType       (string text, out DataType value);

	/// <summary>
	/// One batch of a cut script, read whole: the statements of its window to the window's end, none where it holds
	/// only spacing and comments, and a refusal where the reading stops short.
	/// </summary>
	internal abstract SqlMatch<Statement[]> ReadBatch(ScriptBatch batch);

	/// <summary>The check every whole form makes before a dialect reads.</summary>
	internal static void CheckText(string text)
	{
		if (text is null)
			throw new ArgumentNullException(nameof(text));
	}

	/// <summary>The checks every window form makes before a dialect reads.</summary>
	internal static void CheckWindow(string text, int at, int length)
	{
		if (text is null)
			throw new ArgumentNullException(nameof(text));

		if (at < 0 || at > text.Length)
			throw new ArgumentOutOfRangeException(nameof(at), at, "The window begins outside the text.");

		if (length < 0 || length > text.Length - at)
			throw new ArgumentOutOfRangeException(nameof(length), length, "The window ends outside the text.");
	}

	// ── Plain SQL, as a client with no syntax of its own sends it ────────────

	/// <summary>
	/// A window of plain SQL as a script: sent in one go, so one batch of what <see cref="WholeSql(string)"/> reads,
	/// and none where the window is empty.
	/// </summary>
	internal static SqlMatch<Batch[]> PlainScript(SqlParserCore parser, string text, int at, int length, ScriptOptions? script)
	{
		if (length == 0)
			return SqlMatch<Batch[]>.Matched([], at, 0, at);

		var batch = ScriptBatch.Verbatim(text, at, length, script?.SourceName);
		var read  = parser.ReadBatch(batch);

		if (!read.IsSuccess)
			return read.Moved<Batch[]>(read.Position);

		return SqlMatch<Batch[]>.Matched([new Batch(SqlList.Own(read.Value)) { Source = batch }], at, length, at + length);
	}

	/// <summary>
	/// One batch of plain SQL read whole, by a dialect whose readings do not say where they ended, or by a parser outside
	/// this package, which has only the interface's two forms: the window, and where that stops short of the batch's end,
	/// the batch's text again as a text of its own, which reads to its end or says why not. That refusal is the batch's,
	/// moved back into its text.
	/// </summary>
	internal static SqlMatch<Statement[]> PlainBatch(ISqlParser parser, ScriptBatch batch)
	{
		if (batch.At == 0 && batch.Length == batch.Text.Length)
			return parser.TryParseSql(batch.Text);

		var window = parser.TryParseSql(batch.Text, batch.At, batch.Length);

		if (window.IsSuccess && window.Position + window.Length == batch.At + batch.Length)
			return window;

		var alone = parser.TryParseSql(batch.ToString());

		if (!alone.IsSuccess)
			return alone.Moved<Statement[]>(alone.Position + batch.At);

		// Spacing and comments after the statements, or nothing but them: the window's statements, or none.
		if (window.IsSuccess)
			return window;

		return SqlMatch<Statement[]>.Matched(alone.Value, batch.At + alone.Position, alone.Length, -1);
	}
}
