using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;
using DotGram.Tests.Generated;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What every parse form of a generated parser promises its caller before it reads anything, and what the match it
/// answers with says of itself: the arguments it checks, the names it takes them by, and what a match nobody made is.
/// </summary>
public sealed class ParseFormContractTests
{
	/// <summary>
	/// A match nobody made — a <c>default</c> one, a field never set — is not a success: <c>NoMatch</c> is the
	/// outcome that is zero.
	/// </summary>
	[Fact]
	public void A_default_match_is_not_a_success()
	{
		var match = default(UrlGrammar.Match<UrlGrammar.Url>);

		Assert.False(match.IsSuccess);
		Assert.Equal(UrlGrammar.Outcome.NoMatch, match.Outcome);
		Assert.Equal(0, (int)UrlGrammar.Outcome.NoMatch);
		Assert.Equal(1, (int)UrlGrammar.Outcome.Success);
		Assert.Equal(2, (int)UrlGrammar.Outcome.Incomplete);
		Assert.Null(match.Error);
	}

	/// <summary>
	/// A match says what it is: the outcome, the position as <c>at</c> and an invariant number, then the value or the
	/// refusal's <c>Error</c>, which does not say the position again. A match nobody made says only its outcome.
	/// </summary>
	[Fact]
	public void A_match_says_its_outcome_position_and_value_or_error()
	{
		var host  = Host("text");
		var found = ((IEnumerable)host.GetMethod("AnyItem", [typeof(string)])!.Invoke(null, [";;ab;"])!).Cast<object>().First();

		Assert.Equal("Success at 2: ab", found.ToString());

		var nested = Host("lexical");

		foreach (var (input, at) in new[] { ("((a)", 0), (" ((a(", 1), ("(a]", 0) })
		{
			var refused = nested.GetMethod("TryParseStart", [typeof(string), typeof(int)])!.Invoke(null, [input, at])!;
			var error   = (string)refused.GetType().GetProperty("Error")!.GetValue(refused)!;
			var outcome = refused.GetType().GetProperty("Outcome")!.GetValue(refused)!;
			var place   = refused.GetType().GetProperty("Position")!.GetValue(refused)!;

			Assert.Equal($"{outcome} at {place}: {error}", refused.ToString());
			Assert.DoesNotContain(" at ", error, StringComparison.Ordinal);
		}

		var whole = UrlGrammar.TryParseUrl("not a url");

		Assert.Equal($"NoMatch at {whole.Position}: {whole.Error}", whole.ToString());
		Assert.Equal("NoMatch at 0", default(UrlGrammar.Match<UrlGrammar.Url>).ToString());
	}

	/// <summary>
	/// A match says its value as the invariant culture formats it, whatever the culture of the thread that asks.
	/// </summary>
	[Fact]
	public void A_match_says_its_value_without_regard_to_the_culture()
	{
		var result = GramCompiler.Compile(
			"Number : @double = d: (['0'..'9']+ & '.' & ['0'..'9']+) => @(double.Parse(d, System.Globalization.CultureInfo.InvariantCulture))\nparse Number",
			new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance });

		EmittedCode.Quiet(result.Diagnostics);

		var host   = EmittedCode.Compile(Assert.Single(result.Sources).Text).GetType("Grammar")!;
		var before = System.Globalization.CultureInfo.CurrentCulture;

		try
		{
			System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");

			var match = host.GetMethod("TryParseNumber", [typeof(string)])!.Invoke(null, ["1.5"])!;

			Assert.Equal("Success at 0: 1.5", match.ToString());
		}
		finally
		{
			System.Globalization.CultureInfo.CurrentCulture = before;
		}
	}

	/// <summary>
	/// A buffer of nothing is refused by the name the caller passed it under, in the forms that read at once as in the
	/// lazy ones: <c>initialBufferSize</c> and <c>maxBufferedInputLength</c>.
	/// </summary>
	[Theory]
	[InlineData("TryAll", false)]
	[InlineData("TryAll", true)]
	[InlineData("All", false)]
	[InlineData("All", true)]
	[InlineData("Found", false)]
	[InlineData("Found", true)]
	public void A_buffer_of_nothing_is_refused_by_the_parameter_s_name(string method, bool bytes)
	{
		var host   = Buffered();
		var domain = bytes ? typeof(Stream) : typeof(TextReader);
		var parse  = host.GetMethod(method + (bytes ? "Bytes" : ""), [domain, typeof(int?), typeof(int?)])!;

		Assert.Equal(["input", "initialBufferSize", "maxBufferedInputLength"], parse.GetParameters().Select(static one => one.Name));
		Assert.Equal("initialBufferSize", Refused<ArgumentOutOfRangeException>(parse, [Input(domain), 0, null]).ParamName);
		Assert.Equal("maxBufferedInputLength", Refused<ArgumentOutOfRangeException>(parse, [Input(domain), null, -1]).ParamName);
	}

	/// <summary>The defaults a call that passes no buffer takes, under the names they are read by.</summary>
	[Fact]
	public void The_buffer_defaults_are_named_as_the_parameters_are()
	{
		var host = Buffered();

		Assert.NotNull(host.GetField("DefaultInitialBufferSize", BindingFlags.Static | BindingFlags.NonPublic));
		Assert.NotNull(host.GetField("DefaultMaxBufferedInputLength", BindingFlags.Static | BindingFlags.NonPublic));
	}

	/// <summary>
	/// A null input is <c>ArgumentNullException</c> naming <c>input</c>, thrown at the call, in every form: a whole
	/// reading and one from a position, a match, a value and a yes or no, over a string, a reader, lines, a stream,
	/// bytes and segments, a <c>find</c> and a <c>yield</c> — none of them read as empty, none a
	/// <c>NullReferenceException</c>, and no lazy one waiting for the first <c>MoveNext</c>.
	/// </summary>
	[Theory]
	[InlineData("text")]
	[InlineData("buffered")]
	[InlineData("context")]
	[InlineData("lexical")]
	[InlineData("segments")]
	public void A_null_input_is_refused_at_the_call_in_every_form(string grammar)
	{
		var host  = Host(grammar);
		var forms = Forms(host, "input");

		Assert.True(forms.Length >= 3, $"only {forms.Length} forms take an input");
		Unrefused(host, forms, "input");
	}

	/// <summary>The same of a null context, whose type the signature says is not nullable.</summary>
	[Fact]
	public void A_null_context_is_refused_at_the_call_in_every_form()
	{
		var host  = Host("context");
		var forms = Forms(host, "context");

		Assert.True(forms.Length >= 5, $"only {forms.Length} forms take a context");
		Unrefused(host, forms, "context");
	}

	/// <summary>
	/// A context the grammar wrote nullable (<c>context : @Names?</c>) is nullable in every signature, and a null one is
	/// read like any other, in every form: a whole reading and one from a position, a <c>find</c>, a <c>yield</c> and a
	/// stream.
	/// </summary>
	[Fact]
	public void A_null_context_is_read_where_the_grammar_wrote_it_nullable()
	{
		var host     = Host("nullable context");
		var forms    = Forms(host, "context");
		var nullable = new NullabilityInfoContext();

		Assert.True(forms.Length >= 7, $"only {forms.Length} forms take a context");

		foreach (var form in forms)
		{
			var context   = form.GetParameters().Single(static one => one.Name == "context");
			var arguments = form.GetParameters().Select(parameter => parameter.Name == "context" ? null : Good(host, parameter)).ToArray();

			Assert.Equal(NullabilityState.Nullable, nullable.Create(context).ReadState);

			var answer = form.Invoke(null, arguments);

			if (answer is IEnumerable lazily)
				Assert.NotEmpty(lazily.Cast<object>());
		}
	}

	/// <summary>
	/// A context of <c>Nullable&lt;T&gt;</c>, however it is spelled, may be null as <c>T?</c> may: no check, and no
	/// warning in what is generated.
	/// </summary>
	[Theory]
	[InlineData("System.Nullable<int>")]
	[InlineData("int?")]
	public void A_context_of_nullable_value_type_may_be_null(string type)
	{
		var grammar = $"context : @{type}\n" +
			"Row : @int = t: ['a'..'z']+ & ';' & when @(context != 0) => @(t.Length)\n" +
			"Rows : @int[] = Row*\n" +
			"positional parse Rows\n" +
			"find Row as Found";
		var result  = GramCompiler.Compile(grammar, new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance });

		EmittedCode.Quiet(result.Diagnostics, "GRAM5022");

		var host  = EmittedCode.Compile(Assert.Single(result.Sources).Text).GetType("Grammar")!;
		var forms = host.GetMethods(BindingFlags.Public | BindingFlags.Static)
			.Where(static one => one.GetParameters().Any(static parameter => parameter.Name == "context"))
			.ToArray();

		Assert.True(forms.Length >= 5, $"only {forms.Length} forms take a context");

		foreach (var form in forms)
		{
			var answer = form.Invoke(null, [.. form.GetParameters().Select(parameter => parameter.Name == "context" ? null : Good(host, parameter))]);

			if (answer is IEnumerable lazily)
				Assert.NotEmpty(lazily.Cast<object>());
		}
	}

	/// <summary>
	/// A position outside the input, or a window that does not lie in it, is <c>ArgumentOutOfRangeException</c> naming
	/// the parameter that is out of range, in the form that answers with a match as in the one that answers yes or no,
	/// over characters and over tokens alike.
	/// </summary>
	[Theory]
	[InlineData("text", -1, null, "at")]
	[InlineData("text", 5, null, "at")]
	[InlineData("text", -1, 1, "at")]
	[InlineData("text", 5, 0, "at")]
	[InlineData("text", 0, -1, "length")]
	[InlineData("text", 1, 4, "length")]
	[InlineData("lexical", -1, null, "at")]
	[InlineData("lexical", 4, null, "at")]
	[InlineData("lexical", 4, 0, "at")]
	[InlineData("lexical", 2, -1, "length")]
	[InlineData("lexical", 2, 2, "length")]
	public void A_position_outside_the_input_is_refused_by_the_parameter_s_name(string grammar, int at, int? length, string named)
	{
		var host  = Host(grammar);
		var text  = grammar == "text" ? "ab;" : "(a)";
		var name  = grammar == "text" ? "TryParseSheet" : "TryParseStart";
		var forms = host.GetMethods(BindingFlags.Public | BindingFlags.Static)
			.Where(one => one.Name == name && one.GetParameters().Length > 1 && one.GetParameters()[1].Name == "at")
			.Where(one => one.GetParameters().Any(static parameter => parameter.Name == "length") == length.HasValue)
			.ToArray();

		Assert.Equal(2, forms.Length);

		foreach (var form in forms)
		{
			var arguments = form.GetParameters().Select(parameter => parameter.Name switch
			{
				"input"  => text,
				"at"     => at,
				"length" => length,
				_        => (object?)null,
			}).ToArray();

			Assert.Equal(named, Refused<ArgumentOutOfRangeException>(form, arguments).ParamName);
		}
	}

	/// <summary>
	/// What a generated comment a caller reads points at is the specification on the site, at the tag of the version
	/// that generated it, and at a heading the specification has: never a path into a repository the caller does not
	/// hold.
	/// </summary>
	[Fact]
	public void A_generated_comment_points_at_a_heading_of_the_published_specification()
	{
		var sources = new[] { "text", "buffered" }.Select(Source).ToArray();
		var links   = sources
			.SelectMany(static source => System.Text.RegularExpressions.Regex.Matches(source, "<see href=\"(?<link>[^\"]*)\">").Select(static one => one.Groups["link"].Value))
			.Distinct()
			.ToArray();
		var headings = File.ReadAllLines(Path.Combine(SourceRoot.Directory, "docs", "syntax.md"))
			.Where(static line => line.StartsWith('#'))
			.Select(static line => Slug(line.TrimStart('#').Trim()))
			.ToHashSet();

		Assert.True(links.Length >= 3, string.Join(", ", links));

		foreach (var link in links)
		{
			Assert.Matches("^https://github\\.com/dotgram/dotgram/blob/(main|v[0-9.]+)/docs/syntax\\.md#", link);
			Assert.Contains(link.Substring(link.IndexOf('#') + 1), headings);
		}

		foreach (var source in sources)
			Assert.DoesNotMatch("///[^\n]*\\(docs/syntax\\.md §", source);
	}

	/// <summary>
	/// The value a <c>bool TryParse…(…, out T value)</c> hands out is <c>[MaybeNullWhen(false)]</c>: a nullable-enabled
	/// caller is warned where it reads the value after a refusal, and not where it reads it after a reading.
	/// </summary>
	[Fact]
	public void The_value_of_a_refused_try_is_maybe_null()
	{
		const string Source = """
			#nullable enable
			[DotGram.Gram("Word : @string = t: ['a'..'z']+ => @(t)\nparse Word")]
			public static partial class Host
			{
			}

			public static class Caller
			{
				public static int Refused(string text)
				{
					if (!Host.TryParseWord(text, out var value))
						return value.Length;

					return 0;
				}

				public static int Read(string text)
				{
					if (Host.TryParseWord(text, out var value))
						return value.Length;

					return 0;
				}
			}
			""";

		GeneratorDriverTests.RunGenerator(Source, out var output);

		var warned = output.GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(static one => one.Id == "CS8602")
			.Select(one => one.Location.GetLineSpan().StartLinePosition.Line)
			.ToArray();

		Assert.Equal([11], warned);
	}

	/// <summary>
	/// The annotations a signature carries are written where the compilation sees their attributes, from the framework
	/// or a polyfill: on netstandard2.0 with none, none. <c>[StringSyntax]</c> names the language of a host that declares
	/// one, on the text of its <c>parse</c> methods only, not on a reader, bytes or a <c>find</c>.
	/// </summary>
	[Theory]
	[InlineData("net10.0", "", true)]
	[InlineData("netstandard2.0", "", false)]
	[InlineData("netstandard2.0", Polyfill, true)]
	public void The_annotations_are_written_where_the_compilation_sees_them(string framework, string declared, bool seen)
	{
		var host = Annotated(framework, "[DotGram.GramLanguage(\"words\")]\n", declared);

		Assert.Equal(seen, host.Contains("[global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string value", StringComparison.Ordinal));

		var marked = Signatures(host).Where(static one => one.Contains("StringSyntax", StringComparison.Ordinal)).ToArray();

		if (!seen)
		{
			Assert.Empty(marked);

			return;
		}

		Assert.Contains(marked, static one => one.StartsWith("public static string ParseWord(", StringComparison.Ordinal));
		Assert.Contains(marked, static one => one.Contains("TryParseWord([global::System.Diagnostics.CodeAnalysis.StringSyntax(\"words\")] string input, int at)", StringComparison.Ordinal));
		Assert.Contains(marked, static one => one.Contains("out string value", StringComparison.Ordinal));
		Assert.All(marked, static one => Assert.Contains("[global::System.Diagnostics.CodeAnalysis.StringSyntax(\"words\")] string input", one, StringComparison.Ordinal));
		Assert.DoesNotContain(marked, static one => one.Contains("FindWord", StringComparison.Ordinal) || one.Contains("TextReader", StringComparison.Ordinal));
		Assert.Contains(Signatures(host), static one => one.Contains("FindWord(string input)", StringComparison.Ordinal));
		Assert.DoesNotContain("StringSyntax", Annotated(framework, "", declared), StringComparison.Ordinal);
	}

	/// <summary>
	/// A language id is a string, and any character in it is written as the literal says it — a bracket and a quote
	/// included — on the public forms, and left off the limited forms and the lazy forms' iterators, which still build.
	/// </summary>
	[Fact]
	public void A_language_id_of_any_characters_is_written_as_a_literal()
	{
		var host = Annotated("net10.0", "[DotGram.GramLanguage(\"a]\\\"b\")]\n", "");

		Assert.Contains("TryParseWord([global::System.Diagnostics.CodeAnalysis.StringSyntax(\"a]\\\"b\")] string input, int at)", host, StringComparison.Ordinal);
		Assert.Contains("LimitedTry_DotGram_ParseWord(ParserLimits? limits, string input, int at)", host, StringComparison.Ordinal);
	}

	/// <summary>
	/// A language id is text the forms' parameters are not read from: one that spells a parameter (<c>a context)</c>,
	/// <c>x? input</c>) neither invents a check of a context the forms do not take nor drops the check of the input.
	/// </summary>
	[Theory]
	[InlineData("a context)")]
	[InlineData("x? input")]
	[InlineData("y, string context = null")]
	public void A_language_id_spelling_a_parameter_changes_no_check(string id)
	{
		var assembly = GeneratorDriverTests.Build(
			"[DotGram.Gram(\"Word : @string = t: ['a'..'z']+ & ';' => @(t)\\nWords : @string[] = Word*\\npositional parse Word\\nparse Words as Each yield : @string\")]\n" +
			$"[DotGram.GramLanguage({CSharpString(id)})]\n" +
			"public static partial class Host\n{\n}\n");
		var host  = assembly.GetType("Host")!;
		var forms = Forms(host, "input");

		Assert.True(forms.Length >= 6, $"only {forms.Length} forms take an input");
		Unrefused(host, forms, "input");
	}

	/// <summary>
	/// A language id with a line break or another control character in it is written as an escape, in the descriptor
	/// as on the parameters, and the generated file builds.
	/// </summary>
	[Fact]
	public void A_language_id_with_a_control_character_is_escaped()
	{
		var host = Annotated("net10.0", "[DotGram.GramLanguage(\"a\\nb\\tc\")]\n", "");

		Assert.Contains("TryParseWord([global::System.Diagnostics.CodeAnalysis.StringSyntax(\"a\\nb\\tc\")] string input, int at)", host, StringComparison.Ordinal);
		Assert.Contains("GramLanguageDescriptorAttribute(3, \"a\\nb\\tc\", ", host, StringComparison.Ordinal);
	}

	/// <summary><paramref name="text"/> as a C# literal.</summary>
	static string CSharpString(string text)
	{
		return "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
	}

	/// <summary>
	/// Where the full name of an attribute would mean two types — the framework's and a polyfill another assembly makes
	/// visible (CS0433), or the framework's and one the compilation declares itself (CS0436) — the signature carries
	/// none, and the compilation builds without an error or a warning in what was generated.
	/// </summary>
	[Theory]
	[InlineData("internal", true)]
	[InlineData("public", false)]
	[InlineData("own", false)]
	public void Two_attributes_of_one_name_are_as_good_as_none(string polyfill, bool visibleToFriends)
	{
		var host = polyfill == "own"
			? Annotated("net10.0", "[DotGram.GramLanguage(\"words\")]\n", Polyfill)
			: Annotated("net10.0", "[DotGram.GramLanguage(\"words\")]\n", "", Library(polyfill == "public" ? Polyfill.Replace("internal sealed", "public sealed") : Polyfill, visibleToFriends));

		Assert.DoesNotContain("MaybeNullWhen", host, StringComparison.Ordinal);
		Assert.DoesNotContain("StringSyntax", host, StringComparison.Ordinal);
	}

	/// <summary>A netstandard2.0 library declaring <paramref name="source"/>, its internals open to the compilation <see cref="Annotated"/> makes where <paramref name="friends"/> says.</summary>
	static MetadataReference Library(string source, bool friends)
	{
		var text        = (friends ? "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Annotated\")]\n" : "") + source;
		var compilation = CSharpCompilation.Create(
			"Lib",
			[CSharpSyntaxTree.ParseText(text, cancellationToken: TestContext.Current.CancellationToken)],
			Basic.Reference.Assemblies.NetStandard20.References.All,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		using var image = new MemoryStream();

		var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);

		Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));

		return MetadataReference.CreateFromImage(image.ToArray());
	}

	/// <summary>The two attributes, declared by the consumer's own assembly as a polyfill does.</summary>
	const string Polyfill = """
		namespace System.Diagnostics.CodeAnalysis
		{
			[AttributeUsage(AttributeTargets.Parameter)]
			internal sealed class MaybeNullWhenAttribute : Attribute
			{
				public MaybeNullWhenAttribute(bool returnValue) { }
			}

			[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Field | AttributeTargets.Property)]
			internal sealed class StringSyntaxAttribute : Attribute
			{
				public StringSyntaxAttribute(string syntax) { }
			}
		}
		""";

	/// <summary>
	/// What the generator writes for a host over <paramref name="framework"/>'s references, with
	/// <paramref name="attributes"/> on it and <paramref name="declared"/> beside it. Over net10.0 the compilation is
	/// held to building without an error; netstandard2.0 alone lacks the spans a parser reads, which a consumer brings
	/// with a package, and only what the generator wrote is looked at.
	/// </summary>
	static string Annotated(string framework, string attributes, string declared, MetadataReference? library = null)
	{
		var source = "#nullable enable\n" +
			"[DotGram.Gram(\"Word : @string = t: ['a'..'z']+ => @(t)\\npositional parse Word\\nfind Word as FindWord\\nparse Word as Lines stream\")]\n" +
			attributes +
			"public static partial class Host\n{\n}\n" + declared;
		var parse       = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp8);
		var references  = (framework == "net10.0"
			? (IEnumerable<MetadataReference>)Basic.Reference.Assemblies.Net100.References.All
			: Basic.Reference.Assemblies.NetStandard20.References.All)
			.Concat(library is null ? [] : [library]);
		var compilation = CSharpCompilation.Create(
			"Annotated",
			[CSharpSyntaxTree.ParseText(source, parse, cancellationToken: TestContext.Current.CancellationToken)],
			references,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

		CSharpGeneratorDriver
			.Create([new GramGenerator().AsSourceGenerator()], parseOptions: parse)
			.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken);

		var errors = output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static one => one.Severity == DiagnosticSeverity.Error).ToArray();

		Assert.True(framework != "net10.0" || errors.Length == 0, string.Join("\n", errors.Select(static one => one.ToString())));

		var generated = output.SyntaxTrees.Skip(1).ToArray();
		var warned    = output.GetDiagnostics(TestContext.Current.CancellationToken)
			.Where(one => one.Severity == DiagnosticSeverity.Warning && Array.IndexOf(generated, one.Location.SourceTree) >= 0)
			.ToArray();

		Assert.True(framework != "net10.0" || warned.Length == 0, string.Join("\n", warned.Select(static one => one.ToString())));

		return string.Join("\n", generated.Select(tree => tree.GetText(TestContext.Current.CancellationToken).ToString()));
	}

	/// <summary>The public methods' signatures in generated text, one a line.</summary>
	static IEnumerable<string> Signatures(string source)
	{
		return source.Split('\n').Select(static line => line.Trim()).Where(static line => line.StartsWith("public static ", StringComparison.Ordinal));
	}

	/// <summary>The anchor a heading of a Markdown document has on the site that publishes the repository's files.</summary>
	static string Slug(string heading)
	{
		var kept = heading.ToLowerInvariant().Where(static c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_');

		return new string([.. kept]).Replace(' ', '-');
	}

	/// <summary>Every public form of <paramref name="host"/> that takes a parameter called <paramref name="name"/> of a type that may be null.</summary>
	static MethodInfo[] Forms(Type host, string name)
	{
		return
		[
			.. host.GetMethods(BindingFlags.Public | BindingFlags.Static)
				.Where(one => one.GetParameters().Any(parameter => parameter.Name == name && !parameter.ParameterType.IsValueType)),
		];
	}

	/// <summary>Fails naming every one of <paramref name="forms"/> that does not refuse a null <paramref name="name"/> at the call.</summary>
	static void Unrefused(Type host, MethodInfo[] forms, string name)
	{
		var wrong = forms.Select(form => Unrefused(host, form, name)).OfType<string>().ToArray();

		Assert.True(wrong.Length == 0, string.Join("\n", wrong));
	}

	/// <summary>
	/// What is wrong with how <paramref name="form"/> takes a null <paramref name="name"/>, every other argument a good
	/// one: null where it throws <c>ArgumentNullException</c> naming it at the call.
	/// </summary>
	static string? Unrefused(Type host, MethodInfo form, string name)
	{
		var arguments = form.GetParameters().Select(parameter => parameter.Name == name ? null : Good(host, parameter)).ToArray();
		var signature = form.ToString();

		try
		{
			var answer = form.Invoke(null, arguments);

			if (answer is IEnumerable lazily)
			{
				try
				{
					foreach (var _ in lazily)
					{
					}
				}
				catch (Exception thrown)
				{
					return $"{signature}: {thrown.GetType().Name} only when enumerated";
				}
			}

			return $"{signature}: answered {answer ?? "null"}";
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is ArgumentNullException refused && refused.ParamName == name)
		{
			return null;
		}
		catch (TargetInvocationException thrown)
		{
			return $"{signature}: {thrown.InnerException!.GetType().Name} {thrown.InnerException.Message}";
		}
	}

	/// <summary>A good argument for <paramref name="parameter"/>: an input that reads, a context, nothing for the rest.</summary>
	static object? Good(Type host, ParameterInfo parameter)
	{
		var type = parameter.ParameterType.IsByRef ? parameter.ParameterType.GetElementType()! : parameter.ParameterType;

		if (parameter.Name == "context")
			return Activator.CreateInstance(type);

		if (parameter.Name != "input")
			return type == typeof(int) ? 0 : null;

		var text = host.Name == "Segmented" ? "a" : "ab;";

		return type == typeof(string) ? text :
			type == typeof(byte[]) ? System.Text.Encoding.ASCII.GetBytes(text) :
			type == typeof(ReadOnlyMemory<byte>) ? new ReadOnlyMemory<byte>(System.Text.Encoding.ASCII.GetBytes(text)) :
			type == typeof(Stream) ? new MemoryStream(System.Text.Encoding.ASCII.GetBytes(text)) :
			type == typeof(TextReader) ? new StringReader(text) :
			type.IsAssignableFrom(typeof(string[])) ? new[] { text } :
			throw new InvalidOperationException($"no input of {type}");
	}

	/// <summary>A good input of <paramref name="domain"/>.</summary>
	static object Input(Type domain)
	{
		return domain == typeof(Stream) ? new MemoryStream("ab;"u8.ToArray()) : new StringReader("ab;");
	}

	/// <summary>What <paramref name="form"/> throws at the call, of <typeparamref name="T"/>.</summary>
	static T Refused<T>(MethodInfo form, object?[] arguments)
		where T : Exception
	{
		var thrown = Assert.Throws<TargetInvocationException>(() => form.Invoke(null, arguments));

		return Assert.IsType<T>(thrown.InnerException);
	}

	/// <summary>The class of the buffered grammar.</summary>
	static Type Buffered()
	{
		return Host("buffered");
	}

	/// <summary>The class a grammar of each kind compiles into.</summary>
	static Type Host(string kind)
	{
		var (source, members, className) = Generated(kind);

		return EmittedCode.Compile(source, className, declarationMembers: members).GetType(className)!;
	}

	/// <summary>The source a grammar of each kind generates.</summary>
	static string Source(string kind)
	{
		return Generated(kind).Source;
	}

	/// <summary>A grammar of each kind, generated: its source, what its class declares beside it, and the class's name.</summary>
	static (string Source, string? Members, string ClassName) Generated(string kind)
	{
		(string Grammar, string? Members, string ClassName, Action<GramCompilerOptions>? Configure) shape = kind switch
		{
			"text" => (
				"Item  : @string   = t: ['a'..'z']+ => @(t)\n" +
				"Row   : Item      = item: Item & ';' => item\n" +
				"Sheet : @string[] = Row* recover ';' & eof\n" +
				"Rows  : @string[] = Row*\n" +
				"positional parse Sheet\n" +
				"find Item as AnyItem\n" +
				"parse Rows as Each yield : @string",
				null, "Grammar", (Action<GramCompilerOptions>?)null),
			"buffered" => (
				"Row : @int = t: ['a'..'z']+ & ';' => @(t.Length)\n" +
				"Rows : @int[] = Row*\n" +
				"parse Rows as All stream\n" +
				"parse Rows as AllBytes stream bytes\n" +
				"parse Rows as Each stream bytes yield : @int\n" +
				"find Row as Found stream\n" +
				"find Row as FoundBytes stream bytes",
				null, "Grammar", options => options.BufferedInput = true),
			"context" or "nullable context" => (
				(kind == "context" ? "context : @Names\n" : "context : @Names?\n") +
				(kind == "context" ? "Row : @int = t: ['a'..'z']+ & ';' & when @(context.Ok) => @(t.Length)\n" : "Row : @int = t: ['a'..'z']+ & ';' & when @(context?.Ok != false) => @(t.Length)\n") +
				"Rows : @int[] = Row*\n" +
				"positional parse Rows\n" +
				"find Row as Found\n" +
				"parse Rows as Each yield : @int\n" +
				"parse Rows as Read stream bytes\n" +
				"parse Rows as Chars stream",
				"public sealed class Names { public bool Ok = true; }", "Grammar", null),
			"lexical" => (
				"trivia = { ' '* }\nnamespace Lexical\n{\n\ttrivia = none\n\tName = ['a'..'z']+\n}\n" +
				"Start : @int = only: Value => @(only)\n" +
				"Value : @int = '(' & v: Value & ')' => @(v + 1) | Lexical.Name => @(0)\n" +
				"positional parse Start",
				null, "Grammar", options => options.Lexical = true),
			_ => (
				"Args  = items: Arg* & eof\nArg   = plain: Value & eos\nValue = any*\nparse Args",
				null, "Segmented", (Action<GramCompilerOptions>?)null),
		};

		var options = new GramCompilerOptions { ClassName = shape.ClassName, CSharpScanner = RoslynCSharpScanner.Instance };

		shape.Configure?.Invoke(options);

		var result = GramCompiler.Compile(shape.Grammar, options);

		EmittedCode.Quiet(result.Diagnostics, "GRAM5022", "GRAM5016");

		return (Assert.Single(result.Sources).Text, shape.Members, shape.ClassName);
	}
}
