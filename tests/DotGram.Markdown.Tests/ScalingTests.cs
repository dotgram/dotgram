using System;
using System.Text;

using DotGram.Tests;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>The collection xunit runs after every parallel one, with nothing beside it: what times the parser and weighs what it allocates.</summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class Alone;

/// <summary>
/// What reading and writing a document costs on the shapes that make a parser of this kind slow,
/// each at two sizes, the second twice the first, held to three instruments at once.
/// </summary>
/// <remarks>
/// <para>
/// A generated parser has no step counter, and a rescan that allocates nothing is invisible to a
/// count of bytes, so no instrument is enough alone: the passes written in C# count their own steps
/// (<see cref="ParseCounters"/>), which may grow 2.2 times when the input doubles; the bytes the
/// whole parse allocates may grow as much; and the time, read as <c>ReaderScalingTests</c> reads it,
/// may grow with an exponent of at most 1.3. A control row, linear by construction, is timed first:
/// where it does not read linear the machine is too noisy to tell, and every time row is skipped as
/// inconclusive rather than failed.
/// </para>
/// <para>
/// Runs of backticks of many different lengths are measured and not held to anything: each opening
/// run looks to the end of the leaf for a closer of its length, which is quadratic, and is printed so
/// that the number is known.
/// </para>
/// </remarks>
[Collection(typeof(Alone))]
public sealed class ScalingTests(ITestOutputHelper output)
{
	/// <summary>
	/// How many times the smaller text of a row writes its piece: enough that every row's text is on
	/// the large-object heap at both sizes, so that the doubling does not also move it there.
	/// </summary>
	const int Size = 16_000;

	const double TimeExponent = 1.3;

	const double CountRatio = 2.2;

	const string ControlWhat = "plain words";

	[Theory]
	[InlineData("nested emphasis")]
	[InlineData("many openers without closers")]
	[InlineData("many closers without openers")]
	[InlineData("mismatched * and _")]
	[InlineData("a long paragraph")]
	[InlineData("many spaces inside an ATX heading")]
	public void The_passes_take_steps_in_proportion_to_the_input(string what)
	{
		var shorter = Counted(Shape(what, Size));
		var longer  = Counted(Shape(what, 2 * Size));

		output.WriteLine($"{what}: emphasis {shorter.EmphasisSteps} -> {longer.EmphasisSteps}, mapping {shorter.MappingSteps} -> {longer.MappingSteps}, rendering {shorter.RenderSteps} -> {longer.RenderSteps}");

		Within(what, "the emphasis pass's steps", shorter.EmphasisSteps, longer.EmphasisSteps);
		Within(what, "the span mapping's steps", shorter.MappingSteps, longer.MappingSteps);
		Within(what, "the renderer's steps", shorter.RenderSteps, longer.RenderSteps);
	}

	[Theory]
	[InlineData("nested emphasis")]
	[InlineData("many openers without closers")]
	[InlineData("many closers without openers")]
	[InlineData("mismatched * and _")]
	[InlineData("a long paragraph")]
	[InlineData("many spaces inside an ATX heading")]
	public void The_parse_allocates_in_proportion_to_the_input(string what)
	{
		var shorter = Allocated(Shape(what, Size));
		var longer  = Allocated(Shape(what, 2 * Size));

		output.WriteLine($"{what}: {shorter} -> {longer} bytes, {(double)longer / shorter:F2} times");

		Within(what, "the bytes allocated", shorter, longer);
	}

	[Theory]
	[InlineData(ControlWhat)]
	[InlineData("nested emphasis")]
	[InlineData("many openers without closers")]
	[InlineData("many closers without openers")]
	[InlineData("mismatched * and _")]
	[InlineData("a long paragraph")]
	[InlineData("many spaces inside an ATX heading")]
	public void The_time_grows_with_the_input_by_an_exponent_of_at_most_1_3(string what)
	{
		var control = Control.Value;

		if (!control.Within)
		{
			Assert.Skip(
				$"The control row (\"{ControlWhat}\") read an exponent of {control.Exponent(2.0):F2} against its bound of " +
				$"{TimeExponent:F2} on every one of {ScalingClock.Attempts} measurements ({control.Readings}); the machine " +
				"is noisy and none of this class's rows can be trusted this run.");

			return;
		}

		var reading = what == ControlWhat ? control : Timed(what, TimeExponent);

		output.WriteLine($"{what}: {reading.Shorter:F0} µs -> {reading.Longer:F0} µs, exponent {reading.Exponent(2.0):F2} ({reading.Readings})");

		Assert.True(
			reading.Within,
			$"With {what}, twice the input took {reading.Ratio:F2} times as long ({reading.Shorter:F0} µs against " +
			$"{reading.Longer:F0} µs), an exponent of {reading.Exponent(2.0):F2} against {TimeExponent:F2}, on every one of " +
			$"{ScalingClock.Attempts} measurements ({reading.Readings}).");
	}

	[Fact]
	public void Backtick_runs_of_many_lengths_are_measured_and_not_held()
	{
		var reading = Timed("backtick runs of many lengths", 4.0);

		output.WriteLine($"backtick runs of many lengths: {reading.Shorter:F0} µs -> {reading.Longer:F0} µs, exponent {reading.Exponent(2.0):F2} ({reading.Readings})");
	}

	/// <summary>The control's reading, measured once for the process and shared by every row.</summary>
	static readonly Lazy<ScalingClock.Reading> Control = new(static () => Timed(ControlWhat, TimeExponent));

	static ScalingClock.Reading Timed(string what, double exponent)
	{
		var shorter = Shape(what, Size);
		var longer  = Shape(what, 2 * Size);

		return ScalingClock.Settle(() => Read(shorter, null), () => Read(longer, null), Math.Pow(2.0, exponent));
	}

	/// <summary>The text of a row, its piece written <paramref name="count"/> times.</summary>
	static string Shape(string what, int count)
	{
		switch (what)
		{
			case ControlWhat:                         return Repeated("lorem ipsum ", count);
			case "nested emphasis":                   return Repeated("*a **a ", count) + "b" + Repeated(" a** a*", count);
			case "many openers without closers":      return Repeated("_a ", count) + "b";
			case "many closers without openers":      return "a" + Repeated(" a_", count);
			case "mismatched * and _":                return Repeated("*a_ ", count);
			case "a long paragraph":                  return Repeated("abc def ghi\n", count);
			case "many spaces inside an ATX heading": return "# a" + new string(' ', 8 * count) + "b\n";
			case "backtick runs of many lengths":     return BacktickRuns(count / 4);
			default:                                  throw new ArgumentOutOfRangeException(nameof(what), what, null);
		}
	}

	/// <summary>Runs of one, two, three … backticks after a letter each, about eight characters a count, none closed: a quarter of the others' size, being quadratic.</summary>
	static string BacktickRuns(int count)
	{
		var text = new StringBuilder();

		for (var length = 1; text.Length < 8 * count; length++)
			text.Append('e').Append('`', length);

		return text.ToString();
	}

	static string Repeated(string piece, int count)
	{
		var text = new StringBuilder(piece.Length * count);

		for (var index = 0; index < count; index++)
			text.Append(piece);

		return text.ToString();
	}

	static void Read(string text, ParseCounters? counters)
	{
		HtmlRenderer.Render(MarkdownParser.Parse(text, counters), counters);
	}

	static ParseCounters Counted(string text)
	{
		var counters = new ParseCounters();

		Read(text, counters);

		return counters;
	}

	/// <summary>The least the whole of a read allocates over three, every thread counted: a deep reading may go on on another.</summary>
	static long Allocated(string text)
	{
		Read(text, null);

		var least = long.MaxValue;

		for (var attempt = 0; attempt < 3; attempt++)
		{
			var before = GC.GetTotalAllocatedBytes(precise: true);

			Read(text, null);

			least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
		}

		return least;
	}

	static void Within(string what, string measure, long shorter, long longer)
	{
		if (shorter == 0)
		{
			Assert.True(longer == 0, $"With {what}, {measure} grew from none to {longer}.");

			return;
		}

		var ratio = (double)longer / shorter;

		Assert.True(ratio <= CountRatio, $"With {what}, twice the input took {ratio:F2} times {measure} ({shorter} against {longer}), against {CountRatio:F1}.");
	}
}
