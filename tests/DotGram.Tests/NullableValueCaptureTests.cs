using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule whose value is a nullable value type, <c>: @Nullable&lt;int&gt;</c>, captured where it may not
/// be made: on some alternatives only, under <c>?</c>, read by a guard. The value it holds can already
/// be nothing, so the member, the factory's parameter and every local are declared as the type itself.
/// The emitter wrote <c>?</c> after the type, and <c>Nullable&lt;int&gt;?</c> is not C# (CS0453).
/// </summary>
public sealed class NullableValueCaptureTests
{
	const string Number =
		"Num : @System.Nullable<int> = d: ['0'..'9']+ => @(int.Parse(d)) | 'x' => @(null)\n";

	static readonly (string Grammar, string Present, string Absent, string Expected)[] Cases =
	[
		// Under an option.
		(Number + "Item : @string = n: Num? & ';' => @(n?.ToString() ?? \"none\")", "7;", ";", "7|none"),

		// Read by a guard, which is handed what may be nothing.
		(Number + "Item : @string = n: Num? & ';' & when @(n != 3) => @(n?.ToString() ?? \"none\")", "4;", ";", "4|none"),

		// On one alternative of two, in the type the grammar generates for the rule: its member may be nothing.
		(Number + "Held = n: Num & ';' | 'z'\nItem : @string = h: Held => @(h.N?.ToString() ?? \"none\")", "8;", "z", "8|none"),
	];

	public static TheoryData<string, string, string, string> Grammars()
	{
		var data = new TheoryData<string, string, string, string>();

		foreach (var (grammar, present, absent, expected) in Cases)
			data.Add(grammar, present, absent, expected);

		return data;
	}

	public static TheoryData<string, CarrierKind, bool> Renderings()
	{
		var data = new TheoryData<string, CarrierKind, bool>();

		foreach (var (grammar, _, _, _) in Cases)
		{
			data.Add(grammar, CarrierKind.Immediate, true);
			data.Add(grammar, CarrierKind.Deferred,  true);
			data.Add(grammar, CarrierKind.Deferred,  false);
		}

		return data;
	}

	/// <summary>Without a host to ask, the framework's spelling says the type can be nothing.</summary>
	[Theory]
	[MemberData(nameof(Renderings))]
	public void A_nullable_value_type_that_may_not_be_captured_compiles_without_a_host(string grammar, CarrierKind carrier, bool direct)
	{
		var (present, absent, expected) = Inputs(grammar);

		var result = GramCompiler.Compile(grammar + "\nparse Item", new GramCompilerOptions
		{
			Carrier       = carrier,
			Direct        = direct,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var assembly = EmittedCode.Compile(Assert.Single(result.Sources).Text);

		Assert.Equal(expected, Read(assembly, "Grammar", present) + "|" + Read(assembly, "Grammar", absent));
	}

	/// <summary>With a host, which says the type is the framework's.</summary>
	[Theory]
	[MemberData(nameof(Grammars))]
	public void A_nullable_value_type_that_may_not_be_captured_compiles_in_a_build(string grammar, string present, string absent, string expected)
	{
		foreach (var carrier in new[] { "Immediate", "Deferred" })
		{
			var assembly = GeneratorDriverTests.Build(
				"[DotGram.Gram(\"" + grammar.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\\nparse Item\", " +
				$"Carrier = DotGram.GramCarrier.{carrier})]\npublic partial class Probe {{ }}", permittedWarning: "GRAM5007");

			Assert.Equal(expected, Read(assembly, "Probe", present) + "|" + Read(assembly, "Probe", absent));
		}
	}

	static (string Present, string Absent, string Expected) Inputs(string grammar)
	{
		foreach (var (written, present, absent, expected) in Cases)
			if (written == grammar)
				return (present, absent, expected);

		throw new System.InvalidOperationException(grammar);
	}

	static string Read(Assembly assembly, string type, string input)
	{
		var match = EmittedCode.Match(assembly, type, "TryParseItem", input);

		Assert.True(match.IsSuccess, match.Error);

		return (string)match.Value!;
	}
}
