using System;
using System.Reflection;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A lexeme that read and matched does not say what it would have taken next where it ended (docs/syntax.md §7.5):
/// the shipped grammars, refused right after one.
/// </summary>
/// <remarks>
/// What a lexeme recorded where it ended — a fraction or an exponent after a number's digits, another character of a
/// fragment — is said by what reads after it, as it was when every reading scanned the lexeme. What it recorded
/// further on, having read past its end and given it back, stands. A fragment that matched nothing has read nothing to
/// end, and says what it begins with; what may follow a lexeme, spacing or a fraction the grammar writes after it, is
/// said as anything else that could stand there.
/// </remarks>
public sealed class LexemeEndTests
{
	[Theory]
	[InlineData(typeof(DotGram.Web.Rfc8259),                       "TryParseJson",       " 12-3",    "Expected ['\\t'..'\\n' | '\\r' | ' '] or end of input.")]
	[InlineData(typeof(DotGram.Examples.Expressions.Calculator),   "TryBuildTree",       "((1",      "Expected ')', '+', '-', '*', '/', '^' or ['\\t'..'\\n' | '\\r' | ' '].")]
	[InlineData(typeof(DotGram.Examples.Expressions.Calculator),   "TryEvaluateDecimal", "((1",      "Expected ')', '+', '-', '*', '/', '^' or ['\\t'..'\\n' | '\\r' | ' '].")]
	[InlineData(typeof(DotGram.Web.Rfc3339),                       "TryParseFullTime",   "12:00:00", "Expected '.', ['Z' | 'z'] or ['+' | '-'].")]
	[InlineData(typeof(DotGram.Web.Rfc3986),                       "TryParseReference",  "# ",       "Expected Unreserved, PctEncoded, SubDelims, [':' | '@'], ['/' | '?'] or end of input.")]
	[InlineData(typeof(DotGram.Web.Rfc6901),                       "TryParseFragment",   "# ",       "Expected Unreserved, SubDelims, ['/' | ':' | '?'..'@'], '%' or end of input.")]
	[InlineData(typeof(DotGram.Web.Rfc5322),                       "TryParseAddrSpec",   " ",        "Expected '(', AtomText, '\"', \"\\r\\n\" or Wsp.")]
	public void A_lexeme_that_matched_does_not_say_what_it_would_have_taken_next(Type parser, string entry, string input, string said)
	{
		var method = parser.GetMethod(entry, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(string)]);

		Assert.NotNull(method);

		var match = method!.Invoke(null, [input])!;
		var type  = match.GetType();

		Assert.False((bool)type.GetProperty("IsSuccess")!.GetValue(match)!);
		Assert.Equal(said, (string?)type.GetProperty("Error")!.GetValue(match));
	}
}
