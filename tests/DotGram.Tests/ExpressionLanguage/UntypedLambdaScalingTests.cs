extern alias tape;

using System;
using System.Text;

using DotGram.ExpressionLanguage;

using TapeExpressions = tape::DotGram.ExpressionLanguage.ExpressionParser;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// A text of many lambdas that say no types looks at a number of entries proportional to the
/// lambdas in it, however many came before each one.
/// </summary>
/// <remarks>
/// <para>
/// A lambda read before its types are known is written down, so that the end of its body, the
/// types it is given and the <c>var</c>s inside it can be answered for. Those answers used to walk
/// every lambda written down so far, the ones long finished included, so a text of n such lambdas
/// cost n² whether they stood side by side or nested: 16,000 of them side by side took seconds where
/// the same lambdas with typed parameters took a quarter of one.
/// </para>
/// <para>
/// Counted by the entries looked at (<c>State.Visited</c>), on both carriers, at a number of
/// copies and at four times as many: a reading that grows with the text stays well under eight
/// times, and one that walks everything written before is sixteen times.
/// </para>
/// </remarks>
public sealed class UntypedLambdaScalingTests
{
	[Theory]
	[InlineData("lambdas side by side", "(int[] a) => ", "a.Sum(v => v)", " + ", "")]
	[InlineData("lambdas side by side whose bodies declare with var",
		"(int[] a) => ", "a.Sum(v => { var w = v; return w; })", " + ", "")]
	[InlineData("nests of eight lambdas side by side",
		"(int[] a, int x) => ", "a.Sum(v => v + a.Sum(v => v + a.Sum(v => v + a.Sum(v => v + " +
		"a.Sum(v => v + a.Sum(v => v + a.Sum(v => v + a.Sum(v => v + x))))))))", " + ", "")]
	[InlineData("statements in a block, each a nest of four lambdas",
		"(int[] a, int x) => { int s = 0; ", "s += a.Sum(v => v + a.Sum(v => v + a.Sum(v => v + a.Sum(v => x))));",
		" ", " return s; }")]
	[InlineData("a chain of calls",
		"(int[] a) => a", ".Where(v => v > 0).Select(v => v + 1)", "", ".Count()")]
	public void Lambdas_that_say_no_types_cost_what_there_are_of_them(
		string what, string head, string copy, string between, string tail)
	{
		var small = Text(head, copy, between, tail, 64);
		var large = Text(head, copy, between, tail, 256);

		var immediate = (Small: Immediate(small), Large: Immediate(large));
		var onTape    = (Small: Tape(small),      Large: Tape(large));

		Assert.True(
			immediate.Large <= immediate.Small * 8,
			$"{what}: 64 copies looked at {immediate.Small:N0} entries and 256 at {immediate.Large:N0}, a factor of " +
			$"{(double)immediate.Large / immediate.Small:F1}. A lambda may cost a constant, never the lambdas before it.");

		Assert.True(
			onTape.Large <= onTape.Small * 8,
			$"{what}, on the tape: 64 copies looked at {onTape.Small:N0} entries and 256 at {onTape.Large:N0}, a factor of " +
			$"{(double)onTape.Large / onTape.Small:F1}.");
	}

	static string Text(string head, string copy, string between, string tail, int copies)
	{
		var text = new StringBuilder(head);

		for (var at = 0; at < copies; at++)
		{
			if (at > 0)
				text.Append(between);

			text.Append(copy);
		}

		return text.Append(tail).ToString();
	}

	static long Immediate(string text)
	{
		var state = new ExpressionParser.State(typeof(UntypedLambdaScalingTests).Assembly) { Text = text };
		var match = ExpressionParser.TryParseLambda(text, state);

		Assert.True(match.IsSuccess, match.Error);

		return state.Visited;
	}

	static long Tape(string text)
	{
		var state = new TapeExpressions.State(typeof(UntypedLambdaScalingTests).Assembly) { Text = text };
		var match = TapeExpressions.Tape.TryParseLambda(text, state);

		Assert.True(match.IsSuccess, match.Error);

		return state.Visited;
	}
}
