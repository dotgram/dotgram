using System;
using System.Globalization;
using System.Threading;

using DotGram.Sql;

using Xunit;

namespace DotGram.Sql.Tests;

/// <summary>
/// <c>SqlMatch&lt;T&gt;.ToString</c>: the outcome, where it was said, then the value or why there is none.
/// </summary>
public sealed class SqlMatchToStringTests
{
	/// <summary>A value read is written after its position, as its own text.</summary>
	[Fact]
	public void A_value_read_is_written_after_its_position()
	{
		var match = SqlParser.TransactSql().TryParseStatement("SELECT 1");

		Assert.True(match.IsSuccess);
		Assert.Equal("Success at 0: " + match.Value, match.ToString());
	}

	/// <summary>A refusal is written with the outcome, the position and the error.</summary>
	[Theory]
	[InlineData("SELECT 1 FROM )", SqlOutcome.NoMatch)]
	[InlineData("SELECT 1 FROM",   SqlOutcome.Incomplete)]
	public void A_refusal_is_written_with_its_error(string text, SqlOutcome outcome)
	{
		var match = SqlParser.TransactSql().TryParseStatement(text);

		Assert.Equal(outcome, match.Outcome);
		Assert.NotNull(match.Error);
		Assert.Equal(outcome + " at " + match.Position.ToString(CultureInfo.InvariantCulture) + ": " + match.Error, match.ToString());
	}

	/// <summary>The position is written as the invariant culture writes it, whatever the thread's culture.</summary>
	[Fact]
	public void The_text_does_not_depend_on_the_culture()
	{
		var match = SqlParser.TransactSql().TryParseStatement("SELECT 1 FROM )");
		var saved = Thread.CurrentThread.CurrentCulture;

		try
		{
			Thread.CurrentThread.CurrentCulture = new CultureInfo("ar-SA");

			Assert.Equal(match.ToString(), match.ToString().Replace('٠', '0'));
			Assert.StartsWith("NoMatch at " + match.Position.ToString(CultureInfo.InvariantCulture) + ": ", match.ToString());
		}
		finally
		{
			Thread.CurrentThread.CurrentCulture = saved;
		}
	}

	/// <summary>A match nothing was asked of says only the outcome and the position.</summary>
	[Fact]
	public void A_default_match_says_only_where()
	{
		Assert.Equal("NoMatch at 0", default(SqlMatch<string>).ToString());
	}
}
