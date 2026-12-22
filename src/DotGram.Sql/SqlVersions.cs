using System;

namespace DotGram.Sql;

/// <summary>
/// A dialect of SQL this package reads: which <see cref="ISqlParser"/> <see cref="SqlParser.Get(SqlDialect, SqlParserOptions?)"/>
/// hands out.
/// </summary>
internal enum SqlDialect
{
	/// <summary>No dialect; <see cref="SqlParser.Get(SqlDialect, SqlParserOptions?)"/> refuses it.</summary>
	Unknown = 0,

	/// <summary>ISO/IEC 9075, the standard: <see cref="IStandardSqlParser"/>.</summary>
	StandardSql,

	/// <summary>SQL Server's T-SQL: <see cref="ITransactSqlParser"/>.</summary>
	TransactSql,

	/// <summary>PostgreSQL's SQL: <see cref="IPostgreSqlParser"/>.</summary>
	PostgreSql,
}

/// <summary>
/// A level of T-SQL: a database's compatibility level, which gates a small part of what SQL Server reads.
/// </summary>
/// <remarks>
/// Each value is the level's number. <see cref="Latest"/> is the newest level this package knows; a parser asked for it
/// answers with that level, never with <see cref="Latest"/>.
/// </remarks>
internal enum TransactSqlVersion
{
	/// <summary>The newest level this package knows: <see cref="Sql2025"/> in this version of it.</summary>
	Latest = 0,

	/// <summary>SQL Server 2008, compatibility level 100.</summary>
	Sql2008 = 100,

	/// <summary>SQL Server 2012, compatibility level 110.</summary>
	Sql2012 = 110,

	/// <summary>SQL Server 2014, compatibility level 120.</summary>
	Sql2014 = 120,

	/// <summary>SQL Server 2016, compatibility level 130.</summary>
	Sql2016 = 130,

	/// <summary>SQL Server 2017, compatibility level 140.</summary>
	Sql2017 = 140,

	/// <summary>SQL Server 2019, compatibility level 150.</summary>
	Sql2019 = 150,

	/// <summary>SQL Server 2022, compatibility level 160.</summary>
	Sql2022 = 160,

	/// <summary>SQL Server 2025, compatibility level 170.</summary>
	Sql2025 = 170,
}

/// <summary>
/// An edition of the SQL standard, ISO/IEC 9075.
/// </summary>
/// <remarks>
/// Each value is the edition's year. <see cref="Latest"/> is the newest edition this package reads; a parser asked for
/// it answers with that edition, never with <see cref="Latest"/>.
/// </remarks>
internal enum StandardSqlVersion
{
	/// <summary>The newest edition this package reads: <see cref="Sql2023"/> in this version of it.</summary>
	Latest = 0,

	/// <summary>SQL-92, ISO/IEC 9075:1992, at its entry level.</summary>
	Sql92 = 1992,

	/// <summary>SQL:2023, ISO/IEC 9075:2023.</summary>
	Sql2023 = 2023,
}

/// <summary>
/// A version of PostgreSQL's SQL.
/// </summary>
/// <remarks>
/// The parser reads one language, PostgreSQL's as of its latest release, and tells no versions apart yet: a member is
/// added when it does.
/// </remarks>
internal enum PostgreSqlVersion
{
	/// <summary>The language as of PostgreSQL's latest release this package reads.</summary>
	Latest = 0,
}
