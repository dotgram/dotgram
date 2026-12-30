using System;
using System.Collections.Generic;
using System.Linq;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What stands behind a negative look is not named where the look refuses the item in hand, and is named where it does
/// not, however the look and what follows are written together. The methods are held to the model on every short input.
/// </summary>
public sealed class RefusalBehindLookTests
{
	[Theory]
	[InlineData("direct",                  "?!Stop & Name",                     0)]
	[InlineData("indirect",                "?!Stop & Wrap",                     0)]
	[InlineData("choice after",            "?!Stop & (Name | 'c' & 'c')",       0)]
	[InlineData("nested after",            "?!Stop & ('e' & 'e' | Name)",       0)]
	[InlineData("look in choice",          "('e' | ?!Stop) & Name",             0)]
	[InlineData("look in group",           "('e'? & ?!Stop) & Name",            0)]
	[InlineData("look in braces",          "{ ?!Stop } & Name",                 0)]
	[InlineData("look in rule",            "Guarded & Name",                    0)]
	[InlineData("optional before",         "?!Stop & 'e'? & Name",              0)]
	[InlineData("optional choice",         "('e'? | ?!Stop) & Name",            0)]
	[InlineData("optional look",           "(?!Stop)? & Name",                  0)]
	[InlineData("wrap after",              "('e' | ?!Stop) & Wrap",             0)]
	[InlineData("called optional",         "?!Stop & WrapOptional",             0)]
	[InlineData("called choice",           "?!Stop & WrapChoice",               0)]
	[InlineData("called sequence",         "?!Stop & WrapSequence",             0)]
	[InlineData("called twice",            "?!Stop & WrapTwice",                0)]
	[InlineData("optional in choice",      "('e' | ('g' & ?!Stop)?) & Name",    0)]
	[InlineData("optional in choice 2",    "(('g' | ?!Stop)? | 'e') & Name",    0)]
	[InlineData("group in choice",         "('e' | 'g'? & ?!Stop) & Name",      0)]
	[InlineData("look in look",            "?!(Stop & ?!'b') & Name",           1)]
	[InlineData("positive of negative",    "?=(?!Stop) & Name",                 0)]
	[InlineData("two looks",               "?!Stop & ?!'a' & Name",             0)]
	[InlineData("look in called chain",    "GuardedTwice & Name",               0)]
	[InlineData("look in called, choice",  "('e' | GuardedSeq) & WrapChoice",   0)]
	public void WordsBehindANegativeLook(string name, string alias, int apart)
	{
		var grammar = $$"""
			trivia = { ' '* }
			Query = 'f' & Name & Head? & Clause* & eof
			Head = 'i' & Name | Alias
			Alias = 'a' & Name | {{alias}}
			Wrap = Name
			WrapOptional = Name & 'z'?
			WrapChoice = Name | 'q' & 'q'
			WrapSequence = 'e'? & Name
			WrapTwice = WrapOptional
			Guarded = ?!Stop
			GuardedTwice = Guarded
			GuardedSeq = 'g'? & ?!Stop
			Stop = 'w' | 'j'
			Clause on fail "Expected a clause." = 'w' & Name
			Name on fail "Expected a name." = { ['b'..'d']+ }
			parse Query
			""";

		// The flat form is what the reading of the methods is compared through.
		var builds = new[] { RefusalParityMatrix.Methods, RefusalParityMatrix.Flat }
			.Select(machine => RefusalParityMatrix.Compile(grammar, machine)!).ToList();

		Assert.All(builds, Assert.NotNull);

		const string alphabet = "fbiawj!g";

		var inputs = new List<string> { "" };
		var last   = new List<string> { "" };

		for (var length = 1; length <= 4; length++)
		{
			last = [.. last.SelectMany(stem => alphabet.Select(letter => stem + letter))];

			inputs.AddRange(last);
		}

		inputs.AddRange(["f b j", "f b !", "f b w", "f b a", "f b w b j", "f b i", "f b i b j", "f b g j", "f b g !", "f b e j"]);

		var result = RefusalParityCorpus.Read(
			name, builds, [new RefusalParityCorpus.Entry("Grammar", "ParseQuery", [])], _ => inputs, [null, 1],
			holdToModel: true, RefusalParityCorpus.Empty());

		Assert.True(result.Cells > 0);

		var apartRows = result.Rows
			.Where(static row => row.Contains("\t" + RefusalParityMatrix.Methods + "\t", StringComparison.Ordinal))
			.ToList();

		// Where a look takes more than the item in hand to decide, the methods may say the clause's words for the name,
		// never the name for the clause's words.
		Assert.True(apartRows.Count == apart, $"{apartRows.Count} inputs, {apart} expected:\n" + string.Join('\n', apartRows.Take(12)));
		Assert.DoesNotContain(apartRows, static row => row.Contains("\tExpected a name.\t", StringComparison.Ordinal));
	}
}
