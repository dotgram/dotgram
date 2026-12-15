using System;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// What a T-SQL parser with no version reads: the newest level, 170, and not every level at once as the entries that
/// named no level read.
/// </summary>
public sealed class TransactSqlDefaultLevelTests
{
	/// <summary>An algorithm only levels before 130 read for a database key.</summary>
	const string Weak = "CREATE DATABASE ENCRYPTION KEY WITH ALGORITHM = TRIPLE_DES_3KEY ENCRYPTION BY SERVER CERTIFICATE t";

	[Fact]
	public void A_parser_with_no_version_is_the_newest_level_and_refuses_what_only_older_levels_read()
	{
		Assert.Equal(TransactSqlVersion.Sql2025, SqlParser.TransactSql().Version);

		Assert.True(TransactSql.TransactSqlParser.TryParseStatement(Weak).IsSuccess);
		Assert.False(SqlParser.TransactSql().TryParseStatement(Weak).IsSuccess);
		Assert.False(SqlParser.TransactSql(TransactSqlVersion.Latest).TryParseStatement(Weak).IsSuccess);
		Assert.True(SqlParser.TransactSql(TransactSqlVersion.Sql2014).TryParseStatement(Weak).IsSuccess);
	}
}
