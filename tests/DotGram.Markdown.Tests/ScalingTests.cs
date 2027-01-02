using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>The collection xunit runs after every parallel one, with nothing beside it: what counts the parser's work and weighs what it allocates.</summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class Alone;

/// <summary>
/// What reading and writing a document costs on the shapes that make a parser of this kind slow,
/// each at two sizes, the second twice the first, held to three instruments at once.
/// </summary>
/// <remarks>
/// <para>
/// A rescan that allocates nothing is invisible to a count of bytes, and one that is written in
/// C# is invisible to the counters of the generated parsers, so no instrument is enough alone: the
/// passes written in C# count their own steps (<see cref="ParseCounters"/>), which may grow 2.2
/// times when the input doubles; the bytes the whole parse allocates may grow as much; and so may
/// the rule entries and scans the generated parsers count (DOTGRAM_COUNTS), which take in every
/// character the block grammar's scans step over, those a look reads and gives back included. None
/// of the three reads the clock, which a loaded machine moves.
/// </para>
/// <para>
/// The blocks that look for where they end are held to the same: a fence whose every line is almost
/// its closer, the end of an HTML block that never comes, a definition's label or title that never
/// closes. Each line is asked once whether it ends the block, so none of them may cost more than the
/// lines it reads.
/// </para>
/// <para>
/// Open tags never closed, and the many short paragraphs beside them without a tag, are tens of
/// thousands of leaves, and what they cost mostly is what every leaf costs: where both fail, the
/// cost is the leaves', not the tags'.
/// </para>
/// <para>
/// Runs of backticks of many different lengths, none closed, are the shape a code span read by a rule
/// is quadratic on: each run would look to the end of the leaf for a closer of its own length. At the
/// sizes here (128 and 256 KB) that once took 5 and 28 seconds.
/// </para>
/// <para>
/// HTML comments, processing instructions, CDATA sections and declarations left open are the same
/// shape for raw HTML: each closes on a string that may stand anywhere after it. Their rows begin
/// with a word, so that the text is a paragraph whose inlines read them, and not an HTML block. So is a bare link
/// destination with a parenthesis it never closes, read from every link that begins inside it. The
/// autolinks, the tags and their quoted values left open are rows to show that they are not: none
/// of them reads past the next opener of its own kind. An open tag of many attributes that never reaches its <c>&gt;</c> is a row of its own: an
/// attribute loop that gave its attributes back one at a time failed it in work quadratic in their
/// number, which the rule entries count.
/// </para>
/// <para>
/// Links are the bracket pass's shapes: brackets nested deep, openers that no closer ends, closers
/// that no opener begins, <c>[a](</c> again and again, labels of almost the most characters a label
/// may have, tails whose last character is also the first of a token read again from there,
/// emphasis inside and around links, and titles that never close. An opener is looked at once when
/// it is pushed and once when a closer takes it, and a label is folded once, so none may cost more
/// than the brackets and labels it reads.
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

	const double CountRatio = 2.2;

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
	[InlineData("nested brackets")]
	[InlineData("nested images")]
	[InlineData("many [")]
	[InlineData("[a]( repeated")]
	[InlineData("many unmatched ]")]
	[InlineData("long reference labels")]
	[InlineData("links whose tails are read again")]
	[InlineData("emphasis inside and around links")]
	[InlineData("titles never closed in link tails")]
	public void The_passes_take_steps_in_proportion_to_the_input(string what)
	{
		var shorter = Counted(what, Shape(what, Size));
		var longer  = Counted(what, Shape(what, 2 * Size));

		output.WriteLine(
			$"{what}: emphasis {shorter.EmphasisSteps} -> {longer.EmphasisSteps}, brackets {shorter.BracketSteps} -> {longer.BracketSteps}, " +
			$"mapping {shorter.MappingSteps} -> {longer.MappingSteps}, " +
			$"rendering {shorter.RenderSteps} -> {longer.RenderSteps}, searching {shorter.SearchSteps} -> {longer.SearchSteps}");

		Within(what, "the emphasis pass's steps", shorter.EmphasisSteps, longer.EmphasisSteps);
		Within(what, "the bracket pass's steps", shorter.BracketSteps, longer.BracketSteps);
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
	[InlineData("nested brackets")]
	[InlineData("many [")]
	[InlineData("[a]( repeated")]
	[InlineData("many unmatched ]")]
	[InlineData("long reference labels")]
	[InlineData("links whose tails are read again")]
	[InlineData("nested images")]
	[InlineData("emphasis inside and around links")]
	[InlineData("titles never closed in link tails")]
	public void The_parse_allocates_in_proportion_to_the_input(string what)
	{
		var shorter = Allocated(what, Shape(what, Size));
		var longer  = Allocated(what, Shape(what, 2 * Size));

		output.WriteLine($"{what}: {shorter} -> {longer} bytes, {(double)longer / shorter:F2} times");

		Within(what, "the bytes allocated", shorter, longer);
	}

	/// <summary>
	/// A document costs the same whether or not a collection came before it.
	/// </summary>
	/// <remarks>
	/// A leaf is read whole by the generated parser and then its link tails a part at a time from
	/// their positions, and the two rent the same stores. Each tail used to count as a parse that
	/// left the whole leaf's store unused, so a leaf of eight links or more left it held only weakly
	/// at the end of its own reading, and the next document built it again whenever a collection had
	/// come between: 54 MB without one, 66 MB with one, for the same text. Bytes on this thread, the
	/// least of three readings each way: a collection the process makes on its own can only raise a
	/// reading, and with a store held strongly no collection changes it.
	/// </remarks>
	[Fact]
	public void A_document_costs_the_same_after_a_collection()
	{
		var text      = Repeated("[a](b)c *d* ", 20_000);
		var quiet     = long.MaxValue;
		var collected = long.MaxValue;

		long Spent()
		{
			var before = GC.GetAllocatedBytesForCurrentThread();

			Read("links", text, null);

			return GC.GetAllocatedBytesForCurrentThread() - before;
		}

		var thread = new Thread(
			() =>
			{
				Spent();
				Spent();

				for (var reading = 0; reading < 3; reading++)
				{
					quiet = Math.Min(quiet, Spent());

					GC.Collect();
					GC.WaitForPendingFinalizers();
					GC.Collect();

					collected = Math.Min(collected, Spent());
				}
			},
			16 * 1024 * 1024);

		thread.Start();
		thread.Join();

		output.WriteLine($"a document: {quiet} bytes, after a collection {collected}");

		Assert.True(
			Math.Abs(collected - quiet) <= 0.05 * quiet,
			$"A document allocated {collected} bytes after a collection and {quiet} without one.");
	}

	/// <summary>
	/// A document of one leaf of many links read eight times in a row, once with a collection between
	/// every two readings and once without: the collection costs no reading a rebuild.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The link tails are read from positions inside the leaf, as other entries than the one that
	/// reads a leaf whole, and there are forty thousand such readings in the document, two a link:
	/// each ages the whole reading's store by 1/512 of a round, so it is let go to the weak slot nine
	/// times in the middle of the document and taken back by the very next reading each time. Where a
	/// collection lands between documents, as a server's do, it finds the store held.
	/// </para>
	/// <para>
	/// Short leaves after the long one are not read here: they are the whole reading's own small
	/// readings, a round each, and every eighth of them lets a store go by the rule that a reading
	/// shrunk for good lets its store go at the eighth, so whether a document ends with a store held
	/// only weakly then depends on how many it has.
	/// </para>
	/// </remarks>
	[Fact]
	public void A_document_read_again_after_every_collection_costs_no_rebuild()
	{
		var text      = Repeated("[a](b)c *d* ", 20_000);
		var quiet     = 0L;
		var collected = 0L;

		long Eight(bool collect)
		{
			var spent = 0L;

			for (var reading = 0; reading < 8; reading++)
			{
				if (collect && reading > 0)
				{
					GC.Collect();
					GC.WaitForPendingFinalizers();
					GC.Collect();
				}

				var before = GC.GetAllocatedBytesForCurrentThread();

				Read("links", text, null);

				spent += GC.GetAllocatedBytesForCurrentThread() - before;
			}

			return spent;
		}

		var thread = new Thread(
			() =>
			{
				Read("links", text, null);
				Read("links", text, null);

				quiet     = Eight(collect: false);
				collected = Eight(collect: true);
			},
			16 * 1024 * 1024);

		thread.Start();
		thread.Join();

		output.WriteLine($"eight documents: {quiet} bytes, with a collection between every two {collected}");

		Assert.True(
			collected <= 1.05 * quiet,
			$"Eight documents allocated {collected} bytes with a collection between every two and {quiet} without.");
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
	[InlineData("nested brackets")]
	[InlineData("nested images")]
	[InlineData("many [")]
	[InlineData("[a]( repeated")]
	[InlineData("many unmatched ]")]
	[InlineData("long reference labels")]
	[InlineData("links whose tails are read again")]
	[InlineData("emphasis inside and around links")]
	[InlineData("titles never closed in link tails")]
	public void The_generated_parsers_enter_and_scan_in_proportion_to_the_input(string what)
	{
		var shorter = Entered(what, Shape(what, Size));
		var longer  = Entered(what, Shape(what, 2 * Size));

		output.WriteLine($"{what}: {shorter} -> {longer} rule entries and scans, {(double)longer / shorter:F2} times");

		Assert.True(shorter > 0, $"With {what}, the generated parsers counted no work: the counters are not compiled in.");

		Within(what, "the generated parsers' rule entries and scans", shorter, longer);
	}

	/// <summary>
	/// What the generated parsers did reading a text: every rule entry and every scan their counters
	/// hold (DOTGRAM_COUNTS, defined by this library's project). The counters are static, so a row
	/// must run alone, which the collection sees to.
	/// </summary>
	static long Entered(string what, string text)
	{
		var counters = CounterFields.Value;

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		Read(what, text, null);

		return counters.Sum(static counter => (long)counter.GetValue(null)!);
	}

	/// <summary>What the generator marks the names it makes with: <c>Recognized_DotGram</c>, <c>Ways_DotGram.CountWalks</c>.</summary>
	const string GeneratedMark = "_DotGram";

	/// <summary>
	/// Every counter the generated parsers declare under DOTGRAM_COUNTS: their static fields of <see cref="long"/>
	/// that carry the generator's mark (<see cref="GeneratedMark"/>) in their name or in their type's, which no
	/// name of this library's own can. Rule entries, the characters a run or a scan the engine called went over,
	/// and what the engines and the inline phase's walks stepped, searched, passed over and visited: all of them,
	/// so that a rescan that shows in one kind of work alone is not left out of the sum. Not the pools'
	/// own counts, which are thread-static where every counter of work is not: how long a pool has held
	/// a store is no work of a reading's.
	/// </summary>
	static readonly Lazy<List<FieldInfo>> CounterFields = new(static () =>
	{
		var counters = typeof(MarkdownParser).Assembly.GetTypes()
			.SelectMany(static type => type.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
			.Where(static field => field.FieldType == typeof(long) && !field.IsInitOnly && !field.IsLiteral && !field.IsDefined(typeof(ThreadStaticAttribute)) &&
				(field.Name.Contains(GeneratedMark, StringComparison.Ordinal) || field.DeclaringType!.Name.Contains(GeneratedMark, StringComparison.Ordinal)))
			.ToList();

		Assert.NotEmpty(counters);

		return counters;
	});

	/// <summary>The text of a row, its piece written <paramref name="count"/> times.</summary>
	static string Shape(string what, int count)
	{
		switch (what)
		{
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
			case "unclosed HTML comments":            return "x " + Repeated("<!-- a ", count);
			case "unclosed processing instructions":  return "x " + Repeated("<? a ", count);
			case "unclosed CDATA sections":           return "x " + Repeated("<![CDATA[ a ", count);
			case "unclosed declarations":             return "x " + Repeated("<!A a ", count);
			case "unclosed quoted attribute values":  return Repeated("<a b=\"c <a d='e ", count);
			case "an open tag of many attributes":    return "x <x" + Repeated(" k", count);
			case "backslashes":                       return new string('\\', 8 * count);
			case Destinations:                        return Repeated("[a](b(", count);
			case "a fence closed by no line":         return "````````\n" + Repeated("```````\n", count);
			case "lines that open no fence":          return Repeated("``` a `\n", count);
			case "an HTML comment never closed":      return "<!--\n" + Repeated("a -- b-\n", count);
			case "a script with no end tag":          return "<script>\n" + Repeated("</scrip\n", count);
			case "many short paragraphs":             return Repeated("a b=c\n\n", count);
			case "open tags never closed":            return Repeated("<a b=c\n\n", count);
			case "a label never closed":              return "[" + Repeated("abc def\n", count);
			case "a title never closed":              return "[a]: /u\n'" + Repeated("abc def\n", count);
			case "many definitions":                  return Repeated("[a]: /u\n", count);
			case "a line that is an open tag of many attributes": return "<x" + Repeated(" k='v'", count);
			case "nested brackets":                   return Repeated("[a", count) + Repeated("](b)", count);
			case "nested images":                     return Repeated("![a", count) + Repeated("](b)", count);
			case "many [":                            return Repeated("[a ", count);
			case "[a]( repeated":                     return Repeated("[a](", count);
			case "many unmatched ]":                  return Repeated("a] ", count);
			case "long reference labels":             return LongLabels(count);
			case "links whose tails are read again":  return Repeated("[a](b)c ", count);
			case "emphasis inside and around links":  return Repeated("*[*a* _b](c)_ ", count);
			case "titles never closed in link tails": return Repeated("[a](b \"c ", count) + Repeated("[a](b 'c ", count);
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

	/// <summary>
	/// A label of almost the most characters a label may have, of both cases and runs of whitespace to
	/// fold, defined once and named by a full and by a shortcut reference a hundredth of a count times.
	/// </summary>
	static string LongLabels(int count)
	{
		var label = new StringBuilder();

		while (label.Length < 990)
			label.Append("Ab  \u00DFc\t\u1E9E ");

		var piece = $"[x][{label}] [{label}] ";

		return $"[{label}]: /u\n\n" + Repeated(piece, count / 100);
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
