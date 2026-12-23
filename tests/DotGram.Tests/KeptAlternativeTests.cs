using System;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Inside braces, an alternative after one that cannot fail is never chosen (GRAM4069): braces keep the first reading
/// (docs/syntax.md §3.3), and an alternative that succeeds wherever it is tried is that reading wherever nothing after
/// it up to the closing brace can fail.
/// </summary>
/// <remarks>
/// What it must not tell is as much of the contract as what it must: outside braces a later alternative is tried when
/// what follows fails; an alternative that may read nothing but can fail (a lookahead, a guard) leaves the next one to be
/// tried; and where something after the choice inside the braces can fail, the braces try the next alternative before
/// they keep anything.
/// </remarks>
public sealed class KeptAlternativeTests
{
	[Theory]
	[InlineData("{ 'a'? | 'b' }", "'b'")]
	[InlineData("{ ('a'? | 'b')? }", "'b'")]
	[InlineData("{ ('a'? | 'b'){1} }", "'b'")]
	[InlineData("{ 'a'* | 'b' | 'c' }", "'b'")]
	[InlineData("{ ('a' | 'c')? | 'b' }", "'b'")]
	[InlineData("{ N | 'b' }", "'b'")]
	[InlineData("{ x: ('a'? | 'b') }", "'b'")]
	[InlineData("{ ('a'? | 'b') & 'c'? }", "'b'")]
	[InlineData("{ ('a'? | 'b')* }", "'b'")]
	[InlineData("'x' & { 'y' & ('a'? | 'b') }", "'b'")]
	[InlineData("({ 'a'? | 'b' })*", "'b'")]
	public void An_alternative_after_one_that_cannot_fail_in_braces_is_told(string body, string never)
	{
		var one = Assert.Single(Told($"N = 'n'*\nR = {body}\nStart = R & eof\nparse Start\n"));

		Assert.Equal(GramSeverity.Warning, one.Severity);
		Assert.Contains("'R'", one.Message, StringComparison.Ordinal);
		Assert.Contains(never, one.Message, StringComparison.Ordinal);
		Assert.Contains("never chosen", one.Message, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("'a'? | 'b'")]
	[InlineData("('a'? | 'b')?")]
	[InlineData("{ 'b' | 'a'? }")]
	[InlineData("{ ?='a' | 'b' }")]
	[InlineData("{ ?!'a' | 'b' }")]
	[InlineData("{ when @(true) | 'b' }")]
	[InlineData("{ ('a'? | 'b') & 'c' }")]
	[InlineData("{ ('a'? | 'b'){2} }")]
	[InlineData("{ 'a' | 'b' }")]
	[InlineData("{ M | 'b' }")]
	[InlineData("?=('a'? | 'b')")]
	[InlineData("{ Opt }")]
	public void What_is_tried_or_cannot_be_told_is_not(string body)
	{
		Assert.Empty(Told($"M = 'm'\nOpt = 'a'? | 'b'\nR = {body}\nStart = R & eof\nparse Start\n"));
	}

	[Fact]
	public void The_standard_library_is_not_judged()
	{
		Assert.Empty(Told("Start = { Std.Whitespace* } & 'a'\nparse Start\n"));
	}

	static GramDiagnostic[] Told(string grammar)
	{
		return GramCompiler.Compile(
				grammar,
				new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance })
			.Diagnostics
			.Where(static one => one.Id == GrammarNormalizer.KeptAlternative)
			.ToArray();
	}
}
