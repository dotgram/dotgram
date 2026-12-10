using System;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What DotGram.Tests holds a sample of, whole: every ladder to its top rung, every shape refused for what it reads
/// multiplying without the chain test, and a hundred and twenty made-up cycles of each family.
/// </summary>
public sealed partial class CountedChainTests
{
	/// <inheritdoc cref="RefusesInQuadraticWork"/>
	[Theory]
	[InlineData("C01", true)]
	[InlineData("C01", false)]
	[InlineData("C01s", true)]
	[InlineData("C01s", false)]
	[InlineData("C09", true)]
	[InlineData("C09", false)]
	[InlineData("C15s", true)]
	[InlineData("C15s", false)]
	public void A_chain_refuses_in_quadratic_work(string name, bool direct)
	{
		RefusesInQuadraticWork(name, direct, rungs: 5);
	}

	/// <inheritdoc cref="PastRecognizersRefusesInQuadraticWork"/>
	[Theory]
	[InlineData("HookTokens", true)]
	[InlineData("HookTokens", false)]
	[InlineData("HookTokensSpaced", true)]
	[InlineData("HookTokensSpaced", false)]
	[InlineData("CommentTrivia", true)]
	[InlineData("CommentTrivia", false)]
	[InlineData("SeamsMeet", true)]
	[InlineData("SeamsMeet", false)]
	[InlineData("BracedRecursive", true)]
	[InlineData("BracedRecursive", false)]
	[InlineData("OneCharacterTurns", true)]
	[InlineData("OneCharacterTurns", false)]
	public void A_chain_past_recognizers_and_braces_refuses_in_quadratic_work(string name, bool direct)
	{
		PastRecognizersRefusesInQuadraticWork(name, direct, rungs: 5);
	}

	/// <inheritdoc cref="MultipliesWithoutTheTest"/>
	[Theory]
	[InlineData("HookReads", "bc")]
	[InlineData("BracesBeside", "bc")]
	[InlineData("BracedRule", "bc")]
	[InlineData("Recursive", "+x")]
	[InlineData("BackReference", "bb")]
	[InlineData("Switch", "bc")]
	[InlineData("CountByLength", "bc")]
	[InlineData("WideCount", "bbbbbbbbb")]
	[InlineData("HostClass", "bc")]
	[InlineData("SeamRun", "+ ")]
	public void What_is_refused_for_reading_a_text_two_ways_multiplies_without_the_test(string name, string twice)
	{
		MultipliesWithoutTheTest(name, twice);
	}

	/// <inheritdoc cref="HandsOneReadingForEachEnd"/>
	[Theory]
	[InlineData(false, 15, 10)]
	[InlineData(true, 10, 15)]
	public void A_chain_hands_its_caller_one_reading_for_each_end(bool rounds, int fewestChains, int fewestMultiplied)
	{
		HandsOneReadingForEachEnd(rounds, 120, fewestChains, fewestMultiplied);
	}
}
