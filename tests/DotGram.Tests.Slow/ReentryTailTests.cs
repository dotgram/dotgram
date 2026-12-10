using System;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What <see cref="ReentryTailTests"/> holds over short input and a short run, held over longer ones: every input of the
/// shapes up to five items, of the counted cycles up to four, and a buffered run of a million characters.
/// </summary>
public sealed partial class ReentryTailTests
{
	/// <inheritdoc cref="AnswersAsWithoutTheCut"/>
	[Theory]
	[MemberData(nameof(Names))]
	public void A_cut_at_once_answers_as_the_parser_without_it(string name)
	{
		AnswersAsWithoutTheCut(name, longest: 5);
	}

	/// <inheritdoc cref="RefusesALongBufferedRun"/>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void A_counted_rule_refuses_a_long_buffered_run(bool direct)
	{
		RefusesALongBufferedRun(direct, length: 1_000_000);
	}

	/// <inheritdoc cref="CountedAnswersAsWithout"/>
	[Theory]
	[InlineData("T = @Still & n: T & 'b' | 'x'+", "xb")]
	[InlineData("T = P('a', 'b')\nP(x, y) = @Still & P(y, x) & x | y", "ab")]
	[InlineData("T = (@Still & T | 'a') & 'b'", "ab")]
	[InlineData("T = d: A & when @(d >= 1) & eof\nA : @int = 'a' => @(1) | @Still & i: A & 'b' => @(i + 1)", "ab")]
	[InlineData("T = A & 'c'\nA = 'a' | @Still & B\nB = A & 'b'", "abc")]
	public void A_cycle_with_something_read_after_the_call_back_is_counted(string grammar, string alphabet)
	{
		CountedAnswersAsWithout(grammar, alphabet, longest: 4);
	}
}
