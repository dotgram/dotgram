using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar.Emit;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Folding whitespace in a nest: a comment that may hold comments, with whitespace written as an
/// optional run ended by a line break and then a run of the same spaces (<c>Machine.Doom.Apart.cs</c>,
/// the shared run). Written so, the comment is no place; each form below that the argument does not
/// cover keeps it one.
/// </summary>
/// <remarks>
/// Generated and not compiled, with the full report: a place is a name on a sites line of it.
/// </remarks>
public sealed class SharedRunPlaceTests
{
	/// <summary>The grammar, with the whitespace rule left open; trivia as given.</summary>
	static string Grammar(string space, string trivia = "none")
	{
		return
			"using System;\n" +
			"[DotGram.Gram(\"\"\"\n" +
			$"\ttrivia = {trivia}\n" +
			"\tStart   = Comment & '!'\n" +
			"\tComment = '(' & Space? & (Content & Space?)* & ')'\n" +
			"\tContent = { ['a'..'z']+ } | Comment\n" +
			$"\tSpace   = {space}\n" +
			"\tparse Start\n" +
			"\t\"\"\")]\n" +
			"public partial class Parser\n" +
			"{\n" +
			"\tstatic bool Flag = true;\n" +
			"\tstatic bool Host(ReadOnlySpan<char> input, ref int pos) { return true; }\n" +
			"}\n";
	}

	/// <summary>Folding whitespace as RFC 5322 writes it: spaces, or spaces, a line break and spaces.</summary>
	const string Folding = "(' '* & \"\\r\\n\")? & { ' '+ }";

	[Fact]
	public void Folding_whitespace_in_a_nest_is_no_place()
	{
		Assert.Empty(Places(Grammar(Folding)));

		// And the comment recurs, so that it is the readings that take it out and not its calls.
		Assert.Contains("Comment", Places(Grammar(Folding), keeping: true));
	}

	[Fact]
	public void The_run_in_braces_may_read_nothing()
	{
		// Begun by a mark, so that the whitespace itself still reads something.
		Assert.Empty(Places(Grammar("'~' & (' '* & \"\\r\\n\")? & { ' '* }")));
	}

	[Theory]
	// What ends the optional may read nothing: a take that reads only spaces ends where the reading without it does.
	[InlineData("(' '* & '\\r'?)? & { ' '+ }")]
	// What ends the optional may begin with a space: the spaces inside it may stop short of the end of the run.
	[InlineData("(' '* & ' ')? & { ' '+ }")]
	// The run after it is not in braces: it gives spaces back, and has readings of its own.
	[InlineData("(' '* & \"\\r\\n\")? & ' '+")]
	// The run after it is of other characters than the one inside.
	[InlineData("(' '* & \"\\r\\n\")? & { [' ' | '\\t']+ }")]
	// A guard after the line break: what the optional reads is not the text's alone.
	[InlineData("(' '* & \"\\r\\n\" & when @(Flag))? & { ' '+ }")]
	// A recognizer of the host after the line break, likewise.
	[InlineData("(' '* & \"\\r\\n\" & @Host)? & { ' '+ }")]
	public void A_form_the_argument_does_not_cover_stays_a_place(string space)
	{
		Assert.Contains("Comment", Places(Grammar(space)));
	}

	[Fact]
	public void A_recovery_on_the_optional_leaves_no_place_to_take_out()
	{
		// With a repetition that recovers, the comment does not recur to begin with, so its readings are never
		// asked about; the walk refuses a recovering optional all the same.
		Assert.Empty(Places(Grammar("(' '* & \"\\r\\n\")? recover ';' & { ' '+ }"), keeping: true));
	}

	[Fact]
	public void A_seam_between_the_parts_keeps_the_place()
	{
		// Trivia of tabs, which neither run begins with: the seam read between the optional and the run, and
		// between the spaces and the line break, is what the argument has no room for.
		Assert.Contains("Comment", Places(Grammar(Folding, trivia: "'\\t'*")));
	}

	/// <summary>The rules the sites lines of the report name: the places, or with <paramref name="keeping"/> every rule that recurs.</summary>
	static HashSet<string> Places(string source, bool keeping = false)
	{
		var parse       = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var references  = LoadedAssemblies.Referable().Select(static assembly => MetadataReference.CreateFromFile(assembly.Location));
		var compilation = CSharpCompilation.Create(
			"SharedRunPlaces",
			[CSharpSyntaxTree.ParseText(source, parse)],
			references,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		Machine.KeepsPlacesEndingApart.Value = keeping;

		GeneratorDriverRunResult run;

		try
		{
			run = CSharpGeneratorDriver
				.Create([new GramGenerator().AsSourceGenerator()], parseOptions: parse, optionsProvider: new Full())
				.RunGenerators(compilation, TestContext.Current.CancellationToken)
				.GetRunResult();
		}
		finally
		{
			Machine.KeepsPlacesEndingApart.Value = false;
		}

		Assert.DoesNotContain(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);

		var detail = run.GeneratedTrees.Single(static tree => tree.FilePath.EndsWith(".DotGramReportDetail.g.cs", StringComparison.Ordinal)).ToString();
		var names  = new HashSet<string>(StringComparer.Ordinal);

		foreach (var line in detail.Split('\n').Select(static line => line.TrimEnd('\r')))
			if (line.StartsWith("// sites ", StringComparison.Ordinal))
				names.UnionWith(line.Substring(line.LastIndexOf(": ", StringComparison.Ordinal) + 2).Split(", "));

		return names;
	}

	sealed class Full : AnalyzerConfigOptionsProvider
	{
		public override AnalyzerConfigOptions GlobalOptions { get; } = new Options();

		public override AnalyzerConfigOptions GetOptions(SyntaxTree tree)
		{
			return GlobalOptions;
		}

		public override AnalyzerConfigOptions GetOptions(AdditionalText textFile)
		{
			return GlobalOptions;
		}
	}

	sealed class Options : AnalyzerConfigOptions
	{
		public override bool TryGetValue(string key, out string value)
		{
			value = key switch
			{
				"build_property.DotGramReportGeneration" => "full",
				"build_property.DotGramNoCache"          => "true",
				_                                        => "",
			};

			return value.Length > 0;
		}
	}
}
