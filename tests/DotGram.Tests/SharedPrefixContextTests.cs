using System;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A shared leading operand whose reading reaches a hook handed <c>context</c> gives the verdict,
/// the value and the refusal position of the grammar as written.
/// </summary>
/// <remarks>
/// <para>
/// The shape is the expression language's <c>Assignment</c>: eleven alternatives that begin with
/// <c>target: Target</c>, whose reading reaches <c>Name</c>'s <c>when @(context.Knows(name,
/// parserSpan))</c>; and its <c>Postfix</c>, four alternatives that begin with <c>target: Name</c>.
/// A hook may run any number of times, so how often it is asked is not compared; what the grammar
/// answers is.
/// </para>
/// <para>
/// The grammar is held against a twin whose later alternatives call equal but separate rules, which
/// the fold cannot share: the twin is the grammar as written.
/// </para>
/// </remarks>
public sealed class SharedPrefixContextTests
{
	const string Members = "public sealed class Counter { public int Asked; public bool Knows() { Asked++; return true; } }";

	const string Grammar =
		"context : @Counter\n" +
		"Name : @string = n: ['a'..'z']+ & when @(context.Knows()) => @(n)\n" +
		"Start = t: Name & \"+=\" & v: Name | t: Name & '=' & v: Name | t: Name\n" +
		"parse Start\n";

	const string Twin =
		"context : @Counter\n" +
		"Name : @string = n: ['a'..'z']+ & when @(context.Knows()) => @(n)\n" +
		"Second : @string = n: ['a'..'z']+ & when @(context.Knows()) => @(n)\n" +
		"Third : @string = n: ['a'..'z']+ & when @(context.Knows()) => @(n)\n" +
		"Start = t: Name & \"+=\" & v: Name | t: Second & '=' & v: Name | t: Third\n" +
		"parse Start\n";

	[Theory]
	[InlineData("methods/immediate", "x")]
	[InlineData("methods/deferred",  "x")]
	[InlineData("engine",            "x")]
	[InlineData("methods/immediate", "x=y")]
	[InlineData("engine",            "x=y")]
	[InlineData("methods/immediate", "x+=y")]
	[InlineData("methods/deferred",  "x=")]
	[InlineData("engine",            "x+=")]
	[InlineData("methods/immediate", "x=1")]
	public void A_shared_operand_that_reaches_a_context_hook_answers_as_the_grammar_as_written(string reader, string input)
	{
		var grammar = Answer(Grammar, reader, input);
		var twin    = Answer(Twin,    reader, input);

		Assert.Equal(twin, grammar);
	}

	static string Answer(string source, string reader, string input)
	{
		var result = GramCompiler.Compile(source, new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = reader != "engine",
			Carrier        = reader == "methods/immediate" ? CarrierKind.Immediate : CarrierKind.Deferred,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var assembly = EmittedCode.Compile(
			result.Sources[0].Text,
			"Probe",
			declarationMembers: Members,
			sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
		var counter  = assembly.GetType("Probe+Counter")!;
		var context  = Activator.CreateInstance(counter)!;
		var method   = assembly.GetType("Probe")!.GetMethods()
			.Single(one => one.Name == "TryParseStart" && one.GetParameters() is [{ ParameterType: var text }, { ParameterType: var given }] && text == typeof(string) && given == counter);
		var match    = method.Invoke(null, [input, context])!;

		var type = match.GetType();
		var ok   = (bool)type.GetProperty("IsSuccess")!.GetValue(match)!;

		return ok
			? $"accepted «{type.GetProperty("Value")!.GetValue(match)}» at {type.GetProperty("Position")!.GetValue(match)}"
			: $"refused at {type.GetProperty("Position")!.GetValue(match)}";
	}
}
