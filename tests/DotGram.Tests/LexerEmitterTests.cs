using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The lexical machine, checked by compiling what it wrote and running it.
/// </summary>
/// <remarks>
/// The same standard the rest of the emitter is held to. Asserting on the text would say
/// the generator agrees with itself; compiling it says it is valid C#, and running it says
/// the machine recognizes what the grammar claims — including the two things a lexer is for,
/// longest match and one answer per string.
/// </remarks>
public sealed class LexerEmitterTests
{
	const string Sql =
		"""
		wordboundary = ['a'..'z' | 'A'..'Z' | '0'..'9' | '_']
		trivia = ' '*
		namespace Lexical
		{
			trivia = none
			Digits = ['0'..'9'] & ['0'..'9']*
			Number = Digits & ('.' & Digits)?
			Name   = ['a'..'z'] & ['a'..'z' | '0'..'9']*
		}
		Start = ("select" | "set") & Lexical.Name & '=' & "<=" & Lexical.Digits & Lexical.Number
		parse Start
		""";

	/// <summary>Two scanners written at once are the two that would have been written apart.</summary>
	/// <remarks>
	/// A compiler runs generators over several compilations at the same time and in one
	/// process, so what one scanner writes down while writing has to be its own. It was not:
	/// the tables were built in lists held by the class, and two scanners overlapping took
	/// each other's rows. What the reading looked like afterwards was a machine that stopped
	/// one character in.
	/// </remarks>
	[Fact]
	public void Two_scanners_written_at_once_are_written_apart()
	{
		var machines = new[] { Machine(Sql), Machine(Other) };
		var apart    = machines.Select(one => LexerEmitter.Emit(one)).ToArray();
		var together = new string[machines.Length];

		for (var round = 0; round < 40; round++)
		{
			System.Threading.Tasks.Parallel.For(
				0, machines.Length, at => together[at] = LexerEmitter.Emit(machines[at]));

			Assert.Equal(apart, together);
		}
	}

	/// <summary>A second grammar, sharing nothing with the first but the alphabet.</summary>
	const string Other =
		"""
		wordboundary = ['a'..'z' | 'A'..'Z' | '0'..'9' | '_']
		trivia = ' '*
		namespace Lexical
		{
			trivia = none
			Word = ['A'..'Z'] & ['A'..'Z']*
		}
		Start = ("begin" | "between" | "by") & Lexical.Word & "->" & '#'
		parse Start
		""";

	static LexicalAutomaton Machine(string grammar)
	{
		var split = LexicalSplit.Of(
			GrammarNormalizer.Normalize(
				GrammarBinder.Bind(
					GramParser.Parse(
						GramLexer.Tokenize(grammar, DotGram.Language.RoslynCSharpScanner.Instance)).File!)));

		Assert.NotNull(split);
		Assert.NotNull(split.Inventory.Machine);

		return split.Inventory.Machine;
	}

	static (TerminalInventory Inventory, Func<string, int, (int Kind, int End)> Scan) Built(string grammar, bool utf8 = false)
	{
		var split = LexicalSplit.Of(
			GrammarNormalizer.Normalize(
				GrammarBinder.Bind(
					GramParser.Parse(
						GramLexer.Tokenize(grammar, DotGram.Language.RoslynCSharpScanner.Instance)).File!)));

		Assert.NotNull(split);
		Assert.NotNull(split.Inventory.Machine);

		var source =
			// The harness declares the other half as `public partial class`, so this half
			// matches it — the emitted code is a body and does not care what holds it.
			"public partial class Lexer\r\n{\r\n" +
			string.Join(
				"\r\n",
				LexerEmitter.Emit(split.Inventory.Machine, utf8: utf8).Replace("\r\n", "\n").Split('\n')
					.Select(line => line.Length == 0 ? line : "\t" + line)) +
			// Reflection cannot carry a span, so the wrapper takes a string and the emitted
			// method keeps the signature it will really have.
			"\r\n\tpublic static int Over(string text, int pos, out int kind) =>" +
			"\r\n\t\tScan(global::System.MemoryExtensions.AsSpan(text), pos, out kind);\r\n}\r\n";

		var method = EmittedCode.Compile(source, "Lexer", utf8Literals: utf8).GetType("Lexer")!.GetMethod("Over")!;

		return (split.Inventory, (text, at) =>
		{
			var arguments = new object?[] { text, at, null };
			var end       = (int)method.Invoke(null, arguments)!;

			return ((int)arguments[2]!, end);
		});
	}

	/// <summary>The machine reads the longest token, and says which patterns it was.</summary>
	/// <remarks>
	/// <c>select</c> beats <c>sel</c> and beats the identifier it begins, <c>&lt;=</c> beats
	/// <c>&lt;</c>, and <c>1.5</c> beats <c>1</c> — none of it written down as a rule, all of
	/// it falling out of running to a stop and keeping the last state that accepted.
	/// </remarks>
	[Theory]
	[InlineData("select",  "\"select\"")]
	[InlineData("selects", "Name")]
	[InlineData("set",     "\"set\"")]
	[InlineData("<=",      "\"<=\"")]
	[InlineData("=",       "'='")]
	public void The_longest_match_wins(string input, string expected)
	{
		var (inventory, scan) = Built(Sql);
		var (kind, end)       = scan(input, 0);

		Assert.Equal(input.Length, end);
		Assert.Contains(expected, Patterns(inventory, kind));
	}

	/// <summary>And a token that several patterns match says all of them.</summary>
	/// <remarks>
	/// The whole of why a kind is a set. <c>10</c> is a <c>Digits</c> and a <c>Number</c>;
	/// <c>1.5</c> is only a <c>Number</c>; <c>select</c> is a keyword and, because the
	/// grammar's <c>Name</c> would have matched it, a <c>Name</c> as well — which is what lets
	/// a non-reserved word stand where a name does.
	/// </remarks>
	[Theory]
	[InlineData("10",     new[] { "Digits", "Number" })]
	[InlineData("1.5",    new[] { "Number" })]
	[InlineData("select", new[] { "\"select\"", "Name" })]
	[InlineData("abc",    new[] { "Name" })]
	public void A_kind_names_every_pattern_that_matched(string input, string[] expected)
	{
		var (inventory, scan) = Built(Sql);
		var (kind, _)         = scan(input, 0);

		Assert.Equal(expected.OrderBy(one => one), Patterns(inventory, kind).OrderBy(one => one));
	}

	/// <summary>Where nothing begins, the machine says so rather than guessing.</summary>
	[Fact]
	public void Nothing_where_nothing_begins()
	{
		var (_, scan)   = Built(Sql);
		var (kind, end) = scan("#", 0);

		Assert.Equal(0, kind);
		Assert.Equal(0, end);
	}

	/// <summary>The table written as a UTF-8 literal scans as the array it replaces.</summary>
	/// <remarks>
	/// From C# 11 the cells are spelled as bytes and decoded once, when the class is first
	/// used; below it they are an array initializer. Both are the same table, so every token
	/// of either reads the same kind to the same end.
	/// </remarks>
	[Fact]
	public void A_table_written_as_UTF8_scans_as_the_array_does()
	{
		Assert.Contains("\"u8, ", Emitted(Sql, utf8: true), StringComparison.Ordinal);
		Assert.DoesNotContain("\"u8", Emitted(Sql), StringComparison.Ordinal);

		var (_, array) = Built(Sql);
		var (_, bytes) = Built(Sql, utf8: true);

		foreach (var input in new[] { "select", "selects", "set", "se", "<=", "<", "=", "10", "1.5", "1.", "abc9", "#", "" })
			Assert.Equal(array(input, 0), bytes(input, 0));
	}

	/// <summary>
	/// The lexer writes nothing into an arena, which is the signal the boundary is right.
	/// </summary>
	/// <remarks>
	/// Not an optimization. A lexical machine that needed a way back would mean a pattern had
	/// been admitted that is not a regular language, and the split would be wrong somewhere
	/// upstream of here. It is cheaper to check than any benchmark and it fails loudly.
	/// </remarks>
	[Fact]
	public void The_lexer_writes_no_arena()
	{
		var split = LexicalSplit.Of(
			GrammarNormalizer.Normalize(
				GrammarBinder.Bind(
					GramParser.Parse(
						GramLexer.Tokenize(Sql, DotGram.Language.RoslynCSharpScanner.Instance)).File!)));

		var source = LexerEmitter.Emit(split!.Inventory.Machine!);

		Assert.DoesNotContain("entries", source, StringComparison.Ordinal);
		Assert.DoesNotContain("ParserEntry", source, StringComparison.Ordinal);

		// And the wide sets are fields rather than expressions. Inline they were an
		// allocation per character per test, and the generated lexer came out seventeen times
		// slower than the hand-written one it replaced.
		Assert.DoesNotContain("new char[]", source, StringComparison.Ordinal);
	}

	/// <summary>
	/// "Everything up to a delimiter" is a pattern, though a lookahead is not.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>'"' &amp; (?!'"' &amp; any)* &amp; '"'</c> is how a string literal is written in
	/// half the grammars there are, and <c>"/*" &amp; (?!"*/" &amp; any)* &amp; "*/"</c> is
	/// how a comment is written in all of them. The language is regular — strings in which
	/// the delimiter does not occur — but it is not one a Thompson construction reaches by
	/// following the shape, because the shape is a lookahead.
	/// </para>
	/// <para>
	/// So the idiom is recognized and built as Knuth, Morris and Pratt's automaton with its
	/// accepting state taken out, which is exactly "the delimiter does not occur". A
	/// multi-character delimiter is the case that needs the failure links: after <c>*</c>
	/// and then another <c>*</c>, one <c>*</c> is still matched.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData("/**/",       4)]
	[InlineData("/* a */",    7)]
	[InlineData("/* a * b */", 11)]
	[InlineData("/*a**/",     6)]
	[InlineData("/* a */ b",  7)]
	[InlineData("/* a",       0)]
	public void Everything_up_to_a_delimiter_is_a_pattern(string input, int expected)
	{
		var (_, scan) = Built(
			"""
			trivia = ' '*
			namespace Lexical
			{
				trivia = none
				Comment = "/*" & (?!"*/" & any)* & "*/"
			}
			Start = Lexical.Comment & ';'
			parse Start
			""");

		var (kind, end) = scan(input, 0);

		Assert.Equal(expected, end);
		Assert.Equal(expected > 0, kind != 0);
	}

	/// <summary>
	/// The states are divided into methods, because the JIT reads blocks and not lines.
	/// </summary>
	/// <remarks>
	/// Written as one method, <c>SqlStandard92</c>'s scanner was 26,637 bytes of IL and the
	/// runtime answered <c>Tier-0 switched MinOpts</c>: never optimized, and recompiled worse
	/// rather than better. Divided, no method in the file is compiled that way, and the split
	/// grammar went from losing on two of nine inputs to winning on all eighteen.
	/// </remarks>
	[Fact]
	public void The_states_are_divided_into_methods()
	{
		var split = LexicalSplit.Of(
			GrammarNormalizer.Normalize(
				GrammarBinder.Bind(
					GramParser.Parse(
						GramLexer.Tokenize(Sql, DotGram.Language.RoslynCSharpScanner.Instance)).File!)));

		var machine = split!.Inventory.Machine!;
		var source  = LexerEmitter.Emit(machine);

		// This grammar is small enough for one part; what is asserted is that the division
		// exists and follows the states, not that this scanner needed it.
		Assert.Contains("Lex_DotGram_Part0(", source, StringComparison.Ordinal);

		var parts = Enumerable
			.Range(0, machine.Next.Count)
			.Count(state => source.Contains($"static int Lex_DotGram_Part{state}(", StringComparison.Ordinal));

		Assert.Equal((machine.Next.Count + 95) / 96, parts);
	}

	/// <summary>
	/// A transition is a table row, and the row begins where the state's own alphabet does.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The licence is determinism: each character belongs to exactly one atom and each atom
	/// leads to one state, so no character satisfies two of a state's tests and a cell can be
	/// written once however the ranges are ordered.
	/// </para>
	/// <para>
	/// Asserted on the text, unlike everything else in this file, because the claim is about
	/// the shape of the code and not about what it recognizes — every other test here already
	/// says the machine answers the same. What is checked is the second half of the claim:
	/// that a row is <em>shifted</em> to the state's first character rather than anchored at
	/// zero, which is what gives a machine over Cyrillic the table a machine over ASCII gets.
	/// </para>
	/// </remarks>
	[Fact]
	public void A_transition_is_a_row_shifted_to_where_the_alphabet_is()
	{
		var source = Emitted(
			"""
			trivia = ' '*
			namespace Lexical
			{
				trivia = none
				Word = ['а'..'я'] & ['а'..'я']*
			}
			Start = Lexical.Word & '=' & Lexical.Word & eof
			parse Start
			""");

		Assert.Contains("Lex_DotGram_Cells[(int)row + at]", source, StringComparison.Ordinal);

		// The alphabet is U+0430 to U+044F, so the rows over it hold that and sit nowhere near
		// ASCII. Anchored at zero this grammar would have no usable row at all and every
		// character of every word would take the chain.
		var rows = Rows(source).Where(one => one > 0).ToList();

		Assert.NotEmpty(rows);
		Assert.All(rows, one => Assert.InRange(one, 0x044F - 127, 0x0430));
	}

	/// <summary>And what no budget can hold keeps the chain it had.</summary>
	/// <remarks>
	/// <c>[^ '"']</c> is the top of the plane less one character. A row for that is most of a
	/// plane, so it stays a comparison — and stays correct, since the row beside it answers
	/// -1 for every character it holds and does not lead anywhere.
	/// </remarks>
	[Fact]
	public void But_a_category_is_still_a_comparison()
	{
		var source = Emitted(
			"""
			trivia = ' '*
			namespace Lexical
			{
				trivia = none
				Text = '"' & [^ '"']* & '"'
			}
			Start = Lexical.Text & eof
			parse Start
			""");

		// Asked of the chain alone: the scanner's first loop compares every character with the
		// end of the rows, which says nothing of a category.
		var chain = source[source.IndexOf("static int Lex_DotGram_Part0(", StringComparison.Ordinal)..];

		Assert.Contains("if (c >= ", chain, StringComparison.Ordinal);
	}

	/// <summary>The scanner reads every text as the machine it was written from does.</summary>
	/// <remarks>
	/// <para>
	/// The scanner is two loops. The first reads the characters its states' rows hold, with the
	/// tables in locals and no call inside it; a character no row holds hands the reading on, as
	/// it stands, to the second, which asks the chain. Neither the hand-over nor where it happens
	/// may show: so every text of up to three pieces, from every place in it, is held to a walk of
	/// the automaton itself, which knows nothing of rows, classes, runs or chains.
	/// </para>
	/// <para>
	/// Three machines, for the three ways a row is read: rows at zero indexed by the character,
	/// rows at zero indexed by its class (a table past <c>Roomy</c>, here two hundred and fifty
	/// keywords), and rows that sit where a Cyrillic alphabet is. The pieces are what tells the
	/// paths apart: keywords and their prefixes, a run long enough to be taken as one, characters
	/// inside the run's table and above ASCII, characters past it, and what begins no token.
	/// </para>
	/// <para>
	/// And each with its tables written both ways: as numbers, and in letters that are read into
	/// the same arrays when the class is first used — the rows of the states, what each accepts,
	/// what it runs over and the bits of the sets past ASCII, where a machine is large enough for
	/// that to be the shorter (<c>LexerEmitter.Spelt</c>). The Cyrillic machine is too small, so a
	/// fourth, of sixty Cyrillic keywords, holds the rows that do not begin at zero to it.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData("direct",  false)]
	[InlineData("classes", false)]
	[InlineData("shifted", false)]
	[InlineData("direct",  true)]
	[InlineData("classes", true)]
	[InlineData("shifted", true)]
	[InlineData("windows", false)]
	[InlineData("windows", true)]
	public void The_scanner_reads_what_the_machine_reads(string rows, bool letters)
	{
		// Sixty words of five letters, a different pair at their end each.
		var words = string.Join(" | ", Enumerable.Range(0, 60).Select(static i => $"\"сло{(char)('а' + i % 30)}{(char)('а' + i / 30)}\""));

		var grammar = rows switch
		{
			"direct"  => Mixed(8),
			"classes" => Mixed(250),
			_         =>
				$$"""
				trivia = ' '*
				namespace Lexical
				{
					trivia = none
					Word   = ['а'..'я'] & ['а'..'я' | '0'..'9']*
					Number = ['0'..'9'] & ['0'..'9']*
				}
				Start = ("если" | "ещё"{{(rows == "windows" ? " | " + words : "")}}) & Lexical.Word & '=' & Lexical.Number & eof
				parse Start
				""",
		};

		var machine   = Machine(grammar);
		var source    = LexerEmitter.Emit(machine, utf8: letters);
		var (_, scan) = Built(grammar, utf8: letters);

		Assert.Equal(rows == "classes", source.Contains("Lex_DotGram_Class", StringComparison.Ordinal));
		Assert.Equal(rows is "shifted" or "windows", source.Contains("var at  = c - (int)(row >> 32);", StringComparison.Ordinal));

		// In letters where the machine is large enough, and as numbers everywhere else.
		Assert.Equal(letters && rows != "shifted", source.Contains("_States = Lex_DotGram_Rows(\"", StringComparison.Ordinal));
		Assert.Equal(letters && rows != "shifted", source.Contains("_Accepts = Lex_DotGram_Numbers(\"", StringComparison.Ordinal));
		Assert.Equal(letters && rows != "shifted", source.Contains("_Runs = Lex_DotGram_Bytes(\"", StringComparison.Ordinal));
		Assert.Equal(!letters || rows == "shifted", source.Contains("static readonly long[] Lex_DotGram_States =\r\n", StringComparison.Ordinal));

		string[] pieces = rows == "windows"
			? ["сло", "слоаа", "слоэб", "слояб", "если", "ещё", "я", "9", "=", " ", "w", "é", "\u0100", "#"]
			:
			[
				"w", "wa", "waaqxzvbn", "waaqxzvbnz", "set", "zzzzzzzz", "_", "9", "1.5", ".", "\"", "<", "<=", " ",
				"é", "ÿ", "\u0100", "я", "если", "ещё", "√", "\uD83D\uDE00", "#",
			];

		var texts = new List<string> { "" };

		foreach (var one in pieces)
		{
			texts.Add(one);

			foreach (var two in pieces)
			{
				texts.Add(one + two);

				foreach (var three in pieces)
					texts.Add(one + two + three);
			}
		}

		foreach (var text in texts)
			for (var at = 0; at <= text.Length; at++)
				Assert.Equal(Walked(machine, text, at), scan(text, at));

		// And a place before the text is refused by the text itself, as it was when there was one loop.
		var thrown = Assert.Throws<System.Reflection.TargetInvocationException>(() => scan("w", -1));

		Assert.IsType<IndexOutOfRangeException>(thrown.InnerException);
	}

	/// <summary>Keywords over a Unicode identifier, numbers, an operator and its prefix, and a quoted text.</summary>
	static string Mixed(int words)
	{
		var keywords = new System.Text.StringBuilder("\"set\"");

		// The words of The_scanner_is_divided_by_what_it_costs: long and mostly distinct, so that
		// two hundred and fifty of them are more rows than a direct table holds.
		for (var i = 0; i < words; i++)
		{
			keywords
				.Append(" | \"w")
				.Append((char)('a' + i % 26))
				.Append((char)('a' + i / 26 % 26))
				.Append("qxzvbn\"");
		}

		return
			"wordboundary = [\\p{L} | \\p{Nd} | '_']\n" +
			"trivia = { ' '* }\n" +
			"namespace Lexical\n" +
			"{\n" +
			"\ttrivia = none\n" +
			"\tName   = [\\p{L} | '_'] & [\\p{L} | \\p{Nd} | '_']*\n" +
			"\tDigits = ['0'..'9'] & ['0'..'9']*\n" +
			"\tNumber = Digits & ('.' & Digits)?\n" +
			"\tText   = '\"' & [^ '\"']* & '\"'\n" +
			"}\n" +
			"Word  = " + keywords + "\n" +
			"Start = Word* & Lexical.Name & '<' & \"<=\" & Lexical.Number & Lexical.Text\n" +
			"parse Start\n";
	}

	/// <summary>The longest token of the automaton from a place, by its own table of atoms.</summary>
	static (int Kind, int End) Walked(LexicalAutomaton machine, string text, int at)
	{
		var state = 0;
		var kind  = 0;
		var end   = at;

		for (var p = at; p < text.Length; p++)
		{
			var atom = -1;

			for (var i = 0; i < machine.Atoms.Count && atom < 0; i++)
				if (text[p] >= machine.Atoms[i].From && text[p] <= machine.Atoms[i].To)
					atom = i;

			var next = atom < 0 ? -1 : machine.Next[state][atom];

			if (next < 0)
				break;

			state = next;

			if (machine.Accepts[state] >= 0)
				(kind, end) = (machine.Accepts[state] + 1, p + 1);
		}

		return (kind, end);
	}

	static string Emitted(string grammar, bool utf8 = false)
	{
		return LexerEmitter.Emit(
			LexicalSplit.Of(
				GrammarNormalizer.Normalize(
					GrammarBinder.Bind(
						GramParser.Parse(
							GramLexer.Tokenize(
								grammar, DotGram.Language.RoslynCSharpScanner.Instance)).File!)))!
			.Inventory.Machine!, utf8: utf8);
	}

	/// <summary>The character each state's row begins at.</summary>
	static IReadOnlyList<int> Rows(string source)
	{
		var at   = source.IndexOf("Lex_DotGram_States =", StringComparison.Ordinal);
		var from = source.IndexOf('{', at) + 1;
		var to   = source.IndexOf("};", from, StringComparison.Ordinal);

		return
		[
			.. source[from..to]
				.Split([',', '\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries)
				.Select(one => (int)(long.Parse(one, System.Globalization.CultureInfo.InvariantCulture) >> 32)),
		];
	}

	static string[] Patterns(TerminalInventory inventory, int kind)
	{
		return [.. inventory.Kinds.Single(one => one.Number == kind).Matched.Select(one => one.ToString())];
	}

	/// <summary>The scanner's chain is divided by what it costs, not by how many states.</summary>
	/// <remarks>
	/// <para>
	/// What falls outside a state's own row is answered by a chain of methods, and those
	/// used to be cut every four thousand states. That is not what the JIT counts: a
	/// keyword trie has hundreds of states asking the same question, and each is a
	/// <c>case</c> label whether or not it shares a body. Sixty words added to T-SQL put
	/// the one part at 2,266 blocks with nothing left to divide — the wall a language with
	/// a thousand keywords walks into on its way in (GRAM5003).
	/// </para>
	/// <para>
	/// Here two hundred keywords over a Unicode identifier: every keyword state can be
	/// continued by a letter, which is a set no row holds, so every one of them reaches the
	/// chain. It comes out as several parts and each is a method the JIT will look at.
	/// </para>
	/// </remarks>
	[Fact]
	public void The_scanner_is_divided_by_what_it_costs()
	{
		var words = new System.Text.StringBuilder();

		// Long and mostly distinct, so that the trie is states rather than one shared spine:
		// what the chain costs is a `case` label per state, and a keyword's every prefix is
		// one — each can be continued by a letter, which is the identifier beside it.
		for (var i = 0; i < 250; i++)
		{
			words
				.Append(i == 0 ? "" : " | ")
				.Append('"')
				.Append('w')
				.Append((char)('a' + i % 26))
				.Append((char)('a' + i / 26 % 26))
				.Append("qxzvbn")
				.Append('"');
		}

		var grammar =
			"wordboundary = [\\p{L} | \\p{Nd} | '_']\n" +
			"trivia = { ' '* }\n" +
			"namespace Lexical\n" +
			"{\n" +
			"\ttrivia = none\n" +
			"\tName = [\\p{L} | '_'] & [\\p{L} | \\p{Nd} | '_']*\n" +
			"}\n" +
			"Word  = " + words + "\n" +
			"Start : @string = Word* & t: Lexical.Name => @(t)\n" +
			"parse Start\n";

		var result = GramCompiler.Compile(
			grammar,
			new GramCompilerOptions
			{
				ClassName     = "Grammar",
				CSharpScanner = RoslynCSharpScanner.Instance,
				Lexical       = true,
			});

		EmittedCode.Quiet(result.Diagnostics);

		var text = Assert.Single(result.Sources).Text;

		Assert.Contains("Lex_DotGram_Part0(", text, StringComparison.Ordinal);
		Assert.Contains("Lex_DotGram_Part1(", text, StringComparison.Ordinal);
	}

}
