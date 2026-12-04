using System;
using System.Linq;

using DotGram.Grammar.Model;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule whose names cover no constructor of its type is built by the type's settable properties
/// (§7.3's second way) only where C# can make the type with no arguments: <c>new T { … }</c> is
/// <c>new T() { … }</c>. A type that cannot be made so had the initializer written for it all the
/// same, and the generated file did not compile (CS7036, CS0122, CS0144); it is refused on the
/// grammar instead, as a type with nothing to set is.
/// </summary>
public sealed class InitializerConstructionTests
{
	const string Grammar = "Num = ['0'..'9']+\nG : @Value = x: Num\nparse G";

	/// <summary>A source whose class holds the grammar, beside the type it builds.</summary>
	static string Hosted(string type)
	{
		return
			"#nullable enable\n" +
			type + "\n" +
			"[DotGram.Gram(\"" + Grammar.Replace("\n", "\\n") + "\")]\n" +
			"public partial class Probe\n{\n}\n";
	}

	/// <summary>The type the grammar builds, as the grammar reads it: <c>X</c> written, the rest left.</summary>
	static string Shown(object? value)
	{
		return value?.GetType().GetProperty("X")!.GetValue(value) as string ?? "null";
	}

	/// <summary>
	/// Types an initializer cannot make: a constructor that takes what the names do not cover, one
	/// the generated code cannot call, a record's primary constructor, two constructors that would
	/// leave <c>new Value()</c> ambiguous (CS0121), an abstract class, an interface, a static class.
	/// </summary>
	[Theory]
	[InlineData("public sealed class Value { public Value(string x, string y = \"d\") { X = x; } public string X { get; set; } public string Y { get; set; } = \"\"; }")]
	[InlineData("public sealed class Value { Value() { } public static Value Make() { return new Value(); } public string X { get; set; } = \"\"; }")]
	[InlineData("public sealed class Value { protected Value() { } public string X { get; set; } = \"\"; }")]
	[InlineData("public sealed record Value(string Name) { public string X { get; init; } = \"\"; }")]
	[InlineData("public sealed class Value { public Value(int a = 0) { } public Value(string b = \"\") { } public string X { get; set; } = \"\"; }")]
	[InlineData("public abstract class Value { public string X { get; set; } = \"\"; }")]
	[InlineData("public interface Value { string X { get; set; } }")]
	[InlineData("public static class Value { public static string X { get; set; } = \"\"; }")]
	public void A_type_that_cannot_be_made_without_arguments_is_refused_on_the_grammar(string type)
	{
		var run  = GeneratorDriverTests.RunGenerator(Hosted(type), out var output);
		var said = Assert.Single(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);

		Assert.Equal(GrammarNormalizer.UnbuiltConstruction, said.Id);
		Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static one => one.Severity == DiagnosticSeverity.Error));
	}

	/// <summary>A <c>required</c> property the names do not set: refused as before, and nothing C# has to say.</summary>
	[Fact]
	public void A_required_property_the_names_do_not_set_is_refused_on_the_grammar()
	{
		var type = "public sealed class Value { public string X { get; set; } = \"\"; public required string Y { get; init; } }";
		var run  = GeneratorDriverTests.RunGenerator(Hosted(type), out var output);
		var said = Assert.Single(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);

		Assert.Equal(GrammarNormalizer.UnbuiltConstruction, said.Id);
		Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static one => one.Severity == DiagnosticSeverity.Error));
	}

	/// <summary>
	/// Types an initializer makes, which build as they did: no constructor written, one of no
	/// parameters, one whose parameters are all optional or <c>params</c>, one of no parameters beside
	/// one of optional ones, an <c>internal</c> one, a struct with a constructor of its own, a struct
	/// with a constructor of no parameters of its own.
	/// </summary>
	[Theory]
	[InlineData("public sealed class Value { public string X { get; set; } = \"\"; }")]
	[InlineData("public sealed class Value { public Value() { } public string X { get; set; } = \"\"; }")]
	[InlineData("public sealed class Value { public Value(string y = \"d\") { } public string X { get; set; } = \"\"; }")]
	[InlineData("public sealed class Value { public Value(params string[] rest) { } public string X { get; set; } = \"\"; }")]
	[InlineData("public sealed class Value { public Value() { } public Value(int a = 0) { } public string X { get; set; } = \"\"; }")]
	[InlineData("public sealed class Value { internal Value() { } public string X { get; set; } = \"\"; }")]
	[InlineData("public struct Value { public Value(int y) { X = \"\"; } public string X { get; set; } }")]
	[InlineData("public struct Value { public Value() { X = \"made\"; } public string X { get; set; } }")]
	public void A_type_made_without_arguments_is_built_by_its_properties(string type)
	{
		var assembly = GeneratorDriverTests.Build(Hosted(type));

		Assert.Equal("42", Shown(EmittedCode.Match(assembly, "Probe", "TryParseG", "42").Value));
	}

	/// <summary>
	/// The host's own type behind a <c>private</c> constructor: the generated code is written inside
	/// the host, where C# lets it call one.
	/// </summary>
	[Fact]
	public void The_hosts_own_type_is_made_by_its_private_constructor()
	{
		var source =
			"#nullable enable\n" +
			"[DotGram.Gram(\"Num = ['0'..'9']+\\nG : @Probe = x: Num\\nparse G\")]\n" +
			"public partial class Probe\n{\n\tProbe() { }\n\tpublic string X { get; set; } = \"\";\n}\n";

		var assembly = GeneratorDriverTests.Build(source);

		Assert.Equal("42", Shown(EmittedCode.Match(assembly, "Probe", "TryParseG", "42").Value));
	}

	/// <summary>
	/// A type nested in the host whose constructor is its own: <c>private</c> to the type, which the
	/// host cannot call.
	/// </summary>
	[Fact]
	public void A_nested_type_behind_its_own_private_constructor_is_refused_on_the_grammar()
	{
		var source =
			"#nullable enable\n" +
			"[DotGram.Gram(\"" + Grammar.Replace("\n", "\\n") + "\")]\n" +
			"public partial class Probe\n{\n\tsealed class Value { Value() { } public string X { get; set; } = \"\"; }\n}\n";
		var run  = GeneratorDriverTests.RunGenerator(source, out var output);
		var said = Assert.Single(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);

		Assert.Equal(GrammarNormalizer.UnbuiltConstruction, said.Id);
		Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static one => one.Severity == DiagnosticSeverity.Error));
	}

	/// <summary>An <c>internal</c> type behind an <c>internal</c> constructor, built by an <c>internal</c> host.</summary>
	[Fact]
	public void An_internal_type_is_made_by_its_internal_constructor_from_the_host()
	{
		var source =
			"#nullable enable\n" +
			"sealed class Value { internal Value() { } public string X { get; set; } = \"\"; }\n" +
			"[DotGram.Gram(\"" + Grammar.Replace("\n", "\\n") + "\")]\n" +
			"partial class Probe\n{\n}\n";

		var assembly = GeneratorDriverTests.Build(source);

		Assert.Equal("42", Shown(EmittedCode.Match(assembly, "Probe", "TryParseG", "42").Value));
	}
}
