using System;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What trivia gives in a string rule (docs/syntax.md §4.1 case 4): its text where it stands between two pieces that give
/// any, and nothing before the first of them or after the last. A string over text alone is the text it matched, as it was
/// in 0.3.0, and one that joins a built piece keeps the trivia between its pieces. Over tokens the text between two
/// pieces is the input between the two tokens, so a grammar gives the same over tokens as over characters, but for trivia
/// a joined rule reads after its last piece, which over characters is not between its caller's pieces.
/// </summary>
public sealed class JoinedTriviaTests
{
	const string Spaces = "trivia = { ' '* }\n";

	/// <summary>A string rule that builds its value from the word it reads.</summary>
	const string Built = "Word : @string = c: ['a'..'z']+ => @(\"W:\" + c.ToString())\n";

	/// <summary>The examples over characters: the grammar, the input, and the value.</summary>
	public static TheoryData<string, string, string> Examples
	{
		get
		{
			var data = new TheoryData<string, string, string>();

			foreach (var (grammar, input, value) in Rows)
				data.Add(grammar, input, value);

			return data;
		}
	}

	static readonly (string Grammar, string Input, string Value)[] Rows =
	[
		// Nothing builds: the text the rule matched, as in 0.3.0, with the trivia around a whole parse left out.
		(Spaces + "Word = { ['a'..'z']+ }\nStart = Word & '=' & Word", "a =  b", "a =  b"),
		(Spaces + "Word = { ['a'..'z']+ }\nStart = Word & '=' & Word", "  a = b  ", "a = b"),
		(Spaces + "Word = { ['a'..'z']+ }\nStart = Word & '=' & Word", "a=b", "a=b"),
		(Spaces + "wordboundary = ['a'..'z']\nName = { ['a'..'z']+ }\nStart = \"if\" & Name", "if x", "if x"),
		(Spaces + "Name = { ['a'..'z']+ }\nStart = Name & ('<' & Start & (',' & Start)* & '>')?", "list<list<int> >", "list<list<int> >"),
		(Spaces + "Name = { ['a'..'z']+ }\nStart = Name & ('<' & Start & (',' & Start)* & '>')?", "list<list<int>>", "list<list<int>>"),
		(Spaces + "Ident = ['a'..'z']+\nStart : @string = Ident & '.' & Ident", "a . b", "a . b"),

		// A built piece: the trivia between two pieces gives its text, the trivia at the edges nothing.
		(Spaces + Built + "Start = '<' & Word & '>'", "< ab >", "< W:ab >"),
		(Spaces + Built + "Start = Word & '=' & Word", "a =  b", "W:a =  W:b"),
		(Spaces + Built + "Start = Word & '=' & Word", "  a = b  ", "W:a = W:b"),
		(Spaces + Built + "Lex(item) : item = trivia & item\nStart : Word = Lex(Word)", " ab", "W:ab"),

		// Nested joins: a string rule inside another gives its own value, and the trivia around it is its caller's.
		(Spaces + Built + "In = Word & ',' & Word\nStart = Word & '(' & In & ')'", "a ( b , c )", "W:a ( W:b , W:c )"),
		(Spaces + Built + "In : @string = Word & ',' & Word\nStart = Word & '(' & In & ')'", "a ( b , c )", "W:a ( W:b , W:c )"),

		// A piece that read nothing: the trivia on both sides of it is the trivia between the pieces around it.
		(Spaces + Built + "Start = Word & '-'? & Word", "a  b", "W:a  W:b"),
		(Spaces + Built + "Start = Word & '-'? & Word", "a - b", "W:a - W:b"),

		// The turns of a repetition: the trivia between two of them, and between the turns and what stands around them.
		(Spaces + Built + "Start = Word*", "a b  c", "W:a W:b  W:c"),
		(Spaces + Built + "Start = Word{3}", "a b  c", "W:a W:b  W:c"),
		(Spaces + Built + "Start = Word & (',' & Word)*", "a , b ,c", "W:a , W:b ,W:c"),
		(Spaces + Built + "Start = '[' & (Word & ';')* & ']'", "[ a ; b; ]", "[ W:a ; W:b; ]"),
		(Spaces + Built + "Start = '[' & (Word & ';')* & ']'", "[  ]", "[  ]"),

		// A repetition whose turns hold a name a guard reads: joined turn by turn, or gathered where a turn is read more than
		// one way.
		(Spaces + Built + "Start : @string = '<' & (w: Word & ',' & when @(w.Length > 0))* & '>'", "< ab , cd ,>", "< W:ab , W:cd ,>"),
		(Spaces + Built + "Start : @string = '<' & (w: Word & (',' | ';'))* & '>' & when @(w != null)", "< ab , cd; >", "< W:ab , W:cd; >"),

		// A rule with no type and a piece of another type is the text it matched, as in 0.3.0.
		(Spaces + "Num : @int = d: ['0'..'9']+ => @(int.Parse(d.ToString()))\nStart = (Num & ';')* & eof", "1; 2;", "1; 2;"),
		(Spaces + Built + "Num : @int = d: ['0'..'9']+ => @(int.Parse(d.ToString()))\nStart = '<' & Word & '>' & Num", "< ab > 1", "< ab > 1"),
	];

	[Theory]
	[MemberData(nameof(Examples))]
	public void Trivia_gives_its_text_between_two_pieces_and_nothing_at_the_edges(string grammar, string input, string value)
	{
		Assert.Equal(value, Parsed(grammar, input, lexical: false));
	}

	/// <summary>The grammars over tokens whose terminals are tokens of their own: the grammar, the input and the value.</summary>
	public static TheoryData<string, string, string, CarrierKind, bool> OverTokens
	{
		get
		{
			const string tokens =
				"using Lexical;\n" + Spaces + "namespace Lexical\n{\n\ttrivia = none\n\tWord : @string = c: ['a'..'z']+ => @(\"W:\" + c.ToString())\n" +
				"\tBare = ['a'..'z']+\n}\n";

			var data = new TheoryData<string, string, string, CarrierKind, bool>();

			foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Deferred, CarrierKind.Immediate })
				foreach (var direct in new[] { true, false })
				{
					data.Add(tokens + "Start = '<' & Word & '>'", "< ab >", "< W:ab >", carrier, direct);
					data.Add(tokens + "Start = Word & '=' & Word", "  a =  b  ", "W:a =  W:b", carrier, direct);
					data.Add(tokens + "Start = Word & '-'? & Word", "a   b", "W:a   W:b", carrier, direct);
					data.Add(tokens + "Start = '[' & (Word & ';')* & ']'", "[ a ; b; ]", "[ W:a ; W:b; ]", carrier, direct);
					data.Add(tokens + "Start = '[' & (Word & ';')* & ']'", "[  ]", "[  ]", carrier, direct);
					data.Add(tokens + "Start = Word & (',' & Bare)*", "a ,  b ,c", "W:a ,  b ,c", carrier, direct);
					data.Add(tokens + "Start = Bare & '=' & Bare", "a  = b", "a  = b", carrier, direct);
					data.Add(tokens + "Start = Word & ('<' & Word & '>')?", "a  ", "W:a", carrier, direct);
					data.Add(tokens + "Start = Word & ('<' & Start & '>')?", "a < b >", "W:a < W:b >", carrier, direct);
					data.Add(tokens + "Start = Bare & ('<' & Start & '>')?", "a < b >", "a < b >", carrier, direct);
				}

			return data;
		}
	}

	[Theory]
	[MemberData(nameof(OverTokens))]
	public void Over_tokens_trivia_between_two_pieces_is_the_input_between_their_tokens(string grammar, string input, string value, CarrierKind carrier, bool direct)
	{
		var result = GramCompiler.Compile(
			grammar + "\nparse Start",
			new GramCompilerOptions { ClassName = "Grammar", Lexical = true, Carrier = carrier, Direct = direct, CSharpScanner = RoslynCSharpScanner.Instance });

		EmittedCode.Quiet(result.Diagnostics, "GRAM4018");

		var assembly = EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));

		var (isSuccess, parsed, error, _) = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		Assert.True(isSuccess, error);
		Assert.Equal(value, parsed);
	}

	/// <summary>Over tokens: the text between two tokens of a string rule over text alone, and of one that joins a built piece.</summary>
	[Theory]
	[InlineData("16 kb", "16 kb")]
	[InlineData("1MB", "1MB")]
	[InlineData("16   KB", "16   KB")]
	public void Over_tokens_a_string_is_the_input_between_its_tokens(string input, string value)
	{
		const string grammar =
			"namespace Lex\n{\n\ttrivia = none\n\n\tNumber = ['0'..'9']+\n}\n\n" +
			Spaces + "wordboundary = ['A'..'Z' | 'a'..'z' | '0'..'9']\n\nSize = Lex.Number & (\"MB\"i | \"KB\"i)";

		Assert.Equal(value, Parsed(grammar.Replace("Size", "Start", StringComparison.Ordinal), input, lexical: true));
	}

	/// <summary>
	/// Trivia a joined string reads after its last piece, before a tail that read nothing, is at its edge and gives nothing:
	/// in an element of an array, in a published rule, and in a rule that a caller reads before more of its own. The last
	/// leaves the caller nothing between the two pieces either, since the trivia was read by the rule it called; over tokens
	/// the caller has the input between the two tokens (<see cref="OverTokens"/>). A string over text alone is the text it
	/// matched, that trivia included, as in 0.3.0.
	/// </summary>
	[Fact]
	public void Trivia_read_after_the_last_piece_is_at_the_edge()
	{
		Assert.Equal(["W:a", "W:b<W:c >"], (string[])Parsed(Spaces + Built + "T : @string = Word & ('<' & Word & '>')?\nStart : @string[] = T & ';' & T", "a ; b<c >", lexical: false)!);
		Assert.Equal(["a ", "b<c >"], (string[])Parsed(Spaces + "Name = { ['a'..'z']+ }\nT : @string = Name & ('<' & Name & '>')?\nStart : @string[] = T & ';' & T", "a ; b<c >", lexical: false)!);
		Assert.Equal("W:a", Parsed(Spaces + Built + "Start = Word & ('<' & Word & '>')?", "a  ", lexical: false));
		Assert.Equal("W:a < W:b < W:c> >", Parsed(Spaces + Built + "Start = Word & ('<' & Start & '>')?", "a < b < c > >", lexical: false));
		Assert.Equal("W:a < W:b>", Parsed(Spaces + Built + "Start = Word & ('<' & Start & '>')?", "a < b >", lexical: false));
		Assert.Equal("a < b < c > >", Parsed(Spaces + "Name = { ['a'..'z']+ }\nStart = Name & ('<' & Start & '>')?", "a < b < c > >", lexical: false));
	}

	/// <summary>Over bytes a string over text alone is the bytes it matched, the trivia between its pieces included.</summary>
	[Fact]
	public void Over_bytes_a_string_over_text_alone_is_the_bytes_it_matched()
	{
		var result = GramCompiler.Compile(
			Spaces + "Ident = ['a'..'z']+\nStart : @string = Ident & '.' & Ident\nparse Start as By stream bytes\nparse Start",
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance });

		EmittedCode.Quiet(result.Diagnostics);

		var type  = EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text)).GetType("Grammar")!;
		var form  = type.GetMethods().First(static one => one.Name == "TryBy" && one.GetParameters()[0].ParameterType == typeof(System.IO.Stream));
		var match = form.Invoke(null, [
			new System.IO.MemoryStream(Encoding.UTF8.GetBytes(" a . b ")),
			.. form.GetParameters().Skip(1).Select(static one => one.HasDefaultValue ? one.DefaultValue : null)])!;

		Assert.True((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!);
		Assert.Equal("a . b", Encoding.UTF8.GetString((byte[])match.GetType().GetProperty("Value")!.GetValue(match)!));
	}

	static object? Parsed(string grammar, string input, bool lexical)
	{
		var result = GramCompiler.Compile(
			grammar + "\nparse Start",
			new GramCompilerOptions { ClassName = "Grammar", Lexical = lexical, CSharpScanner = RoslynCSharpScanner.Instance });

		EmittedCode.Quiet(result.Diagnostics, "GRAM4052");

		var assembly = EmittedCode.Compile(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text));

		var (isSuccess, value, error, _) = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

		Assert.True(isSuccess, error);

		return value;
	}
}
