using System;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule that reads <c>eof</c> and is scanned as a value scan generates code that compiles whichever
/// way it is reached: from the trivia, from inside a terminal, from both, or as the whole of a rule.
/// </summary>
/// <remarks>
/// A scan of <c>eof</c> reads nothing, so its body never moves the furthest mark and declares none;
/// the place it reports having reached is then the place it ended.
/// </remarks>
public sealed class EofScanTests
{
	[Theory]
	[InlineData("(a # x\n)", true)]
	[InlineData("(a #)", false)]
	[InlineData("(a # x", false)]
	[InlineData("(a", false)]
	public void A_rule_with_eof_in_trivia_and_in_a_terminal_compiles_and_reads(string input, bool expected)
	{
		Read(
			"""
			trivia = { (' ' | Lex.Note)* }

			namespace Lex
			{
				trivia = none

				Group = '(' & Inner
				Inner = (Note | [^ ')' | '#'])* & ')'
				Note  = '#' & (any | eof)
			}

			Item = Lex.Group

			parse Item
			""",
			input,
			expected);
	}

	[Theory]
	[InlineData("(a #x)", true)]
	[InlineData("(a # x", false)]
	public void A_rule_with_eof_used_only_in_trivia_compiles_and_reads(string input, bool expected)
	{
		Read(
			"""
			trivia = { (' ' | Lex.Note)* }

			namespace Lex
			{
				trivia = none

				Word = ['a'..'z']+
				Note = '#' & (any | eof)
			}

			Item = '(' & Lex.Word & ')'

			parse Item
			""",
			input,
			expected);
	}

	[Theory]
	[InlineData("(a # x\n)", true)]
	[InlineData("(a # x", false)]
	public void A_rule_with_eof_used_only_in_a_terminal_compiles_and_reads(string input, bool expected)
	{
		Read(
			"""
			trivia = { ' '* }

			namespace Lex
			{
				trivia = none

				Group = '(' & Inner
				Inner = (Note | [^ ')' | '#'])* & ')'
				Note  = '#' & (any | eof)
			}

			Item = Lex.Group

			parse Item
			""",
			input,
			expected);
	}

	[Theory]
	[InlineData("(a)", true)]
	[InlineData("(a) b", false)]
	public void A_rule_that_is_only_eof_compiles_and_reads(string input, bool expected)
	{
		Read(
			"""
			trivia = { (' ' | Lex.Note)* }

			namespace Lex
			{
				trivia = none

				Group = '(' & Inner
				Inner = (Note | [^ ')' | '#'])* & ')'
				Note  = '#' & (any | End)
				End   = eof
			}

			Item = Lex.Group

			parse Item
			""",
			input,
			expected);
	}

	static void Read(string grammar, string input, bool expected)
	{
		var result = GramCompiler.Compile(
			grammar,
			new GramCompilerOptions { Lexical = true, ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance });

		var (isSuccess, _, _, _) = EmittedCode.Match(
			EmittedCode.Compile(result.Sources[0].Text), "Grammar", "TryParseItem", input);

		Assert.Equal(expected, isSuccess);
	}
}
