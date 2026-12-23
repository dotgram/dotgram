using System;
using System.Collections.Generic;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A look whose answer the scanner knows before it runs: a character the choice already loaded makes
/// <c>?!any</c> refuse and <c>?=any</c> match wherever it stands. What is written after a refusal that
/// nothing can skip, or for a refusal nothing can reach, is unreachable code (CS0162): a warning in the
/// consumer's build, an error under warnings as errors, from a file they did not write.
/// </summary>
public sealed class StaticallyDecidedLookTests
{
	public static IEnumerable<object[]> Grammars()
	{
		foreach (var grammar in All)
			yield return [grammar];
	}

	public static readonly string[] All =
	[
		// The refusal that nothing skips, and what follows it in the sequence.
		"Never = ?!any & any\nC = 'a' | Never\nStart : @int = b: C* & ';' => @(b.Length)\npositional parse Start\n",
		"Never = ?!(any) & any\nC = { Never | 'a' }\nStart = C* & ';'\npositional parse Start\n",
		"Never = ?!any & 'x'\nC = 'a' & { Never | 'b' }\nStart = C* & ';'\npositional parse Start\n",
		"C = { ?!any & any | 'a' }\nStart = C & eof\npositional parse Start\n",
		"C = { 'a' | eof & any }\nStart = C & ';'\npositional parse Start\n",
		"C = { ?!any & 'b' | ?!any & 'c' | 'a' }\nStart = C* & ';'\npositional parse Start\n",
		// After the refusing alternative, the alternatives and the look that follow it in the choice.
		"C = { 'a' | ?!any & any | ?!any & 'q' }\nStart = C* & ';'\npositional parse Start\n",
		"C = { 'a' | ?!(any) & 'b' | 'c' }\nStart = C* & ';'\npositional parse Start\n",
		// The look that always holds, with a refusal nothing can reach.
		"Never = ?!none & any\nStart = Never\nparse Start\n",
		"Never = ?!none & any\nC = 'a' | Never\nStart = C* & ';'\npositional parse Start\n",
		"C = { 'a' | ?!none & any }\nStart = C* & ';'\npositional parse Start\n",
		// A refusal in a body that is repeated, and one that is followed by more.
		"C = { ('a' | ?!any & any) & 'z' }\nStart = C* & ';'\npositional parse Start\n",
		"C = { ('a' | ?!any & any)* & 'z' }\nStart = C & eof\npositional parse Start\n",
		"C = { 'a' | ('b' | ?!any & 'x')* & 'c' }\nStart = C* & ';'\npositional parse Start\n",
		// A look inside a positive look: the body that always refuses, and the one that always matches.
		"C = { 'a' | ?=(?!any) & 'c' | 'b' }\nStart = C* & ';'\npositional parse Start\n",
		"C = { 'a' | ?=any & ?!any & any }\nStart = C* & ';'\npositional parse Start\n",
		"C = { ?=(any) & ?!any & 'a' | 'a' }\nStart = C* & ';'\npositional parse Start\n",
		// A positive look that cannot refuse, in the scan of the seam and elsewhere.
		"trivia = { (?=any & ' ' | '#')* }\nStart = 'a' & 'c'\npositional parse Start\n",
		"trivia = { { ' ' | ?=any & '#' }* }\nR1 = { ?=any & 'a' | 'b' }\nStart = R1 & R1\npositional parse Start\n",
		"C = { 'a' | ?=any & 'b' }\nStart = C* & ';'\npositional parse Start\n",
		"C = { 'a' | ?=(any | 'x') & 'b' }\nStart = C* & ';'\npositional parse Start\n",
		// Looks that can refuse where the character is not loaded: the same code as before.
		"C = { 'a' & ?!any | 'b' }\nStart = C* & ';'\npositional parse Start\n",
		"C = { 'a' | ?!('b'?) & any }\nStart = C* & ';'\npositional parse Start\n",
		// A negative look whose body always refuses always holds: its refusal is never reached.
		"C = { 'a' | ?!eof & 'b' }\nStart = C* & ';'\npositional parse Start\n",
		"C = { 'a' | ?!(?!any) & 'b' }\nStart = C* & ';'\npositional parse Start\n",
		"C = { 'a' | ?!(?!any & 'x') & 'b' }\nStart = C* & ';'\npositional parse Start\n",
		"C = { 'a' | ?!eof } & 'z'\nStart = C* & ';'\npositional parse Start\n",
		"C = { ?!eof & 'b' | 'a' }\nStart = C & eof\npositional parse Start\n",
		// A run in the seam that ends at its operand: the label it leaves is not reached once the turn's record is settled.
		"trivia = { { ' ' | \"ab\" & (\"bc\")* }* }\nStart = 'a' & 'c'\npositional parse Start\n",
	];

	/// <summary>
	/// Each grammar is read in every rendering, and the emitted source is compiled with every warning an error
	/// (<see cref="EmittedCode.Compile"/>).
	/// </summary>
	[Theory]
	[MemberData(nameof(Grammars))]
	public void A_look_the_scan_decides_before_it_runs_leaves_no_unreachable_code(string grammar)
	{
		foreach (var options in Renderings())
		{
			var result = GramCompiler.Compile(grammar, options);

			Assert.NotEmpty(result.Sources);
			EmittedCode.Compile(result.Sources[0].Text);
		}
	}

	internal static IEnumerable<GramCompilerOptions> Renderings()
	{
		foreach (var lexical in new[] { false, true })
			foreach (var direct in new[] { true, false })
				foreach (var buffered in new[] { false, true })
					yield return new GramCompilerOptions
					{
						ClassName = "Grammar", Lexical = lexical, Direct = direct, BufferedInput = buffered, CSharpScanner = RoslynCSharpScanner.Instance,
					};
	}
}
