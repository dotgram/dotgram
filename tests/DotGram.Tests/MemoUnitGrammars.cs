using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;

using DotGram.Generation;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace DotGram.Tests;

/// <summary>
/// The grammars that ship and are read over tokens, run through a generator a test has set: with
/// the memo of units or without, measured or not (<c>Machine.MemoUnits.cs</c>).
/// </summary>
/// <remarks>
/// A package's own sources, as they stand in the repository, and the grammar asked for: what comes
/// out is what the package's build would generate under the same switches, which no build has.
/// One grammar of a package with several leaves the other hosts without theirs, so such a
/// compilation generates and is not compiled; a package with one grammar compiles whole.
/// </remarks>
static class MemoUnitGrammars
{
	/// <summary>
	/// One grammar: what the tables call it, its package, the grammar file where it has one, and its host
	/// class; and where its sources are not the package's folder under <c>src/</c>, those sources: folders and
	/// files, from the repository's root. A grammar file of <c>*.gram</c> is every one of the package's folder, for
	/// a package whose grammars include each other.
	/// </summary>
	public sealed record Shipped(string Name, string Package, string? File, string Host, IReadOnlyList<string>? Sources = null);

	public static readonly Shipped TransactSql = new("T-SQL", "DotGram.Sql", "TransactSql/TransactSql.gram", "TransactSqlParser");
	public static readonly Shipped Standard    = new("SQL:2023", "DotGram.Sql", "Standard/SqlStandard.gram", "SqlStandardParser");
	public static readonly Shipped Sql92       = new("SQL-92", "DotGram.Sql", "Standard/SqlStandard92.gram", "Sql92Parser");
	public static readonly Shipped PostgreSql  = new("PostgreSQL", "DotGram.Sql", "PostgreSql/PostgreSql.gram", "PostgreSqlParser");
	public static readonly Shipped Query       = new("QL", "DotGram.QueryLanguage", "QueryLanguage.gram", "QlGrammar");
	public static readonly Shipped Expression  = new("EL", "DotGram.ExpressionLanguage", null, "ExpressionParser");

	public static readonly IReadOnlyList<Shipped> All = [TransactSql, Standard, Sql92, PostgreSql, Query, Expression];

	public static Shipped Named(string name)
	{
		return All.Single(one => one.Name == name);
	}

	/// <summary>What a generator made of one grammar: the compilation with it, the text of the host's own parser, and the lines of its report where one was asked for.</summary>
	public sealed record Generated(Compilation Output, string Parser, IReadOnlyList<string> Report, ImmutableArray<Diagnostic> Reported);

	/// <summary>One grammar through a generator set as asked.</summary>
	/// <param name="units">The budget of the memo of units, or null for none.</param>
	/// <param name="measured">Whether a reading's work is told to a hook.</param>
	/// <param name="reported">Whether the full report is written into the parser, the units' lines with it.</param>
	public static Generated Generate(Shipped grammar, int? units, bool measured = false, bool reported = false)
	{
		var root  = Path.Combine(SourceRoot.Directory, "src", grammar.Package);
		var parse = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
		var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(Usings, parse, "Usings.cs") };

		foreach (var source in grammar.Sources?.Select(static one => Path.Combine(SourceRoot.Directory, one)) ?? [root])
		{
			var files = Directory.Exists(source) ? Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories) : [source];

			foreach (var file in files.OrderBy(static one => one, StringComparer.Ordinal))
			{
				var relative = Path.GetRelativePath(source, file).Replace('\\', '/');

				if (!relative.StartsWith("obj/", StringComparison.Ordinal) && !relative.StartsWith("bin/", StringComparison.Ordinal))
					trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(file), parse, file));
			}

			if (Directory.Exists(source))
			{
				foreach (var shared in SourceRoot.AddedByBuild(source))
					trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(shared), parse, shared));
			}
		}

		// What the process has loaded and the rest of the framework it runs on, which a package may name without this
		// process having loaded it; not the package itself, every type of which is here in source.
		var named      = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { grammar.Package };
		var references = new List<MetadataReference>();

		foreach (var path in EmittedCode.References.Select(static reference => reference.Display!)
			.Concat(((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)))
		{
			if (named.Add(Path.GetFileNameWithoutExtension(path)))
				references.Add(MetadataReference.CreateFromFile(path));
		}

		var compilation = CSharpCompilation.Create(
			grammar.Package + ".Units",
			trees,
			references,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

		var grammars = grammar.File switch
		{
			null     => [],
			"*.gram" => Directory.GetFiles(root, "*.gram").OrderBy(static one => one, StringComparer.Ordinal).ToArray(),
			_        => new[] { Path.Combine(root, grammar.File) },
		};

		var texts = grammars.Select(static one => (AdditionalText)new InMemoryFile(one, File.ReadAllText(one))).ToArray();

		CSharpGeneratorDriver
			.Create(
				[new GramGenerator { MemoUnitBudget = units, MeasureUnitWork = measured }.AsSourceGenerator()],
				additionalTexts: texts,
				parseOptions: parse,
				optionsProvider: new Options(reported))
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

		var parser = output.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("." + grammar.Host + ".g.cs", StringComparison.Ordinal));

		// The report is a file of comments, a host after another, each begun by the line that names it.
		var report = new List<string>();
		var mine   = false;

		foreach (var tree in output.SyntaxTrees.Where(static tree => tree.FilePath.EndsWith(".DotGramReportDetail.g.cs", StringComparison.Ordinal)))
			foreach (var line in tree.ToString().Split('\n').Select(static line => line.TrimEnd('\r')))
			{
				if (line.Contains("DotGram: ", StringComparison.Ordinal))
					mine = line.Contains("." + grammar.Host + ", mode=", StringComparison.Ordinal);
				else if (mine && line.StartsWith("// ", StringComparison.Ordinal))
					report.Add(line.Substring(3));
			}

		return new Generated(output, parser.ToString(), report, diagnostics);
	}

	/// <summary>The namespaces a project of the repository has without naming them.</summary>
	const string Usings =
		"global using System;\n" +
		"global using System.Collections.Generic;\n" +
		"global using System.IO;\n" +
		"global using System.Linq;\n" +
		"global using System.Net.Http;\n" +
		"global using System.Threading;\n" +
		"global using System.Threading.Tasks;\n";

	sealed class InMemoryFile(string path, string text) : AdditionalText
	{
		public override string Path { get; } = path;

		public override SourceText GetText(CancellationToken cancellationToken = default)
		{
			return SourceText.From(text);
		}
	}

	sealed class Options(bool reported) : AnalyzerConfigOptionsProvider
	{
		public override AnalyzerConfigOptions GlobalOptions { get; } = new Global(reported);

		public override AnalyzerConfigOptions GetOptions(SyntaxTree tree)
		{
			return GlobalOptions;
		}

		public override AnalyzerConfigOptions GetOptions(AdditionalText textFile)
		{
			return GlobalOptions;
		}
	}

	sealed class Global(bool reported) : AnalyzerConfigOptions
	{
		public override bool TryGetValue(string key, out string value)
		{
			value = key switch
			{
				"build_property.DotGramReportGeneration" when reported => "full",

				// Each asked for is generated here: a parser kept from another test's compilation would carry no report.
				"build_property.DotGramNoCache" => "true",
				_ => "",
			};

			return value.Length > 0;
		}
	}
}
