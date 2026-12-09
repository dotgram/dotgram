using System.Collections.Immutable;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Language;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace LayoutProbe;

/// <summary>How a grammar of the probe is compiled: which rendering reads it and on which carrier.</summary>
sealed record Reading(bool Direct, CarrierKind Carrier)
{
	public static readonly Reading[] All =
	[
		new(true,  CarrierKind.Immediate),
		new(true,  CarrierKind.Deferred),
		new(false, CarrierKind.Immediate),
		new(false, CarrierKind.Deferred),
	];

	public override string ToString()
	{
		return (Direct ? "methods" : "engine") + "/" + (Carrier == CarrierKind.Deferred ? "deferred" : "immediate");
	}
}

/// <summary>
/// A grammar compiled in process the way the repository's own count tests compile one: the grammar half
/// called directly, what it wrote compiled by Roslyn beside the host's members, and the assembly loaded.
/// </summary>
sealed class Compiled
{
	public required Assembly Assembly { get; init; }
	public required Type     Host     { get; init; }
	public required string   Source   { get; init; }
	public required IReadOnlyList<string> Told { get; init; }

	static readonly CSharpParseOptions Parse = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);

	static ImmutableArray<MetadataReference> References()
	{
		// Every assembly of the framework, loaded or not: the generated code names types this process may not have touched yet.
		var framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

		return
		[
			.. Directory.GetFiles(framework, "*.dll")
				.Where(static path =>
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
				})
				.Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path)),
			MetadataReference.CreateFromFile(typeof(Compiled).Assembly.Location),
		];
	}

	static readonly ImmutableArray<MetadataReference> Refs = References();

	/// <summary>Compiles <paramref name="grammar"/> into a class named <paramref name="host"/> holding <paramref name="members"/>.</summary>
	public static Compiled Of(string grammar, string host, string members, Reading reading, bool counts = false, bool trace = false)
	{
		var declaration = $"using System;\nusing LayoutProbe;\npublic partial class {host} {{\n{members}\n}}";
		var markers     = GramCompiler.EmitMarkerAttributes().Text;

		var seen = CSharpCompilation.Create(
			"Host",
			[CSharpSyntaxTree.ParseText(declaration, Parse), CSharpSyntaxTree.ParseText(markers, Parse)],
			Refs,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = host,
			CSharpScanner  = RoslynCSharpScanner.Instance,
			SymbolResolver = new RoslynSymbolResolver(seen, host),
			Direct         = reading.Direct,
			Carrier        = reading.Carrier,
			Trace          = trace,
			CountRules     = counts,
		});

		var told = result.Diagnostics
			.Select(one => $"{one.Id} {one.Severity} at {Place(grammar, one.Position)}: {one.Message}")
			.ToList();

		if (result.Diagnostics.Any(static one => one.Severity == GramSeverity.Error))
			throw new InvalidOperationException("The grammar does not compile:\n" + string.Join("\n", told));

		var sources = result.Sources.Select(static one => one.Text).ToList();
		var parse   = counts ? Parse.WithPreprocessorSymbols("DOTGRAM_COUNTS") : Parse;

		var compilation = CSharpCompilation.Create(
			"LayoutProbe.Emitted." + host + "." + Guid.NewGuid().ToString("N"),
			[
				CSharpSyntaxTree.ParseText(declaration, parse),
				CSharpSyntaxTree.ParseText(markers, parse),
				CSharpSyntaxTree.ParseText(SupportEmitter.EmbeddedAttribute, parse),
				.. sources.Select(text => CSharpSyntaxTree.ParseText(text, parse)),
			],
			Refs,
			new CSharpCompilationOptions(
				OutputKind.DynamicallyLinkedLibrary,
				optimizationLevel: OptimizationLevel.Release,
				allowUnsafe: true,
				nullableContextOptions: NullableContextOptions.Enable));

		using var image = new MemoryStream();

		var emitted = compilation.Emit(image);

		var errors = emitted.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error).ToList();

		if (errors.Count > 0)
		{
			var dump = Path.Combine(Path.GetTempPath(), host + ".emitted.cs");

			File.WriteAllText(dump, string.Join("\n// ---- part ----\n", sources));

			throw new InvalidOperationException(
				$"What the generator wrote does not compile ({reading}); source in {dump}:\n" +
				string.Join("\n", errors.Take(12).Select(static one => one.ToString())));
		}

		var assembly = Assembly.Load(image.ToArray());

		return new Compiled
		{
			Assembly = assembly,
			Host     = assembly.GetType(host)!,
			Source   = string.Join("\n", sources),
			Told     = told,
		};
	}

	static string Place(string text, int position)
	{
		if (position < 0 || position > text.Length)
			return "?";

		var line = 1;
		var last = 0;

		for (var index = 0; index < position; index++)
			if (text[index] == '\n')
			{
				line++;
				last = index + 1;
			}

		return $"{line}:{position - last + 1}";
	}

	/// <summary>A static method of the host as a delegate.</summary>
	public T Method<T>(string name)
		where T : Delegate
	{
		var method = Host.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
			?? throw new MissingMethodException(Host.Name, name);

		return method.CreateDelegate<T>();
	}

	/// <summary>The counters a parser compiled with <c>DOTGRAM_COUNTS</c> wrote since the last call, by name, set back to nought.</summary>
	public Dictionary<string, long> Counters()
	{
		var counters = new Dictionary<string, long>(StringComparer.Ordinal);

		Collect(Host, counters);

		return counters;
	}

	static void Collect(Type type, Dictionary<string, long> counters)
	{
		foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
			if (field.FieldType == typeof(long) && !field.IsInitOnly && !field.IsLiteral &&
				(field.Name.StartsWith("Count", StringComparison.Ordinal) || field.Name.Contains("Searched", StringComparison.Ordinal) ||
				field.Name.Contains("PassedOver", StringComparison.Ordinal) || field.Name.Contains("Scanned", StringComparison.Ordinal)))
			{
				var key = type.Name + "." + field.Name;

				counters[key] = counters.GetValueOrDefault(key) + (long)field.GetValue(null)!;
				field.SetValue(null, 0L);
			}

		foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
			if (!nested.IsGenericTypeDefinition)
				Collect(nested, counters);
	}
}
