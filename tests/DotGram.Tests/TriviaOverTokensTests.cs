using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A grammar is read over tokens only where every trivia it weaves is the one scanner the
/// tokenizer skips the seam with: braced, readable by a scanner, and written alike where
/// several namespaces declare one (docs/syntax.md §4.5). Anything else is read over
/// characters, and GRAM5004 says which trivia stood in the way and where it was declared.
/// </summary>
/// <remarks>
/// <para>
/// The split asked whether some trivia was braced, and the tokenizer took the first trivia that
/// had a scanner. A second trivia, or one not written in braces in a namespace of its own, was
/// then read over tokens as the first one, with nothing said: <c>trivia = { '.'* }</c> in a
/// namespace beside <c>trivia = { ' '* }</c> at the top read <c>a.b</c> over characters and
/// <c>a b</c> over tokens; an unbraced <c>' '*</c> in a namespace whose rule is
/// <c>Word &amp; ?!Num &amp; (Num | Word)</c> accepted <c>a 1</c> over characters, where the seam
/// gives its space back to the look, and refused it over tokens.
/// </para>
/// <para>
/// Each grammar is compiled both ways and every input read by both. Where the split is refused
/// the two are one parser over characters, so the answers agree by construction; the tests that
/// keep the split are the ones that ask anything of the tokenizer.
/// </para>
/// </remarks>
public sealed class TriviaOverTokensTests
{
	const string Terminals =
		"""
		trivia = { ' '* }
		namespace Lexical
		{
			trivia = none
			Word = { ['a'..'z']+ }
			Num  = { ['0'..'9']+ }
		}

		""";

	/// <summary>Grammars whose trivia is not one scanner, and what GRAM5004 names.</summary>
	static readonly Dictionary<string, (string Grammar, string Said)> Refused = new()
	{
		["two trivia"] = (
			Terminals + "namespace M\n{\n\ttrivia = { '.'* }\n\tR = Lexical.Word & Lexical.Word\n}\nStart = M.R\n",
			"the `trivia` at the top of the grammar and the `trivia` of namespace 'M' are not the same"),
		["unbraced trivia in a namespace"] = (
			Terminals + "namespace M\n{\n\ttrivia = ' '*\n\tR = Lexical.Word & ?!Lexical.Num & (Lexical.Num | Lexical.Word)\n}\nStart = M.R\n",
			"the `trivia` of namespace 'M' is not written in braces"),
		["unbraced trivia at the top"] = (
			Terminals.Replace("trivia = { ' '* }", "trivia = ' '*") +
				"namespace M\n{\n\ttrivia = { ' '* }\n\tR = Lexical.Word & Lexical.Word\n}\nStart = M.R & ';' & Lexical.Word\n",
			"the `trivia` at the top of the grammar is not written in braces"),
		["a comment beside spaces"] = (
			Terminals + "namespace M\n{\n\ttrivia = { (' ' | Std.LineComment(\"--\"))* }\n\tR = Lexical.Word & Lexical.Word\n}\nStart = M.R & ';' & Lexical.Word\n",
			"are not the same"),
		["the same choices in another order"] = (
			Terminals.Replace("trivia = { ' '* }", "trivia = { (' ' | Std.LineComment(\"--\"))* }") +
				"namespace M\n{\n\ttrivia = { (Std.LineComment(\"--\") | ' ')* }\n\tR = Lexical.Word & Lexical.Word\n}\nStart = M.R & ';' & Lexical.Word\n",
			"are not the same"),
		["a nested namespace"] = (
			Terminals + "namespace M\n{\n\tnamespace N\n\t{\n\t\ttrivia = { '.'* }\n\t\tR = Lexical.Word & Lexical.Word\n\t}\n}\nStart = M.N.R\n",
			"the `trivia` of namespace 'M.N'"),
	};

	/// <summary>Grammars whose trivia is one scanner, though more than one namespace weaves it.</summary>
	static readonly Dictionary<string, string> Kept = new()
	{
		["inherited"] =
			Terminals + "namespace M\n{\n\tR = Lexical.Word & Lexical.Word\n}\nStart = M.R & ';' & Lexical.Word\n",
		["written alike"] =
			Terminals + "namespace M\n{\n\ttrivia = { ' '* }\n\tR = Lexical.Word & ?!Lexical.Num & (Lexical.Num | Lexical.Word)\n}\nStart = M.R & ';' & Lexical.Word\n",
		["a comment written alike"] =
			Terminals.Replace("trivia = { ' '* }", "trivia = { (' ' | Std.LineComment(\"--\"))* }") +
				"namespace M\n{\n\ttrivia = { (' ' | Std.LineComment(\"--\"))* }\n\tR = Lexical.Word & Lexical.Word\n}\nStart = M.R & ';' & Lexical.Word\n",
	};

	static readonly string[] Inputs =
	[
		"", "a", "ab", "a b", "a.b", "a..b", "a. b", "a 1", "a1", "a  1", "a b;c", "a b ; c", "a.b;c", "a.b ;c",
		"a b;", "a--x\nb;c", "a b--x\n;c", "a --x\n b ; c", "ab;cd", " a b;c", "a b;c ", "a b ;  c",
	];

	public static TheoryData<string> RefusedNames => [.. Refused.Keys];

	public static TheoryData<string> KeptNames => [.. Kept.Keys];

	/// <summary>Trivia that is not one scanner: read over characters, said with the trivia and where it is.</summary>
	[Theory]
	[MemberData(nameof(RefusedNames))]
	public void Trivia_that_is_not_one_scanner_is_read_over_characters(string name)
	{
		var (grammar, said) = Refused[name];

		var source = grammar + "parse Start\n";
		var tokens = GramCompiler.Compile(source, Options(lexical: true));

		Assert.False(tokens.UsesLexical);
		Assert.Contains(tokens.Diagnostics, one => one.Id == GramCompiler.NotCut && one.Message.Contains(said, StringComparison.Ordinal));

		Differential(source, tokens);
	}

	/// <summary>One trivia, woven by several namespaces or written alike in each: read over tokens, as over characters.</summary>
	[Theory]
	[MemberData(nameof(KeptNames))]
	public void Trivia_that_is_one_scanner_is_read_over_tokens(string name)
	{
		var source = Kept[name] + "parse Start\n";
		var tokens = GramCompiler.Compile(source, Options(lexical: true));

		Assert.True(tokens.UsesLexical);
		Assert.DoesNotContain(tokens.Diagnostics, static one => one.Id == GramCompiler.NotCut);

		Differential(source, tokens);
	}

	/// <summary>
	/// The unbraced seam's trap, over characters: the seam in front of the look gives its space
	/// back, so the look sees the space and not the number, and <c>a 1</c> is read.
	/// </summary>
	[Fact]
	public void An_unbraced_seam_before_a_negative_look_is_read_as_over_characters()
	{
		var source = Refused["unbraced trivia in a namespace"].Grammar + "parse Start\n";
		var tokens = Compile(GramCompiler.Compile(source, Options(lexical: true)));

		Assert.True(Read(tokens, "a 1").IsSuccess);
		Assert.True(Read(tokens, "a b").IsSuccess);
		Assert.False(Read(tokens, "a1").IsSuccess);
	}

	/// <summary>Both ways, every input: the same answer, and for a match where it began and its value.</summary>
	static void Differential(string source, GramCompilation tokens)
	{
		var characters = Compile(GramCompiler.Compile(source, Options(lexical: false)));
		var lexed      = Compile(tokens);

		foreach (var input in Inputs)
			Assert.Equal((input, Read(characters, input)), (input, Read(lexed, input)));
	}

	static GramCompilerOptions Options(bool lexical)
	{
		return new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Lexical       = lexical,
		};
	}

	static Assembly Compile(GramCompilation result)
	{
		// Not every grammar calls both terminals (GRAM4018), and a refused split says so (GRAM5004).
		EmittedCode.Quiet(result.Diagnostics, "GRAM4018", "GRAM5004");

		return EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
	}

	/// <summary>Whether <c>Start</c> matched, and for a match where it began and its value, without the spaces at its end.</summary>
	static (bool IsSuccess, long Position, string? Value) Read(Assembly assembly, string input)
	{
		var match = assembly.GetType("Grammar")!.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input])!;

		object? Property(string name)
		{
			return match.GetType().GetProperty(name)!.GetValue(match);
		}

		return (bool)Property("IsSuccess")!
			? (true, (long)Property("Position")!, Property("Value")?.ToString()?.TrimEnd(' '))
			: (false, 0, null);
	}
}
