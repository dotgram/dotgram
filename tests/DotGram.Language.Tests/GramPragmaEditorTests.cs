using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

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
		Assert.Equal("GRAM9999: not an identifier this generator reports", spans[2].QuickInfo);
	}

	/// <summary>
	/// What an editor shows of a grammar with <c>#pragma warning</c> lines is what the generator reports of it
	/// less what they cover: a pair's reach ends at its restore, a once's at the rule after it, a line that
	/// names no identifier covers every one, one that names what nothing reports is warned of, and a line the
	/// grammar refuses is refused alone, with no error of the parser's beside it.
	/// </summary>
	[Theory]
	[InlineData("#pragma warning disable GRAM4018 // why\nA = 'x'\n#pragma warning restore GRAM4018\nB = 'y'\n", "GRAM4018 'B'")]
	[InlineData("#pragma warning disable once GRAM4018\nA = 'x'\nB = 'y'\n", "GRAM4018 'B'")]
	[InlineData("#pragma warning disable\nA = 'x'\nB = 'y'\n", "")]
	[InlineData("A = 'x'\n#pragma warning disable GRAM9999\n", "GRAM4018 'A'|GRAM4076 'GRAM9999'")]
	[InlineData("#pragma warning bogus GRAM4018\nA = 'x'\n", "GRAM2030 '#pragma warning bogus'")]
	[InlineData("#pragma warning disable GRAM4018,\nA = 'x'\n", "GRAM2030 ','")]
	[InlineData("#pragma warning restore once GRAM4018\nA = 'x'\n", "GRAM2030 'once'")]
	[InlineData("A = 'x' #pragma warning disable GRAM4018\n", "GRAM2030 'start of its line'")]
	public void A_grammar_is_shown_what_the_generator_reports_and_the_lines_leave(string lines, string expected)
	{
		var text     = "R = 'a'\nparse R\n" + lines;
		var shown    = GramLanguageService.Analyze(text).Diagnostics;
		var reported = GramCompiler.Compile(text, new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance }).Diagnostics
			.Where(static one => !one.Suppressed)
			.ToList();

		Assert.Equal(
			reported.Select(static one => (one.Id, one.Position, one.Message)),
			shown.Select(static one => (one.Id, one.Position, one.Message)));

		var wanted = expected.Length == 0 ? [] : expected.Split('|');

		Assert.Equal(wanted.Length, shown.Count);

		foreach (var (diagnostic, one) in shown.OrderBy(static one => one.Id, StringComparer.Ordinal).Zip(wanted))
		{
			var id = one.Substring(0, one.IndexOf(' '));

			Assert.Equal(id, diagnostic.Id);
			Assert.Contains(one.Substring(id.Length + 2, one.Length - id.Length - 3), diagnostic.Message, StringComparison.Ordinal);
		}
	}

	/// <summary>
	/// Completion does not open on a <c>#pragma warning</c> line, wherever the caret is past its <c>#</c>: the line
	/// names diagnostics, and the rules and words a list would offer are none of them. The line is told as the
	/// lexer tells it, so a count over a binding named <c>$pragma</c> at the start of a line is still a name.
	/// </summary>
	[Theory]
	[InlineData("#pragma warning dis|able GRAM4018\nR = 'a'\nparse R\n", false)]
	[InlineData("#pragma warning disable GRA|M4018\nR = 'a'\nparse R\n", false)]
	[InlineData("#pragma warning disable once GRAM4018, GR|\nR = 'a'\nparse R\n", false)]
	[InlineData("\t#pragma warning restore GRAM4018|\nR = 'a'\nparse R\n", false)]
	[InlineData("#pragma bog|\nR = 'a'\nparse R\n", false)]
	[InlineData("R = 'a'\nparse R\n#pragma warning disable GRAM4018\nR|", true)]
	[InlineData("R = $pragma: 'a' & 'b'{\n#pragm|a }\nparse R\n", true)]
	public void Completion_does_not_open_on_a_pragma_line(string marked, bool opens)
	{
		var position = marked.IndexOf('|');
		var text     = marked.Remove(position, 1);
		var provider = new StandaloneGramCompletionProvider(GramLanguageService.Analyze(text));

		Assert.Equal(opens, provider.Start(text, position) is not null);
	}

	/// <summary>The same in a grammar embedded in C#: the line is read in the grammar's own text.</summary>
	[Fact]
	public async Task Completion_does_not_open_on_a_pragma_line_of_an_embedded_grammar()
	{
		var folder   = Path.Combine(PlaygroundSnapshotTests.SourceRoot(), "tests", "DotGram.VisualStudio.Tests", "Playground");
		var original = File.ReadAllText(Path.Combine(folder, PlaygroundEmbedded.FileName));
		var newLine  = original.Contains("\r\n") ? "\r\n" : "\n";
		var anchor   = "trivia = [' ' | '\\t']*" + newLine;
		var at       = original.IndexOf(anchor, StringComparison.Ordinal);

		Assert.True(at >= 0);

		var text     = original.Insert(at + anchor.Length, "\t#pragma warning disable once GRAM4018 // why" + newLine);
		var view     = await PlaygroundEmbedded.ViewAsync(text, folder, TestContext.Current.CancellationToken);
		var provider = new EmbeddedGramCompletionProvider(view);
		var line     = text.IndexOf("#pragma warning disable once", StringComparison.Ordinal);

		Assert.Null(provider.Start(text, line + "#pragma warning dis".Length));
		Assert.Null(provider.Start(text, line + "#pragma warning disable once GRAM40".Length));
		Assert.NotNull(provider.Start(text, text.IndexOf("& right: Product", StringComparison.Ordinal) + "& right: Prod".Length));
	}
}
