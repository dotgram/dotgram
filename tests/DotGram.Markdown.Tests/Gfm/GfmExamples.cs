using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

using DotGram.Markdown.Tests.CommonMark;

namespace DotGram.Markdown.Tests.Gfm;

/// <summary>An example of one of GitHub's extensions: the example, numbered as the specification numbers it, and the extension its fence names.</summary>
sealed record GfmExample(SpecExample Example, string Extension);

/// <summary>
/// The examples of GitHub's extensions in the GitHub Flavored Markdown specification, read out of
/// the copy kept in the repository when the tests run; nothing derived from it is kept anywhere.
/// </summary>
/// <remarks>
/// <para>
/// An example is fenced as in CommonMark's specification, and an extension's example has the
/// extension's name after the word <c>example</c>: <c>table</c>, <c>strikethrough</c>,
/// <c>autolink</c>, <c>tagfilter</c>, and <c>disabled</c> for the two of task list items, which the
/// reference implementation's own runner leaves out and so does this one. Examples are numbered
/// over the whole specification, the core ones included, as its published form numbers them.
/// </para>
/// <para>
/// The core examples are not read: they are those of an older CommonMark than the one the parser
/// follows, whose own specification holds it to them.
/// </para>
/// </remarks>
static class GfmExamples
{
	/// <summary>Where the specification is, from the repository's root: the one place that says so.</summary>
	public const string RelativePath = "tests/Corpus/Gfm/spec.txt";

	/// <summary>The SHA-256 of the copy taken: GFM 0.29-gfm, tag <c>0.29.0.gfm.14</c> of cmark-gfm.</summary>
	public const string Sha256 = "7d8e5814befec287ac116786d81ff14e0adc9b13295b4494649e995408fd871c";

	/// <summary>What the two examples of task list items are tagged with, which no runner reads.</summary>
	public const string Disabled = "disabled";

	const string Fence = "````````````````````````````````";

	static readonly Lazy<(int Count, List<GfmExample> Extensions)> Examples = new(Read);

	public static string Path => System.IO.Path.Combine(SourceRoot.Directory, RelativePath);

	/// <summary>How many examples the specification has, the core ones and the disabled ones included.</summary>
	public static int Count => Examples.Value.Count;

	/// <summary>The examples of the extensions, the disabled ones included.</summary>
	public static IReadOnlyList<GfmExample> Extensions => Examples.Value.Extensions;

	/// <summary>The SHA-256 of the file as it is on disk, in lower-case hexadecimal.</summary>
	public static string Hash()
	{
		var hash = SHA256.HashData(File.ReadAllBytes(Path));

		return Convert.ToHexString(hash).ToLowerInvariant();
	}

	static (int, List<GfmExample>) Read()
	{
		var lines      = File.ReadAllText(Path).Split('\n');
		var extensions = new List<GfmExample>();
		var count      = 0;
		var section    = "";

		for (var index = 0; index < lines.Length; index++)
		{
			var line = lines[index];

			if (line.StartsWith(Fence + " example", StringComparison.Ordinal))
			{
				var extension = line.Substring(Fence.Length + " example".Length).Trim();
				var markdown  = new List<string>();
				var html      = new List<string>();

				for (index++; lines[index] != "."; index++)
					markdown.Add(lines[index]);

				for (index++; lines[index] != Fence; index++)
					html.Add(lines[index]);

				count++;

				if (extension.Length > 0)
					extensions.Add(new GfmExample(new SpecExample(count, section, SpecExamples.Joined(markdown), SpecExamples.Joined(html)), extension));

				continue;
			}

			if (SpecExamples.Heading(line) is { } heading)
				section = heading;
		}

		return (count, extensions);
	}
}
