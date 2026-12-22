extern alias tape;

using System;
using System.Globalization;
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

	/// <summary>
	/// A name declared by each of many lambdas side by side is looked up in a number of places
	/// proportional to them, at every use of it and wherever the use stands.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A lookup of a name passes over every declaration of it whose block ends before the use. The
	/// parameter of an untyped lambda is read as a name before the lambda is known to be one, and
	/// there every earlier lambda's parameter of that name was passed over again, so a text of n of
	/// them looked at n² places; so did a typed text whose lambdas use a name of the lambda around
	/// them that each other lambda declares again.
	/// </para>
	/// <para>
	/// Counted by <c>State.Places</c>. The same lambdas each with a name of its own, and the same
	/// with typed parameters, are the controls: they never passed over anything.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData("one name in every lambda", "(int[] a) => ", "a.Sum(v => v)")]
	[InlineData("a name of its own in every lambda", "(int[] a) => ", "a.Sum(v{0} => v{0})")]
	[InlineData("one name in every lambda, typed", "(int[] a) => ", "a.Sum((int v) => v)")]
	[InlineData("a name of the lambda around, declared again beside each use",
		"(int[] a, int x) => ", "a.Sum((int x) => x) + a.Sum((int y) => x + y)")]
	public void A_name_declared_in_every_lambda_is_looked_up_in_what_there_is(string what, string head, string copy)
	{
		var small = Text(head, copy, " + ", "", 64);
		var large = Text(head, copy, " + ", "", 256);

		var immediate = (Small: Looked(small, tape: false), Large: Looked(large, tape: false));
		var onTape    = (Small: Looked(small, tape: true),  Large: Looked(large, tape: true));

		Assert.True(
			immediate.Large <= immediate.Small * 8,
			$"{what}: 64 copies looked at {immediate.Small:N0} places and 256 at {immediate.Large:N0}, a factor of " +
			$"{(double)immediate.Large / immediate.Small:F1}. A lookup may cost what is in scope, never every lambda before it.");

		Assert.True(
			onTape.Large <= onTape.Small * 8,
			$"{what}, on the tape: 64 copies looked at {onTape.Small:N0} places and 256 at {onTape.Large:N0}, a factor of " +
			$"{(double)onTape.Large / onTape.Small:F1}.");
	}

	/// <summary>
	/// A variable declared after many blocks, with one more after it, is found at every use in a
	/// number of steps that does not grow with the blocks before it.
	/// </summary>
	/// <remarks>
	/// Which block holds the declaration is asked at every use, and where none does, the answer was
	/// worked out again by walking back over every block before it: a text of n blocks and n uses
	/// looked at n² of them.
	/// </remarks>
	[Fact]
	public void A_declaration_after_many_blocks_is_found_in_what_there_is()
	{
		var small = Walled(64);
		var large = Walled(256);

		var immediate = (Small: Looked(small, tape: false), Large: Looked(large, tape: false));
		var onTape    = (Small: Looked(small, tape: true),  Large: Looked(large, tape: true));

		Assert.True(
			immediate.Large <= immediate.Small * 8,
			$"64 blocks and uses looked at {immediate.Small:N0} places and 256 at {immediate.Large:N0}, a factor of " +
			$"{(double)immediate.Large / immediate.Small:F1}.");

		Assert.True(
			onTape.Large <= onTape.Small * 8,
			$"On the tape: 64 blocks and uses looked at {onTape.Small:N0} places and 256 at {onTape.Large:N0}, a factor of " +
			$"{(double)onTape.Large / onTape.Small:F1}.");
	}

	static string Walled(int copies)
	{
		var text = new StringBuilder("(int[] a) => { ");

		for (var at = 0; at < copies; at++)
			text.Append("a.Sum((int v) => v); ");

		text.Append("int s = 0; a.Sum((int v) => v); return s");

		for (var at = 1; at < copies; at++)
			text.Append(" + s");

		return text.Append("; }").ToString();
	}

	static long Looked(string text, bool tape)
	{
		if (tape)
		{
			var state = new TapeExpressions.State(typeof(UntypedLambdaScalingTests).Assembly) { Text = text };

			Assert.True(TapeExpressions.Tape.TryParseLambda(text, state).IsSuccess);

			return state.Places;
		}
		else
		{
			var state = new ExpressionParser.State(typeof(UntypedLambdaScalingTests).Assembly) { Text = text };

			Assert.True(ExpressionParser.TryParseLambda(text, state).IsSuccess);

			return state.Places;
		}
	}

	static string Text(string head, string copy, string between, string tail, int copies)
	{
		var text = new StringBuilder(head);

		for (var at = 0; at < copies; at++)
		{
			if (at > 0)
				text.Append(between);

			// "{0}" in a copy is its number, for a name of its own; the other copies have braces of their own.
			text.Append(copy.Contains("{0}") ? string.Format(CultureInfo.InvariantCulture, copy, at) : copy);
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
