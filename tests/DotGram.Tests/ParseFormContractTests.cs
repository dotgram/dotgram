using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Language;
using DotGram.Tests.Generated;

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
		Assert.Equal(2, (int)UrlGrammar.Outcome.Starved);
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
		var (grammar, members, className, configure) = shape;
		var options = new GramCompilerOptions { ClassName = className, CSharpScanner = RoslynCSharpScanner.Instance };

		configure?.Invoke(options);

		var result = GramCompiler.Compile(grammar, options);

		EmittedCode.Quiet(result.Diagnostics, "GRAM5022", "GRAM5016");

		return (Assert.Single(result.Sources).Text, members, className);
	}
}
