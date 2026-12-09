using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Emit;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What stands between two tokens is stepped over by the tokenizer itself where it is blanks, and the
/// texts it reads are the ones it read when the trivia's scanner was asked before every token.
/// </summary>
/// <remarks>
/// <para>
/// The tokenizer asked the trivia's scanner before every token: a call, and every alternative of the
/// trivia tried in turn, to learn that nothing stood there or that one space did. It now steps over
/// the blanks itself and asks the scanner only where something else the trivia begins with stands, or
/// a character past ASCII (<c>CSharpEmitter.Between</c>). Which characters are blanks is read off the
/// trivia's shape, and a shape it does not know has none.
/// </para>
/// <para>
/// Two things are held. What the tokenizer is told of each shape, word for word, since that is what is
/// written into it. And that it changes no reading: every text of up to three pieces is read by the
/// grammar cut into tokens and by the same grammar read over characters, which has no tokenizer, and
/// the two take the same texts. The grammar is words, each with a <c>;</c> after it or without, so a
/// text is taken exactly where all that stands between those is trivia: a blank stepped over that the
/// trivia would not have read, or a comment not asked for, is a text one of them takes and the other
/// refuses. The pieces are words, blanks of every kind, comments closed and not, what only looks like
/// one, a blank the trivia of one shape reads together with what follows it, and blanks past ASCII.
/// </para>
/// </remarks>
public sealed class BetweenTokensTests
{
	const string Blank    = "(ahead >= '\\t' && ahead <= '\\n') || ahead == '\\r' || ahead == ' '";
	const string Comments = "ahead == '-' || ahead == '/'";

	/// <summary>
	/// The trivia, the rules it names, what the tokenizer is told of it — its blanks, and what else it is asked at —
	/// and whether a grammar with that trivia is cut into tokens at all.
	/// </summary>
	public static TheoryData<string, string, string?, string?, bool> Shapes => new()
	{
		// Turns of a choice with a run of blanks in it.
		{
			"{ (Lexical.Blank | Std.LineComment(\"--\") | Std.Nested(\"/*\", \"*/\"))* }",
			"Blank = [' ' | '\\t' | '\\n' | '\\r']+",
			Blank, Comments, true
		},

		// The run holds blanks past ASCII: those are the scanner's, in the middle of a stretch as anywhere.
		{
			"{ (Lexical.Blank | Std.LineComment(\"--\") | Std.Nested(\"/*\", \"*/\"))* }",
			"Blank = [' ' | '\\t' | '\\n' | '\\r' | '\\u00A0' | '\\u2000'..'\\u200A']+",
			Blank, Comments, true
		},

		// An optional rule of turns, the blank one character a turn.
		{
			"{ Lexical.Separator? }",
			"Separator = (Comment | White)+\n\tComment = Std.LineComment(\"--\") | Std.Nested(\"/*\", \"*/\")\n\tWhite = [' ' | '\\t' | '\\n' | '\\r']",
			Blank, Comments, true
		},

		// Nothing but blanks, each written as itself.
		{ "{ (' ' | '\\t' | '\\r' | '\\n')* }", "", Blank, null, true },

		// Two sets, one of them a run.
		{ "{ (' ' | '\\t'+ | Std.LineComment(\"--\"))* }", "", "ahead == '\\t' || ahead == ' '", "ahead == '-'", true },

		// Not turns of a choice: nothing is known to be a blank, and the scanner is asked wherever the trivia may begin.
		{ "{ ' '* & Std.LineComment(\"--\")? }", "", null, "ahead == ' ' || ahead == '-'", true },

		// A blank its alternative reads together with what follows it is no blank: stepped over alone, the `;` would be left.
		{ "{ (Std.LineComment(\"--\") | ' '+ & ';'?)* }", "", null, "ahead == ' ' || ahead == '-'", true },

		// Nor is one that is read only two at a time: stepped over, a single one would be gone.
		{ "{ (' '{2,} | Std.LineComment(\"--\"))* }", "", null, "ahead == ' ' || ahead == '-'", true },

		// Nor one of a set that holds what a comment begins with: a run of it reads on over where the comment would begin.
		// No scanner reads such a trivia, so no tokenizer is written for it; what it would be told is held all the same.
		{ "{ (Std.LineComment(\"--\") | [' ' | '-']+)* }", "", null, "ahead == ' ' || ahead == '-'", false },
	};

	[Theory]
	[MemberData(nameof(Shapes))]
	public void The_texts_read_are_the_ones_read_over_characters(string trivia, string named, string? blanks, string? asks, bool lexed)
	{
		var grammar =
			"trivia = " + trivia + "\n" +
			"namespace Lexical\n" +
			"{\n" +
			"\ttrivia = none\n" +
			"\tWord = ['a'..'z'] & ['a'..'z' | '0'..'9']*\n" +
			"\t" + named + "\n" +
			"}\n" +
			// A turn that is a sequence, so that its turns are spaced over characters as tokens always are.
			"Start = (Lexical.Word & ';'?)*\n" +
			"parse Start\n";

		// Read as the compiler reads it, with the library the comments are written in.
		var parsed = GramCompiler.Read(grammar, RoslynCSharpScanner.Instance);
		var model  = GrammarBinder.Bind(parsed.File, PermissiveSymbolResolver.Instance, grammar.Length);
		var split  = LexicalSplit.Of(GrammarNormalizer.Normalize(model, PermissiveSymbolResolver.Instance, RoslynCSharpScanner.Instance, settle: true));

		Assert.NotNull(split);
		Assert.Equal((blanks, asks), CSharpEmitter.Between(split.Source, split.Trivia[0]));

		var cut = Compiled(grammar, lexical: true);

		Assert.Equal(lexed, cut.Contains("Tokenize_DotGram(", StringComparison.Ordinal));

		if (!lexed)
			return;

		// What it was told is what is written, and the scanner is still asked where it has to be.
		if (blanks is not null)
			Assert.Contains("if (" + blanks + ")", cut, StringComparison.Ordinal);

		Assert.Contains("if (ahead >= 128" + (asks is null ? ")" : " || " + asks + ")"), cut, StringComparison.Ordinal);
		Assert.Contains("var skipped = ScanSeam_DotGram_trivia(text, p", cut, StringComparison.Ordinal);

		var over = Compiled(grammar, lexical: false);

		Assert.DoesNotContain("Tokenize_DotGram(", over, StringComparison.Ordinal);

		var tokens     = Reads(cut);
		var characters = Reads(over);

		string[] pieces =
		[
			"a", "b1", " ", "  ", "\t", "\n", "\r\n", ";", " ;", "-", "- ", "--c\n", "--c", "/", "/*d*/", "/*", "/*/*e*/",
			"*/", "\u00A0", "\u2003", "#",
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

		var taken = 0;

		foreach (var text in texts)
		{
			var expected = characters(text);

			Assert.True(expected == tokens(text), $"'{text}' is {(expected ? "taken" : "refused")} over characters and not over tokens");

			if (expected)
				taken++;
		}

		// Both ways are there to be told apart: texts taken, and texts refused.
		Assert.InRange(taken, 100, texts.Count - 100);
	}

	static string Compiled(string grammar, bool lexical)
	{
		var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = lexical,
		});

		Assert.DoesNotContain(compiled.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return compiled.Sources[0].Text;
	}

	/// <summary>Whether the parser a source compiles to takes a text.</summary>
	static Func<string, bool> Reads(string source)
	{
		var method  = EmittedCode.Compile(source).GetType("Grammar")!.GetMethod("TryParseStart", [typeof(string)])!;
		var success = method.ReturnType.GetProperty("IsSuccess")!;

		return text => (bool)success.GetValue(method.Invoke(null, [text]))!;
	}
}
