using System;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;
using DotGram.Tests;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Xunit;

namespace DotGram.Language.Tests;

/// <summary>
/// The editor reads a chain of calls ten thousand long on a stack of one megabyte: a
/// <c>.gram</c> document, and a grammar in the C# document of its host (<see cref="DeepChains"/>).
/// </summary>
[Trait("Stack", "small")]
public sealed class DeepChainAnalysisTests
{
	/// <summary>Every shape; at push depth four of them, drawn from the commit.</summary>
	public static TheoryData<string> Names()
	{
		return [.. TestDepth.Some($"{nameof(DeepChainAnalysisTests)}.{nameof(A_long_chain_of_calls_is_analyzed_on_a_small_stack)}", [.. DeepChains.Shapes.Keys], push: 4, "shapes")];
	}

	/// <summary>A standalone document: binding, classification, symbols, diagnostics.</summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void A_long_chain_of_calls_is_analyzed_on_a_small_stack(string shape)
	{
		var grammar  = DeepChains.Shapes[shape](DeepChains.Depth);
		var document = DeepChains.OnSmallStack(() => GramLanguageService.Analyze(grammar));

		Assert.DoesNotContain(document.Diagnostics, static d => d.Severity == GramSeverity.Error);
		Assert.NotEmpty(document.Symbols);
	}

	/// <summary>The same grammar in a <c>[Gram]</c> attribute, read the way the editor reads its host.</summary>
	[Fact]
	public void A_long_chain_of_calls_in_a_host_class_is_analyzed_on_a_small_stack()
	{
		var grammar = DeepChains.Shapes["guard"](DeepChains.Depth);
		var source  =
			"namespace DotGram { sealed class GramAttribute(string text) : System.Attribute; }\n\n" +
			"[DotGram.Gram(\"\"\"\n" + grammar + "\"\"\")]\npartial class Deep;\n";

		var tree        = CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken);
		var compilation = CSharpCompilation.Create(
			"Host", [tree], [MetadataReference.CreateFromFile(typeof(Attribute).Assembly.Location)]);

		var analyses = DeepChains.OnSmallStack(() =>
			EmbeddedGrammarService.Analyze(compilation.GetSemanticModel(tree), tree.GetRoot()).ToArray());

		var analysis = Assert.Single(analyses);

		Assert.DoesNotContain(analysis.Diagnostics, static d => d.Diagnostic.Severity == GramSeverity.Error);
	}

	/// <summary>
	/// A string at an embedded DSL site read against such a grammar: answered, on the stack the
	/// editor gives it.
	/// </summary>
	/// <remarks>
	/// The site interpreter keeps what is left to do on the heap, so a chain of calls as deep as
	/// the grammar makes it costs it no stack.
	/// </remarks>
	[Fact]
	public void A_site_read_against_a_long_chain_of_calls_is_answered_on_a_small_stack()
	{
		var grammar = DeepChains.Shapes["sequence"](DeepChains.Depth);
		var (parsed, graph) = DeepChains.OnSmallStack(() =>
		{
			var read = GramParser.Parse(GramLexer.Tokenize(grammar, RoslynCSharpScanner.Instance));

			return (read, DslGrammarNormalizer.Normalize(GrammarBinder.Bind(read.File), []));
		});

		Assert.Empty(parsed.Diagnostics);
		Assert.Empty(graph.Diagnostics);

		var publication = Assert.Single(
			graph.Publications, static one => !DslGrammarNormalizer.IsToolingPublication(one));

		var result = DeepChains.OnSmallStack(() =>
			DslRecognitionTrace.Recognize(graph, publication, new string('x', DeepChains.Depth + 1)));

		Assert.Equal(DslRecognitionStatus.Success, result.Status);
	}
}
