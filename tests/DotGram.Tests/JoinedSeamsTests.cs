using System.Linq;

using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A seam that reads the same read twice as once (<see cref="Determinism.ReadsOnce"/>), read right before the same seam,
/// is that one seam: what follows the first, past it, is what follows the second past it
/// (<see cref="FollowSets.Continuation.Joined"/>). <c>trivia = Std.Spacing?</c> before the <c>else</c> of a statement
/// that has none, and again before what follows the statement, said that what follows a loop of operators inside it could
/// begin with a space, and the loop kept every grouping of a refused input.
/// </summary>
public sealed class JoinedSeamsTests
{
	/// <summary>Which seam spellings read the same read twice as once.</summary>
	[Theory]
	[InlineData("Std.Spacing?",                             true)]
	[InlineData("Std.Blank?",                               true)]
	[InlineData("{ ' '+ }?",                                true)]
	[InlineData("Std.Spacing*",                             true)]
	[InlineData("(Std.Spacing | Std.LineComment(\"#\"))*", true)]
	[InlineData("{ ' '+ }*",                                true)]
	[InlineData("{ ' '* }",                                 true)]
	[InlineData("' '*",                                     true)]
	[InlineData("[' ' | '\\t']*",                          true)]
	// Read twice, these read more than once: two spaces, one at a time; or nothing at all, where one must be read.
	[InlineData("' '?",                                     false)]
	[InlineData("Std.Whitespace?",                          false)]
	[InlineData("Std.Spacing",                              false)]
	[InlineData("Std.Spacing+",                             false)]
	[InlineData("Std.Spacing? & Std.LineComment(\"#\")?",   false)]
	public void A_seam_reads_twice_as_once(string trivia, bool once)
	{
		var result = RegroupingTests.Compiled($"trivia = {trivia}\nT = 'x' & 'x'\nparse T");
		var graph  = result.Graph!;
		var seam   = Assert.Single(graph.Trivia.Values.OfType<Node.Call>().Select(static call => call.Rule).Distinct());

		Assert.Equal(once, Determinism.ReadsOnce(seam, graph));
	}

	const string Loop = "T = E & ';'\nE = S | E & '+' & S\nS = \"if\" & 'c' & E & (\"else\" & E)? | @X\nparse T";

	/// <summary>
	/// The loop of operators with the statement inside it, under each seam that reads once and before the seam that the
	/// statement's optional else leaves next to the one after it: settled with it, as under <c>{ ' '* }</c>; without it
	/// what follows the loop past its seam began with a space.
	/// </summary>
	[Theory]
	[InlineData("Std.Spacing?",                             "E:Settled S:Settled", "E:Follows S:Settled")]
	[InlineData("Std.Blank?",                               "E:Settled S:Settled", "E:Follows S:Settled")]
	[InlineData("{ ' '+ }?",                                "E:Settled S:Settled", "E:Follows S:Settled")]
	[InlineData("Std.Spacing*",                             "E:Settled S:Settled", "E:Follows S:Settled")]
	[InlineData("(Std.Spacing | Std.LineComment(\"#\"))*", "E:Settled S:Settled", "E:Follows S:Settled")]
	// Settled either way: in braces the seam stops nowhere a continuation could begin.
	[InlineData("{ ' '* }",                                 "E:Settled S:Settled", "E:Settled S:Settled")]
	public void A_loop_before_two_seams_is_settled(string trivia, string said, string without)
	{
		Assert.Equal(said, Said($"trivia = {trivia}\n{Loop}", joinSeams: true));
		Assert.Equal(without, Said($"trivia = {trivia}\n{Loop}", joinSeams: false));
	}

	/// <summary>
	/// Where the seam does not read once, nothing is joined and the parser is written as it was: <c>' '?</c> read twice
	/// reads two spaces, so after the first seam a space may still begin what follows.
	/// </summary>
	[Theory]
	[InlineData("trivia = ' '?\n" + Loop)]
	[InlineData("trivia = Std.Whitespace?\n" + Loop)]
	public void Where_the_seam_reads_more_when_read_twice_nothing_changes(string grammar)
	{
		foreach (var direct in new[] { true, false })
		{
			var with    = RegroupingTests.Compiled(grammar, direct, joinSeams: true);
			var without = RegroupingTests.Compiled(grammar, direct, joinSeams: false);

			Assert.Equal(without.Sources.Select(static one => one.Text), with.Sources.Select(static one => one.Text));
		}
	}

	public static TheoryData<string, string, int, string, string, string, int, bool> Ladders()
	{
		var data = new TheoryData<string, string, int, string, string, string, int, bool>();

		foreach (var direct in new[] { true, false })
		{
			data.Add("trivia = Std.Spacing?\n" + Loop,                             "if c ", 1, "x", " + x",  " !", 3, direct);
			data.Add("trivia = Std.Spacing*\n" + Loop,                             "if c ", 1, "x", "\n+ x", " !", 3, direct);
			data.Add("trivia = (Std.Spacing | Std.LineComment(\"#\"))*\n" + Loop, "if c ", 1, "x", " #c\n+ x", " !", 3, direct);
		}

		return data;
	}

	/// <summary>
	/// The refusal of the loop, counted: without it every level is read in each grouping of the ones inside it, about
	/// nineteen times the work a level; with it the work is the input's length, or its square.
	/// </summary>
	[Theory]
	[MemberData(nameof(Ladders))]
	public void A_refusal_before_two_seams_is_read_once(
		string grammar, string head, int heads, string middle, string unit, string end, int levels, bool direct)
	{
		var plain   = RegroupingTests.Emitted(RegroupingTests.Compiled(grammar, direct, countRules: true, joinSeams: false), counted: true);
		var settled = RegroupingTests.Emitted(RegroupingTests.Compiled(grammar, direct, countRules: true), counted: true);

		RegroupingTests.ReadOnce(plain, settled, head, heads, middle, unit, end, levels);
	}

	public static TheoryData<string, string, string> Differentials()
	{
		return new TheoryData<string, string, string>
		{
			{ "trivia = Std.Spacing?\nT = E & ';'\nE = S | E & '+' & S\nS = \"if\" & 'c' & E & (\"else\" & E)? | 'x'\nparse T", "ifcx+; ", "x _+_x _x x_+x _else_x else x + if_c_ ;" },
			{ "trivia = Std.Spacing?\nT : @string = e: E & ';' => @(e)\nE : @string = s: S => @(s) | l: E & '+' & r: S => @(\"(\" + l + \"+\" + r + \")\")\nS : @string = \"if\" & 'c' & t: E & e: (\"else\" & E)? => @(\"{\" + t + \"#\" + e + \"}\") | 'x' => @(\"x\")\nparse T", "ifcxels+; \n", "x _+_x _x\n x_+x _else_x else x + if_c_ ;" },
			{ "trivia = (Std.Spacing | Std.LineComment(\"#\"))*\nT = E & ';'\nE = S | E & '+' & S\nS = \"if\" & 'c' & E & (\"else\" & E)? | 'x'\nparse T", "icx+; #\n", "x _+_x #c\n x_+x _else_x else x + if_c_ ;" },
			{ "trivia = Std.Blank?\nT = E* & ';'\nE = S | E & '+' & S\nS = \"if\" & 'c' & E & (\"else\" & E)? | 'x' | '{' & E* & '}'\nparse T", "ifcx+{}; ", "if_c_ x _+_x { } _else_x x_ ;" },
		};
	}

	/// <summary>
	/// Every input is answered with it as without it — whether it is read, where a refusal stopped, the value and the
	/// message, by methods, in the engine and on the tape — as <see cref="RegroupingTests.Every_input_is_answered_as_it_was"/>
	/// holds the proof of regrouping to its absence.
	/// </summary>
	[Theory]
	[MemberData(nameof(Differentials))]
	public void Every_input_is_answered_as_it_was(string grammar, string alphabet, string words)
	{
		RegroupingTests.AnsweredAlike(
			grammar, alphabet, words,
			(direct, carrier, with) => RegroupingTests.Compiled(grammar, direct, carrier: carrier, joinSeams: with));

		// A row whose parser is the same either way would compare a parser with itself.
		Assert.NotEqual(
			RegroupingTests.Compiled(grammar, joinSeams: false).Sources.Select(static one => one.Text),
			RegroupingTests.Compiled(grammar).Sources.Select(static one => one.Text));
	}

	static string Said(string grammar, bool joinSeams)
	{
		var result = RegroupingTests.Compiled(grammar, joinSeams: joinSeams);

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == DotGram.Grammar.GramSeverity.Error);

		return string.Join(" ", Regrouping.Of(result.Graph!).Select(static one => $"{one.Rule.Name}:{one.Verdict}"));
	}
}
