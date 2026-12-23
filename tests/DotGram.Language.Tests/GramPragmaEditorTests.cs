using System;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Emit;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Xunit;

namespace DotGram.Language.Tests;

/// <summary>
/// What an editor shows of a grammar's <c>#pragma warning</c> lines (docs/syntax.md §1.1): nothing they
/// cover, as the build shows nothing of it, and the lines themselves coloured.
/// </summary>
public sealed class GramPragmaEditorTests
{
	const string Grammar = "R = 'a'\nparse R\nA = 'x'\n#pragma warning disable once GRAM4018\nB = 'y'\n";

	/// <summary>
	/// A grammar file is shown nothing a line covers, whatever the project makes of the warning, and the rest
	/// as the project's options say: the line is asked first, as the build asks it.
	/// </summary>
	[Theory]
	[InlineData("")]
	[InlineData("warnaserror")]
	[InlineData("GRAM4018=error")]
	[InlineData("GRAM4018=warn")]
	public void A_grammar_file_is_shown_nothing_a_line_covers(string option)
	{
		var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);

		options = option switch
		{
			"warnaserror"    => options.WithGeneralDiagnosticOption(ReportDiagnostic.Error),
			"GRAM4018=error" => options.WithSpecificDiagnosticOptions([new("GRAM4018", ReportDiagnostic.Error)]),
			"GRAM4018=warn"  => options.WithSpecificDiagnosticOptions([new("GRAM4018", ReportDiagnostic.Warn)]),
			_                => options,
		};

		var shown = Assert.Single(
			GramLanguageService.Analyze(Grammar, new GramAnalysisOptions { Build = options }).Diagnostics,
			static one => one.Id == "GRAM4018");

		Assert.Contains("'A'", shown.Message, StringComparison.Ordinal);
		Assert.Equal(option is "warnaserror" or "GRAM4018=error" ? GramSeverity.Error : GramSeverity.Warning, shown.Severity);
	}

	/// <summary>With no project to ask, as a grammar opened alone is analysed, what a line covers is still not shown.</summary>
	[Fact]
	public void A_grammar_with_no_project_is_shown_nothing_a_line_covers()
	{
		var shown = Assert.Single(GramLanguageService.Analyze(Grammar).Diagnostics, static one => one.Id == "GRAM4018");

		Assert.Contains("'A'", shown.Message, StringComparison.Ordinal);
	}

	/// <summary>A grammar in a <c>[Gram]</c> takes the lines inside its string, and the C# file is shown what they leave.</summary>
	[Fact]
	public void A_grammar_in_an_attribute_is_shown_nothing_a_line_in_it_covers()
	{
		var source = SupportEmitter.Attributes + SupportEmitter.EmbeddedAttribute +
			"\n[DotGram.Gram(\"\"\"\n" + Grammar + "\"\"\")]\npartial class Parser { }\n";

		var tree        = CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken);
		var compilation = CSharpCompilation.Create(
			"Host",
			[tree],
			[MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary).WithGeneralDiagnosticOption(ReportDiagnostic.Error));
		var analysis    = Assert.Single(EmbeddedGrammarService.Analyze(
			compilation.GetSemanticModel(tree), tree.GetRoot(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken));
		var shown       = Assert.Single(analysis.Diagnostics, static one => one.Diagnostic.Id == "GRAM4018");

		Assert.Contains("'A'", shown.Diagnostic.Message, StringComparison.Ordinal);
		Assert.Equal(source.IndexOf("A = 'x'", StringComparison.Ordinal), shown.Span.Start);
	}

	[Fact]
	public void A_line_is_coloured_and_its_identifiers_say_what_they_are()
	{
		const string Text = "#pragma warning disable once GRAM4018, GRAM9999 // why\nR = 'a'\nparse R\n";

		var spans = GramLanguageService.Analyze(Text).Classifications.Where(static one => one.Position < Text.IndexOf('\n')).ToList();

		Assert.Equal(
			[
				(0,  28, GramSyntaxKind.Keyword),
				(29, 8,  GramSyntaxKind.Identifier),
				(39, 8,  GramSyntaxKind.Identifier),
				(48, 6,  GramSyntaxKind.Comment),
			],
			spans.Select(static one => (one.Position, one.Length, one.Kind)));
		Assert.Equal("GRAM4018: A rule nothing reaches", spans[1].QuickInfo);
		Assert.Null(spans[2].QuickInfo);
	}
}
