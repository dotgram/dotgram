using System;
using System.Collections.Generic;
using System.Linq;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule with words of its own that stands behind a negative look is not named where the look refused it, however the
/// look and the rule are written together. The methods are held to the model on every short input.
/// </summary>
public sealed class RefusalBehindLookTests
{
	[Theory]
	[InlineData("direct",          "?!Stop & Name")]
	[InlineData("indirect",        "?!Stop & Wrap")]
	[InlineData("choice after",    "?!Stop & (Name | 'c' & 'c')")]
	[InlineData("nested after",    "?!Stop & ('e' & 'e' | Name)")]
	[InlineData("look in choice",  "('e' | ?!Stop) & Name")]
	[InlineData("look in group",   "('e'? & ?!Stop) & Name")]
	[InlineData("look in braces",  "{ ?!Stop } & Name")]
	[InlineData("look in rule",    "Guarded & Name")]
	[InlineData("optional before", "?!Stop & 'e'? & Name")]
	[InlineData("optional choice", "('e'? | ?!Stop) & Name")]
	[InlineData("optional look",   "(?!Stop)? & Name")]
	[InlineData("wrap after",      "('e' | ?!Stop) & Wrap")]
	public void WordsBehindANegativeLook(string name, string alias)
	{
		var grammar = $$"""
			trivia = { ' '* }
			Query = 'f' & Name & Head? & Clause* & eof
			Head = 'i' & Name | Alias
			Alias = 'a' & Name | {{alias}}
			Wrap = Name
			Guarded = ?!Stop
			Stop = 'w' | 'j'
			Clause on fail "Expected a clause." = 'w' & Name
			Name on fail "Expected a name." = { ['b'..'d']+ }
			parse Query
			""";

		// The flat form is what the reading of the methods is compared through.
		var builds = new[] { RefusalParityMatrix.Methods, RefusalParityMatrix.Flat }
			.Select(machine => RefusalParityMatrix.Compile(grammar, machine)!).ToList();

		Assert.All(builds, Assert.NotNull);

		const string alphabet = "fbiawj!";

		var inputs = new List<string> { "" };
		var last   = new List<string> { "" };

		for (var length = 1; length <= 4; length++)
		{
			last = [.. last.SelectMany(stem => alphabet.Select(letter => stem + letter))];

			inputs.AddRange(last);
		}

		inputs.AddRange(["f b j", "f b !", "f b w", "f b a", "f b w b j", "f b i", "f b i b j"]);

		var result = RefusalParityCorpus.Read(
			name, builds, [new RefusalParityCorpus.Entry("Grammar", "ParseQuery", [])], _ => inputs, [null, 1],
			holdToModel: true, RefusalParityCorpus.Empty());

		Assert.True(result.Cells > 0);

		// Where the look holds and nothing that follows it reads, the methods still say the clause's words alone.
		var wrong = result.Rows
			.Where(static row => row.Contains("\t" + RefusalParityMatrix.Methods + "\t", StringComparison.Ordinal))
			.Where(static row => !row.Contains("\tExpected a clause.\t", StringComparison.Ordinal))
			.ToList();

		Assert.True(wrong.Count == 0, $"{wrong.Count} inputs:\n" + string.Join('\n', wrong.Take(12)));
	}
}
