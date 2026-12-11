using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The outcome, the position and the value of a reading are the same in every form and in both
/// readers (docs/syntax.md §7.5: "The outcome, the position and the value do not vary this way:
/// those are the same in every form, and what a host branches on"). Each row below is one shape
/// on which the direct reader and the engine answered differently; the expected answer is the
/// one the contract names, so a failing row says which reader is wrong.
/// </summary>
public sealed partial class FormOutcomeTests
{
	const string Host = """
		static bool Odd(System.ReadOnlySpan<char> input, ref int p) { if (p < input.Length && input[p] == 'o') { p++; return true; } return false; }
		static bool Odd(System.ReadOnlySpan<byte> input, ref int p) { if (p < input.Length && input[p] == (byte)'o') { p++; return true; } return false; }
		""";

	/// <summary>The least a grammar over tokens needs: trivia, which tells one token from the next.</summary>
	const string Spaced = "trivia = { ' '* }\n";

	const string Lexical = """
		trivia = { ' '* }
		namespace Lexical
		{
			trivia = none
			Digits : @int = { ['0'..'9']+ } => @(parserText.Length)
		}

		""";

	/// <summary>
	/// A shape, an input and a form, and the answer the contract names. <paramref name="Engine"/>
	/// is the engine's answer where it still differs from the direct reader's — a known issue the
	/// row pins rather than hides — and null where both answer <paramref name="Expected"/>.
	/// </summary>
	sealed record Row(string Grammar, string Input, string Form, int At, string Expected, bool Lexical = false, bool Buffered = true, string Rule = "R0", string? Engine = null);

	/// <summary>
	/// One row a class of disagreement: the shape, the input and the form it shows on, and what
	/// §7.5 (and §6.3 for a reading from a position) says the answer is.
	/// </summary>
	static readonly Dictionary<string, Row> Rows = new()
	{
		// A lookahead that refuses is a refusal at its own place: the furthest position the parse
		// reached (§7.5). The direct reader records nothing for it and answers from before it.
		["LookRefusedAtItsPlace"] = new("R0 = 'z' & ?!(('a')?) & eof\npositional parse R0\n", "z", "string", 0, "Starved@1"),

		// The same after an optional: `any+` reads to the end, the look is refused there, and more
		// input could still fit — Starved at 2, not NoMatch at 0.
		["LookRefusedAfterRun"] = new("R0 = 'b' & any+ & ?='b' & eof\npositional parse R0\n", "ba", "string", 0, "Starved@2"),

		// A positive lookahead the engine keeps on its arena records nothing when it fails, and the
		// alternative before it was dispatched past without recording: the answer is then the
		// initial position, before the place the reading began.
		["LookOnArenaRefused"] = new("R0 : @int = 'd' => @(0) | ?=(['a'..'c']+) => @(1)\npositional parse R0\n", "yz", "at", 1, "NoMatch@1"),

		// A reading that begins where it is told cannot be refused before that place (§6.3).
		["RefusalNotBeforeStart"] = new("trivia = ' '*\nR0 : @int = ?!('a') & 'b' => @(0)\npositional parse R0\n", "xa", "at", 1, "NoMatch@1"),

		// A literal the input ends inside of, read inside a lookahead, is the look's business:
		// the parse itself was refused at 0 by input that was there (NoMatch), not starved.
		["RunOutInsideLook"] = new("R0 = ?!(\"kk\") & 'z'\npositional parse R0\n", "k", "string", 0, "NoMatch@0"),

		// `parserText` is the rule's own extent, from where the rule began to where the parse
		// stands (§4): the trivia after the root rule belongs to the whole reading, not to it.
		["RootTextWithoutTrailingTrivia"] = new("trivia = ' '*\nR0 : @int = 'd' => @(parserText.Length)\npositional parse R0\n", "d ", "string", 0, "Success@0+2 1"),

		// The trivia a positional reading starts on is skipped, not read: `Position` says where the
		// value began, past it (§6.3). The direct reader gives the trivia back to the rule.
		["LeadingTriviaIsSkipped"] = new("trivia = ' '*\nR0 : @int = any => @(0)\npositional parse R0\n", " ", "at", 0, "Starved@1"),

		// A recovering repetition tries the complete continuation first (§8.2); from a position the
		// continuation is nothing and succeeds, so a refused element ends the repetition.
		// Read over a span only: a host recognizer over a span is not offered the buffered forms.
		["RecoveryEndsFromAPosition"] = new("R1 : @int = 'z' & ';' => @(0)\nR0 : @int[] = R1* recover @Odd => @(0)\npositional parse R0\n", "z", "at", 0, "Success@0+0 []", Buffered: false),

		// A literal the input ends inside has run out where every character agrees with it (§7.5):
		// the engine reads the rule as a scan and loses that reach.
		["ScannedLiteralRanOut"] = new("R0 = ((R1 & 'r')*)? & eof\nR1 = (\"ab\")?\npositional parse R0\n", "a", "string", 0, "Starved@1"),

		// A negative lookahead over a braced choice (`eol` is one) after a repetition that can give
		// back: the body refusing is the look succeeding, and the reading goes on to accept. The
		// engine fails the parse there instead.
		["LookOverBracedChoiceRefused"] = new("R0 = (['a'..'c']+)+ & ?!({ eol })\npositional parse R0\n", "a", "string", 0, "Success@0+1 a"),

		// A rule that is nothing but a negative look, published after another rule in a grammar with
		// trivia: the direct reader names an expected set that is not in the table and throws
		// IndexOutOfRangeException out of a Try method. Both readers refuse it at 0.
		["LookOnlyRulePublishedSecond"] = new("trivia = ' '*\nR1 = 'a'\nR0 = ?!(\"ab\")\npositional parse R1 as P1\npositional parse R0\n", "ab", "string", 0, "NoMatch@0"),

		// A run-out inside a positive look nested in a negative one is the negative look's business
		// (it holds where its body refuses): the parse is refused at 0 by input that was there. The
		// engine reads R1 as a scan, which marks the run-out and answers Starved at 1, inside the look.
		["RunOutInsidePositiveLookInsideNegativeLook"] = new("R1 = ?!(any & ?=(\"kK\"i))\nR0 : @int = R1 => @(parserText.Length)\npositional parse R0\n", "b", "string", 0, "NoMatch@0"),

		// The same rule called where no construction reads its text: both readers scan it and answer
		// Starved at 1, where the inline spelling `R0 = ?!(any & ?=("kK"i)) & 'q'` is not starved.
		["RunOutInsidePositiveLookInsideNegativeLookScanned"] = new("R1 = ?!(any & ?=(\"kK\"i))\nR0 : @int = R1 => @(0)\npositional parse R0\n", "b", "string", 0, "NoMatch@0"),

		// A positive look that ran out inside a repetition, beside a comment trivia: the string form of
		// both readers is starved at 0; the direct reader over a reader says NoMatch (the engine agrees
		// with the string form).
		["PositiveLookRanOutOverReader"] = new("trivia = (' ' | \"--\" & [^ '\\n']* & ?=eol)*\nR0 = (?=(\"xy\" & \"σς\"i & when @(true)) & \"aσ\"i){1,2}\npositional parse R0\n", "x", "reader", 0, "Starved@0"),

		// Both readers were starved at 0 before: `"ab"` inside `?=(H1)` runs out on `a` in a positive
		// look, which keeps the mark. The engine now says NoMatch: the mark it lost is the one the
		// negative look of the first alternative used to leave behind, and its positive look over a
		// guarded rule never wrote one of its own.
		["RunOutInPositiveLookAfterNegativeAlternative"] = new("R0 = ?!(\"ab\") | ?=(H1)\nH1 : @int = g: ('a' | \"ab\") & when @(g.Length > 1) => @(g.Length)\npositional parse R0\n", "a", "string", 0, "Starved@0"),

		// A look refused inside the trivia records nothing, and leaves nothing behind either: the
		// negative look after the trivia is refused at 1 in every form of the engine, as in the
		// direct reader. The engine fed through a window carried the trivia look's unrecorded
		// refusal into the outer look's, which then went unrecorded too, and answered 0.
		["NegativeLookAfterATriviaLook"] = new("trivia = { ('#' & ?!'#')* }\nR0 = 'a' & ?!('b'*)\npositional parse R0\n", "a##", "string", 0, "NoMatch@1"),
		["NegativeLookAfterATriviaLookStreamed"] = new("trivia = { ('#' & ?!'#')* }\nR0 = 'a' & ?!('b'*)\npositional parse R0\n", "a##", "stream", 0, "NoMatch@1"),
		["NegativeLookAfterATriviaLookRead"] = new("trivia = { ('#' & ?!'#')* }\nR0 = 'a' & ?!('b'*)\npositional parse R0\n", "a##", "reader", 0, "NoMatch@1"),

		// A repetition in the trivia short of its fewest turns, refused by the look that begins its
		// turn, records nothing either: the direct reader recorded the turn's start, and answered
		// from inside the trivia where the engine answered from the rule.
		["TriviaRepetitionBelowItsFewestAtALook"] = new("trivia = { ('#' & (?!\"ab\" & any)+)* }\nR0 : @int = 'z' => @(parserText.Length)\npositional parse R0\n", "#ab", "string", 0, "NoMatch@0"),
		["TriviaRepetitionBelowItsFewestAtALookRead"] = new("trivia = { ('#' & (?!\"ab\" & any)+)* }\nR0 : @int = 'z' => @(parserText.Length)\npositional parse R0\n", "#ab", "reader", 0, "NoMatch@0"),
		["TriviaRepetitionBelowItsFewestAtALookStreamed"] = new("trivia = { ('#' & (?!\"ab\" & any)+)* }\nR0 : @int = 'z' => @(parserText.Length)\npositional parse R0\n", "#ab", "stream", 0, "NoMatch@0"),

		// The trivia of a namespace a rule outside it reaches: the look refused inside it records
		// nothing, and leaves nothing behind for the negative look after the call either, whichever
		// is compiled first. The engine fed through a window answered 0 where the namespace came
		// after the rule.
		["NegativeLookAfterANamespacesTriviaLook"] = new("R0 : @int = S.R1 & ?!('b'*) => @(0)\nnamespace S\n{\n\ttrivia = { ('#' & ?!'#')* }\n\tR1 = 'a' & 'b'*\n}\npositional parse R0\n", "a##", "string", 0, "NoMatch@1"),
		["NegativeLookAfterANamespacesTriviaLookRead"] = new("R0 : @int = S.R1 & ?!('b'*) => @(0)\nnamespace S\n{\n\ttrivia = { ('#' & ?!'#')* }\n\tR1 = 'a' & 'b'*\n}\npositional parse R0\n", "a##", "reader", 0, "NoMatch@1"),
		["NegativeLookAfterANamespacesTriviaLookStreamed"] = new("R0 : @int = S.R1 & ?!('b'*) => @(0)\nnamespace S\n{\n\ttrivia = { ('#' & ?!'#')* }\n\tR1 = 'a' & 'b'*\n}\npositional parse R0\n", "a##", "stream", 0, "NoMatch@1"),

		// A look nested in the look that begins a trivia repetition's turn, short of its fewest
		// turns: the scan of the seam raised how far it got where the turn began, and the
		// engine's string form answered from inside the trivia where its other forms, and the
		// direct reader, answered from the rule.
		["TriviaRepetitionBelowItsFewestAtANestedLook"] = new("trivia = { ('#' & (?!(?=\"ab\") & any)+)* }\nR0 : @int = 'z' => @(parserText.Length)\npositional parse R0\n", "#ab", "string", 0, "NoMatch@0"),
		["TriviaRepetitionBelowItsFewestAtANestedLookRead"] = new("trivia = { ('#' & (?!(?=\"ab\") & any)+)* }\nR0 : @int = 'z' => @(parserText.Length)\npositional parse R0\n", "#ab", "reader", 0, "NoMatch@0"),
		["TriviaRepetitionBelowItsFewestAtANestedLookStreamed"] = new("trivia = { ('#' & (?!(?=\"ab\") & any)+)* }\nR0 : @int = 'z' => @(parserText.Length)\npositional parse R0\n", "#ab", "stream", 0, "NoMatch@0"),

		// A literal spelled like a name the generator writes for itself is read as any other: the
		// mark the engine once settled by rewriting the method's text rewrote the literal too.
		["LiteralSpelledLikeTheResetMark"] = new("trivia = { ('#' & ?!'#')* }\nR0 : @int = \"__DotGram_UnrecordedReset__;\" & when @(true) => @(0)\npositional parse R0\n", "__DotGram_UnrecordedReset__;", "string", 0, "Success@0+28 0"),
		["LiteralSpelledLikeTheResetMarkRead"] = new("trivia = { ('#' & ?!'#')* }\nR0 : @int = \"__DotGram_UnrecordedReset__;\" & when @(true) => @(0)\npositional parse R0\n", "__DotGram_UnrecordedReset__;", "reader", 0, "Success@0+28 0"),
		["LiteralSpelledLikeTheSentinel"] = new("trivia = { ('#' & ?!'#')* }\nR0 : @int = \"RecognizeUnrecorded_DotGram\" => @(0)\npositional parse R0\n", "RecognizeUnrecorded_DotGram", "string", 0, "Success@0+27 0"),

		// A look refused inside a sequence inside a trivia repetition short of its fewest turns: the
		// scan of the seam went quietly out of the sequence and loudly out of the repetition, and
		// the engine's string form answered from inside the trivia.
		["TriviaRepetitionBelowItsFewestAtALookInASequence"] = new("trivia = { ('#' & ('a' & ?!'b')+)* }\nR0 : @int = 'z' => @(parserText.Length)\npositional parse R0\n", "#ab", "string", 0, "NoMatch@0"),
		["TriviaRepetitionBelowItsFewestAtALookInASequenceRead"] = new("trivia = { ('#' & ('a' & ?!'b')+)* }\nR0 : @int = 'z' => @(parserText.Length)\npositional parse R0\n", "#ab", "reader", 0, "NoMatch@0"),
		["TriviaRepetitionBelowItsFewestAtALookInASequenceStreamed"] = new("trivia = { ('#' & ('a' & ?!'b')+)* }\nR0 : @int = 'z' => @(parserText.Length)\npositional parse R0\n", "#ab", "stream", 0, "NoMatch@0"),
		["TriviaRepetitionBelowItsFewestAtALookAfterAChoice"] = new("trivia = { ('#' & (('a' | 'c') & ?!'b')+)* }\nR0 : @int = 'z' => @(parserText.Length)\npositional parse R0\n", "#ab", "string", 0, "NoMatch@0"),
		["TriviaRepetitionBelowItsFewestAtALookInNestedRepetitions"] = new("trivia = { ('#' & (('a' & ?!'b'){1,2} & 'x')+)* }\nR0 : @int = 'z' => @(parserText.Length)\npositional parse R0\n", "#ab", "string", 0, "NoMatch@0"),

		// Inside the trivia a refusal is recorded only where the input ran out (§7.5): a look refused
		// there, an alternative refused beside it, a rule it calls refused, a turn given back — all
		// record nothing, and the parse answers from the rule after the trivia. Found by a breaker
		// and the harness: the readers split on which of these each recorded.
		["QuietLookAlternativeInTrivia"] = new("trivia = { ('#' & (?!\"ab\" & any | 'z')+)* }\nR0 = 'z'\npositional parse R0\n", "#ab", "string", 0, "NoMatch@0"),
		["QuietLookAlternativeInTriviaRead"] = new("trivia = { ('#' & (?!\"ab\" & any | 'z')+)* }\nR0 = 'z'\npositional parse R0\n", "#ab", "reader", 0, "NoMatch@0"),
		["QuietLookAlternativeInTriviaStreamed"] = new("trivia = { ('#' & (?!\"ab\" & any | 'z')+)* }\nR0 = 'z'\npositional parse R0\n", "#ab", "stream", 0, "NoMatch@0"),
		["QuietLookSecondAlternativeInTrivia"] = new("trivia = (' ' | '#' & ('y' | ?!\"ab\" & any)+)*\nR0 = 'z'\npositional parse R0\n", "#ab", "string", 0, "NoMatch@0"),
		["QuietLookInACalledRuleInTrivia"] = new("trivia = ('#' & (NotA)+)*\nNotA = ?!'a' & any\nR0 = 'z'\npositional parse R0\n", "#a", "string", 0, "NoMatch@0"),
		["QuietLookInACalledRuleInTriviaRead"] = new("trivia = ('#' & (NotA)+)*\nNotA = ?!'a' & any\nR0 = 'z'\npositional parse R0\n", "#a", "reader", 0, "NoMatch@0"),
		["QuietLookInACalledRuleInTriviaStreamed"] = new("trivia = ('#' & (NotA)+)*\nNotA = ?!'a' & any\nR0 = 'z'\npositional parse R0\n", "#a", "stream", 0, "NoMatch@0"),
		["QuietLookInACountedCalledRuleInTrivia"] = new("trivia = ('#' & (H0){2,})*\nH0 = ?!(\"ab\" | 'y') & any\nR0 = 'z'\npositional parse R0\n", "#y", "string", 0, "NoMatch@0"),
		["BracedTriviaTurnGivenBack"] = new("trivia = { ('#' & 'y'+)* }\nR0 = 'z'\npositional parse R0\n", "#a", "string", 0, "NoMatch@0"),
		["BracedTriviaTurnGivenBackRead"] = new("trivia = { ('#' & 'y'+)* }\nR0 = 'z'\npositional parse R0\n", "#a", "reader", 0, "NoMatch@0"),

		// And where the input ran out inside the trivia the parse is starved there: a literal the
		// input ends inside, a terminal refused at the end, a positive look whose body ran out — a
		// comment left open at the end of the input wanted more.
		["BracedTriviaTurnAtTheEnd"] = new("trivia = { ('#' & 'y'+)* }\nR0 = 'z'\npositional parse R0\n", "#", "string", 0, "Starved@1"),
		["BracedTriviaTurnAtTheEndRead"] = new("trivia = { ('#' & 'y'+)* }\nR0 = 'z'\npositional parse R0\n", "#", "reader", 0, "Starved@1"),
		["TriviaRunAtTheEnd"] = new("trivia = (' ' | '#' & ('y'){2,})*\nR0 = 'z'\npositional parse R0\n", "#", "string", 0, "Starved@1"),
		["PositiveLookRanOutInTrivia"] = new("trivia = (' ' | '#' & ?=\"ab\" & [^ ' ']*)*\nR0 = 'c'\npositional parse R0\n", "#a", "string", 0, "Starved@1"),
		["PositiveLookRanOutInTriviaRead"] = new("trivia = (' ' | '#' & ?=\"ab\" & [^ ' ']*)*\nR0 = 'c'\npositional parse R0\n", "#a", "reader", 0, "Starved@1"),
		["PositiveLookAtTheEndInTrivia"] = new("trivia = (' ' | '#' & ?=\"ab\" & [^ ' ']*)*\nR0 = 'c'\npositional parse R0\n", "#", "string", 0, "Starved@1"),
		["PositiveLookOverAGuardedRuleRanOutInTrivia"] = new("trivia = { (' ' | '#' & ?=H & [^ ' ']*)* }\nH : @int = g: ('a' | \"ab\") & when @(g.Length > 1) => @(g.Length)\nR0 = 'c'\npositional parse R0\n", "#a", "string", 0, "Starved@1"),
		["PositiveLookOverAGuardedRuleRanOutInTriviaRead"] = new("trivia = { (' ' | '#' & ?=H & [^ ' ']*)* }\nH : @int = g: ('a' | \"ab\") & when @(g.Length > 1) => @(g.Length)\nR0 = 'c'\npositional parse R0\n", "#a", "reader", 0, "Starved@1"),
		["UnclosedCommentAtTheEnd"] = new("trivia = (' ' | \"--\" & [^ '\\n']* & ?=eol)*\nR0 = ['a'..'c']+\npositional parse R0\n", "--", "string", 0, "Starved@2"),

		// A rule both the trivia and the grammar call is read as the call stands: refused inside the
		// trivia it says nothing, refused where the grammar called it, it is recorded as any rule.
		["SharedRuleCalledFromTriviaAndTheGrammar"] = new("trivia = { (' ' | '#' & W)* }\nW = 'x' & 'y'\nR0 = 'a' & W\npositional parse R0\n", "axz", "string", 0, "NoMatch@2"),
		["SharedRuleCalledFromTriviaAndTheGrammarRead"] = new("trivia = { (' ' | '#' & W)* }\nW = 'x' & 'y'\nR0 = 'a' & W\npositional parse R0\n", "axz", "reader", 0, "NoMatch@2"),
		["SharedRuleCalledFromTriviaAndTheGrammarStreamed"] = new("trivia = { (' ' | '#' & W)* }\nW = 'x' & 'y'\nR0 = 'a' & W\npositional parse R0\n", "axz", "stream", 0, "NoMatch@2"),
		["SharedRuleWithALookCalledFromTriviaAndTheGrammar"] = new("trivia = { (' ' | '#' & W)* }\nW = 'x' & ?!'z' & any\nR0 = 'a' & W\npositional parse R0\n", "axz", "string", 0, "NoMatch@2"),
		["SharedRuleWithALookCalledFromTriviaAndTheGrammarRead"] = new("trivia = { (' ' | '#' & W)* }\nW = 'x' & ?!'z' & any\nR0 = 'a' & W\npositional parse R0\n", "axz", "reader", 0, "NoMatch@2"),
		["SharedRuleRefusedInsideTheTrivia"] = new("trivia = { (' ' | '#' & W)* }\nW = 'x' & 'y'\nR0 = 'a' & W\npositional parse R0\n", "#xz", "string", 0, "NoMatch@0"),
		["SharedRuleRefusedInsideTheTriviaRead"] = new("trivia = { (' ' | '#' & W)* }\nW = 'x' & 'y'\nR0 = 'a' & W\npositional parse R0\n", "#xz", "reader", 0, "NoMatch@0"),
		["SharedRuleSayingItsRefusal"] = new("trivia = { (' ' | '#' & W)* }\nW : @int on fail \"no W\" = 'x' & 'y' => @(0)\nR0 : @int = 'a' & W => @(0)\npositional parse R0\n", "axz", "string", 0, "NoMatch@2"),
		["SharedRuleSayingItsRefusalInsideTheTrivia"] = new("trivia = { (' ' | '#' & W)* }\nW : @int on fail \"no W\" = 'x' & 'y' => @(0)\nR0 : @int = 'a' & W => @(0)\npositional parse R0\n", "#xz", "string", 0, "NoMatch@0"),

		// §7.5's example: a block comment left open at the end of the input starves the parse where
		// the comment stands.
		["BlockCommentLeftOpenAtTheEnd"] = new("trivia = { (' ' | Std.BlockComment(\"/*\", \"*/\"))* }\nR0 = 'z' & 'q'\npositional parse R0\n", "z /* x", "string", 0, "Starved@6"),
		["BlockCommentLeftOpenAtTheEndRead"] = new("trivia = { (' ' | Std.BlockComment(\"/*\", \"*/\"))* }\nR0 = 'z' & 'q'\npositional parse R0\n", "z /* x", "reader", 0, "Starved@6"),

		// Found by review of round nine: four more sites that recorded inside the trivia where the
		// input had not run out, or lost a run-out that had — a scanned positive look's body, a
		// choice resumed inside the trivia after a rule returned, the direct reader's dispatch
		// recorders, and the engine's guard and recognizer failures.
		// Over a string the scan of a positive look's body kept no mark of the input that ran out
		// inside it, and both readers answered NoMatch from the trivia's start where the reader forms
		// (the row below) answered Starved where the look stands.
		["ScannedPositiveLookBodyRanOutInTrivia"] = new("trivia = { ('#' & ?=\"ab\" & any*)* }\nR0 = 'z'\npositional parse R0\n", "#a", "string", 0, "Starved@1"),
		["ScannedPositiveLookBodyRanOutInTriviaRead"] = new("trivia = { ('#' & ?=\"ab\" & any*)* }\nR0 = 'z'\npositional parse R0\n", "#a", "reader", 0, "Starved@1"),
		// Known issue: a choice the engine resumes inside the trivia after a rule it called returned
		// no longer knows it is inside the trivia, and records the alternative's refusal where the
		// direct reader records nothing (NoMatch@3, from the rule after the trivia).
		["ChoiceResumedInsideTriviaAfterAReturn"] = new("trivia = ('#' & W)*\nW = 'x' & ('y' | 'y' & 'q' & 'r')\nR0 = 'a' & W\npositional parse R0\n", "#xyqz", "string", 0, "NoMatch@3", Engine: "NoMatch@4"),
		["ChoiceResumedInsideTriviaAfterAReturnRead"] = new("trivia = ('#' & W)*\nW = 'x' & ('y' | 'y' & 'q' & 'r')\nR0 = 'a' & W\npositional parse R0\n", "#xyqz", "reader", 0, "NoMatch@3", Engine: "NoMatch@4"),
		["ChoiceResumedInsideTriviaAfterAReturnStreamed"] = new("trivia = ('#' & W)*\nW = 'x' & ('y' | 'y' & 'q' & 'r')\nR0 = 'a' & W\npositional parse R0\n", "#xyqz", "stream", 0, "NoMatch@3", Engine: "NoMatch@4"),
		["GuardedAlternativeInTrivia"] = new("trivia = { ('#' & (when @(true) & 'x' | 'y'))* }\nR0 = 'z'\npositional parse R0\n", "#a", "string", 0, "NoMatch@0"),
		["GuardedAlternativeInTriviaRead"] = new("trivia = { ('#' & (when @(true) & 'x' | 'y'))* }\nR0 = 'z'\npositional parse R0\n", "#a", "reader", 0, "NoMatch@0"),
		["RecursiveRuleInTrivia"] = new("trivia = { ('#' & W)* }\nW = 'x' & (W | 'y')\nR0 = 'a' & W\npositional parse R0\n", "#xxz", "string", 0, "NoMatch@0"),
		["RecursiveRuleInTriviaRead"] = new("trivia = { ('#' & W)* }\nW = 'x' & (W | 'y')\nR0 = 'a' & W\npositional parse R0\n", "#xxz", "reader", 0, "NoMatch@0"),
		["GuardRefusedInTrivia"] = new("trivia = { ('#' & 'a' & when @(false))* }\nR0 = 'z'\npositional parse R0\n", "#az", "string", 0, "NoMatch@0"),
		["GuardRefusedInTriviaRead"] = new("trivia = { ('#' & 'a' & when @(false))* }\nR0 = 'z'\npositional parse R0\n", "#az", "reader", 0, "NoMatch@0"),
		// The guard after the recognizer keeps the engine from reading the turn as a scan, so the
		// arena's own recognizer failure is what the row exercises.
		["RecognizerRefusedInTrivia"] = new("trivia = { ('#' & 'a' & @Odd & when @(true))* }\nR0 = 'z'\npositional parse R0\n", "#az", "string", 0, "NoMatch@0"),
		["RecognizerRefusedInTriviaAtTheEnd"] = new("trivia = { ('#' & 'a' & @Odd & when @(true))* }\nR0 = 'z'\npositional parse R0\n", "#a", "string", 0, "Starved@2"),

		// A choice of literals inside the trivia, refused past their shared prefix on input that
		// was there, records nothing in either reader and every form: the engine's literal walk
		// sharpened the set and went to Fail: without asking whether it was inside the trivia, and
		// the direct reader's reader form of a braced trivia wrote down where the literals stopped
		// agreeing. Found by review; main recorded 2 everywhere.
		["LiteralChoiceRefusedInTrivia"] = new("trivia = ('#' & (\"ab\" | \"ac\"))*\nR0 = 'z'\npositional parse R0\n", "#ax", "string", 0, "NoMatch@0"),
		["LiteralChoiceRefusedInTriviaRead"] = new("trivia = ('#' & (\"ab\" | \"ac\"))*\nR0 = 'z'\npositional parse R0\n", "#ax", "reader", 0, "NoMatch@0"),
		["LiteralChoiceRefusedInBracedTrivia"] = new("trivia = { ('#' & (\"ab\" | \"ac\"))* }\nR0 = 'z'\npositional parse R0\n", "#ax", "string", 0, "NoMatch@0"),
		["LiteralChoiceRefusedInBracedTriviaRead"] = new("trivia = { ('#' & (\"ab\" | \"ac\"))* }\nR0 = 'z'\npositional parse R0\n", "#ax", "reader", 0, "NoMatch@0"),
		["LiteralChoiceRefusedInBracedTriviaStreamed"] = new("trivia = { ('#' & (\"ab\" | \"ac\"))* }\nR0 = 'z'\npositional parse R0\n", "#ax", "stream", 0, "NoMatch@0"),
		["LiteralChoiceRefusedInTriviaAtTheEnd"] = new("trivia = ('#' & (\"ab\" | \"ac\"))*\nR0 = 'z'\npositional parse R0\n", "#a", "string", 0, "Starved@2"),
		["LiteralChoiceRefusedInTriviaAtTheEndRead"] = new("trivia = { ('#' & (\"ab\" | \"ac\"))* }\nR0 = 'z'\npositional parse R0\n", "#a", "reader", 0, "Starved@2"),
		// Each walk of a literal run inside the trivia that gives way to an alternative after it: the
		// prefix the run shares refused on input that was there (over a string, and over a reader
		// where the walk marks the input), the run refused past the prefix (over a string, and over
		// a reader where the walk is asked whether the input ended), and a literal carried past a
		// shorter one that matched. Main recorded 2 in every form.
		["LiteralChoicePrefixRefusedInTrivia"] = new("trivia = ('#' & (\"abc\" | \"abd\" | ['0'..'9']))*\nR0 = 'z'\npositional parse R0\n", "#ax", "string", 0, "NoMatch@0"),
		["LiteralChoicePrefixRefusedInTriviaRead"] = new("trivia = ('#' & (\"abc\" | \"abd\" | ['0'..'9']))*\nR0 = 'z'\npositional parse R0\n", "#ax", "reader", 0, "NoMatch@0"),
		["LiteralChoicePrefixAtTheEndInTrivia"] = new("trivia = ('#' & (\"abc\" | \"abd\" | ['0'..'9']))*\nR0 = 'z'\npositional parse R0\n", "#a", "reader", 0, "Starved@2"),
		["LiteralChoiceGivenWayInTrivia"] = new("trivia = ('#' & (\"ab\" | \"ac\" | ['0'..'9']))*\nR0 = 'z'\npositional parse R0\n", "#ax", "string", 0, "NoMatch@0"),
		["LiteralChoiceGivenWayInTriviaRead"] = new("trivia = ('#' & (\"ab\" | \"ac\" | ['0'..'9']))*\nR0 = 'z'\npositional parse R0\n", "#ax", "reader", 0, "NoMatch@0"),
		["LiteralChoiceGivenWayAtTheEndInTrivia"] = new("trivia = ('#' & (\"ab\" | \"ac\" | ['0'..'9']))*\nR0 = 'z'\npositional parse R0\n", "#a", "reader", 0, "Starved@2"),
		["LiteralChoiceCarriedInTrivia"] = new("trivia = ('#' & (\"a\" | \"abc\" | \"abd\"))*\nR0 = 'z'\npositional parse R0\n", "#abx", "string", 0, "NoMatch@2"),
		["LiteralChoiceCarriedInTriviaRead"] = new("trivia = ('#' & (\"a\" | \"abc\" | \"abd\"))*\nR0 = 'z'\npositional parse R0\n", "#abx", "reader", 0, "NoMatch@2"),
		["LiteralChoiceCarriedAtTheEndInTrivia"] = new("trivia = ('#' & (\"a\" | \"abc\" | \"abd\"))*\nR0 = 'z'\npositional parse R0\n", "#ab", "string", 0, "Starved@3"),

		// A braced trivia that is an optional call to a repeating rule — the SQL:2023 grammar's
		// `{ Separator? }` — over a reader: the rule after the trivia is refused where it stands, as
		// over a string. Found by probing the shipped trivia: the engine answered from the start.
		["OptionalRepeatingRuleTrivia"] = new("trivia = { Sep? }\nSep = (\"/*\" & [^ '*']* & \"*/\" | ' ')+\nR0 = \"select\" & ' '? & '1'\npositional parse R0\n", "select /x 1", "string", 0, "NoMatch@7"),
		["OptionalRepeatingRuleTriviaRead"] = new("trivia = { Sep? }\nSep = (\"/*\" & [^ '*']* & \"*/\" | ' ')+\nR0 = \"select\" & ' '? & '1'\npositional parse R0\n", "select /x 1", "reader", 0, "NoMatch@7"),
		["OptionalRepeatingRuleTriviaStreamed"] = new("trivia = { Sep? }\nSep = (\"/*\" & [^ '*']* & \"*/\" | ' ')+\nR0 = \"select\" & ' '? & '1'\npositional parse R0\n", "select /x 1", "stream", 0, "NoMatch@7"),
		["OptionalRepeatingRuleTriviaBytes"] = new("trivia = { Sep? }\nSep = (\"/*\" & [^ '*']* & \"*/\" | ' ')+\nR0 = \"select\" & ' '? & '1'\npositional parse R0\n", "select /x 1", "bytes", 0, "NoMatch@7"),
		["OptionalRepeatingRuleTriviaInANamespaceRead"] = new("trivia = { L.Sep? }\nnamespace L\n{\n\ttrivia = none\n\tSep = (Cmt | ' ')+\n\tCmt = \"/*\" & [^ '*']* & \"*/\" | \"--\" & [^ '\\n']*\n}\nR0 = \"select\" & ' '? & '1'\npositional parse R0\n", "select /x 1", "reader", 0, "NoMatch@7"),

		// Known issue: an optional call to a rule that is itself a repetition loses, in the engine's
		// string form, the run-out recorded inside the rule, where the reader and the engine's other
		// forms starve the parse there; main answered so too.
		["OptionalNullableRuleTrivia"] = new("trivia = { Sep? }\nSep = (' ' | '#' & 'y')*\nR0 = 'b' & eof\npositional parse R0\n", "#", "string", 0, "Starved@1", Engine: "NoMatch@0"),
		["OptionalNullableRuleTriviaRead"] = new("trivia = { Sep? }\nSep = (' ' | '#' & 'y')*\nR0 = 'b' & eof\npositional parse R0\n", "#", "reader", 0, "Starved@1"),

		// Known issue: a counted repetition's extra turn refused at the end of the input inside a
		// braced trivia is recorded by the engine, where the input ran out, and not by the direct
		// reader, which gives the turn back; main answered so too.
		["CountedTurnAtTheEndOfBracedTrivia"] = new("trivia = { ('#' & ([^ '\\n'] & any){1,2} & ?!('#'?))* }\nR0 = any & eof\npositional parse R0\n", "#cp", "string", 0, "NoMatch@1", Engine: "Starved@3"),

		// Over kinds, a repetition short of its minimum that stopped at the end of the tokens says
		// what it wanted: the direct reader says nothing and answers from the start.
		["TokenRepetitionBelowMinimum"] = new(Lexical + "R0 = Lexical.Digits & ['a'..'c']+\npositional parse R0\n", "0", "string", 0, "Starved@1", Lexical: true),

		// A positive look over a rule the engine reads as a scan: the literal the input ends inside
		// marks the input as run out (§7.5), as it does read by methods, and the look keeps the
		// mark. The scanner lost it, and the engine's string form said NoMatch where its buffered
		// forms and the direct reader said Starved.
		["LookOverScannedLiteralRanOut"] = new("R0 : @int = ?=R1 & when @(true) & 'z' => @(0)\nR1 = { \"ab\" }\npositional parse R0\n", "a", "string", 0, "Starved@0"),

		// A positive look whose body ran out past its first item is starved where it began (§7.5): the
		// literal or the test that ran out stands further on, and the look is refused where it began.
		// Every form of both readers said NoMatch there, on a prefix of an input both accept.
		["LookRanOutPastItsStart"] = new("R0 = 'x' & ?=(['a'..'b'] & \"cd\") & ['a'..'b'] & \"cd\"\npositional parse R0\n", "xac", "string", 0, "Starved@1"),
		["LookRanOutPastItsStartRead"] = new("R0 = 'x' & ?=(['a'..'b'] & \"cd\") & ['a'..'b'] & \"cd\"\npositional parse R0\n", "xac", "reader", 0, "Starved@1"),
		["LookRanOutPastItsStartStreamed"] = new("R0 = 'x' & ?=(['a'..'b'] & \"cd\") & ['a'..'b'] & \"cd\"\npositional parse R0\n", "xac", "stream", 0, "Starved@1"),
		["LookRefusedAtTheEndPastItsStart"] = new("R0 = 'x' & ?=(['a'..'b'] & 'c') & ['a'..'b'] & 'c'\npositional parse R0\n", "xa", "string", 0, "Starved@1"),
		["LookRefusedAtTheEndPastItsStartRead"] = new("R0 = 'x' & ?=(['a'..'b'] & 'c') & ['a'..'b'] & 'c'\npositional parse R0\n", "xa", "reader", 0, "Starved@1"),
		// The same inside a rule the engine and the reader read as a scan over a string.
		["ScannedLookRanOutPastItsStart"] = new("R0 = R1 & 'z'\nR1 = { 'x' & ?=(['a'..'b'] & \"cd\") & ['a'..'b'] & \"cd\" }\npositional parse R0\n", "xac", "string", 0, "Starved@1"),
		["ScannedLookRefusedAtTheEndPastItsStart"] = new("R0 = R1 & 'z'\nR1 = { 'x' & ?=(['a'..'b'] & 'c') & any }\npositional parse R0\n", "xa", "string", 0, "Starved@1"),

		// A look of a rule another rule calls, whose body ran out: the engine said NoMatch where the
		// reader said Starved, and where the shorter literal came first both said NoMatch.
		["LookRanOutInACalledRule"] = new("Start = R0 & eof\nR0 = ?=(('a' | \"aa\") & 'b')\npositional parse Start\n", "a", "string", 0, "Starved@0", Rule: "Start"),
		["LookRanOutInACalledRuleRead"] = new("Start = R0 & eof\nR0 = ?=(('a' | \"aa\") & 'b')\npositional parse Start\n", "a", "reader", 0, "Starved@0", Rule: "Start"),
		["LookRanOutAfterALongerLiteral"] = new("R0 = ?=((\"aa\" | 'a') & 'b')\npositional parse R0\n", "a", "string", 0, "Starved@0"),

		// A positive look that holds wants nothing more of the input, whatever its body tried on the
		// way: `"aa"` ran out, `'a'` held, and `'b'` is refused by the `a` that is there. The engine
		// kept the mark `"aa"` left and said Starved in every form.
		["LookHeldAfterARunOut"] = new("R0 = ?=(\"aa\" | 'a') & 'b'\npositional parse R0\n", "a", "string", 0, "NoMatch@0"),
		["LookHeldAfterARunOutRead"] = new("R0 = ?=(\"aa\" | 'a') & 'b'\npositional parse R0\n", "a", "reader", 0, "NoMatch@0"),
		["LookHeldAfterARunOutStreamed"] = new("R0 = ?=(\"aa\" | 'a') & 'b'\npositional parse R0\n", "a", "stream", 0, "NoMatch@0"),
		["ScannedLookHeldAfterARunOut"] = new("R0 = R1 & 'z'\nR1 = { ?=(\"aa\" | 'a') & 'b' }\npositional parse R0\n", "a", "string", 0, "NoMatch@0"),

		// A negative look inside a positive one is its own business: its body ran out at the end and it
		// held, and the positive look is refused by the `b` that is there.
		["NegativeLookRanOutInsideAPositiveLook"] = new("R0 = ?=('a' & ?!('b' & 'c') & 'x')\npositional parse R0\n", "ab", "string", 0, "NoMatch@0"),
		["NegativeLookRanOutInsideAPositiveLookRead"] = new("R0 = ?=('a' & ?!('b' & 'c') & 'x')\npositional parse R0\n", "ab", "reader", 0, "NoMatch@0"),

		// Under an atomic group a look decides what the group commits to, and where it decided on input
		// that ran out — a negative look that held because its body ran out, a positive one that held
		// over a commit or a negative look that did — a longer input commits the other way and is
		// accepted: `xaby`, `abcdq`. The refusal after the commit is starved (§7.5).
		["NegativeLookRanOutUnderACommit"] = new("R0 = { ?!\"xab\" & 'x' | \"xab\" } & 'y'\npositional parse R0\n", "xa", "string", 0, "Starved@1"),
		["NegativeLookAfterAReadRanOutUnderACommit"] = new("R0 = { 'a' & ?!\"bcd\" | \"abcd\" } & 'q'\npositional parse R0\n", "ab", "string", 0, "Starved@1"),
		["HeldLookOverACommitRanOutUnderACommit"] = new("R0 = { ?=({(\"abc\")?} & 'a') & 'a' | \"abcd\" } & 'q'\npositional parse R0\n", "ab", "string", 0, "Starved@1"),
		["HeldLookOverANegativeLookRanOutUnderACommit"] = new("R0 = { ?=('a' & ?!\"bcd\") & 'a' | \"abcd\" } & 'q'\npositional parse R0\n", "ab", "string", 0, "Starved@1"),
		["HeldLookOverAnEndUnderACommit"] = new("R0 = { ?=(\"ab\" & eof) & 'a' | \"abcx\" } & 'q'\npositional parse R0\n", "ab", "string", 0, "Starved@1"),
		["HeldLookOverALookOfOneCharacterUnderACommit"] = new("R0 = { ?=(\"ab\" & ?!'c') & 'a' | \"abcx\" } & 'q'\npositional parse R0\n", "ab", "stream", 0, "Starved@1"),

		// A negative look refused where its body's match was decided on input that ran out — a look in
		// it that held because its body ran out, or a commit in it — may hold on more input, and the
		// reading goes on past it (`ab`, `abcd`): the refusal is starved.
		["NegativeLookOverANegativeLookThatRanOut"] = new("R0 = ?!('a' & ?!'b') & \"ab\"\npositional parse R0\n", "a", "string", 0, "Starved@0"),
		["NegativeLookOverAnEnd"] = new("R0 = ?!('a' & eof) & \"ab\"\npositional parse R0\n", "a", "reader", 0, "Starved@0"),
		["NegativeLookOverACommitThatRanOut"] = new("R0 = ?!({(\"abc\")?} & 'a') & \"abcd\"\npositional parse R0\n", "ab", "string", 0, "Starved@0"),

		// Over tokens a rule's answer stands where it returns (§4), which is a commit as braces are:
		// `x a b y` and `a b c d q` are read, so `x a` and `a b` are starved.
		["NegativeLookRanOutInARuleOverTokens"] = new(Spaced + "R0 = A & 'y'\nA = ?!('x' & 'a' & 'b') & 'x' | 'x' & 'a' & 'b'\npositional parse R0\n", "x a", "string", 0, "Starved@2", Lexical: true, Buffered: false),
		["HeldLookOverACommitInARuleOverTokens"] = new(Spaced + "R0 = A & 'q'\nA = ?=(('a' & 'b' & 'c')? & 'a') & 'a' | 'a' & 'b' & 'c' & 'd'\npositional parse R0\n", "a b", "string", 0, "Starved@2", Lexical: true, Buffered: false),

		// A called rule read first by its scan: the scan's one reading commits as a group does, and
		// where a look in it decided on input that ran out the rule is read in place, which tries
		// `"xab"` too (`xaby`). The string form said NoMatch where the readers said Starved.
		["NegativeLookRanOutInAScannedRule"] = new("R0 = A & 'y'\nA = ?!(\"xab\") & 'x' | \"xab\"\npositional parse R0\n", "xa", "string", 0, "Starved@2"),
		["NegativeLookRanOutInAScannedRuleRead"] = new("R0 = A & 'y'\nA = ?!(\"xab\") & 'x' | \"xab\"\npositional parse R0\n", "xa", "reader", 0, "Starved@2"),

		// Known gap: where the text ends inside a longer token, the lexer takes the shorter one it can
		// and says nothing of the longer one cut short; more input reads it (`1aa`, `1 else 1`). The
		// decision is the lexer's, before any rule is read.
		["ShorterTokenAtTheEnd"] = new(Spaced + "R0 = '1' & \"aa\" | 'a'\npositional parse R0\n", "1a", "string", 0, "NoMatch@1", Lexical: true, Buffered: false),
		["ShorterTokensAtTheEnd"] = new(Spaced + "R0 = '1' & \"else\" & '1' | 'e' & 'l' & 's' & 'q'\npositional parse R0\n", "1 els", "string", 0, "NoMatch@2", Lexical: true, Buffered: false),
		["NoShorterTokenAtTheEnd"] = new(Spaced + "R0 = '1' & \"aa\"\npositional parse R0\n", "1a", "string", 0, "Starved@2", Lexical: true, Buffered: false),

		// A look refused where its body ran out is starved, and a refusal further on, on input that was
		// there, does not pass over it: `abcq` reads through the look.
		["StarvedLookPassedOverByAChoice"] = new("R0 = ( ?=(\"abc\") & \"abc\" | 'a' ) & 'q'\npositional parse R0\n", "ab", "string", 0, "Starved@1"),
		["StarvedLookPassedOverInAGroup"] = new("R0 = { ?=(\"abc\") & \"abc\" | 'a' } & 'q'\npositional parse R0\n", "ab", "reader", 0, "Starved@1"),

		// A recovering repetition at the end of a reading from a position reads its fewest turns
		// (§8.2, §6.3): the reading has nothing after the rule, so the complete continuation is
		// tried first and succeeds at once, and a valid first element is not read. Both readers
		// answer so, as v0.2.0 did.
		["RecoveryFromAPositionReadsNothing"] = new("R1 : @int = 'z' & ';' => @(1)\nR0 : @int[] = R1* recover @Odd => @(0)\npositional parse R0\n", "z;", "at", 0, "Success@0+0 []", Buffered: false),

		// The recipe §8.2 gives for reading a recovering list from a position, spelled as the doc
		// spells it, typed and untyped: a rule that ends with what ends the list. From a position it
		// then recovers to the end, the bad element included.
		["RecoveryToTheEndFromAPosition"] = new("Row : @int = 'z' & ';' => @(1)\nRows : @int[] = Row* recover @Odd => @(0)\nRowsToEnd : @int[] = r: Rows & eof => @(r)\npositional parse RowsToEnd\n", "z;q", "at", 0, "Success@0+3 [1,0]", Buffered: false, Rule: "RowsToEnd"),
		["RecoveryToTheEndFromAPositionUntyped"] = new("Row = 'z' & ';'\nRows = Row* recover @Odd\nRowsToEnd = Rows & eof\npositional parse RowsToEnd\n", "z;q", "at", 0, "Success@0+3 z;q", Buffered: false, Rule: "RowsToEnd"),
	};

	public static TheoryData<string> Names()
	{
		var names = new TheoryData<string>();

		foreach (var name in Rows.Keys)
			names.Add(name);

		return names;
	}

	[Theory]
	[MemberData(nameof(Names))]
	public void Both_readers_answer_what_the_contract_names(string name)
	{
		var row = Rows[name];

		foreach (var direct in new[] { true, false })
		{
			var parser   = Build(row.Grammar, direct, row.Lexical, positionalFollow: false, buffered: row.Buffered);
			var answer   = Answer(parser, row.Rule, row.Form, row.Input, row.At);
			var expected = !direct && row.Engine is { } engine ? engine : row.Expected;

			Assert.True(answer == expected, $"{name} ({(direct ? "direct" : "engine")}, {row.Form}): expected {expected}, got {answer}\n{row.Grammar}");
		}
	}

	/// <summary>
	/// A reading from a position gives the rule's first reading (§6.3). These shapes answer so
	/// in both readers when the grammar is compiled knowing it is read from a position
	/// (<see cref="GramCompilerOptions.PositionalFollow"/>). By default the rule is compiled
	/// against the end of the input for both kinds of reading, as §6.3 documents, and each
	/// reader then cuts one of them short on the strength of that end: that is the documented
	/// default, not a disagreement this class holds the readers to.
	/// </summary>
	[Theory]
	[InlineData("R0 : @int = ((\"yz\"){1,2})? => @(0)\npositional parse R0\n", "ya", "Success@0+0 0")]
	[InlineData("R0 = \"ab\" & ('d' & 'r')* & 'd'\npositional parse R0\n", "abdrc", "Success@0+3 abd")]
	[InlineData("R0 = Std.Quoted('\"')\npositional parse R0\n", "\"qa\"\"", "Success@0+4 \"qa\"")]
	public void A_reading_from_a_position_is_the_rules_first_reading_when_compiled_for_one(string grammar, string input, string expected)
	{
		foreach (var direct in new[] { true, false })
		{
			var parser = Build(grammar, direct, lexical: false, positionalFollow: true, buffered: true);
			var answer = Answer(parser, "R0", "at", input, 0);

			Assert.True(answer == expected, $"{(direct ? "direct" : "engine")}: expected {expected}, got {answer}\n{grammar}");
		}
	}

	/// <summary>
	/// The outcome, the position and the value are the same in every form of one reader too (§7.5):
	/// the string, a reader, a stream and bytes. A rule read as a scan kept no mark of input that
	/// ran out, and the engine's string form said NoMatch where every other form said Starved.
	/// </summary>
	[Theory]
	[InlineData("R0 : @int = ?=R1 & when @(true) & 'z' => @(0)\nR1 = { \"ab\" }\npositional parse R0\n", "a")]
	[InlineData("R0 : @int = ?=R1 & when @(true) & 'z' => @(0)\nR1 = { \"ab\" }\npositional parse R0\n", "ab")]
	[InlineData("R0 = ((R1 & 'r')*)? & eof\nR1 = (\"ab\")?\npositional parse R0\n", "a")]
	[InlineData("R0 = ?!(\"abc\") & any*\npositional parse R0\n", "a")]
	[InlineData("R0 = (\"xy\"i)? & 'z'\npositional parse R0\n", "xc")]
	public void Every_form_of_a_reader_answers_alike(string grammar, string input)
	{
		foreach (var direct in new[] { true, false })
		{
			var parser  = Build(grammar, direct, lexical: false, positionalFollow: false, buffered: true);
			var answers = new[] { "string", "reader", "stream", "bytes" }
				.Select(form => (form, answer: Answer(parser, "R0", form, input, 0)))
				.Where(static one => one.answer is not null)
				.ToList();

			Assert.True(answers.All(one => one.answer == answers[0].answer),
				$"{(direct ? "direct" : "engine")}: " + string.Join(", ", answers.Select(static one => $"{one.form} {one.answer}")) + "\n" + grammar);
		}
	}

	/// <summary>
	/// The direct reader puts the mark of input that ran out back after a negative look only where
	/// a literal of more than one character inside could have written it: a look over a class or a
	/// single character has no mark to put back, and keeping it was two writes on every turn of
	/// <c>(?!'x' &amp; any)+</c> for nothing.
	/// </summary>
	[Theory]
	[InlineData("R0 : @int = (?!'x' & any)+ & when @(true) => @(0)\npositional parse R0\n", false)]
	[InlineData("R0 : @int = (?!['x' | 'y'] & any)+ & when @(true) => @(0)\npositional parse R0\n", false)]
	[InlineData("R0 : @int = (?!(\"xy\") & any)+ & when @(true) => @(0)\npositional parse R0\n", true)]
	[InlineData("R0 : @int = (?!R1 & any)+ & when @(true) => @(0)\nR1 = 'q' & \"xy\"\npositional parse R0\n", true)]
	public void A_negative_look_keeps_the_mark_only_where_a_literal_could_run_out(string grammar, bool counted)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Grammar",
			Direct         = true,
			BufferedInput  = true,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics.Where(static one => one.Id != GramCompiler.BufferedUnsupported));

		var source = string.Concat(result.Sources.Select(static one => one.Text));

		Assert.Equal(counted, source.Contains("= failure.OutOfInput;", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("trivia = ' '*\nR0 = ?!(\"ab\")\nR1 = 'a'\npositional parse R0\npositional parse R1 as P1\n", "ab")]
	[InlineData("trivia = ' '*\nR1 = 'a'\nR0 = ?=(\"ab\")\npositional parse R0\npositional parse R1 as P1\n", "xy")]
	public void A_refused_look_rule_names_nothing_another_rule_expects(string grammar, string input)
	{
		// What Error names would have been accepted where it says (§7.5): `'a'` and `' '` are
		// another rule's, and R0 cannot begin with either.
		foreach (var direct in new[] { true, false })
		{
			var parser = Build(grammar, direct, lexical: false, positionalFollow: false, buffered: true);
			var match  = parser.GetType("Grammar")!.GetMethod("TryParseR0", [typeof(string)])!.Invoke(null, [input])!;
			var error  = (string?)match.GetType().GetProperty("Error")!.GetValue(match);

			Assert.True(error is not null && !error.Contains("'a'", StringComparison.Ordinal), $"{(direct ? "direct" : "engine")}: {error}\n{grammar}");
		}
	}

	[Theory]
	[InlineData("trivia = { (' ' | '#' & ?!'#' & [^ '\\n']*)* }\nR0 : @int = 'a' => @(parserText.Length)\npositional parse R0\n", "##x")]
	[InlineData("trivia = { (' ' | '#' & ?!'#' & [^ '\\n']*)* }\nR0 : @int = 'a' => @(parserText.Length)\npositional parse R0\n", " ##x")]
	public void A_negative_look_refused_inside_trivia_reads_alike_in_both_readers(string grammar, string input)
	{
		// Base: both readers refuse `'a'` at 0. Now the direct reader answers at 1, where the look
		// stood inside the trivia, and says nothing it expected; the engine still answers 0.
		var direct = Build(grammar, direct: true, lexical: false, positionalFollow: false, buffered: true);
		var engine = Build(grammar, direct: false, lexical: false, positionalFollow: false, buffered: true);

		foreach (var form in new[] { "string", "at", "reader", "stream" })
		{
			var d = Answer(direct, "R0", form, input, 0);
			var e = Answer(engine, "R0", form, input, 0);

			Assert.True(d == e, $"{form} \"{input}\": direct {d}, engine {e}\n{grammar}");
		}
	}

	// --- Differential ---------------------------------------------------------------------

	/// <summary>
	/// Random grammars over the whole syntax, every input up to five characters over a small
	/// alphabet, read whole as a string, from a reader, from a stream and from bytes: the direct
	/// reader and the engine give one outcome, one position and one value, and so does each reader
	/// in every one of those forms.
	/// </summary>
	[Fact]
	public void Random_grammars_read_alike_whole_in_both_readers()
	{
		var failures = Differential(seed: 20261026, count: 40, forms: ["string", "reader", "stream", "bytes"], positionalFollow: false);

		Assert.True(failures.Count == 0, string.Join("\n", failures));
	}

	/// <summary>
	/// The same from a position, with the grammar compiled knowing it is read from one: what
	/// remains is not the follow of the whole forms but the readers' own disagreements.
	/// </summary>
	[Fact]
	public void Random_grammars_read_alike_from_a_position_in_both_readers()
	{
		var failures = Differential(seed: 20261026, count: 40, forms: ["at"], positionalFollow: true);

		Assert.True(failures.Count == 0, string.Join("\n", failures));
	}

	static List<string> Differential(int seed, int count, string[] forms, bool positionalFollow)
	{
		var random   = new Random(seed);
		var failures = new List<string>();
		var compiled = 0;

		for (var round = 0; round < count * 3 && compiled < count; round++)
		{
			var grammar = new Generator(random).Build();

			Assembly direct, engine;

			// A host recognizer over a span is not offered the buffered forms.
			var buffered = !grammar.Contains("@Odd", StringComparison.Ordinal);

			try
			{
				direct = Build(grammar, direct: true, lexical: false, positionalFollow, buffered);
				engine = Build(grammar, direct: false, lexical: false, positionalFollow, buffered);
			}
			catch (Xunit.Sdk.XunitException)
			{
				// Refused by the compiler (a shape the generator does not keep clear of), or the
				// emitted source did not compile: not this test's question.
				continue;
			}

			compiled++;

			var found = 0;

			foreach (var input in Inputs("abc; ", 5))
			{
				string? firstDirect = null, firstEngine = null, firstForm = null;

				foreach (var form in forms)
				{
					var at = form == "at" ? Math.Min(1, input.Length) : 0;
					var d  = Answer(direct, "R0", form, input, at);
					var e  = Answer(engine, "R0", form, input, at);

					if (d != e && found++ < 3)
						failures.Add($"round {round}, {form} \"{input}\": direct {d}, engine {e}\n{grammar}");

					// And each reader agrees with itself across the forms (§7.5).
					if (firstForm is null)
					{
						(firstDirect, firstEngine, firstForm) = (d, e, form);
					}
					else if (d is not null && e is not null && (d != firstDirect || e != firstEngine) && found++ < 3)
					{
						failures.Add($"round {round}, \"{input}\": {firstForm} direct {firstDirect} engine {firstEngine}, {form} direct {d} engine {e}\n{grammar}");
					}
				}

				if (found >= 3)
					break;
			}
		}

		Assert.True(compiled == count, $"only {compiled} of {count} grammars compiled");

		return failures;
	}

	/// <summary>Random grammars over the syntax the readers disagree on: sequences, choices, repetitions, looks, captures, recovery, guards, trivia.</summary>
	sealed class Generator(Random random)
	{
		readonly List<string?> _types = [];

		int _looking;

		bool Chance(int percent)
		{
			return random.Next(100) < percent;
		}

		T Pick<T>(params T[] items)
		{
			return items[random.Next(items.Length)];
		}

		public string Build()
		{
			var count = 1 + random.Next(3);

			for (var i = 0; i < count; i++)
				_types.Add(Pick<string?>(null, null, "@int", "@int", "@int[]"));

			for (var i = 0; i < count; i++)
				if (_types[i] == "@int[]" && !_types.Skip(i + 1).Contains("@int"))
					_types[i] = "@int";

			var text = new StringBuilder();

			if (Chance(40))
				text.Append(Pick("trivia = ' '*\n", "trivia = { ' '* }\n"));

			for (var i = 0; i < count; i++)
				text.Append(Rule(i)).Append('\n');

			text.Append("positional parse R0\n");

			return text.ToString();
		}

		string Rule(int index)
		{
			var type = _types[index];
			var head = type is null ? $"R{index}" : $"R{index} : {type}";

			if (type == "@int[]")
			{
				var element = Element(index)!;
				var sync    = Pick("';'", "@Odd", "(';' & when @(true))");

				return $"{head} = {element}{Pick("*", "+")}" + (Chance(70) ? $" recover {sync}" + (Chance(40) ? " => @(0)" : "") : "");
			}

			var alternatives = new List<string>();

			for (var i = 0; i < 1 + (Chance(35) ? 1 : 0); i++)
				alternatives.Add(Alternative(index, type));

			var body = string.Join(" | ", alternatives);

			if (index == 0 && type is null && Chance(40) && alternatives.Count == 1)
				body = $"{body} & eof";

			return $"{head} = {body}";
		}

		string? Element(int index)
		{
			for (var i = index + 1; i < _types.Count; i++)
				if (_types[i] == "@int")
					return $"R{i}";

			return null;
		}

		string Alternative(int index, string? type)
		{
			var operands = new List<string>();
			var captures = 0;
			var length   = 1 + random.Next(3);

			for (var i = 0; i < length; i++)
			{
				var operand = Operand(index, 2);

				if (type == "@int" && Chance(40) && !operand.Contains("@Odd", StringComparison.Ordinal) && !operand.StartsWith('?'))
				{
					operands.Add($"c{captures}: {operand}");

					if (Chance(25))
						operands.Add($"when @(c{captures}.Length >= 0)");

					captures++;
				}
				else
				{
					operands.Add(operand);
				}
			}

			var sequence = string.Join(" & ", operands);

			if (type == "@int")
			{
				var sum = captures == 0 ? Pick("0", "parserText.Length") : string.Join(" + ", Enumerable.Range(0, captures).Select(static one => $"c{one}.Length"));

				return $"{sequence} => @({sum})";
			}

			return sequence;
		}

		string Operand(int index, int depth)
		{
			var roll = random.Next(depth > 0 ? 24 : 12);

			switch (roll)
			{
				case 0: return "'a'";
				case 1: return "'b'";
				case 2: return "\"ab\"";
				case 3: return "['a'..'c']";
				case 4: return "['a'..'c']+";
				case 5: return "[^ ';' | ' ']+";
				case 6: return "any";
				case 7: return "';'";
				case 8: return "@Odd";
				case 9: return Call(index);
				case 10: return Call(index);
				case 11: return "'d' & when @(true)";
			}

			var looks = roll is 18 or 19;

			if (looks)
				_looking++;

			var inner = Operand(index, depth - 1);

			if (looks)
				_looking--;

			var body = Empty(inner) ? $"{inner} & 'r'" : inner;

			switch (roll)
			{
				case 12: return $"({inner})?";
				case 13: return $"({body})*";
				case 14: return $"({body})+";
				case 15: return $"({body}){{1,2}}";
				case 16: return $"{{ {inner} }}";
				case 17: return $"({inner} | {Operand(index, depth - 1)})";
				case 18: return $"?=({inner})";
				case 19: return $"?!({inner})";
				case 20: return "(?!';' & any)* & ';'";
				case 21: return $"({inner} & {Operand(index, depth - 1)})";
				case 22 when _looking == 0: return $"({body})* recover {Pick("';'", "@Odd")}";
				default: return inner;
			}
		}

		static bool Empty(string operand)
		{
			return operand.EndsWith('?') || operand.EndsWith(")*", StringComparison.Ordinal) ||
				operand.StartsWith('?') || operand.Contains("recover", StringComparison.Ordinal) ||
				operand.Contains(" | ", StringComparison.Ordinal) || operand.StartsWith('R') ||
				operand.StartsWith('{') || operand.StartsWith('(') || operand.Contains("when", StringComparison.Ordinal);
		}

		string Call(int index)
		{
			if (index + 1 >= _types.Count)
				return "'z'";

			return $"R{index + 1 + random.Next(_types.Count - index - 1)}";
		}
	}

	// --- Building and asking --------------------------------------------------------------

	static Assembly Build(string grammar, bool direct, bool lexical, bool positionalFollow, bool buffered)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName        = "Grammar",
			Direct           = direct,
			Lexical          = lexical,
			BufferedInput    = buffered,
			BufferedBytes    = buffered,
			PositionalFollow = positionalFollow,
			SymbolResolver   = PermissiveSymbolResolver.Instance,
			CSharpScanner    = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics.Where(static one => one.Id != GramCompiler.BufferedUnsupported));

		return EmittedCode.Compile(
			result.Sources[0].Text, declarationMembers: Host,
			sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
	}

	static IEnumerable<string> Inputs(string alphabet, int longest)
	{
		var level = new List<string> { "" };

		yield return "";

		for (var length = 1; length <= longest; length++)
		{
			var next = new List<string>(level.Count * alphabet.Length);

			foreach (var head in level)
				foreach (var one in alphabet)
				{
					var input = head + one;

					next.Add(input);

					yield return input;
				}

			level = next;
		}
	}

	/// <summary>
	/// What a publication answers in one form, as one string: the outcome and the position of a
	/// refusal, or where a success began, its length and its value. Null where the form is not
	/// published for this grammar.
	/// </summary>
	static string? Answer(Assembly parser, string rule, string form, string input, int at)
	{
		var type   = parser.GetType("Grammar")!;
		var name   = "TryParse" + rule;
		var method = form switch
		{
			"string" => type.GetMethod(name, [typeof(string)]),
			"at"     => type.GetMethod(name, [typeof(string), typeof(int)]),
			"reader" => type.GetMethod(name, [typeof(TextReader), typeof(int?), typeof(int?)]),
			"stream" => type.GetMethod(name, [typeof(Stream), typeof(int?), typeof(int?)]),
			"bytes"  => type.GetMethod(name, [typeof(byte[])]),
			_        => throw new ArgumentOutOfRangeException(nameof(form)),
		};

		if (method is null)
			return null;

		object match;

		try
		{
			match = form switch
			{
				"string" => method.Invoke(null, [input])!,
				"at"     => method.Invoke(null, [input, at])!,
				"reader" => method.Invoke(null, [new StringReader(input), 1, null])!,
				"bytes"  => method.Invoke(null, [Encoding.UTF8.GetBytes(input)])!,
				_        => method.Invoke(null, [new MemoryStream(Encoding.UTF8.GetBytes(input)), 1, null])!,
			};
		}
		catch (TargetInvocationException thrown)
		{
			return "Threw " + thrown.InnerException!.GetType().Name;
		}

		object? Read(string member)
		{
			return match.GetType().GetProperty(member)!.GetValue(match);
		}

		if (!(bool)Read("IsSuccess")!)
			return $"{Read("Outcome")}@{Read("Position")}";

		var value = Read("Value") switch
		{
			int[] many   => "[" + string.Join(",", many) + "]",
			byte[] bytes => Encoding.UTF8.GetString(bytes),
			null         => "null",
			var one      => one.ToString(),
		};

		return $"Success@{Read("Position")}+{Read("Length")} {value}";
	}
}
