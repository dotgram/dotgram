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
/// code moves: Information where the rule's cycle is a chain, since it may be perfectly sound; an error where it is not,
/// since where the host code stands a refusal could take time no power of the input bounds.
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

	static GramCompilation Compile(string alternative, bool chainTest = true)
	{
		var grammar = $"T : @string = e: E & eof => @(e)\n{Digit}    | {alternative} & l: E & r: E => @(\"(\" + l + \" \" + r + \")\")\nparse T";
		var was     = Reentry.ChainTestDisabledForTesting;

		try
		{
			Reentry.ChainTestDisabledForTesting = !chainTest;

			return GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName      = "Probe",
				Direct         = true,
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});
		}
		finally
		{
			Reentry.ChainTestDisabledForTesting = was;
		}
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

	/// <summary>
	/// Polish-like grammar whose host code always moves: the build cannot know it does, and the rule comes back to itself
	/// on both sides of the operator, which is no chain, so it is refused (GRAM5021) and told to read the operator in the
	/// grammar (as <see cref="An_operator_written_in_the_grammar_says_nothing"/> does). With the chain test taken away it
	/// parses as it did in 0.3.0.
	/// </summary>
	[Fact]
	public void Host_code_that_always_moves_is_refused_where_it_is_no_chain()
	{
		var refused = Assert.Single(Compile("@Op").Diagnostics, static one => one.Severity != GramSeverity.Info);

		Assert.Equal("GRAM5021", refused.Id);
		Assert.Equal(GramSeverity.Error, refused.Severity);
		// The first thing it is told now: moved after the call back the rule would still come back on both sides, which
		// the build has tried, so no rewrite is offered before it.
		Assert.Contains("Where @Op always reads something, say so at this site, '@Op:+', or read that in the grammar instead", refused.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("Move @Op", refused.Message, StringComparison.Ordinal);

		var result = Compile("@Op", chainTest: false);

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity != GramSeverity.Info);
		Assert.Equal("(1 (2 3))", Run(result, "~1~23"));
	}

	/// <summary>
	/// Host code that may not move: told as Information (GRAM5021) why the rewrite cannot take the rule, and refused
	/// besides, its cycle being no chain. With the chain test taken away the parse is what it was in 0.3.0 where that one
	/// ended, and where the input needs the rule given up — where 0.3.0 went round for ever — it is refused.
	/// </summary>
	[Fact]
	public void Host_code_that_may_not_move_is_told_why_and_refused()
	{
		var diagnostics = Compile("@Ws").Diagnostics;
		var told        = Assert.Single(diagnostics, static one => GrammarNormalizer.IsStandingRefused(one));

		Assert.Equal("GRAM5021", told.Id);
		Assert.Equal(GramSeverity.Info, told.Severity);
		Assert.Contains("so every parse ends", told.Message, StringComparison.Ordinal);
		Assert.Contains("where it is not, the rule is refused below", told.Message, StringComparison.Ordinal);

		var refused = Assert.Single(diagnostics, static one => one.Severity != GramSeverity.Info);

		Assert.Equal("GRAM5021", refused.Id);
		Assert.Contains("its cycle is not a chain", refused.Message, StringComparison.Ordinal);

		var result = Compile("@Ws", chainTest: false);

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity != GramSeverity.Info);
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
