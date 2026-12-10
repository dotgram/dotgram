using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The parsers the generator wrote into a package with a netstandard2.0 build are one text for both of its
/// target frameworks: what a netstandard2.0 consumer calls carries the same signatures, annotations included,
/// as what a net10.0 one does, and the generator's cache holds the text once for the two. The texts are read
/// back from each assembly's embedded PDB, which keeps every generated source; the build writes where each
/// framework's assembly is into this one.
/// </summary>
public sealed class FrameworkTextTests
{
	/// <summary>The kind of custom debug information that holds a document's embedded source.</summary>
	static readonly Guid EmbeddedSource = new("0E8A571B-6926-466E-B4AD-8AB04611F5FE");

	[Theory]
	[InlineData("DotGram.Sql")]
	[InlineData("DotGram.Web")]
	[InlineData("DotGram.Finance")]
	[InlineData("DotGram.ExpressionLanguage")]
	[InlineData("DotGram.QueryLanguage")]
	public void Both_frameworks_have_the_same_generated_parsers(string package)
	{
		var newest = GeneratedSources(Built("DotGramNewest", package));
		var floor  = GeneratedSources(Built("DotGramFloor", package));

		Assert.Contains(newest.Keys, static name => name != "DotGram.Attributes.g.cs");
		Assert.Equal(newest.Keys.Order(StringComparer.Ordinal), floor.Keys.Order(StringComparer.Ordinal));

		foreach (var (name, text) in newest)
			Assert.True(text == floor[name], name + " differs between net10.0 and netstandard2.0");
	}

	/// <summary>
	/// The text both frameworks share says that the value of a <c>bool TryParse…</c> may be null where it answers false:
	/// the attribute is in the text, and not merely the same in both.
	/// </summary>
	[Theory]
	[InlineData("DotGram.Sql")]
	[InlineData("DotGram.Web")]
	[InlineData("DotGram.Finance")]
	[InlineData("DotGram.ExpressionLanguage")]
	[InlineData("DotGram.QueryLanguage")]
	public void The_value_of_an_answer_of_whether_may_be_null_where_it_is_false(string package)
	{
		var floor = GeneratedSources(Built("DotGramFloor", package));

		// Spelled out, not taken from the emitter: an emitter that wrote no attribute would otherwise be asked for none.
		Assert.Contains(floor.Values, static text => text.Contains("[global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out ", StringComparison.Ordinal));
	}

	/// <summary>
	/// A consumer that builds against the netstandard2.0 assembly and reads the value of a published <c>TryParse…</c>
	/// without asking what it answered is told that the value may be null, once for each such read: the attribute the
	/// build declares for itself on that framework reaches the consumer's compiler.
	/// </summary>
	/// <remarks>
	/// DotGram.Sql is the package whose generated parsers are public; the other packages' are read by their own code.
	/// </remarks>
	[Fact]
	public void A_consumer_of_the_oldest_framework_is_told_the_value_may_be_null()
	{
		const string package = "DotGram.Sql";

		var path       = Built("DotGramFloor", package);
		var generated  = GeneratedSources(path).Values.ToList();
		var floor      = MetadataReference.CreateFromFile(path);
		var framework  = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
		var references = Directory.GetFiles(framework, "*.dll").Where(Managed).Select(static one => MetadataReference.CreateFromFile(one));
		var options    = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);
		var empty      = CSharpCompilation.Create("Consumer", [], [.. references, floor], options);
		var assembly   = (IAssemblySymbol)empty.GetAssemblyOrModuleSymbol(floor)!;

		// Every public bool TryParse…(string, out T) the generator wrote into the package, T a class, called once and its
		// value read. A method of that name the package wrote by hand is its own business.
		var calls = new StringBuilder();
		var count = 0;

		foreach (var method in Methods(assembly.GlobalNamespace))
		{
			if (!generated.Any(text => text.Contains($"class {method.ContainingType.Name}", StringComparison.Ordinal) &&
				text.Contains($" bool {method.Name}(string ", StringComparison.Ordinal)))
			{
				continue;
			}

			calls.Append($"\t\t{method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}.{method.Name}(\"\", out var v{count});\n");
			calls.Append($"\t\t_ = v{count}.GetHashCode();\n");
			count++;
		}

		Assert.True(count > 0, package + " publishes no bool TryParse…(string, out T)");

		var cancel   = TestContext.Current.CancellationToken;
		var source   = $"static class Reads\n{{\n\tstatic void Read()\n\t{{\n{calls}\t}}\n}}\n";
		var consumer = empty.AddSyntaxTrees(CSharpSyntaxTree.ParseText(source, cancellationToken: cancel));
		var said     = consumer.GetDiagnostics(cancel).Where(static one => one.Severity >= DiagnosticSeverity.Warning).ToList();
		var warned   = said.Where(static one => one.Id == "CS8602").Select(static one => one.Location.GetLineSpan().StartLinePosition.Line).ToHashSet();
		var lines    = calls.ToString().Split('\n');

		Assert.DoesNotContain(said, static one => one.Severity == DiagnosticSeverity.Error);

		// The calls begin on the fifth line of the source, and each is read on the line after it.
		Assert.True(
			warned.Count == count,
			"Not told the value may be null:\n" +
				string.Join("\n", lines.Where((line, index) => line.Contains("out var", StringComparison.Ordinal) && !warned.Contains(index + 5))));
	}

	static IEnumerable<IMethodSymbol> Methods(INamespaceSymbol space)
	{
		foreach (var inner in space.GetNamespaceMembers())
			foreach (var method in Methods(inner))
				yield return method;

		foreach (var type in space.GetTypeMembers().Where(static one => one.DeclaredAccessibility == Accessibility.Public))
			foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
				if (method is
					{
						IsStatic: true, DeclaredAccessibility: Accessibility.Public, ReturnType.SpecialType: SpecialType.System_Boolean,
						Parameters: [{ Type.SpecialType: SpecialType.System_String }, { RefKind: RefKind.Out, Type.IsReferenceType: true }],
					} &&
					method.Name.StartsWith("TryParse", StringComparison.Ordinal))
				{
					yield return method;
				}
	}

	/// <summary>Whether a file of the runtime's directory is an assembly a compilation can reference.</summary>
	static bool Managed(string path)
	{
		using var stream = File.OpenRead(path);
		using var pe     = new PEReader(stream);

		return pe.HasMetadata;
	}

	/// <summary>The assembly of <paramref name="package"/> the build wrote under <paramref name="key"/>.</summary>
	internal static string Built(string key, string package)
	{
		var path = typeof(FrameworkTextTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
			.Where(one => one.Key == key)
			.Select(static one => one.Value)
			.SingleOrDefault(one => Path.GetFileNameWithoutExtension(one) == package);

		Assert.False(string.IsNullOrEmpty(path), "The build wrote no " + key + " assembly of " + package + ".");
		Assert.True(File.Exists(path), path);

		return path!;
	}

	/// <summary>
	/// The sources the DotGram generator added to an assembly, by file name, without its reports, whose
	/// first line says how long the generation took or that it was taken from the cache.
	/// </summary>
	internal static Dictionary<string, string> GeneratedSources(string assembly)
	{
		using var pe = new PEReader(File.OpenRead(assembly));

		var entry = pe.ReadDebugDirectory().Single(static one => one.Type == DebugDirectoryEntryType.EmbeddedPortablePdb);

		using var provider = pe.ReadEmbeddedPortablePdbDebugDirectoryData(entry);

		var pdb     = provider.GetMetadataReader();
		var sources = new Dictionary<string, string>(StringComparer.Ordinal);

		foreach (var handle in pdb.Documents)
		{
			var path = pdb.GetString(pdb.GetDocument(handle).Name).Replace('\\', '/');

			if (!path.Contains("/DotGram.Generation.GramGenerator/", StringComparison.Ordinal) ||
				path.EndsWith(".DotGramReport.g.cs", StringComparison.Ordinal) ||
				path.EndsWith(".DotGramReportDetail.g.cs", StringComparison.Ordinal))
				continue;

			sources.Add(Path.GetFileName(path), Embedded(pdb, handle) ?? throw new InvalidOperationException(path + " has no embedded source."));
		}

		return sources;
	}

	/// <summary>
	/// A document's embedded source: a 32-bit length, zero where the text follows as it is, and otherwise the
	/// length of the text the deflated bytes after it inflate to.
	/// </summary>
	static string? Embedded(MetadataReader pdb, DocumentHandle document)
	{
		foreach (var handle in pdb.GetCustomDebugInformation(document))
		{
			var information = pdb.GetCustomDebugInformation(handle);

			if (pdb.GetGuid(information.Kind) != EmbeddedSource)
				continue;

			var blob   = pdb.GetBlobBytes(information.Value);
			var length = BitConverter.ToInt32(blob, 0);

			if (length == 0)
				return Encoding.UTF8.GetString(blob, 4, blob.Length - 4);

			using var inflated = new DeflateStream(new MemoryStream(blob, 4, blob.Length - 4), CompressionMode.Decompress);
			using var text     = new MemoryStream(length);

			inflated.CopyTo(text);

			return Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
		}

		return null;
	}
}
