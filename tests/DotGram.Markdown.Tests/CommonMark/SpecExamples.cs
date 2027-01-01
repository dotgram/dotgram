using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace DotGram.Markdown.Tests.CommonMark;

/// <summary>One example of the specification: its number, the section it stands in, its Markdown and the HTML it must become.</summary>
sealed record SpecExample(int Number, string Section, string Markdown, string Html)
{
	/// <summary>
	/// Whether the expected HTML holds a block quote or a list, which the parser does not read yet:
	/// decided from the HTML, never chosen by hand.
	/// </summary>
	public bool NeedsContainers =>
		Html.Contains("<blockquote", StringComparison.Ordinal) ||
		Html.Contains("<ul", StringComparison.Ordinal) ||
		Html.Contains("<ol", StringComparison.Ordinal) ||
		Html.Contains("<li", StringComparison.Ordinal);
}

/// <summary>
/// The examples of the CommonMark specification, read out of the copy kept in the repository when
/// the tests run; nothing derived from it is kept anywhere.
/// </summary>
/// <remarks>
/// An example is a fence of 32 backticks and the word <c>example</c>, its Markdown, a line holding
/// a single <c>.</c>, its HTML and the closing fence; <c>→</c> stands for a tab in both. Its section
/// is the nearest heading above it. The file is read as it is: a carriage return in it would be
/// part of an example, and the SHA-256 the file is held to says there is none.
/// </remarks>
static class SpecExamples
{
	/// <summary>Where the specification is, from the repository's root: the one place that says so.</summary>
	public const string RelativePath = "tests/Corpus/CommonMark/spec.txt";

	/// <summary>The SHA-256 of the copy taken: CommonMark 0.31.2, tag <c>0.31.2</c> of commonmark-spec.</summary>
	public const string Sha256 = "257c41ad946f7a1414a499aca402a1aa8fdac3678532266611348c1cf54f4b80";

	const string Fence = "````````````````````````````````";

	static readonly Lazy<IReadOnlyList<SpecExample>> Examples = new(Read);

	public static string Path => System.IO.Path.Combine(SourceRoot.Directory, RelativePath);

	public static IReadOnlyList<SpecExample> All => Examples.Value;

	/// <summary>The SHA-256 of the file as it is on disk, in lower-case hexadecimal.</summary>
	public static string Hash()
	{
		var hash = SHA256.HashData(File.ReadAllBytes(Path));

		return Convert.ToHexString(hash).ToLowerInvariant();
	}

	static List<SpecExample> Read()
	{
		var lines    = File.ReadAllText(Path).Split('\n');
		var examples = new List<SpecExample>();
		var section  = "";

		for (var index = 0; index < lines.Length; index++)
		{
			var line = lines[index];

			if (line == Fence + " example")
			{
				var markdown = new List<string>();
				var html     = new List<string>();

				for (index++; lines[index] != "."; index++)
					markdown.Add(lines[index]);

				for (index++; lines[index] != Fence; index++)
					html.Add(lines[index]);

				examples.Add(new SpecExample(examples.Count + 1, section, Joined(markdown), Joined(html)));

				continue;
			}

			if (Heading(line) is { } heading)
				section = heading;
		}

		return examples;
	}

	/// <summary>The text of a heading line, <c>#</c> to <c>######</c> and a space before it.</summary>
	public static string? Heading(string line)
	{
		var level = 0;

		while (level < line.Length && line[level] == '#')
			level++;

		if (level is 0 or > 6 || level >= line.Length || line[level] != ' ')
			return null;

		return line.Substring(level + 1).Trim();
	}

	/// <summary>The lines of an example, each ending in a line feed, with a tab for every <c>→</c>.</summary>
	public static string Joined(List<string> lines)
	{
		var text = string.Concat(lines.ConvertAll(static line => line + "\n"));

		return text.Replace('\u2192', '\t');
	}
}
