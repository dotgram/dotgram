using System;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What the build says of a rule that calls itself past host code, where the generator cannot know whether the host
/// code moves: nothing that stops a build with warnings as errors, since it may be perfectly sound.
/// </summary>
public sealed class StandingPrefixLevelTests
{
	const string Host = """
		[System.ThreadStatic] static int calls;
		static void Count() { if (++calls > 20000) throw new System.InvalidOperationException("went round"); }
		public static void Reset() { calls = 0; }
		static bool Op(System.ReadOnlySpan<char> input, ref int p) { Count(); if (p < input.Length && input[p] == '~') { p++; return true; } return false; }
		static bool Ws(System.ReadOnlySpan<char> input, ref int p) { Count(); while (p < input.Length && input[p] == ' ') p++; return true; }
		""";

	const string Digit = "E : @string = n: ['0'..'9'] => @(n.ToString())\n";

	static GramCompilation Compile(string alternative)
	{
		var grammar = $"T : @string = e: E & eof => @(e)\n{Digit}    | {alternative} & l: E & r: E => @(\"(\" + l + \" \" + r + \")\")\nparse T";

		return GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = true,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});
	}

	static string Run(GramCompilation result, string input)
	{
		var assembly = EmittedCode.Compile(result.Sources[0].Text, className: "Probe", declarationMembers: Host, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
		var type     = assembly.GetType("Probe")!;

		type.GetMethod("Reset")!.Invoke(null, null);

		object match;

		try
		{
			match = type.GetMethod("TryParseT", [typeof(string)])!.Invoke(null, [input])!;
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException?.Message == "went round" || thrown.InnerException is InsufficientExecutionStackException)
		{
			return "LOOP";
		}

		return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)! ? (string)match.GetType().GetProperty("Value")!.GetValue(match)! : "no";
	}

	/// <summary>Reverse Polish-like grammar whose host code always moves: nothing is said, and it parses as it did in 0.3.0.</summary>
	[Fact]
	public void Host_code_that_always_moves_builds_with_no_warning()
	{
		var result = Compile("@Op");

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity != GramSeverity.Info);
		Assert.Equal("(1 (2 3))", Run(result, "~1~23"));
	}

	/// <summary>
	/// Host code that may not move: told as Information (GRAM5021), and not as a warning that would stop the build; the
	/// parse is what it was in 0.3.0 where that one ended, and where the input needs the rule given up — where 0.3.0 went
	/// round for ever — it is refused.
	/// </summary>
	[Fact]
	public void Host_code_that_may_not_move_is_told_as_information_only()
	{
		var result = Compile("@Ws");

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity != GramSeverity.Info);

		var told = Assert.Single(result.Diagnostics, static one => GrammarNormalizer.IsStandingRefused(one));

		Assert.Equal("GRAM5021", told.Id);
		Assert.Equal(GramSeverity.Info, told.Severity);
		Assert.Contains("goes round until the stack or memory runs out", told.Message, StringComparison.Ordinal);

		Assert.Equal("1", Run(result, "1"));
		Assert.Equal("no", Run(result, "x"));
	}

	/// <summary>A prefix the grammar itself sees read nothing is the error it was, with nothing said beside it.</summary>
	[Theory]
	[InlineData("(@Op)?")]
	[InlineData("@Op?")]
	public void A_prefix_the_grammar_sees_empty_is_an_error_only(string prefix)
	{
		var result = Compile(prefix);

		Assert.Contains(result.Diagnostics, static one => one.Id == GrammarNormalizer.LeftRecursion && one.Severity == GramSeverity.Error);
		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity != GramSeverity.Error && one.Id != "GRAM5012");
	}

	/// <summary>The operator written in the grammar is no host code: nothing is said at all.</summary>
	[Fact]
	public void An_operator_written_in_the_grammar_says_nothing()
	{
		var result = Compile("'~'");

		Assert.Empty(result.Diagnostics);
		Assert.Equal("(1 (2 3))", Run(result, "~1~23"));
	}
}
