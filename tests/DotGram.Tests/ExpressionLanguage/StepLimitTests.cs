using System;
using System.Diagnostics;
using System.Text;

using DotGram.ExpressionLanguage;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// The language's own limit on the steps of a pass (<c>ExpressionParser.Limits.MaxSteps</c>): the texts whose holes
/// can be read more ways than their length says are stopped in a fraction of a second, and the texts people write,
/// long ones included, are read as before.
/// </summary>
/// <remarks>
/// <para>
/// Interpolated strings nested in each other's holes, with a raw string in a hole that never closes or closes late,
/// are read by the lexer once for every way of reading the holes around each string left open: the work grows with
/// the nesting as a power, two to nine times a level. The limit does not make that reading cheaper; it stops it,
/// with <c>TimeoutException</c>, once it has taken more steps than any text this suite reads needs.
/// </para>
/// <para>
/// What is held is that the reading is stopped, at a size where it would otherwise not finish in hours: the limit is
/// counted in steps, which the same text takes on every machine. The time it took is written to the test's output and
/// not asserted. Alone a reading is stopped in about half a second; beside the whole suite on a loaded machine one
/// was seen to take a minute and a half, which a bound in seconds would have to allow for and then would hold nothing.
/// </para>
/// </remarks>
public sealed class StepLimitTests(ITestOutputHelper output)
{
	/// <summary>The limit the package ships with.</summary>
	const int Default = 10_000_000;

	[Fact]
	public void The_language_ships_with_a_limit_of_its_own()
	{
		Assert.Equal(Default, ExpressionParser.Limits.MaxSteps);
	}

	/// <summary>A level's opening, what the innermost hole holds, and a level's closing.</summary>
	[Theory]
	[InlineData("raw in plain",       "$\"a{$\"\"\"a\" + ",                 "x", "}\"")]
	[InlineData("raw in verbatim",    "$@\"a{$\"\"\"a\"\" + ",              "x", "}\"")]
	[InlineData("four quotes",        "$\"a{$\"\"\"\"a\" + ",               "x", "}\"")]
	[InlineData("five quotes",        "$\"a{$\"\"\"\"\"a\" + ",             "x", "}\"")]
	[InlineData("two dollars",        "$\"a{$$\"\"\"a{{\" + ",              "x", "}\"")]
	[InlineData("verbatim and raw",   "$\"a{@$\"a\"\"\" + $\"\"\"a\" + ",   "x", "}\"")]
	[InlineData("in brackets",        "$\"a{($\"\"\"a\" + ",                "x", ")}\"")]
	[InlineData("with a format",      "$\"a{$\"\"\"a\" + ",                 "x", ":D}\"")]
	[InlineData("raw in raw",         "$\"\"\"a{$\"\"\"a\" + ",             "x", "}b\"\"\"")]
	[InlineData("five in five",       "$\"\"\"\"\"a{$\"\"\"\"\"a\" + ",     "x", "}b\"\"\"\"\"")]
	[InlineData("two dollars in raw", "$$\"\"\"a{{$$\"\"\"a\" + ",          "x", "}}b\"\"\"")]
	[InlineData("two raw in a hole",  "$\"a{$\"\"\"a\" + $\"\"\"a\" + ",    "x", "}\"")]
	public void A_nest_of_holes_read_every_way_is_stopped(string shape, string open, string middle, string close)
	{
		foreach (var length in new[] { 400, 4000 })
		{
			var text  = Nest(open, middle, close, length);
			var watch = Stopwatch.StartNew();
			var thrown = Assert.Throws<TimeoutException>(() => ExpressionParser.TryParse(text));

			watch.Stop();

			Assert.Contains("step limit", thrown.Message, StringComparison.Ordinal);

			output.WriteLine($"{shape} at {text.Length} characters: stopped after {watch.Elapsed.TotalMilliseconds:F0} ms.");
		}
	}

	/// <summary>
	/// Long texts of the shapes people write stay well under the limit. Interpolated strings nested in each other's
	/// holes are read a window a level, each window a pass of its own, so they are held to a shorter text here: their
	/// cost is the square of the depth, which the limit of one pass does not bound.
	/// </summary>
	[Theory]
	[InlineData("(int x) => ", "x + ", "x", "", 20_000)]
	[InlineData("(int x) => ", "(", "x", ")", 20_000)]
	[InlineData("(int x) => ", "x > 0 ? ", "x", " : 0", 20_000)]
	[InlineData("(string s) => s", ".Trim()", ".Length", "", 20_000)]
	[InlineData("(int x) => ", "$\"a{", "x", "}b\"", 2_000)]
	public void A_long_ordinary_text_is_read(string head, string open, string middle, string close, int length)
	{
		var text  = new StringBuilder(head);
		var level = 0;

		while (text.Length + open.Length + close.Length * (level + 1) + middle.Length < length)
		{
			text.Append(open);
			level++;
		}

		text.Append(middle);

		for (var i = 0; i < level; i++)
			text.Append(close);

		Assert.True(ExpressionParser.TryParse(text.ToString()).IsSuccess, text.ToString().Substring(0, 80));
	}

	static string Nest(string open, string middle, string close, int length)
	{
		var levels = Math.Max(1, (length - 12) / (open.Length + close.Length));
		var text   = new StringBuilder("(int x) => ");

		for (var i = 0; i < levels; i++)
			text.Append(open);

		text.Append(middle);

		for (var i = 0; i < levels; i++)
			text.Append(close);

		return text.ToString();
	}
}
