using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// How many times the constructions of a grammar run with the memo of units armed, against the memo without units
/// (<c>Machine.MemoUnits.cs</c>). A unit answered from the store skips the reading under it. On the tape nothing is
/// built while a text is read, and the counts are equal. On the immediate carrier that reading built: a part that
/// read a rule of the recursion to its end and refused after it ran the rule's constructions, and read again it
/// would have run them again, so with the units a text can run fewer constructions than without — never more, and
/// never another answer.
/// </summary>
/// <remarks>
/// Whether a given-up reading may run a construction fewer times on the immediate carrier is the grammar author's
/// to be promised or not, and is not settled; the units are written by no build. This holds the difference to what
/// it is today, so that a change to it is seen: the same counts on the tape, and on the immediate carrier fewer
/// runs on a few texts, none more.
/// </remarks>
public sealed class MemoUnitConstructionCountTests(ITestOutputHelper output)
{
	const string Lexical =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tName = ['a'..'c']+\n" +
		"}\n";

	/// <summary>The grammar of the units' equality tests, every construction counted.</summary>
	const string Plain =
		Lexical +
		"Start : @string = a: A & eof => @(Grammar.Run(a))\n" +
		"A : @string = b: B => @(Grammar.Run(b)) | c: C => @(Grammar.Run(c)) | l: L => @(Grammar.Run(l)) | n: Lexical.Name => @(Grammar.Run(n))\n" +
		"B : @string = '(' & a: A & ')' & '+' => @(Grammar.Run(\"+\" + a))\n" +
		"C : @string = '(' & a: A & ')' & '-' & t: T? => @(Grammar.Run(\"-\" + a + t))\n" +
		"T : @string = '!' & a: A & '!' => @(Grammar.Run(\"!\" + a))\n" +
		"L : @string = '[' & items: I* & last: A & ']' => @(Grammar.Run(\"[\" + string.Join(\",\", items) + \";\" + last + \"]\"))\n" +
		"I : @string = a: A & ',' => @(Grammar.Run(a))\n" +
		"parse Start\n";

	const string Members = "public static int Runs; public static string Run(string value) { Runs++; return value; }";

	[Theory]
	[InlineData("immediate")]
	[InlineData("deferred")]
	public void Units_armed_run_no_construction_more_and_on_the_immediate_carrier_some_fewer(string carrier)
	{
		var with    = Compiled(carrier, 0);
		var without = Compiled(carrier, null);
		var bare    = Compiled(carrier, null, memo: false);
		var random  = new Random(17);

		string[] tokens = ["(", ")", "+", "-", "a", "b", "!", "[", "]", ","];

		var texts     = 0;
		var differing = new List<string>();
		long runsWith = 0, runsWithout = 0, runsBare = 0, bareDiffer = 0, more = 0;

		for (var i = 0; i < 20_000; i++)
		{
			var text = string.Join(" ", Enumerable.Range(0, random.Next(16)).Select(_ => tokens[random.Next(tokens.Length)]));

			var one   = Runs(with, text);
			var other = Runs(without, text);
			var none  = Runs(bare, text);

			runsBare += none;

			if (none != other)
				bareDiffer++;

			texts++;
			runsWith    += one;
			runsWithout += other;

			if (one > other)
				more++;

			if (one != other && differing.Count < 10)
				differing.Add($"'{text}': {one} with the units, {other} without");
		}

		// Nests that fail after the bracket closed, where a unit is asked again at the same token.
		foreach (var depth in new[] { 2, 4, 8 })
		{
			var text = string.Concat(Enumerable.Repeat("( ", depth)) + "a" + string.Concat(Enumerable.Repeat(" ) -", depth)) + " ! a";
			var one  = Runs(with, text);
			var other = Runs(without, text);

			texts++;
			runsWith    += one;
			runsWithout += other;

			if (one > other)
				more++;

			if (one != other)
				differing.Add($"'{text}': {one} with the units, {other} without");
		}

		output.WriteLine($"{carrier}: {texts:N0} texts, constructions run {runsWith:N0} with the units, {runsWithout:N0} without; {differing.Count}{(differing.Count == 10 ? " or more" : "")} texts differ; with no memo at all {runsBare:N0}, {bareDiffer:N0} texts differ from the memo without units.");
		output.WriteLine(string.Join("\n", differing));

		// Today's memo runs every construction the parser with no memo runs: what differs below is the units'.
		Assert.Equal(0, bareDiffer);
		Assert.Equal(0, more);

		if (carrier == "deferred")
		{
			Assert.Empty(differing);
			Assert.Equal(runsWithout, runsWith);
		}
		else
		{
			Assert.NotEmpty(differing);
			Assert.True(runsWith < runsWithout && runsWithout - runsWith < runsWithout / 100, $"{runsWith} runs with the units, {runsWithout} without.");
			Assert.Equal((7, 8), (Runs(with, "( [ b ] !"), Runs(without, "( [ b ] !")));
		}
	}

	static int Runs(Type parser, string text)
	{
		var field  = parser.GetField("Runs", BindingFlags.Public | BindingFlags.Static)!;
		var method = parser.GetMethod("TryParseStart", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, binder: null, [typeof(string)], modifiers: null)!;

		field.SetValue(null, 0);
		method.Invoke(null, [text]);

		return (int)field.GetValue(null)!;
	}

	static Type Compiled(string carrier, int? units, bool memo = true)
	{
		var host = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
			"Host",
			[Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("public partial class Grammar { " + Members + " }")],
			EmittedCode.References);

		var result = GramCompiler.Compile(Plain, new GramCompilerOptions
		{
			ClassName        = "Grammar",
			CSharpScanner    = RoslynCSharpScanner.Instance,
			SymbolResolver   = new RoslynSymbolResolver(host, "Grammar"),
			Lexical          = true,
			Carrier          = carrier == "deferred" ? CarrierKind.Deferred : CarrierKind.Immediate,
			MemoiseFailures  = true,
			MemoiseSuccesses = true,
			MemoUnitBudget   = units,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return EmittedCode.Compile(result.Sources[0].Text, "Grammar", declarationMembers: Members).GetType("Grammar")!;
	}
}
