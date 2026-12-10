using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A repetition a turn of which, given back, only the same repetition in another reading of its rule could take
/// (<see cref="Regrouping"/>): a construct that runs to the right — <c>let … E</c>, <c>- E</c>, an <c>else</c> — nested in
/// a loop of the rule it ends with. The turn is never given back, a refused input is read once and not in every
/// grouping, and every input is answered as it was.
/// </summary>
public sealed class RegroupingTests
{
	/// <summary>
	/// Recognizers of the host that count their calls — the engine counts no rule entries, so they are its work — and two
	/// questions a guard asks of a text.
	/// </summary>
	const string Host = """
		public static long Calls;
		static bool N(System.ReadOnlySpan<char> input, ref int p) { Calls++; if (p < input.Length && input[p] == 'n') { p++; return true; } return false; }
		static bool X(System.ReadOnlySpan<char> input, ref int p) { Calls++; if (p < input.Length && input[p] == 'x') { p++; return true; } return false; }
		static bool A(System.ReadOnlySpan<char> input, ref int p) { Calls++; if (p < input.Length && input[p] == 'a') { p++; return true; } return false; }
		static bool Small(string s) { return s.Length < 4; }
		static bool NoTrail(string s) { return !s.EndsWith(" "); }
		""";

	internal static GramCompilation Compiled(
		string grammar, bool direct = true, bool regroup = true, bool countRules = false, CarrierKind carrier = CarrierKind.Auto, bool seamStops = true,
		bool joinSeams = true)
	{
		return GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName         = "Grammar",
			Direct            = direct,
			Carrier           = carrier,
			CountRules        = countRules,
			SettleRegroupings = regroup,
			NarrowSeamStops   = seamStops,
			JoinSeams         = joinSeams,
			SymbolResolver    = PermissiveSymbolResolver.Instance,
			CSharpScanner     = RoslynCSharpScanner.Instance,
		});
	}

	internal static Assembly Emitted(GramCompilation result, bool counted = false)
	{
		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return EmittedCode.Compile(
			result.Sources[0].Text, "Grammar", declarationMembers: Host, sourceParts: result.Sources.Skip(1).Select(static one => one.Text),
			symbols: counted ? ["DOTGRAM_COUNTS"] : null);
	}

	/// <summary>What is said of every repetition of a grammar that may follow itself: the rule, then the verdict.</summary>
	static string Said(string grammar)
	{
		var result = Compiled(grammar);

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return string.Join(" ", Regrouping.Of(result.Graph!).Select(static one => $"{one.Rule.Name}:{one.Verdict}"));
	}

	// The shapes, each with the pieces of a refused input: a head read `Heads` times a level, a middle, a unit a level, an end.

	const string Let         = "T = E & ';'\nE = P | E & '+' & P\nP = @N | 'l' & E\nparse T";
	const string Negation    = "T = E & ';'\nE = P | E & '+' & P\nP = @N | '-' & E\nparse T";
	const string PrefixBase  = "T = E & ';'\nE = @N | 'l' & E | E & '+' & @N\nparse T";
	const string Repeated    = "T = E & ';'\nE = P & ('+' & P)*\nP = @N | 'l' & E\nparse T";
	const string RightRun    = "T = E & ';'\nE = @N & ('+' & E)*\nparse T";
	const string Forwarded   = "T = E & ';'\nE = @N & ('+' & O)*\nO = E\nparse T";
	const string Dangling    = "T = S & ';'\nS = 'i' & S & ('e' & S)? | @X\nparse T";
	const string WeakPrefix  = "T = E & ';'\nE = E & '+' & E << 1 | 'l' & E >> 0 | @N\nparse T";
	const string PlainPrefix = "T = E & ';'\nE = E & '+' & E << 1 | 'l' & E | @N\nparse T";
	const string EvenPrefix  = "T = E & ';'\nE = E & '+' & E << 1 | 'l' & E >> 1 | @N\nparse T";
	const string OptionAfter = "T = E & ';'\nE = E & '+' & E & 'x'? << 1 | @N\nparse T";
	const string OptionRight = "T = E & ';'\nE = E & '+' & E & 'x'? >> 1 | @N\nparse T";
	const string OptionTwo   = "T = E & ';'\nE = E & '+' & E & 'x'? << 1 | E & '*' & E << 2 | @N\nparse T";
	const string Ternary     = "T = E & ';'\nE = E & '?' & E & (':' & E)? >> 1 | @N\nparse T";
	const string Piped       = "T = Pipe & ';'\nPipe = Comma & ('|' & Pipe)?\nComma = Comma & ',' & Element | Element\nElement = @N & '\\\\' & '|' & Pipe | @N\nparse T";
	const string MinusPost   = "T = Term & ';'\nTerm = Term & '.' & @A | Primary\nPrimary = @N | '-' & Term\nparse T";
	const string TryCatch    = "T = Term & ';'\nTerm = Term & '.' & @A | Primary\nPrimary = @N | 't' & Term & ('c' & Term)?\nparse T";
	const string TwoLevels   = "T = E & ';'\nE = M | E & '+' & M\nM = U | M & '*' & U\nU = @N | '-' & E\nparse T";
	const string SpacedLet   = "trivia = { ' '* }\nT = E & ';'\nE = P | E & '+' & P\nP = @N | \"let\" & E\nparse T";
	const string SpacedElse  = "trivia = { ' '* }\nT = S & ';'\nS = \"if\" & 'c' & S & (\"else\" & S)? | @X\nparse T";
	const string SpacedTail  = "trivia = { ' '* }\nT = Pipe & ';'\nPipe = left: Comma & right: PipeTail?\nPipeTail = '|' & Pipe\nComma = Comma & ',' & Element | Element\nElement = @N & \"as\" & '|' & Pipe | @N\nparse T";
	const string ValuedLet   = "trivia = { ' '* }\nT : @int = e: E & ';' => @(e)\nE : @int = p: P => @(p) | l: E & '+' & r: P => @(l + r)\nP : @int = @N => @(1) | \"let\" & e: E => @(e * 2)\nparse T";

	public static TheoryData<string, string, int, string, string, string, int, bool> Ladders()
	{
		var data = new TheoryData<string, string, int, string, string, string, int, bool>();

		foreach (var direct in new[] { true, false })
		{
			data.Add(Let,         "",       0, "n", "+ln",       "!", 8, direct);
			data.Add(Negation,    "",       0, "n", "+-n",       "!", 8, direct);
			data.Add(PrefixBase,  "l",      1, "n", "+n",        "!", 6, direct);
			data.Add(Repeated,    "",       0, "n", "+ln",       "!", 8, direct);
			data.Add(RightRun,    "",       0, "n", "+n",        "!", 8, direct);
			data.Add(Forwarded,   "",       0, "n", "+n",        "!", 8, direct);
			data.Add(Dangling,    "i",      2, "x", "ex",        "!", 6, direct);
			data.Add(WeakPrefix,  "",       0, "n", "+ln",       "!", 8, direct);
			data.Add(PlainPrefix, "",       0, "n", "+ln",       "!", 8, direct);
			data.Add(EvenPrefix,  "",       0, "n", "+ln",       "!", 8, direct);
			data.Add(OptionAfter, "",       0, "n", "+n",        "!", 8, direct);
			data.Add(OptionRight, "",       0, "n", "+n",        "!", 8, direct);
			data.Add(OptionTwo,   "",       0, "n", "+n",        "!", 8, direct);
			data.Add(Ternary,     "n?",     1, "n", ":n",        "!", 12, direct);
			data.Add(Piped,       "",       0, "n", ",n\\|n",    "!", 6, direct);
			data.Add(MinusPost,   "-",      1, "n", ".a",        "!", 6, direct);
			data.Add(TryCatch,    "t",      2, "n", "cn",        "!", 6, direct);
			data.Add(TwoLevels,   "",       0, "n", "+-n*n",     "!", 6, direct);
			data.Add(SpacedLet,   "",       0, "n", " + let n",  " !", 8, direct);
			data.Add(SpacedElse,  "if c ",  2, "x", " else x",   " !", 6, direct);
			data.Add(SpacedTail,  "",       0, "n", " , n as | n", " !", 6, direct);
			data.Add(ValuedLet,   "",       0, "n", " + let n",  " !", 8, direct);
		}

		return data;
	}

	/// <summary>
	/// The refusal of each shape, counted: without the proof the work more than trebles for two more levels — every
	/// level is read in each grouping of the ones inside it — and with it the work is the input's length, or its square
	/// where a turn keeps ways of its own. Rule entries by methods and calls of the host's recognizer in the engine, which
	/// counts no entries; never a clock.
	/// </summary>
	[Theory]
	[MemberData(nameof(Ladders))]
	public void A_refusal_is_read_once_and_not_in_every_grouping(
		string grammar, string head, int heads, string middle, string unit, string end, int levels, bool direct)
	{
		var plain   = Emitted(Compiled(grammar, direct, regroup: false, countRules: true), counted: true);
		var settled = Emitted(Compiled(grammar, direct, countRules: true), counted: true);

		ReadOnce(plain, settled, head, heads, middle, unit, end, levels);
	}

	/// <summary>
	/// A refused input of a shape, counted by the parser that reads it in every grouping and by the one that does not:
	/// the first more than trebles its work for two more levels, the second grows by at most a quadratic's increment.
	/// </summary>
	internal static void ReadOnce(Assembly plain, Assembly settled, string head, int heads, string middle, string unit, string end, int levels)
	{
		string Input(int size)
		{
			return new StringBuilder().Insert(0, head, heads * size) + middle + new StringBuilder().Insert(0, unit, size) + end;
		}

		// Without the proof: two more levels, more than three times the work (the least of the shapes doubles it a level).
		// So that the ladder below goes on proving something.
		var before = Work(plain, Input(levels - 2));
		var after  = Work(plain, Input(levels));

		Assert.True(after > 3 * before, $"without the proof {before} at {levels - 2} levels and {after} at {levels}");

		var work = new List<long>();

		// With it: each doubling's increment at most a quadratic's and a margin. Asked after every size, before the next
		// is read, so that a parser that reads every grouping again fails here by name and does not run for hours at
		// the next size.
		foreach (var size in new[] { 16, 32, 64, 128 })
		{
			work.Add(Work(settled, Input(size)));

			var i = work.Count - 1;

			if (i > 0)
				Assert.True(work[i] <= 8 * work[i - 1], $"{work[i]} at {size} levels after {work[i - 1]} at {size / 2}");

			if (i > 1)
			{
				var exponent = Math.Log2((double)(work[i] - work[i - 1]) / Math.Max(1, work[i - 1] - work[i - 2]));

				Assert.True(exponent <= 2.3, $"increment exponent {exponent:F2} ({string.Join(", ", work)})");
			}
		}
	}

	/// <summary>
	/// The work of a refused input: rule entries by methods and calls of the host's recognizer in the engine, which
	/// counts no entries; never a clock.
	/// </summary>
	internal static long Work(Assembly parser, string input)
	{
		var type     = parser.GetType("Grammar")!;
		var calls    = type.GetField("Calls", BindingFlags.Public | BindingFlags.Static)!;
		var counters = type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
			.Prepend(type)
			.SelectMany(static nested => nested.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
			.Where(static field => field.FieldType == typeof(long) && (field.Name.StartsWith("Count", StringComparison.Ordinal) || field.Name.Contains("Scanned", StringComparison.Ordinal)))
			.ToList();

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		calls.SetValue(null, 0L);

		Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseT", input).IsSuccess);

		return counters.Sum(static counter => (long)counter.GetValue(null)!) + (long)calls.GetValue(null)!;
	}

	/// <summary>
	/// What is said of each repetition that may follow itself (<see cref="Regrouping.Of"/>): settled where the two readings
	/// differ in nothing but the grouping.
	/// </summary>
	[Theory]
	[InlineData(Let,         "E:Settled")]
	[InlineData(PrefixBase,  "E:Settled")]
	[InlineData(RightRun,    "E:Settled")]
	[InlineData(Dangling,    "S:Settled")]
	[InlineData(WeakPrefix,  "E:Settled")]
	[InlineData(OptionAfter, "E:Settled E:Settled")]
	[InlineData(Ternary,     "E:Settled E:Settled")]
	[InlineData(Piped,       "Pipe:Settled Comma:Settled")]
	[InlineData(TryCatch,    "Term:Settled Primary:Settled")]
	[InlineData(TwoLevels,   "E:Settled M:Settled")]
	[InlineData(SpacedLet,   "E:Settled")]
	[InlineData(SpacedElse,  "S:Settled")]
	[InlineData(SpacedTail,  "Pipe:Settled Comma:Settled")]
	// A seam that gives back what it read is read as nothing after the turn, like any optional.
	[InlineData("trivia = ' '*\nT = S & ';'\nS = \"if\" & 'c' & S & (\"else\" & S)? | 'x'\nparse T", "S:Settled")]
	// The text of the whole expression is the same however it is grouped.
	[InlineData("T = e: E & when @(Small(e)) & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & E\nparse T", "E:Settled")]
	// Brackets close the construct: nothing follows itself.
	[InlineData("T = E & ';'\nE = P | E & '+' & P\nP = 'n' | '(' & E & ')'\nparse T", "")]
	public void A_turn_only_its_own_rule_could_take_again_is_never_given_back(string grammar, string said)
	{
		Assert.Equal(said, Said(grammar));
	}

	/// <summary>
	/// Where the two readings may differ by more than the grouping, the repetition keeps its ways, and the parser is
	/// written as it was: each row with what is said of it and, where there is one, an input that is read only through
	/// the turn given back — the same grammar with the inner reading in braces, which gives nothing back, refuses it.
	/// </summary>
	[Theory]
	// A lookahead between the inner loop and the outer one answers by where the inner loop stopped.
	[InlineData("T = E & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & E & ?='+'\nparse T", "E:Between", "ln+n;", "'l' & E", "'l' & { E }")]
	[InlineData("T = E & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & E & ?!'n'\nparse T", "E:Between", null, null, null)]
	[InlineData("T = S & ';'\nS = 'i' & S & ?='e' & ('e' & S)? | 'x'\nparse T", "S:Between", "iixex;", "'i' & S", "'i' & { S }")]
	// So does a guard there, which reads what the inner loop read.
	[InlineData("T = E & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & e: E & when @(Small(e))\nparse T", "E:Between", "ln+n+n;", "e: E", "e: { E }")]
	// And a group that keeps its first reading, where it is not the seam.
	[InlineData("T = E & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & E & { '!'? }\nparse T", "E:Between", null, null, null)]
	// A guard in the turn asks the rule's own names.
	[InlineData("T = E & ';'\nE = h: P & ('+' & r: P & when @(Small(r)))*\nP = 'n' | 'l' & E\nparse T", "E:Turn", null, null, null)]
	[InlineData("T = E & ';'\nE : @string = l: E & '+' & r: E & when @(Small(r)) << 1 => @(l + r) | 'l' & e: E >> 0 => @(\"L\" + e) | 'n' => @(\"n\")\nparse T", "E:Turn", null, null, null)]
	// A guard asks for a value the grouping is part of.
	[InlineData("T : @string = e: E & when @(Small(e)) & ';' => @(e)\nE : @string = p: P => @(p) | l: E & '+' & r: P => @(\"(\" + l + r + \")\")\nP : @string = 'n' => @(\"n\") | 'l' & e: E => @(\"L\" + e)\nparse T", "E:Value", null, null, null)]
	// The same of a prefix weaker than the operand it stands in: the turn its operand gives back, the loop around takes,
	// and the two values differ.
	[InlineData("T : @int = e: Expr & when @(e == 0) & ';' => @(e)\nExpr : @int = l: Expr & '+' & r: Expr << 2 => @(l + r) | l: Expr & '*' & r: Expr << 3 => @(l * r) | '-' & o: Expr >> 1 => @(-o) | d: ['0'..'9'] => @(int.Parse(d))\nparse T", "Expr:Value", "1*-1+1;", "e: Expr", "{ e: Expr }")]
	// Two operators of different strengths begin alike: the outer loop may take what the inner one may not.
	[InlineData("T = E & ';'\nE = E & '+' & E << 1 | E & \"+=\" & E >> 0 | 'l' & E >> 0 | 'n'\nparse T", "E:Strengths", null, null, null)]
	// What follows the repetition, other than itself, begins as a turn does.
	[InlineData("T = E & ('+' & 'n' & '!')? & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & E\nparse T", "E:Follows", "ln+n!;", "'l' & E", "'l' & { E }")]
	[InlineData("T = E & ';'\nE = M & ('+' & M)*\nM = U & (\"++\" & U)*\nU = 'n' | '-' & E\nparse T", "E:Follows M:Follows", null, null, null)]
	// A repetition in a rule of its own is another reading of that rule beside this one, not inside it.
	[InlineData("T = E & ';'\nE = P & Tail\nTail = ('+' & P)*\nP = 'n' | 'l' & E\nparse T", "Tail:Follows", null, null, null)]
	// The seam between, and something after the loop that tells where the spaces went: a text that ends where the loop
	// stopped, a space read as a space, a look at the text before the seam is read again.
	[InlineData("trivia = { ' '* }\nT = s: S & ';' & when @(NoTrail(s))\nS = \"if\" & 'c' & S & (\"else\" & S)? | 'x'\nparse T", "S:Value", "if c if c x else x ;", "'c' & S", "'c' & { S }")]
	[InlineData("trivia = { ' '* }\nT = S ~ ' ' ~ ';'\nS = \"if\" & 'c' & S & (\"else\" & S)? | 'x'\nparse T", "S:Between", "if c if c x else x ;", "'c' & S", "'c' & { S }")]
	[InlineData("trivia = { ' '* }\nT = S ~ ?=' ' & ';'\nS = \"if\" & 'c' & S & (\"else\" & S)? | 'x'\nparse T", "S:Between", "if c if c x else x ;", "'c' & S", "'c' & { S }")]
	// So does a look inside a rule, made before that rule's own reading of the seam: at the space in one reading, past it in the other.
	[InlineData("trivia = { ' '* }\nT = Item* & ';'\nItem = S | Num\nS = \"if\" & 'c' & S & (\"else\" & S)? | 'x'\nNum = ?=' ' & '#' & ['0'..'9']+\nparse T", "S:Between", "if c if c x else x #1;", "'c' & S", "'c' & { S }")]
	// A context, a recovery: what the grammar keeps between readings is not followed, and fewer readings are made.
	[InlineData("context : @Names\nT = E & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & E\nparse T", "E:Grammar", null, null, null)]
	[InlineData("T = Row* recover ';' & eof\nRow = E & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & E\nparse T", "E:Grammar", null, null, null)]
	// A seam that keeps its first reading and is no run reads again what it read.
	[InlineData("trivia = { ' '? }\nT = S & ';'\nS = \"if\" & 'c' & S & (\"else\" & S)? | 'x'\nparse T", "S:Between", null, null, null)]
	public void What_may_answer_by_more_than_the_grouping_keeps_the_ways_back(
		string grammar, string said, string? accepted, string? inner, string? braced)
	{
		Assert.Equal(said, Said(grammar));

		foreach (var direct in new[] { true, false })
		{
			var with    = Compiled(grammar, direct);
			var without = Compiled(grammar, direct, regroup: false);

			Assert.Equal(without.Sources.Select(static one => one.Text), with.Sources.Select(static one => one.Text));

			if (accepted is null)
				continue;

			Assert.True(EmittedCode.Match(Emitted(with), "Grammar", "TryParseT", accepted).IsSuccess, accepted);

			// With the inner reading kept as it was first read, the input is refused: it is read through what was given back.
			Assert.Contains(inner!, grammar, StringComparison.Ordinal);
			Assert.False(EmittedCode.Match(Emitted(Compiled(grammar.Replace(inner!, braced!, StringComparison.Ordinal), direct)), "Grammar", "TryParseT", accepted).IsSuccess, accepted);
		}
	}

	public static TheoryData<string, string, string> Differentials()
	{
		return new TheoryData<string, string, string>
		{
			{ "T = E & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & E\nparse T", "nl+;", "n ln +n +ln ;" },
			{ "T = E & ';'\nE = P | E & '+' & P\nP = @N | 'l' & E\nparse T", "nl+;", "n ln +n +ln ;" },
			{ "T = E & ';'\nE on fail \"Expected an expression.\" = P | E & '+' & P\nP on fail \"Expected an operand.\" = 'n' | 'l' & E\nparse T", "nl+;", "n ln +n +ln ;" },
			{ "T = E & ';'\nE = 'n' | 'l' & E | E & '+' & 'n'\nparse T", "nl+;", "n l +n ;" },
			{ "T = E & ';'\nE = 'n' & ('+' & E)*\nparse T", "n+;", "n +n + ;" },
			{ "T = E & 'n'? & ';'\nE = P & ('+' & P)*\nP = \"nn\" | 'n' | 'l' & E\nparse T", "nl+;", "n nn ln +n +nn +ln ;" },
			{ "T = E & ';'\nE = P & ('+' & P){0,2}\nP = 'n' | 'l' & E\nparse T", "nl+;", "n ln +n +ln ;" },
			{ "T = E & ';'\nE = P & '!'? & ('+' & P)*\nP = 'n' | 'l' & E\nparse T", "nl+!;", "n ln +n +ln ! ;" },
			{ "T = S & ';'\nS = 'i' & S & ('e' & S)? | 'x'\nparse T", "ixe;", "i x ex ix ;" },
			{ "T = S* & ';'\nS = 'i' & S & ('e' & S)? | 'x' | '{' & S* & '}'\nparse T", "ixe{};", "i x ex ix { } ;" },
			{ "T : @string = s: S & ';' => @(s)\nS : @string = 'i' & t: S & e: ('e' & S)? => @(\"[\" + t + \"/\" + e + \"]\") | 'x' => @(\"x\")\nparse T", "ixe;", "i x ex ix ;" },
			{ "T : @string = e: E & ';' => @(e)\nE : @string = p: P => @(p) | l: E & '+' & r: P => @(\"(\" + l + \"+\" + r + \")\")\nP : @string = 'n' => @(\"n\") | 'l' & e: E => @(\"L\" + e)\nparse T", "nl+;", "n ln +n +ln ;" },
			{ "T : @string = e: E & ';' => @(e)\nE : @string = l: E & '+' & r: E << 1 => @(\"(\" + l + \"+\" + r + \")\") | l: E & '*' & r: E << 2 => @(\"(\" + l + \"*\" + r + \")\") | l: E & '^' & r: E >> 3 => @(\"(\" + l + \"^\" + r + \")\") | 'l' & e: E >> 0 => @(\"L\" + e) | '-' & e: E >> 4 => @(\"-\" + e) | 'n' => @(\"n\")\nparse T", "nl+*^-;", "n ln +n +ln *n *ln ^n ^ln -n ;" },
			{ "T : @string = e: E & ';' => @(e)\nE : @string = l: E & '+' & r: E & x: 'x'? << 1 => @(\"(\" + l + \"+\" + r + x + \")\") | l: E & '*' & r: E << 2 => @(\"(\" + l + \"*\" + r + \")\") | 'n' => @(\"n\")\nparse T", "n+*x;", "n +n +nx *n x ;" },
			{ "T : @string = e: E & ';' => @(e)\nE : @string = c: E & '?' & t: E & e: (':' & E)? >> 1 => @(\"(\" + c + \"?\" + t + e + \")\") | 'n' => @(\"n\")\nparse T", "n?:;", "n ?n :n ?n:n ;" },
			{ "T = Pipe & ';'\nPipe = Comma & ('|' & Pipe)?\nComma = Comma & ',' & Element | Element\nElement = 'n' & '\\\\' & '|' & Pipe | 'n'\nparse T", "n,\\|;", "n ,n \\|n |n ;" },
			{ "T = Term & ';'\nTerm = Term & '.' & 'a' | Primary\nPrimary = 'n' | 't' & Term & ('c' & Term)?\nparse T", "ntc.a;", "n tn cn .a t ;" },
			{ "T = E & ';'\nE = M | E & '+' & M\nM = U | M & '*' & U\nU = 'n' | '-' & E\nparse T", "n+-*;", "n -n +n *n +-n *-n ;" },
			{ "T = e: E & when @(Small(e)) & ';'\nE = P | E & '+' & P\nP = 'n' | 'l' & E\nparse T", "nl+;", "n ln +n ;" },
			{ "trivia = { ' '* }\nT : @string = e: E & ';' => @(e)\nE : @string = p: P => @(p) | l: E & '+' & r: P => @(\"(\" + l + \"+\" + r + \")\")\nP : @string = n: Num => @(n) | \"let\" & e: E => @(\"L\" + e) | w: Word => @(w)\nNum = ['0'..'9']+\nWord = ['a'..'z']+\nparse T", "1let+; ", "1 let _ +1 +let _let le t ;" },
			{ "trivia = { ' '* }\nT : @string = s: S & ';' => @(s)\nS : @string = \"if\" & 'c' & t: S & e: (\"else\" & S)? => @(\"{\" + parserText + \"#\" + t + \"#\" + e + \"}\") | 'x' => @(\"x\")\nparse T", "ifcxels; ", "if _ c x else ; if_c _x else_x _;" },
			{ "trivia = { ' '* }\nT = S* & ';'\nS = \"if\" & 'c' & S & (\"else\" & S)? | 'x' | '{' & S* & '}'\nparse T", "ifcxels;{} ", "if _ c x else ; { } if_c _x else_x _;" },
			{ "trivia = { (' ' | \"/*\" & (?!\"*/\" & any)* & \"*/\")* }\nT = S & ';'\nS = \"if\" & 'c' & S & (\"else\" & S)? | 'x'\nparse T", "ifcxels; /*", "if _ c x else /**/ /*x*/ if_c else_x ;" },
			{ "trivia = ' '*\nT = S & ';'\nS = \"if\" & 'c' & S & (\"else\" & S)? | 'x'\nparse T", "ifcxels; ", "if _ c x else ; if_c _x else_x _;" },
			{ "trivia = { ' '* }\nT = Pipe & ';'\nPipe = left: Comma & right: PipeTail?\nPipeTail = '|' & Pipe\nComma = Comma & ',' & Element | Element\nElement = 'n' & \"as\" & '|' & Pipe | 'n'\nparse T", "n,as|; ", "n , as | _ n_as_|_n _,_n ;" },
			{ "trivia = { ' '* }\nT = Term & ';'\nTerm = Term & '.' & 'a' | Primary\nPrimary = 'n' | \"try\" & Term & Handler?\nHandler = \"catch\" & Term\nparse T", "ntrycah.; ", "n try catch .a _ try_n _catch_n ;" },
		};
	}

	/// <summary>
	/// Every input is answered with the proof as without it: whether it is read, where a refusal stopped, the value and
	/// the message — by methods, in the engine, and on the tape where the grammar builds values — and as the grammar
	/// means it where it asks nothing of a host (<see cref="ReferenceInterpreter"/>). The inputs are every text of a
	/// few characters of the grammar's own, and sentences of its words ended as its texts end — the last word of the
	/// row — half of them with one character dropped, doubled or changed.
	/// </summary>
	[Theory]
	[MemberData(nameof(Differentials))]
	public void Every_input_is_answered_as_it_was(string grammar, string alphabet, string words)
	{
		var graph = AnsweredAlike(grammar, alphabet, words, (direct, carrier, with) => Compiled(grammar, direct, with, carrier: carrier));

		// The rows are of repetitions the proof settles: a row that settles none would compare a parser with itself.
		Assert.Contains(Regrouping.Of(graph), static one => one.Verdict == Regrouping.Verdict.Settled);
	}

	/// <summary>
	/// Every input answered alike by a grammar compiled with something and without it (<paramref name="compiled"/>,
	/// asked of the way of reading, the carrier and whether with), as <see cref="Every_input_is_answered_as_it_was"/>
	/// says; the graph compiled with it.
	/// </summary>
	internal static RecognitionGraph AnsweredAlike(
		string grammar, string alphabet, string words, Func<bool, CarrierKind, bool, GramCompilation> compiled)
	{
		var ways = new List<(string Name, bool Direct, CarrierKind Carrier)>
		{
			("by methods", true, CarrierKind.Auto),
			("in the engine", false, CarrierKind.Auto),
		};

		// Where the grammar builds values, the reader that carries them on a tape is held too: it builds after the
		// parse what the other builds as it reads.
		if (grammar.Contains("=>", StringComparison.Ordinal))
			ways.Add(("by methods on the tape", true, CarrierKind.Deferred));

		var parsers = new Dictionary<(string Way, bool With), Assembly>();
		RecognitionGraph? graph = null;

		foreach (var way in ways)
			foreach (var with in new[] { true, false })
			{
				var result = compiled(way.Direct, way.Carrier, with);

				parsers[(way.Name, with)] = Emitted(result);

				graph ??= result.Graph;
			}

		var reference = !grammar.Contains('@', StringComparison.Ordinal) && !grammar.Contains("<<", StringComparison.Ordinal) && !grammar.Contains(">>", StringComparison.Ordinal);
		var root      = graph!.Publications[0].Rule;
		var inputs    = new List<string>();

		void Every(string prefix, int length)
		{
			inputs.Add(prefix);

			if (prefix.Length < length)
				foreach (var c in alphabet)
					Every(prefix + c, length);
		}

		Every("", alphabet.Length > 6 ? 3 : alphabet.Length > 4 ? 4 : 5);

		var dice   = new Random(20261209);
		var spoken = words.Split(' ').Select(static word => word.Replace('_', ' ')).ToArray();

		for (var i = 0; i < 1500; i++)
		{
			var text = new StringBuilder();
			var said = dice.Next(1, 8);

			for (var j = 0; j < said; j++)
				text.Append(spoken[dice.Next(spoken.Length - 1)]);

			text.Append(spoken[^1]);

			if (dice.Next(2) == 0)
			{
				var at = dice.Next(text.Length);

				switch (dice.Next(3))
				{
					case 0: text.Remove(at, 1); break;
					case 1: text.Insert(at, text[at]); break;
					default: text[at] = alphabet[dice.Next(alphabet.Length)]; break;
				}
			}

			inputs.Add(text.ToString());
		}

		var accepted = 0;

		foreach (var input in inputs)
		{
			foreach (var way in ways)
			{
				var with    = EmittedCode.Match(parsers[(way.Name, true)], "Grammar", "TryParseT", input);
				var without = EmittedCode.Match(parsers[(way.Name, false)], "Grammar", "TryParseT", input);

				Assert.True(
					with.IsSuccess == without.IsSuccess && with.Position == without.Position &&
					Shown(with.Value) == Shown(without.Value) && Told(with.Error) == Told(without.Error),
					$"'{input}' {way.Name}: with ({with.IsSuccess}, {with.Position}, {with.Value}, {with.Error}), without ({without.IsSuccess}, {without.Position}, {without.Value}, {without.Error})");

				if (reference && input.Length <= 14)
					Assert.True(ReferenceInterpreter.Parses(graph, root, input) == with.IsSuccess, $"'{input}' {way.Name}: read {with.IsSuccess}");

				if (ReferenceEquals(way.Name, ways[0].Name) && with.IsSuccess)
					accepted++;
			}
		}

		// The sentences are of the grammar: a row none of whose inputs is read would compare refusals only.
		Assert.True(accepted >= 20, $"{accepted} inputs read of {inputs.Count}");

		return graph;

		// A value of a type the grammar made is its members: the two parsers are two assemblies, each with a type of its own.
		static string Shown(object? value)
		{
			return value switch
			{
				null        => "",
				string text => text,
				_           => string.Join(",", value.GetType().GetProperties().Select(one => one.Name + "=" + Shown(one.GetValue(value)))),
			};
		}

		// A refusal met in every grouping fills the list of what was expected there to its cap, and the message says so
		// ("among others"): what the proof takes away is the same expectation met again, so the mark of the cut goes too.
		static string? Told(string? error)
		{
			return error?.Replace(", among others", "", StringComparison.Ordinal);
		}
	}
}
