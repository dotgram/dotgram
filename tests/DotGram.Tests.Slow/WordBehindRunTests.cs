using System;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Every row of <see cref="WordBehindRunTests"/> over fifteen hundred random inputs, of which DotGram.Tests reads two
/// hundred.
/// </summary>
public sealed partial class WordBehindRunTests
{
	/// <inheritdoc cref="AnsweredAlike"/>
	[Theory]
	[MemberData(nameof(Names))]
	public void Every_input_is_answered_as_without_the_proof_and_as_the_reference_answers_it(string name)
	{
		AnsweredAlike(name, randomCount: 1500);
	}
}
