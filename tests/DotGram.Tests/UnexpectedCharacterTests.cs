using System;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// An "Unexpected character" message writes the quote, the backslash, a tab, CR and LF by C#'s escapes, as
/// an expected set does; a character with no visible form by its code; and any other as itself.
/// </summary>
public sealed class UnexpectedCharacterTests
{
	const string Grammar =
		"""
		trivia = { [' ' | '\n']* }
		parse Unit
		Unit : @bool = Lex.Name & ':' & Lex.Name & ';' & eof => @(true)
		namespace Lex { trivia = none  Name = ['a'..'z' | 'A'..'Z']+ }
		""";

	static readonly Lazy<System.Reflection.Assembly> _lexical = new(Build);

	static System.Reflection.Assembly Build()
	{
		var compiled = GramCompiler.Compile(Grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = true,
		});

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity == GramSeverity.Error);

		return EmittedCode.Compile(compiled.Sources[0].Text);
	}

	static string Refusal(string input, int position)
	{
		var match = EmittedCode.Match(_lexical.Value, "Grammar", "TryParseUnit", input);

		Assert.False(match.IsSuccess);
		Assert.Equal(position, match.Position);

		return match.Error!;
	}

	[Theory]
	[InlineData("'",            @"'\''")]
	[InlineData("\\",           @"'\\'")]
	[InlineData("\t",           @"'\t'")]
	[InlineData("\r",           @"'\r'")]
	[InlineData("\u0001",       @"'\u0001'")]
	[InlineData("\u007F",       @"'\u007F'")]
	[InlineData("\u00A0",       @"'\u00A0'")]
	[InlineData("\u00AD",       @"'\u00AD'")]
	[InlineData("\u200B",       @"'\u200B'")]
	[InlineData("\u2028",       @"'\u2028'")]
	[InlineData("\u2029",       @"'\u2029'")]
	[InlineData("\"",           "'\"'")]
	[InlineData("~",            "'~'")]
	[InlineData("é",            "'é'")]
	[InlineData("\uD83D\uDE00", "'\uD83D\uDE00'")]
	public void A_token_stop_quotes_the_character(string character, string quoted)
	{
		Assert.Equal($"Unexpected character {quoted}.", Refusal("X : A" + character + "b;", 5));
	}

	/// <summary>Not theory data: a lone surrogate does not survive the test runner's serialization.</summary>
	[Fact]
	public void A_lone_surrogate_is_said_by_its_code()
	{
		Assert.Equal(@"Unexpected character '\uD800'.", Refusal("X : A\uD800b;", 5));
		Assert.Equal(@"Unexpected character '\uDC00'.", Refusal("X : A\uDC00b;", 5));
		Assert.Equal(@"Unexpected character '\uD800'.", Refusal("X : A\uD800\uD800b;", 5));

		var diagnostic = Assert.Single(GramLexer.Tokenize("A \uD800 B").Diagnostics);

		Assert.Equal((@"Unexpected character '\uD800'.", 1), (diagnostic.Message, diagnostic.Length));
	}

	[Theory]
	[InlineData('\n', @"'\n'")]
	[InlineData('\r', @"'\r'")]
	[InlineData('\t', @"'\t'")]
	[InlineData('\'', @"'\''")]
	[InlineData('\\', @"'\\'")]
	[InlineData('"',  "'\"'")]
	[InlineData('a',  "'a'")]
	[InlineData('é',  "'é'")]
	public void An_expected_set_quotes_as_before(char character, string quoted)
	{
		Assert.Equal(quoted, CharRange.Quote(character));
	}

	/// <summary>A newline reaches a message only where it is not trivia.</summary>
	[Fact]
	public void A_newline_that_is_not_trivia_is_said_by_its_escape()
	{
		var compiled = GramCompiler.Compile(Grammar.Replace(@" | '\n'", ""), new GramCompilerOptions
		{
			ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = true,
		});

		Assert.DoesNotContain(compiled.Diagnostics, one => one.Severity == GramSeverity.Error);

		var match = EmittedCode.Match(
			EmittedCode.Compile(compiled.Sources[0].Text), "Grammar", "TryParseUnit", "X : A\nb;");

		Assert.Equal(@"Unexpected character '\n'.", match.Error);
	}

	/// <summary>Every code unit: what a generated parser says and what the compiler's helper says.</summary>
	[Fact]
	public void The_generated_message_is_the_helpers_for_every_character()
	{
		for (var value = 0; value <= char.MaxValue; value++)
		{
			var character = (char)value;

			// A letter is a token and so is ':' or ';'; a space or a newline is trivia.
			if (char.IsAsciiLetter(character) || character is ' ' or '\n' or ':' or ';')
				continue;

			var match = EmittedCode.Match(_lexical.Value, "Grammar", "TryParseUnit", "X : A" + character);

			Assert.Equal($"Unexpected character '{CharacterText.Shown(character.ToString(), 0)}'.", match.Error);
		}
	}

	[Theory]
	[InlineData("`",            "'`'")]
	[InlineData("\u0001",       @"'\u0001'")]
	[InlineData("\u200B",       @"'\u200B'")]
	[InlineData("\uD83D\uDE00", "'\uD83D\uDE00'")]
	public void The_grammar_lexer_quotes_the_character(string character, string quoted)
	{
		var diagnostic = Assert.Single(GramLexer.Tokenize("A " + character + " B").Diagnostics);

		Assert.Equal(
			(GramLexer.UnexpectedCharacter, $"Unexpected character {quoted}.", 2, character.Length),
			(diagnostic.Id, diagnostic.Message, diagnostic.Position, diagnostic.Length));
	}
}
