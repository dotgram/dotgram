using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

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
