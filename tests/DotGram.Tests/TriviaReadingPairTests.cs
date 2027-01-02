using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// One grammar read over characters and over tokens, by the direct reader and by the engine: where the two
/// readings of a split grammar answer alike about trivia, and where they do not yet. Each row is a grammar, an
/// input, and the answer each reading gives.
/// </summary>
/// <remarks>
/// <para>
/// A row that reads alike says so: its answer over tokens is the one over characters, or the grammar is not split
/// (GRAM5004) and both are one parser over characters. A row that differs is pinned as it reads now, with the reason
/// in a line: a difference the specification states (§4.5, §4.6, §6.3), or one no rule decides yet, or one still to
/// be mended. A change that makes a pinned row read alike fails here on purpose: the row is then moved to the rows
/// that agree, and its reason goes.
/// </para>
/// <para>
/// An answer is written <c>ok</c> with the value where there is one, <c>ok P+L</c> where the row asks for the extent,
/// and <c>ref@N</c> for a refusal at N — or <c>Kind@N: message</c> where the row asks what was said.
/// </para>
/// </remarks>
public sealed class TriviaReadingPairTests
{
	/// <summary>The terminals most rows read: words, numbers, and a name that is a word.</summary>
	const string Lexical = "namespace L\n{\n\ttrivia = none\n\tWord = ['a'..'z']+\n\tNum  = ['0'..'9']+\n\tName = Word\n}\n";

	const string Spaces   = "trivia = { ' '* }\n";
	const string Comments = "trivia = { (' ' | Std.BlockComment(\"/*\", \"*/\"))* }\n";

	/// <summary>What a row reads off the match.</summary>
	enum Asked
	{
		/// <summary>Whether it matched, its value, or where it refused.</summary>
		Value,

		/// <summary>Where the match begins and how long it is, or where it refused.</summary>
		Extent,

		/// <summary>The kind, the position and the message of a refusal.</summary>
		Said,

		/// <summary>Read from position 0 (<c>TryParseStart(input, 0)</c>): the extent, or the kind and position of the refusal.</summary>
		FromStart,
	}

	/// <summary>
	/// One row: the grammar without its publication, what is read, the answer over characters and over tokens,
	/// and, where the two differ, why.
	/// </summary>
	sealed record Row(string Grammar, string Input, string Characters, string Tokens, string? Differs = null, Asked Asked = Asked.Value);

	static readonly Dictionary<string, Row> Rows = new()
	{
		// A run with no seam between its turns: §4.5 seams a list and a sequence, and nothing else, in both readings.
		["01"] = new(Spaces + "Start = \"go\"* & eof", "go go", "ref@3", "ref@3"),
		["02"] = new(Spaces + "Start = 'a'* & eof", "a a", "ref@2", "ref@2"),
		["03"] = new(Spaces + "Start = ('a' | 'b')* & ';' & eof", "a b;", "ref@2", "ref@2"),
		["04"] = new(Spaces + "Start = (\"go\" | \"to\")* & ';' & eof", "go to;", "ref@3", "ref@3"),
		["05"] = new(Spaces + "Start = (\"go\" | 'x')* & ';' & eof", "go x;", "ref@3", "ref@3"),
		["06"] = new(Spaces + Lexical + "Start = L.Word* & eof", "a b", "ref@2", "ref@2"),
		["07"] = new(Spaces + "namespace L\n{\n\ttrivia = none\n\tC = ['a'..'z']\n\tD = ['0'..'9']\n}\nStart = c: (L.C | L.D)* & eof", "a 1", "ref@2", "ref@2"),
		["08"] = new(
			Spaces + "Start = \"go\"{2} & eof",
			"go go", "ref@2", "ref@3", "to mend: refused both ways, but over tokens the refusal is placed at the second word, not at the space before it"),
		["09"] = new(Spaces + "Go = \"go\"\nStart = Go* & eof", "go go", "ref@3", "ref@3"),
		["10"] = new(Spaces + "Start = \"x\" & ('a' | 'b')* & \"y\" & eof", "x a b y", "ref@4", "ref@4"),
		["11"] = new(Spaces + "Start = Std.Digit+ & ('.' & Std.Digit+)? & eof", "1 2", "ref@2", "ref@2"),
		["12"] = new(Spaces + "Start = ({ \"a\" & \"b\" })* & eof", "a b a b", "ref@4", "ref@4"),
		["13"] = new(Spaces + "Start = ((\"a\" & \"b\") | \"c\")* & eof", "a b a b", "ref@4", "ref@4"),
		["14"] = new(Spaces + "Pair = \"a\" & \"b\"\nTrip = \"c\" & \"d\"\nStart = (Pair | Trip)* & eof", "a b c d", "ref@4", "ref@4"),
		["15"] = new(Spaces + "Many(x) = x*\nStart = Many(\"a\") & eof", "a a", "ref@2", "ref@2"),
		["16"] = new(Spaces + "Start : @string = t: \"a\"* & eof => @(t)", "a a", "ref@2", "ref@2"),
		["17"] = new(Spaces + "Start = ?=((\"a\" | \"b\")+ & ';') & (\"a\" | \"b\" | ';')* & eof", "a b;", "ref@0", "ref@0"),
		["18"] = new(Spaces + "Start = ?!(\"a\"* & \"b\") & \"a\" & \"a\" & \"b\"? & eof", "a a b", "ok a a b", "ok a a b"),

		// A run of a choice whose ways each build a value: §4.5 spaces a list and keeps a run of a choice together,
		// and does not say which this is. Both readings keep it together.
		["19"] = new(
			Spaces + "A : @string = \"a\"\nB : @string = \"b\"\nStart : @string[] = (A | B)* & eof",
			"a b", "ref@2", "ref@2"),

		// A list in a rule with binding powers is spaced as any other.
		["20"] = new(
			Spaces + "Item : @string = w: \"a\" => @(w)\n" +
				"Expr : @int = left: Expr & '+' & right: Expr << 1 => @(left + right)\n\t| '#' & items: Item* => @(items.Length)\n" +
				"Start : @int = e: Expr & eof => @(e)",
			"#a a", "ok 2", "ok 2"),

		// Several `trivia`: one scanner skips every seam, so the split is refused.
		["21"] = new(
			Spaces + Lexical + "namespace Wide\n{\n\ttrivia = { (' ' | '\\n')* }\n\tPair = L.Word & L.Word\n}\nStart = Wide.Pair & eof",
			"a\nb", "ok a\nb", "GRAM5004"),
		["22"] = new(
			"trivia = { (' ' | '\\n')* }\n" + Lexical + "namespace Lines\n{\n\ttrivia = { ' '* }\n\tPair = L.Word & L.Word\n}\nStart = Lines.Pair & eof",
			"a\nb", "ref@1", "GRAM5004"),
		["23"] = new(
			Spaces + Lexical + "namespace M\n{\n\ttrivia = ' '*\n\tR = L.Word & ?!L.Num & (L.Num | L.Word)\n}\nStart = M.R & eof",
			"a 1", "ok a 1", "GRAM5004"),

		// `~` and looks.
		["24"] = new(
			Spaces + "Point = { Std.Digits ~ ('.' ~ Std.Digits)? }\nStart = Point & '.' & Std.Digits & eof",
			"1 .7", "ok 1 .7", "ok 1 .7"),
		["25"] = new(
			Spaces + "Start = \"a\" ~ ?!'x' & 'y' & eof",
			"a y", "ok a y", "ok a y"),
		["26"] = new(
			Spaces + "Start = \"a\" ~ ?=' ' & \"b\" & eof",
			"a b", "ok a b", "ref@2", "§4.5: a look after `~` sees the trivia over characters, and over tokens never"),
		["27"] = new(
			"trivia = { (' ' | Std.LineComment(\"--\"))* }\n" + Lexical + "Start = L.Num ~ \"-\" ~ \"-\" ~ L.Num & eof",
			"1--2", "ok 1--2", "ref@4", "to mend: glued literals that spell a comment's opener make a comment over tokens"),
		["28"] = new(
			Spaces + "Start = \"a\" ~ eof",
			"a ", "ref@1", "ok a", "to mend: a glue before the end lets the trivia after the last token through over tokens"),
		["29"] = new(
			Spaces + "Start = \"a\" ~ ?!any",
			"a ", "ref@1", "ok a", "to mend: a glue before a look that reads no token lets the trivia through over tokens"),

		// `any` and negated classes: one character, or one token. No rule decides which over tokens.
		["30"] = new(
			Spaces + Lexical + "Start = L.Word & any & L.Word & eof",
			"a bc de", "ref@5", "ok a bc de", "undecided: whether `any` over tokens is one character or one token"),
		["31"] = new(
			Spaces + "wordboundary = ['a'..'z']\nStart = \"go\" & any & eof",
			"go x", "ok go x", "ref@3", "undecided: whether `any` over tokens is one character or one token"),
		["31b"] = new(
			Spaces + "wordboundary = ['a'..'z']\nStart = \"go\" & any & eof",
			"go1", "ok go1", "ref@2", "undecided: `any` over tokens reads no character that begins no token"),
		["32"] = new(
			Spaces + "Start = \"a\" & [^ 'z'] & \"b\" & eof",
			"a x b", "ok a x b", "ref@2", "undecided: whether a negated class over tokens is one character or one token"),
		["33"] = new(
			Spaces + "Start = \"ab\" & any{2} & eof",
			"ab cd", "ok ab cd", "ref@3", "undecided: whether `any` over tokens is one character or one token"),

		// Trivia before operands that read nothing at the end of a rule: in the extent over characters (§6).
		["34"] = new(
			Spaces + "Start : @string = \"a\" & \"b\"?",
			"a  ", "ok a  ", "ok a", "§6: over characters the trivia before what reads nothing at a rule's end is in its extent"),
		["35"] = new(
			Spaces + "Start : @string = t: (\"a\" & \"b\"*) & ';' => @(\"[\" + t + \"]\")",
			"a  ;", "ok [a  ]", "ok [a]", "§6: over characters the trivia before what reads nothing at a rule's end is in its extent"),
		["36"] = new(
			Spaces + "Pair : @SourceSpan = \"a\" & \"b\"?\nStart : @SourceSpan = \"x\" & p: Pair & \"c\" & eof => @(p)",
			"x a   c", "ok [2..6)", "ok [2..3)", "§6: over characters the trivia before what reads nothing at a rule's end is in its extent"),
		["37"] = new(
			Spaces + "Pair : @string = \"a\" & \"b\"? & when @(parserText.Length == 1) => @(\"p\")\nStart : @string = p: Pair & \"c\" => @(p)",
			"a c", "ref@2", "ok p", "§6: a guard sees the rule's extent, which over characters holds the trivia before what reads nothing"),
		["38"] = new(
			Spaces + "Start = \"a\" & \"b\"?",
			"a x", "ok 0+2", "ok 0+1", "§6: over characters the trivia before what reads nothing at a rule's end is in its extent", Asked.FromStart),

		// The length of a whole parse.
		["39"] = new(
			Spaces + "Start = \"a\" & \"b\"",
			"  a b  ", "ok 0+7", "ok 0+5", "undecided: §6.1 does not say what the length of a whole parse holds", Asked.Extent),

		// A reading from a position that holds nothing but trivia.
		["40"] = new(
			Spaces + "Start = \"a\"*",
			"  ", "ok 2+0", "Incomplete@2", "§6.3: where nothing is left but trivia, the reading over tokens answers Incomplete", Asked.FromStart),

		// Recovery and lexemes.
		["41"] = new(
			Spaces + Lexical + "Row : @string = w: L.Word & ';' => @(w)\n" +
				"Start : @string[] = Row* recover ';' => @(parserLine + \":\" + parserColumn + \":\" + parserPosition + \"[\" + parserText + \"]\") & eof",
			"a;  b c ;  d;", "ok a|1:3:2[  b c ]|d", "ok a|1:5:4[b c]|d", "undecided: §8.2 does not say whether a rejected element's extent holds trivia at its edges"),
		["42"] = new(
			Comments + "namespace L\n{\n\ttrivia = none\n\tField = [^ ';']+\n}\nStart : @string = f: L.Field & ';' & eof => @(f)",
			"a /* x; */;", "ok a ", "ref@8", "undecided: whether a lexeme may end inside a comment it overlaps (§7.1, the longest match)"),

		// The word boundary.
		["43"] = new(
			Spaces + "wordboundary = ['a'..'z' | '0'..'9']\n" + Lexical + "Start = L.Num & ?!wordboundary & \"x\" & eof",
			"1x", "ref@1", "ok 1x", "to mend: a look at the word boundary written after a token is dropped over tokens"),
		["44"] = new(
			Spaces + "wordboundary = ['a'..'z' | '0'..'9']\n" + Lexical + "Start = L.Num & \"mb\" & eof",
			"1mb", "ref@1", "ok 1mb", "§4.6: over tokens a keyword glued to the number before it is two tokens"),

		// Refusals: the same verdict, said otherwise.
		["45"] = new(
			Spaces + "Start = \"a\" & \"b\" & eof",
			"a  c", "NoMatch@3: Expected 'b'.", "NoMatch@3: Unexpected character 'c'.", "to mend: a refusal over tokens is worded otherwise", Asked.Said),
		["45b"] = new(
			Spaces + "Start = \"a\" & '>' ~ '>' & \"b\"",
			"a > > b", "NoMatch@3: Expected '>'.", "NoMatch@4: Expected '>'.", "to mend: a refusal over tokens is placed otherwise", Asked.Said),
		["45c"] = new(
			Spaces + "namespace N\n{\n\ttrivia = none\n\tR = \"a\" & '=' & \"b\"\n}\nStart = \"x\" & N.R & eof",
			"x a = b", "NoMatch@3: Expected \"a=b\".", "NoMatch@2: Unexpected character 'a'.", "to mend: a refusal over tokens is worded and placed otherwise", Asked.Said),
		["46"] = new(
			Comments + "Start = \"z\" & \"q\"",
			"z /* x", "Incomplete@6: Expected trivia.", "NoMatch@2: Unexpected character '/'.", "to mend: a comment left open is starved over characters and refused over tokens", Asked.Said),
	};

	public static TheoryData<string> Names => [.. Rows.Keys];

	/// <summary>Each row, read by the direct reader and by the engine, over characters and over tokens.</summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void A_row_reads_as_it_is_written(string name)
	{
		var row = Rows[name];

		var read = (
			Characters:         Answer(row, lexical: false, direct: true),
			Tokens:             Answer(row, lexical: true, direct: true),
			CharactersByEngine: Answer(row, lexical: false, direct: false),
			TokensByEngine:     Answer(row, lexical: true, direct: false)
		);

		Assert.Equal((name, row.Characters, row.Tokens, row.Characters, row.Tokens), (name, read.Characters, read.Tokens, read.CharactersByEngine, read.TokensByEngine));
	}

	/// <summary>A row either reads alike in both readings, or says why it does not.</summary>
	[Fact]
	public void A_row_that_differs_says_why()
	{
		foreach (var (name, row) in Rows)
		{
			var alike = row.Tokens == row.Characters || row.Tokens == GramCompiler.NotCut;

			Assert.True(alike == (row.Differs is null), name);
		}
	}

	static string Answer(Row row, bool lexical, bool direct)
	{
		var positional = row.Asked == Asked.FromStart;
		var source     = row.Grammar + "\n" + (positional ? "positional parse Start\n" : "parse Start\n");
		var result     = GramCompiler.Compile(source, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Lexical       = lexical,
			Direct        = direct,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		if (lexical && !result.UsesLexical)
		{
			Assert.Contains(result.Diagnostics, static one => one.Id == GramCompiler.NotCut);

			return GramCompiler.NotCut;
		}

		var assembly = EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
		var type     = assembly.GetType("Grammar")!;
		var match    = positional
			? type.GetMethod("TryParseStart", [typeof(string), typeof(int)])!.Invoke(null, [row.Input, 0])!
			: type.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [row.Input])!;

		object? Property(string property)
		{
			return match.GetType().GetProperty(property)!.GetValue(match);
		}

		var position = Convert.ToInt64(Property("Position"));

		if (!(bool)Property("IsSuccess")!)
		{
			return row.Asked switch
			{
				Asked.Said when Property("Error") is string said => $"{Property("Outcome")}@{position}: {said}",
				Asked.Said or Asked.FromStart                     => $"{Property("Outcome")}@{position}",
				_                                                 => $"ref@{position}",
			};
		}

		if (row.Asked is Asked.Extent or Asked.FromStart)
			return $"ok {position}+{Convert.ToInt64(Property("Length"))}";

		return Property("Value") switch
		{
			null                  => "ok",
			string text           => $"ok {text}",
			IEnumerable values    => $"ok {string.Join("|", values.Cast<object?>())}",
			var value             => $"ok {value}",
		};
	}
}
