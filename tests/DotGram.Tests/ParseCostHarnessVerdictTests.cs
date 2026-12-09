using System;
using System.Linq;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The verdict of the cost harness (<see cref="ParseCostHarness"/>) on series whose growth is known: the rule it is built
/// around, an increment exponent of at most the declared degree plus 0.3, flags a slow exponential that the additive
/// ladder lets through and a polynomial one degree over its declaration, and passes a polynomial of its degree whatever
/// its constant and an exponential under the stated limit of what it sees.
/// </summary>
public sealed class ParseCostHarnessVerdictTests
{
	/// <summary>The increment exponents of a pure power are its degree, from the first rungs on.</summary>
	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	public void The_increment_exponent_of_a_power_is_its_degree(int degree)
	{
		var counts    = ParseCostHarness.Doubling.Select(k => 100 * (long)Math.Pow(k, degree) + 1000).ToList();
		var exponents = ParseCostHarness.IncrementExponents(counts);

		Assert.Equal(ParseCostHarness.Doubling.Length - 2, exponents.Count);
		Assert.All(exponents, one => Assert.Equal(degree, one, 6));
	}

	/// <summary>Increments too small to read leave no exponent, and a cost that does not grow is not over any degree.</summary>
	[Fact]
	public void A_cost_that_hardly_grows_has_no_exponent()
	{
		var exponent = ParseCostHarness.Verdict([100, 101, 103, 104, 106], degree: 1, out var over);

		Assert.True(double.IsNaN(exponent));
		Assert.False(over);
	}

	/// <summary>The rule on its own: a cubic is within degree 3 and over degree 2, a square within degree 2.</summary>
	[Fact]
	public void The_verdict_is_the_declared_degree_plus_its_slack()
	{
		long[] cubic  = [.. ParseCostHarness.Doubling.Select(static k => (long)k * k * k)];
		long[] square = [.. ParseCostHarness.Doubling.Select(static k => (long)k * k)];

		Assert.Equal(3, ParseCostHarness.Verdict(cubic, degree: 3, out var overThree), 6);
		Assert.False(overThree);

		ParseCostHarness.Verdict(cubic, degree: 2, out var overTwo);
		Assert.True(overTwo);

		ParseCostHarness.Verdict(square, degree: 2, out var squareOver);
		Assert.False(squareOver);
	}

	/// <summary>
	/// A constant ratio above 1.3 a unit, more than the declared degree allows there, is exponential to the additive
	/// ladder; a polynomial's falling ratio is not, nor a polynomial with a constant whose ratio holds for a few small
	/// units, nor a ratio under 1.3.
	/// </summary>
	[Fact]
	public void The_additive_ladder_flags_a_constant_ratio_the_degree_cannot_reach()
	{
		Assert.NotNull(ParseCostHarness.AdditiveExponential([.. Enumerable.Range(10, 5).Select(static k => 1L << k)], start: 10, degree: 3));
		Assert.Null(ParseCostHarness.AdditiveExponential([.. Enumerable.Range(5, 5).Select(static k => (long)k * k * k)], start: 5, degree: 3));
		Assert.Null(ParseCostHarness.AdditiveExponential([.. Enumerable.Range(1, 5).Select(static k => 100L * k * k * k + 1000)], start: 1, degree: 3));
		Assert.Null(ParseCostHarness.AdditiveExponential([.. Enumerable.Range(10, 5).Select(static k => (long)Math.Pow(1.25, k) * 1000)], start: 10, degree: 3));
	}

	/// <summary>
	/// Whole climbs, as a grammar's cost is read: what flags each series, and that the exponent check is what flags the
	/// two the fast checks let through.
	/// </summary>
	[Theory]
	[InlineData("k^3 at degree 3", 3, false, null)]
	[InlineData("300 k^3 at degree 3", 3, false, null)]
	[InlineData("k^3 at degree 2", 2, true, "increment exponent")]
	[InlineData("k^2 at degree 1", 1, true, "increment exponent")]
	[InlineData("10k + 1.28^k at degree 3", 3, true, "increment exponent")]
	[InlineData("k + 1.12^k at degree 2", 2, true, "increment exponent")]
	[InlineData("k + 1.05^k at degree 3", 3, false, null)]
	[InlineData("2^k at degree 3", 3, true, "exponential")]
	[InlineData("100k^3 + 1000 at degree 3", 3, false, null)]
	[InlineData("13000k^2 at degree 2", 2, false, null)]
	[InlineData("k^3 + 1000k^2 at degree 2", 2, false, null)]
	public void A_series_is_flagged_by_the_check_meant_for_it(string series, int degree, bool flagged, string? by)
	{
		Func<int, long> cost = series switch
		{
			"k^3 at degree 3" or "k^3 at degree 2" => static k => (long)k * k * k,
			"300 k^3 at degree 3"                    => static k => 300L * k * k * k,
			"k^2 at degree 1"                        => static k => 10L * k * k,
			"10k + 1.28^k at degree 3"               => static k => 10L * k + (long)Math.Pow(1.28, k),
			"k + 1.12^k at degree 2"                 => static k => k + (long)Math.Pow(1.12, k),
			"k + 1.05^k at degree 3"                 => static k => k + (long)Math.Pow(1.05, k),
			"100k^3 + 1000 at degree 3"              => static k => 100L * k * k * k + 1000,
			"13000k^2 at degree 2"                   => static k => 13_000L * k * k,

			// What a finite ladder cannot tell: a cube under a large square reads as the square up to 64 units (the
			// largest increment exponent is about 2.05), and passes at degree 2. Held here as the limit it is.
			"k^3 + 1000k^2 at degree 2"              => static k => (long)k * k * k + 1000L * k * k,
			_                                        => static k => 1L << k,
		};

		var ladder = ParseCostHarness.Climb(cost, degree);

		Assert.True(ladder.Flagged == flagged, $"{series}: {ladder.Describe()}");

		if (by is not null)
			Assert.True(ladder.Why.StartsWith(by, StringComparison.Ordinal), $"{series}: {ladder.Describe()}");
	}
}
