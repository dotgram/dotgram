using System;
using System.Threading;

using DotGram.Sql.PostgreSql;
using DotGram.Sql.Standard;
using DotGram.Sql.TransactSql;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// A parser's limits are its own, in every dialect: they go into each of its readings, two parsers with different limits read side by
/// side each under its own, and the static entries' class-wide limits reach neither.
/// </summary>
/// <remarks>
/// Run alone: the tests set a class's limits, which are the process's, and a test beside them would read them.
/// </remarks>
[Collection(typeof(PostgreSqlLimitsTests.Alone))]
[Trait("Stack", "small")]
public sealed class SqlParserApiLimitsTests
{
	/// <summary>
	/// How deep the nest is: past what the reading's own stack and one extra stack hold at every tier, as
	/// <see cref="PostgreSqlLimitsTests"/> works it out for PostgreSQL's expression.
	/// </summary>
	const int Depth = 100_000;

	static readonly string Nest = new string('(', Depth) + "1" + new string(')', Depth);

	/// <summary>
	/// Two parsers of a dialect, one allowed any number of extra stacks and one allowed one, read the same deep nest at
	/// once: the first reads it, the second refuses it; and the class's limits set the other way round change neither.
	/// </summary>
	[Theory]
	[InlineData("PostgreSql", false)]
	[InlineData("PostgreSql", true)]
	[InlineData("TransactSql", false)]
	[InlineData("TransactSql", true)]
	[InlineData("StandardSql", false)]
	[InlineData("Sql92",       false)]
	public void Two_parsers_read_side_by_side_each_under_its_own_limits(string dialect, bool locate)
	{
		var any = Parser(dialect, new SqlParserOptions { Locations = locate });
		var one = Parser(dialect, new SqlParserOptions { Locations = locate, Limits = SqlParserLimits.Default.WithMaxExtraStacks(1) });

		// Warmed first, so that the reading that counts runs at the tier the depth is reckoned for.
		Assert.Null(Read(() => any.ParseExpression(Nest)));

		try
		{
			SetClassLimits(dialect, 1);

			Exception? wide = null;
			Exception? narrow = null;

			var first  = Reader(() => any.ParseExpression(Nest), thrown => wide = thrown);
			var second = Reader(() => one.ParseExpression(Nest), thrown => narrow = thrown);

			first.Start();
			second.Start();
			first.Join();
			second.Join();

			Assert.Null(wide);
			Assert.IsType<InsufficientExecutionStackException>(narrow);

			SetClassLimits(dialect, 0);

			Assert.IsType<InsufficientExecutionStackException>(Read(() => one.ParseExpression(Nest)));
		}
		finally
		{
			SetClassLimits(dialect, 0);
		}
	}

	static ISqlParser Parser(string dialect, SqlParserOptions options)
	{
		return dialect switch
		{
			"PostgreSql"  => SqlParser.PostgreSql(options: options),
			"StandardSql" => SqlParser.StandardSql(options: options),
			"Sql92"       => SqlParser.StandardSql(StandardSqlVersion.Sql92, options),
			_             => SqlParser.TransactSql(options: options),
		};
	}

	static void SetClassLimits(string dialect, int stacks)
	{
		switch (dialect)
		{
			case "PostgreSql":
				PostgreSqlParser.Limits = stacks == 0 ? PostgreSqlParser.ParserLimits.Default : PostgreSqlParser.ParserLimits.Default.WithMaxExtraStacks(stacks);
				break;
			case "StandardSql":
				SqlStandardParser.Limits = stacks == 0 ? SqlStandardParser.ParserLimits.Default : SqlStandardParser.ParserLimits.Default.WithMaxExtraStacks(stacks);
				break;
			case "Sql92":
				Sql92Parser.Limits = stacks == 0 ? Sql92Parser.ParserLimits.Default : Sql92Parser.ParserLimits.Default.WithMaxExtraStacks(stacks);
				break;
			default:
				TransactSqlParser.Limits = stacks == 0 ? TransactSqlParser.ParserLimits.Default : TransactSqlParser.ParserLimits.Default.WithMaxExtraStacks(stacks);
				break;
		}
	}

	/// <summary>A thread whose stack runs low early, so that a deep reading moves.</summary>
	static Thread Reader(Action read, Action<Exception?> done)
	{
		return new Thread(() =>
		{
			try
			{
				read();
				done(null);
			}
			catch (Exception caught)
			{
				done(caught);
			}
		}, 256 * 1024);
	}

	/// <summary>Reads on such a thread; what it threw, or null.</summary>
	static Exception? Read(Action read)
	{
		Exception? thrown = null;

		var thread = Reader(read, caught => thrown = caught);

		thread.Start();
		thread.Join();

		return thrown;
	}
}
