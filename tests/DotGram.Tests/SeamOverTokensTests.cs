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
/// A grammar read over tokens accepts what it accepts over characters, where the reading over
/// characters crosses no seam between two tokens (docs/syntax.md §4.5): between the turns of a
/// run of one valueless thing, across a <c>~</c>, in a namespace without trivia. The scanner
/// skips the trivia before any token is made, so over tokens a gap is something the syntactic
/// machine has to ask about where no seam stood.
/// </summary>
/// <remarks>
/// <para>
/// Each grammar is compiled both ways and every input is read by both: the answer, and for a
/// match where it began and its value, must be the same. Where a refusal is said is not
/// compared: over tokens it is said in tokens. Nor are the spaces at the end of a value: over
/// characters a rule whose last seam stands before something that read nothing (<c>Word &amp;
/// Word*</c> against <c>ab </c>) has read the spaces as its own, and over tokens it ended with
/// its last token, which is a question about extents and not about which inputs are read.
/// </para>
/// <para>
/// The terminals are braced, so that over characters a lexeme is read whole as the lexer reads
/// it (§4.5): <c>Word{2}</c> over characters could otherwise read <c>ab</c> as two words, which
/// longest match never does, and that is a difference of tokenizing rather than of seams.
/// </para>
/// </remarks>
public sealed class SeamOverTokensTests
{
	const string Terminals =
		"""
		trivia = { ' '* }
		namespace Lexical
		{
			trivia = none
			Word = { ['a'..'z']+ }
			Num  = { ['0'..'9']+ }
		}

		""";

	/// <summary>Each grammar, as its <c>Start</c> and the rules beside it.</summary>
	static readonly Dictionary<string, string> Grammars = new()
	{
		["a run"]                         = "Start = Lexical.Word*\n",
		["a run of one or more"]          = "Start = Lexical.Word+\n",
		["a count"]                       = "Start = Lexical.Word{2}\n",
		["a bounded run"]                 = "Start = Lexical.Word{1,3}\n",
		["a run of a choice"]             = "Start = (Lexical.Word | Lexical.Num)*\n",
		["a run of a choice with a mark"] = "Start = (Lexical.Word | '-')*\n",
		["a run of marks"]                = "Start = ('-' | '+')* & Lexical.Word\n",
		["a run after a seam"]            = "Start = '(' & Lexical.Word* & ')'\n",
		["a run after a word"]            = "Start = Lexical.Word & Lexical.Word*\n",
		["a run before a seam"]           = "Start = Lexical.Word* & ';'\n",
		["a run in a rule after a seam"]  = "Rest = Lexical.Word*\nStart = '(' & Rest\n",
		["a run of a rule"]               = "W = Lexical.Word\nStart = W*\n",
		["a run of a rule of a choice"]   = "W = Lexical.Word | Lexical.Num\nStart = '(' & W* & ')'\n",
		["a run of a sequence"]           = "Start = (Lexical.Word & Lexical.Num)*\n",
		["a run of a glued sequence"]     = "Start = (Lexical.Word ~ Lexical.Num)*\n",
		["a spaced run"]                  = "Start = Lexical.Word & (trivia & Lexical.Word)*\n",
		["a glue"]                        = "Start = Lexical.Word ~ Lexical.Num\n",
		["a glue between marks"]          = "Start = '-' ~ '-' & Lexical.Word\n",
		["a captured run"]                = "Start : @string = w: Lexical.Word* => @(string.Join(\"|\", w))\n",
		["a namespace without trivia"]    = "namespace N\n{\n\ttrivia = none\n\tPair = Lexical.Word & ':' & Lexical.Num\n}\nStart = N.Pair & ';'\n",
		["a run of a choice of sequences"] = "Start = (Lexical.Word & ',' | Lexical.Word & ';')*\n",
		["choice turns after a word"]     = "Start = Lexical.Word & (',' & Lexical.Word | ';' & Lexical.Word)*\n",
	};

	/// <summary>
	/// Grammars a review read both ways: looks, optionals beside a glue, a rule entered past a seam
	/// and tight, runs nested in runs, recursion through a glue, counts, recoveries.
	/// </summary>
	static readonly Dictionary<string, string> Reviewed = new()
	{
		["look-run"]                = "Start = ?=(Lexical.Word | Lexical.Num){2} & Lexical.Word & Lexical.Num\n",
		["look-run2"]               = "Start = ?!(Lexical.Word & Lexical.Num?){2} & Lexical.Word & Lexical.Num\n",
		["both-ctx-plain"]          = "R = Lexical.Word\nStart = '(' & R & ')' | Lexical.Num ~ R & ';'\n",
		["both-ctx-run-only-seam"]  = "R = Lexical.Word*\nStart = '(' & R & ')'\n",
		["both-ctx-run-only-tight"] = "R = Lexical.Word*\nStart = Lexical.Num ~ R & ';'\n",
		["opt-opt"]                 = "Start = '(' & Lexical.Word? ~ Lexical.Num? & ')'\n",
		["sign-opt"]                = "Start = '=' & '-'? ~ Lexical.Num? & ';'\n",
		["nest-2"]                  = "Start = '(' & ((Lexical.Word | Lexical.Num)+ | '-')+ & ')'\n",
		["nest-4"]                  = "Start = '(' & ((((Lexical.Word | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ & ')'\n",
		["nest-6"]                  = "Start = '(' & ((((((Lexical.Word | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ & ')'\n",
		["nest-8"]                  = "Start = '(' & ((((((((Lexical.Word | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ & ')'\n",
		["nest-10"]                 = "Start = '(' & ((((((((((Lexical.Word | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ & ')'\n",
		["nest-12"]                 = "Start = '(' & ((((((((((((Lexical.Word | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ | Lexical.Num)+ | '-')+ & ')'\n",
		["look-run3"]               = "Start = ?=((Lexical.Word | Lexical.Num)+ & ';') & Lexical.Word & Lexical.Num & ';'\n",
		["look-run4"]               = "Start = ?!((Lexical.Word | Lexical.Num)+ & ';') & Lexical.Word & Lexical.Num & ';' | Lexical.Word & Lexical.Num & ';' & ';'\n",
		["glue-poslook"]            = "Start = Lexical.Word ~ ?=Lexical.Num & Lexical.Num\n",
		["glue-neglook"]            = "Start = Lexical.Word ~ ?!Lexical.Num & (Lexical.Num | ';')\n",
		["glue-paren-look"]         = "Start = Lexical.Word ~ ?='(' & '(' & Lexical.Num & ')' | Lexical.Word & '(' & ';' & ')'\n",
		["opt-glue"]                = "Start = '=' & '-'? ~ Lexical.Num\n",
		["opt-glue-start"]          = "Start = '-'? ~ Lexical.Num\n",
		["both-ctx-run"]            = "R = Lexical.Word*\nStart = '(' & R & ')' | Lexical.Num ~ R & ';'\n",
		["both-ctx-opt"]            = "R = Lexical.Word?\nStart = '(' & R & ')' | Lexical.Num ~ R & ';'\n",
		["right-rec"]               = "E = Lexical.Word ~ E | Lexical.Num\nStart = '(' & E & ')'\n",
		["left-rec-glue"]           = "E = E ~ Lexical.Num | Lexical.Word\nStart = E\n",
		["left-rec-seam"]           = "E = E & Lexical.Num | Lexical.Word\nStart = E\n",
		["left-rec-run"]            = "E = E & '-' & Lexical.Word* | Lexical.Num\nStart = E\n",
		["count-open"]              = "Start = Lexical.Word{2,}\n",
		["count-0-2"]               = "Start = '(' & Lexical.Word{0,2} & ')'\n",
		["opt-seam"]                = "Start = Lexical.Word ~ trivia? ~ Lexical.Num\n",
		["explicit-trivia"]         = "Start = Lexical.Word ~ trivia ~ Lexical.Num\n",
		["nested-run-seq"]          = "Start = (Lexical.Word+ & ';')*\n",
		["captured-turn"]           = "Start : @string = '(' & (w: Lexical.Word)* & ')' => @(string.Join(\"|\", w))\n",
		["switch-run"]              = "Start = n: Lexical.Num & switch @(n.Length) { case 1: Lexical.Word* default: Lexical.Word }\n",
		["atomic-run"]              = "Start = '(' & { Lexical.Word* } & ')'\n",
		["run-of-rule-opt"]         = "W = Lexical.Word & Lexical.Num?\nStart = W*\n",
		["run-tail-opt"]            = "Start = (Lexical.Num & Lexical.Word?)*\n",
		["choice-mixed"]            = "Start = (Lexical.Word | '(' & Lexical.Num & ')')*\n",
		["recover-run"]             = "Start = '(' & Lexical.Word* recover ';' & ')'\n",
		["look-in-run"]             = "Start = (?!Lexical.Num & Lexical.Word)*\n",
		["look-tail"]               = "Start = Lexical.Word ~ ?!Lexical.Word\n",
		["glue-into-call"]          = "R = Lexical.Num | '(' & Lexical.Word & ')'\nStart = Lexical.Word ~ R\n",
		["star-then-glue"]          = "Start = Lexical.Word* ~ Lexical.Num\n",
		["k1-fold-after"]           = "Start = '(' & A* & ')'\nA = A & '-' & Lexical.Num | Lexical.Num\n",
		["k2-fold-before"]          = "A = A & '-' & Lexical.Num | Lexical.Num\nStart = '(' & A* & ')'\n",
		["k3-recover"]              = "Start = '(' & A* & ')'\nA = '[' & (Lexical.Word & ';')* recover ']' & ']' | Lexical.Num\n",
		["k4-change-after"]         = "Start = Lexical.Num & C* & ';'\nC = trivia & ?=(Lexical.Word & '-') & Lexical.Word & '-'\n",
		["k5-change-before"]        = "C = trivia & ?=(Lexical.Word & '-') & Lexical.Word & '-'\nStart = Lexical.Num & C* & ';'\n",
		["k6-change-noseam"]        = "C = ?=(Lexical.Word & '-') & Lexical.Word & '-'\nStart = Lexical.Num & C* & ';'\n",
		["k7-backtrack"]            = "Start = '(' & (Lexical.Num & ';' | Lexical.Word? ~ Lexical.Num)\n",
		["k8-depth2-seq"]           = "Start = '(' & (Lexical.Word+ | ',')* & ')'\n",
	};

	/// <summary>The reviewed grammars that are read over characters, with GRAM5004, and why.</summary>
	static readonly Dictionary<string, string> OverCharacters = new()
	{
		["opt-opt"]        = "an optional entered past a seam and tight, before another",
		["sign-opt"]       = "the same with a mark",
		["opt-glue"]       = "an optional mark before a glue, after a seam",
		["opt-seam"]       = "an optional seam between two glues",
		["both-ctx-run"]   = "a rule that may read nothing, called past a seam and tight",
		["both-ctx-opt"]   = "the same with an optional",
		["k7-backtrack"]   = "an optional beside a glue, after a seam, in a choice",
		["recover-run"]    = "a run that recovers is not written out",
	};

	/// <summary>
	/// The deepest of the nested runs are compiled and not read: what their parsers come to grows
	/// with the depth, on base as well (twelve levels write some forty megabytes of C# here and
	/// three on base), and reading them would test the C# compiler. A review also timed sixteen
	/// levels, which is left out.
	/// </summary>
	static readonly HashSet<string> CompiledOnly = ["nest-10", "nest-12"];

	/// <summary>The reviewed grammars no reading accepts: a repetition whose turn may read nothing.</summary>
	static readonly HashSet<string> Refused = ["look-run", "look-run2"];

	static readonly string[] Inputs =
	[
		"", "ab", "a b", "a  b c", "ab cd", "abc", " ab", "ab ", "a1", "a 1", "1a", "1 a", "a1b2", "a1 b2", "a 1b",
		"(ab)", "(a b)", "( a b )", "(a 1)", "(a1)", "ab;", "ab ;", "a b;", "-a", "- a", "--a", "- -a", "-+a",
		"- +a", "a-b", "a - b", "a--b", "ab:1;", "ab :1;", "ab: 1;", "ab:1 ;", "=1", "= 1", "=-1", "= -1", "= - 1",
		"-1", "- 1", "1", "()", "( )", "1ab;", "1 ab;", "1a b;", "1;", "a1 2", "a 1 2", "a12", "a(1)", "a (1)",
		"a(;)", "a (;)", "ab;cd;", "ab cd;", "ab;cd ;", "(a;b)", "(a b;)", "a1b", "a1 b", "1a1b", "1 a 1 b", "a;",
		"a ;", "a1;", "a 1;", "(1-2)", "( 1 - 2 1)", "(1 -2 3)", "([a;]1)", "([a;b;] [x] 2)", "1 a-;", "1 a- b-;",
		"1a-b-;", "1 a -;", "(,)", "(ab, cd)", "(ab cd,ef)", "( 1", "(1;", "(a1", "(a 1", "(1",
		"a,b;", "a ,b ;", "a , b ;", "<a,b;>", "< a ,b ; >", "< a , b ; >", "a , b; c", "a , b ; c", "a,b;c"
	];

	public static TheoryData<string> Names => [.. Grammars.Keys];

	/// <summary>Over tokens as over characters: the same answers, and the same matches.</summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void Tokens_read_the_language_characters_read(string name)
	{
		var source     = Terminals + Grammars[name] + "parse Start\n";
		var characters = Compile(source, lexical: false);
		var tokens     = Compile(source, lexical: true);

		foreach (var input in Inputs)
			Assert.Equal((input, Read(characters, input)), (input, Read(tokens, input)));
	}

	public static TheoryData<string> ReviewedNames => [.. Reviewed.Keys];

	/// <summary>
	/// The reviewed grammars: read the same both ways, or read over characters where the token
	/// reading has no single answer, and said so; in time either way.
	/// </summary>
	[Theory]
	[MemberData(nameof(ReviewedNames))]
	public void Reviewed_grammars_read_the_same_both_ways(string name)
	{
		var source = Terminals + Reviewed[name] + "parse Start\n";
		var result = GramCompiler.Compile(source, Options(lexical: true));

		if (Refused.Contains(name))
		{
			Assert.Contains(result.Diagnostics, static one => one.Id == "GRAM4001");
			Assert.Contains(GramCompiler.Compile(source, Options(lexical: false)).Diagnostics, static one => one.Id == "GRAM4001");

			return;
		}

		Assert.Equal(
			OverCharacters.ContainsKey(name),
			result.Diagnostics.Any(static one => one.Id == "GRAM5004"));

		// A recovery runs on the shared engine over tokens (GRAM5005), which is not what is asked here.
		EmittedCode.Quiet(result.Diagnostics, "GRAM4018", "GRAM5004", "GRAM5005");

		if (CompiledOnly.Contains(name))
			return;

		var characters = Compile(source, lexical: false);
		var tokens     = EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));

		foreach (var input in Inputs)
			Assert.Equal((input, Read(characters, input)), (input, Read(tokens, input)));
	}

	/// <summary>
	/// A token reached tight on one way and past a seam on another cannot be told apart over
	/// tokens: <c>'(' &amp; Word? ~ Num</c> over characters reads <c>( 1</c>, the seam after the
	/// bracket being the last thing crossed where the word is not there, and <c>(a 1</c> not.
	/// Such a grammar is read over characters, and says so.
	/// </summary>
	[Fact]
	public void A_glue_beside_what_may_be_empty_is_read_over_characters()
	{
		var source = Terminals + "Start = '(' & Lexical.Word? ~ Lexical.Num\nparse Start\n";
		var result = GramCompiler.Compile(source, Options(lexical: true));

		Assert.Contains(result.Diagnostics, static one => one.Id == "GRAM5004" && one.Message.Contains("before Num"));

		var tokens = EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));

		Assert.True(Read(tokens, "( 1").IsSuccess);
		Assert.True(Read(tokens, "(a1").IsSuccess);
		Assert.False(Read(tokens, "(a 1").IsSuccess);
	}

	/// <summary>Over tokens the turns of an unspaced run of words meet without a gap (§4.5's <c>Several</c>).</summary>
	[Fact]
	public void A_run_of_words_stops_at_a_space_over_tokens()
	{
		var tokens = Compile(Terminals + "Start = Lexical.Word*\nparse Start\n", lexical: true);

		Assert.True(Read(tokens, "abcd").IsSuccess);
		Assert.False(Read(tokens, "ab cd").IsSuccess);
	}

	/// <summary>
	/// A reading that begins where it is told begins past whatever stood before it, over tokens as over characters: the
	/// first token it reads is let through by the glue in front of it, though the token before it in the text is apart
	/// from it — read from a position over the tokens of the whole text, and in a window cut from there.
	/// </summary>
	[Theory]
	[InlineData(CarrierKind.Deferred)]
	[InlineData(CarrierKind.Immediate)]
	public void A_reading_from_a_position_begins_past_what_stood_before_it(CarrierKind carrier)
	{
		foreach (var body in new[]
		{
			"Start = Lexical.Word* & Lexical.Num\n",
			"Start = (Lexical.Word | Lexical.Num)+\n",
			"Start = Lexical.Word ~ Lexical.Num\n",
		})
		{
			var source     = Terminals + body + "positional parse Start\n";
			var characters = Compile(source, lexical: false, carrier);
			var tokens     = Compile(source, lexical: true, carrier);

			foreach (var (input, at, length) in new (string, int, int?)[]
			{
				("x ab1", 2, null), ("x ab1", 2, 3), ("x ab 1", 2, null), ("x ab 1", 2, 4), ("x a1b2 y", 2, null),
				("x a1b2 y", 2, 4), ("x  ab1 ", 3, null), ("x 1", 2, null), ("x ab", 2, 2),
			})
			{
				var over = EmittedCode.Positioned(characters, "Grammar", "TryParseStart", input, at, length);
				var read = EmittedCode.Positioned(tokens, "Grammar", "TryParseStart", input, at, length);

				Assert.Equal((body, input, at, length, over.IsSuccess), (body, input, at, length, read.IsSuccess));

				if (over.IsSuccess)
					Assert.Equal((body, input, at, over.Position, over.Length), (body, input, at, read.Position, read.Length));
			}
		}
	}

	/// <summary>
	/// Rules with binding powers, and a rule that comes back to itself on the left, with a run in
	/// them: a run of a rule that builds a value is a list and spaced (§4.5) in such a rule as in any
	/// other, over characters as over tokens. Before, a rule that climbs or folds kept its runs as
	/// written, so over characters <c>1 a b</c> was refused where the reading over tokens took it.
	/// </summary>
	static readonly Dictionary<string, string> Climbing = new()
	{
		["bp-run-in-atom"]      = Item + "E : @string = left: E & '+' & right: E << 1 => @(left + \"+\" + right)\n\t| n: Lexical.Num & items: Item* => @(n + \":\" + string.Join(\"|\", items))\n" + Climbs,
		["bp-run-one-or-more"]  = Item + "E : @string = left: E & '+' & right: E << 1 => @(left + \"+\" + right)\n\t| n: Lexical.Num & items: Item+ => @(n + \":\" + string.Join(\"|\", items))\n" + Climbs,
		["bp-run-in-postfix"]   = Item + "E : @string = left: E & '*' & '[' & items: Item* & ']' << 2 => @(left + \"*\" + string.Join(\"|\", items))\n\t| left: E & '+' & right: E << 1 => @(left + \"+\" + right)\n\t| n: Lexical.Num => @(n)\n" + Climbs,
		["bp-run-in-prefix"]    = Item + "E : @string = '-' & items: Item* & operand: E >> 3 => @(\"-\" + string.Join(\"|\", items) + operand)\n\t| left: E & '+' & right: E << 1 => @(left + \"+\" + right)\n\t| n: Lexical.Num => @(n)\n" + Climbs,
		["bp-run-bare"]         = Item + "E : @string = left: E & '+' & right: E << 1 => @(left + \"+\" + right)\n\t| n: Lexical.Num & Item* => @(n)\n" + Climbs,
		["bp-run-valueless"]    = "E : @string = left: E & '+' & right: E << 1 => @(left + \"+\" + right)\n\t| n: Lexical.Num & w: Lexical.Word* => @(n + \":\" + string.Join(\"|\", w))\n" + Climbs,
		["bp-run-of-changes"]   = "Change : @string = \"with\" & '{' & w: Lexical.Word & '}' => @(w)\nE : @string = left: E & '+' & right: E << 1 => @(left + \"+\" + right)\n\t| n: Lexical.Num & changes: Change* => @(n + \":\" + string.Join(\"|\", changes))\n" + Climbs,
		["fold-run-in-base"]    = Item + "E : @string = left: E & '+' & n: Lexical.Num => @(left + \"+\" + n)\n\t| n: Lexical.Num & items: Item* => @(n + \":\" + string.Join(\"|\", items))\n" + Climbs,
		["fold-run-in-tail"]    = Item + "E : @string = left: E & '*' & items: Item* => @(left + \"*\" + string.Join(\"|\", items))\n\t| n: Lexical.Num => @(n)\n" + Climbs,
	};

	const string Item   = "Item : @string = w: Lexical.Word => @(w)\n";
	const string Climbs = "Start : @string = e: E => @(e)\n";

	static readonly string[] ClimbingInputs =
	[
		"", "1", "1 ", "1a", "1 a", "1 a b", "1 ab cd", "1 a  b ", "1ab", "1+2", "1 + 2", "1 a b + 2 c d", "1 a b+2 c",
		"1*a b", "1 * a b", "1 * a b * c", "1*a b+2", "1*[a b]", "1 * [ a b ] * [c]", "1*[a b]+2", "1*[]", "-a b 1", "- a b 1", "-1", "- 1 + 2", "-a b -c 1",
		"1 with {a}", "1 with {a} with {b}", "1 with{a}with{b}", "1with{a} with {b} + 2 with {c}", "1 with { a } with",
		"a", "+1", "1 +", "1 a +",
	];

	public static TheoryData<string> ClimbingNames => [.. Climbing.Keys];

	/// <summary>
	/// A run in a rule that climbs or folds reads the same over characters as over tokens. A fold step
	/// that collects values is read by the shared engine (GRAM5005), which reads what methods would.
	/// </summary>
	[Theory]
	[MemberData(nameof(ClimbingNames))]
	public void A_run_in_a_climbing_rule_reads_the_same_both_ways(string name)
	{
		var source     = Terminals + Climbing[name] + "parse Start\n";
		var characters = Compile(source, lexical: false, "GRAM5005");
		var tokens     = Compile(source, lexical: true, "GRAM5005");

		foreach (var input in ClimbingInputs)
			Assert.Equal((input, Read(characters, input)), (input, Read(tokens, input)));
	}

	/// <summary>
	/// Over characters a list in a rule with binding powers is spaced between its turns, as one in
	/// any other rule is: <c>1 a b</c> and <c>1 with {a} with {b}</c> are read, and a run of a
	/// valueless thing still stops at a space.
	/// </summary>
	[Fact]
	public void A_list_in_a_rule_with_binding_powers_is_spaced_over_characters()
	{
		var listed  = Compile(Terminals + Climbing["bp-run-in-atom"] + "parse Start\n", lexical: false);
		var changes = Compile(Terminals + Climbing["bp-run-of-changes"] + "parse Start\n", lexical: false);
		var tail    = Compile(Terminals + Climbing["fold-run-in-tail"] + "parse Start\n", lexical: false, "GRAM5005");
		var bare    = Compile(Terminals + Climbing["bp-run-valueless"] + "parse Start\n", lexical: false);

		Assert.Equal((true, 0L, "1:a|b"), Read(listed, "1 a b"));
		Assert.Equal((true, 0L, "1:a|b+2:c"), Read(listed, "1 a b + 2 c"));
		Assert.Equal((true, 0L, "1:a|b"), Read(changes, "1 with {a} with {b}"));
		Assert.Equal((true, 0L, "1*a|b*c"), Read(tail, "1 * a b * c"));
		Assert.Equal((true, 0L, "1:ab"), Read(bare, "1 ab"));
		Assert.False(Read(bare, "1 a b").IsSuccess);
	}

	// ── Helpers ─────────────────────────────────────────────────────────────────

	static GramCompilerOptions Options(bool lexical)
	{
		return new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Lexical       = lexical,
		};
	}

	/// <summary>The grammar compiled one way; over tokens it must have been split.</summary>
	static Assembly Compile(string grammar, bool lexical, params string[] allowed)
	{
		return Compile(grammar, lexical, CarrierKind.Auto, allowed);
	}

	/// <summary>The grammar compiled one way with the carrier named; over tokens it must have been split.</summary>
	static Assembly Compile(string grammar, bool lexical, CarrierKind carrier, params string[] allowed)
	{
		var options = Options(lexical);

		options.Carrier = carrier;

		var result = GramCompiler.Compile(grammar, options);

		// Not every grammar calls both terminals (GRAM4018); anything else, a GRAM5004 over tokens above all, fails.
		EmittedCode.Quiet(result.Diagnostics, ["GRAM4018", .. allowed]);

		return EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
	}

	/// <summary>Whether <c>Start</c> matched, and for a match where it began and its value, without the spaces at its end.</summary>
	static (bool IsSuccess, long Position, string? Value) Read(Assembly assembly, string input)
	{
		var match = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input])!;

		object? Property(string name)
		{
			return match.GetType().GetProperty(name)!.GetValue(match);
		}

		return (bool)Property("IsSuccess")!
			? (true, (long)Property("Position")!, Property("Value")?.ToString()?.TrimEnd(' '))
			: (false, 0, null);
	}
}
