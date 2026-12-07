using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A grammar whose shared-recursion analysis reached its budget (GRAM4068) is parsed exactly as it
/// would be had the analysis finished: the budget can cost a nest its memo, never an answer.
/// </summary>
/// <remarks>
/// <para>
/// What the analysis finds reaches the parser in one place: which rules' successes the reader
/// remembers, and for which choices (<c>Machine.ChooseKept</c>). Every rule it may choose is one the
/// reader could remember anyway, one whose reading depends on nothing but where it begins
/// (<c>Machine.MemoReach</c>), so answering a second entry from the memo is answering what reading it
/// again would. A budget that ends the analysis early leaves fewer pairs, or other witnesses, and so
/// other rules remembered or none: other costs, the same answers.
/// </para>
/// <para>
/// Held two ways. Over tokens, where the memo is written, a grammar of several choices through one
/// recursion is compiled with the budget cut down to every few steps of its analysis, so that it
/// ends at many points, and each parser answers a set of nests and random texts exactly as the one
/// compiled with the analysis finished, value and position included. Over characters, where
/// nothing is remembered, the reviewer's grammar that reaches the budget is written byte for byte
/// as it is with the budget raised until the analysis finishes.
/// </para>
/// </remarks>
[Collection(typeof(Alone))]
public sealed class SharedRecursionBudgetSoundnessTests
{
	/// <summary>Several alternatives that read a bracket of the recursion before the sign tells them apart, through two rules of it.</summary>
	const string Nested =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tName = ['a'..'z']+\n" +
		"}\n" +
		"Start : @string = a: A & eof => @(a)\n" +
		"A : @string = b: B => @(b) | c: C => @(c) | d: D => @(d) | n: Lexical.Name => @(n)\n" +
		"B : @string = '(' & a: A & ')' & '+' => @(\"+\" + a)\n" +
		"C : @string = '(' & a: A & ')' & '-' => @(\"-\" + a)\n" +
		"D : @string = '(' & e: E & ')' & '*' => @(\"*\" + e)\n" +
		"E : @string = '[' & a: A & ']' => @(\"[\" + a + \"]\") | a: A & ',' => @(a + \",\") | a: A => @(a)\n" +
		"parse Start\n";

	[Fact]
	public void Over_tokens_a_parser_whose_analysis_was_cut_answers_as_the_finished_one()
	{
		var (finished, full, _) = Compile(Nested, scale: 1);

		Assert.Equal(0, full.PastEffort + full.PastSpread);
		Assert.Contains(full.Found, static pair => pair.Level >= SharedRecursion.Remembered);

		var reference = EmittedCode.Compile(finished, "Grammar");
		var inputs    = Inputs();
		var sources   = new HashSet<string>(StringComparer.Ordinal) { finished };
		var cut       = 0;

		// The budget scaled down so that the analysis ends after a handful of steps, then after more.
		foreach (var scale in new[] { 1e-7, 3e-7, 1e-6, 2e-6, 5e-6, 1e-5, 3e-5, 1e-4 })
		{
			var (source, searched, diagnostics) = Compile(Nested, scale);

			if (searched.Incomplete.Count == 0)
				continue;

			cut++;

			Assert.Contains(diagnostics, static one => one.Id == GramCompiler.SharedRecursionsIncomplete);

			if (!sources.Add(source))
				continue;

			var parser = EmittedCode.Compile(source, "Grammar");

			foreach (var input in inputs)
				Assert.True(
					Equals(EmittedCode.Match(reference, "Grammar", "TryParseStart", input), EmittedCode.Match(parser, "Grammar", "TryParseStart", input)),
					$"scale {scale}: \"{input}\" is answered otherwise than with the analysis finished");
		}

		// The budget did end the analysis, at points that remember differently.
		Assert.True(cut >= 4, $"the analysis was cut at {cut} of the scales only");
		Assert.True(sources.Count >= 3, $"the cut analyses wrote {sources.Count - 1} parsers other than the finished one's: the test reaches too few memo choices");
	}

	/// <summary>
	/// Thirty-four rules, a chain of them that may each read nothing, through lookaheads and options: a
	/// reviewer's random grammar made small, which reaches the limit of one expansion. Before the
	/// analysis read places once per set of rules entered it passed eight gigabytes.
	/// </summary>
	const string PastTheBudget = """
		R0 = R1
		R1 = R2
		R2 = "if"i & R42?
		R4 = "ab" & R6
		R6 = 'A' & R10
		R10 = ?='x' & R11 & R12? | 'a' & R37
		R11 = ?='x' & R12
		R12 = ?='a' & R13 & R14?
		R13 = ?='x' & R14
		R14 = R15
		R15 = ?='x' & R16
		R16 = R17
		R17 = ?='x' & R18 & R19?
		R18 = R19
		R19 = R20
		R20 = ?='x' & R21
		R21 = ?='a' & R22
		R22 = R23 | 'a' & R17?
		R23 = R24 & R25?
		R24 = R25
		R25 = R26
		R26 = R27
		R27 = R28
		R28 = R29
		R29 = R30
		R30 = ?='a' & R31 | 'b' & R24?
		R31 = R32 | "ab"*
		R32 = R33 | "if"i?
		R33 = R34 & R35? | "if"i?
		R34 = ?='x' & R35 | "ab" & R4
		R35 = R36
		R36 = R37 | "if"i?
		R37 = 'b'* & "if"i?
		R42 = 'x' & R21
		parse R0
		""";

	[Fact]
	public void A_grammar_past_the_budget_finishes_within_it_and_is_told()
	{
		var before = GC.GetAllocatedBytesForCurrentThread();

		var (_, searched, diagnostics) = Compile(PastTheBudget, scale: 1, lexical: false);

		var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.True(searched.PastSpread > 0 || searched.PastEffort > 0, "the grammar no longer reaches the budget");
		Assert.True(searched.Work <= searched.Budget + 1_000_000, $"the search took {searched.Work} steps of {searched.Budget}");
		Assert.NotEmpty(searched.Incomplete);
		Assert.Single(diagnostics, static one => one.Id == GramCompiler.SharedRecursionsIncomplete);
		Assert.True(allocated < 4L << 30, $"compiling it allocated {allocated >> 20} MB");
	}

	[Fact]
	public void Over_characters_a_grammar_past_the_budget_is_written_as_with_the_analysis_finished()
	{
		var (within, cut, _)         = Compile(PastTheBudget, scale: 1, lexical: false);
		var (unbounded, finished, _) = Compile(PastTheBudget, scale: 20, lexical: false);

		Assert.NotEmpty(cut.Incomplete);
		Assert.Empty(finished.Incomplete);
		Assert.Equal(unbounded, within);
	}

	static (string Source, SharedRecursion.Result Searched, IReadOnlyList<GramDiagnostic> Diagnostics) Compile(string grammar, double scale, bool lexical = true)
	{
		SharedRecursion.Result? searched = null;

		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName               = "Grammar",
			CSharpScanner           = RoslynCSharpScanner.Instance,
			SymbolResolver          = Resolver(),
			Lexical                 = lexical,
			SharedRecursionScale    = scale,
			SharedRecursionSearched = one => searched = one,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);
		Assert.NotNull(searched);

		return (string.Concat(result.Sources.Select(static one => one.Text)), searched, result.Diagnostics);
	}

	/// <summary>Nests of every sign to five levels, with brackets and commas, and random texts of the same letters.</summary>
	static List<string> Inputs()
	{
		var inputs = new List<string> { "", "a", "(a)+", "(a)-", "([a])*", "(a,)*" };
		var random = new Random(4068);

		for (var depth = 1; depth <= 5; depth++)
			for (var round = 0; round < 12; round++)
			{
				var text = new StringBuilder("a");

				for (var level = 0; level < depth; level++)
				{
					text = random.Next(5) switch
					{
						0 => new StringBuilder("(").Append(text).Append(")+"),
						1 => new StringBuilder("(").Append(text).Append(")-"),
						2 => new StringBuilder("([").Append(text).Append("])*"),
						3 => new StringBuilder("(").Append(text).Append(",)*"),
						_ => new StringBuilder("(").Append(text).Append(")*"),
					};
				}

				inputs.Add(text.ToString());

				// The same, broken at one place: refusals must agree as well, position included.
				var broken = text.ToString().ToCharArray();

				broken[random.Next(broken.Length)] = "()[]a+-*,"[random.Next(9)];
				inputs.Add(new string(broken));
			}

		return inputs;
	}

	/// <summary>What the generator asks C# questions of: the host as a build would have it.</summary>
	static RoslynSymbolResolver Resolver()
	{
		var host = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
			"Host",
			[Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("public partial class Grammar { }")],
			EmittedCode.References);

		return new RoslynSymbolResolver(host, "Grammar");
	}
}
