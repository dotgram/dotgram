using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;

using DotGram.Generation;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule an included grammar reaches through an include of its own is reached, however many
/// assemblies and aliases the chain of includes goes through.
/// </summary>
public sealed class TransitiveIncludeReachTests
{
	const string Leaf = """
		namespace Chain
		{
			[DotGram.Gram("Lexemes.gram")]
			public partial class Lexemes { }
		}
		""";

	const string Middle = """
		namespace Chain
		{
			[DotGram.GramInclude(typeof(Lexemes), Alias = "L")]
			[DotGram.Gram("Pairs.gram")]
			public partial class Pairs { }
		}
		""";

	const string Host = """
		using Chain;

		[DotGram.GramInclude(typeof(Pairs))]
		[DotGram.Gram("using Pairs;\nStart : @int = p: Pair & '!' => @(p)\nparse Start")]
		public partial class ByAlias { }
		""";

	[Fact]
	public void A_rule_reached_only_through_an_alias_of_an_included_grammar_is_not_told_unreached()
	{
		var leaf = Build("Leaf", Leaf, [], ("Lexemes.gram", "Number : @int = n: ['0'..'9']+ => @(int.Parse(n))\nparse Number"));
		var pair = Build("Pairs", Middle, [leaf], ("Pairs.gram", "using L;\nPair : @int = a: L.Number & ',' & b: L.Number => @(a * b)\nparse Pair"));

		Assert.Empty(Report("Host", Host, [leaf, pair]).Where(static one => one.Id == "GRAM4018"));
	}

	static ImmutableArray<Diagnostic> Report(string name, string source, byte[][] references)
	{
		Run(name, source, references, null, out var diagnostics);

		return diagnostics;
	}

	static byte[] Build(string name, string source, byte[][] references, (string Path, string Text) file)
	{
		var image = Run(name, source, references, file, out var diagnostics);

		Assert.Empty(diagnostics.Where(static one => one.Severity != DiagnosticSeverity.Info));

		return image;
	}

	static byte[] Run(
		string name, string source, byte[][] references, (string Path, string Text)? file, out ImmutableArray<Diagnostic> reported)
	{
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var compilation  = CSharpCompilation.Create(
			name,
			[CSharpSyntaxTree.ParseText(source, parseOptions, name + ".cs", cancellationToken: TestContext.Current.CancellationToken)],
			((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
				.Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
				.Concat(references.Select(static image => MetadataReference.CreateFromImage(image))),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		CSharpGeneratorDriver
			.Create(
				[new GramGenerator().AsSourceGenerator()],
				additionalTexts: file is { } one ? [new InMemoryFile(one.Path, one.Text)] : [],
				parseOptions: parseOptions)
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out reported, TestContext.Current.CancellationToken);

		using var stream = new MemoryStream();

		var emitted = output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);

		Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error)));

		return stream.ToArray();
	}

	sealed class InMemoryFile(string path, string text) : AdditionalText
	{
		public override string Path { get; } = path;

		public override SourceText GetText(CancellationToken cancellationToken = default)
		{
			return SourceText.From(text);
		}
	}
}
