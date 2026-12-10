using System;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Rules that can read nothing and call one another: the shared-recursion analysis
/// (<see cref="SharedRecursion"/>) reads them in full, well inside its budget, and the generator
/// answers such a grammar in a second and without gigabytes; past the budget, it says so.
/// </summary>
/// <remarks>
/// <para>
/// The analysis follows every way a configuration reaches its next letter. It kept apart what told
/// those ways apart, the calls on the way as they were made and the repetitions passed, so where
/// rules that may read nothing call one another the ways multiplied with every order of the calls:
/// a grammar of ten rules, from a generator of random grammars, ran the compiler past ten gigabytes
/// in three minutes and did not come back, and four of its rules compared letters for minutes. Both
/// are here, and the analysis now finishes them without reaching its budget.
/// </para>
/// <para>
/// Then grammars of the same family, at random: rules in an order, where a rule may begin with a
/// call only to a later one, so that nothing is left recursive, and calls back to any rule only after
/// a letter; alternatives that read nothing; and an option before a lookahead into a later rule. Of
/// the first two hundred such grammars, seventeen did not finish in six seconds. Each is held to
/// finishing inside the budget, to an allocation a runaway passes in a moment, and to a time.
/// </para>
/// <para>
/// A grammar of the family large enough, twenty-nine rules nearly all of which may read nothing,
/// still reaches the budget: it compiles, and GRAM4068 names the rules the analysis did not finish.
/// </para>
/// <para>
/// Seeded, so a failure is a failure again tomorrow, and the seed is in the message.
/// </para>
/// <para>
/// Run alone: each grammar is a few seconds of one processor, and beside the whole suite on a
/// loaded runner the one past the budget took more than five minutes (Windows, 2026-12-07).
/// </para>
/// </remarks>
[Collection(typeof(GeneratorCostTests.Alone))]
public sealed partial class SharedRecursionBudgetTests
{
	/// <summary>
	/// The smaller of the runaways is read in full: DotGram.Tests.Slow reads the other, the family and the grammar past the
	/// budget.
	/// </summary>
	[Fact]
	public void A_runaway_grammar_is_read_in_full()
	{
		ReadInFull("small");
	}
}
