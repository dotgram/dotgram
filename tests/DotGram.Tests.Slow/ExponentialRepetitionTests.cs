using System;

using Xunit;

namespace DotGram.Tests;

/// <summary>Every witness the analysis is shown with, of which DotGram.Tests reads one of each family.</summary>
public sealed partial class ExponentialRepetitionTests
{
	/// <inheritdoc cref="ReadTwoWays"/>
	[Theory]
	[MemberData(nameof(Witnessed))]
	public void Every_witness_shown_is_read_two_ways_by_the_parser(string grammar)
	{
		ReadTwoWays(grammar);
	}
}
