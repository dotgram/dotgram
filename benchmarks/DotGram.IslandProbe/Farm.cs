using System.Diagnostics;
using System.Globalization;
using System.Runtime.Loader;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Language;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace IslandProbe;

/// <summary>One grammar's two parsers (methods and engine), compiled into a collectible context.</summary>
sealed class Parsers
{
	public Func<string, string>? Methods, Engine;
	public string Refused = "";
	public string Notes = "";
}

static class Farm
{
	static readonly CSharpParseOptions Parse = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);

	const string Host = """
		public static string ProbeParse(string input)
		{
			var m = TryParseStart(input);

			return m.IsSuccess ? "ok|" + m.Value : "no|" + m.Position + "|" + m.Outcome + "|" + m.Error;
		}
		""";

	public static Parsers Build(string gram, out AssemblyLoadContext context)
	{
		var result = new Parsers();
		var trees  = new List<SyntaxTree>
		{
			CSharpSyntaxTree.ParseText(GramCompiler.EmitMarkerAttributes().Text, Parse, "zz-markers.cs", Encoding.UTF8),
			CSharpSyntaxTree.ParseText(SupportEmitter.EmbeddedAttribute, Parse, "zz-embedded.cs", Encoding.UTF8),
		};
		var notes = new SortedSet<string>(StringComparer.Ordinal);

		foreach (var engine in new[] { false, true })
		{
			var name    = engine ? "GE" : "GM";
			var options = new GramCompilerOptions
			{
				ClassName      = name,
				Direct         = !engine,
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			};
			var compiled = GramCompiler.Compile(gram, options);

			foreach (var d in compiled.Diagnostics)
				if (d.Severity != GramSeverity.Error)
					notes.Add(d.Id);

			var errors = compiled.Diagnostics.Where(static d => d.Severity == GramSeverity.Error).ToList();

			if (errors.Count > 0)
			{
				result.Refused += $"{name}: {errors[0].Id} {errors[0].Message}\n";
				continue;
			}

			var i = 0;

			foreach (var source in compiled.Sources)
				trees.Add(CSharpSyntaxTree.ParseText(source.Text, Parse, $"{name}-{i++}.cs", Encoding.UTF8));

			trees.Add(CSharpSyntaxTree.ParseText($"public partial class {name} {{ {Host} }}", Parse, name + "-host.cs", Encoding.UTF8));
		}

		result.Notes = string.Join(",", notes);

		var compilation = CSharpCompilation.Create(
			"IslandProbe" + Guid.NewGuid().ToString("N"),
			trees,
			Basic.Reference.Assemblies.Net100.References.All,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, allowUnsafe: true, concurrentBuild: false));

		using var image = new MemoryStream();

		var emitted = compilation.Emit(image);

		if (!emitted.Success)
			throw new InvalidOperationException(string.Join("\n", emitted.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error).Take(5)));

		image.Position = 0;
		context = new AssemblyLoadContext("probe" + Guid.NewGuid().ToString("N"), isCollectible: true);

		var assembly = context.LoadFromStream(image);

		foreach (var name in new[] { "GM", "GE" })
			if (assembly.GetType(name) is { } type)
			{
				var call = type.GetMethod("ProbeParse")!.CreateDelegate<Func<string, string>>();
				Func<string, string> guarded = input =>
				{
					try
					{
						return call(input);
					}
					catch (Exception e) when (e is not OutOfMemoryException)
					{
						return "threw|" + e.GetType().Name + ": " + e.Message;
					}
				};

				if (name == "GM")
					result.Methods = guarded;
				else
					result.Engine = guarded;
			}

		return result;
	}
}
