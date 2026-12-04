using System;
using System.Collections;
using System.Linq;

using DotGram.Grammar;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The value of a rule without <c>=&gt;</c>, by the rule of its type (§4.1): a string is its pieces joined, a span the
/// bounds of what it matched, an array the values of the calls of its element type, any other type the one call of its
/// type on each route or the constructor its names fill; a left-recursive rule is its seed and its steps.
/// </summary>
/// <remarks>
/// The grammars a left-recursive rule broke on before: a generator crash for a left-recursive span and array, a
/// construction the C# compiler refused for a string typed by a string rule and for a rule typed by a generated one.
/// </remarks>
public sealed class ComposedValueTests
{
	const string Item = "\nItem : @string = n: Num => @(\"<\" + n + \">\")\nNum : string = ['0'..'9']+";

	/// <summary>Names change nothing in a span: one nothing reads is not held to one type, as one a guard reads is.</summary>
	[Fact]
	public void A_span_does_not_check_a_name_nothing_reads()
	{
		Assert.Equal("[0..6)", Parsed(
			"Start : @string = s: Sum & eof => @(s.ToString())\n" +
			"Sum : Span = n: Num & '<' & w: Span & '>' & when @(n.Length > 0) | n: Num & '!' & (',' & w: Span)* & '#'\n" +
			"Span : @SourceSpan = ['a'..'z']{2}\nNum = ['0'..'9']{2}",
			"12<ab>"));
	}

	/// <summary>A route that names nothing the construction takes leaves the rule unbuilt, even where it names something else.</summary>
	[Fact]
	public void A_route_that_names_nothing_the_construction_takes_is_told()
	{
		var found = Refused("Start : P = '<' & x: Num & '>' | a: Num & '=' & b: Num\nP = a: Num & '=' & b: Num\nQ = p: P\nNum : string = ['0'..'9']+");

		Assert.Contains("does not capture 'a'", found.Message, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("1.", "[0..1)")]
	[InlineData("1+2.", "[0..3)")]
	public void A_left_recursive_span_is_its_own_bounds(string input, string expected)
	{
		Assert.Equal(expected, Parsed(
			"Start : @string = s: Sum & '.' & eof => @(s.ToString())\nSum : @SourceSpan = Num | Sum & '+' & Num\nNum = ['0'..'9']+",
			input));
	}

	/// <summary>The value so far of a step is the elements so far: a call of the array's own type gives its elements in place.</summary>
	[Theory]
	[InlineData("L : @string[] = Item | L & ',' & Item", "1", "<1>")]
	[InlineData("L : @string[] = Item | L & ',' & Item", "1,2", "<1>,<2>")]
	[InlineData("L : @string[] = Item & (',' & L)?", "1,2", "<1>,<2>")]
	[InlineData("L : @string[] = Item & (',' & L)?", "1,2,3", "<1>,<2>,<3>")]
	public void An_array_of_its_own_type_gives_its_elements_in_place(string rule, string input, string expected)
	{
		Assert.Equal(expected, Parsed("Start : @string = s: L & eof => @(string.Join(\",\", s))\n" + rule + Item, input));
	}

	[Theory]
	[InlineData("1", "<1>")]
	[InlineData("1+2", "<1>+<2>")]
	[InlineData("1+2+3", "<1>+<2>+<3>")]
	public void A_left_recursive_string_joins_its_steps(string input, string expected)
	{
		Assert.Equal(expected, Parsed("Start : @string = s: Sum & eof => @(s)\nSum : Item = Item | Sum & '+' & Item" + Item, input));
	}

	/// <summary>The seed is built from its names, and the step hands the value so far on.</summary>
	[Theory]
	[InlineData("1=2", "1=2")]
	[InlineData("1=2+3", "1=2")]
	[InlineData("1=2+3+4", "1=2")]
	public void A_rule_of_a_generated_type_builds_its_seed_and_hands_it_on(string input, string expected)
	{
		Assert.Equal(expected, Parsed(
			"Start : @string = e: E & eof => @(e.A + \"=\" + e.B)\nE : P = E & '+' & Num | a: Num & '=' & b: Num\n" +
			"P = a: Num & '=' & b: Num\nQ = p: P\nNum : string = ['0'..'9']+",
			input));
	}

	/// <summary>
	/// A rule of another type takes the call of its type that every route reads, or else the construction its names fill on
	/// every alternative: where the recursion is not on the left, an alternative that names nothing leaves it unbuilt.
	/// </summary>
	[Fact]
	public void A_rule_built_from_names_on_some_alternatives_only_is_told()
	{
		var found = Refused(
			"E : P = @Ws & E & '+' & Num | a: Num & '=' & b: Num\nP = a: Num & '=' & b: Num\nQ = p: P\nNum : string = ['0'..'9']+");

		Assert.Contains("'E' is built by 'P(a, b)' from its names, and alternative 1 of its 2", found.Message, StringComparison.Ordinal);
		Assert.Contains("'=>", found.Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// A step that names what it reads, in a rule with no '=>': nothing is folded, so the names have nowhere to go, and the
	/// rule is refused (§4.3) rather than built from its seed with the step's names dropped.
	/// </summary>
	[Fact]
	public void A_left_recursive_step_that_names_its_operands_is_refused()
	{
		var result = Compile(
			"Start : @string = e: E & eof => @(e.A + \"=\" + e.B)\nE : P = E & '+' & a: Num & b: Num | a: Num & '=' & b: Num\n" +
			"P = a: Num & '=' & b: Num\nQ = p: P\nNum : string = ['0'..'9']\nparse Start");
		var said   = Assert.Single(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		Assert.Equal(GrammarNormalizer.UnbuiltFoldCapture, said.Id);
	}

	[Theory]
	[InlineData("Start : @string = '<' & Word & '>'", "<ab>", "<W:ab>")]
	[InlineData("Start : Word = '<' & Word & '>'", "<ab>", "<W:ab>")]
	[InlineData("Start : Word = Word & ';'", "ab;", "W:ab;")]
	[InlineData("Start : Word = Word & ' ' & Word", "ab cd", "W:ab W:cd")]
	[InlineData("Start : @string = '(' & Start & ')' | Word", "((ab))", "((W:ab))")]
	[InlineData("Start : @string = '<' & P2 & '>'\nP2 = '(' & Word & ')'", "<(ab)>", "<(W:ab)>")]
	[InlineData("Start : Word = '<' & Word? & '>'", "<>", "<>")]
	[InlineData("Start : @string = '<' & Word & (',' & Word)* & '>'", "<ab,cd>", "<W:ab,W:cd>")]
	[InlineData("Start : @string = $q: Word & ',' & $q", "ab,ab", "W:ab,ab")]
	[InlineData("Start : @string = '\"' & (Esc | Bare)* & '\"'", "\"a\\nb\"", "\"a\nb\"")]
	[InlineData("Start : @string = '-'? & Bare", "-ab", "-ab")]
	[InlineData("Start : @string = { '<' & Word & '>' }", "<ab>", "<W:ab>")]
	[InlineData("Start : @string = { '<' & Word & '>' | Bare }", "cd", "cd")]
	[InlineData("Start : @string = '<' & (Word & ',' & P(Word))? & '>'\nP(x) = '(' & x & ')'", "<>", "<>")]
	[InlineData("Start : @string = '<' & (Word & ',' & P(Word))? & '>'\nP(x) = '(' & x & ')'", "<ab,(cd)>", "<W:ab,(W:cd)>")]
	[InlineData("Start : @string = '-'? & ('<' & ('(' & Word & ')' | Bare) & '>' | Bare)", "-<(ab)>", "-<(W:ab)>")]
	[InlineData("Start : @string = '-'? & ('<' & ('(' & Word & ')' | Bare) & '>' | Bare)", "cd", "cd")]
	[InlineData("Start : @string = '<' & ?!(?!(Bare) & '#') & Bare & '>'", "<ab>", "<ab>")]
	[InlineData("Start : @string = '<' & (w: Bare & ',' & Esc)? & '>' & when @(w == null || w.Length > 0)", "<ab,\\n>", "<ab,\n>")]
	[InlineData("Start : @string = '<' & (w: Bare & ',' & Esc)? & '>' & when @(w == null || w.Length > 0)", "<>", "<>")]
	[InlineData("Start : Word = '<' & ((',' & w: P(Word))*)? & '>' & when @(w != null)\nP(x) = '(' & x & ')'", "<,(ab),(cd)>", "<,(W:ab),(W:cd)>")]
	[InlineData("Start : @string = '<' & (w: Esc & Bare)* & '>' & when @(w != null)", "<\\nab\\ncd>", "<\nab\ncd>")]
	[InlineData("trivia = [' ']*\nStart : @string = Bare & '.' & Bare", "a . b", "a . b")]
	[InlineData("trivia = [' ']*\nStart : @string = Word & '.' & Bare", "a . b", "W:a . b")]
	public void A_string_is_its_pieces_joined(string grammar, string input, string expected)
	{
		const string helpers =
			"\nWord : @string = c: ['a'..'z']+ => @(\"W:\" + c.ToString())\nBare : @string = ['a'..'z']+" +
			"\nEsc : @char = '\\\\' & 'n' => @('\\n')";

		Assert.Equal(expected, Parsed(grammar + helpers, input));
	}

	[Theory]
	[InlineData("Start : @string[] = Bare & ',' & Word", "abc,de", "abc;W:de")]
	[InlineData("Start : @string[] = Bare & (',' & Bare)*", "ab,cd", "ab;cd")]
	[InlineData("Start : @string[] = w: Word & ';' & Word", "ab;cd", "W:ab;W:cd")]
	[InlineData("Start : @string[] = Word & x: ';' & Word", "ab;cd", "W:ab;W:cd")]
	[InlineData("Start : @string[] = Line*\nLine = Bare & ';'", "a;b;", "a;b")]
	[InlineData("Start : @string[] = '<' & (',' & (P2 & ',' & Mw))* & '>'\nMw : Word = '(' & Word & ')'\nP2 = '(' & Word & ')'", "<,(ab),(cd),(ef),(gh)>", "W:ab;(W:cd);W:ef;(W:gh)")]
	[InlineData("Start : @string[] = '<' & (':' & (w: Bare & ',' & Word))+ & '>' & when @(true) | '!' & (':' & ('(' & w: Word & ')'))+ & '#'", "<:ab,cd:ef,gh>", "ab;W:cd;ef;W:gh")]
	public void An_array_collects_the_calls_of_its_element_type(string grammar, string input, string expected)
	{
		var value = Parsed(grammar + "\nWord : @string = c: ['a'..'z']+ => @(\"W:\" + c.ToString())\nBare : @string = ['a'..'z']+", input, true);

		Assert.Equal(expected, string.Join(";", ((IEnumerable)value!).Cast<object>()));
	}

	/// <summary>
	/// An option given back after its first call matched builds nothing of what it read: the values of the calls inside it are
	/// asked only where every part around them was kept. The value inside used to be cut from a start the option had set and an
	/// end it never reached, and the parse threw.
	/// </summary>
	[Theory]
	[InlineData("<>", "")]
	[InlineData("<ab,(cd)>", "W:abW:cd")]
	public void An_option_given_back_builds_nothing_it_read(string input, string expected)
	{
		Assert.Equal(expected, Parsed(
			"Start : @string = '<' & x: Part? & '>' => @(x ?? \"\")\nPart : @string = a: Word & ',' & b: Q => @(a + b)\n" +
			"Q : @string = '(' & w: Word & ')' => @(w)\nWord : @string = c: ['a'..'z']+ => @(\"W:\" + c.ToString())",
			input));
	}

	/// <summary>
	/// A repetition whose turns are read in more than one way and hold a name a guard reads is joined where it stands: the
	/// join reads no names, and the guard reads the name as it accumulates over the turns that capture it, text joined
	/// over them where the name is on a text, the strings built where it is on a built string.
	/// </summary>
	[Theory]
	[InlineData("<>", "<>")]
	[InlineData("<,(\\n),ab,(\\n)>", "<,(\n),ab,(\n)>")]
	[InlineData("<,ab,cd>", "<,ab,cd>")]
	public void A_name_a_guard_reads_in_a_turn_of_several_readings_is_read_as_it_accumulates(string input, string expected)
	{
		Assert.Equal(expected, Parsed(
			"Start : @string = '<' & (',' & ('(' & Esc & ')' | w: Bare))* & '>' & when @(w == null || w.Length % 2 == 0)" +
			"\nBare : @string = ['a'..'z']{2}\nEsc : @char = '\\\\' & 'n' => @('\\n')",
			input));
	}

	[Theory]
	[InlineData("<:>", "<:>")]
	[InlineData("<:(gh):(ij)>", "<:(W:gh):(W:ij)>")]
	[InlineData("<::(gh):>", "<::(W:gh):>")]
	public void A_name_on_a_built_string_in_an_option_of_a_turn_is_the_strings_built(string input, string expected)
	{
		Assert.Equal(expected, Parsed(
			"Start : @string = '<' & (':' & (w: Mw)?)+ & '>' & when @(w.Length < 3)\nMw : Word = '(' & Word & ')'\n" +
			"Word : @string = c: ['a'..'z']{2} => @(\"W:\" + c.ToString())",
			input));
	}

	/// <summary>A guard that reads a name on a rule read through reads its text, as the rule with no type of its own has it.</summary>
	[Theory]
	[InlineData("<,,(ab),(cd),,(ef)>", "<,,(W:ab),(W:cd),,(W:ef)>")]
	[InlineData("<,,(ab)>", "<,,(W:ab)>")]
	[InlineData("<>", "<>")]
	public void A_name_on_a_rule_read_through_holds_its_text(string input, string expected)
	{
		Assert.Equal(expected, Parsed(
			"Start : @string = '<' & (',' & (',' & w: P(Word))*)* & '>' & when @(w.Length == 0 || w.StartsWith(\"(\"))\n" +
			"P(x) = '(' & x & ')'\nWord : @string = c: ['a'..'z']{2} => @(\"W:\" + c.ToString())",
			input));
	}

	/// <summary>
	/// A span whose guard reads a name is the bounds of what it matched however long its log grows: its record was handed
	/// to the walk that builds values by where it stands in the log, which the walk took for the record's number, and an
	/// input of more than a few turns threw.
	/// </summary>
	[Theory]
	[InlineData("<:(gh):>", "[0..8)")]
	[InlineData("<:(gh):(ij)>", "[0..12)")]
	[InlineData("<:(ab):(cd):(ef):(gh):(ij):(kl)>", "[0..32)")]
	public void A_span_a_guard_reads_a_name_of_is_its_bounds_however_long(string input, string expected)
	{
		Assert.Equal(expected, Parsed(
			"Start : @SourceSpan = '<' & (':' & (w: Mids)?)+ & '>' & when @(w.Length > 0)\n" +
			"Mids : Span = '(' & Span & ')'\nSpan : @SourceSpan = ['a'..'z']{2}",
			input,
			true)?.ToString());
	}

	/// <summary>
	/// A name nothing reads is held to no type in a rule of another type, as in a string or an array: the value is the one
	/// call of the type, and the two kinds the name captures on two routes are no question. One a guard reads is.
	/// </summary>
	[Theory]
	[InlineData("<ab>7", "7")]
	[InlineData("[12]8", "8")]
	public void A_name_nothing_reads_in_a_rule_of_another_type_is_held_to_no_type(string input, string expected)
	{
		Assert.Equal(expected, Parsed(
			"Start : @int = '<' & a: Word & '>' & Num | '[' & a: Two & ']' & Num\nNum : @int = d: ['0'..'9'] => @(d[0] - '0')\n" +
			"Two : @int = d: ['0'..'9']{2} => @(d.Length)\nWord : @string = c: ['a'..'z']{2} => @(c.ToString())",
			input,
			true)?.ToString());
	}

	[Fact]
	public void A_name_a_guard_reads_in_a_rule_of_another_type_is_held_to_one_type()
	{
		var result = Compile(
			"Start : @int = '<' & a: Word & '>' & Num & when @(a != null) | '[' & a: Two & ']' & Num\n" +
			"Num : @int = d: ['0'..'9'] => @(d[0] - '0')\nTwo : @int = d: ['0'..'9']{2} => @(d.Length)\n" +
			"Word : @string = c: ['a'..'z']{2} => @(c.ToString())\nparse Start");

		Assert.Contains(result.Diagnostics, static one => one.Severity == GramSeverity.Error && one.Id == GrammarNormalizer.CaptureTypeMismatch);
	}

	/// <summary>A name inside a lookahead is refused in a string as in any rule: what a lookahead records never reaches it.</summary>
	[Fact]
	public void A_name_inside_a_lookahead_of_a_string_is_refused()
	{
		var result = Compile("Start : @string = '<' & ?!(?!(w: Bare) & '#') & Bare & '>'\nBare : @string = ['a'..'z']{2}\nparse Start");

		Assert.Contains(result.Diagnostics, static one => one.Severity == GramSeverity.Error && one.Id == GrammarNormalizer.UnbuiltCapture);
	}

	/// <summary>An element type that can hold the array itself leaves a call of the array's type with two readings.</summary>
	[Fact]
	public void A_call_that_is_an_element_and_an_array_of_them_is_told()
	{
		var found = Refused("Start : @object[] = O\nO : @object[] = w: ['a'..'z']+ => @(new object[] { w.ToString() })");

		Assert.Contains("'=>'", found.Message, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("Start : @string = '<' & Num & '>'\nNum : @int = d: ['0'..'9']+ => @(d.Length)", "'Num' is 'int'")]
	[InlineData("Start : @string = '<' & Span & '>'\nSpan : @SourceSpan = ['a'..'z']+", "'Span' is 'SourceSpan'")]
	public void A_piece_with_no_text_is_told_to_write_the_construction(string grammar, string fact)
	{
		var found = Refused(grammar);

		Assert.Contains(fact, found.Message, StringComparison.Ordinal);
		Assert.Contains("=> @(\"<\" + n + \">\")", found.Message, StringComparison.Ordinal);
	}

	/// <summary>A rule that reaches itself on the left through a rule of its own is refused rather than guessed at.</summary>
	[Fact]
	public void An_indirect_left_recursion_is_refused()
	{
		var result = Compile("Start : A = A\nA : @string = B & 'x' | 'y'\nB : @string = A & 'z' | 'w'\nparse Start");

		Assert.Contains(result.Diagnostics, static one => one.Severity == GramSeverity.Error && one.Id == GrammarNormalizer.LeftRecursion);
	}

	static GramDiagnostic Refused(string grammar)
	{
		var result = Compile(grammar + "\nparse Start");

		return Assert.Single(result.Diagnostics, static one => one.Severity == GramSeverity.Error && one.Id == GrammarNormalizer.UnbuiltConstruction);
	}

	static string? Parsed(string grammar, string input, string members = "")
	{
		return (string?)Parsed(grammar, input, true, members);
	}

	static object? Parsed(string grammar, string input, bool any, string members = "")
	{
		var result = Compile(grammar + "\nparse Start");

		// The helpers a row does not call are told unused (GRAM4018), which is no question of these.
		EmittedCode.Quiet(result.Diagnostics.Where(static one => one.Id != "GRAM4018"));

		var source = result.Sources[0].Text;

		if (members.Length > 0)
			source += "\npublic partial class Grammar { " + members + " }\n";

		var (isSuccess, value, error, _) = EmittedCode.Match(
			EmittedCode.Compile(source, sourceParts: result.Sources.Skip(1).Select(static one => one.Text)),
			"Grammar",
			"TryParseStart",
			input);

		Assert.True(isSuccess, error);

		return value;
	}

	static GramCompilation Compile(string grammar)
	{
		return GramCompiler.Compile(
			grammar,
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance });
	}
}
