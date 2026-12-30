using System;
using System.Collections.Generic;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Language;
using DotGram.ModeDiff;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The classes benchmarks/DotGram.ModeDiff puts a pair of readings in, on one grammar compiled over tokens and over
/// characters, each row read by the model as well.
/// </summary>
public sealed class ModeDiffClassesTests
{
	const string Grammar = """
		wordboundary = ['a'..'z']
		trivia       = { ' '* }
		Update       = "update" & Lex.Name & "set" & ';'
		Two          = "two" & "+" & "="
		Whole        = "+="
		parse Update
		parse Two
		parse Whole
		namespace Lex
		{
			trivia = none
			Name   = ['a'..'z']+
		}
		""";

	static readonly Lazy<(Assembly Tokens, Assembly Characters)> Pair = new(static () => (Built(true), Built(false)));

	[Theory]
	[InlineData("Update", "update t set ;", Classes.Same)]
	[InlineData("Update", "update t se",    Classes.Kind)]
	[InlineData("Update", "update t sex ;", Classes.Position)]
	[InlineData("Update", "update t !",     Classes.Words)]
	[InlineData("Two",    "two +=",         Classes.Different)]
	public void Each_class_has_its_row(string method, string input, string expected)
	{
		var tokens     = Read(Pair.Value.Tokens, method, input);
		var characters = Read(Pair.Value.Characters, method, input);

		Assert.Equal(expected, Classes.Of(tokens, characters));
	}

	[Fact]
	public void A_reading_given_up_is_counted_apart_and_compared_with_nothing()
	{
		var refused = new Answer("NoMatch", 3, "Expected 'a'.");

		Assert.Equal(Classes.NotRead, Classes.Of(refused, Answer.OverLimit));
		Assert.False(Classes.Disagrees(Answer.OverLimit, refused));
		Assert.False(Classes.MovesEarlier(refused, Answer.OverLimit));
		Assert.False(Classes.LosesWords(refused, Answer.OverLimit));
	}

	[Fact]
	public void The_model_disagrees_only_where_it_reads_and_the_counters_ask_whether_it_agrees()
	{
		var tokens     = new Answer("NoMatch", 5, "Expected 'a'.");
		var characters = new Answer("NoMatch", 4, "Expected more input.");

		Assert.False(Classes.Disagrees(characters, null));
		Assert.False(Classes.Agrees(characters, null));
		Assert.True(Classes.Agrees(characters, characters));
		Assert.True(Classes.Disagrees(characters, tokens));
		Assert.True(Classes.LosesWords(tokens, characters));
		Assert.True(Classes.MovesEarlier(tokens, characters));
	}

	static Assembly Built(bool lexical)
	{
		var result = GramCompiler.Compile(Grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			Lexical       = lexical,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return EmittedCode.Compile(result.Sources[0].Text, "Grammar");
	}

	static Answer Read(Assembly assembly, string method, string input)
	{
		var type  = assembly.GetType("Grammar", throwOnError: true)!;
		var match = type.GetMethod("TryParse" + method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)])!.Invoke(null, [input])!;
		var of    = match.GetType();

		if ((bool)of.GetProperty("IsSuccess")!.GetValue(match)!)
			return new Answer("Success", 0, "");

		var outcome = of.GetProperty("Outcome")!.GetValue(match)!.ToString()!;

		return new Answer(
			outcome == "Incomplete" ? "Starved" : outcome,
			Convert.ToInt64(of.GetProperty("Position")!.GetValue(match), System.Globalization.CultureInfo.InvariantCulture),
			(string?)of.GetProperty("Error")!.GetValue(match) ?? "");
	}
}
