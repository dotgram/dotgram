using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Examples.Formats;
using DotGram.Examples.Languages;
using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What building a string value costs as the text it is built from grows: a string joined from its pieces, a
/// string nested in a string of its own rule, and a name read again at every place it could end.
/// </summary>
/// <remarks>
/// <para>
/// Each ladder holds the growth a linear build meets, and the strings it builds are the ones they always were. A
/// string read as a part of another is held as it stands and written once, where it leaves the joins; a rule that
/// hands back the text it captured is held as the text its call stood on and cut where it is read. Where a ladder is
/// linear and was before, it holds the bytes an item it allocates, so that they do not grow unnoticed.
/// </para>
/// <para>
/// What is counted is the bytes a parse allocates, read off the thread's allocation counter, and not a time: the
/// count is the same on every run of the process, where a time on a shared runner cannot tell a square from a
/// pause. The largest size is parsed once before anything is measured, so that the generated parser's pools have
/// grown to what the whole ladder needs, and the least of a few parses of a size is kept.
/// </para>
/// <para>
/// Measured on a 5950X, release build. Before the strings were held as they stand, a string nested in itself
/// allocated 7,344 bytes a level at 1,024 levels and 28,848 at 4,096, every level copying every level inside it, and
/// XML's element name of 64,000 characters 128,056 bytes a character refused and 64,028 accepted, the name built again
/// at every length it gave back to. Now the nested string allocates 366 bytes a level at any depth, and the name
/// nothing refused and itself once accepted. A list of 65,536 joined items allocates 190 bytes an item, of which the
/// string it builds holds 14, as it did.
/// The grammar's own <c>A = aaa… !</c> allocates 36 bytes a character, linear, and takes about the square of its
/// length to refuse (125 ms at 1,000 characters, 2.6 s at 4,000): that is the reading, not a string, and is held
/// here only so that it is seen.
/// </para>
/// </remarks>
[Collection(typeof(Alone))]
public sealed class JoinedStringGrowthTests
{
	/// <summary>How much a doubling may cost over what the known growth says, as a factor.</summary>
	const double Slack = 1.15;

	/// <summary>How many parses a size is measured over; the least allocation of them is kept.</summary>
	const int Runs = 3;

	/// <summary>The most a time may grow with its input, as an exponent: linear, with room for a shared machine.</summary>
	const double Exponent = 1.2;

	const string Joined = """
		trivia = { ' '* }

		namespace L
		{
			trivia = none

			Letters = ['a'..'z']+
		}

		Word   : @string = w: L.Letters => @("W:" + w)
		Nest   : @string = Word & ('<' & Nest & '>')?
		Seams  : @string = Word & (',' & Word)*
		Marked : @string = (Word & ';'?)+

		parse Nest
		parse Seams
		parse Marked
		""";

	static readonly Lazy<Type> Parser = new(Compiled);

	/// <summary>
	/// A string whose rule calls itself is the inner string joined with the level's own pieces. Each level holds the
	/// one inside it as it stands, and the text is written once, where the rule hands it out: the depth in bytes and
	/// in time, where every level copying every level inside it was the square of the depth.
	/// </summary>
	[Fact]
	public void A_string_nested_in_its_own_rule_costs_what_its_depth_does()
	{
		const double known = 1;
		const double today = 366;
		const int    large = 2048;

		var bytes = Holds("nested string", [256, 512, 1024, large], Nested, Reader("TryParseNest"), known);

		Assert.True(bytes <= today * Slack, $"nested string: {bytes:F1} bytes a level against {today} known.");

		var small   = Nested(large / 4);
		var deep    = Nested(large);
		var read    = Reader("TryParseNest");
		var bound   = Math.Pow(4, Exponent);
		var reading = ScalingClock.Settle(() => read(small), () => read(deep), bound);

		TestContext.Current.TestOutputHelper?.WriteLine($"nested string: {large / 4} -> {large} levels, time x{reading.Ratio:F2} ({reading.Readings})");

		Assert.True(reading.Within, $"nested string: four times the depth took {reading.Ratio:F2} times as long ({reading.Readings}) against {bound:F2}.");
	}

	/// <summary>
	/// The string a nest builds is every level's word, the space after it and the bracket, the innermost word, and the
	/// brackets closing: the text written once is the text the levels hold.
	/// </summary>
	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(3)]
	[InlineData(300)]
	public void A_string_nested_in_its_own_rule_is_its_pieces_joined(int depth)
	{
		var expected = new StringBuilder();

		for (var level = 0; level < depth; level++)
			expected.Append("W:ab <");

		expected.Append("W:ab");
		expected.Append('>', depth);

		Assert.Equal(expected.ToString(), Value("TryParseNest")(Nested(depth)));
		Assert.Equal("W:ab , W:ab , W:ab", Value("TryParseSeams")(Seamed(3)));
		Assert.Equal("W:ab; W:ab W:ab; W:ab", Value("TryParseMarked")(Marked(4)));
	}

	/// <summary>
	/// A list of built strings joined, the trivia between them included. Linear today; what it allocates an item
	/// is held where it stands, the most of it the text between two pieces sliced into a string of its own, each
	/// turn's own string and the arrays the turns are gathered into, not the string the join builds.
	/// </summary>
	[Fact]
	public void A_joined_list_allocates_what_it_allocated_an_item()
	{
		const double known = 1;
		const double today = 190;

		var bytes = Holds("joined list", [8192, 16384, 32768, 65536], Seamed, Reader("TryParseSeams"), known);

		Assert.True(bytes <= today * Slack, $"joined list: {bytes:F1} bytes an item against {today} known.");
	}

	/// <summary>
	/// An optional literal in a joined repetition. Linear today; held where it stands, the literal read as text of
	/// its own before it is written into the join.
	/// </summary>
	[Fact]
	public void A_joined_repetition_with_an_optional_literal_allocates_what_it_allocated_an_item()
	{
		const double known = 1;
		const double today = 167;

		var bytes = Holds("joined optional literal", [8192, 16384, 32768, 65536], Marked, Reader("TryParseMarked"), known);

		Assert.True(bytes <= today * Slack, $"joined optional literal: {bytes:F1} bytes an item against {today} known.");
	}

	/// <summary>
	/// An XML element whose name is one long run: the name gives characters back to find an attribute, and a guard later
	/// compares it. The rule that reads the name hands back the text it captured, so the name is held as the text its call
	/// stood on and cut where the guard or the element reads it: a refused element builds no name, an accepted one builds it
	/// once. Linear in bytes and in time, refused or accepted; it was the square of the length, 8 GB at 64,000 characters.
	/// </summary>
	[Theory]
	[InlineData("!")]
	[InlineData(" !")]
	[InlineData("/>")]
	public void A_long_XML_name_costs_what_its_length_does(string after)
	{
		const double known = 1;
		const double most  = 100.0 * 1024 * 1024;
		const int    large = 64000;

		static string Element(int length, string after)
		{
			return "<" + new string('a', length) + after;
		}

		var unit = Holds($"XML name then \"{after}\"", [8000, 16000, 32000, large], n => Element(n, after),
			static text => XmlParser.TryParseXml(text).IsSuccess, known);

		Assert.True(unit * large < most, $"XML name then \"{after}\": {unit * large:N0} bytes at {large:N0} characters against {most:N0}.");

		var small   = Element(large / 4, after);
		var longer  = Element(large, after);
		var bound   = Math.Pow(4, Exponent);
		var reading = ScalingClock.Settle(() => XmlParser.TryParseXml(small), () => XmlParser.TryParseXml(longer), bound);

		TestContext.Current.TestOutputHelper?.WriteLine($"XML name then \"{after}\": {large / 4} -> {large} characters, time x{reading.Ratio:F2} ({reading.Readings})");

		Assert.True(reading.Within, $"XML name then \"{after}\": four times the name took {reading.Ratio:F2} times as long ({reading.Readings}) against {bound:F2}.");
	}

	/// <summary>
	/// <c>A = aaa… !</c> in the grammar of grammars: linear in bytes, the square of its length in time. The time is
	/// the reading's, not a string's, and is held to the square it takes today.
	/// </summary>
	[Fact]
	public void A_long_reference_refused_in_a_grammar_grows_as_it_did()
	{
		const double square = 4;

		Holds("grammar reference", [500, 1000, 2000], Reference, static text => GramGrammar.TryParseFile(text).IsSuccess, 1);

		var small   = Reference(250);
		var large   = Reference(500);
		var reading = ScalingClock.Settle(() => GramGrammar.TryParseFile(small), () => GramGrammar.TryParseFile(large), square * Slack * Slack);

		TestContext.Current.TestOutputHelper?.WriteLine($"grammar reference: 250 -> 500 characters, time x{reading.Ratio:F2} ({reading.Readings})");

		Assert.True(reading.Within, $"grammar reference: doubling the name took {reading.Ratio:F2} times as long ({reading.Readings}) against {square} known.");
	}

	/// <summary>
	/// Measures each size, asserts that no doubling grows the bytes past <paramref name="known"/>, and answers the
	/// bytes a unit at the largest size.
	/// </summary>
	static double Holds(string shape, int[] sizes, Func<int, string> make, Func<string, bool> parse, double known)
	{
		var accepts = parse(make(sizes[0]));

		parse(make(sizes[^1]));

		var rows  = new List<string>();
		var bytes = new List<long>();

		foreach (var size in sizes)
		{
			var text = make(size);

			Assert.Equal(accepts, parse(text));

			bytes.Add(Allocated(text, parse));
			rows.Add($"{size}: {bytes[^1]:N0} bytes, {(double)bytes[^1] / size:F1} a unit");
		}

		TestContext.Current.TestOutputHelper?.WriteLine(shape + ": " + string.Join("; ", rows));

		var bound = Math.Pow(2, known) * Slack;

		for (var step = 1; step < bytes.Count; step++)
		{
			var ratio = (double)bytes[step] / bytes[step - 1];

			Assert.True(
				ratio <= bound,
				$"{shape}: a doubling allocated {ratio:F2} times as much against {Math.Pow(2, known):F0} known: {string.Join("; ", rows)}.");
		}

		return (double)bytes[^1] / sizes[^1];
	}

	static long Allocated(string text, Func<string, bool> parse)
	{
		var least = long.MaxValue;

		for (var run = 0; run < Runs; run++)
		{
			var before = GC.GetAllocatedBytesForCurrentThread();

			parse(text);

			least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
		}

		return least;
	}

	static Func<string, bool> Reader(string method)
	{
		var read = Parser.Value.GetMethod(method, [typeof(string), typeof(string).MakeByRefType()])!;
		var args = new object?[2];

		return text =>
		{
			args[0] = text;
			args[1] = null;

			return (bool)read.Invoke(null, args)!;
		};
	}

	static Func<string, string?> Value(string method)
	{
		var read = Parser.Value.GetMethod(method, [typeof(string), typeof(string).MakeByRefType()])!;

		return text =>
		{
			var args = new object?[] { text, null };

			Assert.True((bool)read.Invoke(null, args)!, $"{method} refused \"{text}\".");

			return (string?)args[1];
		};
	}

	static Type Compiled()
	{
		var result = GramCompiler.Compile(Joined, new GramCompilerOptions
		{
			ClassName     = "Joined",
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return EmittedCode.Compile(
			result.Sources[0].Text, "Joined",
			sourceParts: result.Sources.Skip(1).Select(static one => one.Text)).GetType("Joined")!;
	}

	static string Nested(int depth)
	{
		var text = new StringBuilder();

		for (var level = 0; level < depth; level++)
			text.Append("ab <");

		text.Append("ab");
		text.Append('>', depth);

		return text.ToString();
	}

	static string Seamed(int items)
	{
		var text = new StringBuilder("ab");

		for (var item = 1; item < items; item++)
			text.Append(" , ab");

		return text.ToString();
	}

	static string Marked(int items)
	{
		var text = new StringBuilder();

		for (var item = 0; item < items; item++)
			text.Append(item % 2 == 0 ? "ab; " : "ab ");

		return text.ToString().TrimEnd();
	}

	static string Reference(int length)
	{
		return "A = " + new string('a', length) + " !";
	}
}
