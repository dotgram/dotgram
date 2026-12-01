using System;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Microsoft.CodeAnalysis.CSharp;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Where captures are spans, a type the grammar generates holds the text of its captures as strings, and a type the host
/// declares is handed the text as the parameter it fills takes it: a string, or the characters as a span.
/// </summary>
public sealed class SpanCaptureConstructionTests
{
	const string Host = """
		static string Text(System.ReadOnlySpan<char> text) { return text.ToString(); }
		static string Text(string text) { return text; }
		""";

	const string Boxes = Host + """
		public sealed class Box
		{
			public readonly string V;
			public Box(string name) { V = "box:" + name; }
			public Box(Box inner) { V = "box:[" + inner.V + "]"; }
			public override string ToString() { return V; }
		}
		public sealed class Spanning
		{
			public readonly string V;
			public Spanning(System.ReadOnlySpan<char> text) { V = "span:" + text.ToString(); }
			public override string ToString() { return V; }
		}
		""";

	[Theory]
	[InlineData("Start : @Box = name: ('(' & Word & ')')\nWord : @string = c: ['a'..'z']{2} => @(\"W:\" + Text(c))", "(cd)", "box:(cd)")]
	[InlineData("Start : @Box = inner: Plain\nPlain = ['a'..'z']{2}", "cd", "box:cd")]
	[InlineData("Start : @Spanning = text: ['a'..'z']{2}", "cd", "span:cd")]
	public void A_type_the_host_declares_is_handed_the_text_it_takes_over_spans(string grammar, string input, string expected)
	{
		var parser = Build(grammar + "\nparse Start", Boxes, spans: true);
		var read   = EmittedCode.Match(parser, "Grammar", "TryParseStart", input);

		Assert.True(read.IsSuccess);
		Assert.Equal(expected, read.Value!.ToString());
	}

	[Fact]
	public void A_type_the_grammar_generates_holds_the_text_of_its_captures_as_strings_over_spans()
	{
		var parser = Build("Start = x: ['a'..'z']{2} & '<' & y: ('(' & ['a'..'z']{2} & ')')? & ws: (',' & ['a'..'z']{2})* & '>'\nparse Start", Host, spans: true);

		string Members(string input)
		{
			var read = EmittedCode.Match(parser, "Grammar", "TryParseStart", input);

			Assert.True(read.IsSuccess);

			return string.Join("|", read.Value!.GetType().GetProperties().Select(one => one.Name + "=" + (one.GetValue(read.Value) ?? "null")));
		}

		Assert.Equal("X=ab|Y=(cd)|Ws=,ef,gh", Members("ab<(cd),ef,gh>"));
		Assert.Equal("X=ab|Y=null|Ws=", Members("ab<>"));
	}

	/// <summary>
	/// A name of the constructor under a repetition fills it on every route, the one with no turns included: a run of no
	/// turns is no text, not no name. Over characters and over spans alike.
	/// </summary>
	[Theory]
	[InlineData("<>", "box:", false)]
	[InlineData("<,ef,gh>", "box:efgh", false)]
	[InlineData("<>", "box:", true)]
	[InlineData("<,ef,gh>", "box:efgh", true)]
	public void A_name_of_the_constructor_under_a_repetition_fills_it_with_no_turns_too(string input, string expected, bool spans)
	{
		var parser = Build("Start : @Box = '<' & (',' & name: Plain)* & '>'\nPlain = ['a'..'z']{2}\nparse Start", Boxes, spans);
		var read   = EmittedCode.Match(parser, "Grammar", "TryParseStart", input);

		Assert.True(read.IsSuccess);
		Assert.Equal(expected, read.Value!.ToString());
	}

	/// <summary>
	/// A name that captures a string rule that is its own text is text, a guard on the rule's own name or not: the turns of a
	/// repetition are concatenated, and where none captured it is null, or the empty text where the repetition itself was
	/// read. The same as the same name on a rule with no guard.
	/// </summary>
	[Theory]
	[InlineData("<>", "<null>", false)]
	[InlineData("!#", "", false)]
	[InlineData("!,rs,tu#", "rstu", false)]
	[InlineData("<>", "<null>", true)]
	[InlineData("!#", "", true)]
	[InlineData("!,rs,tu#", "rstu", true)]
	public void A_name_that_captures_a_string_rule_with_a_guard_is_text_as_one_without_is(string input, string expected, bool spans)
	{
		const string members = "static bool Seen(string v) { return true; } static bool Seen(System.ReadOnlySpan<char> v) { return true; }";

		foreach (var rule in new[] { "G : @string = g: ['a'..'z']{2} & when @(Seen(g))", "G : @string = ['a'..'z']{2}" })
		{
			var parser = Build($"Start = '<' & '>' | '!' & (',' & w: G)* & '#'\n{rule}\nparse Start", members, spans);
			var read   = EmittedCode.Match(parser, "Grammar", "TryParseStart", input);

			Assert.True(read.IsSuccess);
			Assert.Equal(expected, read.Value!.GetType().GetProperty("W")!.GetValue(read.Value) ?? "<null>");
		}
	}

	/// <summary>
	/// A name an alternative captures on some of its paths only is handed null where it is missing, which a parameter that cannot
	/// be null refuses (§7.3); an alternative that names nothing and has no call of the type has nothing to build from.
	/// </summary>
	[Theory]
	[InlineData("Start : @Box = '<' & (name: Plain)? & '>'\nPlain = ['a'..'z']{2}\nparse Start", true)]
	[InlineData("Start : @Box = name: Plain & '<' & '>' | '!' & Plain\nPlain = ['a'..'z']{2}\nparse Start", false)]
	public void A_route_on_which_no_name_of_the_constructor_stands_is_refused(string grammar, bool nullable)
	{
		var host   = CSharpCompilation.Create(
			"Host",
			[CSharpSyntaxTree.ParseText($"#nullable {(nullable ? "enable" : "disable")}\npublic partial class Grammar {{ {Boxes} }}", cancellationToken: TestContext.Current.CancellationToken)],
			EmittedCode.References);
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Grammar",
			CSharpScanner  = RoslynCSharpScanner.Instance,
			SymbolResolver = new RoslynSymbolResolver(host, "Grammar"),
		});

		Assert.Contains(result.Diagnostics, static one => one.Severity == GramSeverity.Error && one.Id == GrammarNormalizer.UnbuiltConstruction);
	}

	/// <summary>Where the parameter takes null, the alternative that did not make the name is built with it (§7.3).</summary>
	[Fact]
	public void A_route_on_which_no_name_of_the_constructor_stands_hands_null_where_it_is_taken()
	{
		var parser = Build(
			"Start : @Box = '<' & (name: Plain)? & '>'\nPlain = ['a'..'z']{2}\nparse Start",
			Host + "\n#nullable enable\npublic sealed class Box { public readonly string V; public Box(string? name) { V = \"box:\" + name; } public override string ToString() { return V; } }");

		Assert.Equal("box:", EmittedCode.Match(parser, "Grammar", "TryParseStart", "<>").Value!.ToString());
		Assert.Equal("box:ab", EmittedCode.Match(parser, "Grammar", "TryParseStart", "<ab>").Value!.ToString());
	}

	/// <summary>
	/// An alternative built by a constructor of its own (§7.3) hands the text as that constructor takes it: the characters as a
	/// span where its parameter takes a span, as the rule's constructor would.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void An_alternative_built_by_its_own_constructor_hands_a_span_where_it_takes_one(bool spans)
	{
		const string members = Host + """
			public sealed class Two
			{
				public readonly string V;
				public Two(System.ReadOnlySpan<char> text) { V = "two:" + text.ToString(); }
				public Two(System.ReadOnlySpan<char> text, string other) { V = "two:" + text.ToString() + "+" + other; }
				public override string ToString() { return V; }
			}
			""";

		var parser = Build("Start : @Two = text: Plain | '(' & text: Plain & ',' & other: Plain & ')'\nPlain = ['a'..'z']{2}\nparse Start", members, spans);

		Assert.Equal("two:ab", EmittedCode.Match(parser, "Grammar", "TryParseStart", "ab").Value!.ToString());
		Assert.Equal("two:ab+cd", EmittedCode.Match(parser, "Grammar", "TryParseStart", "(ab,cd)").Value!.ToString());
	}

	static Assembly Build(string grammar, string members, bool spans = false)
	{
		var host   = CSharpCompilation.Create(
			"Host",
			[CSharpSyntaxTree.ParseText($"public partial class Grammar {{ {members} }}", cancellationToken: TestContext.Current.CancellationToken)],
			EmittedCode.References);
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Grammar",
			CSharpScanner  = RoslynCSharpScanner.Instance,
			SymbolResolver = new RoslynSymbolResolver(host, "Grammar"),
			SpanCaptures   = spans,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(result.Sources[0].Text, declarationMembers: members, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));
	}
}
