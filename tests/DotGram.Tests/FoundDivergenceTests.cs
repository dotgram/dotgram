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
/// Four defects, found by random grammars and kept here as they were found, each beside the shortest
/// grammars that show it.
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
/// <para>
/// An optional one character decides, at the end of braces, was entered on that character with no way
/// back to its skip: what follows could not begin there. Inside braces the skip ends the braces, which
/// keep it, so a body that failed went back to a way inside the braces the semantics never reach.
/// <c>'a' &amp; { ('b' &amp; 'c' &amp; Start?)? | 'b' }</c> accepted <c>ab</c> by the second alternative.
/// Over kinds the end of every alternative of a choice keeps what reached it, and so does the end of a
/// rule marked <c>?</c>: the same there without braces (<see cref="TokenRows"/>).
/// </para>
/// <para>
/// A repetition whose turn leads with a trivia without braces was told from what follows it by what
/// each reads past the seam, as if the seam read the same run for both. It gives back, so a side that
/// begins with a character of the trivia may begin inside the run: the loop was read as one that
/// never gives a turn back, and a left recursion took a turn the continuation needed.
/// <c>S = S &amp; 'c' | 'b'?</c> before <c>' ' &amp; 'c'</c> refused <c>a c</c>. Only over characters:
/// over kinds the trivia is in braces, whose run is not split.
/// </para>
/// <para>
/// And one defect of the semantics, where both parsers were right: a turn of <c>X?</c> that read nothing
/// was set aside behind the body's other readings, and lost what it bound. It is a reading in its place,
/// <c>X?</c> is <c>X | ()</c>: <c>{ ('a'? | 'b')? }</c> reads nothing on <c>b</c>, and so refuses it.
/// </para>
/// </remarks>
public sealed class FoundDivergenceTests
{
	/// <param name="Name">What the row is.</param>
	/// <param name="Grammar">The grammar, publishing <c>Start</c>.</param>
	/// <param name="Alphabet">The characters the inputs are made of.</param>
	/// <param name="Longest">The longest input asked.</param>
	/// <param name="Found">The input the defect was found on.</param>
	/// <param name="Accepted">Whether the reference accepts <paramref name="Found"/>.</param>
	sealed record Row(string Name, string Grammar, string Alphabet, int Longest, string Found, bool Accepted = true);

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

		new("a left-recursive rule inside another, the shortest", """
			trivia = [' ']*
			Start  = Start & 'a' & R | 'c'
			R      = R & 'b' & 'c' | 'c'
			""", "abc ", 6, "c a cbc"),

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

		new("braces around a rule that recurses, before more", """
			Start = { R } & 'b'
			R     = 'a' & R & 'c' | 'c'?
			""", "abc", 5, "acb"),

		new("captured braces around a rule that recurses", """
			Start = c: { R } & d: 'b'?
			R     = 'a' & R & 'c' | 'c'?
			""", "abc", 5, "ac"),

		new("braces around a rule whose last alternative is a call that may read nothing", """
			Start = { R }
			R     = 'a' & R & 'c' | N
			N     = 'c'?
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

		new("braces in a choice between two seams", """
			trivia = [' ']*
			Start  = X & 'a'
			X      = 'b' & ({ 'a'* } | 'c')
			""", "abc ", 5, "b  a"),

		new("captured braces between two seams", """
			trivia = [' ']*
			Start  = X & 'a'
			X      = 'b' & c: { 'a'* }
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

		// An optional one character decides, entered at the end of braces with no way back to its skip.
		new("braces around a choice whose first alternative is an optional that recurses", """
			Start = 'a' & { ('b' & 'c' & Start?)? | 'b' }
			""", "abc", 5, "ab", false),

		new("braces around a choice whose first alternative is an optional, the shortest", """
			Start = { ('b' & 'c' & Start?)? | 'b' }
			""", "abc", 5, "b", false),

		new("braces around an optional after a choice", """
			Start = { ('a' | "ab") & ('b' & Start)? }
			""", "ab", 6, "ab", false),

		new("braces around an optional with a captured lookahead", """
			Start = { 'b' & ('b' & c7: (?= 'b'))? | 'b'* }
			""", "abc", 5, "bb", false),

		new("braces around an optional whose body cannot hold", """
			Start = ['a'..'b'] & Start & 'a' | ("cc" & R2)?
			R2    = { ({ ([^ 'b'] | ('b' & R3)?) } | (['a'..'b'] | 'c'*)) } & [^ 'b'] & R3
			R3    = Start? & (?! 'a'?) & (?= (?! [^ 'a']))
			""", "abc", 4, "ccbc", false),

		// A turn that leads with a seam, compared with what follows past it where the seam gives back.
		new("a left recursion after a seam, before what begins with a space", """
			trivia = [' ']*
			Start  = Start & "cc" | R1?
			R1     = { ({ R3 } | [^ 'c']?) } & ("ca" & Start & [^ 'c'])
			R2     = 'a' & { "bc"? } & ('a'? & R3 & 'a')
			R3     = R3 & "cc" | c5: ['a'..'b']+
			""", "ac ", 5, "ca cc"),

		new("a left recursion that may read nothing, before a space, the shortest", """
			trivia = [' ']*
			Start  = 'a' & S & ' ' & 'c'
			S      = S & 'c' | 'b'?
			""", "abc ", 5, "a c"),

		new("a left recursion whose turn reads a space past the seam", """
			trivia = [' ']*
			Start  = 'a' & S & 'c'
			S      = S & ' ' & 'c' | 'b'
			""", "abc ", 5, "ab c"),

		new("a left recursion whose turn reads a space past the seam and gives back", """
			trivia = [' ']*
			Start  = 'a' & S & 'c'
			S      = S & ' ' & ('c' | "cd") | 'b'
			""", "abcd ", 5, "ab c"),

		new("a left recursion seeded by a space", """
			trivia = [' ']*
			Start  = (R1 & ("cc" & R1)?) & R1 & (' ' | 'c')
			R1     = R1 & 'b' | ' '
			""", "abc ", 5, "  bc"),

		// The same where the trivia reads a literal without regard to case: its run splits before either case.
		new("a left recursion whose turn reads the trivia's literal in the other case", """
			trivia = 'x'i*
			Start  = 'a' & S & 'c'
			S      = S & 'X' & 'c' | 'b'
			""", "abcxX", 5, "abXc"),

		new("a left recursion that may read nothing, before the trivia's literal in the other case", """
			trivia = 'x'i*
			Start  = 'a' & S & 'X' & 'c'
			S      = S & 'c' | 'b'?
			""", "abcxX", 5, "aXc"),

		new("a recursion before what the trivia reads without regard to case", """
			trivia = (' ' | 'C'i)*
			Start  = 'b' & Start & 'c' | 'a'*
			""", "abcC ", 5, "bc"),

		// A repetition bounded at one turn over a body that may read nothing: the empty reading is a reading in its
		// place, `X?` is `X | ()`. The semantics set it aside behind the body's other readings, and so differed from
		// both parsers wherever braces keep the first reading.
		new("braces around an optional whose body may read nothing", """
			Start = { ('a'? | 'b')? }
			""", "ab", 4, "b", false),

		new("braces around an optional whose body may read nothing, before more", """
			Start = { ('a'? | 'b')? } & 'b'
			""", "ab", 4, "bb", false),

		new("braces around a count of at most one whose body may read nothing", """
			Start = { ('a'? | 'b'){0,1} } & 'b'
			""", "ab", 4, "b"),

		new("braces around a count of exactly one whose body may read nothing", """
			Start = { ('a'? | 'b'){1} } & 'b'
			""", "ab", 4, "b"),

		new("a binding in a count of one whose turn reads nothing", """
			Start = { ($q: ('a'? | 'b')){1} } & 'c' & $q
			""", "abc", 4, "c"),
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

		Assert.True(
			EmittedCode.Match(assembly, "Grammar", "TryParseStart", row.Found).IsSuccess == row.Accepted,
			$"\"{row.Found}\" {(row.Accepted ? "refused" : "accepted")}");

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

	/// <summary>
	/// Grammars read over kinds (<see cref="GramCompilerOptions.Lexical"/>), on which the engine answered
	/// otherwise than methods: there a choice keeps the first alternative that matches, so the end of each
	/// keeps what reached it, as the end of braces does over characters. Methods is the answer here; the
	/// reference reads characters.
	/// </summary>
	static readonly Row[] TokenRows =
	[
		new("over kinds, braces around a choice whose first alternative is an optional", """
			trivia = { ' '* }
			Start  = A & { (B & C & Start?)? | B }
			A      = 'a'
			B      = 'b'
			C      = 'c'
			""", "abc ", 4, "ab", false),

		new("over kinds, a choice whose first alternative is an optional", """
			trivia = { ' '* }
			Start  = A & ((B & C & Start?)? | B)
			A      = 'a'
			B      = 'b'
			C      = 'c'
			""", "abc ", 4, "ab", false),

		new("over kinds, a rule marked to give back whose first alternative is an optional", """
			trivia = { ' '* }
			Start  = A & X
			X?     = (B & C & Start?)? | B
			A      = 'a'
			B      = 'b'
			C      = 'c'
			""", "abc ", 4, " ab ", false),

		new("over kinds, braces around a rule whose first alternative is an optional", """
			trivia = { ' '* }
			Start  = A & { X }
			X      = (B & C & Start?)? | B
			A      = 'a'
			B      = 'b'
			C      = 'c'
			""", "abc ", 4, "ab", false),

		new("over kinds, braces around an optional with a captured lookahead", """
			trivia = { ' '* }
			Start  = { B & (B & c7: (?= B))? | B* }
			B      = 'b'
			""", "abc ", 4, "bb", false),
	];

	public static TheoryData<string> TokenCases
	{
		get
		{
			var cases = new TheoryData<string>();

			foreach (var row in TokenRows)
				cases.Add(row.Name);

			return cases;
		}
	}

	/// <summary>
	/// Read over kinds, the parser by methods and the engine compile, answer the input the defect was found
	/// on as methods does, and answer every input alike.
	/// </summary>
	[Theory]
	[MemberData(nameof(TokenCases))]
	public void Over_kinds_the_engine_answers_as_methods_do(string name)
	{
		var row        = TokenRows.Single(one => one.Name == name);
		var grammar    = row.Grammar + "\nparse Start\n";
		var assemblies = new[] { true, false }.Select(direct =>
		{
			var result = GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName     = "Grammar",
				Direct        = direct,
				Lexical       = true,
				CSharpScanner = RoslynCSharpScanner.Instance,
			});

			Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

			return EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
		}).ToArray();

		foreach (var assembly in assemblies)
		{
			Assert.True(
				EmittedCode.Match(assembly, "Grammar", "TryParseStart", row.Found).IsSuccess == row.Accepted,
				$"\"{row.Found}\" {(row.Accepted ? "refused" : "accepted")}");
		}

		var differ = new List<string>();

		foreach (var input in Inputs(row.Alphabet, row.Longest))
		{
			var methods = EmittedCode.Match(assemblies[0], "Grammar", "TryParseStart", input).IsSuccess;
			var engine  = EmittedCode.Match(assemblies[1], "Grammar", "TryParseStart", input).IsSuccess;

			if (methods != engine)
				differ.Add($"\"{input}\": methods {methods}, engine {engine}");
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
