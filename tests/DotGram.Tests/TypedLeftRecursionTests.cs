using System;
using System.Linq;

using DotGram.Grammar.Model;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A left-recursive rule of a host's type with no <c>=&gt;</c> is not folded (§4.3), so a step that
/// captures — its leading call or an operand after it — is refused (GRAM4039), as it is for a rule of
/// the grammar's own type. The value such a rule takes from its type is a construction on each
/// alternative, written before the rule is rewritten, and it was taken for a fold: the rule was
/// built, and every step's capture was dropped without a word (<c>1+2</c> read as <c>Box(null, 2)</c>).
/// What the type decides to fold stays: a string joins its pieces, an array collects them, a span is
/// the extent; and a rule whose steps capture nothing is the record of its base.
/// </summary>
public sealed class TypedLeftRecursionTests
{
	const string Box =
		"public sealed class Box { public Box? G { get; set; } public int D { get; set; } " +
		"public override string ToString() { return $\"Box({G?.ToString() ?? \"null\"},{D})\"; } }";

	const string Digits = "D : @int = d: ['0'..'9']+ => @(int.Parse(d))\n";

	/// <summary>A source whose class holds the grammar, beside the types it builds.</summary>
	static string Hosted(string types, string grammar)
	{
		return
			"#nullable enable\n" +
			types + "\n" +
			"[DotGram.Gram(\"" + grammar.Replace("\n", "\\n") + "\\nparse G\")]\n" +
			"public partial class Probe\n{\n}\n";
	}

	static string Read(System.Reflection.Assembly assembly, string input)
	{
		var value = EmittedCode.Match(assembly, "Probe", "TryParseG", input).Value;

		return value is Array array
			? "[" + string.Join("; ", array.Cast<object?>().Select(static one => one?.ToString() ?? "null")) + "]"
			: value?.ToString() ?? "null";
	}

	/// <summary>Steps that capture, in rules whose value their host type decides.</summary>
	[Theory]
	[InlineData(Box, Digits + "G : @Box = g: G & '+' & d: D | d: D")]
	[InlineData(
		"public sealed class Box { public int G { get; set; } public int D { get; set; } }",
		Digits + "G : @Box = g: G & '+' & d: D | d: D")]
	[InlineData(
		"public sealed class Box { public Box(Box g, int d) { G = g; D = d; } public Box(int d) { D = d; } public Box? G { get; } public int D { get; } }",
		Digits + "G : @Box = g: G & '+' & d: D | d: D")]
	[InlineData(
		"public sealed record Box(Box? G, int D);",
		Digits + "G : @Box = g: G & '+' & d: D | g: G & '-' & d: D | d: D")]
	[InlineData(Box, Digits + "G : @Box = G & '+' & d: D | d: D")]
	[InlineData(Box, Digits + "G : @Box = g: G & '+' & D | d: D")]
	[InlineData(Box, Digits + "G : @Box? = g: G & '+' & d: D | d: D")]
	public void A_step_that_captures_in_a_rule_of_a_host_type_with_no_construction_is_refused(string types, string grammar)
	{
		var run  = GeneratorDriverTests.RunGenerator(Hosted(types, grammar), out var output);
		var said = Assert.Single(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);

		Assert.Equal(GrammarNormalizer.UnbuiltFoldCapture, said.Id);
		Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static one => one.Severity == DiagnosticSeverity.Error));
	}

	/// <summary>What the type folds, and a rule whose steps capture nothing: built, with the values they had.</summary>
	[Theory]
	[InlineData(Box, Digits + "G : @Box = G & '+' & D | d: D", "1+2", "Box(null,1)")]
	[InlineData(
		"public sealed class Box { public Box(int d) { D = d; } public int D { get; } public override string ToString() { return $\"Box({D})\"; } }",
		Digits + "G : @Box = G & '+' & D | d: D",
		"1+2",
		"Box(1)")]
	[InlineData("", "G : @string = g: G & '+' & d: Dig | d: Dig\nDig = ['0'..'9']+", "1+2", "1+2")]
	[InlineData(Box, Digits + "B : @Box = d: D\nG : @Box[] = g: G & '+' & d: B | d: B", "1+2", "[Box(null,1); Box(null,2)]")]
	[InlineData(Box, Digits + "B : @Box = d: D\nG : @Box[] = G & '+' & B | B", "1+2+3", "[Box(null,1); Box(null,2); Box(null,3)]")]
	[InlineData("", Digits + "G : @SourceSpan = g: G & '+' & d: D | d: D", "1+2", "[0..3)")]
	[InlineData("", Digits + "G : @SourceSpan = G & '+' & D | D", "1+2", "[0..3)")]
	public void A_left_recursion_its_type_folds_is_built(string types, string grammar, string input, string expected)
	{
		var assembly = GeneratorDriverTests.Build(Hosted(types, grammar));

		Assert.Equal(expected, Read(assembly, input));
	}

	/// <summary>Refused as they were: the grammar's own type, a recursion through another rule, a value type.</summary>
	[Theory]
	[InlineData("Num : @int = d: ['0'..'9']+ => @(int.Parse(d))\nG = g: G & '+' & d: Num | d: Num", "GRAM4039")]
	[InlineData(Digits + "G : @Box = g: H & '+' & d: D | d: D\nH : @Box = G", "GRAM4002")]
	[InlineData(Digits + "G : @int = g: G & '+' & d: D | d: D", "GRAM4008")]
	public void A_left_recursion_refused_before_is_refused_still(string grammar, string id)
	{
		var run = GeneratorDriverTests.RunGenerator(Hosted(Box, grammar), out _);

		Assert.Contains(run.Diagnostics, one => one.Severity == DiagnosticSeverity.Error && one.Id == id);
	}
}
