using System;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// <c>@using R = Ns.Type;</c> in a grammar's header gives a C# type a name of its own, as C#'s alias does:
/// read, written into the generated file, and asked about by the type it stands for, so that a rule typed by
/// the alias and one typed by the type are typed alike.
/// </summary>
public sealed class UsingAliasTests
{
	static string Hosted(string grammar, string members, string carrier = "Immediate")
	{
		return
			"#nullable enable\n" +
			"[DotGram.Gram(\"" + grammar.Replace("\n", "\\n") + "\", Carrier = DotGram.GramCarrier." + carrier + ")]\n" +
			"public partial class Probe\n{\n" + members + "\n}\n";
	}

	static string Shown(object? value)
	{
		return value is null ? "null" : $"{value.GetType().Name} {{ Left = {value.GetType().GetProperty("Left")!.GetValue(value)}, Right = {value.GetType().GetProperty("Right")!.GetValue(value)} }}";
	}

	[Fact]
	public void An_alias_is_read_with_its_name_and_its_type()
	{
		var parsed = GramParser.Parse(GramLexer.Tokenize(
			"@using System;\n@using R = Ns.Outer.Item;\n@using L = System.Collections.Generic.List<int>;\nA = 'a'", RoslynCSharpScanner.Instance));

		EmittedCode.Quiet(parsed.Diagnostics);

		var aliases = parsed.File.Usings.Where(static import => import.Alias is not null).ToArray();

		Assert.Equal([("R", "Ns.Outer.Item"), ("L", "System.Collections.Generic.List<int>")], aliases.Select(static import => (import.Alias!, import.Name)));
		Assert.All(aliases, static import => Assert.True(import.IsHost));
		Assert.Null(parsed.File.Usings[0].Alias);
	}

	[Theory]
	[InlineData("using R = Ns.Item;\nA = 'a'")]
	[InlineData("@using R = ;\nA = 'a'")]
	[InlineData("@using = Ns.Item;\nA = 'a'")]
	public void An_alias_of_a_grammar_namespace_or_without_a_type_is_refused(string source)
	{
		var parsed = GramParser.Parse(GramLexer.Tokenize(source, RoslynCSharpScanner.Instance));

		Assert.NotEmpty(parsed.Diagnostics);
	}

	[Fact]
	public void An_alias_after_a_declaration_is_told_as_the_import_it_is()
	{
		var source = "A = 'a'\n@using R = Ns.Item;";
		var parsed = GramParser.Parse(GramLexer.Tokenize(source, RoslynCSharpScanner.Instance));
		var said   = Assert.Single(parsed.Diagnostics);

		Assert.Equal("GRAM2019", said.Id);
		Assert.Contains("@using R = Ns.Item;", said.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void An_alias_is_written_into_the_generated_file_beside_the_imports()
	{
		var run = GeneratorDriverTests.RunGenerator(Hosted(
			"@using System;\n@using R = Ns.Item;\nIt : @R = 'a' => @(new R())\nparse It",
			"") + "namespace Ns { public sealed class Item { } }\n");

		var text = string.Join("\n", run.Results.SelectMany(static r => r.GeneratedSources).Select(static s => s.SourceText.ToString()));

		Assert.Contains("using System;", text, StringComparison.Ordinal);
		Assert.Contains("using R = Ns.Item;", text, StringComparison.Ordinal);
		Assert.DoesNotContain(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);
	}

	[Fact]
	public void A_rule_typed_through_an_alias_is_built_and_compiles()
	{
		var assembly = GeneratorDriverTests.Build(
			"namespace Ns { public sealed class Item { public string Text { get; init; } = \"\"; } }\n" +
			"[DotGram.Gram(\"@using R = Ns.Item;\\nIt : @R = t: W => @(new R { Text = t })\\nW = ['a'..'z']+\\nparse It\")]\n" +
			"public partial class Probe { }\n",
			permittedWarning: "GRAM5007");

		var item = EmittedCode.Match(assembly, "Probe", "TryParseIt", "abc").Value!;

		Assert.Equal("Item", item.GetType().Name);
		Assert.Equal("abc", item.GetType().GetProperty("Text")!.GetValue(item));
	}

	[Fact]
	public void An_alias_and_the_type_it_names_are_one_type_to_a_sequence()
	{
		var assembly = GeneratorDriverTests.Build(
			"namespace Ns { public sealed class Item { } }\n" +
			"[DotGram.Gram(\"@using R = Ns.Item;\\nIt : @R = 'a' => @(new R())\\nAll : @Ns.Item[] = It+\\nparse All\")]\n" +
			"public partial class Probe { }\n",
			permittedWarning: "GRAM5007");

		var items = (Array)EmittedCode.Match(assembly, "Probe", "TryParseAll", "aaa").Value!;

		Assert.Equal(3, items.Length);
	}

	[Fact]
	public void The_alias_may_be_the_sequence_and_the_type_its_element()
	{
		var assembly = GeneratorDriverTests.Build(
			"namespace Ns { public sealed class Item { } }\n" +
			"[DotGram.Gram(\"@using R = Ns.Item;\\nIt : @Ns.Item = 'a' => @(new Ns.Item())\\nAll : @R[] = It+\\nparse All\")]\n" +
			"public partial class Probe { }\n",
			permittedWarning: "GRAM5007");

		var items = (Array)EmittedCode.Match(assembly, "Probe", "TryParseAll", "aaa").Value!;

		Assert.Equal(3, items.Length);
	}

	/// <summary>A type is built by the constructor its captures choose, found through the alias (§7.3).</summary>
	[Fact]
	public void A_constructor_is_chosen_for_a_type_written_by_its_alias()
	{
		var built = GeneratorDriverTests.Build(
			"namespace Ns { public sealed class Pair { public Pair(string left, string right) { Left = left; Right = right; } " +
			"public string Left { get; } public string Right { get; } } }\n" +
			"[DotGram.Gram(\"@using P = Ns.Pair;\\nW = ['a'..'z']+\\nOther : @P = left: W & ';' & right: W\\nparse Other\")]\n" +
			"public partial class Probe { }\n",
			permittedWarning: "GRAM5007");

		Assert.Equal("Pair { Left = ab, Right = cd }", Shown(EmittedCode.Match(built, "Probe", "TryParseOther", "ab;cd").Value));
	}

	[Fact]
	public void An_alias_of_a_generic_type_and_of_a_nested_one_are_found()
	{
		var assembly = GeneratorDriverTests.Build(
			"namespace Ns { public static class Outer { public sealed class Inner { } } }\n" +
			"[DotGram.Gram(\"@using In = Ns.Outer.Inner;\\n@using Names = System.Collections.Generic.List<string>;\\n" +
			"One : @In = 'a' => @(new In())\\nMany : @Names = n: W => @(new Names { n })\\nW = ['b'..'z']+\\nparse One\\nparse Many\")]\n" +
			"public partial class Probe { }\n",
			permittedWarning: "GRAM5007");

		Assert.Equal("Inner", EmittedCode.Match(assembly, "Probe", "TryParseOne", "a").Value!.GetType().Name);

		var names = (System.Collections.Generic.List<string>)EmittedCode.Match(assembly, "Probe", "TryParseMany", "bc").Value!;

		Assert.Equal(["bc"], names);
	}

	[Fact]
	public void An_alias_that_names_no_type_is_said_where_a_type_is_missing()
	{
		var run = GeneratorDriverTests.RunGenerator(Hosted("@using R = Ns.Missing;\nIt : @R = 'a'\nparse It", ""));

		Assert.Contains(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);
	}

	[Fact]
	public void One_name_for_two_types_is_refused()
	{
		var run = GeneratorDriverTests.RunGenerator(
			"namespace Ns { public sealed class Item { } public sealed class Other { } }\n" +
			Hosted("@using R = Ns.Item;\n@using R = Ns.Other;\nIt : @R = 'a' => @(new R())\nparse It", ""));

		var said = Assert.Single(run.Diagnostics, static one => one.Id == "GRAM3024");

		Assert.Equal(DiagnosticSeverity.Error, said.Severity);
		Assert.Contains("'R'", said.GetMessage(), StringComparison.Ordinal);
	}

	[Fact]
	public void One_name_for_one_type_twice_is_one_alias()
	{
		var run = GeneratorDriverTests.RunGenerator(
			"namespace Ns { public sealed class Item { } }\n" +
			Hosted("@using R = Ns.Item;\nnamespace N { @using R = Ns.Item; It : @R = 'a' => @(new R()) }\nparse N.It", ""));

		Assert.DoesNotContain(run.Diagnostics, static one => one.Id == "GRAM3024");
	}

	[Fact]
	public void An_alias_of_a_sequence_is_refused_where_it_is_written()
	{
		var parsed = GramParser.Parse(GramLexer.Tokenize("@using R = Ns.Item[];\nA = 'a'", RoslynCSharpScanner.Instance));
		var said   = Assert.Single(parsed.Diagnostics);

		Assert.Equal("GRAM2026", said.Id);
		Assert.Contains("@R[]", said.Message, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("namespace Ns { public sealed class Item { } }\npublic sealed class R { }\n")]
	[InlineData("namespace Ns { public sealed class Item { } }\nnamespace R { public sealed class Inner { } }\n")]
	[InlineData("global using R = Ns.Item;\nnamespace Ns { public sealed class Item { } }\n")]
	public void An_alias_the_host_already_has_the_name_of_is_said_as_the_grammars_error(string host)
	{
		var run = GeneratorDriverTests.RunGenerator(
			host + Hosted("@using R = Ns.Item;\nIt : @R = 'a' => @(new R())\nparse It", ""));

		var said = Assert.Single(run.Diagnostics, static one => one.Id == "GRAM3025");

		Assert.Equal(DiagnosticSeverity.Error, said.Severity);
		Assert.Contains("'R'", said.GetMessage(), StringComparison.Ordinal);
	}

	[Fact]
	public void An_alias_the_host_has_no_name_of_is_written_and_compiles()
	{
		var run = GeneratorDriverTests.RunGenerator(
			"namespace Ns { public sealed class Item { } }\n" +
			Hosted("@using R = Ns.Item;\nIt : @R = 'a' => @(new R())\nparse It", ""));

		Assert.DoesNotContain(run.Diagnostics, static one => one.Id == "GRAM3025");
	}
}
