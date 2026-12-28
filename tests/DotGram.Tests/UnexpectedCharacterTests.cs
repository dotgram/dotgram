using System;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// An "Unexpected character" message quotes the character as an expected set does: by C#'s escapes for the
/// quote, the backslash, a tab, CR and LF, by its code where it has no visible form, and as itself
/// otherwise.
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
	[InlineData("\uD800",       @"'\uD800'")]
	[InlineData("\uDC00",       @"'\uDC00'")]
	[InlineData("\uD800\uD800", @"'\uD800'")]
	[InlineData("\"",           "'\"'")]
	[InlineData("~",            "'~'")]
	[InlineData("é",            "'é'")]
	[InlineData("\uD83D\uDE00", "'\uD83D\uDE00'")]
	public void A_token_stop_quotes_the_character(string character, string quoted)
	{
		Assert.Equal($"Unexpected character {quoted}.", Refusal("X : A" + character + "b;", 5));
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

	[Theory]
	[InlineData("`",            "'`'")]
	[InlineData("\u0001",       @"'\u0001'")]
	[InlineData("\u200B",       @"'\u200B'")]
	[InlineData("\uD800",       @"'\uD800'")]
	[InlineData("\uD83D\uDE00", "'\uD83D\uDE00'")]
	public void The_grammar_lexer_quotes_the_character(string character, string quoted)
	{
		var diagnostic = Assert.Single(GramLexer.Tokenize("A " + character + " B").Diagnostics);

		Assert.Equal(
			(GramLexer.UnexpectedCharacter, $"Unexpected character {quoted}.", 2, character.Length),
			(diagnostic.Id, diagnostic.Message, diagnostic.Position, diagnostic.Length));
	}
}
