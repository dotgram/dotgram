using System;
using System.Text.RegularExpressions;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A quiet reading asks for the token that has to follow a guard before it asks the guard, where the
/// guard is handed text alone; what is answered, and what a refusal says, stay as they were.
/// </summary>
/// <remarks>
/// <para>
/// <c>name: Word &amp; when @(Callable(name)) &amp; '('</c> is the shape a call is read in, tried at every
/// name. Where the <c>(</c> is not there the reading fails whatever the guard would have said, and
/// the text cut for the guard and the call of it were paid for nothing: a twentieth of reading an
/// ordinary T-SQL query. A guard's answer depends on its arguments and the text alone
/// (docs/syntax.md §7.2), so the reading every input pays for, which keeps no more of a refusal than
/// its place, looks at the token first.
/// </para>
/// <para>
/// Held here: how often the guard is asked, by a guard that counts; that the answers are the ones
/// the grammar gives; that a refused text, which is read again to be said, is refused in the guard's
/// words where the guard says no, the token there or not — that reading asks the guard first, as it
/// is written; and where the token is not asked for first at all: before a guard handed a built
/// value, and in a grammar read over characters.
/// </para>
/// <para>
/// The same where what follows the guard is a rule, or one of several tokens, that a few tokens
/// begin: the question is then asked as a door asks it. Not where many tokens begin it — an operand
/// after an operator is there nearly every time, and the question would only be one more to ask.
/// </para>
/// </remarks>
public sealed class GuardTokenFirstTests
{
	/// <summary>The test a quiet reading makes before the guard, as it is written.</summary>
	const string TokenFirst = "if (failure.Quiet && ((uint)p >= (uint)text.Length || text[p] != ";

	const string Words =
		"""
		trivia = { ' '* }
		namespace Lexical
		{
			trivia = none
			Word = ['a'..'z']+
		}

		""";

	/// <summary>A call, or the name alone: the first alternative is given up wherever no <c>(</c> follows the name.</summary>
	const string Either = Words +
		"""
		Start : @string
			= name: Lexical.Word & when @(Callable(name)) & '(' & ')' => @("call " + name)
			| name: Lexical.Word => @("name " + name)
		parse Start
		""";

	/// <summary>A call and nothing else, so that what a refusal says is this rule's to say.</summary>
	const string Call = Words +
		"""
		Start : @string = name: Lexical.Word & when @(Callable(name)) on fail "Expected a callable name." & '(' & ')' => @("call " + name)
		parse Start
		""";

	/// <summary>The test a quiet reading makes before the guard where one of a few tokens has to follow it, as it is written.</summary>
	static readonly Regex FewFirst = new(@"if \(failure\.Quiet\)\s*\{\s*var open\d+ = ", RegexOptions.CultureInvariant);

	/// <summary>A call whose brackets are a rule of their own, which two tokens begin.</summary>
	const string Ruled = Words +
		"""
		Start : @string
			= name: Lexical.Word & when @(Callable(name)) & a: Arguments => @("call " + name + a)
			| name: Lexical.Word => @("name " + name)
		Arguments : @string = '(' & ')' => @("()") | '[' & ']' => @("[]")
		parse Start
		""";

	/// <summary>That call and nothing else, so that what a refusal says is this rule's to say.</summary>
	const string RuledCall = Words +
		"""
		Start : @string = name: Lexical.Word & when @(Callable(name)) on fail "Expected a callable name." & a: Arguments => @("call " + name + a)
		Arguments : @string = '(' & ')' => @("()") | '[' & ']' => @("[]")
		parse Start
		""";

	/// <summary>The same before what five tokens begin: more than a few.</summary>
	const string Wide = Words +
		"""
		Start : @string
			= name: Lexical.Word & when @(Callable(name)) & Opening => @("call " + name)
			| name: Lexical.Word => @("name " + name)
		Opening = '(' | '[' | '{' | '<' | '+'
		parse Start
		""";

	const string Host =
		"""
		public static int Asks;

		static bool Callable(string name)
		{
			Asks++;

			return name != "no";
		}
		""";

	[Theory]
	[InlineData("f()", "call f", 1)]    // the token is there: the guard is asked, once
	[InlineData("f ( )", "call f", 1)]
	[InlineData("f", "name f", 0)]      // it is not: the call is given up without the guard, and the name is read
	[InlineData("no", "name no", 0)]
	public void The_guard_is_asked_only_where_the_token_stands(string input, string value, int asks)
	{
		var (type, source) = Compiled(Either, Host, lexical: true);

		Assert.Contains(TokenFirst, source, StringComparison.Ordinal);

		var match = Read(type, input);

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal(value, match.Value);
		Assert.Equal(asks, Asks(type));
	}

	[Theory]
	// The guard says no and the token is there: both readings ask it, and the refusal is its words.
	[InlineData("no()", 2, "Expected a callable name.", 2)]
	// It says no and the token is not there: the quiet reading left for the token, and the reading that
	// says the refusal asks the guard first, as it is written, so the words are still the guard's.
	[InlineData("no x", 3, "Expected a callable name.", 1)]
	// It says yes and the token is not there: the token is what is wanted.
	[InlineData("f x", 2, "Expected '('.", 1)]
	public void A_refusal_is_said_as_the_grammar_is_written(string input, int position, string error, int asks)
	{
		var (type, source) = Compiled(Call, Host, lexical: true);

		Assert.Contains(TokenFirst, source, StringComparison.Ordinal);

		var match = Read(type, input);

		Assert.False(match.IsSuccess);
		Assert.Equal(position, match.Position);
		Assert.Equal(error, match.Error);
		Assert.Equal(asks, Asks(type));
	}

	[Theory]
	[InlineData("f()", "call f()", 1)]    // one of the two tokens is there: the guard is asked, once
	[InlineData("f [ ]", "call f[]", 1)]
	[InlineData("f", "name f", 0)]        // neither is: the call is given up without the guard
	[InlineData("no", "name no", 0)]
	public void The_guard_is_asked_only_where_a_token_that_begins_the_rule_after_it_stands(string input, string value, int asks)
	{
		var (type, source) = Compiled(Ruled, Host, lexical: true);

		Assert.Matches(FewFirst, source);

		var match = Read(type, input);

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal(value, match.Value);
		Assert.Equal(asks, Asks(type));
	}

	[Theory]
	// The guard says no with a bracket there: both readings ask it, and the refusal is its words.
	[InlineData("no()", 2, "Expected a callable name.", 2)]
	// It says no and no bracket is there: the quiet reading left for the token, and the reading that says
	// the refusal asks the guard first, as it is written.
	[InlineData("no x", 3, "Expected a callable name.", 1)]
	public void A_refusal_before_a_rule_is_said_as_the_grammar_is_written(string input, int position, string error, int asks)
	{
		var (type, source) = Compiled(RuledCall, Host, lexical: true);

		Assert.Matches(FewFirst, source);

		var match = Read(type, input);

		Assert.False(match.IsSuccess);
		Assert.Equal(position, match.Position);
		Assert.Equal(error, match.Error);
		Assert.Equal(asks, Asks(type));
	}

	[Fact]
	public void A_refusal_of_the_rule_after_the_guard_is_the_rule_s()
	{
		// The guard says yes and no bracket is there: what is wanted is the rule.
		var (type, _) = Compiled(RuledCall, Host, lexical: true);
		var match     = Read(type, "f x");

		Assert.False(match.IsSuccess);
		Assert.Equal(2, match.Position);
		Assert.Equal("Expected Arguments.", match.Error);
		Assert.Equal(1, Asks(type));
	}

	[Fact]
	public void Before_what_many_tokens_begin_the_guard_is_asked_where_it_stands()
	{
		var (type, source) = Compiled(Wide, Host, lexical: true);

		Assert.DoesNotMatch(FewFirst, source);
		Assert.DoesNotContain(TokenFirst, source, StringComparison.Ordinal);

		var match = Read(type, "f");

		Assert.Equal("name f", match.Value);
		Assert.Equal(1, Asks(type));
	}

	[Fact]
	public void A_guard_handed_a_built_value_is_asked_where_it_stands()
	{
		// Asking for the value is where what building it threw is thrown, which a reading that left first would not.
		var (_, source) = Compiled(
			"""
			trivia = { ' '* }
			namespace Lexical
			{
				trivia = none
				Digits = ['0'..'9']+
			}
			Start : @int = n: Number & when @(n > 0) & '(' & ')' => @(n)
			Number : @int = d: Lexical.Digits => @(int.Parse(d))
			parse Start
			""", "", lexical: true);

		Assert.DoesNotContain(TokenFirst, source, StringComparison.Ordinal);
	}

	[Fact]
	public void Over_characters_the_guard_is_asked_where_it_stands()
	{
		// A token there is no one comparison, and trivia stands before it: the guard is asked as it always was.
		var (type, source) = Compiled(Either, Host, lexical: false);

		Assert.DoesNotContain("failure.Quiet && (", source, StringComparison.Ordinal);

		var match = Read(type, "f");

		Assert.Equal("name f", match.Value);
		Assert.Equal(1, Asks(type));
	}

	static (Type Type, string Source) Compiled(string grammar, string host, bool lexical)
	{
		var compiled = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = lexical,
		});

		EmittedCode.Quiet(compiled.Diagnostics);

		var source = compiled.Sources[0].Text;

		Assert.Equal(lexical, source.Contains("Tokenize_DotGram(", StringComparison.Ordinal));

		return (EmittedCode.Compile(source, declarationMembers: host).GetType("Grammar")!, source);
	}

	/// <summary>One reading, with the count of what the guard was asked begun again before it.</summary>
	static (bool IsSuccess, object? Value, string? Error, long Position) Read(Type type, string input)
	{
		type.GetField("Asks")?.SetValue(null, 0);

		return EmittedCode.Match(type.Assembly, "Grammar", "TryParseStart", input);
	}

	static int Asks(Type type)
	{
		return (int)type.GetField("Asks")!.GetValue(null)!;
	}
}
