using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A Unicode category in a refusal is said by its name, wherever the set that holds it stands and whatever it is merged
/// with, and what it holds already is not said beside it.
/// </summary>
/// <remarks>
/// <para>
/// A name that allows any letter, <c>[\p{L} | '_']</c>, used to be said by every range of letters there is where it met
/// other alternatives: a refusal of nearly four thousand characters, <c>Expected ['i' | '"' | … | 'À'..'Ö' | …]</c>. Each
/// case here is held to one text: the diagnostic model's, and every form of every machine the grammar is compiled for.
/// </para>
/// <para>
/// A range or a category that the set's categories hold whole is left out of the text, negated or not: the set is the
/// same, and the text says it once.
/// </para>
/// </remarks>
public sealed class CategoryNamingTests
{
	/// <summary>One publication of <see cref="Grammar"/>, an input it refuses, and what every reading says.</summary>
	public sealed record Case(string Method, string Input, string Said);

	/// <summary>Every case's rule, each its own publication, so that one compile per machine reads them all.</summary>
	const string Grammar = """
		Value = "in" & ' ' & Value | '"' & [^ '"']* & '"' | '[' & Value & ']' | '(' & Value & ')'
		      | ['.' | '/'] & [\p{L} | '_']+ | [\p{L} | '_'] & [\p{L} | \p{M} | \p{N} | '_']*

		Meeting   = 'x' & '=' & Value & eof
		Covered   = [\p{L} | 'a'..'z' | '_'] & eof
		Merged    = ('a' | [\p{L} | '_'] | '1') & eof
		Negated   = [^ \p{L} | 'a' | ';'] & eof
		Partly    = [\p{L} | 'Z'..'b'] & eof
		Union     = [\p{Lu} | \p{Ll} | 'A'..'Z' | 'b'] & eof
		Across    = [\p{Lu} | \p{Ll} | '\u0100'..'\u0101'] & eof
		Inside    = [\p{Lu} | \p{L} | 'x'] & eof
		Twice     = [\p{L} | \p{N} | \p{L}] & eof
		Excepted  = ?!'x' & [\p{L} | 'a'..'z'] & eof
		Beside    = ("ix" | [\p{L} | 'i']) & eof
		Separated = ['\u0001'..'\u0008' | '_' | ' ' | \p{Zs}] & eof

		parse Meeting   as ParseMeeting
		parse Covered   as ParseCovered
		parse Merged    as ParseMerged
		parse Negated   as ParseNegated
		parse Partly    as ParsePartly
		parse Union     as ParseUnion
		parse Across    as ParseAcross
		parse Inside    as ParseInside
		parse Twice     as ParseTwice
		parse Excepted  as ParseExcepted
		parse Beside    as ParseBeside
		parse Separated as ParseSeparated
		""";

	public static readonly Dictionary<string, Case> Cases = new(StringComparer.Ordinal)
	{
		// Where several alternatives meet, a class beside literals: the name, never its letters.
		["meeting"]   = new("ParseMeeting", "x=;", """no@2 Expected "in ", '"', '[', '(', ['.'..'/'] or ['_' | \p{L}]."""),

		// A range the category holds whole is not said beside it.
		["covered"]   = new("ParseCovered", ";", """no@0 Expected ['_' | \p{L}]."""),

		// Alternatives merged into one set: the literal the category holds goes, the others stay.
		["merged"]    = new("ParseMerged", ";", """no@0 Expected ['1' | '_' | \p{L}]."""),

		// Negated, the same set: what the category holds is not said twice.
		["negated"]   = new("ParseNegated", "b", """no@0 Expected [^ ';' | \p{L}]."""),

		// A range the category holds only part of is said as written.
		["partly"]    = new("ParsePartly", ";", """no@0 Expected ['Z'..'b' | \p{L}]."""),

		// A union of categories holds a range one of them holds.
		["union"]     = new("ParseUnion", ";", """no@0 Expected [\p{Lu} | \p{Ll}]."""),

		// And one that only the two together hold: U+0100 is upper case, U+0101 lower.
		["across"]    = new("ParseAcross", ";", """no@0 Expected [\p{Lu} | \p{Ll}]."""),

		// A category another one holds is said by that one.
		["inside"]    = new("ParseInside", ";", """no@0 Expected [\p{L}]."""),

		// A category written twice is said once, where it was first written.
		["twice"]     = new("ParseTwice", ";", """no@0 Expected [\p{L} | \p{N}]."""),

		// A category with a literal kept out of it by a look: the look says nothing, the set is named.
		["excepted"]  = new("ParseExcepted", ";", """no@0 Expected [\p{L}]."""),

		// A category beside a word its literal begins: two items, the class without its letter.
		["beside"]    = new("ParseBeside", ";", """no@0 Expected "ix" or [\p{L}]."""),

		// What the categories do not hold stays: the space is a separator, the controls and '_' are not.
		["separated"] = new("ParseSeparated", "x", """no@0 Expected ['\u0001'..'\u0008' | '_' | \p{Zs}]."""),
	};

	/// <summary>
	/// The cases a machine reads no form of — the flat machine does not lower a rule that reaches itself — skipped, and
	/// pinned: a machine that starts reading one changes this in the same change.
	/// </summary>
	static readonly HashSet<(string Case, string Machine)> NotRead =
	[
		("meeting", RefusalParityMatrix.Flat),
	];

	public static TheoryData<string> CaseNames()
	{
		return new TheoryData<string>(Cases.Keys);
	}

	public static IEnumerable<TheoryDataRow<string, string>> MachineCases()
	{
		foreach (var name in Cases.Keys)
			foreach (var machine in RefusalParityMatrix.Machines)
				yield return new TheoryDataRow<string, string>(name, machine);
	}

	/// <summary>The diagnostic model says each case's text.</summary>
	[Theory]
	[MemberData(nameof(CaseNames))]
	public void The_model_names_the_category(string name)
	{
		var one   = Cases[name];
		var graph = Graph.Value;

		Assert.Equal(one.Said, DiagnosticModel.Read(graph, RefusalParity.Published(graph, one.Method), one.Input).ToString());
	}

	/// <summary>Every form of every machine says each case's text: the outcome, the place and the words.</summary>
	[Theory]
	[MemberData(nameof(MachineCases), DisableDiscoveryEnumeration = true)]
	public void Every_form_of_a_machine_names_the_category(string name, string machine)
	{
		var one   = Cases[name];
		var build = Built(machine);
		var forms = new List<(string Form, string Said)>();

		CollectibleContext.Run(nameof(CategoryNamingTests), build.Image, assembly =>
		{
			foreach (var cell in RefusalParityMatrix.Ask(assembly, build, one.Input, [null, 1, 2, 3]))
				if (cell.Ran == machine && cell.Read == one.Method)
					forms.Add((cell.Form, Said(cell)));
		});

		if (forms.Count == 0)
		{
			Assert.True(
				NotRead.Contains((name, machine)),
				$"{machine} reads no form of {one.Method}, and the case is not pinned as one it does not read");
			Assert.Skip($"{machine} reads no form of {one.Method}: another machine does wherever it is asked for");
		}

		Assert.False(
			NotRead.Contains((name, machine)),
			$"{machine} reads {forms.Count} forms of {one.Method}, which is pinned as one it does not read");

		// A form that throws tells no outcome: it is held to the place and the words.
		var placed = one.Said[one.Said.IndexOf('@', StringComparison.Ordinal)..];
		var wrong  = forms.Where(form => form.Said != (form.Said.StartsWith('@') ? placed : one.Said)).ToList();

		Assert.True(wrong.Count == 0, $"{name}, {machine}: {one.Said}\n" + string.Join("\n",
			wrong.GroupBy(static form => form.Said, StringComparer.Ordinal)
				.Select(static group => $"  {group.Key} <- {string.Join(", ", group.Select(static form => form.Form))}")));
	}

	/// <summary>A refusal as a case says it; a form that throws tells no outcome, and says only the place and the words.</summary>
	static string Said(RefusalParityMatrix.Cell cell)
	{
		if (cell.Success)
			return "ok";

		var outcome = cell.Outcome switch
		{
			"Incomplete" => "starved",
			"NoMatch" => "no",
			_         => "",
		};

		return $"{outcome}@{cell.Position} {cell.Error}";
	}

	static readonly Lazy<RecognitionGraph> Graph = new(static () => GrammarNormalizer.Normalize(GrammarBinder.Bind(
		DotGram.Grammar.Parsing.GramParser.Parse(
			DotGram.Grammar.Parsing.GramLexer.Tokenize(Grammar, RoslynCSharpScanner.Instance)).File!)));

	static readonly Dictionary<string, RefusalParityMatrix.Build> Builds = [];

	static RefusalParityMatrix.Build Built(string machine)
	{
		lock (Builds)
		{
			if (!Builds.TryGetValue(machine, out var build))
				Builds[machine] = build = RefusalParityMatrix.Compile(Grammar, machine) ??
					throw new InvalidOperationException($"the grammar does not compile for {machine}");

			return build;
		}
	}
}
