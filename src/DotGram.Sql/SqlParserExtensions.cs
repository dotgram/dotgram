using System;
using System.Diagnostics.CodeAnalysis;

using DotGram.Sql.Ast;

namespace DotGram.Sql;

/// <summary>
/// The forms of each entry of an <see cref="ISqlParser"/> beside the window it declares: the whole text, throwing or
/// answering; the whole text, answering only whether it is read; and from a position.
/// </summary>
/// <remarks>
/// <para>
/// A whole reading reads the text to its end, spacing and comments after the value included, or refuses it where it
/// stops.
/// </para>
/// <para>
/// A reading from a position reads the text's words as the whole text has them, and begins at the first one that starts
/// at the position or after it: a position inside a word, a comment or a string begins at the next word of the whole
/// text, not at a word cut out of the one it stands in. It stops where the value ends, and does not look past it. A
/// script from a position is the window from there to the end of the text, cut and read as
/// <see cref="ISqlParser.TryParseScript"/> reads a window.
/// </para>
/// <para>
/// <c>TryParse</c> never throws for what the text says, with one exception: a text nested deeper than the parser's
/// <see cref="SqlParserLimits"/> allow throws <see cref="InsufficientExecutionStackException"/>. An exception thrown by
/// code the reading calls passes through.
/// <c>Parse</c> throws <see cref="SqlParseException"/> where <c>TryParse</c> refuses.
/// </para>
/// <para>
/// The whole forms, and the reading of a cut batch, read through the parser's own whole reading, which only the
/// parsers of DotGram.Sql have: on an implementation of <see cref="ISqlParser"/> outside DotGram.Sql they throw
/// <see cref="NotSupportedException"/>. The window and positional forms work on any; on an implementation outside
/// DotGram.Sql a position reads as the window from there to the end of the text.
/// </para>
/// </remarks>
public static class SqlParserExtensions
{
	// The script forms take what the script is given last and optionally, and they differ in what comes before it, so
	// a call that leaves it out picks one by the arguments it does pass: what the rule guards against, an optional
	// parameter added later to an overload that shipped, cannot happen between overloads declared together.
#pragma warning disable RS0026

	// ── Script ──────────────────────────────────────────────────────────────────

	/// <summary>
	/// Reads the whole text as a script, as a client sends it, throwing where it is not one.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="script">What the script is given: its name, variables and the files it may include.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="SqlParseException">The text is not read; the <c>TryParseScript</c> forms answer instead.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseScript"/>.</remarks>
	public static Batch[] ParseScript(this ISqlParser parser, string text, ScriptOptions? script = null)
	{
		return SqlParseException.Parsed(parser.TryParseScript(text, script));
	}

	/// <summary>
	/// Reads the whole text as a script, as a client sends it, answering rather than throwing.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="script">What the script is given: its name, variables and the files it may include.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseScript"/>.</remarks>
	public static SqlMatch<Batch[]> TryParseScript(this ISqlParser parser, string text, ScriptOptions? script = null)
	{
		Check(parser, text);

		return Core(parser).WholeScript(text, script);
	}

	/// <summary>
	/// Reads a script, as a client sends it, from a position to the end of the text: the window from there.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="at">Where the reading begins.</param>
	/// <param name="script">What the script is given: its name, variables and the files it may include.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="at"/> is not inside the text.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseScript"/>.</remarks>
	public static SqlMatch<Batch[]> TryParseScript(this ISqlParser parser, string text, int at, ScriptOptions? script = null)
	{
		Check(parser, text);

		return parser.TryParseScript(text, at, text.Length - at, script);
	}

	/// <summary>
	/// Reads the whole text as a script, as a client sends it, answering only whether it is read.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="value">What was read, where it is read.</param>
	/// <param name="script">What the script is given: its name, variables and the files it may include.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseScript"/>.</remarks>
	public static bool TryParseScript(this ISqlParser parser, string text,
#if NETCOREAPP3_0_OR_GREATER
		[MaybeNullWhen(false)]
#endif
		out Batch[] value, ScriptOptions? script = null)
	{
		var match = parser.TryParseScript(text, script);

		value = match.Value;

		return match.IsSuccess;
	}

#pragma warning restore RS0026

	// ── Sql ──────────────────────────────────────────────────────────────────

	/// <summary>
	/// Reads the whole text as a text of statements, throwing where it is not one.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="SqlParseException">The text is not read; the <c>TryParseSql</c> forms answer instead.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseSql"/>.</remarks>
	public static Statement[] ParseSql(this ISqlParser parser, string text)
	{
		return SqlParseException.Parsed(parser.TryParseSql(text));
	}

	/// <summary>
	/// Reads the whole text as a text of statements, answering rather than throwing.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseSql"/>.</remarks>
	public static SqlMatch<Statement[]> TryParseSql(this ISqlParser parser, string text)
	{
		Check(parser, text);

		return Core(parser).WholeSql(text);
	}

	/// <summary>
	/// Reads a text of statements from a position, not looking past what it reads.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="at">Where the reading begins.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="at"/> is not inside the text.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseSql"/>.</remarks>
	public static SqlMatch<Statement[]> TryParseSql(this ISqlParser parser, string text, int at)
	{
		Check(parser, text);

		if (at < 0 || at > text.Length)
			throw new ArgumentOutOfRangeException(nameof(at), at, "The position is outside the text.");

		return parser is SqlParserCore core ? core.FromSql(text, at) : parser.TryParseSql(text, at, text.Length - at);
	}

	/// <summary>
	/// Reads the whole text as a text of statements, answering only whether it is read: nothing is spent on saying why not.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="value">What was read, where it is read.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseSql"/>.</remarks>
	public static bool TryParseSql(this ISqlParser parser, string text,
#if NETCOREAPP3_0_OR_GREATER
		[MaybeNullWhen(false)]
#endif
		out Statement[] value)
	{
		Check(parser, text);

		return Core(parser).WholeSql(text, out value);
	}

	// ── Statement ──────────────────────────────────────────────────────────────────

	/// <summary>
	/// Reads the whole text as one statement, throwing where it is not one.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="SqlParseException">The text is not read; the <c>TryParseStatement</c> forms answer instead.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseStatement"/>.</remarks>
	public static Statement ParseStatement(this ISqlParser parser, string text)
	{
		return SqlParseException.Parsed(parser.TryParseStatement(text));
	}

	/// <summary>
	/// Reads the whole text as one statement, answering rather than throwing.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseStatement"/>.</remarks>
	public static SqlMatch<Statement> TryParseStatement(this ISqlParser parser, string text)
	{
		Check(parser, text);

		return Core(parser).WholeStatement(text);
	}

	/// <summary>
	/// Reads one statement from a position, not looking past what it reads.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="at">Where the reading begins.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="at"/> is not inside the text.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseStatement"/>.</remarks>
	public static SqlMatch<Statement> TryParseStatement(this ISqlParser parser, string text, int at)
	{
		Check(parser, text);

		if (at < 0 || at > text.Length)
			throw new ArgumentOutOfRangeException(nameof(at), at, "The position is outside the text.");

		return parser is SqlParserCore core ? core.FromStatement(text, at) : parser.TryParseStatement(text, at, text.Length - at);
	}

	/// <summary>
	/// Reads the whole text as one statement, answering only whether it is read: nothing is spent on saying why not.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="value">What was read, where it is read.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseStatement"/>.</remarks>
	public static bool TryParseStatement(this ISqlParser parser, string text,
#if NETCOREAPP3_0_OR_GREATER
		[MaybeNullWhen(false)]
#endif
		out Statement value)
	{
		Check(parser, text);

		return Core(parser).WholeStatement(text, out value);
	}

	// ── SearchCondition ──────────────────────────────────────────────────────────────────

	/// <summary>
	/// Reads the whole text as a search condition, throwing where it is not one.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="SqlParseException">The text is not read; the <c>TryParseSearchCondition</c> forms answer instead.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseSearchCondition"/>.</remarks>
	public static Expression ParseSearchCondition(this ISqlParser parser, string text)
	{
		return SqlParseException.Parsed(parser.TryParseSearchCondition(text));
	}

	/// <summary>
	/// Reads the whole text as a search condition, answering rather than throwing.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseSearchCondition"/>.</remarks>
	public static SqlMatch<Expression> TryParseSearchCondition(this ISqlParser parser, string text)
	{
		Check(parser, text);

		return Core(parser).WholeSearchCondition(text);
	}

	/// <summary>
	/// Reads a search condition from a position, not looking past what it reads.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="at">Where the reading begins.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="at"/> is not inside the text.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseSearchCondition"/>.</remarks>
	public static SqlMatch<Expression> TryParseSearchCondition(this ISqlParser parser, string text, int at)
	{
		Check(parser, text);

		if (at < 0 || at > text.Length)
			throw new ArgumentOutOfRangeException(nameof(at), at, "The position is outside the text.");

		return parser is SqlParserCore core ? core.FromSearchCondition(text, at) : parser.TryParseSearchCondition(text, at, text.Length - at);
	}

	/// <summary>
	/// Reads the whole text as a search condition, answering only whether it is read: nothing is spent on saying why not.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="value">What was read, where it is read.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseSearchCondition"/>.</remarks>
	public static bool TryParseSearchCondition(this ISqlParser parser, string text,
#if NETCOREAPP3_0_OR_GREATER
		[MaybeNullWhen(false)]
#endif
		out Expression value)
	{
		Check(parser, text);

		return Core(parser).WholeSearchCondition(text, out value);
	}

	// ── Expression ──────────────────────────────────────────────────────────────────

	/// <summary>
	/// Reads the whole text as a value expression, throwing where it is not one.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="SqlParseException">The text is not read; the <c>TryParseExpression</c> forms answer instead.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseExpression"/>.</remarks>
	public static Expression ParseExpression(this ISqlParser parser, string text)
	{
		return SqlParseException.Parsed(parser.TryParseExpression(text));
	}

	/// <summary>
	/// Reads the whole text as a value expression, answering rather than throwing.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseExpression"/>.</remarks>
	public static SqlMatch<Expression> TryParseExpression(this ISqlParser parser, string text)
	{
		Check(parser, text);

		return Core(parser).WholeExpression(text);
	}

	/// <summary>
	/// Reads a value expression from a position, not looking past what it reads.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="at">Where the reading begins.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="at"/> is not inside the text.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseExpression"/>.</remarks>
	public static SqlMatch<Expression> TryParseExpression(this ISqlParser parser, string text, int at)
	{
		Check(parser, text);

		if (at < 0 || at > text.Length)
			throw new ArgumentOutOfRangeException(nameof(at), at, "The position is outside the text.");

		return parser is SqlParserCore core ? core.FromExpression(text, at) : parser.TryParseExpression(text, at, text.Length - at);
	}

	/// <summary>
	/// Reads the whole text as a value expression, answering only whether it is read: nothing is spent on saying why not.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="value">What was read, where it is read.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseExpression"/>.</remarks>
	public static bool TryParseExpression(this ISqlParser parser, string text,
#if NETCOREAPP3_0_OR_GREATER
		[MaybeNullWhen(false)]
#endif
		out Expression value)
	{
		Check(parser, text);

		return Core(parser).WholeExpression(text, out value);
	}

	// ── Value ──────────────────────────────────────────────────────────────────

	/// <summary>
	/// Reads the whole text as one literal, throwing where it is not one.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="SqlParseException">The text is not read; the <c>TryParseValue</c> forms answer instead.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseValue"/>.</remarks>
	public static LiteralValue ParseValue(this ISqlParser parser, string text)
	{
		return SqlParseException.Parsed(parser.TryParseValue(text));
	}

	/// <summary>
	/// Reads the whole text as one literal, answering rather than throwing.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseValue"/>.</remarks>
	public static SqlMatch<LiteralValue> TryParseValue(this ISqlParser parser, string text)
	{
		Check(parser, text);

		return Core(parser).WholeValue(text);
	}

	/// <summary>
	/// Reads one literal from a position, not looking past what it reads.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="at">Where the reading begins.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="at"/> is not inside the text.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseValue"/>.</remarks>
	public static SqlMatch<LiteralValue> TryParseValue(this ISqlParser parser, string text, int at)
	{
		Check(parser, text);

		if (at < 0 || at > text.Length)
			throw new ArgumentOutOfRangeException(nameof(at), at, "The position is outside the text.");

		return parser is SqlParserCore core ? core.FromValue(text, at) : parser.TryParseValue(text, at, text.Length - at);
	}

	/// <summary>
	/// Reads the whole text as one literal, answering only whether it is read: nothing is spent on saying why not.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="value">What was read, where it is read.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseValue"/>.</remarks>
	public static bool TryParseValue(this ISqlParser parser, string text,
#if NETCOREAPP3_0_OR_GREATER
		[MaybeNullWhen(false)]
#endif
		out LiteralValue value)
	{
		Check(parser, text);

		return Core(parser).WholeValue(text, out value);
	}

	// ── DataType ──────────────────────────────────────────────────────────────────

	/// <summary>
	/// Reads the whole text as a data type, throwing where it is not one.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="SqlParseException">The text is not read; the <c>TryParseDataType</c> forms answer instead.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseDataType"/>.</remarks>
	public static DataType ParseDataType(this ISqlParser parser, string text)
	{
		return SqlParseException.Parsed(parser.TryParseDataType(text));
	}

	/// <summary>
	/// Reads the whole text as a data type, answering rather than throwing.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseDataType"/>.</remarks>
	public static SqlMatch<DataType> TryParseDataType(this ISqlParser parser, string text)
	{
		Check(parser, text);

		return Core(parser).WholeDataType(text);
	}

	/// <summary>
	/// Reads a data type from a position, not looking past what it reads.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="at">Where the reading begins.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="at"/> is not inside the text.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseDataType"/>.</remarks>
	public static SqlMatch<DataType> TryParseDataType(this ISqlParser parser, string text, int at)
	{
		Check(parser, text);

		if (at < 0 || at > text.Length)
			throw new ArgumentOutOfRangeException(nameof(at), at, "The position is outside the text.");

		return parser is SqlParserCore core ? core.FromDataType(text, at) : parser.TryParseDataType(text, at, text.Length - at);
	}

	/// <summary>
	/// Reads the whole text as a data type, answering only whether it is read: nothing is spent on saying why not.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="text">The text.</param>
	/// <param name="value">What was read, where it is read.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="text"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>What each dialect reads: <see cref="ISqlParser.TryParseDataType"/>.</remarks>
	public static bool TryParseDataType(this ISqlParser parser, string text,
#if NETCOREAPP3_0_OR_GREATER
		[MaybeNullWhen(false)]
#endif
		out DataType value)
	{
		Check(parser, text);

		return Core(parser).WholeDataType(text, out value);
	}

	// ── One batch of a cut script ────────────────────────────────────────────

	/// <summary>
	/// Reads one batch of a script cut by <see cref="SqlScript.Read"/>, as the server reads what one call sends it.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="batch">A batch of <see cref="SqlScript.Read"/>.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="batch"/> is null.</exception>
	/// <exception cref="SqlParseException">The batch is not read; <see cref="TryParseSql(ISqlParser, ScriptBatch)"/> answers instead.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>As <see cref="TryParseSql(ISqlParser, ScriptBatch)"/>.</remarks>
	public static Statement[] ParseSql(this ISqlParser parser, ScriptBatch batch)
	{
		return SqlParseException.Parsed(parser.TryParseSql(batch));
	}

	/// <summary>
	/// Reads one batch of a script cut by <see cref="SqlScript.Read"/>, as the server reads what one call sends it,
	/// answering rather than throwing.
	/// </summary>
	/// <param name="parser">The parser.</param>
	/// <param name="batch">A batch of <see cref="SqlScript.Read"/>.</param>
	/// <exception cref="ArgumentNullException"><paramref name="parser"/> or <paramref name="batch"/> is null.</exception>
	/// <exception cref="NotSupportedException">The parser is not one of DotGram.Sql's: whole readings are its own.</exception>
	/// <remarks>
	/// <para>
	/// The batch's window of <see cref="ScriptBatch.Text"/> is read to its end, or refused where the reading stops; one
	/// that holds only spacing and comments is no statements. Positions — the refusal's, and every span of a located
	/// reading — are offsets into <see cref="ScriptBatch.Text"/>; <see cref="ScriptBatch.Locate"/> takes any of them back
	/// to where it was written.
	/// </para>
	/// <para>
	/// A <c>GO</c> in a batch is a word like any other, as it is to the server.
	/// </para>
	/// </remarks>
	public static SqlMatch<Statement[]> TryParseSql(this ISqlParser parser, ScriptBatch batch)
	{
		if (parser is null)
			throw new ArgumentNullException(nameof(parser));

		if (batch is null)
			throw new ArgumentNullException(nameof(batch));

		return Core(parser).ReadBatch(batch);
	}

	/// <summary>What a whole form says to a parser that is not DotGram.Sql's.</summary>
	const string Foreign =
		"The whole-text forms need a parser from DotGram.Sql (SqlParser): a window cannot say whether the text " +
		"after the value is only spacing and comments.";

	/// <summary>
	/// The parser as one of DotGram.Sql's, which reads a whole text itself: a window cannot say whether what follows the
	/// value is only spacing and comments, so a whole form has nothing to read through on another implementation.
	/// </summary>
	static SqlParserCore Core(ISqlParser parser)
	{
		if (parser is SqlParserCore core)
			return core;

		throw new NotSupportedException(Foreign);
	}

	static void Check(ISqlParser parser, string text)
	{
		if (parser is null)
			throw new ArgumentNullException(nameof(parser));

		if (text is null)
			throw new ArgumentNullException(nameof(text));
	}
}
