using System;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule built by a constructor of its type (§7.3) is built by it on every alternative, and each
/// alternative fills it with the captures it makes. The constructor is chosen by the rule's captures,
/// so one alternative that made them all let the others through unchecked: <c>right: W | left: W &amp;
/// ';' &amp; right: W</c> called a constructor of two with <c>right</c> alone, in the place of
/// <c>left</c> (CS7036, or a wrong value where another constructor took one argument). A capture an
/// alternative does not make is handed nothing where the parameter admits it, left to its default
/// where it has one, and said on the grammar where it does neither.
/// </summary>
public sealed class ConstructorAlternativesTests
{
	const string Words = "W = ['a'..'z']+\n";

	static GramCompilation Compile(string grammar, CarrierKind carrier = CarrierKind.Auto, bool direct = true)
	{
		return GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			Carrier       = carrier,
			Direct        = direct,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});
	}

	static string Shown(object? value)
	{
		if (value is null)
			return "null";

		var type = value.GetType();

		return $"{type.Name} {{ Left = {type.GetProperty("Left")!.GetValue(value) ?? "null"}, Right = {type.GetProperty("Right")!.GetValue(value) ?? "null"} }}";
	}

	/// <summary>A source whose class holds a grammar and the members given.</summary>
	static string Hosted(string grammar, string members, string carrier = "Immediate")
	{
		return
			"#nullable enable\n" +
			"[DotGram.Gram(\"" + grammar.Replace("\n", "\\n") + "\", Carrier = DotGram.GramCarrier." + carrier + ")]\n" +
			"public partial class Probe\n{\n" + members + "\n}\n";
	}

	/// <summary>The grammar's own type, whose member is captured on every path of its rule: nothing can stand in for it.</summary>
	[Fact]
	public void An_alternative_that_does_not_capture_a_parameter_of_a_generated_type_is_said_on_the_grammar()
	{
		var grammar = Words +
			"Pair = left: W & ',' & right: W\n" +
			"Other : Pair = right: W | left: W & ';' & right: W\n" +
			"parse Pair\nparse Other";

		var said = Assert.Single(Compile(grammar).Diagnostics, static one => one.Severity == GramSeverity.Error);

		Assert.Equal(GrammarNormalizer.UnbuiltConstruction, said.Id);
		Assert.StartsWith("right: W | left", grammar.Substring(said.Position), StringComparison.Ordinal);
		Assert.Contains("'left'", said.Message, StringComparison.Ordinal);
	}

	/// <summary>Every alternative is checked, not only the ones after the first that covers the constructor.</summary>
	[Fact]
	public void Each_alternative_that_does_not_capture_a_parameter_is_said()
	{
		var grammar = Words +
			"Pair = left: W & ',' & right: W\n" +
			"Other : Pair = left: W & ';' & right: W | left: W & '!' | right: W & '?'\n" +
			"parse Pair\nparse Other";

		var said = Compile(grammar).Diagnostics.Where(static one => one.Severity == GramSeverity.Error).ToArray();

		Assert.Equal(2, said.Length);
		Assert.All(said, static one => Assert.Equal(GrammarNormalizer.UnbuiltConstruction, one.Id));
		Assert.Contains(said, one => grammar.Substring(one.Position).StartsWith("left: W & '!'", StringComparison.Ordinal));
	}

	/// <summary>The grammar's own type, whose member may be nothing: an alternative without it hands nothing.</summary>
	[Theory]
	[InlineData(CarrierKind.Immediate, true)]
	[InlineData(CarrierKind.Deferred,  true)]
	[InlineData(CarrierKind.Deferred,  false)]
	public void An_alternative_hands_nothing_where_the_generated_type_admits_it(CarrierKind carrier, bool direct)
	{
		var result = Compile(
			Words +
			"Pair = (left: W & ',')? & right: W\n" +
			"Other : Pair = right: W | left: W & ';' & right: W\n" +
			"parse Pair\nparse Other", carrier, direct);

		EmittedCode.Quiet(result.Diagnostics);

		var assembly = EmittedCode.Compile(Assert.Single(result.Sources).Text);

		Assert.Equal("Pair { Left = null, Right = abc }", Shown(EmittedCode.Match(assembly, "Grammar", "TryParseOther", "abc").Value));
		Assert.Equal("Pair { Left = ab, Right = cd }",    Shown(EmittedCode.Match(assembly, "Grammar", "TryParseOther", "ab;cd").Value));
	}

	/// <summary>
	/// A type of the host's: a parameter that may be null is handed null, one with a default is left to
	/// it, and the constructor is called with the rest by name. Called by position, <c>new Pair(right)</c>
	/// handed <c>right</c> to <c>Left</c>.
	/// </summary>
	[Theory]
	[InlineData("public sealed record Pair(string Left, string? Right);",                 "left",  "Pair { Left = ab, Right = null }")]
	[InlineData("public sealed record Pair(string Left = \"none\", string Right = \"\");", "right", "Pair { Left = none, Right = ab }")]
	public void An_alternative_hands_nothing_where_the_host_type_admits_it(string record, string single, string expected)
	{
		foreach (var carrier in new[] { "Immediate", "Deferred" })
		{
			var assembly = GeneratorDriverTests.Build(Hosted(
				Words + $"Other : @Pair = {single}: W | left: W & ';' & right: W\nparse Other", record, carrier));

			Assert.Equal(expected,                       Shown(EmittedCode.Match(assembly, "Probe", "TryParseOther", "ab").Value));
			Assert.Equal("Pair { Left = ab, Right = cd }", Shown(EmittedCode.Match(assembly, "Probe", "TryParseOther", "ab;cd").Value));
		}
	}

	[Theory]
	[InlineData(
		"public sealed record Pair(string Left, string Right);",
		"Other : @Pair = right: W | left: W & ';' & right: W", "right: W |", "GRAM4008")]
	[InlineData(
		"public sealed record Pair(string Left, string Right);",
		"Other : @Pair = (left: W & ';')? & right: W", "left: W & ';')?", "GRAM4008")]
	[InlineData(
		"public sealed record Pair(int Left, string Right);",
		"Other : @Pair = left: W & ';' & right: W", "left: W & ';' &", "GRAM4056")]
	[InlineData(
		"public sealed class Pair { public required string Left { get; init; } public string? Right { get; init; } }",
		"Other : @Pair = right: W | left: W & ';' & right: W", "right: W |", "GRAM4008")]
	public void What_the_host_type_cannot_take_is_said_on_the_grammar(string record, string rule, string at, string id)
	{
		var source = Hosted(Words + rule + "\nparse Other", record);
		var run    = GeneratorDriverTests.RunGenerator(source);
		var said   = Assert.Single(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);

		Assert.Equal(id, said.Id);
		Assert.StartsWith(at, source.Substring(said.Location.SourceSpan.Start), StringComparison.Ordinal);
	}
}
