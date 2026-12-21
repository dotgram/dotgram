using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

using Xunit;

namespace DotGram.Markdown.Tests;

/// <summary>
/// The table of entity names held to WHATWG's <c>entities.json</c>, and that file to the copy taken:
/// every name that ends in <c>;</c> is in the table, standing for its characters, and nothing else is.
/// </summary>
public sealed class EntityTableTests
{
	/// <summary>The SHA-256 of the copy of <c>entities.json</c> the table was written from.</summary>
	const string Sha256 = "d741d877ac77c4194c4ad526b5b4a19aef8dfe411ab840a466891cdbb9f362e6";

	static string JsonPath => Path.Combine(SourceRoot.Directory, "tests", "Corpus", "Html", "entities.json");

	[Fact]
	public void The_json_is_the_copy_taken()
	{
		Assert.Equal(Sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(JsonPath))).ToLowerInvariant());
	}

	[Fact]
	public void The_table_is_the_names_of_the_json_that_end_in_a_semicolon()
	{
		using var json = JsonDocument.Parse(File.ReadAllBytes(JsonPath));

		var expected = new SortedDictionary<string, string>(StringComparer.Ordinal);

		foreach (var entry in json.RootElement.EnumerateObject())
		{
			if (entry.Name.EndsWith(';'))
				expected.Add(entry.Name[1..^1], entry.Value.GetProperty("characters").GetString()!);
		}

		Assert.Equal(2125, expected.Count);
		Assert.Equal(expected.Count, Entities.Count);

		var index = 0;

		foreach (var (name, value) in expected)
		{
			Assert.Equal((name, value), Entities.At(index));
			Assert.Equal(value, Entities.Find(name));

			index++;
		}

		Assert.Null(Entities.Find("amp;"));
		Assert.Null(Entities.Find("copy2"));
	}

	[Theory]
	[InlineData("35",      10, "#")]
	[InlineData("1234",    10, "\u04D2")]
	[InlineData("0",       10, "\uFFFD")]
	[InlineData("55296",   10, "\uFFFD")]
	[InlineData("9999999", 10, "\uFFFD")]
	[InlineData("1F600",   16, "\U0001F600")]
	[InlineData("10FFFF",  16, "\U0010FFFF")]
	[InlineData("110000",  16, "\uFFFD")]
	public void A_numeric_reference_names_its_character_or_the_replacement(string digits, int radix, string expected)
	{
		Assert.Equal(expected, Entities.Numeric(digits, radix));
	}
}
