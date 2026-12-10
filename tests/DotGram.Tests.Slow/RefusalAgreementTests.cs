using System;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Every refusal of <see cref="RefusalAgreementTests"/>'s shapes, of which DotGram.Tests reads the inputs given in two
/// renderings: every input over each shape's alphabet as well, in every rendering and carrier.
/// </summary>
public sealed partial class RefusalAgreementTests
{
	/// <inheritdoc cref="OneSentence"/>
	[Theory]
	[MemberData(nameof(Names))]
	public void A_refusal_is_one_sentence_in_every_rendering_and_carrier(string name)
	{
		OneSentence(name, whole: true);
	}
}
