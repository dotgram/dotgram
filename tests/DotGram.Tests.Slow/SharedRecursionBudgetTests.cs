using System;

using DotGram.Grammar;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Every grammar <see cref="SharedRecursionBudgetTests"/> holds, of which DotGram.Tests reads one runaway: both runaways,
/// the family at random and the grammar past the budget.
/// </summary>
/// <remarks>
/// Run alone: each grammar is a few seconds of one processor, and beside the whole suite on a loaded runner the one
/// past the budget took more than five minutes (Windows, 2026-12-07).
/// </remarks>
[Collection(typeof(Alone))]
public sealed partial class SharedRecursionBudgetTests
{
	public static TheoryData<string> Names { get; } = new() { "reported", "small" };

	[Theory]
	[MemberData(nameof(Names))]
	public void A_runaway_grammar_is_read_in_full(string name)
	{
		ReadInFull(name);
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	public void A_grammar_of_the_family_compiles_in_bounded_time_and_memory(int seed)
	{
		var random   = new Random(seed * 7907);
		var compiled = 0;

		for (var round = 0; compiled < 12; round++)
		{
			var grammar = Generate(random);
			var context = $"seed {seed}, round {round}";

			var (_, searched, allocated) = Compiled(grammar, context);

			Assert.True(allocated < Allocation, $"{context}: compiling it allocated {allocated >> 20} MB\n\n{grammar}");

			// Refused before the search: nothing of this family to hold.
			if (searched is null)
				continue;

			compiled++;

			Within(searched, context, grammar);
		}
	}

	[Fact]
	public void A_grammar_past_the_budget_compiles_and_is_told()
	{
		var (diagnostics, searched, allocated) = Compiled(Beyond, "past the budget");

		Assert.DoesNotContain(diagnostics, static one => one.Severity == GramSeverity.Error);
		Assert.NotNull(searched);
		Assert.True(searched.PastSpread > 0 || searched.PastEffort > 0, "the grammar no longer reaches the budget: find one that does");
		Assert.True(searched.Work <= searched.Budget + Overshoot, $"the search took {searched.Work} steps of {searched.Budget}");
		Assert.NotEmpty(searched.Incomplete);

		var told = Assert.Single(diagnostics, static one => one.Id == GramCompiler.SharedRecursionsIncomplete);

		Assert.Equal(DiagnosticCatalog.Entries[GramCompiler.SharedRecursionsIncomplete].Severity, told.Severity);
		Assert.Contains($"'{searched.Incomplete[0].Name}'", told.Message, StringComparison.Ordinal);
		Assert.True(allocated < Allocation, $"compiling it allocated {allocated >> 20} MB");
	}
}
