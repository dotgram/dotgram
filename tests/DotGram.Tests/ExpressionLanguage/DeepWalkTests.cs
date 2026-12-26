using System;
using System.Linq.Expressions;
using System.Text;
using System.Threading;

using DotGram.ExpressionLanguage;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// A text whose nesting is read by the generated parser, which carries a deep reading onto stacks of
/// its own, and is then walked by the language's own recursion — the conversions it weighs, the chain
/// of <c>?.</c> it builds, the initializers it unrolls, the tree it searches for what is still unbuilt —
/// is read on a small stack as on a large one: each of those walks goes on on a stack of its own where
/// the one it is on runs low.
/// </summary>
/// <remarks>
/// <para>
/// Before they did, every row here ended the process with a stack overflow on a thread of 256 KiB, and
/// on the 1 MiB main thread Windows gives a process, at depths between two and twenty thousand: the
/// chain at about 2,300 levels, the initializers at 2,150, the conditionals at 4,300, the two searches
/// of the finished tree between 5,000 and 20,000. A stack overflow is not an exception, so the row
/// that regresses takes the test host down with it, as every test of this trait does.
/// </para>
/// <para>
/// Twenty thousand levels is far past each of those on the smallest stack read here, and each row is
/// read in well under a second.
/// </para>
/// </remarks>
[Trait("Stack", "small")]
public sealed class DeepWalkTests
{
	const int Depth = 20_000;

	/// <summary>
	/// Each nest, read on a thread with 256 KiB of stack, is accepted and is worth what it says.
	/// </summary>
	[Theory]
	[InlineData("a chain of ?.",                                   typeof(string))]
	[InlineData("conditionals whose branches meet in no type",     typeof(object))]
	[InlineData("initializers of members inside members",          typeof(Box))]
	[InlineData("a deep sum beside a lambda that waits for a type", typeof(int))]
	[InlineData("a deep sum beside a switch that waits for a type", typeof(bool))]
	public void A_deep_nest_is_read_on_a_small_stack(string nest, Type worth)
	{
		var text  = Text(nest);
		var match = default(ExpressionParser.Match<LambdaExpression>);

		var failed = OnSmallStack(() => match = ExpressionParser.TryParse(text, typeof(Box).Assembly));

		Assert.Null(failed);
		Assert.True(match.IsSuccess, $"{nest}: refused: {(match.IsSuccess ? "" : match.Error)}");
		Assert.Equal(worth, match.Value!.ReturnType);
	}

	/// <summary>
	/// A type nested as deep as the text, which the runtime walks in native code when it binds the lambda's delegate, is
	/// bound on a thread with 256 KiB of stack. Each row ended the process there at five thousand levels; the flat tuple
	/// nests its twenty thousand elements seven to a level.
	/// </summary>
	/// <remarks>
	/// The type is never named here and the lambda never compiled: both are the runtime's recursion over the type too.
	/// </remarks>
	[Theory]
	[InlineData("tuples inside tuples")]
	[InlineData("lists inside lists")]
	[InlineData("a flat tuple of twenty thousand")]
	public void A_deep_type_is_bound_on_a_small_stack(string nest)
	{
		var text  = Typed(nest);
		var match = default(ExpressionParser.Match<LambdaExpression>);

		var failed = OnSmallStack(() => match = ExpressionParser.TryParse(text, typeof(Box).Assembly));

		Assert.Null(failed);
		Assert.True(match.IsSuccess, $"{nest}: refused: {(match.IsSuccess ? "" : match.Error)}");
		Assert.True(match.Value!.ReturnType.IsGenericType, nest);
	}

	/// <summary>The text of a type nest: five thousand levels, or twenty thousand elements in one tuple.</summary>
	static string Typed(string nest)
	{
		const int levels = 5_000;

		return nest switch
		{
			"tuples inside tuples"            => "(int x) => " + Repeated("(x, ", levels) + "x" + Repeated(")", levels),
			"lists inside lists"              => "using System.Collections.Generic; (int x) => default(" + Repeated("List<", levels) + "int" + Repeated(">", levels) + ")",
			"a flat tuple of twenty thousand" => "(int x) => (x" + Repeated(", x", Depth - 1) + ")",
			_                                 => throw new ArgumentOutOfRangeException(nameof(nest), nest, null),
		};
	}

	/// <summary>The text of a nest, <see cref="Depth"/> levels deep.</summary>
	static string Text(string nest)
	{
		return nest switch
		{
			"a chain of ?."                                    => "(string s) => s" + Repeated("?.Trim()", Depth),
			"conditionals whose branches meet in no type"      => "(bool b) => (object)(" + Repeated("b ? 1 : ", Depth) + "b)",
			"initializers of members inside members"           => "using DotGram.Tests.ExpressionLanguage; (Box b) => new Box { " + Repeated("Next = { ", Depth) + "Last = b" + Repeated(" }", Depth) + " }",
			"a deep sum beside a lambda that waits for a type" => "(int[] a, int x) => a.Sum(v => v) + " + Sum(),
			"a deep sum beside a switch that waits for a type" => "(int t, int x) => (object)(t switch { 1 => 1, _ => \"s\" }) == (object)" + Sum(),
			_                                                  => throw new ArgumentOutOfRangeException(nameof(nest), nest, null),
		};
	}

	/// <summary><c>(x + (x + … x))</c>, which the generated parser reads on stacks of its own.</summary>
	static string Sum()
	{
		return Repeated("(x + ", Depth) + "x" + Repeated(")", Depth);
	}

	static string Repeated(string piece, int count)
	{
		var built = new StringBuilder(piece.Length * count);

		for (var at = 0; at < count; at++)
			built.Append(piece);

		return built.ToString();
	}

	/// <summary>Runs <paramref name="work"/> on a thread of 256 KiB and answers with what it threw, if anything.</summary>
	static Exception? OnSmallStack(Action work)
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
			256 * 1024);

		thread.Start();
		thread.Join();

		return failed;
	}
}
