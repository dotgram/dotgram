using System.Linq;

using DotGram.Language;
using DotGram.Grammar;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// <c>true</c>, <c>false</c> and <c>null</c> are reserved: they mean nothing in a grammar yet, so
/// that they can be given a meaning later without breaking a grammar that used one as a name
/// (GRAM2025). Literals and C# after <c>@</c> are not the grammar's words and are not touched.
/// </summary>
public sealed class ReservedWordTests
{
	[Theory]
	[InlineData("{0} = 'a'\nparse {0}", "rule")]
	[InlineData("Start = 'a'\nparse Start as {0}", "alias")]
	[InlineData("Start({0}) = 'a'\nparse Start", "parameter")]
	[InlineData("Start = {0}: 'a' & eof\nparse Start", "capture")]
	[InlineData("Start = ${0}: 'a' & ${0}\nparse Start", "binding")]
	[InlineData("Start = ${0}: 'a' & X{{#{0}}}\nX = 'x'\nparse Start", "length")]
	[InlineData("namespace {0}\n{{\n\tWord = 'a'\n}}\nStart = 'a'\nparse Start", "namespace")]
	public void A_reserved_word_naming_something_is_refused_at_the_name(string pattern, string what)
	{
		foreach (var word in new[] { "true", "false", "null" })
		{
			var grammar = string.Format(pattern, word);
			var told    = GramCompiler.Read(grammar).Diagnostics.Where(static one => one.Id == "GRAM2025").ToArray();

			Assert.True(told.Length > 0, $"{what} {word}: nothing said in\n{grammar}");
			Assert.All(told, one => Assert.Contains(word, grammar.Substring(one.Position, one.Length)));
			Assert.Contains(told, one => one.Message.Contains("is reserved in a grammar and cannot name"));
		}
	}

	[Theory]
	[InlineData("Start = x: true & eof\nparse Start")]
	[InlineData("Start = 'a' | null\nparse Start")]
	[InlineData("Start = 'a' & false\nparse Start")]
	[InlineData("Start = ['a' | true]\nparse Start")]
	public void A_reserved_word_as_an_operand_has_no_meaning_and_is_not_a_rule(string grammar)
	{
		var result = GramCompiler.Read(grammar).Diagnostics;
		var told   = result.Where(static one => one.Id == "GRAM2025").ToArray();

		Assert.Single(told);
		Assert.Contains("has no meaning in a grammar yet", told[0].Message);
		Assert.DoesNotContain(result, static one => one.Id == "GRAM3002");
	}

	[Theory]
	[InlineData("Start = 'true' & \"false\" & 'null'i\nparse Start")]
	[InlineData("Start : @object = 'a' => @(null)\nparse Start")]
	[InlineData("Start : @bool = 'a' => @(true)\nparse Start")]
	[InlineData("Start : @bool = 'a' & when @(false) => @(true)\nparse Start")]
	[InlineData("Start : @string = nullValue: 'a' => nullValue\nparse Start")]
	public void Literals_and_host_fragments_are_untouched(string grammar)
	{
		Assert.DoesNotContain(GramCompiler.Read(grammar, RoslynCSharpScanner.Instance).Diagnostics, static one => one.Id == "GRAM2025");
	}
}
