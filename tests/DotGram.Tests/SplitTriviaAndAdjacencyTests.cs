using System;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Two shapes docs/syntax.md writes itself, read over characters and over kinds alike: trivia whose comments begin
/// with the same character (§4.5), and <c>~</c> before an item that can read nothing (§4.5's <c>Point</c>).
/// </summary>
/// <remarks>
/// <para>
/// A line comment and a block comment both begin with <c>/</c>. Inside braces the first way that reads is the
/// reading, so a scanner can try them in order; it refused a choice whose ways begin alike instead, and a grammar
/// cut into a lexer refused the trivia the documentation shows (<c>GRAM5004</c>).
/// </para>
/// <para>
/// <c>~</c> says that what follows begins where what precedes ended. Where what follows reads nothing — an optional
/// part that is absent — there is nothing to begin anywhere, and the token after it may stand apart as it may
/// anywhere else. Over kinds, the adjacency was asked of that next token instead, and <c>1 ;</c> was refused.
/// </para>
/// </remarks>
public sealed class SplitTriviaAndAdjacencyTests
{
	static Assembly Build(string grammar, bool lexical, CarrierKind carrier = CarrierKind.Deferred)
	{
		var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = lexical, Carrier = carrier,
		});

		EmittedCode.Quiet(compiled.Diagnostics);

		var source = compiled.Sources[0].Text;

		Assert.Equal(lexical, source.Contains("Tokenize_DotGram(", StringComparison.Ordinal));

		return EmittedCode.Compile(source, sourceParts: compiled.Sources.Skip(1).Select(static one => one.Text));
	}

	/// <summary>§4.5's spaces and comments, as trivia between two names.</summary>
	const string Commented =
		"""
		trivia = { (Std.Spacing | Std.LineComment("//") | Std.BlockComment("/*", "*/"))* }

		namespace Lexical
		{
			trivia = none

			Name = ['a'..'z']+
		}

		Pair = Lexical.Name & Lexical.Name
		parse Pair
		""";

	[Theory]
	[InlineData("a b",                     true)]
	[InlineData("a // one\nb",             true)]
	[InlineData("a /* two */ b",           true)]
	[InlineData("a /* two */ // one\n  b", true)]
	[InlineData("a/*x*///y\nb",            true)]
	[InlineData("a / b",                   false)]
	[InlineData("a /* open",               false)]
	public void Comments_that_begin_alike_are_trivia_over_kinds_and_characters(string input, bool expected)
	{
		foreach (var lexical in new[] { false, true })
		{
			var parser = Build(Commented, lexical);

			Assert.Equal(expected, EmittedCode.Match(parser, "Grammar", "TryParsePair", input).IsSuccess);
		}
	}

	/// <summary>The trivia's ways tried in their order: an earlier one that reads a prefix of a later one wins.</summary>
	[Theory]
	[InlineData("a -- b",   true)]
	[InlineData("a -x- b",  false)]
	[InlineData("a ->> b",  true)]
	public void Ways_of_the_trivia_that_begin_alike_are_tried_in_order(string input, bool expected)
	{
		const string Arrows =
			"""
			trivia = { (' ' | "->" & '>'? | "--")* }

			namespace Lexical
			{
				trivia = none

				Name = ['a'..'z']+
			}

			Pair = Lexical.Name & Lexical.Name
			parse Pair
			""";

		foreach (var lexical in new[] { false, true })
		{
			var parser = Build(Arrows, lexical);

			Assert.Equal(expected, EmittedCode.Match(parser, "Grammar", "TryParsePair", input).IsSuccess);
		}
	}

	/// <summary>§4.5's number, followed by a separator that may stand apart from it.</summary>
	const string Point =
		"""
		trivia = { ' '* }

		Point     = { Std.Digits ~ ('.' ~ Std.Digits)? }
		Run       = { Std.Digits ~ ('.' ~ Std.Digits)* }
		Statement = Point & ';'
		Runs      = Run & ';'
		parse Statement
		parse Runs
		""";

	[Theory]
	[InlineData("1;",     true)]
	[InlineData("1 ;",    true)]
	[InlineData("1.5;",   true)]
	[InlineData("1.5 ;",  true)]
	[InlineData(" 1.5 ;", true)]
	[InlineData("1 .5;",  false)]
	[InlineData("1. 5;",  false)]
	[InlineData("1.;",    false)]
	public void Adjacency_before_an_absent_part_asks_nothing(string input, bool expected)
	{
		foreach (var lexical in new[] { false, true })
		foreach (var carrier in new[] { CarrierKind.Deferred, CarrierKind.Immediate })
		{
			var parser = Build(Point, lexical, carrier);

			Assert.Equal(expected, EmittedCode.Match(parser, "Grammar", "TryParseStatement", input).IsSuccess);
		}
	}

	[Theory]
	[InlineData("1 ;",     true)]
	[InlineData("1.5.7 ;", true)]
	[InlineData("1.5 .7;", true)]    // the turns of a run are a seam (§4.5)
	public void Adjacency_before_a_run_that_reads_nothing_asks_nothing(string input, bool expected)
	{
		foreach (var lexical in new[] { false, true })
		{
			var parser = Build(Point, lexical);

			Assert.Equal(expected, EmittedCode.Match(parser, "Grammar", "TryParseRuns", input).IsSuccess);
		}
	}

	/// <summary>
	/// A lookahead reads nothing but looks at the text, and over characters right after a `~` it sees the trivia: so
	/// over kinds it is asked of every token apart, and <c>1 a</c> is refused in both halves.
	/// </summary>
	[Theory]
	[InlineData("1a",  true)]
	[InlineData("1 a", false)]
	public void Adjacency_before_a_lookahead_is_still_asked(string input, bool expected)
	{
		const string Ahead =
			"""
			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Name   = ['a'..'z']+
				Digits = ['0'..'9']+
			}

			Looked = Lexical.Digits ~ ?=Lexical.Name & Lexical.Name
			parse Looked
			""";

		foreach (var lexical in new[] { false, true })
		{
			var parser = Build(Ahead, lexical);

			Assert.Equal(expected, EmittedCode.Match(parser, "Grammar", "TryParseLooked", input).IsSuccess);
		}
	}
}
