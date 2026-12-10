using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What the generator writes for the grammars the packages ship, held to a fingerprint of each file checked in beside
/// this test: a change of the generator that is meant to leave every shipped parser as it was is shown to, and one that
/// is meant to change some of them names which.
/// </summary>
/// <remarks>
/// <para>
/// The snapshots hold what the generator writes for the test grammars; this holds the packages' own, as the build
/// wrote them, read back from each assembly's embedded PDB (<see cref="FrameworkTextTests"/>). A fingerprint is the
/// first 16 hex digits of the SHA-256 of the text, its line ends made one and its <c>#line</c> directives naming the
/// file and not the folder it was built in, so that it is the same on every machine.
/// </para>
/// <para>
/// A change that alters a fingerprint fails here until the file is written again, and the diff of the file is the list
/// of parsers it changed:
/// <c>DOTGRAM_RECORD_GENERATED_FINGERPRINTS=1 dotnet test tests/DotGram.Tests -c Release --filter GeneratedFingerprintTests</c>.
/// </para>
/// </remarks>
public sealed class GeneratedFingerprintTests
{
	const string BaselineName = "GeneratedFingerprints.txt";
	const string RecordName   = "DOTGRAM_RECORD_GENERATED_FINGERPRINTS";

	static readonly string[] Packages = ["DotGram.Sql", "DotGram.Web", "DotGram.Finance", "DotGram.ExpressionLanguage", "DotGram.QueryLanguage"];

	[Fact]
	public void Every_shipped_parser_is_generated_as_its_fingerprint_says()
	{
		var found = new SortedDictionary<string, string>(StringComparer.Ordinal);

		foreach (var package in Packages)
			foreach (var (name, text) in FrameworkTextTests.GeneratedSources(FrameworkTextTests.Built("DotGramNewest", package)))
				found.Add($"{package}/{name}", Fingerprint(text));

		Assert.True(found.Count > Packages.Length, $"{found.Count} generated files read");

		var path = Path.Combine(SourceRoot.Directory, "tests", "DotGram.Tests", BaselineName);

		if (Environment.GetEnvironmentVariable(RecordName) is { Length: > 0 })
		{
			var text = new StringBuilder();

			text.Append("# What the generator writes for each grammar the packages ship: `package/file fingerprint`.\r\n");
			text.Append("# GeneratedFingerprintTests holds the build to it. Written by the test, not by hand:\r\n");
			text.Append("# DOTGRAM_RECORD_GENERATED_FINGERPRINTS=1.\r\n");

			foreach (var (name, fingerprint) in found)
				text.Append($"{name} {fingerprint}\r\n");

			File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));

			return;
		}

		var recorded = File.ReadAllLines(path)
			.Where(static line => line.Length > 0 && !line.StartsWith('#'))
			.Select(static line => line.Split(' '))
			.ToDictionary(static parts => parts[0], static parts => parts[1], StringComparer.Ordinal);

		var changed = new List<string>();

		foreach (var (name, fingerprint) in found)
			if (!recorded.TryGetValue(name, out var then))
				changed.Add($"{name}: new");
			else if (then != fingerprint)
				changed.Add($"{name}: {then} -> {fingerprint}");

		foreach (var name in recorded.Keys.Where(name => !found.ContainsKey(name)))
			changed.Add($"{name}: no longer written");

		Assert.True(
			changed.Count == 0,
			$"The generated parsers differ from {BaselineName}; if that is meant, write it again with {RecordName}=1:\n" + string.Join("\n", changed));
	}

	/// <summary>The fingerprint of a generated file, the same on every machine it is built on.</summary>
	static string Fingerprint(string text)
	{
		var same = Regex.Replace(text.Replace("\r\n", "\n"), "^(#line [^\"\\n]*\")[^\"\\n]*[/\\\\]([^\"\\n/\\\\]*\")", "$1$2", RegexOptions.Multiline);

		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(same)))[..16].ToLowerInvariant();
	}
}
