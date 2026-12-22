using System;

namespace DotGram.Sql;

/// <summary>
/// How an <see cref="ISqlParser"/> reads: whether the tree says where each node was written, and the limits a reading
/// holds untrusted text to. Immutable.
/// </summary>
/// <remarks>
/// <see cref="SqlParser"/> keeps one parser of each dialect and version with <see cref="Default"/> options and hands it
/// out again; other options make a new parser on each call, which a caller keeps where it reads often.
/// </remarks>
internal sealed class SqlParserOptions
{
	readonly SqlParserLimits _limits = SqlParserLimits.Default;

	/// <summary>
	/// The options a parser has unless it is given others: no locations, <see cref="SqlParserLimits.Default"/>.
	/// </summary>
	public static SqlParserOptions Default { get; } = new SqlParserOptions();

	/// <summary>
	/// Whether the nodes of the tree carry where they were written (their <c>Span</c>); false by default.
	/// </summary>
	/// <remarks>
	/// Locations cost a reading something, so they are asked for. A located tree equals the plain one: a span takes no
	/// part in equality. T-SQL and PostgreSQL locate, but for a T-SQL data type, which carries no span; the standard's
	/// parsers, SQL:2023 and SQL-92, have no located reading yet, and their trees carry no span whichever this says.
	/// </remarks>
	public bool Locations { get; init; }

	/// <summary>
	/// The limits each reading holds the text to; <see cref="SqlParserLimits.Default"/> by default.
	/// </summary>
	/// <exception cref="ArgumentNullException">Set to null.</exception>
	public SqlParserLimits Limits
	{
		get => _limits;
		init => _limits = value ?? throw new ArgumentNullException(nameof(value));
	}
}
