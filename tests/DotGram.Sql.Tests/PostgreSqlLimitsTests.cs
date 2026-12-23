using System;
using System.Threading;

using DotGram.Sql.PostgreSql;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// <see cref="PostgreSqlParser.Limits"/> is the one setting of both doors: the located reading is a compilation of its
/// own, and reads the limits of the class it is nested in.
/// </summary>
/// <remarks>
/// Run alone: the limits are the process's, and a PostgreSQL test beside these would read them.
/// </remarks>
[Collection(typeof(Alone))]
[Trait("Stack", "small")]
public sealed class PostgreSqlLimitsTests
{
	/// <summary>
	/// The collection xunit runs after every parallel one, with nothing beside it.
	/// </summary>
	[CollectionDefinition(DisableParallelization = true)]
	public sealed class Alone;

	/// <summary>
	/// An expression nested past what the stack it is read on holds is read where nothing limits the extra stacks,
	/// and refused with <see cref="InsufficientExecutionStackException"/> by either door where the limits allow none.
	/// </summary>
	/// <remarks>
	/// The depth has to be past what the reading's own stack and one extra stack of 16 MiB hold at every tier the
	/// reading may run at, and the reading at the default limits before it is what tiers the located door up. A
	/// level is about 2.7 KiB at tier-0 and 0.8 KiB at tier-1: one extra stack holds some 6,000 levels of a cold
	/// door and some 21,000 of a warm one. At 20,000 the located door was refused only while its first reading had
	/// not been compiled again yet, which a fast machine finishes first and a CI runner sometimes does not.
	/// </remarks>
	[Fact]
	public void The_limits_of_the_parser_bound_the_located_reading()
	{
		const int depth = 100_000;

		var text = new string('(', depth) + "1" + new string(')', depth);

		Assert.Same(PostgreSqlParser.ParserLimits.Default, PostgreSqlParser.Limits);
		Assert.Null(Read(() => PostgreSqlParser.Located.ParseExpression(text)));

		try
		{
			PostgreSqlParser.Limits = PostgreSqlParser.Limits.WithMaxExtraStacks(1);

			Assert.IsType<InsufficientExecutionStackException>(Read(() => PostgreSqlParser.ParseExpression(text)));
			Assert.IsType<InsufficientExecutionStackException>(Read(() => PostgreSqlParser.Located.ParseExpression(text)));
		}
		finally
		{
			PostgreSqlParser.Limits = PostgreSqlParser.ParserLimits.Default;
		}

		Assert.Null(Read(() => PostgreSqlParser.Located.ParseExpression(text)));
	}

	/// <summary>Reads on a thread whose stack runs low early, so that the reading moves; what it threw, or null.</summary>
	static Exception? Read(Action read)
	{
		Exception? thrown = null;

		var thread = new Thread(() =>
		{
			try
			{
				read();
			}
			catch (Exception caught)
			{
				thrown = caught;
			}
		}, 256 * 1024);

		thread.Start();
		thread.Join();

		return thrown;
	}
}
