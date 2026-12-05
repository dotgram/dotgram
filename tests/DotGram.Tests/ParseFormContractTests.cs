using System;

using DotGram.Tests.Generated;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What every parse form of a generated parser promises its caller before it reads anything, and what the match it
/// answers with says of itself: the arguments it checks, the names it takes them by, and what a match nobody made is.
/// </summary>
public sealed class ParseFormContractTests
{
	/// <summary>
	/// A match nobody made — a <c>default</c> one, a field never set — is not a success: <c>NoMatch</c> is the
	/// outcome that is zero.
	/// </summary>
	[Fact]
	public void A_default_match_is_not_a_success()
	{
		var match = default(UrlGrammar.Match<UrlGrammar.UrlValue>);

		Assert.False(match.IsSuccess);
		Assert.Equal(UrlGrammar.Outcome.NoMatch, match.Outcome);
		Assert.Equal(0, (int)UrlGrammar.Outcome.NoMatch);
		Assert.Equal(1, (int)UrlGrammar.Outcome.Success);
		Assert.Equal(2, (int)UrlGrammar.Outcome.Starved);
		Assert.Null(match.Error);
	}
}
