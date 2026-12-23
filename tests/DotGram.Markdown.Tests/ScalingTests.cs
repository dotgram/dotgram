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
/// whole parse allocates may grow as much; and the time, which is read against a control. A
/// control is a text of the same length that is linear by construction, timed in the same rounds
/// at the same two sizes, and a row's time may grow no more than 2^0.3 times as fast as the
/// control's. What the host's speed, its load and a step of its cache do to the larger size they do
/// to the control's larger size too, so the quotient does not move with them: read as a bare
/// exponent, a row sat on its bound on one machine and failed on a loaded one.
/// </para>
/// <para>
/// The blocks that look for where they end are held to the same: a fence whose every line is almost
/// its closer, the end of an HTML block that never comes, a definition's label or title that never
/// closes. Each line is asked once whether it ends the block, so none of them may cost more than the
/// lines it reads.
/// </para>
/// <para>
/// Open tags never closed are tens of thousands of paragraphs, and what their time mostly measures
/// is not the tag each begins with but what every leaf costs: its inline phase and its nodes, some
/// 1.7 KB allocated a leaf. Their texts, and that of the quoted values left open, are tens of
/// megabytes of nodes, so the larger size crosses a step of the memory hierarchy the smaller does not:
/// a constant factor, not growth. They are read against the leaves of many short paragraphs, which
/// cross it with them, and the rest against plain words.
/// </para>
/// <para>
/// Runs of backticks of many different lengths, none closed, are the shape a code span read by a rule
/// is quadratic on: each run would look to the end of the leaf for a closer of its own length. At the
/// sizes here (128 and 256 KB) that once took 5 and 28 seconds.
/// </para>
/// <para>
/// HTML comments, processing instructions, CDATA sections and declarations left open are the same
/// shape for raw HTML: each closes on a string that may stand anywhere after it. So is a bare link
/// destination with a parenthesis it never closes, read from every link that begins inside it. The
/// autolinks, the tags and their quoted values left open are rows to show that they are not: none
/// of them reads past the next opener of its own kind.
/// An open tag of many attributes that never reaches its <c>&gt;</c> is a row of its own: an
/// attribute loop that gave its attributes back one at a time failed it in time quadratic in their
/// number, which only the clock sees.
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

	/// <summary>How much faster than its linear control a row's time may grow, as an exponent of the factor of the sizes.</summary>
	const double ExcessExponent = 0.3;

	static readonly double PairedBound = Math.Pow(2.0, ExcessExponent);

	const double CountRatio = 2.2;

	const string ControlWhat = "plain words";

	/// <summary>
	/// The row that also reads a link destination from every <c>](</c>, as the pass that finds a
	/// link's brackets will: each destination has a parenthesis it never closes, so each, read
	/// through, would read to the end of the leaf.
	/// </summary>
	const string Destinations = "link destinations with open parentheses";

	[Theory]
	[InlineData("nested emphasis")]
	[InlineData("many openers without closers")]
	[InlineData("many closers without openers")]
	[InlineData("mismatched * and _")]
	[InlineData("a long paragraph")]
	[InlineData("many spaces inside an ATX heading")]
	[InlineData("backtick runs of many lengths")]
	[InlineData("runs of <")]
	[InlineData("unclosed autolinks")]
	[InlineData("unclosed email autolinks")]
	[InlineData("unclosed HTML comments")]
	[InlineData("unclosed processing instructions")]
	[InlineData("unclosed CDATA sections")]
	[InlineData("unclosed declarations")]
	[InlineData("unclosed quoted attribute values")]
	[InlineData("an open tag of many attributes")]
	[InlineData("backslashes")]
	[InlineData(Destinations)]
	[InlineData("a fence closed by no line")]
	[InlineData("lines that open no fence")]
	[InlineData("an HTML comment never closed")]
	[InlineData("a script with no end tag")]
	[InlineData("many short paragraphs")]
	[InlineData("open tags never closed")]
	[InlineData("a label never closed")]
	[InlineData("a title never closed")]
	[InlineData("many definitions")]
	[InlineData("a line that is an open tag of many attributes")]
	public void The_passes_take_steps_in_proportion_to_the_input(string what)
	{
		var shorter = Counted(what, Shape(what, Size));
		var longer  = Counted(what, Shape(what, 2 * Size));

		output.WriteLine(
			$"{what}: emphasis {shorter.EmphasisSteps} -> {longer.EmphasisSteps}, mapping {shorter.MappingSteps} -> {longer.MappingSteps}, " +
			$"rendering {shorter.RenderSteps} -> {longer.RenderSteps}, searching {shorter.SearchSteps} -> {longer.SearchSteps}");

		Within(what, "the emphasis pass's steps", shorter.EmphasisSteps, longer.EmphasisSteps);
		Within(what, "the span mapping's steps", shorter.MappingSteps, longer.MappingSteps);
		Within(what, "the renderer's steps", shorter.RenderSteps, longer.RenderSteps);
		Within(what, "the searches' steps", shorter.SearchSteps, longer.SearchSteps);
	}

	[Theory]
	[InlineData("nested emphasis")]
	[InlineData("many openers without closers")]
	[InlineData("many closers without openers")]
	[InlineData("mismatched * and _")]
	[InlineData("a long paragraph")]
	[InlineData("many spaces inside an ATX heading")]
	[InlineData("backtick runs of many lengths")]
	[InlineData("runs of <")]
	[InlineData("unclosed autolinks")]
	[InlineData("unclosed email autolinks")]
	[InlineData("unclosed HTML comments")]
	[InlineData("unclosed processing instructions")]
	[InlineData("unclosed CDATA sections")]
	[InlineData("unclosed declarations")]
	[InlineData("unclosed quoted attribute values")]
	[InlineData("an open tag of many attributes")]
	[InlineData("backslashes")]
	[InlineData(Destinations)]
	[InlineData("a fence closed by no line")]
	[InlineData("lines that open no fence")]
	[InlineData("an HTML comment never closed")]
	[InlineData("a script with no end tag")]
	[InlineData("many short paragraphs")]
	[InlineData("open tags never closed")]
	[InlineData("a label never closed")]
	[InlineData("a title never closed")]
	[InlineData("many definitions")]
	[InlineData("a line that is an open tag of many attributes")]
	public void The_parse_allocates_in_proportion_to_the_input(string what)
	{
		var shorter = Allocated(what, Shape(what, Size));
		var longer  = Allocated(what, Shape(what, 2 * Size));

		output.WriteLine($"{what}: {shorter} -> {longer} bytes, {(double)longer / shorter:F2} times");

		Within(what, "the bytes allocated", shorter, longer);
	}

	[Theory]
	[InlineData("nested emphasis")]
	[InlineData("many openers without closers")]
	[InlineData("many closers without openers")]
	[InlineData("mismatched * and _")]
	[InlineData("a long paragraph")]
	[InlineData("many spaces inside an ATX heading")]
	[InlineData("backtick runs of many lengths")]
	[InlineData("runs of <")]
	[InlineData("unclosed autolinks")]
	[InlineData("unclosed email autolinks")]
	[InlineData("unclosed HTML comments")]
	[InlineData("unclosed processing instructions")]
	[InlineData("unclosed CDATA sections")]
	[InlineData("unclosed declarations")]
	[InlineData("unclosed quoted attribute values")]
	[InlineData("an open tag of many attributes")]
	[InlineData("backslashes")]
	[InlineData(Destinations)]
	[InlineData("a fence closed by no line")]
	[InlineData("lines that open no fence")]
	[InlineData("an HTML comment never closed")]
	[InlineData("a script with no end tag")]
	[InlineData("many short paragraphs")]
	[InlineData("open tags never closed")]
	[InlineData("a label never closed")]
	[InlineData("a title never closed")]
	[InlineData("many definitions")]
	[InlineData("a line that is an open tag of many attributes")]
	public void The_time_grows_no_faster_than_that_of_a_linear_control_of_the_same_size(string what)
	{
		var shorter = Shape(what, Size);
		var longer  = Shape(what, 2 * Size);
		var reading = ScalingClock.SettlePaired(
			() => Read(what, shorter, null),
			() => Read(what, longer, null),
			() => Read(ControlOf(what), Control(what, shorter.Length), null),
			() => Read(ControlOf(what), Control(what, longer.Length), null),
			2.0,
			PairedBound);

		output.WriteLine(
			$"{what}: {reading.Shorter:F0} µs -> {reading.Longer:F0} µs, {reading.Ratio * reading.ControlRatio:F2} times " +
			$"against the control's {reading.ControlRatio:F2}, exponent over linear {reading.Exponent(2.0):F2} ({reading.Readings})");

		Assert.True(
			reading.Within,
			$"With {what}, twice the input took {reading.Ratio * reading.ControlRatio:F2} times as long ({reading.Shorter:F0} µs " +
			$"against {reading.Longer:F0} µs) where the control of the same sizes took {reading.ControlRatio:F2}: " +
			$"{reading.Ratio:F2} times its growth, an exponent over linear of {reading.Exponent(2.0):F2} against {ExcessExponent:F2}, " +
			$"on every one of {ScalingClock.Attempts} measurements ({reading.Readings}).");
	}

	/// <summary>
	/// The row each is timed against: the leaves of many short paragraphs for the rows whose text is made
	/// of leaves, which cost the same in the allocator and the cache whatever they hold, and plain words
	/// for the rest.
	/// </summary>
	static string ControlOf(string what)
	{
		return what is "many short paragraphs" or "open tags never closed" or "unclosed quoted attribute values"
			? "many short paragraphs"
			: ControlWhat;
	}

	/// <summary>The control's text, as long as a row's text is: the length is what both sizes are matched on.</summary>
	static string Control(string what, int length)
	{
		var control = ControlOf(what);
		var piece   = Shape(control, 1).Length;

		return Shape(control, (length + piece - 1) / piece);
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
			case "backtick runs of many lengths":     return BacktickRuns(count);
			case "runs of <":                         return new string('<', 8 * count);
			case "unclosed autolinks":                return Repeated("<ab:cd", count);
			case "unclosed email autolinks":          return Repeated("<a.b@c-d", count);
			case "unclosed HTML comments":            return Repeated("<!-- a ", count);
			case "unclosed processing instructions":  return Repeated("<? a ", count);
			case "unclosed CDATA sections":           return Repeated("<![CDATA[ a ", count);
			case "unclosed declarations":             return Repeated("<!A a ", count);
			case "unclosed quoted attribute values":  return Repeated("<a b=\"c <a d='e ", 8 * count);
			case "an open tag of many attributes":    return "x <x" + Repeated(" k", count);
			case "backslashes":                       return new string('\\', 8 * count);
			case Destinations:                        return Repeated("[a](b(", count);
			case "a fence closed by no line":         return "````````\n" + Repeated("```````\n", count);
			case "lines that open no fence":          return Repeated("``` a `\n", count);
			case "an HTML comment never closed":      return "<!--\n" + Repeated("a -- b-\n", count);
			case "a script with no end tag":          return "<script>\n" + Repeated("</scrip\n", count);
			case "many short paragraphs":             return Repeated("a b=c\n\n", 4 * count);
			case "open tags never closed":            return Repeated("<a b=c\n\n", 4 * count);
			case "a label never closed":              return "[" + Repeated("abc def\n", count);
			case "a title never closed":              return "[a]: /u\n'" + Repeated("abc def\n", count);
			case "many definitions":                  return Repeated("[a]: /u\n", count);
			case "a line that is an open tag of many attributes": return "<x" + Repeated(" k='v'", count);
			default:                                  throw new ArgumentOutOfRangeException(nameof(what), what, null);
		}
	}

	/// <summary>Runs of one, two, three … backticks after a letter each, about eight characters a count, none closed.</summary>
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

	static void Read(string what, string text, ParseCounters? counters)
	{
		HtmlRenderer.Render(MarkdownParser.Parse(text, counters), counters);

		if (what != Destinations)
			return;

		var context = new InlineContext(text, counters);

		for (var at = text.IndexOf("](", StringComparison.Ordinal); at >= 0; at = text.IndexOf("](", at + 2, StringComparison.Ordinal))
		{
			var position = at + 2;

			if (MarkdownInlines.TryParseLinkDestination(text, ref position, context, out _))
				throw new InvalidOperationException($"A destination was read at {at + 2}, and none balances.");
		}
	}

	static ParseCounters Counted(string what, string text)
	{
		var counters = new ParseCounters();

		Read(what, text, counters);

		return counters;
	}

	/// <summary>The least the whole of a read allocates over three, every thread counted: a deep reading may go on on another.</summary>
	static long Allocated(string what, string text)
	{
		Read(what, text, null);

		var least = long.MaxValue;

		for (var attempt = 0; attempt < 3; attempt++)
		{
			var before = GC.GetTotalAllocatedBytes(precise: true);

			Read(what, text, null);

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
