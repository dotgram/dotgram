using System;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A list written <c>X &amp; (sep &amp; X)*</c> with no <c>=&gt;</c>, read by the immediate carrier: the
/// first element and the rest pushed since the mark are taken off the stack into the one array that is
/// the value, rather than the rest taken into an array of its own and copied once more behind the first
/// by the factory. The value is the tape's all the same, and a shape the factory does more for keeps it.
/// </summary>
public sealed class SeparatedListTests
{
	[Theory]
	[InlineData("L : @string[] = X & (',' & X)*",                             "a")]
	[InlineData("L : @string[] = X & (',' & X)*",                             "a,b,c,d,e,f,g,h,i,j")]
	[InlineData("L : @string[] = '(' & first: X & (',' & rest: X)* & ')'",    "(a,b)")]
	[InlineData("L : @string[] = X & (',' & X)+",                             "a,b,c")]
	[InlineData("L : @string[] = X & (',' & X){2,3}",                         "a,b,c")]
	[InlineData("L : @string[] = X & (',' & X)* & when @(true)",              "a,b")]
	[InlineData("L : @string[] = X & (',' & X)*\nX : @string = t: ['a'..'z'] => @(t) | '(' & l: L & ')' => @(string.Join(\" \", l))", "a,(b,(c,d)),e")]
	public void The_first_and_the_rest_are_taken_together(string rule, string input)
	{
		var grammar = Grammar(rule);

		Assert.Contains("values.TakeAfter", Source(grammar, CarrierKind.Immediate), StringComparison.Ordinal);
		Assert.Equal(Parse(grammar, CarrierKind.Deferred, input), Parse(grammar, CarrierKind.Immediate, input));
		Assert.Equal(Parse(grammar, CarrierKind.Deferred, input), Parse(grammar, CarrierKind.Immediate, input, holds: true));
	}

	[Theory]
	[InlineData("L : @string[] = X? & (',' & X)*",                              ",a,b")]
	[InlineData("L : @string[] = X & (',' & X)* & ';' & X",                     "a,b;c")]
	[InlineData("L : @string[] = X & (',' & X)* => @(Tail())",                  "a,b")]
	[InlineData("L : @string[] = f: X & r: (',' & X)* & when @(r.Length < 3)",  "a,b,c")]
	[InlineData("L : @string[] = all: { X & (',' & X)* } => @(all.Split(','))", "a,b")]
	[InlineData("L : @string[] = X & (',' & X)* recover ','",                   "a,b")]
	public void Other_shapes_keep_their_construction(string rule, string input)
	{
		var grammar = Grammar(rule);

		Assert.DoesNotContain("TakeAfter", Source(grammar, CarrierKind.Immediate), StringComparison.Ordinal);
		Assert.Equal(Parse(grammar, CarrierKind.Deferred, input), Parse(grammar, CarrierKind.Immediate, input));
	}

	const string Members = """
		static string[] Tail()
		{
			return new[] { "tail" };
		}
		""";

	static string Grammar(string rule)
	{
		var single = rule.Contains("\nX ", StringComparison.Ordinal) ? "" : "X : @string = t: ['a'..'z'] => @(t)\n";

		return single + rule + "\nparse L";
	}

	static string Source(string grammar, CarrierKind carrier, bool holds = false)
	{
		var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", Carrier = carrier, ConstructionsMayThrow = holds, CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(compiled.Diagnostics);

		return Assert.Single(compiled.Sources).Text;
	}

	static string Parse(string grammar, CarrierKind carrier, string input, bool holds = false)
	{
		var host  = EmittedCode.Compile(Source(grammar, carrier, holds), declarationMembers: Members).GetType("Grammar")!;
		var match = host.GetMethod("TryParseL", [typeof(string)])!.Invoke(null, [input])!;

		return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!
			? string.Join("|", (string[])match.GetType().GetProperty("Value")!.GetValue(match)!)
			: "<refused>";
	}
}
