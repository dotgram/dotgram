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
	[InlineData(
		"public sealed record Pair(int Left, string Right);",
		"Num : long = ['0'..'9']+ => @long.Parse(parserText)\nOther : @Pair = left: Num & ';' & right: W", "left: Num", "GRAM4056")]
	[InlineData(
		"public sealed class Pair { public Pair(string left, string right) { } public Pair(string right) { } public Pair(int right) { } }",
		"Other : @Pair = right: W | left: W & ';' & right: W", "right: W |", "GRAM4008")]
	[InlineData(
		"public sealed class Many { public Many(string head, string[] rest) { } }",
		"Other : @Many = head: W & (',' & rest: W)+", "rest: W", "GRAM4056")]
	public void What_the_host_type_cannot_take_is_said_on_the_grammar(string record, string rule, string at, string id)
	{
		var source = Hosted(Words + rule + "\nparse Other", record);
		var run    = GeneratorDriverTests.RunGenerator(source);
		var said   = Assert.Single(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);

		Assert.Equal(id, said.Id);
		Assert.StartsWith(at, source.Substring(said.Location.SourceSpan.Start), StringComparison.Ordinal);
	}

	/// <summary>
	/// A rule built by its type's properties (§7.3's second way) is held to the same test as one built by a
	/// constructor: a capture the property it fills cannot hold is said on the capture, where the initializer
	/// the generator wrote did not compile (CS0029). A property that may be nothing takes what its type
	/// without the '?' takes.
	/// </summary>
	[Theory]
	[InlineData(
		"public sealed class Pair { public int Left { get; set; } public string Right { get; set; } = \"\"; }",
		"Other : @Pair = left: W & ';' & right: W", "left: W & ';' &")]
	[InlineData(
		"public sealed class Pair { public int Left { get; set; } public string Right { get; set; } = \"\"; }",
		"Num : long = ['0'..'9']+ => @long.Parse(parserText)\nOther : @Pair = left: Num & ';' & right: W", "left: Num")]
	[InlineData(
		"public sealed class Pair { public int? Left { get; set; } public string Right { get; set; } = \"\"; }",
		"Other : @Pair = left: W & ';' & right: W", "left: W & ';' &")]
	[InlineData(
		"public sealed class Pair { public int? Left { get; set; } public string Right { get; set; } = \"\"; }",
		"Num : long = ['0'..'9']+ => @long.Parse(parserText)\nOther : @Pair = left: Num & ';' & right: W", "left: Num")]
	[InlineData(
		"public sealed class Many { public string Head { get; set; } = \"\"; public string[] Rest { get; set; } = []; }",
		"Other : @Many = head: W & (',' & rest: W)+", "rest: W")]
	[InlineData(
		"public sealed class Pair { public string Left { get; set; } = \"\"; public int Right { get; set; } }",
		"Other : @Pair = left: W | left: W & ';' & right: W", "right: W")]
	public void What_a_property_cannot_hold_is_said_on_the_grammar(string type, string rule, string at)
	{
		var source = Hosted(Words + rule + "\nparse Other", type);
		var run    = GeneratorDriverTests.RunGenerator(source);
		var said   = Assert.Single(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);

		Assert.Equal(GrammarNormalizer.ConstructionTypeMismatch, said.Id);
		Assert.StartsWith(at, source.Substring(said.Location.SourceSpan.Start), StringComparison.Ordinal);
	}

	/// <summary>
	/// What C# converts on its own is left alone, as for a constructor: an <c>int</c> into an <c>int?</c> or a
	/// <c>long</c>, text into a <c>string?</c> or an <c>object</c>, and anything into a type of the host's, which may
	/// declare a conversion of its own.
	/// </summary>
	[Theory]
	[InlineData("public int? Value { get; set; }",    "Num : int = ['0'..'9']+ => @int.Parse(parserText)",  "42")]
	[InlineData("public long Value { get; set; }",    "Num : int = ['0'..'9']+ => @int.Parse(parserText)",  "42")]
	[InlineData("public long? Value { get; set; }",   "Num : int = ['0'..'9']+ => @int.Parse(parserText)",  "42")]
	[InlineData("public double? Value { get; set; }", "Num : long = ['0'..'9']+ => @long.Parse(parserText)", "42")]
	[InlineData("public string? Value { get; set; }", "Num = ['0'..'9']+",                                 "42")]
	[InlineData("public object? Value { get; set; }", "Num = ['0'..'9']+",                                 "42")]
	[InlineData("public Digits? Value { get; set; }", "Num = ['0'..'9']+",                                 "<42>")]
	public void What_a_property_can_hold_builds(string property, string number, string expected)
	{
		const string digits =
			"public sealed class Digits { public Digits(string text) { Text = text; } public string Text { get; } " +
			"public static implicit operator Digits(string text) { return new Digits(text); } public override string ToString() { return \"<\" + Text + \">\"; } }\n";

		var assembly = GeneratorDriverTests.Build(Hosted(
			number + "\nOther : @Box = value: Num\nparse Other",
			"public sealed class Box { " + property + " }\n" + digits), permittedWarning: "GRAM5007");
		var value    = EmittedCode.Match(assembly, "Probe", "TryParseOther", "42").Value!;

		Assert.Equal(expected, value.GetType().GetProperty("Value")!.GetValue(value)!.ToString());
	}

	/// <summary>
	/// A rule nothing reaches is not generated, so whatever it builds never reaches the C# compiler: a
	/// grammar with one that fills a property with what it cannot hold built before, and still builds.
	/// </summary>
	[Fact]
	public void A_rule_nothing_reaches_is_not_held_to_its_properties()
	{
		var source = Hosted(
			Words + "Lost : @Box = value: W\nOther = W\nparse Other",
			"public sealed class Box { public int Value { get; set; } }");
		var run    = GeneratorDriverTests.RunGenerator(source, out var output);

		Assert.Empty(run.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error));
		Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static one => one.Severity == DiagnosticSeverity.Error));
	}

	/// <summary>
	/// An alternative that makes fewer captures is built by the largest constructor they cover, where
	/// the author wrote one: the rule's own constructor, handed nothing, is for an alternative no other
	/// constructor fits.
	/// </summary>
	[Theory]
	[InlineData("public sealed class Pair { public Pair(string? left, string right) { Left = left; Right = right; } public Pair(string right) : this(\"<one>\", right) { } public string? Left { get; } public string Right { get; } }")]
	[InlineData("public sealed class Pair { public Pair(string left, string right) { Left = left; Right = right; } public Pair(string right) : this(\"<one>\", right) { } public string Left { get; } public string Right { get; } }")]
	[InlineData("public sealed record Pair(string Left, string Right) { public Pair(string Right) : this(\"<one>\", Right) { } }")]
	public void An_alternative_is_built_by_the_constructor_its_own_captures_cover(string type)
	{
		foreach (var carrier in new[] { "Immediate", "Deferred" })
		{
			var assembly = GeneratorDriverTests.Build(Hosted(
				Words + "Other : @Pair = right: W | left: W & ';' & right: W\nparse Other", type, carrier));

			Assert.Equal("Pair { Left = <one>, Right = ab }", Shown(EmittedCode.Match(assembly, "Probe", "TryParseOther", "ab").Value));
			Assert.Equal("Pair { Left = ab, Right = cd }",    Shown(EmittedCode.Match(assembly, "Probe", "TryParseOther", "ab;cd").Value));
		}
	}

	/// <summary>
	/// A params array takes the text of a repeated capture as one element, and an alternative that does
	/// not capture it hands it none.
	/// </summary>
	[Fact]
	public void A_params_array_is_handed_one_element_or_none()
	{
		const string many =
			"public sealed class Many { public Many(string head, params string[] rest) { Head = head; Rest = string.Join(\"|\", rest); } " +
			"public string Head { get; } public string Rest { get; } }";

		var assembly = GeneratorDriverTests.Build(Hosted(
			Words + "Other : @Many = head: W | head: W & (',' & rest: W)+\nparse Other", many));

		string Read(string input)
		{
			var value = EmittedCode.Match(assembly, "Probe", "TryParseOther", input).Value!;

			return value.GetType().GetProperty("Head")!.GetValue(value) + "/" + value.GetType().GetProperty("Rest")!.GetValue(value);
		}

		Assert.Equal("ab/",      Read("ab"));
		Assert.Equal("ab/cdef",  Read("ab,cd,ef"));
	}

	/// <summary>
	/// What an alternative does not make is handed as a default of the parameter's type, which picks
	/// one of two overloads where a bare default fits both (CS0121).
	/// </summary>
	[Fact]
	public void What_is_handed_nothing_is_a_default_of_the_parameters_type()
	{
		var source = Hosted(
			Words + "Other : @Pair = left: W | left: W & ';' & right: W\nparse Other",
			"public sealed record Pair(string Left, string? Right);");
		var generated = string.Concat(GeneratorDriverTests.RunGenerator(source).Results
			.SelectMany(static one => one.GeneratedSources)
			.Select(static one => one.SourceText.ToString()));

		Assert.Contains("new Pair(left, default(string))", generated, StringComparison.Ordinal);
	}

	/// <summary>
	/// A type with required members is not built by a constructor that does not say it sets them: the
	/// call wrote nothing after it, and C# refused it in the generated file (CS9035).
	/// </summary>
	[Fact]
	public void A_constructor_that_leaves_required_members_unset_is_not_chosen()
	{
		var source = Hosted(
			Words + "Other : @Pair = left: W & ';' & right: W\nparse Other",
			"public sealed class Pair { public Pair(string left, string right) { } public required string Tag { get; init; } }");
		var said = Assert.Single(GeneratorDriverTests.RunGenerator(source).Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);

		Assert.Equal(GrammarNormalizer.UnbuiltConstruction, said.Id);

		var built = GeneratorDriverTests.Build(Hosted(
			Words + "Other : @Pair = left: W & ';' & right: W\nparse Other",
			"public sealed class Pair { [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Pair(string left, string right) { Left = left; Right = right; Tag = \"t\"; } " +
			"public string Left { get; } public string Right { get; } public required string Tag { get; init; } }"), permittedWarning: "GRAM5007");

		Assert.Equal("Pair { Left = ab, Right = cd }", Shown(EmittedCode.Match(built, "Probe", "TryParseOther", "ab;cd").Value));
	}

	/// <summary>
	/// A type written in full and the same type written under an <c>@using</c> are one type: a rule
	/// typed by the one is an element of a sequence of the other (§4.1 case 2), where it was GRAM4008.
	/// </summary>
	[Fact]
	public void One_type_spelled_in_full_and_under_a_using_is_one_type()
	{
		var assembly = GeneratorDriverTests.Build(
			"namespace Ns2 { public sealed class Item { } }\n" +
			"[DotGram.Gram(\"@using Ns2;\\nIt : @Ns2.Item = 'a' => @(new Ns2.Item())\\nAll : @Item[] = It+\\nparse All\")]\n" +
			"public partial class Probe { }\n",
			permittedWarning: "GRAM5007");

		var items = (Array)EmittedCode.Match(assembly, "Probe", "TryParseAll", "aaa").Value!;

		Assert.Equal(3, items.Length);
	}
}
