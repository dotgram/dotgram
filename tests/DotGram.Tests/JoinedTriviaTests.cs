using System;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What trivia gives in a string rule (docs/syntax.md §4.1 case 4): the text between two pieces that give any is the input
/// from the end of the first piece's own reading to the start of the second, and nothing stands before the first of them or
/// after the last. A string over text alone is the text it matched, as it was in 0.3.0. Trivia a joined rule reads after
/// its last piece is not its text, and is its caller's where a piece of the caller's follows. Over tokens the text between
/// two pieces is the input between their tokens, which is the same text: a grammar gives the same either way.
/// </summary>
public sealed class JoinedTriviaTests
{
	const string Spaces = "trivia = { ' '* }\n";

	/// <summary>A string rule that builds its value from the word it reads.</summary>
	const string Built = "Word : @string = c: ['a'..'z']+ => @(\"W:\" + c.ToString())\n";

	/// <summary>The examples over characters, under every carrier: the grammar, the input, the value, and the carrier.</summary>
	public static TheoryData<string, string, string, CarrierKind, bool> Examples
	{
		get
		{
			var data = new TheoryData<string, string, string, CarrierKind, bool>();

			foreach (var (grammar, input, value) in Rows)
				foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Deferred, CarrierKind.Immediate })
					foreach (var direct in new[] { true, false })
						data.Add(grammar, input, value, carrier, direct);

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

		// Trivia a nested string reads after its last piece is the text between it and what its caller reads next, and a
		// piece that reads nothing stands where it is read: the trivia on its two sides is given once.
		(Spaces + Built + "Start = Word & ('<' & Start & '>')?", "a < b >", "W:a < W:b >"),
		(Spaces + Built + "Start = Word & ('<' & Start & '>')?", "a < b < c > >", "W:a < W:b < W:c > >"),
		(Spaces + Built + "T : @string = Word & ('<' & Word & '>')?\nStart = '(' & T & ')'", "( a )", "( W:a )"),
		(Spaces + Built + "T = Word & ('<' & Word & '>')?\nStart = '(' & T & ')'", "( a )", "( W:a )"),
		(Spaces + Built + "P = Word & ';'?\nStart = '<' & P* & '>'", "<  a ;  b  >", "<  W:a ;  W:b  >"),
		(Spaces + Built + "Bare = ['a'..'z']+\nStart = '[' & (Word & Bare?)* & ']'", "[ a  b c  ]", "[ W:a  b W:c  ]"),
		(Spaces + Built + "Start = Word & ((Word & ',')+ & ';')*", "a  b , c ,  ;  d ,;", "W:a  W:b , W:c ,  ;  W:d ,;"),
		(Spaces + Built + "M : @string = when @(true) => @(\"M\")\nStart = Word & M & Word", "a  b", "W:a  MW:b"),

		// A string reached through an untyped rule read in place, or a template, hands on the trivia after its last piece too;
		// a last piece that reads nothing stands after the trivia before it.
		(Spaces + Built + "T : @string = Word & '!'?\n" + "U = T\nStart = '(' & U & ')'", "( a )", "( W:a )"),
		(Spaces + Built + "T : @string = Word & '!'?\n" + "U = T & ','?\nStart = '(' & U & ')'", "( a  )", "( W:a  )"),
		(Spaces + Built + "T : @string = Word & '!'?\n" + "U = T & ','?\nStart = '(' & U & ')'", "( a  , )", "( W:a  , )"),
		(Spaces + Built + "T : @string = Word & '!'?\n" + "U = T & ','?\nStart = '(' & (U & U)* & ')'", "( a  , b ! , )", "( W:a  , W:b ! , )"),
		(Spaces + Built + "T : @string = Word & '!'?\n" + "B = T\nA : @string = '<' & B & '>'\nStart = '(' & A & ')'", "( < a > )", "( < W:a > )"),
		(Spaces + Built + "L(x) : @string = x & '!'?\nStart = '(' & L(Word) & ')'", "( a )", "( W:a )"),
		(Spaces + Built + "L(x) : @string = x & '!'?\nStart = '(' & L(Word)* & ')'", "( a  b ! )", "( W:a  W:b ! )"),
		(Spaces + Built + "M : @string = when @(true) => @(\"M\")\nT4 : @string = Word & M\nStart = '(' & T4 & ')'", "( a )", "( W:a M)"),
		(Spaces + Built + "M : @string = when @(true) => @(\"M\")\nT4 : @string = Word & M\nStart = '(' & T4 & ')'", "( a  )", "( W:a  M)"),

		// A name a guard reads on such a string is its text, the trivia after its last piece left out, and the join has that
		// trivia between it and the next piece.
		(Spaces + Built + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & ',' & when @(w.Length > 0))* & '>'", "< a  , b ! ,>", "< W:a  , W:b ! ,>"),
		(Spaces + Built + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & ',')* & '>' & when @(w != null)", "< a , b ! ,>", "< W:a , W:b ! ,>"),
		(Spaces + Built + "T : @string = Word & '!'?\n" + "Start : @string = '<' & w: T & '>' & when @(w == \"W:a\")", "< a  >", "< W:a  >"),

		// The same where the turns are read in more than one way, and the pieces gathered in the order they were read.
		(Spaces + Built + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & (',' | ';'))* & '>' & when @(w != null)", "< a  , b ! ;>", "< W:a  , W:b ! ;>"),
		(Spaces + Built + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & (',' | ';') & when @(w.Length > 0))* & '>'", "< a  , b ! ;>", "< W:a  , W:b ! ;>"),

		// A name a switch reads, one name in two ways, and a guard as the last piece.
		(Spaces + Built + "T : @string = Word & '!'?\n" + "Start : @string = '<' & w: T & switch @(w) { case \"W:a\": '?' default: ';' } & '>'", "< a  ? >", "< W:a  ? >"),
		(Spaces + Built + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & '!' | w: T & '?') & '>' & when @(w == \"W:a\")", "< a  ? >", "< W:a  ? >"),
		(Spaces + Built + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & '!' | w: Word & '?') & '>' & when @(w != null)", "< a  ? >", "< W:a  ? >"),
		(Spaces + Built + "T3 : @string = Word & when @(true)\nStart = '(' & T3 & ')'", "( a  )", "( W:a  )"),

		// The turns of a repetition that are a choice: the trivia inside a turn gives its text. Between two turns none is read,
		// as in any rule (Choice_turns_are_read_the_same_whatever_reads_the_value).
		(Spaces + Built + "Start : @string = Word & (',' & Word | ';' & Word)*", "a, b; c", "W:a, W:b; W:c"),
		(Spaces + Built + "Start : @string = (Word & ',' | Word & ';')*", "a ,b ;", "W:a ,W:b ;"),
		(Spaces + Built + "Start : @string = (Word & ',' | Word & ';')*", "a,b;", "W:a,W:b;"),

		// A rule with no type and a piece of another type is the text it matched, as in 0.3.0.
		(Spaces + "Num : @int = d: ['0'..'9']+ => @(int.Parse(d.ToString()))\nStart = (Num & ';')* & eof", "1; 2;", "1; 2;"),
		(Spaces + Built + "Num : @int = d: ['0'..'9']+ => @(int.Parse(d.ToString()))\nStart = '<' & Word & '>' & Num", "< ab > 1", "< ab > 1"),
	];

	[Theory]
	[MemberData(nameof(Examples))]
	public void Trivia_gives_its_text_between_two_pieces_and_nothing_at_the_edges(string grammar, string input, string value, CarrierKind carrier, bool direct)
	{
		var result = GramCompiler.Compile(
			grammar + "\nparse Start\nparse Start as Streamed stream",
			new GramCompilerOptions { ClassName = "Grammar", Carrier = carrier, Direct = direct, CSharpScanner = RoslynCSharpScanner.Instance });

		// A stream read beside a direct reading is told that a refusal in a long run of a rule takes time (GRAM5022).
		EmittedCode.Quiet(result.Diagnostics, "GRAM4052", "GRAM5022");

		CollectibleContext.Run(
			nameof(JoinedTriviaTests),
			EmittedCode.Image(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text)),
			assembly =>
			{
				var (isSuccess, parsed, error, _) = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

				Assert.True(isSuccess, error);
				Assert.Equal(value, parsed);

				// And read from a stream, the same.
				var form  = assembly.GetType("Grammar")!.GetMethods().First(static one => one.Name == "TryStreamed" && one.GetParameters()[0].ParameterType == typeof(System.IO.TextReader));
				var match = form.Invoke(null, [
					new System.IO.StringReader(input),
					.. form.GetParameters().Skip(1).Select(static one => one.HasDefaultValue ? one.DefaultValue : null)])!;

				Assert.True((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!);
				Assert.Equal(value, match.GetType().GetProperty("Value")!.GetValue(match));
			});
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
					data.Add(tokens + "P = Word & ';'?\nStart = '<' & P* & '>'", "<  a ;  b  >", "<  W:a ;  W:b  >", carrier, direct);
					data.Add(tokens + "T = Word & ('<' & Word & '>')?\nStart = '(' & T & ')'", "( a )", "( W:a )", carrier, direct);
					data.Add(tokens + "T : @string = Word & ('<' & Word & '>')?\nStart = '(' & T & ')'", "( a )", "( W:a )", carrier, direct);
					data.Add(tokens + "Start = Word & ((Word & ',')+ & ';')*", "a  b , c ,  ;  d ,;", "W:a  W:b , W:c ,  ;  W:d ,;", carrier, direct);
					data.Add(tokens + "Start = '[' & (Word & Bare?)* & ']'", "[ a  b c  ]", "[ W:a  b W:c  ]", carrier, direct);
					data.Add(tokens + "Start : @string = '<' & (w: Word & (',' | ';'))* & '>' & when @(w != null)", "< ab , cd; >", "< W:ab , W:cd; >", carrier, direct);
					data.Add(tokens + "M : @string = when @(true) => @(\"M\")\nStart = Word & M & Word", "a  b", "W:a  MW:b", carrier, direct);

					data.Add(tokens + "T : @string = Word & '!'?\n" + "U = T\nStart = '(' & U & ')'", "( a )", "( W:a )", carrier, direct);
					data.Add(tokens + "T : @string = Word & '!'?\n" + "U = T & ','?\nStart = '(' & U & ')'", "( a  )", "( W:a  )", carrier, direct);
					data.Add(tokens + "T : @string = Word & '!'?\n" + "U = T & ','?\nStart = '(' & U & ')'", "( a  , )", "( W:a  , )", carrier, direct);
					data.Add(tokens + "T : @string = Word & '!'?\n" + "U = T & ','?\nStart = '(' & (U & U)* & ')'", "( a  , b ! , )", "( W:a  , W:b ! , )", carrier, direct);
					data.Add(tokens + "T : @string = Word & '!'?\n" + "B = T\nA : @string = '<' & B & '>'\nStart = '(' & A & ')'", "( < a > )", "( < W:a > )", carrier, direct);
					data.Add(tokens + "L(x) : @string = x & '!'?\nStart = '(' & L(Word) & ')'", "( a )", "( W:a )", carrier, direct);
					data.Add(tokens + "L(x) : @string = x & '!'?\nStart = '(' & L(Word)* & ')'", "( a  b ! )", "( W:a  W:b ! )", carrier, direct);
					data.Add(tokens + "M : @string = when @(true) => @(\"M\")\nT4 : @string = Word & M\nStart = '(' & T4 & ')'", "( a )", "( W:a M)", carrier, direct);
					data.Add(tokens + "M : @string = when @(true) => @(\"M\")\nT4 : @string = Word & M\nStart = '(' & T4 & ')'", "( a  )", "( W:a  M)", carrier, direct);

					data.Add(tokens + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & ',' & when @(w.Length > 0))* & '>'", "< a  , b ! ,>", "< W:a  , W:b ! ,>", carrier, direct);
					data.Add(tokens + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & ',')* & '>' & when @(w != null)", "< a , b ! ,>", "< W:a , W:b ! ,>", carrier, direct);
					data.Add(tokens + "T : @string = Word & '!'?\n" + "Start : @string = '<' & w: T & '>' & when @(w == \"W:a\")", "< a  >", "< W:a  >", carrier, direct);

					data.Add(tokens + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & (',' | ';'))* & '>' & when @(w != null)", "< a  , b ! ;>", "< W:a  , W:b ! ;>", carrier, direct);
					data.Add(tokens + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & (',' | ';') & when @(w.Length > 0))* & '>'", "< a  , b ! ;>", "< W:a  , W:b ! ;>", carrier, direct);

					data.Add(tokens + "T : @string = Word & '!'?\n" + "Start : @string = '<' & w: T & switch @(w) { case \"W:a\": '?' default: ';' } & '>'", "< a  ? >", "< W:a  ? >", carrier, direct);
					data.Add(tokens + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & '!' | w: T & '?') & '>' & when @(w == \"W:a\")", "< a  ? >", "< W:a  ? >", carrier, direct);
					data.Add(tokens + "T : @string = Word & '!'?\n" + "Start : @string = '<' & (w: T & '!' | w: Word & '?') & '>' & when @(w != null)", "< a  ? >", "< W:a  ? >", carrier, direct);
					data.Add(tokens + "T3 : @string = Word & when @(true)\nStart = '(' & T3 & ')'", "( a  )", "( W:a  )", carrier, direct);
				}

			return data;
		}
	}

	/// <summary>
	/// The grammars over tokens whose turns are a choice, with no seam between two turns (§4.5): the grammar, an input and
	/// its value, and an input with trivia between two turns, which the reading over characters refuses.
	/// </summary>
	public static TheoryData<string, string, string, string, CarrierKind, bool> ChoiceTurns
	{
		get
		{
			const string tokens =
				"using Lexical;\n" + Spaces + "namespace Lexical\n{\n\ttrivia = none\n\tWord : @string = c: ['a'..'z']+ => @(\"W:\" + c.ToString())\n" +
				"}\n";

			var data = new TheoryData<string, string, string, string, CarrierKind, bool>();

			foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Deferred, CarrierKind.Immediate })
				foreach (var direct in new[] { true, false })
				{
					data.Add(tokens + "Start : @string = '<' & (w: Word & ',' | v: Word & ';')* & '>' & when @(w.Length + v.Length > 0)", "< a ,b ; >", "< W:a ,W:b ; >", "< a , b ; >", carrier, direct);
					data.Add(tokens + "Start : @string = Word & (',' & Word | ';' & Word)*", "a , b; c", "W:a , W:b; W:c", "a , b ; c", carrier, direct);
					data.Add(tokens + "Start : @string = (Word & ',' | Word & ';')*", "a ,b ;", "W:a ,W:b ;", "a , b ;", carrier, direct);
					data.Add(tokens + "Start : @string = (Word & ',' | Word & ';')*", "a,b;", "W:a,W:b;", "a, b;", carrier, direct);
				}

			return data;
		}
	}

	/// <summary>
	/// Turns that are a choice meet with no seam between them, over tokens as over characters: the reading over tokens
	/// has no single answer for the first turn, which a seam stands before, and the later ones, which touch the turn
	/// before, where each turn is a piece of a joined string, so the grammar is read over characters (GRAM5004). It
	/// reads what it read over tokens where the turns touch, and refuses trivia between two of them, which over tokens
	/// it read.
	/// </summary>
	[Theory]
	[MemberData(nameof(ChoiceTurns))]
	public void Over_tokens_turns_of_a_choice_touch(string grammar, string input, string value, string spaced, CarrierKind carrier, bool direct)
	{
		var result = GramCompiler.Compile(
			grammar + "\nparse Start",
			new GramCompilerOptions { ClassName = "Grammar", Lexical = true, Carrier = carrier, Direct = direct, CSharpScanner = RoslynCSharpScanner.Instance });

		Assert.DoesNotContain(result.Diagnostics, static one => one.Id == "GRAM5004");
		Assert.Contains(result.Sources, static one => one.Text.Contains("Tokenize_DotGram"));

		CollectibleContext.Run(
			nameof(JoinedTriviaTests),
			EmittedCode.Image(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text)),
			assembly =>
			{
				var (isSuccess, parsed, error, _) = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

				Assert.True(isSuccess, error);
				Assert.Equal(value, parsed);
				Assert.False(EmittedCode.Match(assembly, "Grammar", "TryParseStart", spaced).IsSuccess);
			});
	}

	[Theory]
	[MemberData(nameof(OverTokens))]
	public void Over_tokens_trivia_between_two_pieces_is_the_input_between_their_tokens(string grammar, string input, string value, CarrierKind carrier, bool direct)
	{
		var result = GramCompiler.Compile(
			grammar + "\nparse Start",
			new GramCompilerOptions { ClassName = "Grammar", Lexical = true, Carrier = carrier, Direct = direct, CSharpScanner = RoslynCSharpScanner.Instance });

		EmittedCode.Quiet(result.Diagnostics, "GRAM4018");

		CollectibleContext.Run(
			nameof(JoinedTriviaTests),
			EmittedCode.Image(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text)),
			assembly =>
			{
				var (isSuccess, parsed, error, _) = EmittedCode.Match(assembly, "Grammar", "TryParseStart", input);

				Assert.True(isSuccess, error);
				Assert.Equal(value, parsed);
			});
	}

	/// <summary>
	/// A rule reads the same input whatever reads its value: a choice of turns is read with no trivia between two turns in a
	/// string that joins its pieces, as in a rule that builds a number and in one whose names a guard reads (as in 0.3.0).
	/// </summary>
	[Theory]
	[InlineData("a,b;c", true)]
	[InlineData("a, b; c", true)]
	[InlineData("a ,b", true)]
	[InlineData("a,b ;c", false)]
	[InlineData("a , b ; c", false)]
	public void Choice_turns_are_read_the_same_whatever_reads_the_value(string input, bool read)
	{
		const string body = "Word & (',' & Word | ';' & Word)*";

		foreach (var grammar in new[]
		{
			"Start : @string = " + body,
			"Start : @int = " + body + " => @(1)",
			"Start = w: Word & (',' & Word | ';' & Word)* & when @(w != null)",
			"S = " + body + "\nStart : @int = S => @(1)",
		})
		{
			var result = GramCompiler.Compile(
				Spaces + Built + grammar + "\nparse Start", new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance });

			EmittedCode.Quiet(result.Diagnostics, "GRAM4052");

			CollectibleContext.Run(
				nameof(JoinedTriviaTests),
				EmittedCode.Image(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text)),
				assembly =>
				{
					Assert.True(read == EmittedCode.Match(assembly, "Grammar", "TryParseStart", input).IsSuccess, grammar + " on '" + input + "'");
				});
		}
	}

	/// <summary>
	/// A name a guard reads on a joined string is the string's value, the trivia after its last piece left out, over characters
	/// as over tokens: the guard says the same in both.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void A_guard_reads_a_part_as_its_value_without_the_trivia_after_it(bool lexical)
	{
		var grammar = (lexical
				? "using Lexical;\n" + Spaces + "namespace Lexical\n{\n\ttrivia = none\n\tWord : @string = c: ['a'..'z']+ => @(\"W:\" + c.ToString())\n}\n"
				: Spaces + Built) +
			"T : @string = Word & '!'?\nStart : @string = '<' & w: T & '>' & when @(w == \"W:a\")\nparse Start";

		var result = GramCompiler.Compile(grammar, new GramCompilerOptions { ClassName = "Grammar", Lexical = lexical, CSharpScanner = RoslynCSharpScanner.Instance });

		EmittedCode.Quiet(result.Diagnostics, "GRAM4052", "GRAM4018");

		CollectibleContext.Run(
			nameof(JoinedTriviaTests),
			EmittedCode.Image(result.Sources[0].Text, sourceParts: result.Sources.Skip(1).Select(static one => one.Text)),
			assembly =>
			{
				Assert.Equal("< W:a  >", EmittedCode.Match(assembly, "Grammar", "TryParseStart", "< a  >").Value);
				Assert.False(EmittedCode.Match(assembly, "Grammar", "TryParseStart", "< b  >").IsSuccess);
			});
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
	/// Trivia a joined string reads after its last piece, before a tail that read nothing, is at its edge and gives nothing
	/// in its own value: in an element of an array, and in a published rule. A caller that reads more of its own after it
	/// has it between the two pieces, as over tokens. A string over text alone is the text it matched, that trivia included,
	/// as in 0.3.0.
	/// </summary>
	[Fact]
	public void Trivia_read_after_the_last_piece_is_at_the_edge()
	{
		Assert.Equal(["W:a", "W:b<W:c >"], (string[])Parsed(Spaces + Built + "T : @string = Word & ('<' & Word & '>')?\nStart : @string[] = T & ';' & T", "a ; b<c >", lexical: false)!);
		Assert.Equal(["a ", "b<c >"], (string[])Parsed(Spaces + "Name = { ['a'..'z']+ }\nT : @string = Name & ('<' & Name & '>')?\nStart : @string[] = T & ';' & T", "a ; b<c >", lexical: false)!);
		Assert.Equal("W:a", Parsed(Spaces + Built + "Start = Word & ('<' & Word & '>')?", "a  ", lexical: false));
		Assert.Equal("W:a < W:b < W:c > >", Parsed(Spaces + Built + "Start = Word & ('<' & Start & '>')?", "a < b < c > >", lexical: false));
		Assert.Equal("W:a < W:b >", Parsed(Spaces + Built + "Start = Word & ('<' & Start & '>')?", "a < b >", lexical: false));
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
