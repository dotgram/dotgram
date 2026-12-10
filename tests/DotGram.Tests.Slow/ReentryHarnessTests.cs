using System;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Every written grammar of <see cref="ReentryHarnessTests"/>, of which DotGram.Tests reads a quarter, and the deep refusal
/// at forty thousand characters.
/// </summary>
public sealed partial class ReentryHarnessTests
{
	/// <inheritdoc cref="CountAgrees"/>
	[Fact]
	public void The_count_agrees_with_the_reference_with_it_and_without()
	{
		CountAgrees(WrittenGrammars(Requested));
	}

	/// <inheritdoc cref="DeepRefusalEnds"/>
	[Fact]
	public void A_deep_refusal_is_carried_across_stacks_and_ends()
	{
		DeepRefusalEnds(40_000);
	}
}
