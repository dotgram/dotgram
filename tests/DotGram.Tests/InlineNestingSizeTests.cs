using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Runs of choices whose alternatives overlap, nested inline — <c>((Word | Num)+ | '-')+</c> and
/// deeper — are written in a reader that grows by a constant a level, as the same levels written
/// as rules of their own are, and answer as those rules do.
/// </summary>
/// <remarks>
/// <para>
/// A choice dispatched on its first character writes an alternative in every group its first
/// characters reach: tried with the others where the groups overlap, alone where they do not. An
/// alternative that is itself such a run was written once for each, and everything under it again
/// for each of those, so the reader doubled with every level: over characters 71k, 160k and 514k
/// characters of source at depths 4, 6 and 8, about ×1.5 a level over tokens. A rule of its own is
/// one call wherever it is asked for, so the same nesting through rules grew by about a kilobyte a
/// level. A part asked for again under the same terms is now the method already written for it.
/// </para>
/// <para>
/// The ladder counts the generated source at every depth from two to ten, inline and through
/// rules, over characters and over tokens, and holds the step from one depth to the next to what
/// it is at the bottom of the ladder: a doubling fails at the first rung past it. The answers are
/// held to the rules' over inputs that pass and fail at every level, under each carrier.
/// </para>
/// </remarks>
public sealed class InlineNestingSizeTests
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

	/// <summary>The levels inline: <c>((Word | Num)+ | '-')+</c> at depth two.</summary>
	static string Inline(int depth)
	{
		var nested = "Lexical.Word";

		for (var level = 0; level < depth; level++)
			nested = $"({nested} | {Other(level)})+";

		return $"{Terminals}Start = '(' & {nested} & ')'\nparse Start\n";
	}

	/// <summary>The same levels as rules of their own, each a call in the next.</summary>
	static string Named(int depth)
	{
		var rules = "L0 = Lexical.Word\n";

		for (var level = 0; level < depth; level++)
			rules += $"L{level + 1} = (L{level} | {Other(level)})+\n";

		return $"{Terminals}{rules}Start = '(' & L{depth} & ')'\nparse Start\n";
	}

	/// <summary>What a level offers beside the level under it, a number and a dash in turn.</summary>
	static string Other(int level)
	{
		return level % 2 == 0 ? "Lexical.Num" : "'-'";
	}

	static int Size(string grammar, bool lexical)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Lexical       = lexical,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return result.Sources.Sum(static source => source.Text.Length);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void The_reader_grows_by_a_constant_a_level(bool lexical)
	{
		var inline = new Dictionary<int, int>();
		var named  = new Dictionary<int, int>();

		for (var depth = 2; depth <= 10; depth++)
		{
			inline[depth] = Size(Inline(depth), lexical);
			named[depth]  = Size(Named(depth), lexical);
		}

		var ladder = Enumerable.Range(2, 9).Select(depth => $"depth {depth}: inline {inline[depth]}, rules {named[depth]}");

		TestContext.Current.SendDiagnosticMessage(string.Join("\n", ladder));

		// What a level costs once the ladder is past its first rungs, where a level still changes
		// what the levels around it need.
		var step = inline[4] - inline[3];

		Assert.InRange(step, 1, 8_000);

		for (var depth = 5; depth <= 10; depth++)
			Assert.InRange(inline[depth] - inline[depth - 1], step - step / 4, step + step / 4);

		// And no more than a constant share above the same levels as rules.
		Assert.True(
			inline[10] <= named[10] * 5 / 4,
			$"inline at depth 10 is {inline[10]} characters against {named[10]} through rules");
	}

	static readonly string[] Inputs =
	[
		"()", "(a)", "(a1)", "(a 1)", "(a1-b)", "(a1 -b)", "(a1- b)", "(a 1-b2)", "(ab1-2c)", "(a-1)", "(1a)",
		"(1 a)", "(a1b2-c3)", "(a1b2 -c3)", "(a1b 2-c3)", "(a-b-c)", "(a - b)", "(1-1)", "(a1-1b)", "(-)",
		"(--a)", "(a--1)", "( a )", "(a", "a)", "",
	];

	[Theory]
	[InlineData(2, false)]
	[InlineData(3, false)]
	[InlineData(4, false)]
	[InlineData(2, true)]
	[InlineData(3, true)]
	[InlineData(4, true)]
	public void Inline_levels_answer_as_rules(int depth, bool lexical)
	{
		var expected = Answers(Named(depth), lexical, CarrierKind.Auto, direct: true);

		foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Immediate, CarrierKind.Deferred })
			Assert.Equal(expected, Answers(Inline(depth), lexical, carrier, direct: true));

		Assert.Equal(expected, Answers(Inline(depth), lexical, CarrierKind.Auto, direct: false));
	}

	static string[] Answers(string grammar, bool lexical, CarrierKind carrier, bool direct)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Lexical       = lexical,
			Carrier       = carrier,
			Direct        = direct,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var assembly = EmittedCode.Compile(
			result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static source => source.Text));

		return [.. Inputs.Select(input => Answer(assembly, input))];
	}

	static string Answer(Assembly assembly, string input)
	{
		var (success, value, _, position) = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		// Where it refused and not what it said: a refusal names a rule where the rules are asked
		// for and what the rule reads where the same levels stand inline.
		return success ? $"'{input}': {position} {value}" : $"'{input}': refused at {position}";
	}
}
