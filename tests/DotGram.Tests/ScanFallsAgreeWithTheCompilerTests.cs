using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using DotGram.Grammar;
using DotGram.Grammar.Emit;

using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What the scanner's writer decides from the text it has written (<c>Machine.ScanWriter.Falls</c>: can control come out
/// of the end of this) is the compiler's own question, and is asked of the compiler here, over the text of every
/// grammar the look tests hold and a sample of random ones, in every rendering. An answer of "cannot" removes code, so
/// it must never be given where the end is reachable; an answer of "can" where it is not only leaves a warning
/// for the grammar's own test to find.
/// </summary>
public sealed class ScanFallsAgreeWithTheCompilerTests
{
	[Fact]
	public void Falls_never_says_a_reachable_end_cannot_be_reached()
	{
		var grammars = StaticallyDecidedLookTests.All.Concat(Sample(seed: 1204, count: 800)).ToList();
		var texts    = new Dictionary<string, bool>(StringComparer.Ordinal);

		foreach (var grammar in grammars)
		{
			foreach (var options in StaticallyDecidedLookTests.Renderings())
			{
				Machine.FallsRead = [];

				try
				{
					GramCompiler.Compile(grammar, options);

					foreach (var (text, falls) in Machine.FallsRead)
						texts[text] = falls;
				}
				finally
				{
					Machine.FallsRead = null;
				}
			}
		}

		// Asked of something: a sample whose texts were never seen would pass for nothing.
		Assert.True(texts.Count > 100, $"only {texts.Count} texts were read");
		Assert.Contains(texts, static one => !one.Value);

		var wrong   = new List<string>();
		var checks  = 0;

		foreach (var (text, falls) in texts)
		{
			// The record of how far a turn got is written in two forms and one stays (Exits): both are asked.
			foreach (var form in new[] { "$1", "$2" })
			{
				var chosen = Regex.Replace(text, @"[ \t]*/\*exit\*/\r?\n(.*?)[ \t]*/\*else\*/\r?\n(.*?)[ \t]*/\*end\*/\r?\n", form, RegexOptions.Singleline);

				chosen = Regex.Replace(chosen, @"/\*exit\*/(.*?)/\*else\*/(.*?)/\*end\*/", form, RegexOptions.Singleline);

				var reachable = EndReachable(chosen);

				checks++;

				// Read the first form too, but only the second is what Falls answers for in the emitted code.
				if (!falls && reachable && form == "$2")
					wrong.Add(chosen);
			}
		}

		Assert.True(checks > 200);
		Assert.Empty(wrong);
	}

	/// <summary>Whether the end of <paramref name="text"/> can be reached, as the compiler's flow analysis says.</summary>
	static bool EndReachable(string text)
	{
		var defined = new HashSet<string>(Regex.Matches(text, @"(?m)^\s*(\w+):(?!:)").Select(static one => one.Groups[1].Value));
		var targets = new HashSet<string>(Regex.Matches(text, @"goto (\w+);").Select(static one => one.Groups[1].Value));
		var outside = string.Concat(targets.Where(target => !defined.Contains(target)).Select(static target => $"{target}: return;\n"));

		var source =
			"static class C { static int furthest, ranOut, quietAt; static void M(System.ReadOnlySpan<char> text, bool marks) { int p = 0; char c = default; dynamic failure = null!;\n" +
			string.Join("\n", Enumerable.Range(0, 64).Select(static i => $"int mark{i} = 0, kept{i} = 0, turns{i} = 0;")) +
			"\n{\n" + text + "\n}\nreturn;\n" + outside + "} }";

		var tree        = CSharpSyntaxTree.ParseText(source);
		var compilation = CSharpCompilation.Create("Flow", [tree], [Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
		var block       = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().First().Body!.Statements.OfType<BlockSyntax>().First();
		var flow        = compilation.GetSemanticModel(tree).AnalyzeControlFlow(block)!;

		Assert.True(flow.Succeeded, $"the compiler could not analyse:\n{text}");

		return flow.EndPointIsReachable;
	}

	/// <summary>Grammars of scanned rules full of looks over characters the choice has loaded.</summary>
	static IEnumerable<string> Sample(int seed, int count)
	{
		var random = new Random(seed);

		string Terminal()
		{
			return random.Next(9) switch
			{
				0 => "'a'", 1 => "'b'", 2 => "\"ab\"", 3 => "\"bc\"", 4 => "['a'..'b']", 5 => "any", 6 => "'c'", 7 => "eof", _ => "\"abc\"",
			};
		}

		string Operand(int depth)
		{
			var pick = random.Next(depth > 0 ? 12 : 7);

			return pick switch
			{
				0 => $"?!{Terminal()}",
				1 => $"?={Terminal()}",
				2 => "?!any",
				3 => "?=any",
				4 => $"({Terminal()})*",
				5 => $"({Terminal()})?",
				6 => Terminal(),
				7 => $"?!({Choice(depth - 1)})",
				8 => $"?=({Choice(depth - 1)})",
				9 => $"({Choice(depth - 1)})*",
				10 => $"({Choice(depth - 1)})",
				_ => $"?!?!{Terminal()}",
			};
		}

		string Sequence(int depth)
		{
			var parts = new List<string>();

			if (random.Next(3) == 0)
				parts.Add(Terminal());

			for (var i = 0; i < 1 + random.Next(2); i++)
				parts.Add(Operand(depth));

			return string.Join(" & ", parts);
		}

		string Choice(int depth)
		{
			return string.Join(" | ", Enumerable.Range(0, random.Next(100) < 55 ? 2 + random.Next(2) : 1).Select(_ => Sequence(depth)));
		}

		for (var i = 0; i < count; i++)
		{
			var trivia = random.Next(5) == 0 ? $"trivia = {{ ({Choice(1)})* }}\n" : "";

			yield return $"{trivia}C = {{ {Choice(2)} }}\nStart = C* & ';'\npositional parse Start\n";
		}
	}
}
