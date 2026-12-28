using System;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A terminal the lexer begins and something else measures, where what measures it refuses: the position is lexed
/// again as if the terminal were not there, and whatever shorter token does read there stands — the answer an ordinary
/// token in its place would have given (docs/syntax.md §7.1).
/// </summary>
/// <remarks>
/// <para>
/// Three things can refuse a token the automaton began: a guard in its beginning, which the automaton takes as an
/// empty match; its rest, read by a rule of the grammar over characters; and its rest, read by the host. A guard was
/// not asked while the text was cut at all, so a token it would have refused was cut anyway and threw an
/// <see cref="InvalidOperationException"/> when its rule read it again. A refused rest was a character no token begins
/// with, so the lexer stopped there, where a name would have read.
/// </para>
/// <para>
/// <c>Braced</c> calls itself, so no automaton reads it: that is what makes <c>Block</c> a terminal the lexer begins
/// rather than one more pattern.
/// </para>
/// </remarks>
public sealed class MeasuredTerminalFallbackTests
{
	/// <summary>
	/// A word that begins a block only when it is <c>go</c>, and a block's body, measured by a rule. The guard is read
	/// by the terminal's own rule from the token's start, which needs the braces that make its first reading the token.
	/// </summary>
	const string Guarded =
		"""
		trivia = { ' '* }

		namespace Lexical
		{
			trivia = none

			Name   = ['a'..'z']+
			Block  = { Verb & ' ' & Braced }
			Verb   = ['a'..'z']+ & when @(parserText == "go")
			Braced = '{' & ([^ '{' | '}'] | Braced)* & '}'
			Sized : @int = { Verb & ':' & Braced } => @((int)parserSpan.Length)
		}

		Words  = Lexical.Name & Lexical.Name
		Blocks = Lexical.Block & Lexical.Name
		Sizes : @int = size: Lexical.Sized & Lexical.Name => @(size)
		parse Words
		parse Blocks
		parse Sizes
		""";

	/// <summary>A block begun by a keyword and a space, its body measured by a rule of the grammar.</summary>
	const string RuleRest =
		"""
		trivia = { ' '* }

		namespace Lexical
		{
			trivia = none

			Name   = ['a'..'z']+
			Block  = "do" & ' ' & Braced
			Braced = '{' & ([^ '{' | '}'] | Braced)* & '}'
		}

		Words  = Lexical.Name & Lexical.Name
		Blocks = Lexical.Block & Lexical.Name
		parse Words
		parse Blocks
		""";

	/// <summary>The same block with its body measured by the host.</summary>
	const string HostRest =
		"""
		trivia = { ' '* }

		namespace Lexical
		{
			trivia = none

			Name  = ['a'..'z']+
			Block = "do" & ' ' & @ReadBraced
		}

		Words  = Lexical.Name & Lexical.Name
		Blocks = Lexical.Block & Lexical.Name
		parse Words
		parse Blocks
		""";

	/// <summary>Balanced braces from the position after the beginning, which has to be an opening one.</summary>
	const string BracedReader =
		"""
		static bool ReadBraced(global::System.ReadOnlySpan<char> text, ref int pos)
		{
			if (pos >= text.Length || text[pos] != '{')
				return false;

			var depth = 0;

			for (var p = pos; p < text.Length; p++)
			{
				if (text[p] == '{')
				{
					depth++;
				}
				else if (text[p] == '}' && --depth == 0)
				{
					pos = p + 1;

					return true;
				}
			}

			return false;
		}
		""";

	static Assembly Build(string grammar, CarrierKind carrier, string? members = null, bool lexical = true)
	{
		var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = lexical, Carrier = carrier,
		});

		EmittedCode.Quiet(compiled.Diagnostics);

		var source = compiled.Sources[0].Text;

		Assert.Equal(lexical, source.Contains("Tokenize_DotGram(", StringComparison.Ordinal));

		return EmittedCode.Compile(
			source,
			declarationMembers: members,
			sourceParts: compiled.Sources.Skip(1).Select(static one => one.Text));
	}

	static string GrammarOf(string name)
	{
		return name switch
		{
			"guarded" => Guarded,
			"rule"    => RuleRest,
			_         => HostRest,
		};
	}

	/// <summary>Where the terminal stands, it is the token, under each way of measuring it and either carrier.</summary>
	[Theory]
	[InlineData("guarded", "go {x} a",    CarrierKind.Deferred)]
	[InlineData("guarded", "go {x} a",    CarrierKind.Immediate)]
	[InlineData("guarded", "go {x{y}} a", CarrierKind.Deferred)]
	[InlineData("rule",    "do {x} a",    CarrierKind.Deferred)]
	[InlineData("rule",    "do {x} a",    CarrierKind.Immediate)]
	[InlineData("host",    "do {x{y}} a", CarrierKind.Deferred)]
	[InlineData("host",    "do {x{y}} a", CarrierKind.Immediate)]
	public void Where_the_terminal_reads_it_is_the_token(string grammar, string input, CarrierKind carrier)
	{
		var parser = Build(GrammarOf(grammar), carrier, grammar == "host" ? BracedReader : null);

		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseBlocks", input).IsSuccess);
		Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseWords", input).IsSuccess);
	}

	/// <summary>
	/// Where what measures the terminal refuses, the position is read as though there were no such terminal: the
	/// word is a name, and the text two names.
	/// </summary>
	[Theory]
	[InlineData("guarded", "lex x", CarrierKind.Deferred)]   // the guard refuses the word
	[InlineData("guarded", "lex x", CarrierKind.Immediate)]
	[InlineData("guarded", "go x",  CarrierKind.Deferred)]   // the guard holds, the rest refuses
	[InlineData("guarded", "go x",  CarrierKind.Immediate)]
	[InlineData("rule",    "do x",  CarrierKind.Deferred)]
	[InlineData("rule",    "do x",  CarrierKind.Immediate)]
	[InlineData("host",    "do x",  CarrierKind.Deferred)]
	[InlineData("host",    "do x",  CarrierKind.Immediate)]
	public void Where_what_measures_it_refuses_the_shorter_token_stands(string grammar, string input, CarrierKind carrier)
	{
		var parser = Build(GrammarOf(grammar), carrier, grammar == "host" ? BracedReader : null);

		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseWords", input).IsSuccess);
		Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseBlocks", input).IsSuccess);
	}

	/// <summary>
	/// Where the text ends inside a rest a rule measures, the token is unfinished rather than refused, and the reading
	/// wants more input, as it does over characters — no shorter token is looked for in its place.
	/// </summary>
	[Theory]
	[InlineData(CarrierKind.Deferred)]
	[InlineData(CarrierKind.Immediate)]
	public void Where_the_text_ends_inside_the_rest_the_token_is_cut_short(CarrierKind carrier)
	{
		var kinds = Build(RuleRest, carrier);
		var chars = Build(RuleRest, carrier, lexical: false);

		foreach (var parser in new[] { chars, kinds })
		{
			var blocks = EmittedCode.Match(parser, "Grammar", "TryParseBlocks", "do {x");

			Assert.False(blocks.IsSuccess);
			Assert.Equal(5, blocks.Position);
			Assert.Equal("Incomplete", EmittedCode.Outcome(parser, "Grammar", "TryParseBlocks", "do {x"));
		}
	}

	/// <summary>
	/// A word the guard refuses before a whole block: no block stands, the name does, and the brace after it is
	/// refused — an answer, and never an exception.
	/// </summary>
	[Theory]
	[InlineData(CarrierKind.Deferred)]
	[InlineData(CarrierKind.Immediate)]
	public void A_guard_that_refuses_is_a_refusal_and_not_an_exception(CarrierKind carrier)
	{
		var parser = Build(Guarded, carrier);

		var blocks = EmittedCode.Match(parser, "Grammar", "TryParseBlocks", "lex {x} a");
		var sizes  = EmittedCode.Match(parser, "Grammar", "TryParseSizes", "lex:{x} a");
		var words  = EmittedCode.Match(parser, "Grammar", "TryParseWords", "lex {x} a");

		Assert.False(blocks.IsSuccess);
		Assert.False(sizes.IsSuccess);
		Assert.False(words.IsSuccess);
		Assert.Equal(4, words.Position);
		Assert.Equal(6, EmittedCode.Match(parser, "Grammar", "TryParseSizes", "go:{x} a").Value);
	}

	/// <summary>
	/// Without the braces the guard has no reading the lexer can stand by, and the grammar is read over characters with
	/// a <c>GRAM5004</c> that says to write them — not cut into tokens the guard was never asked about.
	/// </summary>
	[Fact]
	public void A_guarded_beginning_outside_braces_is_told_to_write_them()
	{
		var compiled = GramCompiler.Compile(Guarded.Replace("{ Verb & ' ' & Braced }", "Verb & ' ' & Braced"), new GramCompilerOptions
		{
			ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = true,
		});

		var told = Assert.Single(compiled.Diagnostics, static one => one.Id == "GRAM5004");

		Assert.Contains("'Block' is read by its own rule", told.Message, StringComparison.Ordinal);
		Assert.Contains("write `{ }` around its body", told.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("Tokenize_DotGram(", compiled.Sources[0].Text, StringComparison.Ordinal);

		var parser = EmittedCode.Compile(compiled.Sources[0].Text, sourceParts: compiled.Sources.Skip(1).Select(static one => one.Text));

		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseBlocks", "go {x} a").IsSuccess);
		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseWords", "lex x").IsSuccess);
		Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseBlocks", "lex {x} a").IsSuccess);
	}

	/// <summary>
	/// A terminal written without braces whose value is built: it was cut into tokens and threw when a token the guard
	/// refused was read again for its value. Now the grammar is read over characters, with the <c>GRAM5004</c>, and a
	/// refusal is an answer.
	/// </summary>
	[Fact]
	public void A_guarded_terminal_outside_braces_that_builds_a_value_does_not_throw()
	{
		var grammar = Guarded
			.Replace("{ Verb & ' ' & Braced }", "Verb & ' ' & Braced")
			.Replace("{ Verb & ':' & Braced }", "Verb & ':' & Braced");

		var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = true,
		});

		Assert.Contains(compiled.Diagnostics, static one => one.Id == "GRAM5004" && one.Message.Contains("'Sized' is read by its own rule", StringComparison.Ordinal));
		Assert.DoesNotContain("Tokenize_DotGram(", compiled.Sources[0].Text, StringComparison.Ordinal);

		var parser = EmittedCode.Compile(compiled.Sources[0].Text, sourceParts: compiled.Sources.Skip(1).Select(static one => one.Text));

		Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseSizes", "lex:{x} a").IsSuccess);
		Assert.Equal(6, EmittedCode.Match(parser, "Grammar", "TryParseSizes", "go:{x} a").Value);
	}
}
