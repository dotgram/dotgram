using System;
using System.Collections.Generic;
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
/// A rule an included grammar reaches through an include of its own, or through a base of its own, is
/// reached, however many assemblies and aliases the chain goes through and however the assemblies are
/// referenced: a grammar a referenced class carries holds what it includes already, and is not given a
/// second copy beside it that nothing reaches.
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

	const string LeafGrammar = "Number : @int = n: ['0'..'9']+ => @(int.Parse(n))\nUnused : @int = n: ['a'..'z']+ => @(1)\nparse Number";

	const string Middle = """
		namespace Chain
		{
			[DotGram.GramInclude(typeof(Lexemes), Alias = "L")]
			[DotGram.Gram("Pairs.gram")]
			public partial class Pairs { }
		}
		""";

	const string MiddleGrammar = "using L;\nPair : @int = a: L.Number & ',' & b: L.Number => @(a * b)\nparse Pair";

	const string Other = """
		namespace Chain
		{
			[DotGram.GramInclude(typeof(Lexemes), Alias = "L")]
			[DotGram.Gram("Others.gram")]
			public partial class Others { }
		}
		""";

	const string OtherGrammar = "Twice : @int = a: L.Number & '+' => @(a + a)\nparse Twice";

	const string Derived = """
		namespace Chain
		{
			[DotGram.Gram("Mid.gram")]
			public partial class Mid : Lexemes { }
		}
		""";

	const string DerivedGrammar = "Pair : @int = a: Lexemes.Number & ',' => @(a)\nparse Pair";

	const string ByAlias = """
		using Chain;

		[DotGram.GramInclude(typeof(Pairs))]
		[DotGram.Gram("using Pairs;\nStart : @int = p: Pair & '!' => @(p)\nparse Start")]
		public partial class ByAlias { }
		""";

	[Fact]
	public void A_rule_reached_only_through_an_alias_of_an_included_grammar_is_not_told_unreached()
	{
		var leaf  = Image("Leaf", Leaf, [], ("Lexemes.gram", LeafGrammar));
		var pairs = Image("Pairs", Middle, [leaf], ("Pairs.gram", MiddleGrammar));

		AssertOneCopy(Report("Host", ByAlias, [leaf, pairs]));
	}

	[Fact]
	public void A_rule_reached_only_through_a_referenced_base_of_a_base_is_not_told_unreached()
	{
		var leaf = Image("Leaf", Leaf, [], ("Lexemes.gram", LeafGrammar));
		var mid  = Image("Mid", Derived, [leaf], ("Mid.gram", DerivedGrammar));

		AssertOneCopy(Report(
			"Host",
			"[DotGram.Gram(\"Start : @int = x: Mid.Pair & y: Mid.Lexemes.Number => @(x + y)\\nparse Start\")] public partial class Host : Chain.Mid { }",
			[leaf, mid]));
	}

	[Fact]
	public void A_project_referenced_as_its_compilation_is_not_walked_into()
	{
		// As a solution hands one project another, and as the generator an editor runs sees it: the
		// classes have syntax, and are the other project's all the same.
		var leaf  = Compiled("Leaf", Leaf, [], ("Lexemes.gram", LeafGrammar)).ToMetadataReference();
		var pairs = Compiled("Pairs", Middle, [leaf], ("Pairs.gram", MiddleGrammar)).ToMetadataReference();

		AssertOneCopy(Generate(
			"Host",
			"[DotGram.GramInclude(typeof(Chain.Pairs))] [DotGram.Gram(\"Start : @int = x: Pairs.Pair => @(x)\\nparse Start\")] public partial class Host { }",
			[leaf, pairs],
			null).Diagnostics);
	}

	[Fact]
	public void Two_referenced_grammars_that_include_one_grammar_each_carry_their_own_copy()
	{
		var leaf   = Image("Leaf", Leaf, [], ("Lexemes.gram", LeafGrammar));
		var pairs  = Image("Pairs", Middle, [leaf], ("Pairs.gram", MiddleGrammar));
		var others = Image("Others", Other, [leaf], ("Others.gram", OtherGrammar));

		var reported = Report(
			"Host",
			"[DotGram.GramInclude(typeof(Chain.Pairs))] [DotGram.GramInclude(typeof(Chain.Others))] " +
			"[DotGram.Gram(\"Start : @int = x: Pairs.Pair & y: Others.Twice => @(x + y)\\nparse Start\")] public partial class Host { }",
			[leaf, pairs, others]);

		Assert.DoesNotContain(reported, static one => one.Id == "GRAM4018" && one.GetMessage().Contains("'Number'"));
	}

	[Fact]
	public void A_grammar_a_referenced_grammar_includes_named_beside_it_is_told_the_path_through_it()
	{
		var leaf  = Image("Leaf", Leaf, [], ("Lexemes.gram", LeafGrammar));
		var pairs = Image("Pairs", Middle, [leaf], ("Pairs.gram", MiddleGrammar));

		var reported = Report(
			"Host",
			"[DotGram.GramInclude(typeof(Chain.Pairs))] [DotGram.Gram(\"Start : @int = x: L.Number => @(x)\\nparse Start\")] public partial class Host { }",
			[leaf, pairs]);

		var undefined = Assert.Single(reported, static one => one.Id == "GRAM3002");

		Assert.Contains("'Pairs.L.Number'", undefined.GetMessage(), StringComparison.Ordinal);
		Assert.DoesNotContain("'@L.Number'", undefined.GetMessage(), StringComparison.Ordinal);

		// What the capture of the name that resolved to nothing would hold is not told of as well.
		Assert.DoesNotContain(reported, static one => one.Id == "GRAM4056");
	}

	/// <summary>
	/// A grammar that includes another for a few of its rules — a <c>find</c> moved out of a grammar into one
	/// of its own, beside it, so that the grammar it came from is read by methods alone — compiles both: the
	/// rules of the included grammar the includer does not reach are not told of there, since the included
	/// grammar answers for its own where it is compiled itself, and a rule of the includer's own that
	/// nothing reaches still is.
	/// </summary>
	[Fact]
	public void A_find_moved_into_a_grammar_that_includes_the_rest_leaves_the_rest_unreported()
	{
		const string source = """
			namespace Moved
			{
				[DotGram.Gram("Host.gram")]
				public static partial class Host
				{
					[DotGram.GramInclude(typeof(Host))]
					[DotGram.Gram("Words.gram")]
					internal static partial class Words { }
				}
			}
			""";

		const string host = """
			trivia = { [' ']* }

			Start = Let* & eof
			Let   = '!' & Lex.Name & ':' & Lex.Segment & "in" & Lex.Segment & ';'

			namespace Lex
			{
				trivia = none

				Name     = ?!Reserved & ['a'..'z'] & ['a'..'z']*
				Reserved = "in" & ?!['a'..'z']
				Segment  = Name | ".."
			}

			parse Start
			""";

		const string words = "Word = Host.Lex.Segment | ';'\nSpare = 'x'\ninternal find Word as FindWords";

		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var compilation  = CSharpCompilation.Create(
			"Moved",
			[CSharpSyntaxTree.ParseText(source, parseOptions, "Moved.cs", cancellationToken: TestContext.Current.CancellationToken)],
			((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
				.Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path)),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		CSharpGeneratorDriver
			.Create(
				[new GramGenerator().AsSourceGenerator()],
				additionalTexts: [new InMemoryFile("Host.gram", host), new InMemoryFile("Words.gram", words)],
				parseOptions: parseOptions)
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var reported, TestContext.Current.CancellationToken);

		Assert.Empty(reported.Where(static one => one.Severity == DiagnosticSeverity.Error));
		Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static one => one.Severity == DiagnosticSeverity.Error));

		var unreached = Assert.Single(reported, static one => one.Id == "GRAM4018");

		Assert.Contains("'Spare'", unreached.GetMessage(), StringComparison.Ordinal);
		Assert.Equal("Words.gram", unreached.Location.GetLineSpan().Path);
	}

	/// <summary>No copy of Lexemes nothing reaches: Number unreported, Unused told of at most once.</summary>
	static void AssertOneCopy(IEnumerable<Diagnostic> reported)
	{
		var unreached = reported.Where(static one => one.Id == "GRAM4018").Select(static one => one.GetMessage()).ToArray();

		Assert.DoesNotContain(unreached, static message => message.Contains("'Number'", StringComparison.Ordinal));
		Assert.True(unreached.Count(static message => message.Contains("'Unused'", StringComparison.Ordinal)) <= 1, string.Join("\n", unreached));
	}

	static ImmutableArray<Diagnostic> Report(string name, string source, MetadataReference[] references)
	{
		return Generate(name, source, references, null).Diagnostics;
	}

	static MetadataReference Image(string name, string source, MetadataReference[] references, (string Path, string Text) file)
	{
		using var stream = new MemoryStream();

		var emitted = Compiled(name, source, references, file).Emit(stream, cancellationToken: TestContext.Current.CancellationToken);

		Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error)));

		return MetadataReference.CreateFromImage(stream.ToArray());
	}

	/// <summary>A library compiled with the generator, its grammar sound.</summary>
	static Compilation Compiled(string name, string source, MetadataReference[] references, (string Path, string Text) file)
	{
		var (output, diagnostics) = Generate(name, source, references, file);

		Assert.Empty(diagnostics.Where(static one => one.Severity != DiagnosticSeverity.Info && one.Id != "GRAM4018"));

		return output;
	}

	static (Compilation Output, ImmutableArray<Diagnostic> Diagnostics) Generate(
		string name, string source, MetadataReference[] references, (string Path, string Text)? file)
	{
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var compilation  = CSharpCompilation.Create(
			name,
			[CSharpSyntaxTree.ParseText(source, parseOptions, name + ".cs", cancellationToken: TestContext.Current.CancellationToken)],
			((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
				.Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
				.Concat(references),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		CSharpGeneratorDriver
			.Create(
				[new GramGenerator().AsSourceGenerator()],
				additionalTexts: file is { } one ? [new InMemoryFile(one.Path, one.Text)] : [],
				parseOptions: parseOptions)
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var reported, TestContext.Current.CancellationToken);

		return (output, reported);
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
