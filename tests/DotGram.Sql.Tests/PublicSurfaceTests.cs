using System;
using System.Linq;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// What the package shows of its parsers: SqlParser and what it hands out are public, the generated classes behind
/// them are not, so that there is one way to read SQL and not two.
/// </summary>
public sealed class PublicSurfaceTests
{
	[Theory]
	[InlineData("DotGram.Sql.TransactSql.TransactSqlParser")]
	[InlineData("DotGram.Sql.Standard.SqlStandardParser")]
	[InlineData("DotGram.Sql.Standard.Sql92Parser")]
	[InlineData("DotGram.Sql.PostgreSql.PostgreSqlParser")]
	public void A_generated_parser_class_is_not_public(string name)
	{
		var type = typeof(SqlParser).Assembly.GetType(name, throwOnError: true)!;

		Assert.False(type.IsVisible);
		Assert.False(type.IsPublic);
	}

	[Fact]
	public void The_gateway_and_what_it_hands_out_are_public()
	{
		var types = new[]
		{
			typeof(SqlParser), typeof(ISqlParser), typeof(ITransactSqlParser), typeof(IStandardSqlParser), typeof(IPostgreSqlParser),
			typeof(SqlParserExtensions), typeof(SqlMatch<>), typeof(SqlOutcome), typeof(SqlParserOptions), typeof(SqlParserLimits),
			typeof(SqlParseException), typeof(SqlDialect), typeof(TransactSqlVersion), typeof(StandardSqlVersion), typeof(PostgreSqlVersion),
			typeof(Ast.Batch),
		};

		Assert.All(types, static type => Assert.True(type.IsVisible, type.FullName));
	}

	/// <summary>The one SqlDialect is the public one: the writers' own enum is gone, so no second type of the name is left.</summary>
	[Fact]
	public void There_is_one_SqlDialect()
	{
		var named = typeof(SqlParser).Assembly.GetTypes().Where(static type => type.Name == "SqlDialect").ToArray();

		Assert.Equal([typeof(SqlDialect)], named);
		Assert.Equal(["Unknown", "StandardSql", "TransactSql", "PostgreSql"], Enum.GetNames(typeof(SqlDialect)));
	}
}
