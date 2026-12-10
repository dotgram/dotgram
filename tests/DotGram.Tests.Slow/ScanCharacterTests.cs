using System;
using System.Collections.Generic;
using System.Linq;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Every row of <see cref="ScanCharacterTests"/> in every rendering, of which DotGram.Tests reads two, and the family of
/// small grammars of the same shapes.
/// </summary>
public sealed partial class ScanCharacterTests
{
	/// <summary>
	/// Every row agrees with the semantics in every way of reading: the reader, the engine and the flat method, both
	/// carriers, the string form and the buffered one.
	/// </summary>
	[Theory]
	[MemberData(nameof(Rows))]
	public void Every_reading_agrees_with_the_semantics(string grammar, string[] inputs)
	{
		var wrong = Disagreements(grammar, inputs, everyRendering: true);

		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
	}

	/// <summary>
	/// Small grammars of the shapes above, drawn by the seed: a word literal or not, an alternative
	/// that reads further than its first character or looks ahead, the choice once, optional or
	/// repeated, followed by a literal, read by itself, repeated or under a look either way.
	/// </summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void A_family_of_choices_agrees_with_the_semantics(int seed)
	{
		var random = new Random(seed * 7919);
		var wrong  = new List<string>();

		for (var i = 0; i < 10; i++)
			wrong.AddRange(Disagreements(Grammar(random), Inputs(random), everyRendering: true));

		Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(20)));
	}
}
