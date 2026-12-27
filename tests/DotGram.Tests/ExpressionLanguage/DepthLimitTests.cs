using System;
using System.Linq.Expressions;
using System.Text;
using System.Threading;

using DotGram.ExpressionLanguage;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// <c>ExpressionParser.ParserLimits.MaxDepth</c>: no limit until a program sets one; set, a text nested that many
/// levels is read and one level more is refused with <c>InsufficientExecutionStackException</c> — a nest the reading
/// reads, and a type the text makes in a loop the reading does not count (a rank, a step of a chain), alike.
/// </summary>
/// <remarks>
/// <para>
/// The second half is what makes the limit enough on a small stack: the runtime names, compares, compiles and runs a
/// deeply nested type by recursion of its own, and a few hundred levels of one ended the process on a thread of
/// 256 KiB — in the message of an operator the type does not have, as much as anywhere.
/// </para>
/// <para>
/// Run alone: the limits are the process's, and a test of the language beside these would read them.
/// </para>
/// </remarks>
[Collection(typeof(Alone))]
[Trait("Stack", "small")]
public sealed class DepthLimitTests
{
	/// <summary>The collection xunit runs after every parallel one, with nothing beside it.</summary>
	[CollectionDefinition(DisableParallelization = true)]
	public sealed class Alone;

	/// <summary>No limit until a program sets one, and a nest as deep as the stack allows is read.</summary>
	[Fact]
	public void There_is_no_limit_until_one_is_set()
	{
		Assert.Same(ExpressionParser.ParserLimits.Default, ExpressionParser.Limits);
		Assert.Equal(int.MaxValue, ExpressionParser.Limits.MaxDepth);

		var match = default(ExpressionParser.Match<LambdaExpression>);

		Assert.Null(OnSmallStack(() => match = ExpressionParser.TryParse(Nest("parentheses", 5_000), typeof(DepthLimitTests).Assembly)));
		Assert.True(match.IsSuccess);
	}

	/// <summary>
	/// Each nest is as many levels as it is written deep: <c>D</c> of them are read, and the one past them is
	/// refused, by <c>Parse</c> and <c>TryParse</c> alike, in words that name the limit. A flat tuple is a level
	/// for every seven elements, which is how deep its type nests; a hole of an interpolated string is a level,
	/// though a reading of its own reads it.
	/// </summary>
	[Theory]
	[InlineData("parentheses")]
	[InlineData("calls")]
	[InlineData("tuples")]
	[InlineData("a flat tuple")]
	[InlineData("generic arguments")]
	[InlineData("ranks")]
	[InlineData("a chain that deepens its type")]
	[InlineData("holes of strings in holes")]
	public void D_levels_are_read_and_the_next_is_refused(string nest)
	{
		const int Depth = 64;

		var assembly = typeof(DepthLimitTests).Assembly;

		try
		{
			ExpressionParser.Limits = ExpressionParser.Limits.WithMaxDepth(Depth);

			Assert.True(ExpressionParser.TryParse(Nest(nest, Depth), assembly).IsSuccess, nest);

			var refused = Assert.Throws<InsufficientExecutionStackException>(() => ExpressionParser.Parse(Nest(nest, Depth + 1), assembly));

			Assert.Contains("deeper than MaxDepth allows (64 levels)", refused.Message, StringComparison.Ordinal);
			Assert.Throws<InsufficientExecutionStackException>(() => ExpressionParser.TryParse(Nest(nest, Depth + 1), assembly));
		}
		finally
		{
			ExpressionParser.Limits = ExpressionParser.ParserLimits.Default;
		}
	}

	/// <summary>
	/// The texts that ended the process on a thread of 256 KiB are refused there with the limit at 128: a type a few
	/// hundred ranks deep the runtime names in the message of an operator it does not have, the same for a tuple
	/// compared with itself, an array of a tuple ten thousand deep, and a deep tuple compiled and run.
	/// </summary>
	[Theory]
	[InlineData("() => default(int[] × 400) + 1")]
	[InlineData("a tuple 300 deep == itself")]
	[InlineData("new[] { a tuple 10,000 deep }")]
	[InlineData("a tuple 3,000 deep, compiled")]
	[InlineData("a tuple 1,000 deep, compiled and run")]
	[InlineData("a flat tuple of 2,100 == itself")]
	public void What_ended_the_process_is_refused_on_a_small_stack(string text)
	{
		try
		{
			ExpressionParser.Limits = ExpressionParser.Limits.WithMaxDepth(128);

			Assert.IsType<InsufficientExecutionStackException>(OnSmallStack(() => Run(text)));
		}
		finally
		{
			ExpressionParser.Limits = ExpressionParser.ParserLimits.Default;
		}
	}

	/// <summary>
	/// And at the limit itself, 128, each of them is built, compiled and run on that stack: the limit is one a host can
	/// use there, and not only one that refuses. A flat tuple at the limit, of 896 elements, is the one exception in
	/// running: building its value takes stack that grows with the square of its length, and it runs on 1 MiB. At 64,
	/// every one of these shapes runs on 256 KiB. That is a statement about depth: the limit bounds neither how large a
	/// value is nor how long a run of <c>&amp;&amp;</c> the runtime compiles.
	/// </summary>
	[Theory]
	[InlineData("parentheses")]
	[InlineData("calls")]
	[InlineData("tuples")]
	[InlineData("a flat tuple")]
	[InlineData("generic arguments")]
	[InlineData("ranks")]
	[InlineData("a chain that deepens its type")]
	[InlineData("holes of strings in holes")]
	public void A_nest_at_the_limit_is_compiled_and_run_on_a_small_stack(string nest)
	{
		try
		{
			ExpressionParser.Limits = ExpressionParser.Limits.WithMaxDepth(128);

			var compiled = default(Delegate);

			Assert.Null(OnSmallStack(() => compiled = ExpressionParser.Parse(Nest(nest, 128), typeof(DepthLimitTests).Assembly).Compile()));
			Assert.Null(OnSmallStack(() => compiled!.DynamicInvoke(0), nest == "a flat tuple" ? 1024 * 1024 : SmallStack));

			ExpressionParser.Limits = ExpressionParser.Limits.WithMaxDepth(64);

			Assert.Null(OnSmallStack(() => ExpressionParser.Parse(Nest(nest, 64), typeof(DepthLimitTests).Assembly).Compile().DynamicInvoke(0)));
		}
		finally
		{
			ExpressionParser.Limits = ExpressionParser.ParserLimits.Default;
		}
	}

	/// <summary>
	/// What a hole holds is read with the levels the holes around it left: with the limit at <c>D</c>, the hole is a
	/// level and holds <c>D - 1</c> more and not one more, the levels of the text around the string not taken off.
	/// </summary>
	[Fact]
	public void A_hole_is_read_with_the_levels_the_holes_around_it_left()
	{
		const int Depth = 64;

		var assembly = typeof(DepthLimitTests).Assembly;

		try
		{
			ExpressionParser.Limits = ExpressionParser.Limits.WithMaxDepth(Depth);

			Assert.True(ExpressionParser.TryParse(Hole(Depth - 1), assembly).IsSuccess);
			Assert.Throws<InsufficientExecutionStackException>(() => ExpressionParser.Parse(Hole(Depth), assembly));
		}
		finally
		{
			ExpressionParser.Limits = ExpressionParser.ParserLimits.Default;
		}

		static string Hole(int calls)
		{
			return "(int x) => $\"{" + Repeated("Math.Abs(", calls) + "x" + Repeated(")", calls) + "}\"";
		}
	}

	/// <summary>
	/// Nests that a reading of their own reads — strings in holes, lambdas whose bodies are read again once their
	/// parameters have types, each beneath a few calls — are refused at the limit, and not read as deep as written
	/// at the square of the depth in time.
	/// </summary>
	[Theory]
	[InlineData("8,000 holes, a call around each")]
	[InlineData("100 holes, a hundred calls around each")]
	[InlineData("200 lambdas in lambdas")]
	public void Nests_read_by_readings_of_their_own_are_refused_at_the_limit(string text)
	{
		const int Depth = 64;

		var assembly = typeof(DepthLimitTests).Assembly;
		var written  = text switch
		{
			"8,000 holes, a call around each"        => Holes(8_000, 1),
			"100 holes, a hundred calls around each" => Holes(100, 100),
			"200 lambdas in lambdas"                 => Lambdas(200),
			_                                        => throw new ArgumentOutOfRangeException(nameof(text), text, null),
		};

		try
		{
			ExpressionParser.Limits = ExpressionParser.Limits.WithMaxDepth(Depth);

			Assert.Throws<InsufficientExecutionStackException>(() => ExpressionParser.Parse(written, assembly));
			Assert.Throws<InsufficientExecutionStackException>(() => ExpressionParser.TryParse(written, assembly));
			Assert.True(ExpressionParser.TryParse(Lambdas(8), assembly).IsSuccess);
		}
		finally
		{
			ExpressionParser.Limits = ExpressionParser.ParserLimits.Default;
		}

		static string Holes(int holes, int calls)
		{
			var built = "x";

			for (var at = 0; at < holes; at++)
				built = Repeated("Math.Abs(", calls) + "$\"{" + built + "}\".Length" + Repeated(")", calls);

			return "(int x) => " + built;
		}

		static string Lambdas(int count)
		{
			var built = "x";

			for (var at = count - 1; at >= 0; at--)
				built = "new[] { x }.Select(y" + at + " => " + built + ").First()";

			return "(int x) => " + built;
		}
	}

	/// <summary>
	/// A refusal says the limit the user set, whichever reading raised it: one inside a hole was left fewer levels,
	/// and does not name those. A limit of one is "1 level".
	/// </summary>
	[Theory]
	[InlineData(128, "holes of strings in holes", "(128 levels)")]
	[InlineData(128, "parentheses", "(128 levels)")]
	[InlineData(1,   "holes of strings in holes", "(1 level)")]
	[InlineData(1,   "parentheses", "(1 level)")]
	public void A_refusal_names_the_limit_that_was_set(int depth, string nest, string said)
	{
		var assembly = typeof(DepthLimitTests).Assembly;

		try
		{
			ExpressionParser.Limits = ExpressionParser.Limits.WithMaxDepth(depth);

			var refused = Assert.Throws<InsufficientExecutionStackException>(() => ExpressionParser.Parse(Nest(nest, depth + 1), assembly));

			Assert.Contains("deeper than MaxDepth allows " + said, refused.Message, StringComparison.Ordinal);

			var inner = Assert.Throws<InsufficientExecutionStackException>(() => ExpressionParser.Parse(Within(depth), assembly));

			Assert.Contains("deeper than MaxDepth allows " + said, inner.Message, StringComparison.Ordinal);
		}
		finally
		{
			ExpressionParser.Limits = ExpressionParser.ParserLimits.Default;
		}

		static string Within(int depth)
		{
			return "(int x) => $\"{" + Repeated("Math.Abs(", depth + 1) + "x" + Repeated(")", depth + 1) + "}\"";
		}
	}

	/// <summary>A value below one is no limit to set.</summary>
	[Fact]
	public void A_limit_below_one_is_refused()
	{
		Assert.Throws<ArgumentOutOfRangeException>(static () => ExpressionParser.Limits.WithMaxDepth(0));
		Assert.Equal(1, ExpressionParser.Limits.WithMaxDepth(1).MaxDepth);
		Assert.Equal(ExpressionParser.Limits.MaxExtraStacks, ExpressionParser.Limits.WithMaxDepth(1).MaxExtraStacks);
	}

	/// <summary>A text <paramref name="levels"/> deep in that nest, over one <c>int x</c>.</summary>
	static string Nest(string nest, int levels)
	{
		return nest switch
		{
			"parentheses"                   => "(int x) => " + Repeated("(", levels) + "x" + Repeated(")", levels),
			"calls"                         => "(int x) => " + Repeated("Math.Abs(", levels) + "x" + Repeated(")", levels),
			"tuples"                        => "(int x) => " + Tuple(levels),
			"a flat tuple"                  => "(int x) => " + Flat("x", 7 * levels),
			"generic arguments"             => "(int x) => default(" + Repeated("System.Collections.Generic.List<", levels) + "int" + Repeated(">", levels) + ")",
			"ranks"                         => "(int x) => default(int" + Repeated("[]", levels) + ")",
			"a chain that deepens its type" => "(int x) => new[] { x }" + Repeated(".Select(y => new[] { y })", levels - 1),
			"holes of strings in holes"     => "(int x) => " + Repeated("$\"{", levels) + "x" + Repeated("}\"", levels),
			_                               => throw new ArgumentOutOfRangeException(nameof(nest), nest, null),
		};
	}

	/// <summary>Reads, compiles or runs one of the texts that ended the process.</summary>
	static void Run(string text)
	{
		var assembly = typeof(DepthLimitTests).Assembly;

		switch (text)
		{
			case "() => default(int[] × 400) + 1":
				ExpressionParser.Parse("() => default(int" + Repeated("[]", 400) + ") + 1", assembly);
				break;

			case "a tuple 300 deep == itself":
				ExpressionParser.Parse("() => " + Tuple(300) + " == " + Tuple(300), assembly);
				break;

			case "new[] { a tuple 10,000 deep }":
				ExpressionParser.Parse("() => new[] { " + Tuple(10_000) + " }", assembly);
				break;

			case "a tuple 3,000 deep, compiled":
				ExpressionParser.Compile<Func<object>>("() => " + Tuple(3_000), assembly);
				break;

			case "a tuple 1,000 deep, compiled and run":
				ExpressionParser.Compile<Func<object>>("() => " + Tuple(1_000), assembly)();
				break;

			case "a flat tuple of 2,100 == itself":
				ExpressionParser.Parse("() => " + Flat("1", 2_100) + " == " + Flat("1", 2_100), assembly);
				break;

			default:
				throw new ArgumentOutOfRangeException(nameof(text), text, null);
		}
	}

	/// <summary><c>((1, 1), 1)</c> and so on: a tuple whose first element is a tuple, <paramref name="levels"/> deep.</summary>
	static string Tuple(int levels)
	{
		return Repeated("(", levels) + "1" + Repeated(", 1)", levels);
	}

	/// <summary><c>(x, x, …)</c>: a tuple of <paramref name="count"/> elements, whose type nests a level for every seven.</summary>
	static string Flat(string element, int count)
	{
		var built = new StringBuilder("(");

		for (var at = 0; at < count; at++)
			built.Append(at == 0 ? "" : ", ").Append(element);

		return built.Append(')').ToString();
	}

	static string Repeated(string piece, int count)
	{
		var built = new StringBuilder(piece.Length * count);

		for (var at = 0; at < count; at++)
			built.Append(piece);

		return built.ToString();
	}

	/// <summary>The stack the texts that ended the process ended it on.</summary>
	const int SmallStack = 256 * 1024;

	/// <summary>Runs <paramref name="work"/> on a thread of 256 KiB, or <paramref name="stack"/>, and answers with what it threw, if anything.</summary>
	static Exception? OnSmallStack(Action work, int stack = SmallStack)
	{
		Exception? failed = null;

		var thread = new Thread(
			() =>
			{
				try
				{
					work();
				}
				catch (Exception thrown)
				{
					failed = thrown;
				}
			},
			stack);

		thread.Start();
		thread.Join();

		return failed;
	}
}
