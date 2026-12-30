using System;
using System.Collections.Generic;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;
using DotGram.ModeDiff;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The classes benchmarks/DotGram.ModeDiff puts a pair of readings in, on one grammar compiled over tokens and over
/// characters: both read as the tool reads them, and the model, which agrees with the reading over characters.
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

	static readonly Lazy<RecognitionGraph> Graph = new(static () => Graphs.Built(Grammar));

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
		var rule       = Readers.Published(Graph.Value, "Parse" + method);
		var model      = Readers.Model(Graph.Value, rule, input, characters).Answer;

		Assert.Equal(expected, Classes.Of(tokens, characters));
		Assert.True(Classes.Agrees(characters, model), $"the model: {model}, over characters: {characters}");
	}

	[Fact]
	public void A_reading_not_made_is_counted_apart_and_compared_with_nothing()
	{
		var refused = new Answer("NoMatch", 3, "Expected 'a'.");

		Assert.Equal(Classes.NotRead, Classes.Of(refused, Answer.Excluded));
		Assert.False(Classes.Disagrees(Answer.Excluded, refused));
		Assert.False(Classes.MovesEarlier(refused, Answer.Excluded));
		Assert.False(Classes.LosesWords(refused, Answer.Excluded));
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
		return Readers.Parser(assembly, "Grammar", "TryParse" + method)(input);
	}
}
