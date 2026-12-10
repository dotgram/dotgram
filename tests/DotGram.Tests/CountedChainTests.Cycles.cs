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
/// What the counted cycles are made of: the shapes, the cycles made up at random, the ladders and how their work is
/// read. Shared with DotGram.Tests.Slow, which runs whole what the ordinary run holds a sample of.
/// </summary>
public sealed partial class CountedChainTests
{
	const string Digits = "D : @int = d: ['0'..'9']+ => @(int.Parse(d))";

	/// <summary>The host: recognizers that skip their own character, and one that never moves; every call counted.</summary>
	const string Host = """
		public static long Calls;
		static bool Skip(System.ReadOnlySpan<char> input, ref int p, char c) { Calls++; while (p < input.Length && input[p] == c) p++; return true; }
		static bool Ws(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, ' '); }
		static bool Wa(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, '\t'); }
		static bool Wb(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, '\r'); }
		static bool Wc(System.ReadOnlySpan<char> input, ref int p) { return Skip(input, ref p, '\n'); }
		static bool Still(System.ReadOnlySpan<char> input, ref int p) { Calls++; return true; }
		static bool SkipB(System.ReadOnlySpan<char> input, ref int p) { Calls++; if (p < input.Length && input[p] == 'b') p++; return true; }
		static bool Num(System.ReadOnlySpan<char> input, ref int p) { Calls++; var start = p; while (p < input.Length && input[p] >= '0' && input[p] <= '9') p++; return p > start; }
		static bool IsB(char c) { return c == 'b'; }
		static bool Tick() { Calls++; return true; }
		""";

	/// <summary>Trivia that reads white space and comments, braced: the idiom of docs/syntax.md §4.5.</summary>
	const string Comments = "trivia = { (Std.Spacing | Std.LineComment(\"//\") | Std.BlockComment(\"/*\", \"*/\"))* }";

	/// <summary>What a shape is: a chain (null), or the condition it fails.</summary>
	static readonly (string Name, string Grammar, Reentry.Unchained? Fails)[] Shapes =
	[
		.. Both("C01", "", "@Ws & g: G & '+' & d: D => @(g + d)", "d: D & when @(d >= 0) => @(d)", "parse G", null),
		.. Both("C02", "S : @int = x: G & when @(x >= 0) => @(x)", "@Ws & g: G & '+' & d: D => @(g + d)", "d: D => @(d)", "parse S", null),
		.. Both("C02b", "", "@Ws & g: G & '+' & d: D & when @(g < 1000) => @(g + d)", "d: D => @(d)", "parse G", null),
		.. Both("C06", "", "@Ws & g: G & $q: '+' & d: D => @(g + d)", "d: D => @(d)", "parse G", null),
		.. Both("C09", "H : @int = g: G & '!'? => @(g)", "@Ws & h: H & '+' & d: D => @(h + d)", "d: D => @(d)", "parse G", null),
		.. Both("C15", "X : @int = @Ws & g: G => @(g)", "x: X & '+' & d: D => @(x + d)", "d: D => @(d)", "parse G", null),
		.. Both("C16", "", "@Ws & g: G & $q: '+' & '-'{#q} & d: D => @(g + d)", "d: D => @(d)", "parse G", null),
		.. Both("C11", "", "@Ws & l: G & '+' & r: G << 1 => @(l + r)", "d: D => @(d)", "parse G", Reentry.Unchained.Calls),
		.. Both("C12", "", "@Ws & a: G & '+' & b: G => @(a + b)", "d: D => @(d)", "parse G", Reentry.Unchained.Calls),
		.. Both("C13", "", "@Ws & g: G & '+'? => @(g)", "d: D => @(d)", "parse G", Reentry.Unchained.Remainder),
		.. Both(
			"C14", "",
			"@Ws & g: G & '+' & d: D => @(g + d) | @Wa & g: G & '-' & d: D => @(g - d) | @Wb & g: G & '*' & d: D => @(g * d) | @Wc & g: G & '/' & d: D => @(g / d)",
			"d: D => @(d)", "parse G", Reentry.Unchained.Calls),
		("C03",  $"{Digits}\nS : @int = x: G('+') => @(x)\nG(t) : @int = @Ws & g: G(t) & t & d: D => @(g + d) | d: D => @(d)\nparse S", null),
		("C04",  $"{Digits}\nG : @int = switch @(0) {{ case 0: @Ws & g: G & '+' & d: D => @(g + d)  default: d: D => @(d) }}\nparse G", null),
		("C05",  $"{Digits}\ncontext : @Ctx\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D => @(d)\nparse G", null),
		("C08",  $"{Digits}\nG = @Ws & g: G & '+' & d: D | d: D\nparse G", null),
		("C10",  $"{Digits}\nG : @int = @Ws & g: G & '+' & d: D => @(g + d)\nparse G", null),
		("X05",  "S : @int = x: F & when @(x >= 5) => @(x)\nF : @int = eof => @(0) | @Still & g: F => @(g + 1)\nparse S", null),
		("X03",  $"{Digits}\nS : @int = x: G & when @(x >= 5) => @(x)\nG : @int = d: D => @(d) | @Ws & g: G & '+'? => @(g + 1)\nparse S", Reentry.Unchained.Remainder),
		("R1",   "T = A & 'c'\nA = (@Still & A)? & @Still & A | 'b' & A\nparse T", Reentry.Unchained.Calls),
		("Cut2", "T = A & eof\nA = 'a' & A | @Still & A | 'b' | B & 'z'\nB = @Still & A\nparse T", Reentry.Unchained.Calls),
		("Sides", "T = E & eof\nE = 'a' | @Still & E & '+' & E\nparse T", Reentry.Unchained.Calls),
		("Maybe", "S : @int = x: G & when @(x >= 5) => @(x)\nG : @int = 'a' => @(1) | @Still & g: G & 'b'? => @(g + 1)\nparse S", Reentry.Unchained.Remainder),
		("Plus", "T = A & 'c'\nA = 'a' | @Still & (A)+ & 'b'\nparse T", Reentry.Unchained.Inside),
		("Option", "T = A & 'c'\nA = 'a' | @Still & (A & 'x')? & 'b'\nparse T", Reentry.Unchained.Inside),
		("Braced", "T = A & 'c'\nA = 'a' | @Still & { A & 'x' } & 'b'\nparse T", Reentry.Unchained.Inside),
		("Choice", "T = A & 'c'\nA = 'a' & when @(true) | (@Still | @Ws) & A & 'b'\nparse T", Reentry.Unchained.Prefix),
		("Turns", "T = A & 'c'\nA = 'a' & when @(true) | @Still & A & X\nX = 'b' | 'b' & 'b'\nparse T", Reentry.Unchained.TwoWays),
		("Seed", "T = A & 'c'\nA = 'a' & when @(true) | 'a' & 'b' | @Still & A & 'b'\nparse T", Reentry.Unchained.TwoWays),
		("Mutual", "T = A & 'c'\nA = 'a' | @Still & B\nB = A & 'b'\nparse T", null),
		("Swap", "T = P('a', 'b')\nP(x, y) = @Still & P(y, x) & x | y\nparse T", null),
		("Grouped", "T = (@Still & T | 'a') & 'b'\nparse T", null),

		// Trivia woven before the call back: braced, it reads one way and the cycle is a chain; a run beside a recognizer
		// that may read the same space is not.
		("TriviaBraced", $"trivia = {{ [' ']* }}\n{Digits}\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", null),
		("TriviaStill", $"trivia = {{ [' ']* }}\n{Digits}\nG : @int = @Still & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", null),
		("TriviaHelper", $"trivia = Blank\nBlank = {{ [' ']* }}\n{Digits}\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", null),
		("TriviaRun", $"trivia = [' ']*\n{Digits}\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", Reentry.Unchained.Prefix),

		// What a chain calls besides its call back comes back to a rule that counts: an operand in parentheses that holds the
		// expression again, an alias of the rule after the operator or after something read, another counted cycle.
		("Nested", $"D : @int = d: ['0'..'9']+ => @(int.Parse(d)) | '(' & g: G & ')' => @(g)\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", Reentry.Unchained.Nested),
		("NestedFirst", $"D : @int = d: ['0'..'9']+ => @(int.Parse(d)) | '(' & g: G & ')' => @(g)\nG : @int = d: D & when @(d >= 0) => @(d) | @Ws & g: G & '+' & d: D => @(g + d)\nparse G", Reentry.Unchained.Nested),
		("AliasSides", "T = E & ';'\nE = 'n' & when @(true) | @Still & E & '+' & O\nO = E\nparse T", Reentry.Unchained.Nested),
		("AliasPrefix", "T = A & 'c'\nA = 'z' & when @(true) | @Still & A & 'x' | 'y' & H\nH = A\nparse T", Reentry.Unchained.Nested),
		("Inner", "T = A & 'c'\nA = 'a' & when @(true) | @Still & A & B\nB = 'b' & when @(true) | @Still & B & 'x'\nparse T", Reentry.Unchained.Nested),

		// The examples docs/syntax.md §7.2 gives of the conditions.
		("DocSides", "T = E & eof\nE = 'a' | @Ws & E & '+' & E\nparse T", Reentry.Unchained.Calls),
		("DocPrefixes", "N = ['0'..'9']+\nA = N & when @(true) | @Ws & A & '+' & N | @Wa & A & '-' & N\nparse A", Reentry.Unchained.Calls),
		("DocStep", "N = ['0'..'9']+\nG = N | @Ws & G & '+'?\nparse G", Reentry.Unchained.Remainder),
		("DocRound", "N = ['0'..'9']+\nG = N | @Ws & H & '+' & N\nH = G & '!'?\nparse G", null),

		// What the cycle reads is followed down to its characters, so that no text read in two ways is passed over. A
		// recognizer among it reads whatever it reads — the 'b' the other alternative reads, the digit a run gave back —
		// and braces keep one reading, which may be the other alternative's; both have to stand where every reading comes
		// to them. A rule that calls itself and a back-reference are not followed. A switch, a count by a length, a wide
		// count, a class that asks the host and the trivia woven at a seam are read as what they hold. Each ends in a
		// guard that counts, for the ladder that weighs what the refusal keeps out.
		("HookReads", "T = A & 'z'\nA = 'a' & when @(true) | @Still & A & ('b' | @SkipB & 'c') & when @(Tick())\nparse T", Reentry.Unchained.Recognizer),
		("HookAfterRun", $"{Digits}\nG : @int = @Still & g: G & @Ws & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", Reentry.Unchained.Recognizer),
		("BracesBeside", "T = A & 'z'\nA = 'a' & when @(true) | @Still & A & ({ 'b' & 'c' } | 'b' & 'c') & when @(Tick())\nparse T", Reentry.Unchained.Recognizer),
		("BracedRule", "X = { 'b' & 'c' }\nT = A & 'z'\nA = 'a' & when @(true) | @Still & A & (X | 'b' & 'c') & when @(Tick())\nparse T", Reentry.Unchained.Recognizer),
		("Recursive", "P = 'x' | 'x' & '+' & P\nT = A & 'z'\nA = P & when @(true) | @Still & A & '+' & P & when @(Tick())\nparse T", Reentry.Unchained.Unfollowed),
		("BackReference", "T = A & 'z'\nA = 'a' & when @(true) | @Still & A & ($q: 'b' & $q | 'b' & 'b') & when @(Tick())\nparse T", Reentry.Unchained.Unfollowed),
		("Switch", "X = switch @(0) { case 0: 'b' & 'c'  default: 'd' }\nT = A & 'z'\nA = 'a' & when @(true) | @Still & A & (X | 'b' & 'c') & when @(Tick())\nparse T", Reentry.Unchained.TwoWays),
		("CountByLength", "T = A & 'z'\nA = 'a' & when @(true) | @Still & A & ($q: 'b' & 'c'{#q} | 'b' & 'c') & when @(Tick())\nparse T", Reentry.Unchained.TwoWays),
		("WideCount", "T = A & 'z'\nA = 'a' & when @(true) | @Still & A & ('b'{9} | \"bbbbbbbbb\") & when @(Tick())\nparse T", Reentry.Unchained.TwoWays),
		("HostClass", "T = A & 'z'\nA = 'a' & when @(true) | @Still & A & ([@IsB] & 'c' | 'b' & 'c') & when @(Tick())\nparse T", Reentry.Unchained.TwoWays),
		("SeamRun", "trivia = [' ']*\nT = A & 'z'\nA = 'a' & when @(true) | @Still ~ A & '+' & [' ']* & when @(Tick())\nparse T", Reentry.Unchained.TwoWays),

		// And what is shown to read each text one way is a chain: recognizers that stand where nothing else can be read
		// in their place; braced trivia that reads comments, at one seam and at two that meet; braces around a rule that
		// calls itself, one answer for one place; braces told from the other alternative by their first character, and
		// braces whose reading is shown by what they hold; a wide count written out.
		("HookTokens", "G = @Num & when @(true) | @Ws & G & '+' & @Num\nparse G", null),
		("HookTokensSpaced", "G = @Num & when @(true) | @Still & G & @Ws & '+' & @Ws & @Num\nparse G", null),
		("CommentTrivia", $"{Comments}\n{Digits}\nG : @int = @Ws & g: G & '+' & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", null),
		("SeamsMeet", $"{Comments}\n{Digits}\nG : @int = @Ws & g: G & '+' & '-'? & d: D => @(g + d) | d: D & when @(d >= 0) => @(d)\nparse G", null),
		("BracedRecursive", "P = 'x' | 'x' & '+' & P\nG = { P } & when @(true) | @Still & G & '+' & { P }\nparse G", null),
		("BracesApart", "T = A & 'z'\nA = 'a' & when @(true) | @Still & A & ({ 'b' & 'c' } | 'x' & 'c')\nparse T", null),
		("BracesThenRun", "X = { 'b' & 'c' }\nT = A & 'z'\nA = 'a' & when @(true) | @Still & A & X & 'b'*\nparse T", null),
		("WideCountAlone", "T = A & 'z'\nA = 'a' & when @(true) | @Still & A & 'b' & 'c'{9}\nparse T", null),

		// A turn of a repetition that is one test of one character is one reading of it, whichever of its alternatives
		// would read the character: the parser writes one test and keeps no way back into the choice.
		("OneCharacterTurns", "W = 'b' | ['b'..'c']\nG = 'a' & when @(true) | @Still & G & '+' & (W | 'b')+\nparse G", null),

		// A recognizer the call back is read past read nothing where the rule was entered, and asked there again, where
		// another alternative begins with it, reads nothing again: that alternative is read without it. Any other
		// recognizer an alternative begins with reads whatever it reads, here the 'b' the first alternative reads.
		("HookLeadsBase", "N = ['0'..'9']+\nA = N & when @(true) | @Ws & A & '+' & N | @Ws & '(' & N & ')'\nparse A", null),
		("OtherHookLeadsBase", "T = A & 'z'\nA = 'b' & 'x' & when @(true) | @SkipB & 'x' | @Still & A & 'c'\nparse T", Reentry.Unchained.Recognizer),

		// A site marked to read something ('@Op:+') cannot stand, so the cycle is not read past it; but it reads whatever
		// the method reads, which may be the 'b' the other alternative reads. A marked and an unmarked site of one method
		// are one letter where they meet: one method answers alike at one place, and a marked site that stood would throw.
		("MarkedHookTokens", "G = @Num:+ & when @(true) | @Ws & G & '+' & @Num:+\nparse G", null),
		("MarkedHookReads", "T = A & 'z'\nA = 'a' & when @(true) | @Still & A & ('b' | @SkipB:+ & 'c') & when @(Tick())\nparse T", Reentry.Unchained.Recognizer),
		("MarkedMeetsUnmarked", "T = A & 'z'\nA = 'a' & when @(true) | @Still & A & (@Op:+ & 'c' | @Op & 'c') & when @(Tick())\nparse T", Reentry.Unchained.TwoWays),
	];

	/// <summary>A shape with the base last and with the base first: the same cycle, the same answer.</summary>
	static IEnumerable<(string, string, Reentry.Unchained?)> Both(string name, string head, string steps, string seed, string parse, Reentry.Unchained? fails)
	{
		var lines = head.Length == 0 ? Digits : $"{Digits}\n{head}";

		yield return (name, $"{lines}\nG : @int = {steps} | {seed}\n{parse}", fails);
		yield return (name + "s", $"{lines}\nG : @int = {seed} | {steps}\n{parse}", fails);
	}

	/// <summary>What the message says of each condition.</summary>
	static readonly Dictionary<Reentry.Unchained, string> Said = new()
	{
		[Reentry.Unchained.Calls]      = "calls into its cycle",
		[Reentry.Unchained.Nested]     = "besides its call back",
		[Reentry.Unchained.Inside]     = "stands inside",
		[Reentry.Unchained.Prefix]     = "may be read in more than one way",
		[Reentry.Unchained.Remainder]  = "may read nothing or something",
		[Reentry.Unchained.TwoWays]    = "in two ways",
		[Reentry.Unchained.Recognizer] = "may go on with",
		[Reentry.Unchained.Unfollowed] = "cannot follow",
		[Reentry.Unchained.Budget]     = "past its budget",
	};

	/// <summary>
	/// The host of the cycles made up below: recognizers that read a <c>b</c> where one stands, a run of them, exactly
	/// one, or <c>bc</c>, and a guard that notes where the reading handed to it ended and refuses it, so that every
	/// reading is handed over.
	/// </summary>
	const string Readings = """
		public static readonly System.Collections.Generic.Dictionary<int, long> Ends = new System.Collections.Generic.Dictionary<int, long>();
		static bool Tick(string read) { return Tick(read.Length); }
		static bool Tick(System.ReadOnlySpan<char> read) { return Tick(read.Length); }
		static bool Tick(int length) { Ends[length] = Ends.TryGetValue(length, out var count) ? count + 1 : 1; return false; }
		static bool Still(System.ReadOnlySpan<char> input, ref int p) { return true; }
		static bool Stay(System.ReadOnlySpan<char> input, ref int p) { return true; }
		static bool SkipB(System.ReadOnlySpan<char> input, ref int p) { if (p < input.Length && input[p] == 'b') p++; return true; }
		static bool TakeB(System.ReadOnlySpan<char> input, ref int p) { if (p < input.Length && input[p] == 'b') { p++; return true; } return false; }
		static bool RunB(System.ReadOnlySpan<char> input, ref int p) { while (p < input.Length && input[p] == 'b') p++; return true; }
		static bool TakeBC(System.ReadOnlySpan<char> input, ref int p) { if (p + 1 < input.Length && input[p] == 'b' && input[p + 1] == 'c') { p += 2; return true; } return false; }
		static bool IsB(char c) { return c == 'b'; }
		""";

	/// <summary>What a made-up cycle reads after its call back, part by part: every kind of part, and those that read a <c>b</c> several of them.</summary>
	static readonly string[] Parts =
	[
		"'b'", "'c'", "'b' & 'c'", "'b'?", "'b'*", "'b'+", "('b' | 'c')", "('b' | 'b' & 'c')", "'b'{2}", "'c'{9}",
		"@SkipB", "@Still", "@TakeB", "@RunB", "@TakeBC",
		"{ 'b' }", "{ 'b' & 'c' }", "{ 'b'* }", "{ 'b'+ }", "{ 'b' | 'b' & 'c' }", "{ 'b' & 'c' | 'b' }", "{ @SkipB }", "{ 'b'? }",
		"X", "Y", "P", "{ P }", "{ Y }", "S", "[@IsB]", "$q: 'b' & 'c'{#q}", "$q: 'b' & $q", "any", "?='b'", "?!'b' & any", "?!'c'",
	];

	/// <summary>The rules the parts name.</summary>
	static readonly (string Name, string Rule)[] Named =
	[
		("X", "X = { 'b' & 'c' }"),
		("Y", "Y = 'b' | 'b' & 'c'"),
		("P", "P = 'b' | 'b' & 'c' & P"),
		("S", "S = switch @(0) { case 0: 'b'  default: 'c' }"),
	];

	/// <summary>
	/// Counted cycles made up from <see cref="Parts"/> by a generator of a fixed seed: a base, a recognizer that stands,
	/// the call back and one to three parts in a sequence or a choice, with trivia or without, glued or woven. The top
	/// rule hands every reading of the cycle to a guard that notes its end and refuses it.
	/// </summary>
	static IEnumerable<string> MadeUp(int count)
	{
		string[] bases  = ["'a'", "'a'+", "('a' | 'b')", "@TakeB", "{ 'a'+ }", "'a' & 'b'?", "{ 'a' & 'b'* }", "Y"];
		string[] trivia = ["", "", "trivia = { ['_']* }\n", "trivia = { ('_' | 'c' & '_')* }\n", "trivia = ['_']*\n"];

		var random = new Random(20261209);
		var seen   = new HashSet<string>();

		string Part()
		{
			return Parts[random.Next(Parts.Length)];
		}

		while (seen.Count < count)
		{
			var after = random.Next(6) switch
			{
				0 => Part(),
				1 => $"{Part()} & {Part()}",
				2 => $"({Part()} | {Part()})",
				3 => $"{Part()} & ({Part()} | {Part()})",
				4 => $"({Part()} | {Part()}) & {Part()}",
				_ => $"{Part()} & {Part()} & {Part()}",
			};

			var spaced = trivia[random.Next(trivia.Length)];
			var cycle  = $"T = x: A & when @(Tick(x))\nA = {bases[random.Next(bases.Length)]} & when @(true) | @Still{(random.Next(4) == 0 ? " ~ " : " & ")}A & {after}\nparse T";
			var words  = cycle.Split(' ', '(', ')', '{', '}', '&', '|', '\n');
			var text   = spaced + string.Concat(Named.Where(rule => words.Contains(rule.Name)).Select(static rule => rule.Rule + "\n")) + cycle;

			if (seen.Add(text))
				yield return text;
		}
	}

	/// <summary>
	/// Counted cycles through two rules, made up likewise: each rule calls the other past a recognizer that stands and
	/// reads some of <see cref="Parts"/> after the call, or nothing; the second rule has a base of its own or none; and a
	/// base begins, in some, with a recognizer the calls are read past — which reads nothing there — or with one that may
	/// read.
	/// </summary>
	static IEnumerable<string> MadeUpRounds(int count)
	{
		string[] first  = ["'a'", "'a'+", "{ 'a'+ }", "@Still & 'a'", "@Stay & 'a'", "@SkipB & 'a'", "@TakeB", "'a' & 'b'?", "Y"];
		string[] second = ["", "", "'c' | ", "'a' & 'c' | ", "@Still & 'c' | ", "@Stay & 'b' | ", "@SkipB & 'c' | ", "{ 'b' & 'c' } | ", "X | ", "'b' | "];
		string[] trivia = ["", "", "", "trivia = { ['_']* }\n", "trivia = ['_']*\n"];

		var random = new Random(20261210);
		var seen   = new HashSet<string>();

		string Part()
		{
			return Parts[random.Next(Parts.Length)];
		}

		string After()
		{
			return random.Next(5) switch
			{
				0 => "",
				1 => $" & {Part()} & {Part()}",
				2 => $" & ({Part()} | {Part()})",
				_ => $" & {Part()}",
			};
		}

		while (seen.Count < count)
		{
			var spaced = trivia[random.Next(trivia.Length)];
			var cycle  = $"T = x: A & when @(Tick(x))\nA = {first[random.Next(first.Length)]} & when @(true) | @Still & B{After()}\nB = {second[random.Next(second.Length)]}@Stay & A{After()}\nparse T";
			var words  = cycle.Split(' ', '(', ')', '{', '}', '&', '|', '\n');
			var text   = spaced + string.Concat(Named.Where(rule => words.Contains(rule.Name)).Select(static rule => rule.Rule + "\n")) + cycle;

			if (seen.Add(text))
				yield return text;
		}
	}

	/// <summary>
	/// How often at most the cycle hands its caller a reading that ends at one place, on any input up to a length, as a
	/// multiple of how often it hands over its shortest reading — a base alone, read one way, and handed over once each
	/// time the input is read, which a refused one is more than once.
	/// </summary>
	static double MostReadingsOfOneEnd(GramCompilation compiled, string alphabet, int longest)
	{
		var parser = EmittedCode.Compile(compiled.Sources[0].Text, "Grammar", declarationMembers: Readings, sourceParts: compiled.Sources.Skip(1).Select(static one => one.Text));
		var type   = parser.GetType("Grammar")!;
		var ends   = (Dictionary<int, long>)type.GetField("Ends", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
		var parse  = type.GetMethod("TryParseT", [typeof(string)])!;
		var most   = 0.0;

		var inputs = new Queue<string>();

		inputs.Enqueue("");

		while (inputs.Count > 0)
		{
			var input = inputs.Dequeue();

			if (input.Length < longest)
				foreach (var item in alphabet)
					inputs.Enqueue(input + item);

			ends.Clear();
			parse.Invoke(null, [input]);

			if (ends.Count > 0)
				most = Math.Max(most, (double)ends.Values.Max() / ends[ends.Keys.Min()]);
		}

		return most;
	}

	/// <summary>The work of refusing each input of a ladder: the reader's counters and the recognizers' calls.</summary>
	/// <param name="chainTest">Whether a cycle that is no chain is refused: false compiles it as it would be without the chain test.</param>
	static List<long> Ladder(string grammar, bool direct, string parse, int[] sizes, Func<int, string> input, bool chainTest = true)
	{
		var result = Compiled(grammar, chainTest, direct, countRules: true);

		// A cycle compiled with the chain test taken away may be told what a repetition in it reads in two ways.
		EmittedCode.Quiet(result.Diagnostics, chainTest ? [] : ["GRAM4051", "GRAM4052"]);

		var parser   = EmittedCode.Compile(result.Sources[0].Text, "Grammar", declarationMembers: Host, sourceParts: result.Sources.Skip(1).Select(static one => one.Text), symbols: ["DOTGRAM_COUNTS"]);
		var type     = parser.GetType("Grammar")!;
		var calls    = type.GetField("Calls", BindingFlags.Public | BindingFlags.Static)!;
		var counters = type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
			.Prepend(type)
			.SelectMany(static nested => nested.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
			.Where(static field => field.FieldType == typeof(long) && (field.Name.StartsWith("Count", StringComparison.Ordinal) || field.Name.Contains("Scanned", StringComparison.Ordinal)))
			.ToList();

		// Rule entries are counted by methods; the engine counts the characters its runs step over.
		Assert.True(!direct || counters.Count > 0, "no counter was written");

		var work = new List<long>();

		foreach (var size in sizes)
		{
			foreach (var counter in counters)
				counter.SetValue(null, 0L);

			calls.SetValue(null, 0L);

			Assert.False(EmittedCode.Match(parser, "Grammar", parse, input(size)).IsSuccess);

			work.Add(counters.Sum(static counter => (long)counter.GetValue(null)!) + (long)calls.GetValue(null)!);
		}

		return work;
	}

	/// <summary>Each doubling's increment of the work, as a power, held to <paramref name="most"/>.</summary>
	static void Exponents(string name, bool direct, List<long> work, double most)
	{
		var said = string.Join(", ", work);

		for (var i = 2; i < work.Count; i++)
		{
			// Work that does not grow at all has no increment to compare: no power of the input.
			var exponent = work[i] - work[i - 1] <= 0 ? 0 : Math.Log2((double)(work[i] - work[i - 1]) / Math.Max(1, work[i - 1] - work[i - 2]));

			TestContext.Current.SendDiagnosticMessage($"{name} {(direct ? "methods" : "engine")}: step {i}, increment exponent {exponent:F2} ({said})");

			Assert.True(exponent <= most, $"{name} {(direct ? "methods" : "engine")}: the work grows faster than a power {most - 0.3:F0}, increment exponent {exponent:F2} ({said})");
		}
	}

	static GramCompilation Compiled(string grammar, bool chainTest, bool direct = true, bool countRules = false)
	{
		var was = Reentry.ChainTestDisabledForTesting;

		try
		{
			Reentry.ChainTestDisabledForTesting = !chainTest;

			return GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName      = "Grammar",
				Direct         = direct,
				CountRules     = countRules,
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});
		}
		finally
		{
			Reentry.ChainTestDisabledForTesting = was;
		}
	}

	/// <summary>
	/// A chain refuses <c>1+</c> repeated in work quadratic in the input: the counters the reader writes under
	/// <c>DOTGRAM_COUNTS</c> (rule entries by methods, characters a run stepped over in either) and recognizer calls over a
	/// doubling ladder, each doubling's increment at most a quadratic's and a margin, by methods and in the engine.
	/// </summary>
	/// <param name="rungs">How many rungs of the ladder are climbed, from its foot.</param>
	static void RefusesInQuadraticWork(string name, bool direct, int rungs)
	{
		var (_, grammar, _) = Shapes.Single(shape => shape.Name == name);

		int[] sizes = [250, 500, 1000, 2000, 4000];

		var work = Ladder(grammar, direct, "TryParseG", sizes[..rungs], terms => new StringBuilder().Insert(0, "1+", terms).ToString());

		Exponents(name, direct, work, 2.3);
	}

	/// <summary>
	/// A chain whose cycle reads recognizers, braced trivia with comments, or braces around a rule that calls itself
	/// refuses in work quadratic in the input, by methods and in the engine: what the build shows to read each text one
	/// way reads it so.
	/// </summary>
	/// <param name="rungs">How many rungs of the shape's ladder are climbed, from its foot.</param>
	static void PastRecognizersRefusesInQuadraticWork(string name, bool direct, int rungs)
	{
		var (_, grammar, _) = Shapes.Single(shape => shape.Name == name);

		Func<int, string> input = name switch
		{
			"HookTokensSpaced" => terms => new StringBuilder().Insert(0, "1 + ", terms).ToString(),
			"CommentTrivia"    => terms => new StringBuilder().Insert(0, "1 /*c*/ + // d\n ", terms).ToString(),
			"SeamsMeet"        => terms => new StringBuilder().Insert(0, "1 /*c*/ + /*d*/ /*e*/ ", terms).ToString(),
			"BracedRecursive"  => terms => new StringBuilder().Insert(0, "x+", terms).ToString() + "!",
			"OneCharacterTurns" => terms => "a" + new StringBuilder().Insert(0, "+bb", terms).ToString() + "!",
			_                  => terms => new StringBuilder().Insert(0, "1+", terms).ToString(),
		};

		// A refusal goes as deep as the input is long, each level reads its comments again, and the comments make each
		// term some twenty characters: the same square, of a longer input, from fewer terms.
		int[] sizes = name is "CommentTrivia" or "SeamsMeet" ? [10, 20, 40, 80, 160] : [125, 250, 500, 1000, 2000];

		Exponents(name, direct, Ladder(grammar, direct, "TryParseG", sizes[..rungs], input), 2.3);
	}

	/// <summary>
	/// What the chain test refuses for what a cycle reads, it refuses for cause: compiled with the test taken away, each
	/// of these takes work that grows by a constant factor with every repeat of the text it reads in two ways, by methods
	/// and in the engine — longer than any power of the input.
	/// </summary>
	static void MultipliesWithoutTheTest(string name, string twice)
	{
		var (_, grammar, _) = Shapes.Single(shape => shape.Name == name);

		foreach (var direct in new[] { true, false })
		{
			var work = Ladder(
				grammar, direct, "TryParseT", [3, 4, 5, 6, 7, 8],
				repeats => (name == "Recursive" ? "x" : "a") + new StringBuilder().Insert(0, twice, repeats).ToString() + "!",
				chainTest: false);

			TestContext.Current.SendDiagnosticMessage($"{name} {(direct ? "methods" : "engine")}: {string.Join(", ", work)}");

			for (var i = 1; i < work.Count; i++)
				Assert.True(work[i] >= 1.7 * work[i - 1], $"{name} {(direct ? "methods" : "engine")}: the work does not multiply ({string.Join(", ", work)})");
		}
	}

	/// <summary>
	/// Over a family of made-up counted cycles, by methods and in the engine: a cycle the build takes for a chain, with
	/// something read after its call back, hands its caller one reading for each end, on every input of up to six
	/// characters of its alphabet — that is what "reads no text in two ways" has to mean for the count to cost no more
	/// than it says. And the family holds what the test is for: cycles the build refuses for what they read that hand
	/// out several readings of one end once the chain test is taken away. Through one rule, and through two.
	/// </summary>
	/// <param name="count">How many cycles of the family are read, from its first.</param>
	/// <param name="fewestChains">How many of them have to be chains.</param>
	/// <param name="fewestMultiplied">How many have to be refused for what they read and multiply without the test.</param>
	static void HandsOneReadingForEachEnd(bool rounds, int count, int fewestChains, int fewestMultiplied)
	{
		var (chains, refused, multiplied) = (0, 0, 0);

		foreach (var grammar in rounds ? MadeUpRounds(count) : MadeUp(count))
		{
			var alphabet = grammar.Contains("trivia", StringComparison.Ordinal) ? "abc_" : "abc";
			var result   = Compiled(grammar, chainTest: true);
			var errors   = result.Diagnostics.Where(static one => one.Severity == GramSeverity.Error).ToList();
			var told     = result.Diagnostics.Where(static one => one.Id == Reentry.Reenters).ToList();

			if (errors.Count == 0)
			{
				// Where nothing is read after the call back a level hands on the reading of the level below as its own,
				// as often as the count lets it stand: no more than the levels, and not held to one here.
				if (!told.Any(static one => one.Message.Contains("Every way back reads something after the call back", StringComparison.Ordinal)))
					continue;

				chains++;

				foreach (var direct in new[] { true, false })
				{
					var most = MostReadingsOfOneEnd(direct ? result : Compiled(grammar, chainTest: true, direct), alphabet, 6);

					Assert.True(most <= 1, $"{(direct ? "By methods" : "In the engine")} a chain hands its caller {most} readings of one end:\n{grammar}");
				}

				continue;
			}

			// Refused for what it reads: with the chain test taken away, does it hand out several readings of one end?
			if (errors.Count == 1 && errors[0].Id == Reentry.Reenters &&
				new[] { Said[Reentry.Unchained.TwoWays], Said[Reentry.Unchained.Recognizer], Said[Reentry.Unchained.Unfollowed] }.Any(said => errors[0].Message.Contains(said, StringComparison.Ordinal)))
			{
				refused++;

				if (MostReadingsOfOneEnd(Compiled(grammar, chainTest: false), alphabet, 5) > 1)
					multiplied++;
			}
		}

		TestContext.Current.SendDiagnosticMessage($"{(rounds ? "two rules" : "one rule")}: {chains} chains with one reading for each end; {refused} refused for what they read, {multiplied} of them with several readings of one end within five characters");

		Assert.True(chains >= fewestChains, $"Only {chains} of the made-up cycles are chains: the family no longer holds what it is for.");
		Assert.True(multiplied >= fewestMultiplied, $"Only {multiplied} of the made-up cycles the build refuses read a text in two ways: the family no longer holds what it is for.");
	}
}
