using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Threading;

using DotGram.Generation;
using DotGram.Grammar.Model;
using DotGram.Language;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Level 2: the generator driven in memory, so what it produced can be read back as
/// text and inspected as code.
/// </summary>
public sealed class GeneratorDriverTests
{
	[Fact]
	public void Emits_the_attribute_into_every_compilation_and_nothing_else()
	{
		// One type, and it is the one a grammar is attached with. `SourceSpan` used to be
		// here beside it and is now emitted into each host class, because a parser has to be
		// able to hand one back and a namespace type cannot be both internal and returned.
		var source = GetGeneratedSource(RunGenerator(""), "DotGram.Attributes.g.cs");

		Assert.Contains("internal sealed class GramAttribute", source, StringComparison.Ordinal);
		Assert.DoesNotContain("GramLanguageMarker",            source, StringComparison.Ordinal);
		Assert.DoesNotContain("struct SourceSpan",             source, StringComparison.Ordinal);
	}

	[Fact]
	public void And_nothing_public_that_two_assemblies_would_have_to_agree_about()
	{
		// Internal is what makes .Gram need no runtime assembly and no way of finding one:
		// two assemblies each emitting `DotGram.GramAttribute` cannot see each other's, so
		// there is nothing to collide, discover or version. There used to be a public mode
		// for this, and it brought the version skew back with it. What a caller does have to
		// see is nested in their own host class, where the name is the host's and the same
		// argument holds without the type being hidden.
		var source = GetGeneratedSource(RunGenerator(""), "DotGram.Attributes.g.cs");

		Assert.DoesNotContain("public sealed class",   source, StringComparison.Ordinal);
		Assert.DoesNotContain("public readonly struct", source, StringComparison.Ordinal);
		Assert.DoesNotContain("public enum",            source, StringComparison.Ordinal);
	}

	[Fact]
	public void Generated_sources_compile()
	{
		RunGenerator("", out var output);

		var errors = output
			.GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
			.ToArray();

		Assert.Empty(errors);
	}

	[Fact]
	public void A_named_language_carries_a_versioned_discovery_descriptor()
	{
		var source = GetGeneratedSource(
			RunGenerator(
				"[DotGram.Gram(\"Start = 'x'\\nparse Start as Read\")]\n" +
				"[DotGram.GramLanguage(\"com.example.test\")]\n" +
				"[DotGram.GramClassify(\"Start\", DotGram.GramClassification.Keyword)]\n" +
				"[DotGram.GramToolingGuard(\"@(Allowed)\", true)]\n" +
				"[DotGram.GramToolingExternal(\"Read\", \"Word\")]\n" +
				"public partial class Parser;"),
			"Parser.g.cs");

		Assert.Contains(
			"[global::DotGram.GramLanguageDescriptorAttribute(3, \"com.example.test\"",
			source,
			StringComparison.Ordinal);
		Assert.Contains(
			Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Start = 'x'\nparse Start as Read")),
			source,
			StringComparison.Ordinal);
		Assert.DoesNotContain("__DotGramLanguageSource", source, StringComparison.Ordinal);
		Assert.Contains(
			Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Read\tParse\tStart")),
			source,
			StringComparison.Ordinal);
		Assert.Contains(
			Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Start\tKeyword")),
			source,
			StringComparison.Ordinal);
		Assert.Contains(
			Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
				"G\t@(Allowed)\t1\nE\tRead\tWord")),
			source,
			StringComparison.Ordinal);
	}

	// ── The host class (§1) ──────────────────────────────────────────────────────

	const string Digits = "Digits = ['0'..'9']+\nparse Digits";

	/// <summary>The grammar as a C# string literal, for writing it into the attribute.</summary>
	const string DigitsLiteral = "\"Digits = ['0'..'9']+\\nparse Digits\"";

	[Fact]
	public void A_grammar_written_into_the_attribute_needs_no_file()
	{
		var source = GetGeneratedSource(
			RunGenerator(
				"namespace My.App;\n" +
				"[DotGram.Gram(" + DigitsLiteral + ")]\n" +
				"public partial class Numbers;"),
			"My.App.Numbers.g.cs");

		Assert.Contains("namespace My.App",       source, StringComparison.Ordinal);
		Assert.Contains("partial class Numbers",  source, StringComparison.Ordinal);
		Assert.Contains("ParseDigits",            source, StringComparison.Ordinal);
	}

	[Fact]
	public void With_no_argument_the_file_is_the_one_named_after_the_class()
	{
		var source = GetGeneratedSource(
			RunGenerator(
				"[DotGram.Gram] public partial class Numbers;",
				("/proj/Numbers.gram", Digits)),
			"Numbers.g.cs");

		Assert.Contains("ParseDigits", source, StringComparison.Ordinal);
	}

	[Fact]
	public void An_argument_ending_in_gram_is_a_path()
	{
		var source = GetGeneratedSource(
			RunGenerator(
				"""[DotGram.Gram("formats/feed.gram")] public partial class Feed;""",
				("/proj/formats/feed.gram", Digits),
				("/proj/other.gram",        "Other = 'x'")),
			"Feed.g.cs");

		Assert.Contains("ParseDigits", source, StringComparison.Ordinal);
	}

	[Fact]
	public void A_nested_host_is_written_back_out_nested()
	{
		var source = GetGeneratedSource(
			RunGenerator(
				"public partial class Outer\n" +
				"{\n" +
				"	[DotGram.Gram(" + DigitsLiteral + ")]\n" +
				"	public partial class Inner;\n" +
				"}"),
			"Outer.Inner.g.cs");

		Assert.Contains("partial class Outer", source, StringComparison.Ordinal);
		Assert.Contains("partial class Inner", source, StringComparison.Ordinal);
	}

	[Fact]
	public void A_generic_host_keeps_its_type_parameters()
	{
		// Without them the generated half declares a different type, and the consumer
		// gets an error about a partial class they did write correctly.
		var source = GetGeneratedSource(
			RunGenerator(
				"public partial class Outer<T>\n" +
				"{\n" +
				"	[DotGram.Gram(" + DigitsLiteral + ")]\n" +
				"	public partial class Inner<U>;\n" +
				"}"),
			"Outer_T_.Inner_U_.g.cs");

		Assert.Contains("partial class Outer<T>", source, StringComparison.Ordinal);
		Assert.Contains("partial class Inner<U>", source, StringComparison.Ordinal);
	}

	/// <summary>
	/// Two generic hosts of one name and different arity in one namespace are two classes, and each
	/// gets a file of its own: the hint name spells the type parameters, comma and all.
	/// </summary>
	[Fact]
	public void Generic_hosts_of_one_name_and_different_arity_each_get_their_parser()
	{
		var run = RunGenerator(
			"namespace Ns\n" +
			"{\n" +
			"	[DotGram.Gram(" + DigitsLiteral + ")] public partial class Parser<T>;\n" +
			"	[DotGram.Gram(" + DigitsLiteral + ")] public partial class Parser<T, U>;\n" +
			"}");

		Assert.DoesNotContain(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);
		Assert.Contains("partial class Parser<T>", GetGeneratedSource(run, "Ns.Parser_T_.g.cs"), StringComparison.Ordinal);
		Assert.Contains("partial class Parser<T, U>", GetGeneratedSource(run, "Ns.Parser_T, U_.g.cs"), StringComparison.Ordinal);
	}

	[Fact]
	public void A_generic_host_looks_for_the_file_named_after_the_class_alone()
	{
		var source = GetGeneratedSource(
			RunGenerator(
				"[DotGram.Gram] public partial class Numbers<T>;",
				("/proj/Numbers.gram", Digits)),
			"Numbers_T_.g.cs");

		Assert.Contains("ParseDigits", source, StringComparison.Ordinal);
	}

	[Fact]
	public void A_host_that_is_not_partial_is_told_so()
	{
		AssertDiagnostic("GRAM0002", RunGenerator(
			"[DotGram.Gram] public class Numbers { }",
			("/proj/Numbers.gram", Digits)));
	}

	[Fact]
	public void A_host_whose_enclosing_class_is_not_partial_is_told_so_too()
	{
		AssertDiagnostic("GRAM0002", RunGenerator(
			"public class Outer { [DotGram.Gram] public partial class Inner { } }",
			("/proj/Inner.gram", Digits)));
	}

	[Fact]
	public void A_missing_grammar_file_is_a_diagnostic_and_not_a_crash()
	{
		AssertDiagnostic("GRAM0003", RunGenerator("[DotGram.Gram] public partial class Numbers;"));
	}

	[Fact]
	public void Two_files_matching_one_path_is_a_diagnostic()
	{
		AssertDiagnostic("GRAM0004", RunGenerator(
			"[DotGram.Gram] public partial class Numbers;",
			("/a/Numbers.gram", Digits),
			("/b/Numbers.gram", Digits)));
	}

	[Fact]
	public void A_gram_file_no_class_claims_generates_nothing()
	{
		var result = RunGenerator("", ("/proj/Orphan.gram", Digits));

		Assert.DoesNotContain(
			result.Results.SelectMany(static r => r.GeneratedSources),
			static source => source.HintName.EndsWith(".g.cs", StringComparison.Ordinal) &&
				source.SourceText.ToString().Contains("ParseDigits"));
	}

	[Fact]
	public void A_grammar_error_points_into_the_grammar_file()
	{
		var result = RunGenerator(
			"[DotGram.Gram] public partial class Numbers;",
			("/proj/Numbers.gram", "Digits = ['0'..'9']+\nStart  = Missing"));

		var diagnostic = Assert.Single(result.Diagnostics.Where(d => d.Id == "GRAM3002"));
		var position   = diagnostic.Location.GetLineSpan();

		Assert.Equal("/proj/Numbers.gram", position.Path);
		Assert.Equal(1, position.StartLinePosition.Line);          // the second line
	}

	[Fact]
	public void And_a_grammar_in_the_attribute_points_inside_its_string()
	{
		// It used to point at the whole attribute — the right place to look, and not the
		// right character. The offset is into the grammar, and what the author sees is the
		// spelling of it, so the two have to be lined up.
		var source =
			"[DotGram.Gram(\"\"\"\n" +
			"	Digits = ['0'..'9']+\n" +
			"	Start  = Missing\n" +
			"	\"\"\")]\n" +
			"public partial class Numbers;";

		var diagnostic = Assert.Single(RunGenerator(source).Diagnostics.Where(d => d.Id == "GRAM3002"));
		var at         = diagnostic.Location.GetLineSpan();

		// The third line of the file, where `Missing` is written — not the first, where the
		// attribute begins.
		Assert.Equal(2, at.StartLinePosition.Line);

		Assert.Equal(
			"Missing",
			source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
	}

	[Fact]
	public void But_falls_back_to_the_attribute_when_it_cannot_be_placed()
	{
		// The line is written one way and decodes to another, so looking for it in the
		// spelling finds nothing. Silence beats a squiggle in the wrong place.
		var run = RunGenerator("[DotGram.Gram(\"Start\\u0020= Missing\")] public partial class Numbers;");

		var diagnostic = Assert.Single(run.Diagnostics.Where(d => d.Id == "GRAM3002"));

		Assert.Contains("DotGram.Gram", diagnostic.Location.SourceTree!.ToString()
			.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length),
			StringComparison.Ordinal);
	}

	[Fact]
	public void A_generated_parser_compiles()
	{
		RunGenerator(
			"[DotGram.Gram] public partial class Numbers;",
			out var output,
			("/proj/Numbers.gram", Digits));

		Assert.Empty(output
			.GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
	}

	/// <summary>
	/// A generic result type is found in a real compilation, by its definition and its
	/// arguments, and one that is not there is named.
	/// </summary>
	/// <remarks>
	/// The generator asks every question before binding and refuses one it did not foresee, so
	/// a binder asking about a spelling nobody asked for would throw here rather than report.
	/// </remarks>
	[Theory]
	[InlineData("int",     null)]
	[InlineData("Missing", "Missing")]
	public void A_generic_result_type_is_found_by_its_definition_and_its_arguments(string argument, string? missing)
	{
		var run = RunGenerator(
			"[DotGram.Gram] public partial class Pairs;",
			out var output,
			("/proj/Pairs.gram",
				"@using System.Collections.Generic;\n" +
				$"Pair : @KeyValuePair<string, {argument}> = k: ['a'..'z']+ & '=' & v: ['0'..'9']+ " +
				$"=> @(new KeyValuePair<string, {argument}>(k, default!))\n" +
				"parse Pair"));

		var reported = run.Diagnostics.Where(static one => one.Id == "GRAM3004").Select(static one => one.GetMessage()).ToList();

		if (missing is null)
		{
			Assert.Empty(run.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error));
			Assert.Empty(output
				.GetDiagnostics(TestContext.Current.CancellationToken)
				.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
		}
		else
			Assert.Equal($"No C# type named '{missing}' is in view here.", Assert.Single(reported));
	}

	/// <summary>
	/// The type a <c>context</c> or a <c>state</c> declares is looked up the way a result type is:
	/// beside the grammar's own <c>@using</c> lines, and one not in view is told at the declaration.
	/// </summary>
	/// <remarks>
	/// The type goes into the generated file as it is written, and that file carries the grammar's
	/// imports and not the host's. Left unchecked, a type the host's file imports and the grammar
	/// does not was a CS0246 in generated code, at a line of a file the author never wrote, with
	/// nothing pointing back at the declaration or at the missing <c>@using</c>.
	/// </remarks>
	[Theory]
	[InlineData("context : @Settings", "context.Bias", true)]
	[InlineData("context : @Settings", "context.Bias", false)]
	[InlineData("state   : @Marks",    "0",            true)]
	[InlineData("state   : @Marks",    "0",            false)]
	public void A_context_or_state_type_is_looked_up_beside_the_grammars_imports(string declaration, string read, bool imported)
	{
		var run = RunGenerator(
			$$""""
			using App.Models;

			namespace App.Models
			{
				public sealed class Settings
				{
					public int Bias;
				}

				public sealed class Marks;
			}

			namespace App
			{
				[DotGram.Gram("""
					{{(imported ? "@using App.Models;" : "")}}
					{{declaration}}
					Digit : @int = d: ['0'..'9'] => @(d[0] - '0' + {{read}})
					parse Digit
					""", Carrier = DotGram.GramCarrier.Deferred)]
				public static partial class Host;
			}
			"""",
			out var output);

		var errors = output
			.GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(static one => one.Severity == DiagnosticSeverity.Error)
			.ToList();

		if (imported)
		{
			Assert.Empty(run.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error));
			Assert.Empty(errors);

			return;
		}

		var name     = declaration.Contains("Settings", StringComparison.Ordinal) ? "Settings" : "Marks";
		var reported = Assert.Single(run.Diagnostics, static one => one.Id == "GRAM3004");

		Assert.Equal($"No C# type named '{name}' is in view here.", reported.GetMessage(CultureInfo.InvariantCulture));

		// At the declaration, in the host's file: its seventeenth line.
		Assert.Equal(16, reported.Location.GetLineSpan().StartLinePosition.Line);

		// And the generated code is not handed the name to fail on: the grammar is refused first.
		Assert.DoesNotContain(errors, static one => one.Id == "CS0246");
	}

	/// <summary>
	/// A result type the host nests is the one a bare name means, even where an imported
	/// namespace has a class of the same name: a struct nested in the host keeps the cast its
	/// <c>T?</c> local needs to become a <c>T</c>.
	/// </summary>
	/// <remarks>
	/// Whether a declared type is a class is asked bare and then under each import, and the
	/// search stops at the first spelling that names a type at all — the way C# itself binds
	/// the name in the generated file, inside the host. Searching on past a struct found bare
	/// took the imported class's answer, dropped the cast and the parser did not compile. A
	/// generic type is found by its definition, whatever its arguments are.
	/// </remarks>
	[Theory]
	[InlineData("Node")]
	[InlineData("Node<int[]>")]
	public void A_nested_struct_shadows_an_imported_class_of_the_same_name(string type)
	{
		var parse = Build($$""""
			namespace Imported
			{
				public sealed class Node(string text)
				{
					public string Text { get; } = text;
				}

				public sealed class Node<T>(string text)
				{
					public string Text { get; } = text;
				}
			}

			[DotGram.Gram("""
				@using Imported;
				Start : @string = a: Name & '=' & n: Word => @(a + Join(n))
				                | a: Name => @(a)
				Name : @string = t: ['a'..'z']+ => @(t)
				Word : @{{type}} = t: ['0'..'9']+ => @(new {{type}}(t))
				parse Start
				""")]
			public partial class Shadowed
			{
				public readonly struct Node(string text)
				{
					public string Text { get; } = text;
				}

				public readonly struct Node<T>(string text)
				{
					public string Text { get; } = text;
				}

				static string Join({{type}} node)
				{
					return ":" + node.Text;
				}
			}
			"""")
			.GetType("Shadowed")!
			.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal("a:1", parse.Invoke(null, ["a=1"]));
		Assert.Equal("a", parse.Invoke(null, ["a"]));
	}

	/// <summary>
	/// A type the host spelled — an external recognizer's tuple — is not searched for under the
	/// grammar's imports: nothing foresaw a question about it, and one asked would stop the
	/// generator rather than answer.
	/// </summary>
	[Fact]
	public void An_external_tuple_value_beside_an_import_is_not_searched_for()
	{
		var parse = Build(""""
			[DotGram.Gram("""
				@using System.Text;
				Start : @int = v: @ReadPair => @(v.Item1 + v.Item2)
				parse Start
				""")]
			public partial class Paired
			{
				static bool ReadPair(System.ReadOnlySpan<char> input, ref int pos, out (int, int) value)
				{
					value = (1, 2);

					if (pos >= input.Length)
						return false;

					pos++;

					return true;
				}
			}
			"""")
			.GetType("Paired")!
			.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal(3, parse.Invoke(null, ["x"]));
	}

	// ── Driving it ───────────────────────────────────────────────────────────────

	// ── A host inheriting a grammar ─────────────────────────────────────────────

	/// <summary>
	/// A host inherits its base's grammar, and reaches it by the name the base is included
	/// under.
	/// </summary>
	/// <remarks>
	/// The whole arrangement: the base's rules arrive wrapped in a namespace, the derived
	/// grammar's <c>using</c> imports them, and what comes out is one parser built from
	/// both. Nothing in the derived grammar says where <c>Word</c> came from except that
	/// <c>using</c>, and nothing in C# says it except the <c>:</c>.
	/// </remarks>
	[Fact]
	public void A_host_inherits_the_grammar_of_the_class_it_derives_from()
	{
		var assembly = EmittedCode.Compile(
			RunGenerator(
				"""
				[DotGram.Gram("Word = ['a'..'z']+")]
				public partial class Lexemes { }

				[DotGram.Gram("using Lexemes;\nStart : @string = w: Word => @(w)\nparse Start")]
				public partial class Reader : Lexemes { }
				""")
				.Results
				.SelectMany(result => result.GeneratedSources)
				.Single(source => source.HintName.StartsWith("Reader", StringComparison.Ordinal))
				.SourceText
				.ToString() +
				// The base, which the file imports statically and this harness does not declare.
				"\npublic partial class Lexemes { }\n",
			className: "Reader",
			// Generated for the newest C# (RunGenerator), so compiled at a version that reads it.
			utf8Literals: true);

		Assert.Equal(
			"abc",
			EmittedCode.Match(assembly, "Reader", "TryParseStart", "abc").Value);
	}

	[Fact]
	public void And_the_name_it_is_reached_by_is_the_one_the_base_gave_itself()
	{
		var result = RunGenerator(
			"""
			[DotGram.Gram("Word = ['a'..'z']+", DefaultAlias = "Lexical")]
			public partial class VeryLongBaseName { }

			[DotGram.Gram("using Lexical;\nStart = w: Word\nparse Start")]
			public partial class Reader : VeryLongBaseName { }
			""");

		Assert.DoesNotContain(
			result.Diagnostics,
			diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
	}

	[Fact]
	public void And_a_base_that_declares_no_grammar_is_walked_past()
	{
		// A class may sit between two that have one for reasons of its own.
		Assert.DoesNotContain(
			RunGenerator(
				"""
				[DotGram.Gram("Word = ['a'..'z']+")]
				public partial class Lexemes { }

				public partial class Between : Lexemes { }

				[DotGram.Gram("using Lexemes;\nStart = w: Word\nparse Start")]
				public partial class Reader : Between { }
				""")
				.Diagnostics,
			diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
	}

	/// <summary>An error in the base's grammar is underlined in the base's grammar.</summary>
	/// <remarks>
	/// What the position map is for, asked of the generator rather than of the map: the
	/// derived host is what was being generated, and the squiggle has to land on the line
	/// the base's author wrote — which for a base in the same assembly is a line that
	/// exists.
	/// </remarks>
	[Fact]
	public void And_an_error_in_what_was_inherited_is_underlined_where_it_was_written()
	{
		var source =
			"[DotGram.Gram(\"\"\"\n" +
			"	Word = Nonexistent\n" +
			"	\"\"\")]\n" +
			"public partial class Lexemes { }\n" +
			"\n" +
			"[DotGram.Gram(\"using Lexemes;\\nStart = w: Word\\nparse Start\")]\n" +
			"public partial class Reader : Lexemes { }";

		// Found twice, once generating the base and once generating what inherited it, and
		// said once: both are placed on the same characters, which is the base's own grammar,
		// and the same message twice in one place is one mistake told twice.
		var reported = RunGenerator(source)
			.Diagnostics
			.Where(diagnostic => diagnostic.Id == "GRAM3002")
			.ToArray();

		Assert.Single(reported);

		// Where it starts, and not how far it runs: a span reaches to the beginning of the
		// next token rather than to the end of this one — `GramParser.From` — so a
		// construct with anything after it takes the whitespace with it. That is true of
		// every location in every grammar and has nothing to do with joining; what this
		// asks is that the squiggle begins on the word the base's author wrote.
		foreach (var diagnostic in reported)
			Assert.StartsWith(
				"Nonexistent",
				source.Substring(diagnostic.Location.SourceSpan.Start),
				StringComparison.Ordinal);
	}

	// ── The name a grammar is included under ────────────────────────────────────

	/// <summary>
	/// A named argument beside the grammar does not stop the grammar from being found in
	/// its own spelling.
	/// </summary>
	/// <remarks>
	/// The trap this arrangement sets: a diagnostic in an inline grammar is placed by
	/// searching the attribute's literal, and the search used to require the attribute to
	/// have exactly one argument. Writing a second one would have taken every diagnostic's
	/// placement with it, silently — so this asserts the placement rather than the reading.
	/// </remarks>
	[Fact]
	public void A_grammar_beside_a_named_argument_is_still_placed_where_it_was_written()
	{
		var error = Assert.Single(
			RunGenerator(
				"""
				[DotGram.Gram("Start = missing", DefaultAlias = "Lexical")]
				public partial class Grammar { }
				""")
				.Diagnostics
				.Where(diagnostic => diagnostic.Id == "GRAM3002")
				.ToArray());

		var at = error.Location.GetMappedLineSpan();

		// The first line of the source above, at the column `missing` is written — inside
		// the literal, not at the class and not at the start of the attribute.
		Assert.Equal("GeneratorDriverTest.cs", at.Path);
		Assert.Equal(0,  at.StartLinePosition.Line);
		Assert.Equal(23, at.StartLinePosition.Character);
	}

	[Theory]
	[InlineData("a.b")]
	[InlineData("")]
	[InlineData("1st")]
	[InlineData("has space")]
	public void A_name_that_is_not_an_identifier_is_refused(string name)
	{
		// A grammar is included by being wrapped in a namespace, and a namespace is named
		// by an identifier. Said at the host, before the splice can turn it into a parse
		// error in a text nobody wrote.
		AssertDiagnostic(
			"GRAM0005",
			RunGenerator(
				$$"""
				[DotGram.Gram("Start = 'a'\nparse Start", DefaultAlias = "{{name}}")]
				public partial class Grammar { }
				"""));
	}

	[Fact]
	public void And_a_name_that_is_one_is_not()
	{
		Assert.DoesNotContain(
			RunGenerator(
				"""
				[DotGram.Gram("Start = 'a'\nparse Start", DefaultAlias = "Lexical")]
				public partial class Grammar { }
				""")
				.Diagnostics,
			diagnostic => diagnostic.Id == "GRAM0005");
	}

	// ── A context is a contract, and inheritance refines it (GRAM3019, GRAM3020) ──

	/// <summary>Two parsers that never meet each declare whatever they like.</summary>
	/// <remarks>
	/// Which <c>GRAM3017</c> and <c>GRAM3018</c> refused: one <c>context</c> and one
	/// <c>state</c> per assembly, taken early as the constraint that would keep a grammar
	/// includable in another. The design it was kept compatible with wants the opposite — a
	/// condition on what is actually composed, not a prohibition on what is not — so two
	/// grammars in one assembly are no longer refused for a reason neither of them can see.
	/// </remarks>
	[Fact]
	public void Two_grammars_in_one_assembly_are_not_one_grammar()
	{
		Assert.Empty(
			RunGenerator(
				"""
				public interface IOne { }
				public interface ITwo { }

				[DotGram.Gram("context : @IOne\nstate : @int\nStart = 'a'\nparse Start")]
				public partial class One { }

				[DotGram.Gram("context : @ITwo\nstate : @string\nStart = 'b'\nparse Start")]
				public partial class Two { }
				""")
				.Diagnostics.Where(diagnostic => diagnostic.Id is "GRAM3019" or "GRAM3020"));
	}

	/// <summary>A derived grammar may need more of the same object than its base does.</summary>
	/// <remarks>
	/// One object flows down and the two halves of the composition see it through different
	/// static types — the base's rules through what the base declared, the derived grammar's
	/// through what it declared. Ordinary subtyping, and the parse takes the derived type.
	/// </remarks>
	[Fact]
	public void A_derived_grammar_may_strengthen_the_contract_it_inherited()
	{
		var result = RunGenerator(
			"""
			public interface IWords { int Count { get; } }
			public interface IReading : IWords { bool Deep { get; } }

			[DotGram.Gram("context : @IWords\nWord : @int = w: ['a'..'z']+ => @(context.Count)")]
			public partial class Lexemes { }

			[DotGram.Gram("using Lexemes;\ncontext : @IReading\nStart : @bool = Word => @(context.Deep)\nparse Start")]
			public partial class Reader : Lexemes { }
			""");

		Assert.Empty(result.Diagnostics.Where(diagnostic => diagnostic.Id == "GRAM3019"));

		var source = result
			.Results
			.SelectMany(one => one.GeneratedSources)
			.Single(one => one.HintName.StartsWith("Reader", StringComparison.Ordinal))
			.SourceText
			.ToString();

		// The base’s factory takes what the base declared and the derived grammar’s takes
		// what it declared, and both are handed the same object.
		Assert.Contains("IWords context", source, StringComparison.Ordinal);
		Assert.Contains("IReading context", source, StringComparison.Ordinal);
	}

	/// <summary>
	/// A context with a <c>Mark()</c> and a <c>Rollback</c> of what it returns is put back
	/// before a refused input is read again, so input is read quietly first (§7.7, Q7.2).
	/// </summary>
	[Fact]
	public void A_context_that_can_be_put_back_is_read_quietly_first()
	{
		var result = RunGenerator(
			"""
			public sealed class Words
			{
				public int Count;
				internal int Mark() => Count;
				internal void Rollback(int at) => Count = at;
				public bool Add() { Count++; return true; }
			}

			[DotGram.Gram("context : @Words\nStart = ['a'..'z'] & when @(context.Add()) & '!'\nparse Start")]
			public partial class Rewound { }
			""");

		var told = Assert.Single(result.Diagnostics, one => one.Id == GrammarNormalizer.ContextRestored);

		Assert.Equal(DiagnosticSeverity.Info, told.Severity);
		Assert.Contains("is put back", told.GetMessage(), StringComparison.Ordinal);

		var source = Generated(result, "Rewound");

		Assert.Contains("var mark    = context.Mark();", source, StringComparison.Ordinal);
		Assert.Contains("context.Rollback(mark);", source, StringComparison.Ordinal);
	}

	/// <summary>And one without the pair is read once, recording, and told why.</summary>
	[Theory]
	[InlineData("internal int Mark() => Count;")]
	[InlineData("internal int Mark() => Count; internal void Rollback(long at) { }")]
	[InlineData("internal static int Mark() => 0; internal void Rollback(int at) { }")]
	[InlineData("")]
	public void A_context_that_cannot_be_put_back_is_read_once(string members)
	{
		var result = RunGenerator(
			"public sealed class Words { public int Count; " + members + " public bool Add() { Count++; return true; } }\n" +
			"[DotGram.Gram(\"context : @Words\\nStart = ['a'..'z'] & when @(context.Add()) & '!'\\nparse Start\")]\n" +
			"public partial class Rewound { }\n");

		var told = Assert.Single(result.Diagnostics, one => one.Id == GrammarNormalizer.ContextRestored);

		Assert.Contains("has no Mark()", told.GetMessage(), StringComparison.Ordinal);

		var source = Generated(result, "Rewound");

		Assert.DoesNotContain("context.Mark()", source, StringComparison.Ordinal);
		Assert.DoesNotContain("Quiet = true", source, StringComparison.Ordinal);
	}

	static string Generated(GeneratorDriverRunResult result, string host)
	{
		return result
			.Results
			.SelectMany(one => one.GeneratedSources)
			.Single(one => one.HintName.StartsWith(host + ".", StringComparison.Ordinal) &&
				!one.HintName.Contains("DotGramReport", StringComparison.Ordinal))
			.SourceText
			.ToString();
	}

	/// <summary>And may not replace it.</summary>
	[Fact]
	public void And_may_not_replace_it()
	{
		AssertDiagnostic(
			"GRAM3019",
			RunGenerator(
				"""
				public interface IWords    { }
				public interface ISomething { }

				[DotGram.Gram("context : @IWords\nWord = ['a'..'z']+")]
				public partial class Lexemes { }

				[DotGram.Gram("using Lexemes;\ncontext : @ISomething\nStart = Word\nparse Start")]
				public partial class Reader : Lexemes { }
				"""));
	}

	/// <summary>A state is inherited as it stands, since there is one type for all marks.</summary>
	/// <remarks>
	/// The base's declaration arrives inside a namespace, which <c>GRAM3015</c> used to
	/// refuse outright — so a grammar that used <c>with state</c> could not be inherited at
	/// all. It is the parse's mark type now, and the derived grammar need say nothing.
	/// </remarks>
	[Fact]
	public void A_state_is_inherited_rather_than_redeclared()
	{
		Assert.Empty(
			RunGenerator(
				"""
				[DotGram.Gram("state : @int\nWord = ['a'..'z']+")]
				public partial class Lexemes { }

				[DotGram.Gram("using Lexemes;\nStart = Word\nparse Start")]
				public partial class Reader : Lexemes { }
				""")
				.Diagnostics.Where(diagnostic => diagnostic.Id is "GRAM3020" or "GRAM3015"));
	}

	/// <summary>And a second type for it is a second type for part of one answer.</summary>
	[Fact]
	public void And_a_derived_grammar_may_not_write_its_marks_in_another_type()
	{
		AssertDiagnostic(
			"GRAM3020",
			RunGenerator(
				"""
				[DotGram.Gram("state : @int\nWord = ['a'..'z']+")]
				public partial class Lexemes { }

				[DotGram.Gram("using Lexemes;\nstate : @string\nStart = Word\nparse Start")]
				public partial class Reader : Lexemes { }
				"""));
	}

	static void AssertDiagnostic(string id, GeneratorDriverRunResult result)
	{
		Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Id == id);
	}

	[Fact]
	public void A_partial_void_with_a_ref_parameter_vanishes_when_nobody_implements_it()
	{
		// What a two-phase generator would rest on: the editor gets the API, whose body
		// hands off to a `partial void` the build phase implements. Where the second half
		// is absent — which in the editor it always is — the call goes with the
		// declaration and the value is left as it was, so it compiles and answers `default`
		// rather than failing to build.
		//
		// `ref` and not `out`: a classic partial method may not take `out`, precisely
		// because an erased call would leave it unassigned.
		var assembly = EmittedCode.Compile("""
			public partial class Grammar
			{
				public static int Handed()
				{
					var value = 7;

					Recognize(ref value);

					return value;
				}

				static partial void Recognize(ref int value);
			}
			""");

		var handed = assembly.GetType("Grammar")!.GetMethod("Handed")!;

		Assert.Equal(7, handed.Invoke(null, null));
		Assert.Null(assembly.GetType("Grammar")!.GetMethod(
			"Recognize",
			System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static));
	}

	// ── A C# name as an operand (§7.1) ───────────────────────────────────────────

	[Fact]
	public void A_C_sharp_predicate_tests_one_input_item()
	{
		// The brackets establish the contract: both C# names test exactly one item, just as
		// the range beside IsVowel does.
		var parse = Build("""
			[DotGram.Gram("Start = ([@IsVowel] | ['0'..'9'])+ & [@IsStop]\nparse Start")]
			public partial class Predicates
			{
				static bool IsVowel(char c) => "aeiou".IndexOf(c) >= 0;
				static bool IsStop(char c)  => c == '.';
			}
			""")
			.GetType("Predicates")!
			.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal("ae1i.", parse.Invoke(null, ["ae1i."]));
		Assert.Throws<TargetInvocationException>(() => parse.Invoke(null, ["aexi."]));
	}

	[Fact]
	public void A_C_sharp_method_may_read_the_input_itself()
	{
		// §7.1's second row. `Blob` reads a length-prefixed run the grammar has no way of
		// spelling — the count decides how much to take — and moves the parser's own
		// position to say how much it took.
		var parse = Build("""
			[DotGram.Gram("Start = 'b' & @Blob & '.'\nparse Start")]
			public partial class Blobs
			{
				static bool Blob(System.ReadOnlySpan<char> input, ref int pos)
				{
					var at = pos;

					var size = 0;

					while (at < input.Length && input[at] >= '0' && input[at] <= '9')
						size = size * 10 + (input[at++] - '0');

					if (at == pos || at + size > input.Length)
						return false;

					pos = at + size;

					return true;
				}
			}
			""")
			.GetType("Blobs")!
			.GetMethod("ParseStart", [typeof(string)])!;

		// `3abc` is three characters of payload after the count, and the `.` follows it.
		Assert.Equal("b3abc.", parse.Invoke(null, ["b3abc."]));

		// Saying no is an ordinary non-match, so the rule simply does not match.
		Assert.Throws<TargetInvocationException>(() => parse.Invoke(null, ["b3ab."]));
	}

	/// <summary>Whether a generated source is one every compilation gets, rather than a parser.</summary>
	/// <remarks>
	/// The attributes are ours, and the definition of <c>[Embedded]</c> they are marked with is
	/// Roslyn's, asked for beside them and named in its namespace rather than ours.
	/// </remarks>
	static bool IsSupport(string hintName)
	{
		return hintName.StartsWith("DotGram.", StringComparison.Ordinal) ||
		hintName.StartsWith("Microsoft.CodeAnalysis.", StringComparison.Ordinal);
	}

	[Fact]
	public void An_external_recognizer_is_silent_and_the_grammar_lowers()
	{
		// @Blob is trusted deterministic on the same contract Silent already trusts every
		// other leaf for — on any outcome but success it must leave `pos` where it found it
		// (§7.2) — so nothing about this grammar needs the arena, and it compiles without
		// one: no ParserArena, no dispatch, no pooled Parser.
		const string source = """
			[DotGram.Gram("Start = 'b' & @Blob & '.'\nparse Start")]
			public partial class Blobs
			{
				static bool Blob(System.ReadOnlySpan<char> input, ref int pos)
				{
					var at = pos;

					var size = 0;

					while (at < input.Length && input[at] >= '0' && input[at] <= '9')
						size = size * 10 + (input[at++] - '0');

					if (at == pos || at + size > input.Length)
						return false;

					pos = at + size;

					return true;
				}
			}
			""";

		var generated = RunGenerator(source).Results
			.SelectMany(static r => r.GeneratedSources)
			.Where(static s => !IsSupport(s.HintName))
			.Select(static s => s.SourceText.ToString())
			.Single();

		Assert.DoesNotContain("ParserArena_DotGram", generated, StringComparison.Ordinal);

		var parse = Build(source).GetType("Blobs")!.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal("b3abc.", parse.Invoke(null, ["b3abc."]));
		Assert.Throws<TargetInvocationException>(() => parse.Invoke(null, ["b3ab."]));
	}

	[Fact]
	public void Syntactic_position_selects_between_C_sharp_overloads()
	{
		var parse = Build("""
			[DotGram.Gram("Start = [@Foo] & @Foo & eof\nparse Start")]
			public partial class Overloaded
			{
				static bool Foo(char c) => c == 'a';

				static bool Foo(System.ReadOnlySpan<char> input, ref int pos)
				{
					if (pos + 2 > input.Length || input[pos] != 'b' || input[pos + 1] != 'c')
						return false;

					pos += 2;
					return true;
				}
			}
			""")
			.GetType("Overloaded")!
			.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal("abc", parse.Invoke(null, ["abc"]));
		Assert.Throws<TargetInvocationException>(() => parse.Invoke(null, ["abb"]));
	}

	[Fact]
	public void An_external_recognizer_may_hand_back_a_value_of_its_own()
	{
		// §7.1's third row: the same bare @Name, but the real method's third parameter is
		// `out T` rather than nothing. Nothing in the grammar says so — the host is asked.
		var parse = Build("""
			[DotGram.Gram("Timestamp : @System.DateTime = @ParseTimestamp\nparse Timestamp")]
			public partial class Timestamps
			{
				static bool ParseTimestamp(
					System.ReadOnlySpan<char> input, ref int pos, out System.DateTime value)
				{
					if (!System.DateTime.TryParse(
						input.Slice(pos), System.Globalization.CultureInfo.InvariantCulture,
						System.Globalization.DateTimeStyles.None, out value))
					{
						return false;
					}

					pos = input.Length;

					return true;
				}
			}
			""")
			.GetType("Timestamps")!
			.GetMethod("ParseTimestamp", [typeof(string)])!;

		Assert.Equal(
			new DateTime(2024, 3, 1, 12, 0, 0),
			parse.Invoke(null, ["2024-03-01T12:00:00"]));

		Assert.Throws<TargetInvocationException>(() => parse.Invoke(null, ["not a date"]));
	}

	[Fact]
	public void A_captured_value_returning_recognizer_needs_no_extra_wiring()
	{
		// The captured form is free: CaptureLayout already treats a capture of a rule that
		// builds a value as a value slot, and the synthesized rule builds one the moment
		// ExternalRuleFor gives it a type — nothing in this path was written for this
		// feature specifically.
		var parse = Build("""
			[DotGram.Gram("Entry : @Entry = at: @ParseTimestamp & ' ' & body: (any)* & eof\nparse Entry")]
			public partial class Entries
			{
				public sealed record Entry(System.DateTime At, string Body);

				static bool ParseTimestamp(
					System.ReadOnlySpan<char> input, ref int pos, out System.DateTime value)
				{
					value = default;

					var at = pos;

					while (at < input.Length && input[at] != ' ')
						at++;

					if (at == pos ||
						!System.DateTime.TryParse(
							input.Slice(pos, at - pos), System.Globalization.CultureInfo.InvariantCulture,
							System.Globalization.DateTimeStyles.None, out value))
					{
						return false;
					}

					pos = at;

					return true;
				}
			}
			""")
			.GetType("Entries")!
			.GetMethod("ParseEntry", [typeof(string)])!;

		var entry = parse.Invoke(null, ["2024-03-01T12:00:00 hello"]);
		var type  = entry!.GetType();

		Assert.Equal(new DateTime(2024, 3, 1, 12, 0, 0), type.GetProperty("At")!.GetValue(entry));
		Assert.Equal("hello", type.GetProperty("Body")!.GetValue(entry));
	}

	[Fact]
	public void Two_overloads_with_different_out_types_are_ambiguous()
	{
		var diagnostics = RunGenerator("""
			[DotGram.Gram("Start : @int = @Parse\nparse Start")]
			public partial class AmbiguousExternal
			{
				static bool Parse(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 0;
					return false;
				}

				static bool Parse(System.ReadOnlySpan<char> input, ref int pos, out string value)
				{
					value = "";
					return false;
				}
			}
			""").Diagnostics;

		Assert.Contains(GrammarNormalizer.AmbiguousExternal, diagnostics.Select(d => d.Id));
	}

	/// <summary>A recognizer the host inherits is one the generated call reaches, and nothing is said.</summary>
	[Fact]
	public void An_external_recognizer_inherited_from_a_base_class_is_found()
	{
		var parse = Build("""
			public class Readers
			{
				protected static bool ReadRest(System.ReadOnlySpan<char> input, ref int pos)
				{
					pos = input.Length;

					return true;
				}
			}

			[DotGram.Gram("Start = 'a' & @ReadRest\nparse Start")]
			public partial class InheritedRecognizer : Readers
			{
			}
			""")
			.GetType("InheritedRecognizer")!
			.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal("abc", parse.Invoke(null, ["abc"]));
	}

	/// <summary>And so is one of an included grammar, where the rule that calls it is used.</summary>
	/// <remarks>
	/// Not a base class, which the walk above already covers: the including class derives from
	/// nothing, and the call reaches the method through the static import the include writes.
	/// </remarks>
	[Fact]
	public void An_external_recognizer_of_an_included_grammar_is_found()
	{
		var parse = Build("""
			[DotGram.Gram("Rest = @ReadRest")]
			public partial class ReaderGrammar
			{
				internal static bool ReadRest(System.ReadOnlySpan<char> input, ref int pos)
				{
					pos = input.Length;

					return true;
				}
			}

			[DotGram.GramInclude(typeof(ReaderGrammar))]
			[DotGram.Gram("using ReaderGrammar;\nStart = 'a' & Rest\nparse Start")]
			public partial class IncludingRecognizer
			{
			}
			""")
			.GetType("IncludingRecognizer")!
			.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal("abc", parse.Invoke(null, ["abc"]));
	}

	/// <summary>
	/// A value recognizer of an unrelated class is not one the host's call can reach, and does
	/// not make the host's own ambiguous.
	/// </summary>
	[Fact]
	public void A_value_recognizer_elsewhere_does_not_make_the_hosts_own_ambiguous()
	{
		var parse = Build("""
			public static class Elsewhere
			{
				public static bool Parse(System.ReadOnlySpan<char> input, ref int pos, out string value)
				{
					value = "";

					return false;
				}
			}

			[DotGram.Gram("Start : @int = @Parse\nparse Start")]
			public partial class OneOverload
			{
				static bool Parse(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 7;
					pos   = input.Length;

					return true;
				}
			}
			""")
			.GetType("OneOverload")!
			.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal(7, parse.Invoke(null, ["x"]));
	}

	/// <summary>
	/// Nor does one elsewhere turn the host's text recognizer into a value recognizer, whose
	/// call would pass an <c>out</c> the host's method does not take.
	/// </summary>
	[Fact]
	public void A_value_recognizer_elsewhere_leaves_the_hosts_text_recognizer_as_it_is()
	{
		var parse = Build("""
			public static class Elsewhere
			{
				public static bool ReadRest(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 0;

					return false;
				}
			}

			[DotGram.Gram("Start = 'a' & @ReadRest\nparse Start")]
			public partial class TextRecognizer
			{
				static bool ReadRest(System.ReadOnlySpan<char> input, ref int pos)
				{
					pos = input.Length;

					return true;
				}
			}
			""")
			.GetType("TextRecognizer")!
			.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal("abc", parse.Invoke(null, ["abc"]));
	}

	/// <summary>
	/// A value recognizer the call does reach, though not declared in the host, is still found:
	/// one the host inherits, and one of an included grammar.
	/// </summary>
	[Fact]
	public void A_value_recognizer_the_call_reaches_outside_the_host_is_found()
	{
		var assembly = Build("""
			public class Readers
			{
				protected static bool Number(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = input.Length - pos;
					pos   = input.Length;

					return true;
				}
			}

			[DotGram.Gram("Start : @int = @Number\nparse Start")]
			public partial class InheritedValue : Readers
			{
			}

			[DotGram.Gram("Rest : @int = @Count\nparse Rest")]
			public partial class CountGrammar
			{
				internal static bool Count(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = input.Length - pos;
					pos   = input.Length;

					return true;
				}
			}

			[DotGram.GramInclude(typeof(CountGrammar))]
			[DotGram.Gram("using CountGrammar;\nStart : @int = 'a' & n: Rest => @(n)\nparse Start")]
			public partial class IncludedValue
			{
			}
			""");

		Assert.Equal(3, assembly.GetType("InheritedValue")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["abc"]));
		Assert.Equal(2, assembly.GetType("IncludedValue")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["abc"]));
	}

	/// <summary>
	/// A value recognizer a <c>global using static</c> in another file imports is one the
	/// generated call reaches, and it is called with its <c>out</c>: the global using reaches the
	/// generated file as it reaches every other.
	/// </summary>
	[Fact]
	public void A_value_recognizer_a_global_using_static_imports_is_found()
	{
		var assembly = BuildFiles(
			"""
			global using static Helpers;

			public static class Helpers
			{
				public static bool Number(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = input.Length - pos;
					pos   = input.Length;

					return true;
				}
			}
			""",
			"""
			[DotGram.Gram("Start : @int = @Number\nparse Start")]
			public partial class GlobalImport
			{
			}
			""");

		Assert.Equal(3, assembly.GetType("GlobalImport")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["abc"]));
	}

	/// <summary>
	/// The same where both files have a file-scoped namespace and the class imported is a
	/// nested one: the global using names it from the top, whatever namespace the file declares.
	/// </summary>
	[Fact]
	public void A_value_recognizer_a_global_using_static_imports_is_found_across_file_scoped_namespaces()
	{
		var assembly = BuildFiles(
			"""
			global using static Lib.Readers.Numbers;

			namespace Lib;

			public static class Readers
			{
				public static class Numbers
				{
					public static bool Number(System.ReadOnlySpan<char> input, ref int pos, out int value)
					{
						value = input.Length - pos;
						pos   = input.Length;

						return true;
					}
				}
			}
			""",
			"""
			namespace App;

			[DotGram.Gram("Start : @int = @Number\nparse Start")]
			public partial class FileScoped
			{
			}
			""");

		Assert.Equal(2, assembly.GetType("App.FileScoped")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["ab"]));
	}

	/// <summary>
	/// And a text recognizer a global using imports stays one, beside a value recognizer of
	/// the same name in a class nothing imports.
	/// </summary>
	[Fact]
	public void A_text_recognizer_a_global_using_static_imports_stays_a_text_recognizer()
	{
		var assembly = BuildFiles(
			"""
			global using static Helpers;

			public static class Helpers
			{
				public static bool ReadRest(System.ReadOnlySpan<char> input, ref int pos)
				{
					pos = input.Length;

					return true;
				}
			}

			public static class Elsewhere
			{
				public static bool ReadRest(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 0;

					return false;
				}
			}
			""",
			"""
			[DotGram.Gram("Start = 'a' & @ReadRest\nparse Start")]
			public partial class GlobalText
			{
			}
			""");

		Assert.Equal("abc", assembly.GetType("GlobalText")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["abc"]));
	}

	/// <summary>
	/// The host's own method of the name is the one the call binds to, and a global using is
	/// never looked through for it: an imported overload with another <c>out</c> type makes
	/// nothing ambiguous.
	/// </summary>
	[Fact]
	public void The_hosts_own_value_recognizer_hides_an_imported_one_of_the_same_name()
	{
		var assembly = BuildFiles(
			"""
			global using static Imports;

			public static class Imports
			{
				public static bool M(System.ReadOnlySpan<char> input, ref int pos, out string value)
				{
					value = "";

					return false;
				}
			}
			""",
			"""
			[DotGram.Gram("Start : @int = @M\nparse Start")]
			public partial class HostFirst
			{
				static bool M(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 7;
					pos   = input.Length;

					return true;
				}
			}
			""");

		Assert.Equal(7, assembly.GetType("HostFirst")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["x"]));
	}

	/// <summary>
	/// A static import brings in what the class declares itself and not what it inherits: a
	/// base's value recognizer of the name does not turn the imported text recognizer into one.
	/// </summary>
	[Fact]
	public void A_static_import_does_not_bring_in_what_the_class_inherits()
	{
		var assembly = BuildFiles(
			"""
			global using static Derived;

			public class Base
			{
				public static bool M(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 0;

					return false;
				}
			}

			public class Derived : Base
			{
				public static bool M(System.ReadOnlySpan<char> input, ref int pos)
				{
					pos = input.Length;

					return true;
				}
			}
			""",
			"""
			[DotGram.Gram("Start = 'a' & @M\nparse Start")]
			public partial class NotInherited
			{
			}
			""");

		Assert.Equal("abc", assembly.GetType("NotInherited")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["abc"]));
	}

	/// <summary>
	/// Nor does it bring in an extension method for a call by its simple name: the imported
	/// class's extension of the name, with an <c>out</c>, is not what the call binds to.
	/// </summary>
	[Fact]
	public void A_static_import_does_not_bring_in_an_extension_method_for_a_simple_name()
	{
		var assembly = BuildFiles(
			"""
			global using static Readers;

			public static class Readers
			{
				public static bool M(System.ReadOnlySpan<char> input, ref int pos)
				{
					pos = input.Length;

					return true;
				}

				public static bool M(this System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 0;

					return false;
				}
			}
			""",
			"""
			[DotGram.Gram("Start = 'a' & @M\nparse Start")]
			public partial class NoExtension
			{
			}
			""");

		Assert.Equal("abc", assembly.GetType("NoExtension")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["abc"]));
	}

	/// <summary>
	/// The included grammars' static imports name the class that was included, from the global
	/// namespace: inside the host's namespace <c>App.G</c> would be read from <c>App</c> outward
	/// and name <c>App.App.G</c>. The included rule calls its own host's recognizer, which hands
	/// back an int, and the resolver reads the import as the generated file does.
	/// </summary>
	[Fact]
	public void An_included_grammars_import_names_the_included_class_beside_a_nested_namespace_of_the_same_name()
	{
		var assembly = BuildFiles(
			"""
			namespace App
			{
				[DotGram.Gram("Rest : @string = n: @M => @(n.ToString())\nparse Rest")]
				public partial class G
				{
					internal static bool M(System.ReadOnlySpan<char> input, ref int pos, out int value)
					{
						value = 1;
						pos   = input.Length;

						return true;
					}
				}

				[DotGram.GramInclude(typeof(G))]
				[DotGram.Gram("using G;\nStart : @string = r: Rest => @(r)\nparse Start")]
				public partial class Host
				{
				}
			}

			namespace App.App
			{
				public static class G
				{
					public static bool M(System.ReadOnlySpan<char> input, ref int pos, out string value)
					{
						value = "two";
						pos   = input.Length;

						return true;
					}
				}
			}
			""");

		Assert.Equal("1", assembly.GetType("App.Host")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["x"]));
	}

	/// <summary>
	/// The frame the resolver looks a call up in is the generated file's own, line for line: the
	/// namespace, the static imports inside it, and a part for each class around the call. Asked of
	/// the resolver as the generator makes it — the host's metadata name, the included grammars —
	/// over a grammar that calls an external recognizer, which the build then has to bind.
	/// </summary>
	[Fact]
	public void The_frame_a_call_is_looked_up_in_is_the_generated_files_frame()
	{
		FrameIsTheGeneratedFrame(
			"""
			namespace App.Inner
			{
				[DotGram.Gram("Rest = 'r'\nparse Rest")]
				public partial class G
				{
				}

				public partial class Outer
				{
					[DotGram.GramInclude(typeof(G))]
					[DotGram.Gram("using G;\nStart = Rest & @M\nparse Start")]
					public partial class Host
					{
						static bool M(System.ReadOnlySpan<char> input, ref int pos)
						{
							pos = input.Length;

							return true;
						}
					}
				}
			}
			""",
			"App.Inner.Outer+Host",
			["global::App.Inner.G"],
			"App.Inner.Outer.Host.g.cs");
	}

	/// <summary>The same for a host inside a generic class.</summary>
	[Fact]
	public void The_frame_a_call_is_looked_up_in_is_the_generated_files_frame_inside_a_generic_class()
	{
		FrameIsTheGeneratedFrame(
			"""
			public partial class Outer<T>
			{
				[DotGram.Gram("Start = 'a' & @M\nparse Start")]
				public partial class Host
				{
					static bool M(System.ReadOnlySpan<char> input, ref int pos)
					{
						pos = input.Length;

						return true;
					}
				}
			}
			""",
			"Outer`1+Host",
			[],
			"Outer_T_.Host.g.cs");
	}

	/// <summary>The same for a second reading in a nested class of its own.</summary>
	[Fact]
	public void The_frame_a_call_is_looked_up_in_is_the_generated_files_frame_for_a_suffix_reading()
	{
		FrameIsTheGeneratedFrame(
			"""
			[DotGram.Gram("Start = 'a' & @M\nparse Start")]
			[DotGram.GramParserVariant("Immediate")]
			public partial class Host
			{
				static bool M(System.ReadOnlySpan<char> input, ref int pos)
				{
					pos = input.Length;

					return true;
				}
			}
			""",
			"Host",
			[],
			"Host.Immediate.g.cs",
			"Immediate");
	}

	static void FrameIsTheGeneratedFrame(string source, string metadataName, string[] statics, string hintName, string? suffix = null)
	{
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var compilation  = CSharpCompilation.Create(
			"DotGram.Tests.GeneratorDriver.Frame",
			[CSharpSyntaxTree.ParseText(source, parseOptions, "GeneratorDriverTest.cs")],
			GetMetadataReferences(),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		var run = CSharpGeneratorDriver
			.Create([new GramGenerator().AsSourceGenerator()], parseOptions: parseOptions)
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _)
			.GetRunResult();

		Assert.Empty(run.Diagnostics.Where(static diagnostic => diagnostic.Severity != DiagnosticSeverity.Info));

		using (var stream = new MemoryStream())
			Assert.True(output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);

		var frame = (string?)typeof(RoslynSymbolResolver)
			.GetMethod("CallSiteFrame", BindingFlags.NonPublic | BindingFlags.Instance)!
			.Invoke(new RoslynSymbolResolver(compilation, metadataName, statics, suffix), null);

		Assert.NotNull(frame);
		Assert.Equal(Frame(frame), Frame(GetGeneratedSource(run, hintName)));

		// The lines that open a scope, up to the first that declares anything else: everything a
		// simple name in the class's body is looked up through.
		static string[] Frame(string text)
		{
			var lines = new List<string>();

			foreach (var raw in text.Split('\n'))
			{
				var line = raw.Trim();

				if (line.Length == 0 || line == "{" || line.StartsWith("//", StringComparison.Ordinal) ||
					line.StartsWith('#') || line.StartsWith('['))
				{
					continue;
				}

				if (!line.StartsWith("namespace ", StringComparison.Ordinal) &&
					!line.StartsWith("using ", StringComparison.Ordinal) &&
					!line.Contains("partial class ", StringComparison.Ordinal))
				{
					break;
				}

				lines.Add(line);
			}

			return [.. lines];
		}
	}

	/// <summary>
	/// A second reading in a nested class of its own calls what a simple name means there: the
	/// nested class's own value recognizer, not the host's text one of the same name.
	/// </summary>
	[Fact]
	public void A_suffix_readings_call_binds_where_its_nested_class_stands()
	{
		var assembly = BuildStrict(
			"""
			[DotGram.Gram("Start = 'a' & @M\nparse Start")]
			[DotGram.GramParserVariant("Immediate")]
			public partial class SuffixHost
			{
				static bool M(System.ReadOnlySpan<char> input, ref int pos)
				{
					if (pos >= input.Length || input[pos] != 'b')
						return false;

					pos++;

					return true;
				}

				public static partial class Immediate
				{
					static bool M(System.ReadOnlySpan<char> input, ref int pos, out int value)
					{
						value = 0;

						if (pos >= input.Length || input[pos] != 'c')
							return false;

						pos++;

						return true;
					}
				}
			}
			""");

		Assert.True(EmittedCode.Match(assembly, "SuffixHost", "TryParseStart", "ab").IsSuccess);
		Assert.False(EmittedCode.Match(assembly, "SuffixHost", "TryParseStart", "ac").IsSuccess);
		Assert.True(EmittedCode.Match(assembly, "SuffixHost+Immediate", "TryParseStart", "ac").IsSuccess);
		Assert.False(EmittedCode.Match(assembly, "SuffixHost+Immediate", "TryParseStart", "ab").IsSuccess);
	}

	/// <summary>
	/// A host inside a generic class is looked up from where its generated call stands, like any
	/// other: a value recognizer of the same name elsewhere in the compilation, which the call
	/// does not bind to, does not make the host's own text recognizer read as one. Its type
	/// parameter is not called <c>T</c>, which the generated <c>Match&lt;T&gt;</c> would hide (CS0693).
	/// </summary>
	[Fact]
	public void A_host_inside_a_generic_class_calls_its_own_recognizer()
	{
		var assembly = BuildStrict(
			"""
			public partial class Outer<TKey>
			{
				[DotGram.Gram("Start = 'a' & @M\nparse Start")]
				public partial class Host
				{
					static bool M(System.ReadOnlySpan<char> input, ref int pos)
					{
						if (pos >= input.Length || input[pos] != 'b')
							return false;

						pos++;

						return true;
					}
				}
			}

			public static class Elsewhere
			{
				public static bool M(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 0;

					return false;
				}
			}
			""");

		var host  = assembly.GetType("Outer`1+Host")!.MakeGenericType(typeof(int));
		var match = host.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, ["ab"])!;

		Assert.True((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!);
	}

	/// <summary>
	/// An external recognizer named like a method the generated class writes: in the generated
	/// class the simple name means that method, which hides the imported one, so the grammar is
	/// told so rather than handed code that does not compile.
	/// </summary>
	[Fact]
	public void An_external_named_like_a_publication_is_refused_as_hidden()
	{
		var run = RunGenerator(
			"""
			global using static Readers;

			public static class Readers
			{
				public static bool ParseStart(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 7;
					pos   = input.Length;

					return true;
				}
			}

			[DotGram.Gram("Start : @int = @ParseStart\nparse Start")]
			public partial class HiddenExternal
			{
			}
			""",
			out var output);

		Assert.Contains(run.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Id == "GRAM4025");
		Assert.DoesNotContain(output.GetDiagnostics(TestContext.Current.CancellationToken), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Id.StartsWith("CS", StringComparison.Ordinal));
	}

	/// <summary>
	/// The host's own recognizer of a publication's name is not hidden: it is an overload of the
	/// same class, and the call reaches it.
	/// </summary>
	[Fact]
	public void A_hosts_own_recognizer_named_like_a_publication_is_called()
	{
		var assembly = BuildStrict(
			"""
			[DotGram.Gram("Start : @int = @ParseStart\nparse Start")]
			public partial class OwnExternal
			{
				static bool ParseStart(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 7;
					pos   = input.Length;

					return true;
				}
			}
			""");

		Assert.Equal(7, assembly.GetType("OwnExternal")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["x"]));
	}

	/// <summary>
	/// A generic recognizer named like a publication's method is not hidden by it: the call gives
	/// type arguments, and C# looks it up among the generic methods of the name only. In a second
	/// reading's class, where the call stands, and imported.
	/// </summary>
	[Fact]
	public void A_generic_recognizer_named_like_a_publication_is_called()
	{
		var assembly = BuildStrict(
			"""
			global using static Readers;

			public static class Readers
			{
				public static bool ParseStart<TItem>(System.ReadOnlySpan<char> input, ref int pos)
				{
					pos = input.Length;

					return true;
				}
			}

			[DotGram.Gram("Start = @ParseStart<int>\nparse Start")]
			[DotGram.GramParserVariant("Other")]
			public partial class GenericOwn
			{
				static bool ParseStart<TItem>(System.ReadOnlySpan<char> input, ref int pos)
				{
					pos = input.Length;

					return true;
				}
			}

			[DotGram.Gram("Start = @ParseStart<int>\nparse Start")]
			public partial class GenericImported
			{
			}
			""");

		Assert.True(EmittedCode.Match(assembly, "GenericOwn", "TryParseStart", "abc").IsSuccess);
		Assert.True(EmittedCode.Match(assembly, "GenericOwn+Other", "TryParseStart", "abc").IsSuccess);
		Assert.True(EmittedCode.Match(assembly, "GenericImported", "TryParseStart", "abc").IsSuccess);
	}

	/// <summary>
	/// An included grammar's host is imported by its full name from the global namespace: inside
	/// the host's namespace a name that begins like a nested namespace would be read from there.
	/// </summary>
	[Fact]
	public void An_included_grammars_import_names_the_included_class_from_the_global_namespace()
	{
		var assembly = BuildStrict(
			"""
			namespace App
			{
				[DotGram.Gram("Rest : @string = n: @M => @(n.ToString())\nparse Rest")]
				public partial class G
				{
					internal static bool M(System.ReadOnlySpan<char> input, ref int pos, out int value)
					{
						value = 1;
						pos   = input.Length;

						return true;
					}
				}

				[DotGram.GramInclude(typeof(G))]
				[DotGram.Gram("using G;\nStart : @string = r: Rest => @(r)\nparse Start")]
				public partial class Host
				{
				}
			}

			namespace App.App
			{
				public static class Unrelated
				{
				}
			}
			""");

		Assert.Equal("1", assembly.GetType("App.Host")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["x"]));
	}

	/// <summary><see cref="BuildFiles"/>, with the build's warnings held to as errors.</summary>
	static Assembly BuildStrict(params string[] sources)
	{
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var compilation  = CSharpCompilation.Create(
			"DotGram.Tests.GeneratorDriver.Strict",
			sources.Select((text, at) => CSharpSyntaxTree.ParseText(text, parseOptions, $"GeneratorDriverTest{at}.cs")),
			GetMetadataReferences(),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, generalDiagnosticOption: ReportDiagnostic.Error));
		var run = CSharpGeneratorDriver
			.Create([new GramGenerator().AsSourceGenerator()], parseOptions: parseOptions)
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _)
			.GetRunResult();

		Assert.Empty(run.Diagnostics.Where(static diagnostic => diagnostic.Severity != DiagnosticSeverity.Info));

		using var stream = new MemoryStream();

		var emitted = output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);

		Assert.True(
			emitted.Success,
			string.Join("\n", emitted.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));

		return Assembly.Load(stream.ToArray());
	}

	/// <summary>
	/// A call passes over what cannot be called: a nested type of the host spelled like an
	/// imported recognizer does not hide the recognizer from it, as it would hide it from a
	/// lookup of the name.
	/// </summary>
	[Fact]
	public void A_nested_type_of_the_same_name_does_not_hide_an_imported_recognizer()
	{
		var assembly = BuildFiles(
			"""
			global using static Readers;

			public static class Readers
			{
				public static bool M(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 4;
					pos   = input.Length;

					return true;
				}
			}
			""",
			"""
			[DotGram.Gram("Start : @int = @M\nparse Start")]
			public partial class NestedType
			{
				class M
				{
				}
			}
			""");

		Assert.Equal(4, assembly.GetType("NestedType")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["x"]));
	}

	/// <summary>
	/// The method the lookup stands in hides no recognizer: one named as that method once was is
	/// found and called with its <c>out</c>.
	/// </summary>
	[Fact]
	public void A_recognizer_is_not_hidden_by_the_place_its_call_is_looked_up_in()
	{
		var assembly = BuildFiles(
			"""
			global using static Readers;

			public static class Readers
			{
				public static bool DotGram_CallSite(System.ReadOnlySpan<char> input, ref int pos, out int value)
				{
					value = 5;
					pos   = input.Length;

					return true;
				}
			}
			""",
			"""
			[DotGram.Gram("Start : @int = @DotGram_CallSite\nparse Start")]
			public partial class NotHidden
			{
			}
			""");

		Assert.Equal(5, assembly.GetType("NotHidden")!.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["x"]));
	}

	/// <summary>
	/// And no external can be named as that method is: a name with <c>_DotGram</c> in it is
	/// refused after an <c>@</c> as anywhere else.
	/// </summary>
	[Fact]
	public void An_external_named_with_DotGram_in_it_is_refused()
	{
		var diagnostics = RunGenerator("""
			[DotGram.Gram("Start = 'a' & @CallSite_DotGram\nparse Start")]
			public partial class Reserved
			{
				static bool CallSite_DotGram(System.ReadOnlySpan<char> input, ref int pos)
				{
					return true;
				}
			}
			""").Diagnostics;

		Assert.Contains(diagnostics, static diagnostic => diagnostic.Id == DotGram.Grammar.Parsing.GramLexer.ReservedName);
	}

	/// <summary>
	/// A capture may be called <c>var</c>: outside a declaration it is an identifier like any
	/// other, and a guard that names it is handed it.
	/// </summary>
	[Fact]
	public void A_capture_called_var_is_read_by_the_guard_that_names_it()
	{
		var assembly = Build("""
			[DotGram.Gram("Start : @int = var: 'a' & when @(var.Length == 1) => @(1)\nparse Start")]
			public partial class CaptureCalledVar
			{
			}
			""");

		var (isSuccess, value, _, _) = EmittedCode.Match(assembly, "CaptureCalledVar", "TryParseStart", "a");

		Assert.True(isSuccess);
		Assert.Equal(1, value);
	}

	/// <summary><see cref="Build"/> over several files, for what one file cannot say.</summary>
	static Assembly BuildFiles(params string[] sources)
	{
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
		var compilation  = CSharpCompilation.Create(
			"DotGram.Tests.GeneratorDriver.Files",
			sources.Select((text, at) => CSharpSyntaxTree.ParseText(text, parseOptions, $"GeneratorDriverTest{at}.cs")),
			GetMetadataReferences(),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		var run = CSharpGeneratorDriver
			.Create([new GramGenerator().AsSourceGenerator()], parseOptions: parseOptions)
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _)
			.GetRunResult();

		Assert.Empty(run.Diagnostics.Where(static diagnostic => diagnostic.Severity != DiagnosticSeverity.Info));

		using var stream = new MemoryStream();

		var emitted = output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);

		Assert.True(
			emitted.Success,
			string.Join("\n", emitted.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));

		return Assembly.Load(stream.ToArray());
	}

	/// <summary>
	/// A guard that reads a capture beside a lambda whose parameter is spelled the same: the
	/// lambda's name is its own, and the capture is still read, so its value is built before
	/// the guard asks for it.
	/// </summary>
	[Theory]
	[InlineData("5", 5)]
	[InlineData("3", null)]
	public void A_capture_a_guard_reads_beside_a_lambda_of_the_same_name_is_read(string input, int? expected)
	{
		var assembly = Build("""
			[DotGram.Gram(@"
				Start : @int = x: Digit & when @(!System.Array.Exists(new[] { 0 }, x => x > 9) && x > 4) => @(x)
				Digit : @int = d: ['0'..'9'] => @(d[0] - '0')
				parse Start")]
			public partial class ShadowedCapture
			{
			}
			""");

		var (isSuccess, value, _, _) = EmittedCode.Match(assembly, "ShadowedCapture", "TryParseStart", input);

		Assert.Equal(expected is not null, isSuccess);

		if (expected is not null)
			Assert.Equal(expected, value);
	}

	/// <summary>A predicate in an element set that is not there, or not one, is said about the brackets.</summary>
	[Theory]
	[InlineData("",                                                        "'@IsVowel' names no method")]
	[InlineData("static bool IsVowel(string text) => text.Length > 0;",    "'IsVowel' has no overload")]
	[InlineData("static int IsVowel(char c) => c;",                        "'IsVowel' has no overload")]
	public void A_predicate_the_parser_cannot_call_is_said_about_the_grammar(string members, string said)
	{
		var run = RunGenerator($$"""
			[DotGram.Gram("Start = [@IsVowel]+\nparse Start")]
			public partial class Vowels
			{
				{{members}}
			}
			""");

		var reported = Assert.Single(run.Diagnostics, static one => one.Id == GrammarNormalizer.UnresolvedExternal);

		Assert.Contains(said, reported.GetMessage(), StringComparison.Ordinal);
	}

	/// <summary>
	/// A predicate is whatever <c>M(c)</c> binds to — a parameter a character converts to is one,
	/// and so is one with more parameters that need not be passed — and nothing is said.
	/// </summary>
	[Theory]
	[InlineData("static bool IsVowel(char c) => \"aeiou\".IndexOf(c) >= 0;")]
	[InlineData("static bool IsVowel(int c) => \"aeiou\".IndexOf((char)c) >= 0;")]
	[InlineData("static bool IsVowel(char c, bool upper = false) => \"aeiou\".IndexOf(c) >= 0;")]
	public void A_predicate_the_call_binds_to_is_found(string members)
	{
		var parse = Build($$"""
			[DotGram.Gram("Start = [@IsVowel]+\nparse Start")]
			public partial class Vowels
			{
				{{members}}
			}
			""")
			.GetType("Vowels")!
			.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal("aei", parse.Invoke(null, ["aei"]));
	}

	[Fact]
	public void A_value_returning_and_a_classic_external_recognizer_coexist()
	{
		// The value form of @ParseTimestamp does not disturb @Blob's classic, text-covering
		// form beside it in the same grammar. An explicit capture and `=>` name which value
		// the rule builds — ProduceFromExternals's automatic pass-through is deliberately
		// narrower than this, scoped to a whole body that is nothing but one bare @Name.
		var parse = Build("""
			[DotGram.Gram(
				"Start : @System.DateTime = at: @ParseTimestamp & ' ' & @Blob => @(at)\nparse Start")]
			public partial class Mixed
			{
				static bool ParseTimestamp(
					System.ReadOnlySpan<char> input, ref int pos, out System.DateTime value)
				{
					value = default;

					var at = pos;

					while (at < input.Length && input[at] != ' ')
						at++;

					if (at == pos ||
						!System.DateTime.TryParse(
							input.Slice(pos, at - pos), System.Globalization.CultureInfo.InvariantCulture,
							System.Globalization.DateTimeStyles.None, out value))
					{
						return false;
					}

					pos = at;

					return true;
				}

				static bool Blob(System.ReadOnlySpan<char> input, ref int pos)
				{
					if (pos >= input.Length)
						return false;

					pos = input.Length;

					return true;
				}
			}
			""")
			.GetType("Mixed")!
			.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal(
			new DateTime(2024, 3, 1, 12, 0, 0),
			parse.Invoke(null, ["2024-03-01T12:00:00 rest"]));
	}

	[Theory]
	[InlineData("ab <x> cd",       1)]
	[InlineData("ab <x<y<z>>> cd", 3)]
	[InlineData("ab <x<y> cd",     null)]
	public void A_terminal_the_host_measures_may_say_what_it_is_worth(string input, int? expected)
	{
		// §7.1's third row where a terminal ends. The lexer asks the host only how far, and
		// drops the value; the terminal declares a type, so it is read again where it stands
		// and the value is taken then. Through a real compilation because only one says the
		// method has the overload with a value — a resolver without a host says no to all.
		var parse = Build("""
			[DotGram.Gram(@"
				using Lexical;

				trivia = { ' '* }

				namespace Lexical
				{
					trivia = none

					Name = ['a'..'z']+
					Blob : @int = '<' & depth: @ReadBlob => @(depth)
				}

				Start : @int = Name & b: Blob & Name => @(b)
				parse Start",
				Lexical = true)]
			public partial class Blobs
			{
				static bool ReadBlob(System.ReadOnlySpan<char> text, ref int pos, out int deepest)
				{
					var depth = 1;

					deepest = 1;

					for (var p = pos; p < text.Length; p++)
					{
						if (text[p] == '<')
						{
							deepest = System.Math.Max(deepest, ++depth);
						}
						else if (text[p] == '>' && --depth == 0)
						{
							pos = p + 1;

							return true;
						}
					}

					return false;
				}
			}
			""")
			.GetType("Blobs")!;

		// Cut, or the test passes over characters with no lexer in it at all.
		Assert.Contains(
			parse.Assembly.GetTypes().SelectMany(static type => type.GetMethods(
				BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)),
			static method => method.Name.StartsWith("Tokenize_DotGram", StringComparison.Ordinal));

		var match = parse.GetMethod("TryParseStart", [typeof(string)])!.Invoke(null, [input])!;
		var type  = match.GetType();

		Assert.Equal(expected is not null, (bool)type.GetProperty("IsSuccess")!.GetValue(match)!);

		if (expected is not null)
			Assert.Equal(expected, type.GetProperty("Value")!.GetValue(match));
	}

	[Fact]
	public void And_a_grammar_that_reads_its_own_input_is_not_streamed()
	{
		// The recognizer is handed a span and told nothing about where it came from, so it
		// cannot tell the end of a window from the end of the input — and, unlike a
		// literal, it has no way to say which it hit. Over a window it would read a record
		// cut in half as a record that ended.
		var source = GetGeneratedSource(
			RunGenerator("""
				[DotGram.Gram("Feed : @object[] = Row* recover eol\nRow : @object = @Blob & eol => @(new object())\nparse Feed")]
				public partial class Reading
				{
					static bool Blob(System.ReadOnlySpan<char> input, ref int pos) => false;
				}
				"""),
			"Reading.g.cs");

		Assert.DoesNotContain("TextReader", source, StringComparison.Ordinal);
	}

	/// <summary>
	/// A bare operand is an external recognizer whatever the method it names turns out to be,
	/// and one of another shape is told the shape the position asks for.
	/// </summary>
	/// <remarks>
	/// The role is still the position's (§7.1): `Convert` is not taken for a transformation
	/// because it returns an `int`. What changed is who says it cannot be called that way —
	/// the grammar, naming the contract, where it used to be C# about the call it was given.
	/// </remarks>
	[Fact]
	public void A_bare_C_sharp_operand_uses_the_external_recognizer_contract()
	{
		var run = RunGenerator("""
			[DotGram.Gram("Start = @Convert & 'x'\nparse Start")]
			public partial class Converting
			{
				static int Convert(string text) => text.Length;
			}
			""");

		var said = Assert.Single(run.Diagnostics, static one => one.Id == GrammarNormalizer.UnresolvedExternal);

		Assert.Contains("'Convert' has no overload", said.GetMessage(), StringComparison.Ordinal);
		Assert.Contains(
			"static bool Convert(System.ReadOnlySpan<char> input, ref int pos)", said.GetMessage(), StringComparison.Ordinal);
	}

	[Fact]
	public void A_transformation_is_emitted_as_written()
	{
		var source = GetGeneratedSource(
			RunGenerator("""
				[DotGram.Gram("Start : @int = digits: ['0'..'9']+ => @Always(digits)\nparse Start")]
				public partial class Numbers
				{
					static int Always(string digits) => int.Parse(digits);
				}
				"""),
			"Numbers.g.cs");

		Assert.Contains("static int New_DotGram_Start(", source, StringComparison.Ordinal);
		Assert.Contains("Always(digits);", source, StringComparison.Ordinal);
	}

	[Fact]
	public void A_when_guard_runs_on_paths_later_abandoned_by_backtracking()
	{
		var type = Build("""
			[DotGram.Gram("Start = (\"ab\" & when @Seen() & 'x' | \"abc\" & when @Seen())\nparse Start")]
			public partial class SpeculativeGuard
			{
				public static int Calls;
				static bool Seen() { Calls++; return true; }
			}
			""").GetType("SpeculativeGuard")!;

		Assert.Equal("abc", type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["abc"]));
		Assert.Equal(2, type.GetField("Calls")!.GetValue(null));
	}

	/// <summary>On the tape, a construction runs only for the derivation the parse accepted.</summary>
	[Fact]
	public void Construction_runs_only_for_the_accepted_derivation()
	{
		var type = Build("""
			[DotGram.Gram("Start : @int = \"ab\" => @First() | ['a'..'z']+ => @Second()\nparse Start", Carrier = DotGram.GramCarrier.Deferred)]
			public partial class DeferredConstruction
			{
				public static string Calls = "";
				static int First()  { Calls += "1"; return 1; }
				static int Second() { Calls += "2"; return 2; }
			}
			""").GetType("DeferredConstruction")!;

		Assert.Equal(2, type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["abc"]));
		Assert.Equal("2", type.GetField("Calls")!.GetValue(null));
	}

	/// <summary>
	/// Left to the generator, the same grammar is carried as Immediate: a construction runs where
	/// its alternative is read, so the first alternative's runs before the end of the input gives
	/// it up. The value is the same.
	/// </summary>
	[Fact]
	public void Left_to_choose_a_construction_runs_where_its_alternative_is_read()
	{
		var type = Build("""
			[DotGram.Gram("Start : @int = \"ab\" => @First() | ['a'..'z']+ => @Second()\nparse Start")]
			public partial class ImmediateConstruction
			{
				public static string Calls = "";
				static int First()  { Calls += "1"; return 1; }
				static int Second() { Calls += "2"; return 2; }
			}
			""").GetType("ImmediateConstruction")!;

		Assert.Equal(2, type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["abc"]));
		Assert.Equal("12", type.GetField("Calls")!.GetValue(null));
	}

	[Fact]
	public void A_value_materialized_for_when_is_not_constructed_again_after_acceptance()
	{
		var type = Build("""
			[DotGram.Gram("Start : @int = value: Number & when @(value == 1) => @(value)\nNumber : @int = '1' => @Built()\nparse Start")]
			public partial class GuardedValue
			{
				public static int Calls;
				static int Built() { Calls++; return 1; }
			}
			""").GetType("GuardedValue")!;

		Assert.Equal(1, type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["1"]));
		Assert.Equal(1, type.GetField("Calls")!.GetValue(null));
	}

	/// <remarks>
	/// The two alternatives name the operand differently, which is what keeps them two: a
	/// fold that shared it would have to drop one of the names along with the slot it was
	/// written to, so it declines. Reading the operand twice is what this test is about, and
	/// the test below is about not having to.
	/// </remarks>
	[Fact]
	public void A_cached_guard_value_is_discarded_with_its_derivation()
	{
		var type = Build("""
			[DotGram.Gram("Start : @int = value: Number & when @(value == 1) & 'x' => @(value) | again: Number & when @(again == 1) => @(again)\nNumber : @int = '1' => @Built()\nparse Start")]
			public partial class BacktrackedGuardValue
			{
				public static int Calls;
				static int Built() { Calls++; return 1; }
			}
			""").GetType("BacktrackedGuardValue")!;

		Assert.Equal(1, type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["1"]));
		Assert.Equal(2, type.GetField("Calls")!.GetValue(null));
	}

	/// <summary>An operand one call down is a shared operand too.</summary>
	/// <remarks>
	/// The shape the whole of left-factoring was for, and the one nothing about the choice
	/// says out loud: `Primary` offers `Call` and `Reference`, and it is `Call`'s own first
	/// operand that makes every bare reference read twice — once inside the `Call` that then
	/// fails for want of a bracket, once as itself. An alternative that does nothing with a
	/// call but hand its value on is replaced by the body it would have called, and then the
	/// prefix is where the fold can see it.
	/// </remarks>
	[Fact]
	public void A_prefix_one_call_down_is_read_once_too()
	{
		var type = Read("NestedPrefix");

		// No brackets, so the longer alternative fails and the shorter one is the answer.
		Assert.Equal("ab", type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["ab"]));

		// Once. `Word` used to be read inside the `Call` that then fails for want of a
		// bracket, and then again as itself.
		Assert.Equal(1, type.GetField("Reads")!.GetValue(null));
	}

	/// <summary>And the longer alternative still wins where it fits.</summary>
	[Fact]
	public void And_the_longer_reading_is_still_preferred()
	{
		var type = Read("NestedPrefixTaken");

		Assert.Equal("ab()", type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["ab()"]));
		Assert.Equal(1, type.GetField("Reads")!.GetValue(null));
	}

	/// <summary>
	/// The grammar both of those read, with a guard counting what the parse actually does.
	/// </summary>
	/// <remarks>
	/// A <c>=&gt;</c> would count nothing: construction is deferred to acceptance, so a
	/// factory runs once however many readings were tried and thrown away. A <c>when</c>
	/// runs while the text is read, which is the work being saved.
	/// </remarks>
	static Type Read(string name)
	{
		return Build($$"""
			[DotGram.Gram("Word : @string = t: ['a'..'z']+ & when @({{name}}.Seen()) => @(t)\nCall : @string = target: Word & '(' & ')' => @(target + \"()\")\nPrimary : @string = c: Call => @(c) | r: Word => @(r)\nStart : @string = p: Primary => @(p)\nparse Start")]
			public partial class {{name}}
			{
				public static int Reads;
				public static bool Seen() { Reads++; return true; }
			}
			""").GetType(name)!;
	}

	/// <summary>And the same grammar with the operand shared reads it once.</summary>
	/// <remarks>
	/// The same two alternatives, naming the operand the same thing. `Number` has one
	/// reading, so which of them matches cannot turn on how much of it was read, and the
	/// fold puts it in front of both. What the author wrote is unchanged; what runs is one
	/// derivation instead of two, and the factory the abandoned one had already called
	/// is not called again.
	/// </remarks>
	[Fact]
	public void And_a_shared_operand_is_read_once()
	{
		var type = Build("""
			[DotGram.Gram("Start : @int = value: Number & when @(value == 1) & 'x' => @(value) | value: Number & when @(value == 1) => @(value)\nNumber : @int = '1' => @Built()\nparse Start")]
			public partial class SharedGuardValue
			{
				public static int Calls;
				static int Built() { Calls++; return 1; }
			}
			""").GetType("SharedGuardValue")!;

		Assert.Equal(1, type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["1"]));
		Assert.Equal(1, type.GetField("Calls")!.GetValue(null));
	}

	[Fact]
	public void A_null_value_requested_by_when_is_still_known_to_be_materialized()
	{
		var type = Build("""
			[DotGram.Gram("Start : @int = value: Value & when @(value is null) => @(1)\nValue : @string = 'x' => @Built()\nparse Start")]
			public partial class NullGuardValue
			{
				public static int Calls;
				static string Built() { Calls++; return null!; }
			}
			""").GetType("NullGuardValue")!;

		Assert.Equal(1, type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["x"]));
		Assert.Equal(1, type.GetField("Calls")!.GetValue(null));
	}

	// ── Deferred construction ────────────────────────────────────────────────────

	[Fact]
	public void A_committed_rule_is_not_constructed_before_the_parse_is_accepted()
	{
		var type = Build("""
			[DotGram.Gram("Start : @int = value: Inner & 'x' => @(value)\nInner : @int = '1' => @Built()\nparse Start")]
			public partial class CommittedBeforeFailure
			{
				public static int Calls;
				static int Built() { Calls++; return 1; }
			}
			""").GetType("CommittedBeforeFailure")!;

		// No trailing 'x', so the whole parse fails and Accept: — the only place a value is
		// ever constructed — is never reached. Inner has nothing before it left to
		// backtrack into the moment it returns, which once made it eligible for a since-
		// removed immediate-construction optimization; Built() must still never run for a
		// derivation whose surrounding parse does not succeed (docs/internal/implementation.md §3).
		Assert.Throws<TargetInvocationException>(
			() => type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["1"]));
		Assert.Equal(0, type.GetField("Calls")!.GetValue(null));
	}

	[Fact]
	public void A_rule_before_an_atomic_group_is_not_constructed_before_the_parse_is_accepted()
	{
		// Prefix has a live alternative (`none`) still available when { 'x' } closes; a
		// since-removed immediate-construction analysis treated any successful atomic group as
		// committing everything before it, which is not what the runtime commit actually
		// does — the atomic group only discards entries created inside itself. Value would
		// have been wrongly eligible for immediate construction under that analysis, even
		// though Prefix's own alternative can still be reached if the parse fails after it.
		var type = Build("""
			[DotGram.Gram("Prefix = 'a' | none\nValue : @int = 'b' => @Built()\nStart = Prefix & { 'x' } & Value & 'z'\nparse Start")]
			public partial class AtomicBeforeFailure
			{
				public static int Calls;
				static int Built() { Calls++; return 1; }
			}
			""").GetType("AtomicBeforeFailure")!;

		// No trailing 'z', so the whole parse fails and Built() must never run.
		Assert.Throws<TargetInvocationException>(
			() => type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["axb"]));
		Assert.Equal(0, type.GetField("Calls")!.GetValue(null));
	}

	// ── A sequence result (§4.1 case 2) ──────────────────────────────────────────

	/// <summary>
	/// A rule whose result is a sequence of a type its operands share.
	/// </summary>
	/// <remarks>
	/// The envelope and the records in one result, in the order they were read, which is
	/// what §4.1 case 2 is for — and what makes a streamed <c>parse</c> possible later,
	/// since a sequence is the only shape that can be handed over one element at a time.
	/// </remarks>
	const string Items = """
		[DotGram.Gram("Feed : @Item[] = Header & Row* & Trailer & eof\nHeader : @Item = 'H' & eol => @(new Head())\nRow : @Item = name: ['a'..'z']+ & eol => @(new Line(name))\nTrailer : @Item = 'T' & eol => @(new Tail())\nparse Feed")]
		public partial class Items { }

		public abstract class Item { }
		public sealed class Head : Item { }
		public sealed class Tail : Item { }
		public sealed class Line : Item
		{
			public Line(string name) { Name = name; }
			public string Name { get; }
		}
		""";

	[Fact]
	public void A_rule_of_a_sequence_type_collects_the_operands_that_fit()
	{
		var items = (Array)Build(Items)
			.GetType("Items")!
			.GetMethod("ParseFeed", [typeof(string)])!
			.Invoke(null, ["H\naa\nbb\nT\n"])!;

		// Header, two rows and the trailer, in the order the grammar reads them. Nothing
		// says `=>` anywhere in `Feed` — what it is made of is the shape of the rule.
		Assert.Equal(
			["Head", "Line:aa", "Line:bb", "Tail"],
			items.Cast<object>().Select(static item => item.GetType().Name + Named(item)));
	}

	static string Named(object item)
	{
		return item.GetType().GetProperty("Name") is { } name ? ":" + name.GetValue(item) : "";
	}

	[Fact]
	public void An_operand_that_does_not_fit_the_element_type_is_left_out()
	{
		// `Sep` declares no type at all, so there is nothing of it to collect — and that is
		// not an error, it is what "every operand that declares a type assignable to `T`"
		// leaves out.
		var items = (Array)Build(Items.Replace(
				"Row : @Item = name: ['a'..'z']+ & eol",
				"Sep = '-' & eol\\nRow : @Item = name: ['a'..'z']+ & eol",
				StringComparison.Ordinal)
			.Replace("= Header & Row*", "= Header & Sep & Row*", StringComparison.Ordinal))
			.GetType("Items")!
			.GetMethod("ParseFeed", [typeof(string)])!
			.Invoke(null, ["H\n-\naa\nT\n"])!;

		Assert.Equal(["Head", "Line:aa", "Tail"], items.Cast<object>().Select(static item => item.GetType().Name + Named(item)));
	}

	[Fact]
	public void A_sequence_of_nothing_that_fits_is_refused()
	{
		// The grammar says its result is a sequence and then nothing joins it. Left alone
		// it would generate a method returning an always-empty array, which is a rule that
		// compiles and means nothing.
		var run = RunGenerator("""
			[DotGram.Gram("Feed : @Item[] = 'H' & eol & eof\nparse Feed")]
			public partial class Empty { }

			public abstract class Item { }
			""");

		Assert.Contains(run.Diagnostics, diagnostic => diagnostic.Id == "GRAM4008");
	}

	/// <summary>Two grammars that differ in one thing: whether the separator declares a type.</summary>
	static string[] Words(string space)
	{
		return (string[])Build(
			$$"""
			[DotGram.Gram("Words : @string[] = Word & Space & Word\nWord : @string = t: ['a'..'z']+ => @(t)\n{{space}}\nparse Words")]
			public partial class Spacing { }
			""")
			.GetType("Spacing")!
			.GetMethod("ParseWords", [typeof(string)])!
			.Invoke(null, ["ab cd"])!;
	}

	[Fact]
	public void What_joins_a_sequence_is_the_declared_type_and_nothing_else()
	{
		// The recognizer is the same in both, and so is the text it reads. §4.1 case 2 asks
		// the declaration and not the match, which is what lets a separator stay out of a
		// result without a keyword — there is no `void` to write, and none is needed.
		Assert.Equal(["ab", "cd"],      Words("Space = [' ']+"));
		Assert.Equal(["ab", " ", "cd"], Words("Space : @string = t: [' ']+ => @(t)"));
	}

	/// <summary>
	/// A rule declared as a sequence of another rule, whose body is a call to a
	/// parameterized one.
	/// </summary>
	/// <remarks>
	/// `List` produces `int[]`, and a call of a rule of the array's own type gives its
	/// elements in place (§4.1). What it once earned was GRAM0001: the questions a grammar
	/// could ask the host are collected from its text, and `int[]` is a name that text never
	/// contains. It is what `item[]` becomes where the call specializes it, so the collector
	/// foresees the array form of every declared type now.
	/// </remarks>
	[Fact]
	public void A_sequence_of_a_rule_built_by_a_call_gives_its_elements_and_not_a_crash()
	{
		var run = RunGenerator("""
			[DotGram.Gram("Number : @int = ['0'..'9']+ => @(int.Parse(parserText))\nList(item, sep) : item[] = item & (sep & item)*\nNumbers : Number[] = List(Number, ',')\nparse Numbers")]
			public partial class Specialized { }
			""");

		Assert.DoesNotContain(run.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
		Assert.DoesNotContain(run.Diagnostics, diagnostic => diagnostic.Id == "GRAM0001");
	}

	/// <summary>
	/// Which declared types fit which others is asked of the host once for each type, and the
	/// answer says yes where the host's C# does and no where it does not.
	/// </summary>
	/// <remarks>
	/// A sequence of the base type collects rules producing its derived types (§4.1 case 2),
	/// and a sequence of one derived type leaves out a rule producing its sibling. Both pairs are
	/// pairs of declared types, which are not asked one by one: the answer for each type lists
	/// what it fits, and a pair it does not list is a no rather than a question nobody foresaw.
	/// </remarks>
	[Fact]
	public void Declared_types_fit_where_the_hosts_types_do_and_not_elsewhere()
	{
		const string Shapes = """
			public abstract class Shape { }
			public sealed class Circle : Shape { }
			public sealed class Square : Shape { }

			""";

		var shapes = (Array)Build(Shapes + """
			[DotGram.Gram("Shapes : @Shape[] = C+ & S+\nC : @Circle = 'c' => @(new Circle())\nS : @Square = 's' => @(new Square())\nparse Shapes")]
			public partial class Drawing;
			""")
			.GetType("Drawing")!
			.GetMethod("ParseShapes", [typeof(string)])!
			.Invoke(null, ["ccs"])!;

		Assert.Equal(["Circle", "Circle", "Square"], shapes.Cast<object>().Select(static shape => shape.GetType().Name));

		// A square is not a circle, so it is an operand of some other type and contributes nothing.
		var circles = (Array)Build(Shapes + """
			[DotGram.Gram("Circles : @Circle[] = C+ & S+\nC : @Circle = 'c' => @(new Circle())\nS : @Square = 's' => @(new Square())\nparse Circles")]
			public partial class Mismatched;
			""")
			.GetType("Mismatched")!
			.GetMethod("ParseCircles", [typeof(string)])!
			.Invoke(null, ["ccs"])!;

		Assert.Equal(["Circle", "Circle"], circles.Cast<object>().Select(static shape => shape.GetType().Name));
	}

	// ── parse over a reader (§6.3) ───────────────────────────────────────────────

	/// <summary>A feed whose records are read one at a time.</summary>
	/// <remarks>
	/// `recover` is what makes it streamable and not decoration: handing an element to the
	/// caller cannot be undone, so the parse may only read what the grammar says it will
	/// not go back past (§8.2).
	/// </remarks>
	const string Stream = """
		[DotGram.Gram("Feed : @Item[] = Header & Row* recover eol & Trailer & eof\nHeader : @Item = 'H' & eol => @(new Head())\nRow : @Item = name: ['a'..'z']+ & eol => @(new Line(name))\nTrailer : @Item = 'T' & eol => @(new Tail())\nparse Feed")]
		public partial class Streamed { }
		""" + Shapes;

	const string Shapes = """

		public abstract class Item { }
		public sealed class Head : Item { }
		public sealed class Tail : Item { }
		public sealed class Line : Item
		{
			public Line(string name) { Name = name; }
			public string Name { get; }
		}
		""";

	static string[] Read(Assembly assembly, string type, string method, object input)
	{
		return [.. ((System.Collections.IEnumerable)assembly
				.GetType(type)!
				.GetMethod(method, [input.GetType() == typeof(string) ? typeof(string) : typeof(TextReader)])!
				.Invoke(null, [input])!)
			.Cast<object>()
			.Select(static item => item.GetType().Name + Named(item))];
	}

	[Fact]
	public void A_parse_over_a_reader_reads_the_same_things()
	{
		var assembly = Build(Stream);
		var text     = "H\naa\nbb\nT\n";

		// The same elements in the same order, out of input that was never all there.
		Assert.Equal(
			["Head", "Line:aa", "Line:bb", "Tail"],
			Read(assembly, "Streamed", "ParseFeed", new StringReader(text)));
	}

	/// <summary>A rule one publication streams and another finds.</summary>
	/// <remarks>
	/// Two machines, and each needs a recognizer for that rule: `find` compiles the rule
	/// alone, while the reader enters it from inside the feed and resumes where the feed
	/// left off. They are not one method twice, so the second goes under its machine's
	/// name — which until it did made a file declaring `Recognize_Row` twice.
	/// </remarks>
	[Fact]
	public void A_rule_may_be_streamed_by_one_publication_and_found_by_another()
	{
		const string source = """
			[DotGram.Gram("Feed : @Item[] = Header & Row* recover eol & Trailer & eof\nHeader : @Item = 'H' & eol => @(new Head())\nRow : @Item = name: ['a'..'z']+ & eol => @(new Line(name))\nTrailer : @Item = 'T' & eol => @(new Tail())\nparse Feed\nfind Row as AllRows")]
			public partial class Doubled { }
			""" + Shapes;

		var assembly = Build(source);
		var text     = "H\naa\nbb\nT\n";

		// The streamed parse enters Row from inside the feed …
		Assert.Equal(
			["Head", "Line:aa", "Line:bb", "Tail"],
			Read(assembly, "Doubled", "ParseFeed", new StringReader(text)));

		// … and `find` enters the machine compiled for Row alone. Both answering for the
		// same input is what says the two recognizers were not swapped.
		Assert.Equal(["aa", "bb"], Found(assembly, "Doubled", "AllRows", text));
	}

	/// <summary>What a `find` handed back, named by what each occurrence built.</summary>
	static string[] Found(Assembly assembly, string type, string method, string input)
	{
		return [.. ((System.Collections.IEnumerable)assembly
				.GetType(type)!
				.GetMethod(method, [typeof(string)])!
				.Invoke(null, [input])!)
			.Cast<object>()
			.Select(static found => found.GetType().GetProperty("Value")!.GetValue(found)!)
			.Select(static line => (string)line.GetType().GetProperty("Name")!.GetValue(line)!)];
	}

	/// <summary>
	/// A spaced collection streams too: the driver skips the seam §4.5 weaves between
	/// the elements it hands over, the same two reads the in-memory engine makes.
	/// </summary>
	[Fact]
	public void A_spaced_collection_streams_with_its_seams()
	{
		const string spaced = """
			[DotGram.Gram("trivia = ' '*\nEntry : @Item = name: ['a'..'z']+ & ';' => @(new Line(name))\nFeed : @Item[] = Entry* recover ';' & eof\nparse Feed")]
			public partial class SpacedStream { }
			""" + Shapes;

		// Names of single characters, spaced on purpose, which GRAM4043 tells.
		var assembly = Build(spaced, permittedWarning: "GRAM4043");
		var text     = " aa; bb;  cc; ";

		var whole = ((Array)assembly
			.GetType("SpacedStream")!
			.GetMethod("ParseFeed", [typeof(string)])!
			.Invoke(null, [text])!)
			.Cast<object>()
			.Select(static item => item.GetType().Name + Named(item));

		Assert.Equal(["Line:aa", "Line:bb", "Line:cc"], whole);
		Assert.Equal(whole, Read(assembly, "SpacedStream", "ParseFeed", new StringReader(text)));

		// A broken element is stepped over across a seam the same way.
		var torn = "aa; b1b; cc;";

		Assert.Equal(
			["Line:aa", "Line:cc"],
			Read(assembly, "SpacedStream", "ParseFeed", new StringReader(torn)));

		// And far more elements than the window holds, their seams skipped as it moves.
		var records = string.Concat(Enumerable.Repeat("aa; ", 4000));

		Assert.Equal(
			4000,
			Read(assembly, "SpacedStream", "ParseFeed", new StringReader(records)).Length);
	}

	[Fact]
	public void And_reads_more_records_than_the_window_holds()
	{
		// The claim streaming exists to make. Four thousand records is well past the 4096
		// characters the window starts at, so the buffer is reused many times over.
		var records = string.Concat(Enumerable.Repeat("aa\n", 4000));

		Assert.Equal(
			4002,
			Read(Build(Stream), "Streamed", "ParseFeed", new StringReader("H\n" + records + "T\n")).Length);
	}

	[Fact]
	public void A_broken_record_is_stepped_over_in_a_stream_too()
	{
		// The two overloads have to agree, and this is where they most easily would not:
		// over a string the repetition backtracks out of a bad element and the machine
		// steps over it, while in a stream the driver has to do the stepping itself.
		var assembly = Build(Stream);
		var text     = "H\naa\nb1b\ncc\nT\n";

		var whole = ((Array)assembly
			.GetType("Streamed")!
			.GetMethod("ParseFeed", [typeof(string)])!
			.Invoke(null, [text])!)
			.Cast<object>()
			.Select(static item => item.GetType().Name + Named(item));

		// Four and not five: there is no `=>` on the recovery, so the rejection is dropped
		// rather than taking its place in the sequence (§8.3).
		Assert.Equal(["Head", "Line:aa", "Line:cc", "Tail"], whole);

		Assert.Equal(whole, Read(assembly, "Streamed", "ParseFeed", new StringReader(text)));
	}

	[Fact]
	public void A_rejection_can_take_its_place_in_the_stream()
	{
		// §8.2's other form: with a `=>` the rejection is an element of the sequence, and
		// in a stream it arrives between the records it sat between.
		var assembly = Build(Stream.Replace(
			"Row* recover eol",
			"Row* recover eol => @(new Bad(parserLine, parserText))",
			StringComparison.Ordinal)
			.Replace(
				"public sealed class Tail : Item { }",
				"public sealed class Tail : Item { }\n" +
				"public sealed class Bad : Item\n" +
				"{\n" +
				"	public Bad(int line, string text) { Line = line; Text = text; }\n" +
				"	public int Line { get; }\n" +
				"	public string Text { get; }\n" +
				"}",
				StringComparison.Ordinal));

		var read = (System.Collections.IEnumerable)assembly
			.GetType("Streamed")!
			.GetMethod("ParseFeed", [typeof(TextReader)])!
			.Invoke(null, [new StringReader("H\naa\nb1b\ncc\nT\n")])!;

		var bad = read.Cast<object>().Single(static item => item.GetType().Name == "Bad");

		// The line is counted from the start of the file, not from the start of the window
		// — the third line, which is where a person would open it.
		Assert.Equal(3, bad.GetType().GetProperty("Line")!.GetValue(bad));

		// Without the terminator: `eol` separates the elements and is not part of one, so
		// the rejected extent stops where the synchronization point begins (§8.2).
		Assert.Equal("b1b", bad.GetType().GetProperty("Text")!.GetValue(bad));
	}

	[Fact]
	public void And_is_placed_by_a_line_number_that_survives_the_window_moving()
	{
		// The defect this is here for: a line number counted inside the buffer restarts
		// every time the buffer moves, so a bad record deep in a large feed would be
		// reported near the top of the file. Two thousand records is well past the 4096
		// characters the window starts at.
		var assembly = Build(Stream.Replace(
			"Row* recover eol",
			"Row* recover eol => @(new Bad(parserLine, parserText))",
			StringComparison.Ordinal)
			.Replace(
				"public sealed class Tail : Item { }",
				"public sealed class Tail : Item { }\n" +
				"public sealed class Bad : Item\n" +
				"{\n" +
				"	public Bad(int line, string text) { Line = line; Text = text; }\n" +
				"	public int Line { get; }\n" +
				"	public string Text { get; }\n" +
				"}",
				StringComparison.Ordinal));

		var text = "H\n" + string.Concat(Enumerable.Repeat("aa\n", 2000)) + "b1b\ncc\nT\n";

		var read = (System.Collections.IEnumerable)assembly
			.GetType("Streamed")!
			.GetMethod("ParseFeed", [typeof(TextReader)])!
			.Invoke(null, [new StringReader(text)])!;

		var bad = read.Cast<object>().Single(static item => item.GetType().Name == "Bad");

		// One header plus two thousand records, so the bad line is 2002.
		Assert.Equal(2002, bad.GetType().GetProperty("Line")!.GetValue(bad));
	}

	[Fact]
	public void A_repetition_that_cannot_tell_its_own_end_is_reported()
	{
		// The grammar that started this: `Trailer` reads as a `Row` too, so where the
		// repetition ends is decided by backtracking rather than by the grammar. It parses,
		// and the author never learns their rule had two readings.
		var run = RunGenerator(Stream.Replace(
			"Trailer : @Item = 'T' & eol",
			"Trailer : @Item = 't' & eol",
			StringComparison.Ordinal));

		var told = Assert.Single(run.Diagnostics.Where(d => d.Id == "GRAM5002"));

		Assert.Contains("backtracking", told.GetMessage(), StringComparison.Ordinal);
		Assert.Equal(DiagnosticSeverity.Info, told.Severity);
	}

	[Fact]
	public void And_one_that_can_is_not()
	{
		// `T` is not a lowercase letter, so the repetition stops at the trailer because the
		// grammar says so and not because the engine tried both ways.
		Assert.Empty(RunGenerator(Stream).Diagnostics.Where(d => d.Id == "GRAM5002"));
	}

	[Fact]
	public void And_a_grammar_that_leans_on_backtracking_is_left_alone()
	{
		// `'a'+ & 'a'` is the same overlap and is perfectly good .Gram: §11 makes
		// backtracking total and a rule is entitled to lean on it. What makes the case
		// above different is that the rule asks to be read in parts, and a part handed over
		// cannot be taken back.
		Assert.Empty(
			RunGenerator("""
				[DotGram.Gram("Start = 'a'+ & 'a'\nparse Start")]
				public partial class Leaning { }
				""").Diagnostics);
	}

	[Fact]
	public void An_unambiguous_grammar_needs_no_mark_to_be_streamed()
	{
		// What the mark is for is surviving a bad record, not permitting a stream. Where
		// the grammar itself says where the repetition ends, nothing has to commit it: no
		// element handed over would ever have been wanted back.
		var assembly = Build(Stream.Replace(" recover eol", "", StringComparison.Ordinal));

		Assert.Equal(
			["Head", "Line:aa", "Line:bb", "Tail"],
			Read(assembly, "Streamed", "ParseFeed", new StringReader("H\naa\nbb\nT\n")));
	}

	[Fact]
	public void But_one_whose_repetition_has_no_end_of_its_own_does()
	{
		// `t` reads as a record too, so where the repetition stops is settled by
		// backtracking — and a stream has nothing to backtrack with.
		var ambiguous = Stream
			.Replace(" recover eol", "", StringComparison.Ordinal)
			.Replace("Trailer : @Item = 'T' & eol", "Trailer : @Item = 't' & eol", StringComparison.Ordinal);

		var told = Assert.Single(RunGenerator(ambiguous).Diagnostics.Where(d => d.Id == "GRAM5001"));

		Assert.Contains("settled by backtracking", told.GetMessage(), StringComparison.Ordinal);
		Assert.Contains("recover",                 told.GetMessage(), StringComparison.Ordinal);
	}

	[Fact]
	public void And_the_mark_settles_it_where_the_grammar_does_not()
	{
		// The same ambiguous grammar with the repetition marked. The continuation gets first
		// refusal at each boundary, so where it ends is decided before another Row is tried.
		var marked = Stream.Replace(
			"Trailer : @Item = 'T' & eol",
			"Trailer : @Item = 't' & eol",
			StringComparison.Ordinal);

		var run = RunGenerator(marked);

		Assert.Empty(run.Diagnostics.Where(d => d.Id == "GRAM5001"));
		Assert.NotEmpty(run.Diagnostics.Where(d => d.Id == "GRAM5002"));

		Assert.Equal(
			["Head", "Line:aa", "Tail"],
			Read(Build(marked), "Streamed", "ParseFeed", new StringReader("H\naa\nt\n")));
	}

	[Fact]
	public void A_stream_tries_the_whole_continuation_before_another_row()
	{
		var grammar = Stream
			.Replace("& Trailer & eof", "& Trailer & \\\"END\\\" & eol & eof", StringComparison.Ordinal)
			.Replace("Trailer : @Item = 'T' & eol", "Trailer : @Item = 't' & eol", StringComparison.Ordinal);
		var assembly = Build(grammar);
		var text = "H\nt\nt\nEND\n";

		Assert.Equal(
			["Head", "Line:t", "Tail"],
			Read(assembly, "Streamed", "ParseFeed", new StringReader(text)));
		Assert.Equal(
			["Head", "Line:t", "Tail"],
			Read(assembly, "Streamed", "ParseFeed", text));
	}

	[Fact]
	public void And_a_grammar_that_never_asked_for_one_is_told_nothing()
	{
		// A result that comes in parts is what says the author had a stream in mind, and
		// this one does not declare one. Most grammars are not feeds; telling every one of
		// them what it did not get would be noise on every build.
		var run = RunGenerator("""
			[DotGram.Gram("Feed = rows: Row* recover eol\nRow = name: ['a'..'z']+ & eol\nparse Feed")]
			public partial class NotASequence { }
			""");

		Assert.Empty(run.Diagnostics.Where(d => d.Id == "GRAM5001"));
	}

	[Fact]
	public void An_exception_out_of_a_factory_leaves_the_parse()
	{
		// §8.2 decided this rather than left it: catching would mean catching `Exception`,
		// there being no type that tells "this record's quantity is not a number" from
		// `NullReferenceException`, and a parser that reports a bug in the author's own C#
		// as "row 400 was malformed" is worse than one that stops. A conversion that can
		// fail says so by its shape instead (§8.1) — that is the difference between a
		// rejection and a defect, and this is the test that the defect still gets out.
		var parse = Build("""
			[DotGram.Gram("Row = name: ['a'..'z']+ & eol\nFeed = rows: Row* recover eol => @Boom(parserText) & eof\nparse Feed")]
			public partial class BoomingFeed
			{
				static Row Boom(string parserText) =>
					throw new System.InvalidOperationException("a defect, not a rejection");
			}
			""")
			.GetType("BoomingFeed")!
			.GetMethod("ParseFeed", [typeof(string)])!;

		// The middle line begins a Row and breaks inside one, which is what recovery is
		// for — a line that never began one would simply end the repetition (§8.2).
		var thrown = Assert.Throws<TargetInvocationException>(
			() => parse.Invoke(null, ["aa\nb1b\ncc\n"]));

		Assert.IsType<InvalidOperationException>(thrown.InnerException);
		Assert.Equal("a defect, not a rejection", thrown.InnerException!.Message);
	}

	[Fact]
	public void Generated_code_carries_no_value_refusal_state()
	{
		var source = GetGeneratedSource(
			RunGenerator("""
				[DotGram.Gram("Row = name: ['a'..'z']+ & eol\nFeed = rows: Row* recover eol => @(parserText) & eof\nparse Feed")]
				public partial class PlainFeed { }
				"""),
			"PlainFeed.g.cs");

		Assert.DoesNotContain("Refused", source, StringComparison.Ordinal);

		// How far a bad element got is kept by the reader that reads this feed on the failure,
		// reset where each element begins (Machine.Reader.cs, EmitRecovering) — not a refusal's.
		Assert.Contains("failure.Reach = p;", source, StringComparison.Ordinal);
	}

	// ── Captures matched to a constructor (§7.3) ─────────────────────────────────

	[Fact]
	public void A_declared_type_can_be_built_from_its_constructor()
	{
		// §7.3's first way of filling a result in, and the one that needs the host: which
		// constructors a type has is not something a grammar can see. No `=>` anywhere —
		// the captures are the arguments, matched by name.
		var built = Build("""
			public sealed class Row(string name, string amount)
			{
				public string Name   { get; } = name;
				public string Amount { get; } = amount;
			}

			[DotGram.Gram("Row : @Row = name: ['a'..'z']+ & ',' & amount: ['0'..'9']+\nparse Row")]
			public partial class Rows;
			""")
			.GetType("Rows")!
			.GetMethod("ParseRow", [typeof(string)])!
			.Invoke(null, ["ab,12"])!;

		Assert.Equal("ab", built.GetType().GetProperty("Name")!.GetValue(built));
		Assert.Equal("12", built.GetType().GetProperty("Amount")!.GetValue(built));
	}

	[Fact]
	public void The_match_is_by_name_and_ignores_case()
	{
		// The mechanical transform §7.3 describes: the capture `symbol` fits the parameter
		// `symbol` and the property `Symbol`. A constructor written the way records write
		// theirs takes captures written the way grammars write theirs.
		var built = Build("""
			public sealed class Pair(string left, string right)
			{
				public string Left  { get; } = left;
				public string Right { get; } = right;
			}

			[DotGram.Gram("Pair : @Pair = Left: ['a'..'z']+ & '-' & Right: ['a'..'z']+\nparse Pair")]
			public partial class Pairs;
			""")
			.GetType("Pairs")!
			.GetMethod("ParsePair", [typeof(string)])!
			.Invoke(null, ["ab-cd"])!;

		Assert.Equal("ab", built.GetType().GetProperty("Left")!.GetValue(built));
	}

	[Fact]
	public void A_rule_that_says_how_to_build_its_value_still_says_it()
	{
		// The constructor match is what happens when the grammar left it unsaid. Writing
		// `=> @(new Row(...))` by hand goes on meaning exactly that — here with the
		// arguments swapped, which a match by name would never produce, so the assertion
		// can tell the two apart.
		var built = Build("""
			public sealed class Swapped(string name, string amount)
			{
				public string Name   { get; } = name;
				public string Amount { get; } = amount;
			}

			[DotGram.Gram("Row : @Swapped = name: ['a'..'z']+ & ',' & amount: ['0'..'9']+ => @(new Swapped(amount, name))\nparse Row")]
			public partial class Handwritten;
			""")
			.GetType("Handwritten")!
			.GetMethod("ParseRow", [typeof(string)])!
			.Invoke(null, ["ab,12"])!;

		Assert.Equal("12", built.GetType().GetProperty("Name")!.GetValue(built));
		Assert.Equal("ab", built.GetType().GetProperty("Amount")!.GetValue(built));
	}

	[Fact]
	public void A_type_beside_the_grammar_is_found_by_its_short_name()
	{
		// `@Method` beside a grammar has always meant the host's own method. `@Row` beside
		// it meant a top-level `Row`, and a type nested in the host — which is where a type
		// written for one grammar belongs — could not be named at all without writing out
		// the chain the author never writes anywhere else.
		var built = Build("""
			[DotGram.Gram("Row : @Line = name: ['a'..'z']+ & ',' & amount: ['0'..'9']+\nparse Row")]
			public partial class Nested
			{
				public sealed class Line(string name, string amount)
				{
					public string Name   { get; } = name;
					public string Amount { get; } = amount;
				}
			}
			""")
			.GetType("Nested")!
			.GetMethod("ParseRow", [typeof(string)])!
			.Invoke(null, ["ab,12"])!;

		Assert.Equal("ab", built.GetType().GetProperty("Name")!.GetValue(built));
		Assert.Equal("12", built.GetType().GetProperty("Amount")!.GetValue(built));
	}

	[Fact]
	public void And_the_nearer_one_wins_the_way_it_does_in_C_sharp()
	{
		// Both exist. C# inside the host class binds the short name to the nested type, and
		// the generated code *is* inside the host class — so resolving to the outer one
		// would check the constructors of a type other than the one that gets called, and
		// the mismatch would surface as a C# error in a file the author did not write.
		var built = Build("""
			public sealed class Line(string name, string amount)
			{
				public string Name   { get; } = name;
				public string Amount { get; } = amount;
				public string Which  { get; } = "outer";
			}

			[DotGram.Gram("Row : @Line = name: ['a'..'z']+ & ',' & amount: ['0'..'9']+\nparse Row")]
			public partial class Shadowing
			{
				public sealed class Line(string name, string amount)
				{
					public string Name   { get; } = name;
					public string Amount { get; } = amount;
					public string Which  { get; } = "nested";
				}
			}
			""")
			.GetType("Shadowing")!
			.GetMethod("ParseRow", [typeof(string)])!
			.Invoke(null, ["ab,12"])!;

		Assert.Equal("nested", built.GetType().GetProperty("Which")!.GetValue(built));
	}

	[Fact]
	public void Half_an_answer_is_refused_and_says_which_half()
	{
		// One alternative builds and the other does not. §7.3's constructor is matched
		// against the rule rather than against an alternative — the captures that fill it
		// are the rule's — so a rule that has begun answering has to finish. Refused rather
		// than completed for it: a `=>` on one alternative and not the next is as likely to
		// be an omission as an intention, and the silent version of that guess builds the
		// wrong value.
		var diagnostic = Assert.Single(
			RunGenerator(
				"public sealed class Two(string a, string b)\n" +
				"{\n" +
				"	public string A { get; } = a;\n" +
				"	public string B { get; } = b;\n" +
				"}\n" +
				"[DotGram.Gram(\"R : @Two = a: ['a'..'z']+ & b: ['0'..'9']+ => @(new Two(a, b))" +
				"\\n | a: ['A'..'Z']+ & b: ['0'..'9']+\\nparse R\")]\n" +
				"public partial class Mixed;")
				.Diagnostics
				.Where(d => d.Id == "GRAM4008"));

		Assert.Contains("on 1 of its 2 alternatives", diagnostic.GetMessage(), StringComparison.Ordinal);
	}

	[Fact]
	public void A_type_with_no_constructor_to_fill_is_written_into_instead()
	{
		// §7.3's second way, reached when the first cannot answer: the value is made and
		// its properties written from the captures. `required` is what makes this a
		// definite answer rather than a guess — the type says which of them it insists on.
		var built = Build("""
			public sealed class Entry
			{
				public required string Name   { get; init; }
				public required string Amount { get; init; }
				public          string Note   { get; init; } = "";
			}

			[DotGram.Gram("Row : @Entry = name: ['a'..'z']+ & ',' & amount: ['0'..'9']+\nparse Row")]
			public partial class Entries;
			""")
			.GetType("Entries")!
			.GetMethod("ParseRow", [typeof(string)])!
			.Invoke(null, ["ab,12"])!;

		Assert.Equal("ab", built.GetType().GetProperty("Name")!.GetValue(built));
		Assert.Equal("12", built.GetType().GetProperty("Amount")!.GetValue(built));

		// Not covered, not required, and so not written: it keeps the default the type gave it.
		Assert.Equal("", built.GetType().GetProperty("Note")!.GetValue(built));
	}

	[Fact]
	public void A_required_property_the_captures_cannot_fill_is_not_a_way_to_build_it()
	{
		// The type insists on `Amount` and the rule captures no such thing, so writing into
		// it would not compile. Reported as unbuilt rather than emitted and left to fail in
		// the consumer's build.
		var diagnostic = Assert.Single(
			RunGenerator("""
				public sealed class Insisting
				{
					public required string Name   { get; init; }
					public required string Amount { get; init; }
				}

				[DotGram.Gram("Row : @Insisting = name: ['a'..'z']+\nparse Row")]
				public partial class Short;
				""")
				.Diagnostics
				.Where(d => d.Id == "GRAM4008"));

		Assert.Contains("does not say how to build it", diagnostic.GetMessage(), StringComparison.Ordinal);
	}

	[Fact]
	public void A_constructor_is_preferred_to_writing_into_the_value()
	{
		// §7.3 lists the constructor first, and the difference is visible: the constructor
		// here records that it ran.
		var built = Build("""
			public sealed class Either
			{
				public Either() { }

				public Either(string name) { Name = name; How = "constructor"; }

				public string Name { get; init; } = "";
				public string How  { get; init; } = "initializer";
			}

			[DotGram.Gram("Row : @Either = name: ['a'..'z']+\nparse Row")]
			public partial class Preferred;
			""")
			.GetType("Preferred")!
			.GetMethod("ParseRow", [typeof(string)])!
			.Invoke(null, ["ab"])!;

		Assert.Equal("constructor", built.GetType().GetProperty("How")!.GetValue(built));
	}

	[Fact]
	public void A_type_no_constructor_of_which_the_captures_cover_is_reported()
	{
		// Turned down rather than half-built. The message names what was matched against,
		// because "declares a type and does not say how to build it" is true of a rule
		// whose captures very nearly fit and does not say which one is missing.
		var diagnostic = Assert.Single(
			RunGenerator("""
				public sealed class Priced(string name, int amount)
				{
					public string Name   { get; } = name;
					public int    Amount { get; } = amount;
				}

				[DotGram.Gram("Row : @Priced = name: ['a'..'z']+\nparse Row")]
				public partial class Missing;
				""")
				.Diagnostics
				.Where(d => d.Id == "GRAM4008"));

		Assert.Contains("No constructor of", diagnostic.GetMessage(), StringComparison.Ordinal);
	}

	// ── C# names belong to the consumer's compiler ───────────────────────────────

	[Fact]
	public void A_missing_transformation_is_emitted_and_reported_by_C_sharp()
	{
		RunGenerator(
			"[DotGram.Gram(\"Start : @int = digits: ['0'..'9']+ => @Tini(digits)\\nparse Start\")]\n" +
			"public partial class Misspelled { static int Tiny(string digits) => digits.Length; }",
			out var output);

		var error = Assert.Single(output
			.GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

		Assert.Equal("CS0103", error.Id);
		Assert.Contains("Tini", error.GetMessage(), StringComparison.Ordinal);
	}

	[Fact]
	public void A_missing_guard_is_emitted_and_reported_by_C_sharp()
	{
		RunGenerator(
			"[DotGram.Gram(\"Start = digits: ['0'..'9']+ & when @Fit(digits)\\nparse Start\")]\n" +
			"public partial class Misspelled { static bool Fits(string digits) => true; }",
			out var output);

		var errors = output
			.GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
			.ToArray();

		Assert.NotEmpty(errors);
		Assert.All(errors, error =>
		{
			Assert.Equal("CS0103", error.Id);
			Assert.Contains("Fit", error.GetMessage(), StringComparison.Ordinal);
		});
	}

	/// <summary>A bare recognizer that is not there is said about the grammar (GRAM4025).</summary>
	/// <remarks>
	/// It was left to C#, which said `CS0103` about a call in a generated file, at a line of it
	/// nobody wrote. The grammar names the method, so the grammar is where it is said.
	/// </remarks>
	[Fact]
	public void A_missing_bare_recognizer_is_reported_about_the_grammar()
	{
		var run = RunGenerator(
			"[DotGram.Gram(\"Start = @Unknown & eol\\nparse Start\")]\n" +
			"public partial class Bare;");

		var said = Assert.Single(run.Diagnostics, static one => one.Id == GrammarNormalizer.UnresolvedExternal);

		Assert.Equal(DiagnosticSeverity.Error, said.Severity);
		Assert.Contains("'@Unknown' names no method", said.GetMessage(), StringComparison.Ordinal);
	}

	/// <summary>
	/// A capture may be called anything the grammar can spell, and the grammar has no
	/// reserved words — so a capture named <c>using</c> is a parameter named <c>@using</c>,
	/// and the <c>=&gt;</c> names it the way C# names such a parameter (§3.5).
	/// </summary>
	/// <remarks>
	/// The escape has been emitted since captures became parameters; what this holds is that
	/// it still is, and that the two sides agree — the grammar's own spelling on the left of
	/// the colon, C#'s inside the braces.
	/// </remarks>
	[Fact]
	public void A_capture_may_be_named_for_a_word_csharp_has_taken()
	{
		var built = Build(""""
			using DotGram;

			[Gram("""
				Start : @string = using: ['a'..'z']+ & '/' & checked: ['0'..'9']+
					=> @(@using + "|" + @checked)
				parse Start
				""")]
			public static partial class Taken;
			"""");

		var parse = built.GetType("Taken")!.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal("ab|12", parse.Invoke(null, ["ab/12"]));
	}

	/// <summary>
	/// Prefix tables are the generator's own choice, made for every reading: nothing in the
	/// attribute turns them off (Q3, docs/internal/design/architecture-decisions.md).
	/// </summary>
	[Fact]
	public void Prefix_tables_are_built_for_every_reading_and_are_not_an_option()
	{
		var built = Build(""""
			using DotGram;
			[Gram("""
				Start : @int = "1=" & 'X'+ => @(1)
					| "10=" & 'X'+ => @(10)
					| "198=" & 'X'+ => @(198)
					| "900=" & 'X'+ => @(900)
				parse Start
				""")]
			[GramParserVariant("Inherited")]
			public static partial class PrefixDefaults { }
			"""");

		foreach (var name in new[] { "PrefixDefaults", "PrefixDefaults+Inherited" })
		{
			var type = built.GetType(name)!;
			Assert.Contains(type.GetFields(BindingFlags.NonPublic | BindingFlags.Static),
				field => field.Name.StartsWith("PrefixNext", StringComparison.Ordinal));
			Assert.Equal(198, type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["198=XX"]));
		}

		Assert.Null(built.GetType("DotGram.GramParserVariantAttribute")!.GetProperty("PrefixTables"));
	}

	// ── Two readings of one grammar ─────────────────────────────────────────

	/// <summary>
	/// A class carries one grammar and may read it several ways; each further reading is a
	/// compilation of its own in a class of its own, and takes from <c>[Gram]</c> whatever
	/// its <c>[GramParserVariant]</c> does not say — which is how one host offers the same grammar
	/// compiled two ways.
	/// </summary>
	[Fact]
	public void A_second_reading_of_a_grammar_is_compiled_into_a_class_of_its_own()
	{
		// The grammar hands a span to a method of the host, which is what says the span is
		// the host's type and not one per compilation: two of them would not be the same
		// type, and one of the readings would not compile.
		const string source = """"
			using DotGram;

			[Gram("""
				Start : @string = t: ['a'..'z']+ => @(Seen(t, parserSpan))
				parse Start
				""")]
			[GramParserVariant("Immediate", Carrier = GramCarrier.Immediate)]
			public static partial class Both
			{
				internal static string Seen(string t, SourceSpan at) => t + "@" + at.Length;
			}
			"""";

		var built = Build(source);

		var tape      = built.GetType("Both")!.GetMethod("ParseStart", [typeof(string)])!;
		var immediate = built.GetType("Both+Immediate")!.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal("abc@3", tape.Invoke(null, ["abc"]));
		Assert.Equal("abc@3", immediate.Invoke(null, ["abc"]));
	}

	/// <summary>A reading's nested class the host declares itself is as visible as the host says.</summary>
	/// <remarks>
	/// Written by the generator it is public, as it always was — a nested class would
	/// otherwise be private. Declared by the author, the generated part names no accessibility
	/// and the author's decides.
	/// </remarks>
	[Fact]
	public void A_reading_the_host_declares_is_as_visible_as_it_says()
	{
		const string source = """"
			using DotGram;

			[Gram("""
				Start = ['a'..'z']+
				parse Start
				""")]
			[GramParserVariant("Immediate", Carrier = GramCarrier.Immediate)]
			// Not `Hidden`: this assembly is loaded into the test process, the expression
			// language looks names up in every loaded assembly, and its tests name a `Hidden`
			// of their own — which of the two a run found depended on which test ran first.
			public static partial class HiddenReading
			{
				internal static partial class Immediate
				{
				}
			}

			[Gram("""
				Start = ['a'..'z']+
				parse Start
				""")]
			[GramParserVariant("Immediate", Carrier = GramCarrier.Immediate)]
			public static partial class Shown
			{
			}
			"""";

		// Neither grammar builds anything, so there is nothing for a carrier to carry, and
		// GRAM5007 says the one asked for is not there — which is not what this test asks.
		var built = Build(source, permittedWarning: "GRAM5007");

		var hidden = built.GetType("HiddenReading+Immediate")!;
		var shown  = built.GetType("Shown+Immediate")!;

		Assert.True(hidden.IsNestedAssembly);
		Assert.True(shown.IsNestedPublic);
		Assert.Equal("abc", hidden.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, ["abc"]));
	}

	/// <summary>
	/// Two readings cannot share one scope, and are told so rather than colliding. A second
	/// <c>[Gram]</c> is no longer how a second reading is asked for — the attribute is one
	/// per class, which C# refuses on its own — so the case left is a <c>[GramParserVariant]</c>
	/// that says no <c>Suffix</c> and so wants the class itself, which the <c>[Gram]</c>
	/// already has.
	/// </summary>
	[Fact]
	public void Two_readings_wanting_one_scope_are_refused()
	{
		var run = RunGenerator(
			""""
			using DotGram;

			[Gram("""
				Start = 'a'+
				parse Start
				""", Name = "Same")]
			[GramParserVariant("Same", Carrier = GramCarrier.Deferred)]
			public static partial class Crowded;
			"""");

		var refusal = Assert.Single(run.Diagnostics.Where(static one => one.Id == "GRAM0006"));

		Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
		Assert.Contains("Crowded", refusal.GetMessage(), StringComparison.Ordinal);
	}

	/// <summary>A further reading always names its class: an empty name, or one no class can have, is refused.</summary>
	[Theory]
	[InlineData("\"\"")]
	[InlineData("null")]
	[InlineData("\"Not one\"")]
	[InlineData("\"bad-name\", UsePerCallLocations = true, LocationType = typeof(ILoc)")]
	[InlineData("\"\", UsePerCallLocations = true, LocationType = typeof(ILoc)")]
	[InlineData("\"class\", UsePerCallLocations = true, LocationType = typeof(ILoc)")]
	[InlineData("\"null\"")]
	public void A_variant_must_name_its_class(string name)
	{
		var run = RunGenerator(
			"public interface ILoc { void Locate(int at, int length, int gapStart); }\n" +
			"[DotGram.Gram(\"Start = 'a'+\\nparse Start\")]\n" +
			"[DotGram.GramParserVariant(" + name + ", Carrier = DotGram.GramCarrier.Deferred)]\n" +
			"public static partial class Unnamed;");

		var refusal = Assert.Single(run.Diagnostics.Where(static one => one.Id == "GRAM0007"));

		Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
		Assert.Contains("Unnamed", refusal.GetMessage(), StringComparison.Ordinal);
		Assert.DoesNotContain(run.Diagnostics, static one => one.Id == "GRAM0006");
	}

	/// <summary>A grammar is included by being named, and it may be named more than once.</summary>
	[Fact]
	public void A_grammar_is_included_by_being_named()
	{
		var run = RunGenerator(
			""""
			using DotGram;

			[Gram("""
				Digit = ['0'..'9']
				parse Digit
				""")]
			public static partial class Numbers;

			[Gram("""
				Letter = ['a'..'z']
				parse Letter
				""")]
			public static partial class Letters;

			[GramInclude(typeof(Numbers), Alias = "N")]
			[GramInclude(typeof(Letters), Alias = "L")]
			[Gram("""
				using N;
				using L;

				Word = (N.Digit | L.Letter)+
				parse Word
				""")]
			public static partial class Both;
			"""");

		Assert.Empty(run.Diagnostics.Where(static one => one.Severity == DiagnosticSeverity.Error));
		// And the two included grammars really are in there, each under the name this one
		// gave it rather than its own.
		var written = string.Concat(run.Results
			.SelectMany(static one => one.GeneratedSources)
			.Select(static one => one.SourceText.ToString()));

		Assert.Contains("ParseWord", written, StringComparison.Ordinal);
	}

	/// <summary>
	/// And two of them under one name are refused, because a namespace is what keeps two
	/// grammars' rules apart.
	/// </summary>
	[Fact]
	public void Two_grammars_included_under_one_name_are_refused()
	{
		var run = RunGenerator(
			""""
			using DotGram;

			[Gram("""
				Digit = ['0'..'9']
				parse Digit
				""")]
			public static partial class Numbers;

			[Gram("""
				Letter = ['a'..'z']
				parse Letter
				""")]
			public static partial class Letters;

			[GramInclude(typeof(Numbers), Alias = "Same")]
			[GramInclude(typeof(Letters), Alias = "Same")]
			[Gram("""
				Word = 'x'
				parse Word
				""")]
			public static partial class Crowded;
			"""");

		var refusal = Assert.Single(run.Diagnostics.Where(static one => one.Id == "GRAM0008"));

		Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
		Assert.Contains("Same", refusal.GetMessage(), StringComparison.Ordinal);
	}

	// ── A lexer's table and the consumer's language version ─────────────────────

	/// <summary>
	/// Several large lexical grammars in one assembly put their tables in its image, not in
	/// its heap of user strings.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A lexer's transition table is written as a UTF-8 literal where the consumer's C# is 11
	/// or later, and as an array initializer below it. An ordinary string literal would have
	/// been one token as well, but it goes into the heap of user strings, which holds sixteen
	/// megabytes for the whole assembly, every literal of the consumer's beside ours; a few
	/// grammars the size of T-SQL's would have filled it, and the assembly would not compile
	/// (CS8103) where the arrays did. A UTF-8 literal is data in the image, as the array is.
	/// </para>
	/// <para>
	/// So the heap of user strings is the same size whichever form the tables take, and the
	/// parsers read the same either way.
	/// </para>
	/// <para>
	/// But for one thing, stated here: the numbers the sets a refusal names are written in
	/// (<c>ExpectedSet_DotGram</c>) are a UTF-8 literal from C# 11 and an ordinary string
	/// below it, where an array would cost the compiler what the lexer's table did. Below C# 11
	/// the heap holds those strings, and nothing else, more.
	/// </para>
	/// </remarks>
	[Fact]
	public void Several_lexical_grammars_keep_their_tables_out_of_the_heap_of_user_strings()
	{
		var hosts = new StringBuilder();

		for (var grammar = 0; grammar < 4; grammar++)
			hosts.Append(LexicalHost(grammar, 300));

		var latest = BuiltAt(LanguageVersion.Preview, hosts.ToString());
		var floor  = BuiltAt(LanguageVersion.CSharp8, hosts.ToString());

		// Each lexer's table is a UTF-8 literal at the one and an array at the other, or the
		// comparison below is between two of the same thing.
		Assert.Equal(4, latest.Sources.Count(static source => source.Contains("\"u8, ", StringComparison.Ordinal)));
		Assert.DoesNotContain(floor.Sources, static source => source.Contains("\"u8", StringComparison.Ordinal));

		var cells = latest.Sources.Sum(static source => Cells(source));

		Assert.True(cells > 4 * 10_000, $"{cells} cells: too few for the heap to show them.");

		// The sets' numbers: a UTF-8 literal in every class at the one, a string at the other,
		// and those strings are the whole of the difference, each once however many classes
		// spell it (the heap holds a string once, and is padded to four bytes).
		Assert.Equal(4, latest.Sources.Count(static source => source.Contains("\"u8;", StringComparison.Ordinal)));
		Assert.Equal(4, floor.Sources.Count(static source => Sets(source) is not null));

		var sets = floor.Sources.Select(static source => Sets(source)).OfType<string>().Distinct(StringComparer.Ordinal).Sum(static data => Heap(data));

		Assert.InRange(floor.UserStrings - latest.UserStrings, sets - 3, sets + 3);

		for (var grammar = 0; grammar < 4; grammar++)
		{
			var words = string.Join(" ", Keywords(grammar, 300).Where(static (_, at) => at % 37 == 0)) + " other";

			Assert.True(Parses(latest.Assembly, grammar, words), words);
			Assert.True(Parses(floor.Assembly, grammar, words), words);
			Assert.False(Parses(latest.Assembly, grammar, words + " 1"));
			Assert.False(Parses(floor.Assembly, grammar, words + " 1"));
		}

		static bool Parses(Assembly assembly, int grammar, string input)
		{
			var match = assembly.GetType($"Words{grammar}")!.GetMethod("TryParseProgram", [typeof(string)])!.Invoke(null, [input])!;

			return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!;
		}

		// The string the sets' numbers are written in, as the source spells it.
		static string? Sets(string source)
		{
			var data = System.Text.RegularExpressions.Regex.Match(source, @"var data = ""([^""]*)"";");

			return data.Success ? data.Groups[1].Value : null;
		}

		// What it takes in the heap of user strings: its length, then two bytes a character, then
		// one more.
		static int Heap(string spelled)
		{
			var length = System.Text.RegularExpressions.Regex.Replace(spelled, @"\\u[0-9A-F]{4}", "-").Length;
			var bytes  = length * 2 + 1;

			return bytes + (bytes < 0x80 ? 1 : bytes < 0x4000 ? 2 : 4);
		}

		// How many cells a table written as a UTF-8 literal holds: the count its decoder is
		// handed after the literal.
		static int Cells(string source)
		{
			// The cells' own table: the lexer's other tables are UTF-8 literals too, and
			// far smaller (a state's row, what it accepts).
			var from = source.IndexOf("_Cells = ", StringComparison.Ordinal);
			var at   = from < 0 ? -1 : source.IndexOf("\"u8, ", from, StringComparison.Ordinal);

			if (at < 0)
				return 0;

			at += 5;

			return int.Parse(source.Substring(at, source.IndexOf(')', at) - at), CultureInfo.InvariantCulture);
		}
	}

	/// <summary>
	/// A host class whose grammar is cut into a lexer and a syntax over its kinds, with
	/// <paramref name="count"/> keywords for the lexer's table to tell apart.
	/// </summary>
	static string LexicalHost(int grammar, int count)
	{
		var text = new StringBuilder()
			.Append("wordboundary = ['a'..'z']\n")
			.Append("trivia = { ' '* }\n")
			.Append("namespace Token\n{\n\ttrivia = none\n\tName = ['a'..'z']+\n}\n")
			.Append("Program = Word* & eof\n")
			.Append("Word = ")
			.Append(string.Join(" | ", Keywords(grammar, count).Select(static word => "\"" + word + "\"")))
			.Append(" | Token.Name\n")
			.Append("parse Program\n");

		return
			"[DotGram.Gram(@\"" + text.ToString().Replace("\"", "\"\"", StringComparison.Ordinal) + "\", Lexical = true)]\n" +
			$"public partial class Words{grammar} {{ }}\n";
	}

	/// <summary>Distinct words, and different ones for each grammar.</summary>
	static IEnumerable<string> Keywords(int grammar, int count)
	{
		for (var word = 0; word < count; word++)
		{
			var spelled = new StringBuilder().Append((char)('a' + grammar));

			for (var rest = (word + 1) * 7919 % 456_959 + 17_576; rest > 0; rest /= 26)
				spelled.Append((char)('a' + rest % 26));

			yield return spelled.Append('q').Append((char)('a' + word % 26)).Append((char)('a' + word / 26)).ToString();
		}
	}

	/// <summary>
	/// Runs the generator over <paramref name="source"/> at a language version, emits the
	/// assembly, and says what the generator wrote and how large the heap of user strings is.
	/// </summary>
	static (string[] Sources, int UserStrings, Assembly Assembly) BuiltAt(LanguageVersion version, string source)
	{
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(version);

		var compilation = CSharpCompilation.Create(
			$"DotGram.Tests.Heap.{version}",
			[CSharpSyntaxTree.ParseText(source, parseOptions, "Hosts.cs")],
			GetMetadataReferences(),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		var run = CSharpGeneratorDriver
			.Create([new GramGenerator().AsSourceGenerator()], parseOptions: parseOptions)
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken)
			.GetRunResult();

		Assert.Empty(run.Diagnostics.Where(static diagnostic => diagnostic.Severity != DiagnosticSeverity.Info));

		using var stream = new MemoryStream();

		var emitted = output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);

		Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));

		stream.Position = 0;

		int userStrings;

		using (var pe = new PEReader(stream, PEStreamOptions.LeaveOpen))
			userStrings = pe.GetMetadataReader().GetHeapSize(HeapIndex.UserString);

		return (
			[.. run.Results.SelectMany(static result => result.GeneratedSources)
				.Where(static generated => !IsSupport(generated.HintName))
				.Select(static generated => generated.SourceText.ToString())],
			userStrings,
			Assembly.Load(stream.ToArray()));
	}

	// ── Below the C# a parser is written in ─────────────────────────────────────────

	/// <summary>
	/// A project at C# 7.3 — the default for netstandard2.0 and .NET Framework — that has the
	/// generator without writing a <c>[Gram]</c>, as a library does when something it references
	/// carries the package: it gets the attributes, and they compile there.
	/// </summary>
	[Fact]
	public void A_project_below_C_sharp_8_without_a_grammar_builds_clean()
	{
		var (diagnostics, generated, errors) = BuiltBelowTheFloor("public class Plain { public int One; }");

		Assert.Empty(diagnostics);
		Assert.All(generated, static hint => Assert.True(IsSupport(hint), hint));
		Assert.Empty(errors);
	}

	/// <summary>
	/// And one that does write a <c>[Gram]</c> is told once, at the first, which version it needs —
	/// no parser, and none of the compiler errors a parser written above its version would raise.
	/// </summary>
	[Fact]
	public void A_grammar_below_C_sharp_8_is_one_error_at_the_first_host()
	{
		// A verbatim string and not a raw one, which is C# 11.
		var (diagnostics, generated, errors) = BuiltBelowTheFloor(
			"""
			using DotGram;

			[Gram(@"
				Start = 'a'+
				parse Start
				")]
			public partial class First { }

			[Gram(@"
				Start = 'b'+
				parse Start
				")]
			public partial class Second { }
			""");

		var only = Assert.Single(diagnostics);

		Assert.Equal("GRAM0010", only.Id);
		Assert.Equal(DiagnosticSeverity.Error, only.Severity);
		Assert.Equal(
			"The generated parser needs C# 8 or later; this project compiles C# 7.3. Set <LangVersion>8.0</LangVersion> or later.",
			only.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
		Assert.Equal(2, only.Location.GetLineSpan().StartLinePosition.Line);
		Assert.All(generated, static hint => Assert.True(IsSupport(hint), hint));
		Assert.Empty(errors);
	}

	/// <summary>The generator's diagnostics, the hints it wrote, and the errors and warnings of what it built, at C# 7.3.</summary>
	static (ImmutableArray<Diagnostic> Diagnostics, string[] Generated, Diagnostic[] Errors) BuiltBelowTheFloor(string source)
	{
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp7_3);

		var compilation = CSharpCompilation.Create(
			"DotGram.Tests.BelowTheFloor",
			[CSharpSyntaxTree.ParseText(source, parseOptions, "Hosts.cs")],
			GetMetadataReferences(),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		var run = CSharpGeneratorDriver
			.Create([new GramGenerator().AsSourceGenerator()], parseOptions: parseOptions)
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken)
			.GetRunResult();

		return (
			run.Diagnostics,
			[.. run.Results.SelectMany(static result => result.GeneratedSources).Select(static generated => generated.HintName)],
			[.. output.GetDiagnostics(TestContext.Current.CancellationToken)
				.Where(static diagnostic => diagnostic.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)]);
	}

	// ── Where a C# error lands (§7.6) ────────────────────────────────────────────

	[Fact]
	public void An_error_in_the_grammars_own_C_sharp_is_reported_in_the_authors_file()
	{
		// The point of the whole mechanism, asked of the thing that actually reports it.
		// `Missing` does not exist, so C# has something to say; without a `#line` it says
		// it inside a generated file the author did not write and is told not to edit.
		RunGenerator(
			""""
			using DotGram;

			[Gram("""
				Start : @int = digits: ['0'..'9']+ => @(Missing(digits))
				parse Start
				""")]
			public partial class Broken;
			"""",
			out var output);

		var error = Assert.Single(
			output
				.GetDiagnostics(TestContext.Current.CancellationToken)
				.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
				.ToArray());

		// The mapped span, which is the one every tool shows. The raw one still points into
		// the generated file, and the whole of a `#line` is the difference between the two.
		var at = error.Location.GetMappedLineSpan();

		Assert.Equal("GeneratorDriverTest.cs", at.Path);

		// The fourth line of the source above, 0-based here, and the column `Missing` is
		// written at — not the start of the line, and not the start of the expression,
		// which is where the `@` is.
		Assert.Equal(3,  at.StartLinePosition.Line);
		Assert.Equal(41, at.StartLinePosition.Character);

		Assert.Contains("Missing", error.GetMessage(), StringComparison.Ordinal);
	}

	/// <summary>And a line the grammar writes twice lands on the one it was written from.</summary>
	/// <remarks>
	/// An inline grammar has no file, so its lines are found by looking for them in the
	/// spelling of the literal (<c>InlineLineMap</c>). Looking for each from where the one
	/// before it was found is what makes a repeated line answerable: searching the whole
	/// spelling instead finds two and refuses, which cost the expression language eleven of
	/// its constructions their directive — <c>=&gt; @(ExpressionParser.Listed(first,
	/// rest))</c> is written there five times over.
	/// </remarks>
	[Fact]
	public void A_line_the_grammar_writes_twice_lands_where_it_was_written()
	{
		// Two rules constructing exactly alike, which is what a grammar of any size has.
		RunGenerator(
		""""
		using DotGram;

		[Gram("""
			One  : @int = d: ['0'..'9']+
			  => @(Missing(d))
			Two  : @int = d: ['0'..'9']+
			  => @(Missing(d))
			Start: @int = a: One & b: Two => @(a + b)
			parse Start
			""")]
		public partial class Twice;
		"""",
			out var output);

		// `Missing` does not exist, so both constructions are errors — and the two land on
		// the two lines that wrote them rather than both on the first or neither anywhere.
		var lines = output
			.GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
			.Select(static diagnostic => diagnostic.Location.GetMappedLineSpan())
			.Where(static at => at.Path == "GeneratorDriverTest.cs")
			.Select(static at => at.StartLinePosition.Line)
			.Distinct()
			.OrderBy(static one => one)
			.ToArray();

		Assert.Equal(new[] { 4, 6 }, lines);
	}

	/// <summary>
	/// A construction in a rule a <c>with</c> specializes is compiled once a reading, and every copy
	/// of an error in it lands on the line the grammar wrote it on.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A rebinding clones the call graph it reaches (§5.1), so a construction written once is
	/// emitted once for every reading that reaches it: here <c>More</c> is reached by the plain
	/// <c>parse</c> and by two specializations, and C# sees three copies of the same mistake. What
	/// is asserted is that each copy says where the author wrote it — the one line and the column
	/// of <c>Missing</c> — and not a line of a file the author never wrote; and how many copies
	/// there are, which is the number of readings, so that a change to how a specialization is
	/// emitted (shared rather than cloned, or cloned twice over) shows here as well as in the
	/// snapshot.
	/// </para>
	/// </remarks>
	[Fact]
	public void An_error_in_a_specialized_construction_lands_on_the_grammars_line_once_a_reading()
	{
		RunGenerator(
		""""
		using DotGram;

		[Gram("""
			Item  : @int = text: ['0'..'9']+ => @(int.Parse(text))
			Comma = ','
			More  : @int = Comma & value: Item => @(Missing(value))
			List  : @int = first: Item & rest: More* => @(first + rest.Length)
			parse List
			parse List with (Comma = ';') as ParseSemicolons
			parse List with (Comma = (',' | ';')) as ParseLoose
			""")]
		public partial class Specialized;
		"""",
			out var output);

		var errors = output
			.GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
			.ToArray();

		Assert.All(errors, static error => Assert.Contains("Missing", error.GetMessage(), StringComparison.Ordinal));

		var places = errors
			.Select(static error => error.Location.GetMappedLineSpan())
			.Select(static at => (at.Path, at.StartLinePosition.Line, at.StartLinePosition.Character))
			.ToArray();

		// The sixth line of the source above, 0-based here, at the column `Missing` is written at.
		Assert.All(places, static at => Assert.Equal(("GeneratorDriverTest.cs", 5, 41), at));
		Assert.Equal(3, places.Length);
	}

	/// <summary>
	/// A grammar's own C# that holds the character the output step reads as a mark is copied as
	/// written, and nothing in it is rewritten.
	/// </summary>
	/// <remarks>
	/// A <c>#line</c> into an attribute is written with a mark the output step fills in (D145),
	/// and the C# of a <c>=&gt;</c> is copied as the author wrote it. A verbatim string in it that
	/// spells a mark at the head of a line would be taken for one and the file broken; such a
	/// grammar is written without the <c>#line</c> into its literal instead.
	/// </remarks>
	[Fact]
	public void A_grammars_C_sharp_that_spells_a_mark_is_not_rewritten()
	{
		var parse = Build("""
			[DotGram.Gram("Start : @string = 'a' => @(@\"x\n#line \u00053\n\" + \"y\")\nparse Start")]
			public partial class Forged;
			""")
			.GetType("Forged")!
			.GetMethod("ParseStart", [typeof(string)])!;

		Assert.Equal("x\n#line \u00053\ny", parse.Invoke(null, ["a"]));
	}

	// ── What re-runs, and when ───────────────────────────────────────────────────

	/// <summary>
	/// The grammar a host claims, small enough that what is measured is the pipeline
	/// rather than the grammar.
	/// </summary>
	const string Claimed = """
		[DotGram.Gram("Start = 'a'+\nparse Start")]
		public static partial class Claimed { }
		""";

	[Fact]
	public void Editing_something_else_does_not_regenerate_the_parser()
	{
		// The claim an incremental generator exists to make. It is checked rather than
		// argued because the failure is invisible: a generator that regenerates everything
		// on every keystroke produces exactly the right code, just at the wrong time and
		// as often as the author can type.
		var run = AfterEditingAnUnrelatedFile(Claimed);

		// The middle stage re-runs — it holds the compilation and cannot not — and answers
		// the same, which is what stops everything below it.
		Cached(run, GramGenerator.AskedStage);
		Cached(run, GramGenerator.CompiledStage);

		Assert.All(
			run.Results.SelectMany(result => result.TrackedOutputSteps).SelectMany(step => step.Value),
			step => Assert.All(
				step.Outputs,
				output => Assert.True(
					output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged,
					$"Editing an unrelated file re-ran the output step ({output.Reason}).")));
	}

	[Fact]
	public void But_editing_the_grammar_does()
	{
		// The other half, and the one that keeps the first honest: "nothing re-ran" is also
		// what a generator that does nothing at all would report.
		var run = AfterEditingAnUnrelatedFile(Claimed, alsoEditTheGrammar: true);

		Assert.Contains(
			Runs(run, GramGenerator.CompiledStage),
			output => output.Reason is IncrementalStepRunReason.Modified or IncrementalStepRunReason.New);
	}

	[Theory]
	[InlineData("Start : @int = digits: ['0'..'9']+ => @int.Parse(digits)\nparse Start")]
	[InlineData("@using System.Globalization;\nStart : @decimal = d: ['0'..'9']+ => @(decimal.Parse(d, CultureInfo.InvariantCulture))\nparse Start")]
	[InlineData("Start = d: ['0'..'9'] & when @(d == \"1\")\nparse Start")]
	[InlineData("Start : @System.Text.StringBuilder = t: ['a'..'z']+ => @(new System.Text.StringBuilder(t))\nparse Start")]
	public void The_question_collector_foresees_what_binding_asks(string grammar)
	{
		// The one thing this design can get wrong. Questions are collected from the
		// grammar's syntax and answered before binding runs, so a question binding asks
		// that nobody foresaw is answered "no" without the host ever being consulted — a
		// wrong answer, not a slow one. The generator records those; here there must be
		// none, over grammars that reach C# every way the notation allows.
		var result = RunGenerator($"[DotGram.Gram(@\"{grammar.Replace("\"", "\"\"")}\")] public partial class Probe;");

		Assert.DoesNotContain(
			result.Diagnostics,
			diagnostic => diagnostic.Id == "CS8785" || diagnostic.Severity == DiagnosticSeverity.Error);
	}

	[Theory]
	[MemberData(nameof(RobustnessGrammars))]
	public void Grammar_input_never_crashes_the_generator(string name, string grammar)
	{
		var source =
			$"[DotGram.Gram(@\"{grammar.Replace("\"", "\"\"", StringComparison.Ordinal)}\")] " +
			$"public partial class Robust_{name};";
		var run = RunGenerator(source, out var output);

		Assert.All(run.Results, result => Assert.Null(result.Exception));

		var diagnostics = run.Diagnostics
			.Concat(output.GetDiagnostics(TestContext.Current.CancellationToken))
			.ToArray();

		Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id is "CS8785" or "AD0001" or "GRAM0001");

		var generatedParser = run.Results
			.SelectMany(result => result.GeneratedSources)
			.Any(source => !IsSupport(source.HintName));
		var reported = diagnostics.Any(diagnostic =>
			diagnostic.Id.StartsWith("GRAM", StringComparison.Ordinal) ||
			diagnostic.Id.StartsWith("CS", StringComparison.Ordinal));

		Assert.True(generatedParser || reported, $"Mutation '{name}' was silently ignored: {grammar}");
	}

	public static TheoryData<string, string> RobustnessGrammars => new()
	{
		{ "Baseline",        "Start = 'a' & Tail?\nTail = 'b'+\nparse Start" },
		{ "ElementSet",      "Start = [Tail]\nTail = ['a'..'z']\nparse Start" },
		{ "BadElementSet",   "Start = [Tail]\nTail = \"ab\"\nparse Start" },
		{ "CSharpElement",   "Start = [@IsLetter]+\nparse Start" },
		{ "CSharpReader",    "Start = @Read & eof\nparse Start" },
		{ "Capture",         "Start = head: 'a' & tail: Tail?\nTail = 'b'+\nparse Start" },
		{ "Optional",        "Start = ('a' & 'b')? & eof\nparse Start" },
		{ "Repeated",        "Start = ('a' | 'b')* & eof\nparse Start" },
		{ "Counted",         "Start = ('a' | 'b'){2} & eof\nparse Start" },
		{ "SequenceType",    "Start : @string[] = Item* & eof\nItem : @string = 'a'\nparse Start" },
		{ "InNamespace",     "namespace Inner { Start = Item+ }\nItem = 'a'\nparse Inner.Start" },
		{ "Guard",           "Start = value: ['a'..'z']+ & when @Accept(value)\nparse Start" },
		{ "Construction",    "Start : @int = digits: ['0'..'9']+ => @int.Parse(digits)\nparse Start" },
		{ "InlineCSharp",    "Start = ['a'..'z']+ & when @(parserText.Length < 4)\nparse Start" },
		{ "Parameterized",   "List(item) = item & (',' & item)*\nStart = List(Word)\nWord = ['a'..'z']+\nparse Start" },
		{ "Nested",          "Start = ((('a' | 'b') & ('c' | 'd'))+ | 'x') & eof\nparse Start" },
		{ "Lookahead",       "Start = ?!Keyword & Word\nKeyword = \"when\"\nWord = ['a'..'z']+\nparse Start" },
		{ "Recovery",        "Feed : @string[] = row: Row* recover eol & eof\nRow : @string = text: ['a'..'z']+ & eol => @(text)\nparse Feed" },
		{ "EmptyBody",       "Start =\nparse Start" },
		{ "BrokenSequence",  "Start = 'a' & & 'b'\nparse Start" },
		{ "BrokenSet",       "Start = ['a'..]\nparse Start" },
		{ "BrokenCount",     "Start = 'a'{x,}\nparse Start" },
		{ "BrokenNamespace", "namespace Inner { Start = 'a'\nparse Inner.Start" },
		{ "BrokenCSharp",    "Start = 'a' & when @(true\nparse Start" },
	};

	static void Cached(GeneratorDriverRunResult run, string stage)
	{
		var runs = Runs(run, stage);

		// Before the assertion, because `Assert.All` over nothing passes — and a stage
		// renamed or removed would report nothing rather than fail.
		Assert.True(runs.Length > 0, $"No stage named '{stage}' ran at all.");

		Assert.All(
			runs,
			output => Assert.True(
				output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged,
				$"Editing an unrelated file re-ran '{stage}' ({output.Reason}). Something it " +
				"depends on compares unequal across compilations."));
	}

	static ImmutableArray<(object Value, IncrementalStepRunReason Reason)> Runs(
		GeneratorDriverRunResult run, string stage)
	{
		return [
		.. run.Results
			.SelectMany(result => result.TrackedSteps.TryGetValue(stage, out var steps)
				? steps
				: [])
			.SelectMany(step => step.Outputs)
	];
	}

	/// <summary>
	/// Runs the generator twice over the same host, changing only a file that has nothing
	/// to do with any grammar, and reports how the output step of the second run was
	/// reached.
	/// </summary>
	/// <param name="alsoEditTheGrammar">
	/// Change the host's own grammar too, which must have the opposite effect.
	/// </param>
	static GeneratorDriverRunResult AfterEditingAnUnrelatedFile(
		string source,
		bool   alsoEditTheGrammar = false)
	{
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

		var host      = CSharpSyntaxTree.ParseText(source, parseOptions, "Host.cs");
		var unrelated = CSharpSyntaxTree.ParseText("class Unrelated { int One; }", parseOptions, "Other.cs");

		var compilation = CSharpCompilation.Create(
			"DotGram.Tests.Incremental",
			[host, unrelated],
			GetMetadataReferences(),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		var driver = (GeneratorDriver)CSharpGeneratorDriver.Create(
			[new GramGenerator().AsSourceGenerator()],
			parseOptions: parseOptions,
			driverOptions: new GeneratorDriverOptions(
				IncrementalGeneratorOutputKind.None,
				trackIncrementalGeneratorSteps: true));

		driver = driver.RunGenerators(compilation, TestContext.Current.CancellationToken);

		// One edit, in a file no grammar and no host has anything to do with.
		var edited = compilation.ReplaceSyntaxTree(
			unrelated,
			CSharpSyntaxTree.ParseText("class Unrelated { int One; int Two; }", parseOptions, "Other.cs"));

		if (alsoEditTheGrammar)
			edited = edited.ReplaceSyntaxTree(
				host,
				CSharpSyntaxTree.ParseText(
					source.Replace("Start = 'a'+", "Start = 'b'+", StringComparison.Ordinal),
					parseOptions,
					"Host.cs"));

		return driver.RunGenerators(edited, TestContext.Current.CancellationToken).GetRunResult();
	}

	/// <summary>
	/// <c>ExportGrammar</c> not set exports the grammar of a host that is public with every class
	/// around it, and of no other; set, it says so either way.
	/// </summary>
	[Theory]
	[InlineData("public partial class Host;", true)]
	[InlineData("partial class Host;", false)]
	[InlineData("static partial class Outer { public partial class Host; }", false)]
	[InlineData("public partial class Outer { public partial class Host; }", true)]
	[InlineData("public partial class Host;", false, "ExportGrammar = false")]
	[InlineData("partial class Host;", true, "ExportGrammar = true")]
	public void A_grammar_is_exported_where_the_host_can_be_named_from_outside(string declaration, bool exported, string? option = null)
	{
		var attribute = "[DotGram.Gram(\"A = 'a'\\nparse A\"" + (option is null ? "" : ", " + option) + ")]";
		var source    = declaration.Contains("Outer", StringComparison.Ordinal)
			? declaration.Replace("public partial class Host;", attribute + " public partial class Host { }", StringComparison.Ordinal)
			: attribute + "\n" + declaration;
		var run       = RunGenerator(source);
		var generated = string.Concat(run.Results.SelectMany(static one => one.GeneratedSources).Select(static one => one.SourceText.ToString()));

		Assert.DoesNotContain(run.Diagnostics, static one => one.Severity == DiagnosticSeverity.Error);
		Assert.Equal(exported, generated.Contains("[global::DotGram.GramSourceAttribute(", StringComparison.Ordinal));
	}

	internal static GeneratorDriverRunResult RunGenerator(string source, params (string Path, string Text)[] additionalFiles)
	{
		return RunGenerator(source, out _, additionalFiles);
	}

	internal static GeneratorDriverRunResult RunGenerator(
		string source,
		out Compilation output,
		params (string Path, string Text)[] additionalFiles)
	{
		var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

		var compilation = CSharpCompilation.Create(
			"DotGram.Tests.GeneratorDriver",
			[CSharpSyntaxTree.ParseText(source, parseOptions, "GeneratorDriverTest.cs")],
			GetMetadataReferences(),
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		var driver = CSharpGeneratorDriver
			.Create(
				[new GramGenerator().AsSourceGenerator()],
				additionalTexts: additionalFiles.Select(static file => (AdditionalText)new InMemoryFile(file.Path, file.Text)),
				parseOptions: parseOptions)
			.RunGeneratorsAndUpdateCompilation(compilation, out output, out _);

		return driver.GetRunResult();
	}

	/// <summary>
	/// Runs the generator and loads what it and the host wrote together.
	/// </summary>
	/// <remarks>
	/// For the claims that are about a parser running rather than about the text of one.
	/// Through the driver and not <c>EmittedCode</c> because these grammars name C# in the
	/// host class, and what that C# is — a guard, a transformation, one that may refuse —
	/// is a question only a real compilation answers (§8.1).
	/// </remarks>
	internal static Assembly Build(string source, string? permittedWarning = null, string? alsoPermitted = null)
	{
		var run = RunGenerator(source, out var output);

		// Anything but information. A grammar that is told what it did not get is still a
		// grammar worth building — §6.3's "no reader overload" is exactly that. What a test lets through
		// it names, one or two identifiers.
		Assert.Empty(run.Diagnostics.Where(
			diagnostic => diagnostic.Severity != DiagnosticSeverity.Info &&
				!(diagnostic.Severity == DiagnosticSeverity.Warning && (diagnostic.Id == permittedWarning || diagnostic.Id == alsoPermitted))));

		using var stream = new MemoryStream();

		var emitted = output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);

		// The generated source with the message, because the message names a line in a file
		// that exists only in this process — without it there is nothing to look at.
		Assert.True(
			emitted.Success,
			string.Join("\n", emitted.Diagnostics.Where(
				static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) +
			"\n\n" + string.Join(
				"\n",
				run.Results.SelectMany(static r => r.GeneratedSources)
					.Where(static s => !IsSupport(s.HintName))
					.Select(static s => s.SourceText.ToString())));

		return Assembly.Load(stream.ToArray());
	}

	/// <summary>A .gram file that never touched a disk.</summary>
	sealed class InMemoryFile(string path, string text) : AdditionalText
	{
		public override string Path { get; } = path;

		public override SourceText GetText(CancellationToken cancellationToken = default)
		{
			return SourceText.From(text);
		}
	}

	internal static string GetGeneratedSource(GeneratorDriverRunResult result, string hintName)
	{
		var sources = result.Results
			.SelectMany(static r => r.GeneratedSources)
			.Where(s => string.Equals(s.HintName, hintName, StringComparison.Ordinal))
			.ToArray();

		Assert.True(
			sources.Length == 1,
			$"Expected exactly one '{hintName}'; got {sources.Length}. Generated: " +
			string.Join(", ", result.Results.SelectMany(static r => r.GeneratedSources).Select(static s => s.HintName)));

		return sources[0].SourceText.ToString();
	}

	static ImmutableArray<MetadataReference> GetMetadataReferences()
	{
		return [
		.. AppDomain.CurrentDomain
			.GetAssemblies()
			.Where(static assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
			.Select(static assembly => (MetadataReference)MetadataReference.CreateFromFile(assembly.Location)),
	];
	}

	// ── §8.3 over a streamed parse ───────────────────────────────────────────────

	[Fact]
	public void A_streamed_parse_reports_a_bad_record_on_the_hook()
	{
		// §8.3 where it matters most: a million records, one of them wrong, and the reader
		// needs to know which. The bad line begins the way a good one does and breaks part
		// way through, which is what recovery steps over (§8.2).
		var assembly = Build(
			"using System.Collections.Generic;\n"
			+ "[DotGram.Gram(\"Feed : @string[] = Row* recover eol & eof\\n"
			+ "Row : @string = name: [\'a\'..\'z\']+ & eol => @(name)\\n"
			+ "parse Feed\")]\n"
			+ "public partial class Streamed\n"
			+ "{\n"
			+ "	public static List<string> Bad = new();\n"
			+ "	static partial void OnRecovered(string element, string text, long position,\n"
			+ "		int line, int column, int ordinal, string message) => Bad.Add(text.Trim());\n"
			+ "}");

		var type = assembly.GetType("Streamed")!;
		var read = ((System.Collections.IEnumerable)type
			.GetMethod("ParseFeed", [typeof(TextReader)])!
			.Invoke(null, [new StringReader("aa\nab1\ncc\n")])!)
			.Cast<string>()
			.ToArray();

		// The good records arrive; the bad one is dropped and reported instead.
		Assert.Equal(["aa", "cc"], read);
		Assert.Equal(["ab1"], (List<string>)type.GetField("Bad")!.GetValue(null)!);
	}

	[Fact]
	public void A_valueless_parse_reports_only_the_accepted_recoveries()
	{
		var assembly = Build(
			"using System.Collections.Generic;\n"
			+ "[DotGram.Gram(\"Feed = Row* recover eol & eof\\n"
			+ "Row = ['a'..'z']+ & eol\\nparse Feed\")]\n"
			+ "public partial class Valueless\n"
			+ "{\n"
			+ "\tpublic static List<string> Bad = new();\n"
			+ "\tstatic partial void OnRecovered(string element, string text, long position,\n"
			+ "\t\tint line, int column, int ordinal, string message) => Bad.Add(text.Trim());\n"
			+ "}");

		var type = assembly.GetType("Valueless")!;
		type.GetMethod("ParseFeed", [typeof(string)])!.Invoke(null, ["aa\nab1\ncc\n"]);

		Assert.Equal(["ab1"], (List<string>)type.GetField("Bad")!.GetValue(null)!);
	}

	/// <summary>A predicate missing from an element set beside other items is said about the grammar (GRAM4025).</summary>
	/// <remarks>It was C#'s `CS0103`, about the call in a generated file.</remarks>
	[Fact]
	public void A_missing_predicate_inside_an_element_set_is_reported_about_the_grammar()
	{
		var run = RunGenerator(
			"[DotGram.Gram(\"Start = [@IsVowel | \'0\'..\'9\']+\\nparse Start\")]\n"
			+ "public partial class Sets;");

		var said = Assert.Single(run.Diagnostics, static one => one.Id == GrammarNormalizer.UnresolvedExternal);

		Assert.Equal(DiagnosticSeverity.Error, said.Severity);
		Assert.Contains("'@IsVowel' names no method", said.GetMessage(), StringComparison.Ordinal);
	}

	// ── Publishing one rule several ways ─────────────────────────────────────────
	//
	// The `with` machinery is tested against the normalizer's own output elsewhere in
	// this suite — that a rebinding clones what it reaches, composes, and does not leak
	// into a sibling publication. What none of those ask is the question a consumer
	// actually has: two publications of one rule, whose rebinding changes a member's
	// *type*, in one compilation. That is where a shared value type would show up,
	// because the two publications cannot share one.

	[Fact]
	public void Two_publications_of_one_rule_give_the_rebound_member_two_types()
	{
		var type = Build(Source("Published")).GetType("Published")!;

		var strings = type.GetMethod("UrlWithStrings", [typeof(string)])!;
		var ints    = type.GetMethod("UrlWithInt",     [typeof(string)])!;

		// Not the same type, which is the whole point: one member's type differs, so the
		// value carrying it has to differ too.
		Assert.NotEqual(strings.ReturnType, ints.ReturnType);

		Assert.Equal(typeof(string), strings.ReturnType.GetProperty("Port")!.PropertyType);
		Assert.Equal(typeof(int?),   ints   .ReturnType.GetProperty("Port")!.PropertyType);
	}

	[Fact]
	public void Two_publications_of_one_rule_each_parse_into_their_own_shape()
	{
		var type = Build(Source("Parsed")).GetType("Parsed")!;

		var strings = type.GetMethod("UrlWithStrings", [typeof(string)])!.Invoke(null, ["http://a.com:8080"])!;
		var ints    = type.GetMethod("UrlWithInt",     [typeof(string)])!.Invoke(null, ["http://a.com:8080"])!;

		Assert.Equal("8080", strings.GetType().GetProperty("Port")!.GetValue(strings));
		Assert.Equal(8080,   ints   .GetType().GetProperty("Port")!.GetValue(ints));

		// What the rebinding does not reach answers the same twice: the clone is of what
		// the binding reaches, not of the grammar.
		Assert.Equal("a.com", strings.GetType().GetProperty("Host")!.GetValue(strings));
		Assert.Equal("a.com", ints   .GetType().GetProperty("Host")!.GetValue(ints));
	}

	[Fact]
	public void An_absent_rebound_member_is_absent_in_both_publications()
	{
		var type = Build(Source("Absent")).GetType("Absent")!;

		var strings = type.GetMethod("UrlWithStrings", [typeof(string)])!.Invoke(null, ["http://a.com"])!;
		var ints    = type.GetMethod("UrlWithInt",     [typeof(string)])!.Invoke(null, ["http://a.com"])!;

		Assert.Null(strings.GetType().GetProperty("Port")!.GetValue(strings));
		Assert.Null(ints   .GetType().GetProperty("Port")!.GetValue(ints));
	}

	[Fact]
	public void A_third_publication_keeps_the_same_rule_without_building_a_string()
	{
		var type  = Build(Source("Spans")).GetType("Spans")!;
		var spans = type.GetMethod("UrlWithSpans", [typeof(string)])!.Invoke(null, ["http://a.com:8080"])!;

		// A rule declared `: @SourceSpan` is where it matched, and nothing is cut. Three
		// publications of one grammar, and the member is a string, an int and an extent —
		// which is §14's answer to what a capture should cost: the grammar says so, not
		// the generator.
		var host = spans.GetType().GetProperty("Host")!.GetValue(spans)!;
		var port = spans.GetType().GetProperty("Port")!.GetValue(spans)!;

		Assert.Equal("SourceSpan", host.GetType().Name);
		Assert.Equal("SourceSpan", port.GetType().Name);

		Assert.Equal(7,  Start (host));
		Assert.Equal(5,  Length(host));
		Assert.Equal(13, Start (port));
		Assert.Equal(4,  Length(port));

		static int Start(object span)
		{
			return (int)span.GetType().GetProperty("Start")!.GetValue(span)!;
		}

		static int Length(object span)
		{
			return (int)span.GetType().GetProperty("Length")!.GetValue(span)!;
		}
	}

	// ── The whole input, handed to a construction ────────────────────────────────

	[Fact]
	public void A_construction_may_ask_for_the_whole_input_and_cut_it_later()
	{
		var type = Build("""
			[DotGram.Gram("Url  : @Held = \"http://\" & held: Host => @(held)\nHost : @Held = (Letter | Digit | '.')+ => @Hold(parserInput, parserSpan)\nLetter = ['a'..'z']\nDigit  = ['0'..'9']\nparse Url")]
			public partial class Deferred
			{
				public readonly struct Held
				{
					public Held(string input, int start, int length)
					{
						Input  = input;
						Start  = start;
						Length = length;
					}

					public string Input  { get; }
					public int    Start  { get; }
					public int    Length { get; }

					public string Value { get { return Input.Substring(Start, Length); } }
				}

				static Held Hold(string parserInput, SourceSpan parserSpan)
				{
					return new Held(parserInput, parserSpan.Start, parserSpan.Length);
				}

			}
			""").GetType("Deferred")!;

		var held = type.GetMethod("ParseUrl", [typeof(string)])!.Invoke(null, ["http://a.com"])!;

		string Read(string name)
		{
			return (string)held.GetType().GetProperty(name)!.GetValue(held)!;
		}

		int Count(string name)
		{
			return (int)held.GetType().GetProperty(name)!.GetValue(held)!;
		}

		// Written in the call form on purpose: §2 makes a bare name in an argument list a
		// grammar name, and a supplied name is one of the names a rule has, so this and
		// `=> @(new Held(parserInput, parserSpan.Start, parserSpan.Length))` are the same
		// thing said two ways. Only `parserText` used to resolve here.
		//
		// The whole of what was read, not the part the rule matched — which is the point of
		// it. A value built from this cuts its own string whenever somebody asks, and holds
		// the input alive until then; §14 says that is the grammar author's bargain to make.
		Assert.Equal("http://a.com", Read("Input"));
		Assert.Equal(7,              Count("Start"));
		Assert.Equal(5,              Count("Length"));
		Assert.Equal("a.com",        Read("Value"));
	}

	/// <summary>
	/// One rule published twice, the second rebinding the port to a rule that gives it a
	/// value of its own — §14's own example, written the way a consumer writes it.
	/// </summary>
	static string Source(string name)
	{
		return $$"""
		[DotGram.Gram("Url        = scheme: Scheme & \"://\" & host: Host & (':' & port: Port)?\nScheme     = \"https\" | \"http\"\nHost       = (Letter | Digit | '.' | '-')+\nPort       = Digit+\nPortAsInt  : @int = Digit+ => @Number(parserText)\nPortAsSpan : @SourceSpan = Digit+\nHostAsSpan : @SourceSpan = (Letter | Digit | '.' | '-')+\nLetter     = ['a'..'z']\nDigit      = ['0'..'9']\nparse Url as UrlWithStrings\nparse Url with (Port = PortAsInt) as UrlWithInt\nparse Url with (Port = PortAsSpan, Host = HostAsSpan) as UrlWithSpans")]
		public partial class {{name}}
		{
			static int Number(string text) => int.Parse(text);
		}
		""";
	}
}
