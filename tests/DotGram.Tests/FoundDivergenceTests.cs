using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Grammars on which a generated parser did not compile, or answered otherwise than the semantics: each
/// compiled by methods and by the engine, and every input over its characters up to a length answered
/// as <see cref="ReferenceInterpreter"/> answers it.
/// </summary>
/// <remarks>
/// <para>
/// Three defects, found by random grammars and kept here as they were found.
/// </para>
/// <para>
/// A repetition inside another one a lowered method keeps in locals was proved a plain loop under one
/// continuation and compiled under another: the proof said what follows a turn past the seam, the
/// compile said anything. Two left-recursive rules under <c>trivia = [' ']*</c> were enough; the inner
/// loop was written with arena entries in a method that has no arena, and the C# did not compile. The
/// same where the loop is a rule of another namespace: its body was proved against the caller's seam.
/// </para>
/// <para>
/// A choice whose last alternative may read nothing, before the end of braces, was read by methods in
/// order with no way back: an earlier alternative that began and failed on its first reading handed the
/// place to the empty one before its other readings were asked for, and the braces kept the empty one.
/// <c>{ R }</c> with <c>R = 'a' &amp; R &amp; 'c' | 'c'?</c> refused <c>ac</c>.
/// </para>
/// <para>
/// Braces that may read nothing between two seams of a trivia without braces were taken to read nothing
/// wherever they stand, so the first seam's longest reading was taken for every split of the run: at its
/// end the braces read what a shorter one leaves to the second seam. <c>X = 'b' &amp; { 'a'* }</c> before
/// <c>&amp; 'a'</c> refused <c>b  a</c>.
/// </para>
/// </remarks>
public sealed class FoundDivergenceTests
{
	/// <param name="Name">What the row is.</param>
	/// <param name="Grammar">The grammar, publishing <c>Start</c>.</param>
	/// <param name="Alphabet">The characters the inputs are made of.</param>
	/// <param name="Longest">The longest input asked.</param>
	/// <param name="Found">The input the defect was found on, which the reference accepts.</param>
	sealed record Row(string Name, string Grammar, string Alphabet, int Longest, string Found);

	static readonly Row[] Rows =
	[
		// A loop inside a loop, both from left recursion, in a lowered method.
		new("two left-recursive rules, one inside the other", """
			trivia = [' ']*
			Start  = Start & 'a' & R1 | R2
			R1     = R1 & "bb" & R2 | R2
			R2     = 'c'
			""", "abc ", 6, "c a cbbc"),

		new("two left-recursive rules, the second called by the first", """
			trivia = [' ']*
			Start  = Start & 'b' & R1 | R1
			R1     = R1 & 'c' & R2 | R2
			R2     = 'a'
			""", "abc ", 6, "a b ac a"),

		// The same, where the inner loop is a rule of a namespace with a trivia of its own.
		new("a left-recursive rule of another namespace", """
			trivia = [' ']*

			namespace L
			{
				trivia = ['_']*
				X      = X & 'b' & 'c' | 'a'
			}

			Start = L.X & 'z'
			""", "abcz_ ", 5, "ab_cz"),

		// An empty last alternative chosen inside braces before an earlier one's other reading.
		new("braces around a rule that recurses", """
			Start = { R }
			R     = 'a' & R & 'c' | 'c'?
			""", "acd", 5, "ac"),

		new("braces around a rule whose part gives back", """
			Start = { R }
			R     = 'a' & S & 'c' | 'c'?
			S     = 'c'?
			""", "acd", 5, "ac"),

		new("a nested look and braces around an optional", """
			trivia = { [' ']* }
			Start  = (((?! 'c' & R1) & [^ 'a']+) | ([^ 'a'] & (?= 'b' & [^ 'b'])) | { R2? })
			R1     = 'a'
			R2     = ((['a'..'b'] & Start & 'b'+) | ['a'..'b'] | (?= { 'a' } & ('c' | 'b')))
			""", "abc", 5, "aab"),

		new("braces as the last alternative of a recursion", """
			Start = 'c' & Start & ['b'..'c'] | { R2 }
			R1    = R2
			R2    = ['a'..'b'] & R2 & 'c' | 'c'?
			""", "abc", 5, "ac"),

		new("braces around an optional that gives back inside", """
			trivia = { [' ']* }
			Start  = (((R3 | R1 | [^ 'c']) | (['a'..'b'] | R4) | 'b') | (?! ([^ 'a'] & R4 & 'a') & ("ca" & 'b')) | "cc"*)
			R1     = { { R3 } }?
			R2     = 'c'
			R3     = c1: { R4? } & c2: R4
			R4     = (('c'{1,2} & "ba"? & ('b' & [^ 'c'])) | { 'b' } | ('a'* | "ab" | (?= 'b' & 'a')))
			""", "abc", 5, "cbaa"),

		new("braces around a rule that ends in an optional rule", """
			Start = ('b' | { R1 } | (?! 'a' & 'b'?))
			R1    = "aa" & R1 & 'c' | R2
			R2    = 'c'?
			R3    = 'c' & R3 & ['a'..'b'] | ("ca"* & ('c' | 'a' | ['a'..'b']) & (['a'..'b'] & R3 & [^ 'b']))
			""", "abc", 5, "aac"),

		new("braces around a rule that recurses through them", """
			Start = { ((['a'..'b'] & R1 & 'e') | ['c'..'d']?) }
			R1    = ['a'..'b'] & Start & 'c'* | "ee"?
			""", "abce", 5, "aaaee"),

		new("braces around two calls of a rule that ends in runs", """
			Start = [^ 'a'] & Start & ['c'..'d'] | { (R1 & ['c'..'d'] & R1) }
			R1    = 'e' & R1 & [^ 'e'] | (['a'..'b'] & 'd'?)* & ['c'..'d']*
			R2    = c1: (['a'..'b'] & R3)* & 'c' & ['c'..'d'] & R3?
			R3    = ['a'..'b'] & R3 & 'a' | 'e'+ & 'e'?
			R4    = 'd' & c1: "be"
			""", "acde", 5, "cea"),

		// Braces between two seams of a trivia without braces.
		new("braces after a seam, before the caller's seam", """
			trivia = [' ']*
			Start  = X & 'a'
			X      = 'b' & { R }
			R      = 'a'*
			""", "ab ", 5, "b  a"),

		new("braces that may read nothing as the last alternative of a recursion", """
			trivia = [' ']*
			Start  = 'a' & Start & "ab" | { R2 }
			R1     = ((('a' | "ab") | ('b' | R4)) & "cc"* & ((R4 & ['b'..'c']) & { 'a' } & ['b'..'c']))
			R2     = 'b' & R2 & 'b' | ['a'..'b']*
			R3     = R3 & ['a'..'b'] & R4 | R4
			R4     = (?= ("ca" | [^ 'c'] | 'c') & ('b' | 'b' | 'a'))?
			""", "ab ", 5, "a ab"),

		new("two braces in a row after a recursion", """
			trivia = [' ']*
			Start  = 'c' & Start & ['a'..'b'] | ({ ['a'..'b'] } & { R1 })
			R1     = 'a'*
			""", "ac ", 5, "ca a"),
	];

	public static TheoryData<string, bool> Cases
	{
		get
		{
			var cases = new TheoryData<string, bool>();

			foreach (var row in Rows)
			{
				cases.Add(row.Name, true);
				cases.Add(row.Name, false);
			}

			return cases;
		}
	}

	/// <summary>
	/// The generated parser compiles, takes the input the defect was found on, and answers every input as
	/// the semantics do.
	/// </summary>
	[Theory]
	[MemberData(nameof(Cases))]
	public void Every_input_is_answered_as_the_reference_answers_it(string name, bool direct)
	{
		var row     = Rows.Single(one => one.Name == name);
		var grammar = row.Grammar + "\nparse Start\n";
		var result  = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			Direct        = direct,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var assembly = EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
		var graph    = GrammarNormalizer.Normalize(
			GrammarBinder.Bind(GramParser.Parse(GramLexer.Tokenize(grammar, RoslynCSharpScanner.Instance)).File));
		var start    = graph.Rules.First(static rule => rule.Name == "Start");

		Assert.True(EmittedCode.Match(assembly, "Grammar", "TryParseStart", row.Found).IsSuccess, $"\"{row.Found}\" refused");

		var differ = new List<string>();

		foreach (var input in Inputs(row.Alphabet, row.Longest))
		{
			var parsed = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess;
			var oracle = ReferenceInterpreter.Parses(graph, start, input);

			if (parsed != oracle)
				differ.Add($"\"{input}\": parser {parsed}, reference {oracle}");
		}

		Assert.True(differ.Count == 0, string.Join("\n", differ.Take(10)));
	}

	static IEnumerable<string> Inputs(string alphabet, int longest)
	{
		var level = new List<string> { "" };

		yield return "";

		for (var length = 1; length <= longest; length++)
		{
			var next = new List<string>(level.Count * alphabet.Length);

			foreach (var head in level)
				foreach (var one in alphabet)
				{
					var input = head + one;

					next.Add(input);

					yield return input;
				}

			level = next;
		}
	}
}
