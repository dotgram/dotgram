extern alias tape;

using System;
using System.Globalization;
using System.Text;

using DotGram.ExpressionLanguage;

using TapeExpressions = tape::DotGram.ExpressionLanguage.ExpressionParser;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// Blocks one inside another are read in a number of steps proportional to the blocks, and a
/// block read more than once is written down once.
/// </summary>
/// <remarks>
/// <para>
/// A block is written down when it closes, which is after every block inside it. The blocks were
/// kept in a list in the order they begin, so each was put in before all it holds, and what a
/// block declares was found by reading every declaration inside its extent, the ones of the
/// blocks inside it included: n blocks one inside another moved n² entries and read n²
/// declarations. 65,000 blocks one inside another, each declaring a variable, took 28 seconds.
/// </para>
/// <para>
/// A lambda that says no types has its body read before the types are known and again after,
/// and every lambda inside it is read each time. Each reading wrote the same blocks down again,
/// so a nest of n such lambdas kept n²/2 extents where the text has n, and put them in order
/// again after every reading taken back: 4,000 of them, a text of 100 KB, took 12 seconds to
/// refuse.
/// </para>
/// <para>
/// Counted, on both carriers: the places looked at (<c>State.Places</c>, which every step over
/// the blocks adds to) at a depth and at four times that depth, which a reading that grows with
/// the text keeps well under eight times and one that reads every inner block again makes
/// sixteen; and the extents written down (<c>State.Extents</c>), which are the blocks the text
/// has.
/// </para>
/// </remarks>
public sealed class NestedScopeScalingTests
{
	[Theory]
	[InlineData("blocks, each declaring a variable", "(int x) => ", "{ int v# = x; ", "return x;", " }", "")]
	[InlineData("for loops", "(int x) => { ", "for (int i# = 0; i# < 1; i#++) { ", "x = 1;", " }", " return x; }")]
	[InlineData("foreach loops", "(int[] a, int x) => { ", "foreach (var e# in a) { ", "x = 1;", " }", " return x; }")]
	[InlineData("try blocks, each with a handler",
		"(int x) => { ", "try { ", "x = 1;", " } catch (Exception e#) { x = 2; }", " return x; }")]
	public void Blocks_one_inside_another_cost_what_there_are_of_them(
		string what, string head, string open, string core, string close, string tail)
	{
		var small = Nested(head, open, core, close, tail, 64);
		var large = Nested(head, open, core, close, tail, 256);

		DeepCallGraphs.OnThread(
			() =>
			{
				var immediate = (Small: Read(small, tape: false), Large: Read(large, tape: false));
				var onTape    = (Small: Read(small, tape: true),  Large: Read(large, tape: true));

				Assert.True(
					immediate.Small.Accepted && immediate.Large.Accepted && onTape.Small.Accepted && onTape.Large.Accepted,
					$"{what}: a nest of them was refused.");

				Assert.True(
					immediate.Large.Places <= immediate.Small.Places * 8,
					$"{what}: 64 deep looked at {immediate.Small.Places:N0} places and 256 deep at {immediate.Large.Places:N0}, " +
					$"a factor of {(double)immediate.Large.Places / immediate.Small.Places:F1}. A block may cost what it holds " +
					"itself, never the blocks inside it.");

				Assert.True(
					onTape.Large.Places <= onTape.Small.Places * 8,
					$"{what}, on the tape: 64 deep looked at {onTape.Small.Places:N0} places and 256 deep at " +
					$"{onTape.Large.Places:N0}, a factor of {(double)onTape.Large.Places / onTape.Small.Places:F1}.");
			},
			16 << 20);
	}

	/// <summary>
	/// A nest of lambdas that say no types, each read again for every one around it, writes down
	/// one extent for each block the text has.
	/// </summary>
	[Theory]
	[InlineData("lambdas worth an expression", "a.Sum(v# => v# + ", ")", 1)]
	[InlineData("lambdas whose body is a block", "a.Sum(v# => { return v# + ", "; })", 2)]
	[InlineData("lambdas whose body declares in a block of its own", "a.Sum(v# => { int w# = v#; { return w# + ", "; } })", 3)]
	public void A_block_read_again_is_written_down_once(string what, string open, string close, int each)
	{
		// Deep enough for the innermost to be read 48 times, and far from the limit on lambdas read again.
		const int levels = 48;

		var text = Nested("(int[] a, int x) => ", open, "x", close, "", levels);

		DeepCallGraphs.OnThread(
			() =>
			{
				var immediate = Read(text, tape: false);
				var onTape    = Read(text, tape: true);

				Assert.True(immediate.Accepted && onTape.Accepted, $"{what}: a nest of {levels} was refused.");

				Assert.True(
					immediate.Extents == levels * each,
					$"{what}: {levels} of them, one inside another, hold {levels * each} blocks, and {immediate.Extents:N0} " +
					"extents were written down.");

				Assert.True(
					onTape.Extents == levels * each,
					$"{what}, on the tape: {levels} of them hold {levels * each} blocks, and {onTape.Extents:N0} extents " +
					"were written down.");
			},
			16 << 20);
	}

	/// <summary>
	/// A nest of lambdas too deep to be read within the limit on lambdas read again is refused
	/// in steps proportional to the text.
	/// </summary>
	/// <remarks>
	/// The limit stops the readings at a multiple of the text's length, so what is counted until
	/// it does grows with the text where each reading costs what it reads. It did not: every
	/// reading put all the extents written down so far in order again. 256 and 1,024 lambdas are
	/// both past the limit.
	/// </remarks>
	[Theory]
	[InlineData("lambdas worth an expression", "a.Sum(v# => v# + ", ")", 1)]
	[InlineData("lambdas whose body is a block", "a.Sum(v# => { return v# + ", "; })", 2)]
	public void A_nest_past_the_limit_is_refused_in_steps_that_grow_with_the_text(string what, string open, string close, int each)
	{
		var small = Nested("(int[] a, int x) => ", open, "x", close, "", 256);
		var large = Nested("(int[] a, int x) => ", open, "x", close, "", 1024);

		DeepCallGraphs.OnThread(
			() =>
			{
				var immediate = (Small: Read(small, tape: false), Large: Read(large, tape: false));
				var onTape    = (Small: Read(small, tape: true),  Large: Read(large, tape: true));

				Assert.False(
					immediate.Small.Accepted || immediate.Large.Accepted || onTape.Small.Accepted || onTape.Large.Accepted,
					$"{what}: a nest of 256 or of 1,024 was accepted, so this counts no refusal.");

				Assert.True(
					immediate.Large.Places + immediate.Large.Visited <= (immediate.Small.Places + immediate.Small.Visited) * 8,
					$"{what}: 256 deep took {immediate.Small.Places + immediate.Small.Visited:N0} steps to refuse and 1,024 deep " +
					$"{immediate.Large.Places + immediate.Large.Visited:N0}, a factor of " +
					$"{(double)(immediate.Large.Places + immediate.Large.Visited) / (immediate.Small.Places + immediate.Small.Visited):F1}.");

				Assert.True(
					onTape.Large.Places + onTape.Large.Visited <= (onTape.Small.Places + onTape.Small.Visited) * 8,
					$"{what}, on the tape: 256 deep took {onTape.Small.Places + onTape.Small.Visited:N0} steps to refuse and " +
					$"1,024 deep {onTape.Large.Places + onTape.Large.Visited:N0}, a factor of " +
					$"{(double)(onTape.Large.Places + onTape.Large.Visited) / (onTape.Small.Places + onTape.Small.Visited):F1}.");

				Assert.True(
					immediate.Large.Extents <= 1024 * each && onTape.Large.Extents <= 1024 * each,
					$"{what}: 1,024 of them hold {1024 * each} blocks, and {immediate.Large.Extents:N0} extents were written down, " +
					$"{onTape.Large.Extents:N0} on the tape.");
			},
			16 << 20);
	}

	/// <summary>The text of a nest: each level's opening with <c>#</c> as its number, the core, and the closings.</summary>
	static string Nested(string head, string open, string core, string close, string tail, int levels)
	{
		var text = new StringBuilder(head);

		for (var level = 1; level <= levels; level++)
			text.Append(open.Replace("#", level.ToString(CultureInfo.InvariantCulture)));

		text.Append(core);

		for (var level = levels; level >= 1; level--)
			text.Append(close.Replace("#", level.ToString(CultureInfo.InvariantCulture)));

		return text.Append(tail).ToString();
	}

	/// <summary>What a reading counted, accepted or refused: a refusal thrown by a construction is one too.</summary>
	static (bool Accepted, long Places, long Visited, int Extents) Read(string text, bool tape)
	{
		if (tape)
		{
			var state = new TapeExpressions.State(typeof(NestedScopeScalingTests).Assembly) { Text = text };

			try
			{
				var accepted = TapeExpressions.Tape.TryParseLambda(text, state).IsSuccess && state.Overread is null;

				return (accepted, state.Places, state.Visited, state.Extents);
			}
			catch (FormatException)
			{
				return (false, state.Places, state.Visited, state.Extents);
			}
		}
		else
		{
			var state = new ExpressionParser.State(typeof(NestedScopeScalingTests).Assembly) { Text = text };

			try
			{
				var accepted = ExpressionParser.TryParseLambda(text, state).IsSuccess && state.Overread is null;

				return (accepted, state.Places, state.Visited, state.Extents);
			}
			catch (FormatException)
			{
				return (false, state.Places, state.Visited, state.Extents);
			}
		}
	}
}
