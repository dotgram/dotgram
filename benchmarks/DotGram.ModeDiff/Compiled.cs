using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

using DotGram.Generation;
using DotGram.Grammar.Model;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace DotGram.ModeDiff;

/// <summary>
/// A package of a checkout compiled in memory through the generator this tool was built with, as its build compiles it
/// (net10.0); the hosts named are compiled over characters instead of tokens.
/// </summary>
sealed class Compiled
{
	const string Usings = """
		global using System;
		global using System.Collections.Generic;
		global using System.IO;
		global using System.Linq;
		global using System.Net.Http;
		global using System.Threading;
		global using System.Threading.Tasks;
		""";

	static readonly string[] Symbols =
	[
		"NET", "NETCOREAPP", "NET10_0", "NET10_0_OR_GREATER", "NET9_0_OR_GREATER", "NET8_0_OR_GREATER",
		"NET7_0_OR_GREATER", "NET6_0_OR_GREATER", "NET5_0_OR_GREATER", "NETCOREAPP3_0_OR_GREATER",
	];

	/// <summary>The assembly compiled, on disk, for the workers to load.</summary>
	public required string Path { get; init; }

	/// <summary>The graph each host's grammar compiled to, by the host's full name.</summary>
	public required IReadOnlyDictionary<string, RecognitionGraph> Graphs { get; init; }

	public static Compiled Package(string root, string directory, IReadOnlyCollection<string> overCharacters, string into)
	{
		var project = System.IO.Path.Combine(root, directory);
		var parse   = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview).WithPreprocessorSymbols(Symbols);
		var trees   = Sources(root, project)
			.Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), parse, path))
			.Append(CSharpSyntaxTree.ParseText(Usings, parse, "Usings.cs"))
			.ToList();
		var files   = Directory.EnumerateFiles(project, "*.gram", SearchOption.AllDirectories)
			.Order(StringComparer.Ordinal)
			.Select(static path => (AdditionalText)new GrammarFile(path))
			.ToArray();
		var graphs  = new Dictionary<string, RecognitionGraph>(StringComparer.Ordinal);
		var turned  = new HashSet<string>(StringComparer.Ordinal);
		var name    = System.IO.Path.GetFileName(directory) + (overCharacters.Count == 0 ? ".Tokens" : ".Characters");

		var compilation = CSharpCompilation.Create(
			name,
			trees,
			References(),
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				optimizationLevel:      OptimizationLevel.Release,
				nullableContextOptions: NullableContextOptions.Enable,
				allowUnsafe:            true,
				concurrentBuild:        true));

		GramGenerator.Probing.Value = new GramGenerator.Probe(
			options =>
			{
				if (!overCharacters.Contains(options.ClassName))
					return;

				options.Lexical = false;

				lock (turned)
					turned.Add(options.ClassName);
			},
			(options, compiled) =>
			{
				var host = string.IsNullOrEmpty(options.Namespace) ? options.ClassName : $"{options.Namespace}.{options.ClassName}";

				lock (graphs)
					if (compiled.Graph is { } graph)
						graphs[host] = graph;
			});

		try
		{
			CSharpGeneratorDriver
				.Create([new GramGenerator().AsSourceGenerator()], additionalTexts: files, parseOptions: parse)
				.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generated);

			Check(name, "generate", generated);

			if (turned.Count != overCharacters.Count)
				throw new InvalidOperationException($"{name}: hosts asked over characters and never compiled: {string.Join(", ", overCharacters.Except(turned))}");

			using var stream = new MemoryStream();

			Check(name, "emit", output.Emit(stream).Diagnostics);

			var file = System.IO.Path.Combine(into, name + ".dll");

			File.WriteAllBytes(file, stream.ToArray());

			return new Compiled { Path = file, Graphs = graphs };
		}
		finally
		{
			GramGenerator.Probing.Value = null;
		}
	}

	static void Check(string name, string step, ImmutableArray<Diagnostic> diagnostics)
	{
		var errors = diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error).Take(20).ToList();

		if (errors.Count > 0)
			throw new InvalidOperationException($"{name}: {step} failed:\n{string.Join("\n", errors)}");
	}

	/// <summary>
	/// The package's own sources, but those its project removes, and the shared ones its properties add
	/// (Directory.Build.targets).
	/// </summary>
	static IEnumerable<string> Sources(string root, string project)
	{
		var text    = File.ReadAllText(Directory.EnumerateFiles(project, "*.csproj").Single());
		var removed = Regex.Matches(text, "<Compile\\s+Remove=\"([^\"]+)\"")
			.Select(match => System.IO.Path.GetFullPath(System.IO.Path.Combine(project, match.Groups[1].Value.Replace('\\', System.IO.Path.DirectorySeparatorChar))))
			.ToHashSet(StringComparer.Ordinal);

		var own = Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
			.Where(path => !removed.Contains(System.IO.Path.GetFullPath(path)))
			.Where(static path => !path.Contains($"{System.IO.Path.DirectorySeparatorChar}obj{System.IO.Path.DirectorySeparatorChar}", StringComparison.Ordinal))
			.Where(static path => !path.Contains($"{System.IO.Path.DirectorySeparatorChar}bin{System.IO.Path.DirectorySeparatorChar}", StringComparison.Ordinal))
			.Order(StringComparer.Ordinal);

		foreach (var path in own)
			yield return path;

		if (text.Contains("<DotGramWalksDeep>true", StringComparison.Ordinal))
			yield return System.IO.Path.Combine(root, "src", "Shared", "WalkStack.cs");

		if (text.Contains("<DotGramQuotesInput>true", StringComparison.Ordinal))
			yield return System.IO.Path.Combine(root, "src", "DotGram", "Grammar", "RefusalText.cs");
	}

	static ImmutableArray<MetadataReference> References()
	{
		var framework = System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!;

		return
		[
			.. Directory.EnumerateFiles(framework, "*.dll")
				.Where(IsManaged)
				.Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path)),
		];
	}

	static bool IsManaged(string path)
	{
		try
		{
			AssemblyName.GetAssemblyName(path);

			return true;
		}
		catch (BadImageFormatException)
		{
			return false;
		}
	}

	sealed class GrammarFile(string path) : AdditionalText
	{
		public override string Path { get; } = path;

		public override SourceText GetText(System.Threading.CancellationToken cancellationToken = default)
		{
			return SourceText.From(File.ReadAllText(Path));
		}
	}
}
