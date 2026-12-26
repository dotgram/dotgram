using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Examples.Languages;
using DotGram.Grammar;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A grammar's <c>#pragma warning</c> lines (docs/syntax.md §1.1): what the lexer reads of them, which
/// diagnostics each covers, and what it says of a line it cannot obey.
/// </summary>
/// <remarks>
/// <c>GRAM4018</c>, a rule nothing reaches, is the warning most of these silence: it is placed at the
/// rule, and one more unreached rule is one more of it, so which rules a line covers is which
/// warnings are left.
/// </remarks>
public sealed class GramPragmaTests
{
	// ── What the lexer reads ─────────────────────────────────────────────────────

	[Theory]
	[InlineData("#pragma warning disable GRAM4018",                         "#pragma warning disable GRAM4018 at [0..32)")]
	[InlineData("#pragma warning restore GRAM4018",                         "#pragma warning restore GRAM4018 at [0..32)")]
	[InlineData("#pragma warning disable once GRAM4018",                    "#pragma warning disable once GRAM4018 at [0..37)")]
	[InlineData("#pragma warning disable GRAM4018, GRAM4052",               "#pragma warning disable GRAM4018, GRAM4052 at [0..42)")]
	[InlineData("#pragma  warning\tdisable GRAM4018 ,GRAM4052   ",          "#pragma warning disable GRAM4018, GRAM4052 at [0..43)")]
	[InlineData("#pragma warning disable",                                  "#pragma warning disable at [0..23)")]
	[InlineData("#pragma warning disable once",                             "#pragma warning disable once at [0..28)")]
	[InlineData("#pragma warning disable GRAM4018 // the reason",           "#pragma warning disable GRAM4018 at [0..32)")]
	[InlineData("#pragma warning disable GRAM4018 /* the */ /* reason */ // and more", "#pragma warning disable GRAM4018 at [0..32)")]
	[InlineData("#pragma warning restore onceA",                            "#pragma warning restore onceA at [0..29)")]
	[InlineData("  \t#pragma warning restore GRAM4018",                     "#pragma warning restore GRAM4018 at [3..35)")]
	public void A_pragma_line_is_read_beside_the_tokens(string line, string read)
	{
		var tokens = GramLexer.Tokenize(line + "\nR = 'a'\n", RoslynCSharpScanner.Instance);

		Assert.Empty(tokens.Diagnostics);
		Assert.Equal(read, Assert.Single(tokens.Pragmas).ToString());
		Assert.Equal("Identifier \"R\"", tokens.Tokens[0].ToString());
	}

	[Theory]
	[InlineData("#pragma region",                              "'#pragma region'")]
	[InlineData("#pragma warn disable GRAM4018",               "'#pragma warn'")]
	[InlineData("#pragma warning",                             "says nothing")]
	[InlineData("#pragma warning enable GRAM4018",             "'#pragma warning enable'")]
	[InlineData("#pragma warning error GRAM4018",              "'#pragma warning error'")]
	[InlineData("#pragma warning disbale GRAM4018",            "'#pragma warning disbale'")]
	[InlineData("#pragma warning restore once GRAM4018",       "'once' goes with 'disable' alone")]
	[InlineData("#pragma warning disable GRAM4018,",           "A ',' in a #pragma is followed by another identifier")]
	[InlineData("#pragma warning disable GRAM4018, , GRAM4052", "A ',' in a #pragma is followed by another identifier")]
	[InlineData("#pragma warning disable 4018",                "'4018' is not an identifier")]
	[InlineData("#pragma warning disable GRAM4018 R = 'b'",    "'R = 'b'' stands after the identifiers")]
	[InlineData("#pragma warning disable GRAM4018; // why",    "'; // why' stands after the identifiers")]
	[InlineData("#pragma warning disable GRAM4018 /* why */ B = 'y'", "'B = 'y'' stands after the comment")]
	[InlineData("#pragma warning disable GRAM4018 /* the\nreason */", "A block comment after a #pragma closes on its line")]
	[InlineData("Q = 'b' #pragma warning disable GRAM4018",    "A #pragma stands at the start of its line")]
	[InlineData("/* */ #pragma warning disable GRAM4018",      "A #pragma stands at the start of its line")]
	public void A_malformed_line_is_refused_whole(string line, string said)
	{
		var compiled = Compile(line + "\nR = 'a'\nparse R\n");
		var refused  = Assert.Single(compiled.Diagnostics, static one => one.Severity == GramSeverity.Error);

		Assert.Equal(GramLexer.MalformedPragma, refused.Id);
		Assert.Contains(said, refused.Message, StringComparison.Ordinal);
		Assert.Contains("docs/syntax.md §1.1", refused.Message, StringComparison.Ordinal);
		Assert.Equal(line.IndexOf("#pragma", StringComparison.Ordinal), refused.Position);
	}

	/// <summary>
	/// <c>#pragma</c> right after <c>#</c> is also how a count names the length of a text bound to
	/// <c>$pragma</c>, and stays that wherever no word follows it on its line: at the start of a line too.
	/// </summary>
	[Theory]
	[InlineData("R = $pragma: 'x'+ & '-' & 'y'{#pragma}\nparse R\n")]
	[InlineData("R = $pragma: 'x'+ & '-' & 'y'{ #pragma }\nparse R\n")]
	[InlineData("R = $pragma: 'x'+ & '-' & 'y'{\n  #pragma }\nparse R\n")]
	[InlineData("R = $pragma: 'x'+ & '-' & 'y'{\n#pragma\n}\nparse R\n")]
	[InlineData("R = $pragma: 'x'+ & '-' & 'y'{\r\n#pragma\t}\r\nparse R\r\n")]
	public void A_length_named_pragma_is_still_a_length(string grammar)
	{
		var compiled = Compile(grammar);

		Assert.DoesNotContain(compiled.Diagnostics, static one => one.Severity == GramSeverity.Error);
	}

	/// <summary>What a block comment, a string or a host fragment holds is theirs, a line beginning with <c>#pragma</c> included.</summary>
	[Theory]
	[InlineData("/*\n#pragma warning disable GRAM4018\n*/\n")]
	[InlineData("V : @string = 'v' => @(\"a\" +\n#pragma warning disable GRAM4018\n\"b\")\nparse V\n")]
	public void A_line_inside_a_comment_or_a_fragment_is_no_directive(string before)
	{
		var compiled = Compile(before + "R = 'a'\nSpare = 'x'\nparse R\n");

		Assert.Empty(GramLexer.Tokenize(before, RoslynCSharpScanner.Instance).Pragmas);
		Assert.Equal(["Spare"], Unreached(compiled));
	}

	// ── What a line covers ───────────────────────────────────────────────────────

	const string Rules = "R = 'a'\nparse R\n";

	[Fact]
	public void Nothing_is_silenced_without_a_line()
	{
		Assert.Equal(["A", "B", "C"], Unreached(Compile(Rules + "A = 'x'\nB = 'y'\nC = 'z'\n")));
	}

	[Fact]
	public void A_disable_covers_up_to_its_restore()
	{
		var compiled = Compile(
			Rules + "A = 'x'\n#pragma warning disable GRAM4018 // kept for later\nB = 'y'\nC = 'z'\n#pragma warning restore GRAM4018\nD = 'w'\n");

		Assert.Equal(["A", "D"], Unreached(compiled));
		Assert.Equal(["B", "C"], Silenced(compiled));
	}

	[Fact]
	public void A_disable_with_no_restore_covers_the_rest_of_the_text()
	{
		Assert.Equal(["A"], Unreached(Compile(Rules + "A = 'x'\n#pragma warning disable GRAM4018\nB = 'y'\nC = 'z'\n")));
	}

	[Fact]
	public void A_disable_above_the_first_declaration_covers_the_text_from_its_start()
	{
		Assert.Empty(Unreached(Compile("// a header\n#pragma warning disable GRAM4018\n" + Rules + "A = 'x'\nB = 'y'\n")));
	}

	[Fact]
	public void A_disable_once_covers_the_rule_after_it_and_no_more()
	{
		var compiled = Compile(Rules + "A = 'x'\n#pragma warning disable once GRAM4018 // the next version reads it\nB = 'y'\n  | \"yy\"\nC = 'z'\n");

		Assert.Equal(["A", "C"], Unreached(compiled));
		Assert.Equal(["B"], Silenced(compiled));
		Assert.DoesNotContain(compiled.Diagnostics, static one => one.Id == GramSuppressions.CannotAct);
	}

	[Fact]
	public void A_disable_once_inside_a_namespace_covers_the_rule_after_it()
	{
		var compiled = Compile(Rules + "namespace N\n{\n\tA = 'x'\n#pragma warning disable once GRAM4018\n\tB = 'y'\n\tC = 'z'\n}\n");

		Assert.Equal(["A", "C"], Unreached(compiled));
	}

	[Theory]
	[InlineData("#pragma warning disable once GRAM4018\nparse A\nA = 'x'\nB = 'y'\n",           "a publication follows it here")]
	[InlineData("#pragma warning disable once GRAM4018\nnamespace N\n{\n\tA = 'x'\n}\nB = 'y'\n", "a namespace block follows it here")]
	[InlineData("B = 'y'\n#pragma warning disable once GRAM4018\n",                             "no rule follows it here")]
	[InlineData("A = 'x'\n#pragma warning disable once GRAM4018\n  | 'y'\nB = 'z'\nC = 'w'\n",     "it stands inside rule 'A'")]
	public void A_disable_once_before_anything_but_a_rule_covers_nothing_and_says_so(string text, string said)
	{
		var compiled = Compile(Rules + text);
		var told     = Assert.Single(compiled.Diagnostics, static one => one.Id == GramSuppressions.CannotAct);

		Assert.Equal(GramSeverity.Warning, told.Severity);
		Assert.Contains(said, told.Message, StringComparison.Ordinal);
		Assert.Empty(Silenced(compiled));
	}

	[Fact]
	public void Regions_of_two_identifiers_overlap_and_end_apart()
	{
		const string Text =
			Rules +
			"#pragma warning disable GRAM4018\n" +
			"A = 'x'\n" +
			"#pragma warning disable GRAM4052\n" +
			"B = ('b'+)* & 'c'\n" +
			"#pragma warning restore GRAM4018\n" +
			"C = ('c'+)* & 'd'\n" +
			"E = 'v'\n" +
			"#pragma warning restore GRAM4052\n" +
			"D = ('d'+)* & 'e'\n" +
			"parse B\nparse C\nparse D\n";

		var compiled = Compile(Text);

		Assert.Equal(["E"], Unreached(compiled));
		Assert.Equal(["A"], Silenced(compiled));
		Assert.Equal(["D"], RulesOf(Text, compiled, "GRAM4052", silenced: false));
		Assert.Equal(["B", "C"], RulesOf(Text, compiled, "GRAM4052", silenced: true));
	}

	/// <summary>
	/// As in C#, the last line that names an identifier, or names none, decides: a second <c>disable</c>
	/// nests nothing, one <c>restore</c> ends both, and a line with no identifiers is about them all.
	/// </summary>
	[Fact]
	public void The_last_line_that_names_an_identifier_decides()
	{
		var compiled = Compile(
			Rules +
			"#pragma warning disable GRAM4018\n" +
			"A = 'x'\n" +
			"#pragma warning disable GRAM4018\n" +
			"B = 'y'\n" +
			"#pragma warning restore GRAM4018\n" +
			"C = 'z'\n" +
			"#pragma warning disable\n" +
			"D = 'w'\n" +
			"#pragma warning restore GRAM4052\n" +
			"E = 'v'\n" +
			"#pragma warning restore\n" +
			"F = 'u'\n");

		Assert.Equal(["C", "F"], Unreached(compiled));
	}

	/// <summary>
	/// A diagnostic is covered by where it is placed: a line between two alternatives covers what is placed after it, and
	/// not a warning about the rule placed at its name, above the line.
	/// </summary>
	[Fact]
	public void A_line_between_alternatives_covers_what_is_placed_after_it()
	{
		var compiled = Compile(Rules + "A = 'x'\n#pragma warning disable GRAM4018\n  | 'y'\nB = 'z'\n");

		Assert.Equal(["A"], Unreached(compiled));
		Assert.Equal(["B"], Silenced(compiled));
	}

	// ── What a line cannot do ────────────────────────────────────────────────────

	[Theory]
	[InlineData("GRAM9999", "is not an identifier this generator reports")]
	[InlineData("gram4018", "is not an identifier this generator reports")]
	[InlineData("CS0168",   "is not an identifier this generator reports")]
	[InlineData("GRAM0002", "is reported on the class that hosts the grammar")]
	[InlineData("GRAM3002", "is an error, and a #pragma silences no error")]
	public void An_identifier_a_line_can_do_nothing_for_is_warned_of_where_it_is_written(string id, string said)
	{
		var text     = $"#pragma warning disable GRAM4018, {id} // why\n" + Rules;
		var compiled = Compile(text);
		var told     = Assert.Single(compiled.Diagnostics, static one => one.Id == GramSuppressions.CannotAct);

		Assert.Equal(GramSeverity.Warning, told.Severity);
		Assert.Contains(said, told.Message, StringComparison.Ordinal);
		Assert.Equal(text.IndexOf(id, StringComparison.Ordinal), told.Position);
		Assert.Equal(id.Length, told.Length);
		Assert.False(told.Suppressed);
	}

	/// <summary>An identifier reported as an information or as an error is named: its information is covered, its errors never.</summary>
	[Fact]
	public void An_identifier_that_is_also_an_error_is_named_without_a_word()
	{
		Assert.DoesNotContain(
			Compile("#pragma warning disable GRAM5021\n" + Rules).Diagnostics,
			static one => one.Id == GramSuppressions.CannotAct);
	}

	[Fact]
	public void An_error_is_not_silenced()
	{
		var compiled = Compile("#pragma warning disable\n#pragma warning disable GRAM3002\nR = 'a' & Missing\nparse R\n");
		var error    = Assert.Single(compiled.Diagnostics, static one => one.Id == "GRAM3002");

		Assert.False(error.Suppressed);
		Assert.True(compiled.HasErrors);
	}

	/// <summary>The warning a line is told about can itself be silenced by a line before it, as any warning can.</summary>
	[Fact]
	public void The_warning_about_a_line_is_silenced_as_any()
	{
		var told = Assert.Single(
			Compile("#pragma warning disable GRAM4076\n" + Rules + "#pragma warning disable GRAM9999\n").Diagnostics,
			static one => one.Id == GramSuppressions.CannotAct);

		Assert.True(told.Suppressed);
	}

	// ── Whose text ───────────────────────────────────────────────────────────────

	/// <summary>
	/// A line covers the text it stands in: a <c>disable</c> the author's text leaves open ends where that
	/// text does, and a grammar joined after it is not covered by it — nor is the author's by one of the
	/// joined grammar's.
	/// </summary>
	[Fact]
	public void A_line_covers_its_own_text_alone()
	{
		const string Own    = "R = 'a'\n#pragma warning disable GRAM4018\nA = 'x'\n";
		const string Joined = "B = 'y'\n#pragma warning disable GRAM4052\nC = 'z'\n";

		var text   = Own + Joined;
		var parsed = GramCompiler.Read(text, RoslynCSharpScanner.Instance, own: Own.Length);

		Assert.Equal(2, parsed.Pragmas.Count);
		Assert.Equal(new DotGram.Grammar.Parsing.Location(0, Own.Length), parsed.Pragmas[0].Text);
		Assert.Equal(Own.Length, parsed.Pragmas[1].Text.Position);

		var marked = GramSuppressions.Apply(
			[
				At("GRAM4018", text.IndexOf("A =", StringComparison.Ordinal)),
				At("GRAM4018", text.IndexOf("B =", StringComparison.Ordinal)),
				At("GRAM4052", text.IndexOf("C =", StringComparison.Ordinal)),
				At("GRAM4052", text.IndexOf("R =", StringComparison.Ordinal)),
			],
			parsed);

		Assert.Equal([true, false, true, false], marked.Select(static one => one.Suppressed));

		static GramDiagnostic At(string id, int position)
		{
			return new GramDiagnostic(id, "said", position, 1, GramSeverity.Warning);
		}
	}

	// ── What the build is handed ─────────────────────────────────────────────────

	/// <summary>
	/// The build is handed what a line covers as a suppressed diagnostic, placed where it stands in the
	/// grammar: Roslyn then shows it nowhere and fails no build over it, and a SARIF log lists it as
	/// suppressed in source. What no line covers is handed as it always was.
	/// </summary>
	[Fact]
	public void The_build_is_handed_a_silenced_diagnostic_as_suppressed_in_a_grammar_file()
	{
		const string Grammar = Rules + "A = 'x'\n#pragma warning disable once GRAM4018 // why\nB = 'y'\n";

		var run = GeneratorDriverTests.RunGenerator(
			"[DotGram.Gram] public static partial class Numbers;", ("/proj/Numbers.gram", Grammar));

		var reported = run.Diagnostics.Where(static one => one.Id == "GRAM4018").OrderBy(static one => one.Location.SourceSpan.Start).ToList();

		Assert.Equal([false, true], reported.Select(static one => one.IsSuppressed));
		Assert.All(reported, static one => Assert.Equal("/proj/Numbers.gram", one.Location.GetLineSpan().Path));
		Assert.Equal(Grammar.IndexOf("B =", StringComparison.Ordinal), reported[1].Location.SourceSpan.Start);
		Assert.Equal(DiagnosticSeverity.Warning, reported[1].Severity);
		Assert.Contains("'B'", reported[1].GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
		Assert.NotEmpty(run.Results.Single().GeneratedSources);
	}

	[Fact]
	public void The_build_is_handed_a_silenced_diagnostic_as_suppressed_in_an_attribute()
	{
		const string Host =
			"[DotGram.Gram(\"\"\"\n" +
			"\tR = 'a'\n" +
			"\tA = 'x'\n" +
			"\t#pragma warning disable GRAM4018\n" +
			"\tB = 'y'\n" +
			"\tparse R\n" +
			"\t\"\"\")]\n" +
			"public static partial class Numbers;\n";

		var reported = GeneratorDriverTests.RunGenerator(Host).Diagnostics
			.Where(static one => one.Id == "GRAM4018")
			.OrderBy(static one => one.Location.SourceSpan.Start)
			.ToList();

		Assert.Equal([false, true], reported.Select(static one => one.IsSuppressed));
		Assert.Equal(Host.IndexOf("A =", StringComparison.Ordinal), reported[0].Location.SourceSpan.Start);
		Assert.Equal(Host.IndexOf("B =", StringComparison.Ordinal), reported[1].Location.SourceSpan.Start);
	}

	// ── The self-hosted grammar ──────────────────────────────────────────────────

	/// <summary>The grammar of the notation written in itself reads the same lines and refuses the same ones.</summary>
	[Theory]
	[InlineData("#pragma warning disable GRAM4018\nR = 'a'\n", true)]
	[InlineData("  #pragma warning disable GRAM4018, GRAM4052 // why\nR = 'a'\n", true)]
	[InlineData("R = 'a'\n#pragma warning disable once GRAM4018\nS = 'b'\n", true)]
	[InlineData("R = 'a'\n#pragma warning disable\nS = 'b'\n#pragma warning restore\n", true)]
	[InlineData("R = 'a'\n#pragma warning disable GRAM4018 /* why */\n  | 'b'\n", true)]
	[InlineData("// head\r\n#pragma warning restore GRAM4018\r\nR = 'a'\r\n", true)]
	[InlineData("R = $pragma: 'x'+ & 'y'{#pragma}\n", true)]
	[InlineData("R = $pragma: 'x'+ & 'y'{\n  #pragma }\n", true)]
	[InlineData("R = ['a'\n#pragma warning disable GRAM4018\n  | 'b']\n", true)]
	[InlineData("R = $pragma: 'x'+ & 'y'{\n#pragma\n}\n", true)]
	[InlineData("R = 'a'\n#pragma warning disable GRAM4018 /* why */ // and why\nS = 'b'\n", true)]
	[InlineData("R = 'a'\n#pragma warning restore onceA\nS = 'b'\n", true)]
	[InlineData("R = 'a'\n#pragma warning disable onceA\nS = 'b'\n", true)]
	[InlineData("R = 'a'\n#pragma warning disable GRAM4018 /* why */ S = 'b'\n", false)]
	[InlineData("R = 'a'\n#pragma warning disable GRAM4018 /* the\nreason */\nS = 'b'\n", false)]
	[InlineData("#pragma warning enable GRAM4018\nR = 'a'\n", false)]
	[InlineData("#pragma warn disable GRAM4018\nR = 'a'\n", false)]
	[InlineData("#pragma warning restore once GRAM4018\nR = 'a'\n", false)]
	[InlineData("#pragma warning disable GRAM4018,\nR = 'a'\n", false)]
	[InlineData("#pragma warning disable GRAM4018 R = 'a'\n", false)]
	[InlineData("R = 'a' #pragma warning disable GRAM4018\n", false)]
	public void Both_implementations_agree_on_a_pragma(string text, bool accepted)
	{
		var handed    = GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance));
		var generated = GramGrammar.TryParseFile(text);

		Assert.True(!handed.HasErrors == accepted, $"{text}: the hand-written parser says {(handed.HasErrors ? "no" : "yes")}.");
		Assert.True(generated.IsSuccess == accepted, $"{text}: the generated parser says {(generated.IsSuccess ? "yes" : "no")}.");
	}

	// ── Helpers ──────────────────────────────────────────────────────────────────

	/// <summary>The rule each diagnostic of <paramref name="id"/> is placed in: the last one declared at the start of a line before it.</summary>
	static IReadOnlyList<string> RulesOf(string text, GramCompilation compiled, string id, bool silenced)
	{
		return compiled.Diagnostics
			.Where(one => one.Id == id && one.Suppressed == silenced)
			.OrderBy(static one => one.Position)
			.Select(one => text.Substring(text.LastIndexOf('\n', Math.Max(0, one.Position - 1)) + 1).Split(' ')[0])
			.ToList();
	}

	static GramCompilation Compile(string grammar)
	{
		return GramCompiler.Compile(grammar, new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance });
	}

	/// <summary>The rules a GRAM4018 is shown for, in order.</summary>
	static IReadOnlyList<string> Unreached(GramCompilation compiled)
	{
		return Placed(compiled, "GRAM4018", silenced: false);
	}

	/// <summary>The rules a GRAM4018 is reported for and silenced.</summary>
	static IReadOnlyList<string> Silenced(GramCompilation compiled)
	{
		return Placed(compiled, "GRAM4018", silenced: true);
	}

	/// <summary>The rule each diagnostic of <paramref name="id"/> names in its message, first word in quotes.</summary>
	static IReadOnlyList<string> Placed(GramCompilation compiled, string id, bool silenced)
	{
		return compiled.Diagnostics
			.Where(one => one.Id == id && one.Suppressed == silenced)
			.OrderBy(static one => one.Position)
			.Select(static one => one.Message.Split('\'')[1])
			.ToList();
	}
}
