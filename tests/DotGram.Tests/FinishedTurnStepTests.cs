using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

using DotGram.Grammar;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The finished turns a replay steps over beside those that only recognize and open ways of their
/// own (<see cref="OpeningTurnStepTests"/>): turns that build a value, turns of a repetition that
/// keeps no way per turn, the steps of a fold, and turns that look ahead, ask a guard, call
/// themselves or stand under a mark.
/// </summary>
/// <remarks>
/// <para>
/// A turn that builds is stepped over only by the reader that builds as it reads, and only by its
/// replays that build nothing; the reader that records does not step over a turn that records. Each
/// row says how each carrier reads it, and the step written for it is held to that.
/// </para>
/// <para>
/// As there, each grammar is compiled with the step and with every turn called again
/// (<c>Machine.CallsOpeningTurnsAgain</c>), for both carriers, and every input is answered alike:
/// whether, how far, the value and the message. The value of a row holds every capture of the
/// turns kept, and the endings read turns back, so a replay that stood at the wrong turn shows.
/// </para>
/// </remarks>
public sealed class FinishedTurnStepTests
{
	/// <param name="Prefix">What every input of the row begins with.</param>
	/// <param name="Piece">One turn of the repetition: what the runs and the ladder repeat.</param>
	/// <param name="Pieces">What the random inputs are made of.</param>
	/// <param name="Ends">
	/// What follows a run of turns: endings that close it, that read turns back, and that refuse.
	/// </param>
	/// <param name="Refused">The ending of the ladder: a run of any length under it is refused.</param>
	/// <param name="Immediate">How the reader that builds as it reads steps (<see cref="Stepped"/>).</param>
	/// <param name="Deferred">How the reader that records steps.</param>
	/// <param name="Reference">Whether the reference interpreter reads the grammar.</param>
	/// <param name="Ladder">
	/// Whether a long run under <paramref name="Refused"/> is what the step makes linear.
	/// </param>
	sealed record Row(
		string   Name,
		string   Grammar,
		string   Prefix,
		string   Piece,
		string[] Pieces,
		string[] Ends,
		string   Refused,
		string   Immediate,
		string   Deferred,
		bool     Reference = true,
		bool     Ladder    = true);

	static readonly string[] ListPieces =
	[
		"x", "[", "[x", " ", "k", "=", "v", "!", "]", " k", " k=v", " k =v", " k = v", " k!", " kk=vv", "  ",
	];

	static readonly string[] TagPieces =
	[
		"x", "<", "<x", " ", "k", "=", "v", ">", "!", "(", ")", " k", " k=v", " k =v", " k=( k )", " k=( k=v k )", " kkk", " !",
	];

	static readonly string[] FoldPieces =
	[
		"a", "+", "*", " ", "^", "?", "+b", "*c", " +b", " *c", " ^d", "^d", " +b*c", "*c +b", " +b ^c",
	];

	static readonly string[] StampPieces =
	[
		" ", "k", "=", "v", " k", " k=v", " k =v", " k = v", ",", ";", "(", ")", " =", "x", ",k", ",k=v", ",k =v", " k ",
	];

	static readonly string[] PostfixPieces =
	[
		"-a", "a", "?", " *b", "*b", " ^c", "^c", " +d", "+d", "!", " ",
	];

	static readonly Row[] Rows =
	[
		// Every turn builds an item, and an item with a value comes back with a way still open: the
		// tail reads a turn back, and the value says which turns the list kept.
		new("a list whose items build", """
			trivia = none

			Start : @string = l: List & eof => @(l)
			List  : @string = '[' & h: Name & (' ' & i: Item)* & ' ' & l: Name & '!' => @(h + "[" + string.Join(",", i) + "]" + l)
			Item  : @string = n: Name & (' '? & '=' & v: Name)? => @(n + "=" + v)
			Name  : string = ['a'..'z']+
			""", "[x", " k=v", ListPieces, ["", "!", " k!", " k k!", " =", " k=v!", "]", " k =v!"], "", "chain unbuilt", ""),

		// The reading that stands is three turns back: it is found by replays that build nothing,
		// which step over the turns in front of the way that moved, past turns a retry has cut since.
		new("a tail that reads three items back", """
			trivia = none

			Start : @string = l: List & eof => @(l)
			List  : @string = '[' & h: Name & (' ' & i: Item)* & ' ' & a: Name & ' ' & b: Name & ' ' & c: Name & '!' => @(h + "[" + string.Join(",", i) + "]" + a + b + c)
			Item  : @string = n: Name & (' '? & '=' & v: Name)? => @(n + "=" + v)
			Name  : string = ['a'..'z']+
			""", "[x", " k=v", ListPieces, ["", "!", " k!", " k k k!", " k k k k!", " k=v k k k!", " k k=v k!", " ="], "", "chain unbuilt", ""),

		// Nothing after the list begins as an item does, so it keeps no way per turn, and its items
		// come back with ways open all the same.
		new("a list nothing asks an item back from", """
			trivia = none

			Start : @string = l: List & eof => @(l)
			List  : @string = '(' & (' ' & i: Item)* & ')' => @(string.Join(",", i))
			Item  : @string = n: Name & (' '? & '=' & v: Name)? => @(n + "=" + v)
			Name  : string = ['a'..'z']+
			""", "(", " k=v", [.. ListPieces, "(", ")"], ["", ")", " )", " =)", " k )", "=)", " k=)", " k =v)"], "", "own unbuilt", ""),

		// The same repetition where the turns only recognize: stepped over by every replay, on both
		// carriers.
		new("an open tag nothing asks an attribute back from", """
			trivia = none

			Start : @string = t: Tag & eof => @(t)
			Tag   : @string = '<' & n: Name & a: Attrs & '>' => @(n + "|" + a)
			Attrs : string = Attr*
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  : string = ['a'..'z']+
			""", "<x", " k=v", TagPieces, ["", ">", " >", " =>", " k >", "=>", " k=>", " k =v>"], "", "own", "own"),

		// The steps of a fold build, and each moves the ceiling the next one begins under. A term with
		// an exponent comes back with a way still open, and so does the space an operator may begin
		// with.
		new("a fold read at strengths", """
			trivia = none

			Start : @string = s: Sum & eof => @(s)
			Sum   : @string = left: Sum & ' '? & '+' & right: Sum << 1 => @("(" + left + "+" + right + ")")
			              | left: Sum & ' '? & '*' & right: Sum << 2 => @("(" + left + "*" + right + ")")
			              | t: Term => @(t)
			Term  : @string = n: Name & (' '? & '^' & e: Name)? => @(n + "^" + e)
			Name  : string = ['a'..'z']+
			""", "a", " +b ^c", FoldPieces, ["", " ?", " ^", "^", " +", " ^d", "*", "^d"], " ?", "chain ceiling unbuilt", ""),

		// The same steps with no strength to read them at: the fold keeps no way per step.
		new("a fold nothing asks a step back from", """
			trivia = none

			Start : @string = s: Sum & eof => @(s)
			Sum   : @string = a: Sum & ' '? & '+' & b: Term => @(a + "+" + b)
			              | a: Sum & ' '? & '*' & b: Term => @(a + "*" + b)
			              | one: Term => @(one)
			Term  : @string = n: Name & (' '? & '^' & e: Name)? => @(n + "^" + e)
			Name  : string = ['a'..'z']+
			""", "a", " +b ^c", FoldPieces, ["", " ?", " ^", "^", " +", " ^d", "*", "^d"], " ?", "own unbuilt", ""),

		// The steps of a fold read at strengths that only recognize: every replay steps over them, on
		// both carriers, to the ceiling the step it goes on from began under.
		new("a fold read at strengths whose steps only recognize", """
			trivia = none

			Start : @string = s: Sum & eof => @(s)
			Sum   : string = Sum & ' '? & '+' & Sum << 1
			               | Sum & ' '? & '*' & Sum << 2
			               | Term
			Term  = Name & (' '? & '^' & Name)?
			Name  : string = ['a'..'z']+
			""", "a", " +b ^c", FoldPieces, ["", " ?", " ^", "^", " +", " ^d", "*", "^d"], " ?", "chain ceiling", "chain ceiling"),

		// A postfix step lifts the ceiling: the step after it may be of a strength the prefix the rule
		// began with shut out. A replay that steps to such a step takes up the ceiling the step began
		// under; one that kept what the first operand left would refuse a step the first reading took,
		// and with it "-a? *b ^c?!", which stands only once the tail of its last term is read back.
		new("a fold whose ceiling a postfix step lifts", """
			trivia = none

			Start : string = Sum & eof | Sum & " ^" & Name & '?' & '!' & eof
			Sum   : string = Sum & ' '? & '*' & Sum << 5
			               | Sum & ' '? & '+' & Sum << 2
			               | Sum & '?' << 1
			               | '-' & Sum >> 4
			               | Term
			Term  = Name & (' '? & '^' & Name)?
			Name  : string = ['a'..'z']+
			""", "-a", "? *b ^c", PostfixPieces, ["", "?!", " ^c?!", "!", "?"], "!", "chain ceiling", "chain ceiling"),

		// The same where the steps build. The reader that builds as it reads steps over them only once
		// two ways are given back, the first being read building and the second writing the turns
		// down, so the ending has two marks to give back before the tail.
		new("a fold whose ceiling a postfix step lifts and whose steps build", """
			trivia = none

			Start : @string = s: Sum & eof => @(s) | s: Sum & " ^" & x: Name & '?' & '?' & '!' & eof => @(s + "|" + x)
			Sum   : @string = left: Sum & ' '? & '*' & right: Sum << 5 => @("(" + left + "*" + right + ")")
			              | left: Sum & ' '? & '+' & right: Sum << 2 => @("(" + left + "+" + right + ")")
			              | left: Sum & '?' << 1 => @("(" + left + "?)")
			              | '-' & operand: Sum >> 4 => @("-" + operand)
			              | t: Term => @(t)
			Term  : @string = n: Name & (' '? & '^' & e: Name)? => @(n + "^" + e)
			Name  : string = ['a'..'z']+
			""", "-a", "? *b ^c", PostfixPieces, ["", "??!", " ^c??!", "!", "?"], "!", "chain ceiling unbuilt", ""),

		// A look, a guard that reads nothing of the parse, and a value that holds attributes of its
		// own: such a turn leaves nothing behind, and every replay steps over it on both carriers.
		new("turns that look, ask a guard and call themselves", """
			trivia = none

			Start : @string = t: Tag & eof => @(t)
			Tag   : @string = '<' & n: Name & a: Attrs & (' ' & Name & '!' | ' '? & '>') => @(n + "|" + a)
			Attrs : string = Attr*
			Attr  = ' ' & ?!'!' & Name & when @(true) & (' '? & '=' & Value)?
			Value = Name | '(' & Attr* & ' '? & ')'
			Name  : string = ['a'..'z']+
			""", "<x", " k", TagPieces, ["", ">", " >", "!", " k!", " =", "=>", " k=( k ) k!"], "", "chain", "chain", Reference: false),

		// A mark is two records to the reader that records, and nothing but a count to the one that
		// builds.
		new("turns under a mark", """
			state : @int
			trivia = none

			Start : @string = t: Tag & eof => @(t)
			Tag   : @string = '<' & n: Name & a: Attrs & (' ' & Name & '!' | ' '? & '>') => @(n + "|" + a)
			Attrs : string = Attr*
			Attr  = ' ' & Name & (' '? & '=' & Value with state @(1))?
			Value = Name | '(' & Attr* & ' '? & ')'
			Name  : string = ['a'..'z']+
			""", "<x", " k", TagPieces, ["", ">", " >", "!", " k!", " =", "=>", " k=( k ) k!"], "", "chain", "", Reference: false),

		// The guard asks a value built before the turns began: it answers a turn stepped over as it
		// did.
		new("a guard that asks a value built before the turns", """
			trivia = none

			Start : @string = l: List & eof => @(l)
			List  : @string = '[' & h: Head & (' ' & i: Name & when @(h < 3) & (' '? & '=' & Name)?)* & ' ' & l: Name & '!' => @(h + "[" + string.Join(",", i) + "]" + l)
			Head  : @int = n: Name => @(n.Length)
			Name  : string = ['a'..'z']+
			""", "[x", " k=v", [.. ListPieces, "[xxx"], ["", "!", " k!", " k k!", " =", " k=v!", "]", " k =v!"], "", "chain unbuilt", "", Reference: false),

		// The list is found by retries inside the rule around it, whose replays write its turns down,
		// and is then read again by the retries of the start, the first of which builds and calls
		// every turn: what was written down is taken back there, and written again by the replay
		// after it.
		new("a list found inside a rule and read again by the rule around", """
			trivia = none

			Start : @string = w: Wrap & r: Rest & eof => @(w + "|" + r)
			Wrap  : @string = l: List & ?=('=' & Name & ('.' | ' ') | ' ' & 'c') => @(l)
			List  : @string = '[' & (' ' & i: Item)* & t: Tail => @(string.Join(",", i) + "/" + t)
			Item  : @string = n: Name & ('=' & v: Name)? => @(n + "=" + v)
			Tail  : string = ('=' & Name)?
			Rest  : string = '=' & Name & ' ' & Name & '=' & Name & '.' | ' ' & 'c' & '.'
			Name  : string = ['a'..'c']
			""", "[", " a=b", ["[", " ", "a", "b", "c", "=", ".", " a", " a=b", " c", " c=b", "=b"], ["", ".", "=b.", " c.", " a.", " c=b a=b.", "=b a=b.", " a=b c."], "",
			"chain unbuilt", "", Ladder: false),
		// A repetition inside the first turn of another stands at the same place on the tape, as the text
		// opens them, and its notes are found there among the outer one's by its own number.
		new("lists nested at one place, building", """
			trivia = none

			Start : @string = l: List & eof => @(l)
			List  : @string = '(' & (g: Group & ';')* & ')' => @(string.Join("/", g))
			Group : @string = (' ' & i: Item)* => @(string.Join(",", i))
			Item  : @string = n: Name & (' '? & '=' & v: Name)? => @(n + "=" + v)
			Name  : string = ['a'..'z']+
			""", "(", " k =v", StampPieces, ["", ")", " )", ";)", " =)", " k;)", " k =v;)", " k ;)"], "", "own unbuilt", "", Ladder: false),

		// The same where the turns only recognize.
		new("lists nested at one place, recognizing", """
			trivia = none

			Start  : string = '(' & Groups & ')' & eof
			Groups : string = (Attr* & ';')*
			Attr   = ' ' & Name & (' '? & '=' & Name)?
			Name   : string = ['a'..'z']+
			""", "(", " k =v", StampPieces, ["", ")", " )", ";)", " =)", " k;)", " k =v;)", " k ;)"], "", "own", "own", Ladder: false),

		// The outer list has a fewest: it is stamped where its first turn after them is offered, the
		// inner one where it begins.
		new("lists nested at one place, the outer with a fewest", """
			trivia = none

			Start : @string = l: List & eof => @(l)
			List  : @string = '(' & (g: Group & ';')+ & ')' => @(string.Join("/", g))
			Group : @string = (' ' & i: Item)+ => @(string.Join(",", i))
			Item  : @string = n: Name & (' '? & '=' & v: Name)? => @(n + "=" + v)
			Name  : string = ['a'..'z']+
			""", "(", " k =v", StampPieces, ["", ")", " )", ";)", " =)", " k;)", " k =v;)", " k ;)"], "", "own unbuilt", "", Ladder: false),

		// Two lists one after the other: where the first reads no turn, the second stands at its place.
		new("two lists at one place, one after the other", """
			trivia = none

			Start : string = '(' & A1 & A2 & ')' & eof
			A1    : string = (' ' & Name & (' '? & '=' & Name)?)*
			A2    : string = (',' & Name & (' '? & '=' & Name)?)*
			Name  : string = ['a'..'z']+
			""", "(", " k =v", StampPieces, ["", ")", " )", ",)", " =)", ",k )", " k ,k =v)", ",k ,k)"], "", "own", "own", Ladder: false),

		// One list read twice, the second time at the place the first left where it read no turn: the
		// same number at one place, told apart by where in the text each stood.
		new("one list read twice at one place", """
			trivia = none

			Start : string = '(' & Attrs & ';' & Attrs & ')' & eof
			Attrs : string = Attr*
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  : string = ['a'..'z']+
			""", "(", " k =v", StampPieces, ["", ")", " )", ";)", " =)", ";k )", " k ; k =v)", "; k ; k)"], "", "own", "own", Ladder: false),

		// A list inside an item of itself: the same number at one place, nested, at another place in the
		// text.
		new("a list inside its own items, building", """
			trivia = none

			Start : @string = v: Value & eof => @(v)
			Value : @string = n: Name => @(n) | '(' & (' ' & i: Item)* & ')' => @("(" + string.Join(",", i) + ")")
			Item  : @string = n: Name & (' '? & '=' & v: Value)? => @(n + "=" + v)
			Name  : string = ['a'..'z']+
			""", "(", " k =( k =v)", [.. StampPieces, " k=(", " k=( k)", " k =( k =v)"], ["", ")", " )", "))", " =)", " k ))", " k =v)", ")) k)"], "", "own unbuilt", "", Ladder: false),

		// The same where the turns only recognize.
		new("a list inside its own items, recognizing", """
			trivia = none

			Start : string = Value & eof
			Value : string = Name | '(' & Item* & ')'
			Item  = ' ' & Name & (' '? & '=' & Value)?
			Name  : string = ['a'..'z']+
			""", "(", " k =( k =v)", [.. StampPieces, " k=(", " k=( k)", " k =( k =v)"], ["", ")", " )", "))", " =)", " k ))", " k =v)", ")) k)"], "", "own", "own", Ladder: false),

		// A look reads the list first, and the reading after it reads it again from the same place.
		new("a list read after a look at it", """
			trivia = none

			Start : string = '(' & ?=(Attr* & ')') & Attr* & ')' & eof | '(' & Attr* & ';' & eof
			Attr  = ' ' & Name & (' '? & '=' & Name)?
			Name  : string = ['a'..'z']+
			""", "(", " k =v", StampPieces, ["", ")", " )", ";", " =)", " k ;", " k =v)", " k ;)"], "", "own", "own", Ladder: false),
	];

	/// <summary>Repetitions no replay steps over, on either carrier, and why.</summary>
	static readonly (string Name, string Grammar)[] Left =
	[
		// A hook handed the context may tell how many times it was asked.
		("a grammar with a context", """
			context : @object
			trivia = none

			Start : @string = l: List & eof => @(l)
			List  : @string = '[' & h: Name & (' ' & i: Item)* & ' ' & l: Name & '!' => @(h + "[" + string.Join(",", i) + "]" + l)
			Item  : @string = n: Name & (' '? & '=' & v: Name)? => @(n + "=" + v)
			Name  : string = ['a'..'z']+
			"""),

		// The guard reads what the turn itself leaves.
		("a guard that asks what the turn captures", """
			trivia = none

			Start : @string = l: List & eof => @(l)
			List  : @string = '[' & h: Name & (' ' & i: Item & when @(i.Length < 9))* & ' ' & l: Name & '!' => @(h + "[" + string.Join(",", i) + "]" + l)
			Item  : @string = n: Name & (' '? & '=' & v: Name)? => @(n + "=" + v)
			Name  : string = ['a'..'z']+
			"""),

		// The turns a replay could step over are as few as the most.
		("a repetition with a most", """
			trivia = none

			Start : @string = l: List & eof => @(l)
			List  : @string = '[' & h: Name & (' ' & i: Item){0,5} & ' ' & l: Name & '!' => @(h + "[" + string.Join(",", i) + "]" + l)
			Item  : @string = n: Name & (' '? & '=' & v: Name)? => @(n + "=" + v)
			Name  : string = ['a'..'z']+
			"""),
	];

	public static TheoryData<string> Names => new(Rows.Select(static row => row.Name));

	public static TheoryData<string> Laddered => new(Rows.Where(static row => row.Ladder).Select(static row => row.Name));

	public static TheoryData<string> LeftNames => new(Left.Select(static row => row.Name));

	/// <summary>
	/// Every input answered by the reader that steps over the turns as by the one that calls them
	/// again — whether, how far, the value and the message — with both carriers; and accepted or
	/// refused as the reference interpreter says.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void Every_input_is_answered_as_when_every_turn_is_called_again_and_as_the_reference_answers_it(string name)
	{
		var row    = Rows.Single(one => one.Name == name);
		var differ = OpeningTurnStepTests.Differences(row.Name, row.Grammar + "\nparse Start\n", Inputs(row), row.Reference);

		Assert.True(differ.Count == 0, string.Join("\n", differ));
	}

	/// <summary>
	/// What the rows compare can tell a wrong replay from a right one: each row's inputs are accepted
	/// with more than one value, and refused at more than one place with more than one message.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void The_answers_of_a_row_tell_its_inputs_apart(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var parser  = EmittedCode.Compile(OpeningTurnStepTests.Source(row.Grammar + "\nparse Start\n", CarrierKind.Immediate, counts: false, stepped: true));
		var answers = Inputs(row).Select(input => EmittedCode.Match(parser, "Grammar", "TryParseStart", input)).ToList();
		var refused = answers.Where(static one => !one.IsSuccess).ToList();

		Assert.True(answers.Where(static one => one.IsSuccess).Select(static one => one.Value).Distinct().Count() > 1, $"{name}: every value is the same");
		Assert.True(refused.Select(static one => one.Position).Distinct().Count() > 1, $"{name}: every refusal stands at one place");
		Assert.True(refused.Select(static one => one.Error).Distinct().Count() > 1, $"{name}: every refusal says the same");
	}

	/// <summary>
	/// Each carrier steps over the turns of a row as the row says, and the reader without the step
	/// does not step: where a carrier is said not to, the step changes nothing in what is written
	/// for it.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void Every_row_is_stepped_over_as_it_says(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Grammar + "\nparse Start\n";

		foreach (var (carrier, expected) in new[] { (CarrierKind.Immediate, row.Immediate), (CarrierKind.Deferred, row.Deferred) })
		{
			var with    = OpeningTurnStepTests.Source(grammar, carrier, counts: false, stepped: true);
			var without = OpeningTurnStepTests.Source(grammar, carrier, counts: false, stepped: false);

			Assert.True(Stepped(with) == expected, $"{name}, {carrier}: stepped \"{Stepped(with)}\", not \"{expected}\"");
			Assert.True(Stepped(without).Length == 0, $"{name}, {carrier}: the reader without the step still steps: \"{Stepped(without)}\"");
			Assert.True(expected.Length > 0 || with == without, $"{name}, {carrier}: the step changes a reader it is not written for");
		}
	}

	/// <summary>What no replay steps over is written as it was before any replay stepped.</summary>
	[Theory]
	[MemberData(nameof(LeftNames))]
	public void What_is_not_stepped_over_is_written_as_it_was(string name)
	{
		var grammar = Left.Single(one => one.Name == name).Grammar + "\nparse Start\n";

		foreach (var carrier in new[] { CarrierKind.Immediate, CarrierKind.Deferred })
		{
			var with = OpeningTurnStepTests.Source(grammar, carrier, counts: false, stepped: true);

			Assert.True(Stepped(with).Length == 0, $"{name}, {carrier}: stepped \"{Stepped(with)}\"");
			Assert.True(with == OpeningTurnStepTests.Source(grammar, carrier, counts: false, stepped: false), $"{name}, {carrier}: the step changes the reader");
		}
	}

	/// <summary>
	/// A run of n turns refused after the last: read in rule entries linear in n by each carrier
	/// that steps over them, and in entries that grow with the square of n without the step.
	/// </summary>
	[Theory]
	[MemberData(nameof(Laddered))]
	public void A_long_run_of_turns_refused_after_the_last_is_read_in_entries_linear_in_its_length(string name)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Grammar + "\nparse Start\n";

		foreach (var (carrier, expected) in new[] { (CarrierKind.Immediate, row.Immediate), (CarrierKind.Deferred, row.Deferred) })
		{
			if (expected.Length == 0)
				continue;

			var with    = Ladder(grammar, carrier, stepped: true, row);
			var without = Ladder(grammar, carrier, stepped: false, row);

			TestContext.Current.SendDiagnosticMessage($"{name}, {carrier}: with the step {string.Join(", ", with)}; without it {string.Join(", ", without)}");

			Assert.True(OpeningTurnStepTests.Growth(with).All(static ratio => ratio <= 2.3), $"{name}, {carrier}: entries grew more than linearly: " + string.Join(", ", with));
			Assert.True(
				OpeningTurnStepTests.Growth(without).All(static ratio => ratio >= 3.5),
				$"{name}, {carrier}: without the step the ladder no longer grows with the square, so it proves nothing: " + string.Join(", ", without));
		}
	}

	/// <summary>
	/// How a reader steps over finished turns, in words: <c>chain</c> where it walks back along the
	/// turns written down beside their ways, <c>own</c> where the repetition has a way of its own to
	/// step from, <c>ceiling</c> where the ceiling of a fold is written down with each turn,
	/// <c>unbuilt</c> where only a replay that builds nothing steps and one that builds takes back
	/// what was written down.
	/// </summary>
	static string Stepped(string source)
	{
		var said = new List<string>();

		if (Regex.IsMatch(source, @"while \(w\d+ >= ways\.Count\)"))
			said.Add("chain");

		if (source.Contains("ways.Step(h", StringComparison.Ordinal))
			said.Add("own");

		if (source.Contains("ways.Ceil(w", StringComparison.Ordinal))
			said.Add("ceiling");

		if (source.Contains("ways.Unchain(w", StringComparison.Ordinal) || source.Contains("ways.Unclose(h", StringComparison.Ordinal))
			said.Add("unbuilt");

		return string.Join(" ", said);
	}

	/// <summary>
	/// The rule entries of a run of 128, 256, 512 and 1,024 turns under the row's refused ending.
	/// </summary>
	static long[] Ladder(string grammar, CarrierKind carrier, bool stepped, Row row)
	{
		var parser = EmittedCode.Compile(OpeningTurnStepTests.Source(grammar, carrier, counts: true, stepped), "Grammar", symbols: ["DOTGRAM_COUNTS"]);

		return
		[
			.. new[] { 128, 256, 512, 1024 }.Select(
				n => OpeningTurnStepTests.Entries(parser, row.Prefix + string.Concat(Enumerable.Repeat(row.Piece, n)) + row.Refused)),
		];
	}

	/// <summary>
	/// Runs of the row's turn of every length an ending reads back from, under every ending; every
	/// piece inside such a run; and random runs of the pieces.
	/// </summary>
	static List<string> Inputs(Row row)
	{
		var random = new Random(20261223 + row.Name.Length);
		var made   = new HashSet<string>(StringComparer.Ordinal) { "", row.Prefix };

		foreach (var end in row.Ends)
		{
			for (var turns = 0; turns <= 7; turns++)
				made.Add(row.Prefix + string.Concat(Enumerable.Repeat(row.Piece, turns)) + end);

			foreach (var piece in row.Pieces)
			{
				made.Add(row.Prefix + piece + end);
				made.Add(row.Prefix + row.Piece + piece + row.Piece + row.Piece + end);
			}
		}

		for (var i = 0; i < 1000; i++)
		{
			var built = new StringBuilder(random.Next(8) == 0 ? "" : row.Prefix);

			for (var length = random.Next(1, 10); length > 0; length--)
				built.Append(row.Pieces[random.Next(row.Pieces.Length)]);

			built.Append(row.Ends[random.Next(row.Ends.Length)]);
			made.Add(built.ToString());
		}

		return [.. made];
	}
}
