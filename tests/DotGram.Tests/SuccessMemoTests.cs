using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The memo of successes (<c>Machine.Memo.cs</c>) over small grammars: what it takes off a nest an
/// ordered choice reads once per alternative at every level, that it answers what the reader
/// without it answers and hands the value the first reading built, the hint that names the choice
/// (GRAM4054) and says whether the recursion is remembered, and a grammar without the shape, which
/// is written exactly as it was.
/// </summary>
public sealed class SuccessMemoTests
{
	/// <summary>A split grammar: the memo is for a reader over tokens.</summary>
	const string Lexical =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tName = ['a'..'z']+\n" +
		"}\n";

	/// <summary>
	/// The textbook shape: two alternatives that read a bracketed nest of the rule itself and are
	/// told apart only by the sign after the bracket. <c>((a)-)-</c> reads the inner bracket as
	/// <c>B</c> first, which fails at the sign, and then as <c>C</c>, which reads it again — at every
	/// level, two to the depth, unless the second entry is answered from the first.
	/// </summary>
	const string Textbook =
		Lexical +
		"Start = A & eof\n" +
		"A = B | C | Lexical.Name\n" +
		"B = '(' & A & ')' & '+'\n" +
		"C = '(' & A & ')' & '-'\n" +
		"parse Start\n";

	/// <summary>The same, building a value: the sign of each level in front of the name.</summary>
	const string Valued =
		Lexical +
		"Start : @string = a: A & eof => @(a)\n" +
		"A : @string = b: B => @(b) | c: C => @(c) | n: Lexical.Name => @(n)\n" +
		"B : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
		"C : @string = '(' & a: A & ')' & '-' => @(\"-\" + a)\n" +
		"parse Start\n";

	static string Nest(int depth, string sign)
	{
		return string.Concat(Enumerable.Repeat("(", depth)) + "a" + string.Concat(Enumerable.Repeat(")" + sign, depth));
	}

	[Fact]
	public void A_nest_read_once_per_alternative_costs_its_depth()
	{
		var with    = Compiled(Textbook, keeps: true, counts: true);
		var without = Compiled(Textbook, keeps: false, counts: true);

		long[] remembered = [.. new[] { 4, 8, 16, 32 }.Select(n => Entries(with, Nest(n, "-")))];
		long[] forgotten  = [.. new[] { 4, 8, 12 }.Select(n => Entries(without, Nest(n, "-")))];

		// Twice the depth, at most twice the entries and a little for the ends: linear.
		Assert.True(
			remembered[3] <= 2.2 * remembered[2] && remembered[2] <= 2.2 * remembered[1] && remembered[1] <= 2.2 * remembered[0],
			$"With the memo: {string.Join(", ", remembered)} rule entries at 4, 8, 16 and 32 levels.");

		// And without it, four levels more cost far more than twice as much: the doubling the memo takes away.
		Assert.True(
			forgotten[1] > 8 * forgotten[0] && forgotten[2] > 8 * forgotten[1],
			$"Without the memo: {string.Join(", ", forgotten)} rule entries at 4, 8 and 12 levels.");
	}

	[Theory]
	[InlineData("((a)-)-")]
	[InlineData("((a)+)-")]
	[InlineData("((a)-)+")]
	[InlineData("(((a)-)-)")]
	[InlineData("((a)-")]
	[InlineData("((a))")]
	[InlineData("((a)-)-)")]
	[InlineData("(a")]
	[InlineData("")]
	public void The_memo_answers_what_the_reader_without_it_answers(string input)
	{
		Assert.Equal(
			EmittedCode.Match(Compiled(Textbook, keeps: false), "Grammar", "TryParseStart", input),
			EmittedCode.Match(Compiled(Textbook, keeps: true), "Grammar", "TryParseStart", input));
	}

	/// <summary>A second entry is handed the value the first reading built, and the levels above it build on that.</summary>
	[Theory]
	[InlineData("((a)-)-", "--a")]
	[InlineData("(((a)+)-)-", "--+a")]
	[InlineData("((((a)-)-)-)-", "----a")]
	public void A_second_entry_is_handed_the_first_readings_value(string input, string value)
	{
		var with    = EmittedCode.Match(Compiled(Valued, keeps: true), "Grammar", "TryParseStart", input);
		var without = EmittedCode.Match(Compiled(Valued, keeps: false), "Grammar", "TryParseStart", input);

		Assert.True(with.IsSuccess, with.Error);
		Assert.Equal(value, with.Value);
		Assert.Equal(without, with);
	}

	/// <summary>
	/// A construction that may throw: what a reading held of that is let go with the reading, so
	/// nothing is remembered where the grammar says <c>ConstructionsMayThrow</c>, and the second
	/// entry throws as the first did. <c>((x)-)-</c> read the inner bracket as <c>B</c> first, whose
	/// <c>Name</c> threw into the held exception, and dropped it with the alternative; remembered,
	/// the second alternative would have been handed the value and nothing thrown.
	/// </summary>
	[Theory]
	[InlineData("((x)-)-")]
	[InlineData("(((x)-)-)-")]
	[InlineData("((a)-)-")]
	public void Where_a_construction_may_throw_nothing_is_remembered_and_the_held_exception_is_thrown(string input)
	{
		const string throwing =
			Lexical +
			"Start : @string = a: A & eof => @(a)\n" +
			"A : @string = b: B => @(b) | c: C => @(c) | n: Lexical.Name => @(n == \"x\" ? throw new System.InvalidOperationException(\"boom\") : n)\n" +
			"B : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
			"C : @string = '(' & a: A & ')' & '-' => @(\"-\" + a)\n" +
			"parse Start\n";

		var (diagnostics, source) = Compile(throwing, keeps: true, mayThrow: true);
		var hint = Assert.Single(diagnostics, static one => one.Id == GramCompiler.SharedRecursions);

		Assert.Contains("a construction may throw (ConstructionsMayThrow)", hint.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("Kept(pos", source, StringComparison.Ordinal);

		var with    = Answer(Compiled(throwing, keeps: true, mayThrow: true), input);
		var without = Answer(Compiled(throwing, keeps: false, mayThrow: true), input);

		Assert.Equal(without, with);
		Assert.Equal(input.Contains('x', StringComparison.Ordinal) ? "threw InvalidOperationException" : "--a", with);
	}

	/// <summary>
	/// A success read unbuilt — the first alternative calls <c>A</c> for nothing, so <c>A</c> is read
	/// with its constructions off — is remembered as that, and the second alternative, which builds,
	/// reads it again rather than take a value that was never built.
	/// </summary>
	[Theory]
	[InlineData("((a)-)-", "--a")]
	[InlineData("(((a)+)-)-", "--+a")]
	public void A_success_read_unbuilt_is_read_again_where_the_value_is_needed(string input, string value)
	{
		const string unused =
			Lexical +
			"Start : @string = A & '!' => @(\"!\") | a: A & eof => @(a)\n" +
			"A : @string = b: B => @(b) | c: C => @(c) | n: Lexical.Name => @(n)\n" +
			"B : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
			"C : @string = '(' & a: A & ')' & '-' => @(\"-\" + a)\n" +
			"parse Start\n";

		var with = EmittedCode.Match(Compiled(unused, keeps: true), "Grammar", "TryParseStart", input);

		Assert.True(with.IsSuccess, with.Error);
		Assert.Equal(value, with.Value);
		Assert.Equal(EmittedCode.Match(Compiled(unused, keeps: false), "Grammar", "TryParseStart", input), with);
	}

	/// <summary>A climbing rule is remembered at strength zero only: entered as an operand of its own operator, it is read.</summary>
	[Theory]
	[InlineData("((a)-)- + a", "--a+a")]
	[InlineData("a + ((a)-)- + (a)-", "a+--a+-a")]
	[InlineData("((a)-)- +", null)]
	public void A_climbing_rule_remembers_at_strength_zero_only(string input, string? value)
	{
		const string climbing =
			Lexical +
			"Start : @string = a: A & eof => @(a)\n" +
			"A : @string = left: A & '+' & right: A << 1 => @(left + \"+\" + right) | b: B => @(b) | c: C => @(c) | n: Lexical.Name => @(n)\n" +
			"B : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
			"C : @string = '(' & a: A & ')' & '-' => @(\"-\" + a)\n" +
			"parse Start\n";

		var with    = EmittedCode.Match(Compiled(climbing, keeps: true), "Grammar", "TryParseStart", input);
		var without = EmittedCode.Match(Compiled(climbing, keeps: false), "Grammar", "TryParseStart", input);

		Assert.Equal(without, with);
		Assert.Equal(value is not null, with.IsSuccess);

		if (value is not null)
			Assert.Equal(value, with.Value);
	}

	/// <summary>A nest read inside a look first is read again outside it, and the reading outside the look answers as the reader without the memo does.</summary>
	[Theory]
	[InlineData("((a)-)-", false)]
	[InlineData("((a)-)+", false)]
	[InlineData("((a)-", false)]
	[InlineData("((a)+)-!", false)]
	[InlineData("((a)-)-", true)]
	[InlineData("((a)-)+", true)]
	[InlineData("((a)-", true)]
	[InlineData("((a)+)-!", true)]
	public void A_reading_inside_a_look_is_not_remembered(string input, bool looking)
	{
		const string looked =
			Lexical +
			"Start : @string = ?=(A & '!') & a: A & '!' => @(a + \"!\") | a: A & eof => @(a)\n" +
			"A : @string = b: B => @(b) | c: C => @(c) | n: Lexical.Name => @(n)\n" +
			"B : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
			"C : @string = '(' & a: A & ')' & '-' => @(\"-\" + a)\n" +
			"parse Start\n";

		Assert.Equal(
			EmittedCode.Match(Compiled(looked, keeps: false), "Grammar", "TryParseStart", input),
			EmittedCode.Match(Compiled(looked, keeps: true, looking: looking), "Grammar", "TryParseStart", input));
	}

	/// <summary>
	/// A look that reads what follows it whole, and the same text read again after the look:
	/// <c>[! a / …]</c> looks at the tail, then reads it, and the tail holds the next level. Unless
	/// what the look read is remembered, every level is read twice per level above it — and where a
	/// level is not closed, the tail around it ends short of it, after a reading that tried it.
	/// </summary>
	const string LookedPair =
		Lexical +
		"Start : @string = v: V & eof => @(v)\n" +
		"V : @string = '[' & ('!' & ?=S)? & s: S & ']' => @(\"[\" + s + \"]\") | n: Lexical.Name => @(n)\n" +
		"S : @string = n: Lexical.Name & ('/' & v: V)? => @(v is null ? n : n + \"/\" + v)\n" +
		"parse Start\n";

	static string LookedNest(int depth, bool closed = true)
	{
		var text = "a";

		for (var i = 0; i < depth; i++)
			text = "[! a / " + text + (closed ? "]" : "");

		return text;
	}

	/// <remarks>
	/// Without the memo of successes a closed nest doubles with every level either way. An unclosed one fails
	/// inside its looks, and where the switch remembers what a rule read inside a look, the memo of failures
	/// remembers that there by itself, so it costs its depth; where it does not, it doubles too.
	/// </remarks>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void What_a_look_read_is_not_read_again_at_every_level(bool looking)
	{
		var with    = Compiled(LookedPair, keeps: true, counts: true, looking: looking);
		var without = Compiled(LookedPair, keeps: false, counts: true, looking: looking);

		// Each depth only while the one before it doubled no worse than linearly: a reading that doubles
		// with every level would not end at thirty-two.
		foreach (var closed in new[] { true, false })
		{
			var remembered = new List<long>();

			foreach (var depth in new[] { 4, 8, 16, 32 })
			{
				remembered.Add(Entries(with, LookedNest(depth, closed), accepted: closed));

				if (remembered.Count > 1 && remembered[^1] > 2.2 * remembered[^2])
					break;
			}

			long[] forgotten = [.. new[] { 4, 8, 12 }.Select(n => Entries(without, LookedNest(n, closed), accepted: closed))];

			Assert.True(
				remembered.Count == 4 && remembered[3] <= 2.2 * remembered[2],
				$"With the memo{(closed ? "" : ", unclosed")}{(looking ? ", while looking" : "")}: {string.Join(", ", remembered)} rule entries at 4, 8, 16 and 32 levels.");

			Assert.True(
				closed || !looking
					? forgotten[1] > 8 * forgotten[0] && forgotten[2] > 8 * forgotten[1]
					: forgotten[1] <= 2.2 * forgotten[0] && forgotten[2] <= 2.2 * forgotten[1],
				$"Without the memo{(closed ? "" : ", unclosed")}{(looking ? ", while looking" : "")}: {string.Join(", ", forgotten)} rule entries at 4, 8 and 12 levels.");
		}
	}

	/// <summary>What the look read is remembered for the look alone: the reading after it records what it refused, and builds.</summary>
	[Theory]
	[InlineData("[! a / [! a / a]]", false)]
	[InlineData("[! a / [a / [! a]]]", false)]
	[InlineData("[a / [! a / a]]", false)]
	[InlineData("[! a / [! a / a]", false)]
	[InlineData("[! a / [! a / ]]", false)]
	[InlineData("[! a / [! a / a / a]]", false)]
	[InlineData("[! a / [! a a]]", false)]
	[InlineData("[! a / [! a] a]", false)]
	[InlineData("[! a / a] x", false)]
	[InlineData("[! a / [! a / [! a / a", false)]
	[InlineData("[!", false)]
	[InlineData("[! a / [! a / a]]", true)]
	[InlineData("[! a / [a / [! a]]]", true)]
	[InlineData("[a / [! a / a]]", true)]
	[InlineData("[! a / [! a / a]", true)]
	[InlineData("[! a / [! a / ]]", true)]
	[InlineData("[! a / [! a / a / a]]", true)]
	[InlineData("[! a / [! a a]]", true)]
	[InlineData("[! a / [! a] a]", true)]
	[InlineData("[! a / a] x", true)]
	[InlineData("[! a / [! a / [! a / a", true)]
	[InlineData("[!", true)]
	public void What_a_look_remembered_answers_what_the_reader_without_it_answers(string input, bool looking)
	{
		var with    = EmittedCode.Match(Compiled(LookedPair, keeps: true, looking: looking), "Grammar", "TryParseStart", input);
		var without = EmittedCode.Match(Compiled(LookedPair, keeps: false), "Grammar", "TryParseStart", input);

		Assert.Equal(without, with);
	}

	/// <summary>
	/// The look's pair again, where the rule the look reads can be refused after a nested level of it
	/// succeeded: <c>S</c> reads a name and a nested <c>V</c>, or a name and <c>;</c>. A level that tried
	/// the nest, was refused at the end of the input and read <c>a ;</c> instead succeeded having been
	/// refused at the end; the level around it, refused after that, leaves its look starved.
	/// </summary>
	const string LookedRefusable =
		Lexical +
		"Start : @string = v: V & eof => @(v)\n" +
		"V : @string = '[' & ('!' & ?=S)? & s: S & ']' => @(\"[\" + s + \"]\") | n: Lexical.Name => @(n)\n" +
		"S : @string = n: Lexical.Name & '/' & v: V => @(n + \"/\" + v) | n: Lexical.Name & ';' => @(n + \";\")\n" +
		"parse Start\n";

	/// <summary>
	/// The same, where a level that succeeds was refused at the end of the input on the way: <c>S</c>
	/// ends with an optional <c>. . .</c>, which a text that stops after two dots tries to the end
	/// and gives up. The level around it then wants <c>]</c> at the first dot and is refused there,
	/// short of the end, and its look is starved only by what the level inside it was refused at.
	/// </summary>
	const string LookedStarved =
		Lexical +
		"Start : @string = v: V & eof => @(v)\n" +
		"V : @string = '[' & ('!' & ?=S)? & s: S & ']' => @(\"[\" + s + \"]\") | n: Lexical.Name => @(n)\n" +
		"S : @string = n: Lexical.Name & '/' & v: V & ('.' & '.' & '.')? => @(n + \"/\" + v) | n: Lexical.Name & '=' => @(n + \"=\")\n" +
		"parse Start\n";

	/// <summary>
	/// The look's pair again, where something read before the nest marks the input past it: the first
	/// alternative of <c>S</c> reads everything after the slash and wants three dots there, which a
	/// text ending in two dots refuses at the end, in a look, before the second alternative reads the
	/// nested level. Every level after that finds the input marked past where it begins, by what its
	/// own first alternative marks again.
	/// </summary>
	const string LookedPastTheNest =
		Lexical +
		"Start : @string = v: V & eof => @(v)\n" +
		"V : @string = '[' & ('!' & ?=S)? & s: S & ']' => @(\"[\" + s + \"]\") | n: Lexical.Name => @(n)\n" +
		"S : @string = n: Lexical.Name & '/' & Rest => @(n + \"/...\") | n: Lexical.Name & '/' & v: V => @(n + \"/\" + v) | n: Lexical.Name & '=' => @(n + \"=\")\n" +
		"Rest = ('[' | '!' | Lexical.Name | '/' | ']' | '=')* & ?=('.' & '.' & '.') & '.'\n" +
		"parse Start\n";

	static string MarkedNest(int depth, string tail)
	{
		return string.Concat(Enumerable.Repeat("[! a / ", depth)) + "[! a =]" + string.Concat(Enumerable.Repeat("]", depth)) + tail;
	}

	/// <summary>
	/// A level that finds the input already marked past where it begins, by a mark it leaves itself, cannot
	/// tell its own from what it found; its success is still remembered, for the readings that find the
	/// mark as far, which are all the ones that read it again here.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void What_a_look_read_is_remembered_where_the_input_was_marked_past_it(bool looking)
	{
		var with = Compiled(LookedPastTheNest, keeps: true, counts: true, looking: looking);

		foreach (var tail in new[] { "", " . .", " ." })
		{
			long[] remembered = [.. new[] { 4, 8, 16 }.Select(n => Entries(with, MarkedNest(n, tail), accepted: tail.Length == 0))];

			Assert.True(
				remembered[2] <= 2.2 * remembered[1] && remembered[1] <= 2.2 * remembered[0],
				$"With the memo, tail '{tail}': {string.Join(", ", remembered)} rule entries at 4, 8 and 16 levels.");
		}
	}

	/// <summary>
	/// The look's pair read in many looks, each of which first marks the input past the nest at a
	/// place one short of the look before: <c>C</c> reads the brackets around the nest in pairs, and
	/// the look after it is refused at the end of the input as far past the nest as the brackets
	/// still open. Every level of the nest reads everything after it once (<c>Rest</c>).
	/// </summary>
	const string LookedFallingMarks =
		Lexical +
		"Start = Item* & V & ')'* & '.' & '.' & '!' & eof\n" +
		"Item = ?=(Ctx) & '('\n" +
		"Ctx = C & ?=(')'* & '.' & '.' & '.') | '('* & V\n" +
		"C = '(' & C & ')' | Skip\n" +
		"Skip = ('[' | '!' | Lexical.Name | '/' | '=' | ']')*\n" +
		"V = '[' & ('!' & ?=S)? & S & ']' | Lexical.Name\n" +
		"S = Lexical.Name & '/' & Rest | Lexical.Name & '/' & V | Lexical.Name & '='\n" +
		"Rest = ('[' | '!' | Lexical.Name | '/' | ']' | '=') & Rest | '#'\n" +
		"parse Start\n";

	/// <remarks>
	/// Written without spaces before the dots: <c>Item*</c>, <c>Skip</c> and <c>')'*</c> are runs of one valueless thing,
	/// whose turns no seam stands between.
	/// </remarks>
	static string FallingMarks(int looks, int depth)
	{
		var nest = string.Concat(Enumerable.Repeat("(", looks)) + MarkedNest(depth, "") + string.Concat(Enumerable.Repeat(")", looks));

		return nest.Replace(" ", "", StringComparison.Ordinal) + " . .";
	}

	/// <summary>
	/// A reading inside a look begins from no marks, so what a level leaves is its own whatever the
	/// look around it marked before: a look that finds the input marked short of where an earlier
	/// one did is answered from the cell, and the nest is read once, not once for every look.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void What_a_look_read_is_remembered_whatever_the_looks_around_it_marked(bool looking)
	{
		var with = Compiled(LookedFallingMarks, keeps: true, counts: true, looking: looking);

		long[] remembered = [.. new[] { 16, 32, 64 }.Select(n => Entries(with, FallingMarks(n, 64), accepted: false))];

		Assert.True(
			remembered[2] <= 1.5 * remembered[0],
			$"With the memo: {string.Join(", ", remembered)} rule entries under 16, 32 and 64 looks, 64 levels.");
	}

	/// <summary>The same grammar, every prefix of a few such texts, each token in turn replaced by every other: the reader with the memo answers as the one without.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Every_prefix_reads_alike_under_looks_that_marked_the_input(bool looking)
	{
		var with    = Compiled(LookedFallingMarks, keeps: true, looking: looking);
		var without = Compiled(LookedFallingMarks, keeps: false);

		string[] tokens = ["(", ")", "[", "!", "a", "/", "=", ".", "]", "#"];

		var texts = new HashSet<string>(StringComparer.Ordinal);

		foreach (var deep in new[] { FallingMarks(2, 2), FallingMarks(3, 1), FallingMarks(1, 3) + " !" })
		{
			var words = deep.Replace("[!", "[ !", StringComparison.Ordinal).Replace("]", " ]", StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries);

			for (var cut = 1; cut <= words.Length; cut++)
			{
				texts.Add(string.Join(" ", words.Take(cut)));

				for (var at = 0; at < cut; at++)
				{
					foreach (var token in tokens)
					{
						var changed = words.Take(cut).ToArray();

						changed[at] = token;
						texts.Add(string.Join(" ", changed));
					}
				}
			}
		}

		var differing = texts
			.Select(text => (Text: text, With: EmittedCode.Match(with, "Grammar", "TryParseStart", text), Without: EmittedCode.Match(without, "Grammar", "TryParseStart", text)))
			.Where(static one => !Equals(one.With, one.Without))
			.Take(10)
			.ToList();

		Assert.True(differing.Count == 0, $"{texts.Count} texts; first that differ:\n" + string.Join("\n", differing.Select(static one => $"'{one.Text}': with {one.With}, without {one.Without}")));
	}

	/// <summary>
	/// Every short text over the shape's own tokens, and every prefix of a few deep nests
	/// with each token in turn replaced by every other: the reader with what a look remembered
	/// answers as the one without it, the outcome and its place included. A success answered from
	/// a look's cell reads nothing, so whatever the reading it stands for was refused at the end of
	/// the input has to come from the cell, or a look refused around it is no longer starved.
	/// </summary>
	[Theory]
	[InlineData(nameof(LookedPair), false)]
	[InlineData(nameof(LookedRefusable), false)]
	[InlineData(nameof(LookedStarved), false)]
	[InlineData(nameof(LookedPastTheNest), false)]
	[InlineData(nameof(LookedPair), true)]
	[InlineData(nameof(LookedRefusable), true)]
	[InlineData(nameof(LookedStarved), true)]
	[InlineData(nameof(LookedPastTheNest), true)]
	public void Every_short_text_reads_alike_with_what_a_look_remembered(string name, bool looking)
	{
		var grammar = name switch
		{
			nameof(LookedPair)      => LookedPair,
			nameof(LookedRefusable) => LookedRefusable,
			nameof(LookedStarved)   => LookedStarved,
			_                       => LookedPastTheNest,
		};
		var with    = Compiled(grammar, keeps: true, looking: looking);
		var without = Compiled(grammar, keeps: false);

		Assert.Contains("Kept(pos", Compile(grammar, keeps: true, looking: looking).Source, StringComparison.Ordinal);

		string[] tokens = grammar == LookedStarved || grammar == LookedPastTheNest ? ["[", "!", "a", "/", "=", ".", "]"] : ["[", "!", "a", "/", ";", "]"];

		var texts = new HashSet<string>(StringComparer.Ordinal) { "" };
		var level = new List<string> { "" };

		for (var length = 1; length <= (tokens.Length > 6 ? 6 : 7); length++)
		{
			level = [.. level.SelectMany(text => tokens.Select(token => text.Length == 0 ? token : text + " " + token))];
			texts.UnionWith(level);
		}

		string[] nests = grammar == LookedPastTheNest
			? ["[ ! a / [ ! a / [ ! a = ] ] ] . .", "[ ! a / [ ! a / [ ! a / [ ! a = ] ] ] ] .", "[ ! a / [ a / [ ! a = ] ] ] . . ."]
			: grammar == LookedStarved
			? ["[ ! a / [ ! a / [ ! a = ] . . . ] . . . ]", "[ ! a / [ ! a / [ ! a / [ ! a = ] ] . . . ] ]", "[ ! a / [ a / [ ! a = ] . . . ] . . . ]"]
			: ["[ ! a / [ ! a / [ ! a / a ; ] ] ]", "[ ! a / [ ! a / [ ! a ; ] ] ]", "[ ! a / [ ! a / [ ! a / a ] ] ]", "[ ! a / [ a / [ ! a / a ; ] ] ]"];

		foreach (var deep in nests)
		{
			var words = deep.Split(' ');

			for (var cut = 1; cut <= words.Length; cut++)
			{
				for (var at = 0; at < cut; at++)
				{
					foreach (var token in tokens)
					{
						var changed = words.Take(cut).ToArray();

						changed[at] = token;
						texts.Add(string.Join(" ", changed));
					}
				}
			}
		}

		var differing = texts
			.Select(text => (Text: text, With: Outcome(with, text), Without: Outcome(without, text)))
			.Where(static one => one.With != one.Without)
			.Take(10)
			.ToList();

		Assert.True(differing.Count == 0, $"{name}{(looking ? ", while looking" : "")}, {texts.Count} texts; first that differ:\n" + string.Join("\n", differing.Select(static one => $"'{one.Text}': with {one.With}, without {one.Without}")));

		static string Outcome(Assembly assembly, string input)
		{
			var match = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input])!;

			object? Read(string member)
			{
				return match.GetType().GetProperty(member)!.GetValue(match);
			}

			return (bool)Read("IsSuccess")!
				? $"ok {Read("Value")}"
				: $"{Read("Outcome")}@{Read("Position")}: {Read("Error")}";
		}
	}

	/// <summary>The look's pair is remembered by the rule the look reads, which is no entry of the recursion's failure memo on its own.</summary>
	[Fact]
	public void The_rule_a_look_reads_is_remembered_for_its_pair()
	{
		var (diagnostics, source) = Compile(LookedPair, keeps: true);

		var hint = Assert.Single(diagnostics, static one => one.Id == GramCompiler.SharedRecursions && one.Message.Contains("reads its lookahead", StringComparison.Ordinal));

		Assert.Contains("The parser remembers where 'S' succeeds", hint.Message, StringComparison.Ordinal);
		Assert.Contains("Kept(pos", source, StringComparison.Ordinal);
		Assert.Contains("kept 1: S", Reported(LookedPair), StringComparison.Ordinal);
	}

	/// <summary>What a reading answers, or the exception it threw, as one word.</summary>
	static string Answer(Assembly assembly, string input)
	{
		try
		{
			var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

			return match.IsSuccess ? (string)match.Value! : "refused: " + match.Error;
		}
		catch (TargetInvocationException thrown)
		{
			return "threw " + thrown.InnerException?.GetType().Name;
		}
		catch (InvalidOperationException)
		{
			return "threw InvalidOperationException";
		}
	}

	/// <summary>The hint at the rule: information, naming the choice, the recursion's rules remembered, and the rewrite.</summary>
	[Fact]
	public void The_hint_names_the_choice_and_the_rules_remembered()
	{
		var (diagnostics, source) = Compile(Textbook, keeps: true);
		var hint = Assert.Single(diagnostics, static one => one.Id == GramCompiler.SharedRecursions);

		Assert.Equal(GramSeverity.Info, hint.Severity);
		Assert.StartsWith("'A' tries its alternatives 1 and 2 in turn", hint.Message, StringComparison.Ordinal);
		Assert.Contains("The parser remembers where 'A' succeeds", hint.Message, StringComparison.Ordinal);
		Assert.Contains("factor the prefix the alternatives share", hint.Message, StringComparison.Ordinal);
		Assert.Contains("Kept(pos", source, StringComparison.Ordinal);
		Assert.Contains("kept 1: A", Reported(Textbook), StringComparison.Ordinal);
	}

	/// <summary>Over characters nothing is remembered, and the hint says so and that the rewrite is the remedy.</summary>
	[Fact]
	public void Over_characters_the_hint_says_the_rewrite_is_the_remedy()
	{
		const string characters =
			"Start = A & eof\n" +
			"A = B | C | ['a'..'z']+\n" +
			"B = '(' & A & ')' & '+'\n" +
			"C = '(' & A & ')' & '-'\n" +
			"parse Start\n";

		var (diagnostics, source) = Compile(characters, keeps: true, lexical: false);
		var hint = Assert.Single(diagnostics, static one => one.Id == GramCompiler.SharedRecursions);

		Assert.Contains("the parser cannot remember the recursion's successes here (the rules are read over characters)", hint.Message, StringComparison.Ordinal);
		Assert.Contains("Write the alternatives to read the shared text once", hint.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("Kept(pos", source, StringComparison.Ordinal);
	}

	/// <summary>Switched off, the hint says so, and nothing is remembered.</summary>
	[Fact]
	public void Switched_off_nothing_is_remembered()
	{
		var (diagnostics, source) = Compile(Textbook, keeps: false);
		var hint = Assert.Single(diagnostics, static one => one.Id == GramCompiler.SharedRecursions);

		Assert.Contains("the memo of successes is off", hint.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("Kept(pos", source, StringComparison.Ordinal);
	}

	/// <summary>A recursion no choice reads twice has no success remembered, and the reader is written as it was.</summary>
	[Fact]
	public void A_grammar_without_the_shape_is_written_as_it_was()
	{
		const string plain =
			Lexical +
			"Start = A & eof\n" +
			"A = '(' & A & ')' | Lexical.Name & '+' | Lexical.Name\n" +
			"parse Start\n";

		var (diagnostics, source) = Compile(plain, keeps: true);

		Assert.DoesNotContain(diagnostics, static one => one.Id == GramCompiler.SharedRecursions);
		Assert.DoesNotContain("Kept(pos", source, StringComparison.Ordinal);
		Assert.Equal(Compile(plain, keeps: false).Source, source);
	}

	/// <summary>
	/// The look's pair again, where the rule the look reads is also the one the recursion's stack probe stands in:
	/// a level that finds the stack low is carried onto a stack of its own from there.
	/// </summary>
	const string LookedDeepening =
		Lexical +
		"Start = V & eof\n" +
		"S = Lexical.Name & '/' & '[' & ('!' & ?=S)? & S & ']' & ('.' & '.' & '.')? | Lexical.Name & '/' & Lexical.Name | Lexical.Name & '='\n" +
		"V = '[' & ('!' & ?=S)? & S & ']' | Lexical.Name\n" +
		"parse Start\n";

	/// <summary>
	/// A nest deep enough for the reading to be carried onto other stacks answers as it does on one stack that holds
	/// it: a level of the rule a look reads, carried off where it begins, still leaves the marks it found, and a look
	/// refused around it is starved.
	/// </summary>
	[Trait("Stack", "small")]
	[Theory]
	[InlineData(" [! a =] . .", false)]
	[InlineData(" [! a =] .", false)]
	[InlineData(" [! a =] . . . ] .", false)]
	[InlineData(" [! a =] . .", true)]
	[InlineData(" [! a =] .", true)]
	[InlineData(" [! a =] . . . ] .", true)]
	public void A_level_carried_onto_another_stack_reads_as_on_one(string tail, bool looking)
	{
		var with = Compiled(LookedDeepening, keeps: true, looking: looking);
		var text = string.Concat(Enumerable.Repeat("[! a / ", 2000)) + tail;

		Assert.Equal(OnStack(with, text, 512 << 20), OnStack(with, text, 256 << 10));
		Assert.StartsWith("Incomplete", OnStack(with, text, 256 << 10), StringComparison.Ordinal);

		static string OnStack(Assembly assembly, string input, int size)
		{
			var answer = "";
			var thread = new System.Threading.Thread(
				() =>
				{
					var match = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

					answer = EmittedCode.Outcome(assembly, "Grammar", "TryParseStart", input) + "@" + match.Position + ": " + match.Error;
				},
				size);

			thread.Start();
			thread.Join();

			return answer;
		}
	}

	/// <summary>Rule entries of one reading, from a fresh zero.</summary>
	static long Entries(Assembly assembly, string input, bool accepted = true)
	{
		var counters = assembly.GetType("Grammar")!.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
			.SelectMany(static type => type.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
			.Where(static field => field.Name.StartsWith("CountEntered_", StringComparison.Ordinal))
			.ToList();

		Assert.NotEmpty(counters);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		Assert.Equal(accepted, EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess);

		return counters.Sum(static counter => (long)counter.GetValue(null)!);
	}

	static readonly Dictionary<(string, bool, bool, bool, bool), Assembly> _compiled = [];

	/// <param name="looking">Whether what a rule read inside a look is remembered apart (GramCompilerOptions.MemoiseWhileLooking).</param>
	static Assembly Compiled(string grammar, bool keeps, bool counts = false, bool mayThrow = false, bool looking = false)
	{
		lock (_compiled)
		{
			if (!_compiled.TryGetValue((grammar, keeps, counts, mayThrow, looking), out var assembly))
				_compiled[(grammar, keeps, counts, mayThrow, looking)] = assembly = EmittedCode.Compile(
					Compile(grammar, keeps, counts, mayThrow: mayThrow, looking: looking).Source, "Grammar", symbols: counts ? ["DOTGRAM_COUNTS"] : null);

			return assembly;
		}
	}

	static (IReadOnlyList<GramDiagnostic> Diagnostics, string Source) Compile(string grammar, bool keeps, bool counts = false, bool lexical = true, bool mayThrow = false, bool looking = false)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName             = "Grammar",
			CSharpScanner         = RoslynCSharpScanner.Instance,
			SymbolResolver        = Resolver(),
			Lexical               = lexical,
			CountRules            = counts,
			MemoiseSuccesses      = keeps,
			MemoiseWhileLooking   = looking,
			ConstructionsMayThrow = mayThrow,
		});

		Assert.DoesNotContain(result.Diagnostics, one => one.Severity == GramSeverity.Error);

		return (result.Diagnostics, result.Sources[0].Text);
	}

	/// <summary>What the generator asks C# questions of: the host as a build would have it.</summary>
	static RoslynSymbolResolver Resolver()
	{
		var host = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
			"Host",
			[Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("public partial class Grammar { }")],
			EmittedCode.References);

		return new RoslynSymbolResolver(host, "Grammar");
	}

	/// <summary>The report's word on which rules are remembered, and which keep their successes.</summary>
	static string Reported(string grammar)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Grammar",
			CSharpScanner  = RoslynCSharpScanner.Instance,
			SymbolResolver = Resolver(),
			Lexical        = true,
			ReportCarriers = true,
		});

		Assert.DoesNotContain(result.Diagnostics, one => one.Severity == GramSeverity.Error);

		return string.Join("\n", result.Carriers!.Where(static line => line.StartsWith("memo ", StringComparison.Ordinal)));
	}
}
