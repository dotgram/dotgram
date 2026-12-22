extern alias tape;

using System;
using System.Text;

using DotGram.ExpressionLanguage;

using TapeExpressions = tape::DotGram.ExpressionLanguage.ExpressionParser;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// A lambda whose parameters say no types is read again for every type a call could give them,
/// and a reading counts those readings and refuses past a quarter of the text's length and 32
/// more.
/// </summary>
/// <remarks>
/// <para>
/// Where a call can give a lambda's parameter two types, the body is read once for each, and a
/// lambda nested in that body is read twice for each of those readings: the innermost of
/// <c>d</c> such levels is read <c>2^d</c> times. The limit stops that at a few levels; a lambda
/// read once for each lambda written — a nest of LINQ calls, a long chain — stays far below it.
/// </para>
/// <para>
/// The refusal is the language's own: a failed match from <see cref="ExpressionParser.TryParse(string)"/>
/// and a <see cref="FormatException"/> from <see cref="ExpressionParser.Parse(string)"/>, both
/// saying what to write instead, and the same on the tape.
/// </para>
/// </remarks>
public sealed class LambdaRereadTests
{
	const string Head = "using DotGram.Tests.ExpressionLanguage; (int x) => ";

	const string Advice = "Give their parameters their types";

	[Fact]
	public void A_nest_of_calls_that_give_its_lambdas_two_types_is_refused_with_what_to_write()
	{
		// Twenty-four levels: read whole, that is 2^25 readings, which no test would live to see.
		var text = Nest("Retyped.Of(v => v + ", 24);

		var match = ExpressionParser.TryParse(text, typeof(LambdaRereadTests).Assembly);

		Assert.False(match.IsSuccess);
		Assert.Equal(ExpressionParser.Outcome.NoMatch, match.Outcome);
		Assert.Contains(Advice, match.Error, StringComparison.Ordinal);
		Assert.InRange(match.Position, Head.Length, text.Length - 1);

		var thrown = Assert.Throws<FormatException>(() => ExpressionParser.Parse(text, typeof(LambdaRereadTests).Assembly));

		Assert.Equal(match.Error, thrown.Message);
		Assert.Equal(match.Error, Immediate(text));
		Assert.Equal(match.Error, Tape(text));
	}

	[Fact]
	public void The_same_nest_with_its_parameters_typed_is_read_once_a_lambda()
	{
		var text = Nest("Retyped.Of((int v) => v + ", 24);

		Assert.True(ExpressionParser.TryParse(text, typeof(LambdaRereadTests).Assembly).IsSuccess);
		Assert.Equal("accepted", Immediate(text));
		Assert.Equal("accepted", Tape(text));
	}

	/// <summary>
	/// Nests of 64 lambdas that say no types, where each call gives its lambdas one type: read once
	/// a lambda, at most a third of what the limit allows.
	/// </summary>
	[Theory]
	[InlineData("a.Sum(v => v + ", "x", ")", "")]
	[InlineData("a.Select(v => ", "v", ").Count()", "")]
	[InlineData("a.Any(v => v > x && ", "x > 0", ")", "")]
	[InlineData("m.SelectMany(r => r.Select(v => v + ", "1", ")).Count()", "")]
	[InlineData("a.Where(w => w > 0).Select(v => v + ", "1", ").Count()", "")]
	[InlineData("a.Sum(v => a.Sum(w => w) + ", "v", ")", "")]
	[InlineData("a.Aggregate(0, (sum, v) => sum + ", "v", ")", "")]
	[InlineData("a.Sum(v => { return ", "v", "; })", "")]
	public void A_deep_nest_read_once_a_lambda_is_accepted(string open, string middle, string close, string tail)
	{
		var text = new StringBuilder("(int[] a, int[][] m, int x) => ");

		for (var level = 0; level < 64; level++)
			text.Append(open);

		text.Append(middle);

		for (var level = 0; level < 64; level++)
			text.Append(close);

		var read = text.Append(tail).ToString();

		Assert.True(ExpressionParser.TryParse(read, typeof(LambdaRereadTests).Assembly).IsSuccess, read);
		Assert.Equal("accepted", Immediate(read));
		Assert.Equal("accepted", Tape(read));
	}

	/// <summary>
	/// An interpolated string is counted once for each time it is built, however many holes it
	/// has: 300 holes in a text of about 900 characters are well past what the limit would allow
	/// if each were counted.
	/// </summary>
	[Fact]
	public void A_string_is_counted_once_however_many_holes_it_has()
	{
		var text = new StringBuilder("(int x) => $\"");

		for (var hole = 0; hole < 300; hole++)
			text.Append("{x}");

		var read = text.Append('"').ToString();

		Assert.True(ExpressionParser.TryParse(read, typeof(LambdaRereadTests).Assembly).IsSuccess);
		Assert.Equal("accepted", Immediate(read));
		Assert.Equal("accepted", Tape(read));
	}

	/// <summary>
	/// Six levels of two types each read the bodies 2 + 4 + … + 64 = 126 times; a text of 376
	/// characters allows exactly that many, and one of 375 allows one fewer.
	/// </summary>
	/// <remarks>
	/// The text is the same nest with spaces after it, which change nothing but the length the
	/// limit is worked out from.
	/// </remarks>
	[Theory]
	[InlineData(376, true)]
	[InlineData(379, true)]
	[InlineData(375, false)]
	[InlineData(372, false)]
	public void The_limit_is_a_quarter_of_the_length_and_32(int length, bool accepted)
	{
		var nest = Nest("Retyped.Of(v => v + ", 6);

		Assert.True(nest.Length <= 372, $"The nest is {nest.Length} characters, more than the shortest text it is padded to.");

		var text = nest.PadRight(length);

		Assert.Equal(accepted, ExpressionParser.TryParse(text, typeof(LambdaRereadTests).Assembly).IsSuccess);
		Assert.Equal(accepted, Immediate(text) == "accepted");
		Assert.Equal(accepted, Tape(text) == "accepted");
	}

	/// <summary>
	/// Eight levels of two types each around a body of 2,000 characters: 510 readings, fewer
	/// than the 586 a text of 2,216 characters allows, but the innermost body is read 256
	/// times: some 460 times the text's length in characters read again.
	/// </summary>
	/// <remarks>
	/// Counted by readings alone, such a nest grows its cost with the square of the text: the
	/// longer the body, the more levels the count allows around it.
	/// </remarks>
	[Fact]
	public void A_few_levels_around_a_long_body_are_refused_for_the_characters_they_read_again()
	{
		var text = Nest("Retyped.Of(v => v + ", 8, string.Join(" + ", new string('x', 500).ToCharArray()));

		var match = ExpressionParser.TryParse(text, typeof(LambdaRereadTests).Assembly);

		Assert.False(match.IsSuccess, $"Accepted {text.Length} characters.");
		Assert.Contains(Advice, match.Error, StringComparison.Ordinal);
		Assert.Equal(match.Error, Immediate(text));
		Assert.Equal(match.Error, Tape(text));
	}

	static string Nest(string open, int levels, string middle = "x")
	{
		var text = new StringBuilder(Head);

		for (var level = 0; level < levels; level++)
			text.Append(open);

		text.Append(middle);

		for (var level = 0; level < levels; level++)
			text.Append(')');

		return text.ToString();
	}

	/// <summary>What the immediate reading answers: "accepted", or the message it refused with.</summary>
	/// <remarks>
	/// The limit is passed while a call is built, and a construction that refuses throws on either
	/// carrier; where the parse went on and failed or even succeeded after that, the state still
	/// says what it was refused for.
	/// </remarks>
	static string Immediate(string text)
	{
		var state = new ExpressionParser.State(typeof(LambdaRereadTests).Assembly) { Text = text };

		try
		{
			var match = ExpressionParser.TryParseLambda(text, state);

			return match.IsSuccess && state.Overread is null ? "accepted" : state.Overread ?? match.Error!;
		}
		catch (FormatException thrown)
		{
			return thrown.Message;
		}
	}

	/// <summary>The same on the tape, whose constructions run after the parse.</summary>
	static string Tape(string text)
	{
		var state = new TapeExpressions.State(typeof(LambdaRereadTests).Assembly) { Text = text };

		try
		{
			var match = TapeExpressions.Tape.TryParseLambda(text, state);

			return match.IsSuccess && state.Overread is null ? "accepted" : state.Overread ?? match.Error!;
		}
		catch (FormatException thrown)
		{
			return thrown.Message;
		}
	}
}

/// <summary>A call that gives its lambda's parameter one of two types, and so reads the lambda once for each.</summary>
/// <remarks>
/// Only <c>int</c> fits a body that adds an <c>int</c> and gives one back: with <c>long</c> the
/// sum is a <c>long</c>, which does not convert. So each level is read twice and settles on one.
/// </remarks>
public static class Retyped
{
	public static int Of(Func<int, int> body)
	{
		return body(1);
	}

	public static int Of(Func<long, int> body)
	{
		return body(1);
	}
}
