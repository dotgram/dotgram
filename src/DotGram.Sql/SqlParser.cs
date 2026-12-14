using System;

namespace DotGram.Sql;

/// <summary>
/// The parsers of SQL this package has: one dialect at one version each, with the same entries in every dialect
/// (<see cref="ISqlParser"/>).
/// </summary>
/// <remarks>
/// <para>
/// A parser with <see cref="SqlParserOptions.Default"/> options — no options passed — is made once for each dialect and
/// version and handed out again. Other options make a new parser on each call; keep it where it is read often.
/// </para>
/// <para>
/// A version enum's <c>Latest</c> is the newest version this package reads; the parser's <see cref="ISqlParser.Version"/>
/// then names that version.
/// </para>
/// </remarks>
/// <example>
/// A dialect and a version named in a configuration, read back with <see cref="Enum.Parse(Type, string, bool)"/>:
/// <code>
/// var version = (Enum)Enum.Parse(typeof(TransactSqlVersion), "Sql2016", ignoreCase: true);
/// var parser  = SqlParser.Get(version);
/// var query   = parser.ParseStatement("SELECT a FROM t WHERE b = 1");
/// </code>
/// </example>
internal static class SqlParser
{
	/// <summary>
	/// A parser of SQL Server's T-SQL at a compatibility level.
	/// </summary>
	/// <param name="version">The level; <see cref="TransactSqlVersion.Latest"/>, the newest, when none is named.</param>
	/// <param name="options">How it reads; <see cref="SqlParserOptions.Default"/> when null.</param>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is not a member of its enum.</exception>
	public static ITransactSqlParser TransactSql(TransactSqlVersion version = TransactSqlVersion.Latest, SqlParserOptions? options = null)
	{
		var level = Level(version);

		if (options is null || ReferenceEquals(options, SqlParserOptions.Default))
			return TransactSqlLevels.Parsers[(int)level / 10 - 10];

		return new TransactSqlDialectParser(level, options);
	}

	/// <summary>
	/// A parser of an edition of the SQL standard.
	/// </summary>
	/// <param name="version">The edition; <see cref="StandardSqlVersion.Latest"/>, the newest, when none is named.</param>
	/// <param name="options">How it reads; <see cref="SqlParserOptions.Default"/> when null.</param>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is not a member of its enum.</exception>
	public static IStandardSqlParser StandardSql(StandardSqlVersion version = StandardSqlVersion.Latest, SqlParserOptions? options = null)
	{
		var edition = Edition(version);

		if (options is null || ReferenceEquals(options, SqlParserOptions.Default))
			return edition == StandardSqlVersion.Sql92 ? StandardEditions.Sql92 : StandardEditions.Sql2023;

		return edition == StandardSqlVersion.Sql92
			? new Sql92DialectParser(options)
			: new StandardSqlDialectParser(options);
	}

	/// <summary>
	/// A parser of PostgreSQL's SQL.
	/// </summary>
	/// <param name="version">The version; there is one, <see cref="PostgreSqlVersion.Latest"/>.</param>
	/// <param name="options">How it reads; <see cref="SqlParserOptions.Default"/> when null.</param>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="version"/> is not a member of its enum.</exception>
	public static IPostgreSqlParser PostgreSql(PostgreSqlVersion version = PostgreSqlVersion.Latest, SqlParserOptions? options = null)
	{
		if (version != PostgreSqlVersion.Latest)
			throw new ArgumentOutOfRangeException(nameof(version), version, "Not a version of PostgreSQL this package reads.");

		if (options is null || ReferenceEquals(options, SqlParserOptions.Default))
			return PostgreSqlVersions.Latest;

		return new PostgreSqlDialectParser(options);
	}

	// The two overloads differ in their first parameter's type and are declared together, so a call that leaves the
	// options out picks one by its first argument: what the rule guards against, an optional parameter added later to
	// an overload that shipped, cannot happen between them.
#pragma warning disable RS0026
	/// <summary>
	/// A parser of a dialect named when the program runs, at the newest version of it this package reads.
	/// </summary>
	/// <param name="dialect">The dialect.</param>
	/// <param name="options">How it reads; <see cref="SqlParserOptions.Default"/> when null.</param>
	/// <exception cref="ArgumentException"><paramref name="dialect"/> is <see cref="SqlDialect.Unknown"/> or not a member of its enum.</exception>
	public static ISqlParser Get(SqlDialect dialect, SqlParserOptions? options = null)
	{
		switch (dialect)
		{
			case SqlDialect.StandardSql: return StandardSql(StandardSqlVersion.Latest, options);
			case SqlDialect.TransactSql: return TransactSql(TransactSqlVersion.Latest, options);
			case SqlDialect.PostgreSql:  return PostgreSql(PostgreSqlVersion.Latest, options);
			default:                     throw new ArgumentException($"'{dialect}' is not a dialect this package reads.", nameof(dialect));
		}
	}

	/// <summary>
	/// A parser of a dialect and a version named when the program runs: the version is a value of
	/// <see cref="TransactSqlVersion"/>, <see cref="StandardSqlVersion"/> or <see cref="PostgreSqlVersion"/>, which names
	/// the dialect too.
	/// </summary>
	/// <param name="version">The version.</param>
	/// <param name="options">How it reads; <see cref="SqlParserOptions.Default"/> when null.</param>
	/// <exception cref="ArgumentNullException"><paramref name="version"/> is null.</exception>
	/// <exception cref="ArgumentException">
	/// <paramref name="version"/> is a value of another enum, or not a member of its own.
	/// </exception>
	public static ISqlParser Get(Enum version, SqlParserOptions? options = null)
	{
		switch (version)
		{
			case null:                       throw new ArgumentNullException(nameof(version));
			case TransactSqlVersion level:   return TransactSql(level, options);
			case StandardSqlVersion edition: return StandardSql(edition, options);
			case PostgreSqlVersion release:  return PostgreSql(release, options);
			default:                         throw new ArgumentException($"'{version.GetType().Name}' is not a version enum of a dialect this package reads.", nameof(version));
		}
	}

#pragma warning restore RS0026

	/// <summary>The level a version names: the newest for <see cref="TransactSqlVersion.Latest"/>.</summary>
	static TransactSqlVersion Level(TransactSqlVersion version)
	{
		switch (version)
		{
			case TransactSqlVersion.Latest:
				return TransactSqlVersion.Sql2025;
			case TransactSqlVersion.Sql2008 or TransactSqlVersion.Sql2012 or TransactSqlVersion.Sql2014 or TransactSqlVersion.Sql2016
				or TransactSqlVersion.Sql2017 or TransactSqlVersion.Sql2019 or TransactSqlVersion.Sql2022 or TransactSqlVersion.Sql2025:
				return version;
			default:
				throw new ArgumentOutOfRangeException(nameof(version), version, "Not a level of T-SQL this package reads.");
		}
	}

	/// <summary>The edition a version names: the newest for <see cref="StandardSqlVersion.Latest"/>.</summary>
	static StandardSqlVersion Edition(StandardSqlVersion version)
	{
		switch (version)
		{
			case StandardSqlVersion.Latest:                                return StandardSqlVersion.Sql2023;
			case StandardSqlVersion.Sql92 or StandardSqlVersion.Sql2023: return version;
			default:                                                       throw new ArgumentOutOfRangeException(nameof(version), version, "Not an edition of the standard this package reads.");
		}
	}

	/// <summary>The T-SQL parsers with default options, one a level from 100 to 170, made when T-SQL is first asked for.</summary>
	static class TransactSqlLevels
	{
		public static readonly TransactSqlDialectParser[] Parsers =
		[
			new(TransactSqlVersion.Sql2008, SqlParserOptions.Default),
			new(TransactSqlVersion.Sql2012, SqlParserOptions.Default),
			new(TransactSqlVersion.Sql2014, SqlParserOptions.Default),
			new(TransactSqlVersion.Sql2016, SqlParserOptions.Default),
			new(TransactSqlVersion.Sql2017, SqlParserOptions.Default),
			new(TransactSqlVersion.Sql2019, SqlParserOptions.Default),
			new(TransactSqlVersion.Sql2022, SqlParserOptions.Default),
			new(TransactSqlVersion.Sql2025, SqlParserOptions.Default),
		];
	}

	/// <summary>The standard's parsers with default options.</summary>
	static class StandardEditions
	{
		public static readonly Sql92DialectParser       Sql92   = new(SqlParserOptions.Default);
		public static readonly StandardSqlDialectParser Sql2023 = new(SqlParserOptions.Default);
	}

	/// <summary>PostgreSQL's parser with default options.</summary>
	static class PostgreSqlVersions
	{
		public static readonly PostgreSqlDialectParser Latest = new(SqlParserOptions.Default);
	}
}
