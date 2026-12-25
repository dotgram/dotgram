using System;

using DotGram.ExpressionLanguage;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// Where a refusal says it is, for the refusals that come from a factory rather than from the
/// parse.
/// </summary>
/// <remarks>
/// <para>
/// A parse refusal has a position because the parse knows where it stopped. A SEMANTIC one had
/// none: the factory is handed a tree and the names on it, and none of those knows what text it
/// was read from, so every one of them came back as "somewhere in this text". Over the corpus cut
/// every way it can be cut, that was 635 refusals with no place at all.
/// </para>
/// <para>
/// The construction says it now, by recording before it builds: <c>context.Here(parserSpan)</c>
/// stands where <c>context</c> already stood in the argument list, and C# evaluates arguments
/// left to right. That covers 588 of the 635. What is left is the constructions that are handed
/// no state {D} the binary operators, the literals, and the one that closes the whole lambda {D}
/// and they would each cost a signature to reach, which is a trade rather than an oversight.
/// </para>
/// </remarks>
public sealed class RefusalPlaceTests
{
	delegate object Reading(int tag, string value);

	static string Text(string body)
	{
		return "using System; using DotGram.Tests.ExpressionLanguage; " + body;
	}

	[Theory]
	// The member that is not there, the call whose overload is not there, the static one, and
	// an index: each says where the thing it refused was written, not where the text began.
	[InlineData("(int tag, string value) => value.Leng", "value.Leng")]
	[InlineData("(int tag, string value) => value.Trim(1, 2, 3)", "value.Trim(1, 2, 3)")]
	[InlineData("(int tag, string value) => Math.Sqrtt(1.0)", "Math.Sqrtt(1.0)")]
	// A generic type whose arity nothing has. A type nothing declares at all is refused by
	// `NamedType`'s guard and so by the PARSE, which places it itself; this one passes the
	// guard, because a name written with type arguments is not looked up until it is built.
	[InlineData("(int tag, string value) => new System.Collections.Generic.List<int, int>()",
		"System.Collections.Generic.List<int, int>")]
	// An interpolated string whose hole does not read.
	[InlineData("(int tag, string value) => $\"a{value.Leng}b\"", "$\"a{value.Leng}b\"")]
	public void A_refusal_from_a_factory_says_where_it_is(string body, string part)
	{
		var text  = Text(body);
		var match = ExpressionParser.TryParse(text, typeof(RefusalPlaceTests).Assembly);

		Assert.False(match.IsSuccess, text);

		// Where the offending part stands in the whole text, which is what the refusal must
		// point at. Held as a span of the text rather than as a number, so that editing the
		// prefix above cannot quietly make the assertion about something else.
		var at = text.IndexOf(part, StringComparison.Ordinal);

		Assert.True(at > 0, "the test's own part is not in its own text: " + part);

		// Inside the part, rather than exactly at its start: a construction nested in it may
		// record a place of its own, and a refusal that points at the hole inside an
		// interpolated string says more than one pointing at the string. What is asserted is
		// that it points at the thing it refused and not at the start of the text.
		Assert.InRange(match.Position, at, at + part.Length);
	}

	[Fact]
	public void A_refusal_from_the_parse_still_says_where_the_parse_stopped()
	{
		var match = ExpressionParser.TryParse(Text("(int tag, string value) => value +"), typeof(RefusalPlaceTests).Assembly);

		Assert.False(match.IsSuccess);
		Assert.Equal(Text("(int tag, string value) => value +").Length, match.Position);
	}

	/// <summary>A refusal at the very start is placed there, and that is a fact and not a gap.</summary>
	[Fact]
	public void Offset_zero_is_an_answer_where_the_text_fails_at_its_first_character()
	{
		var match = ExpressionParser.TryParse("int x) => x", typeof(RefusalPlaceTests).Assembly);

		Assert.False(match.IsSuccess);
		Assert.Equal(0, match.Position);
	}

	/// <summary>
	/// A text refused after a lambda that says no types began is refused for what is wrong with
	/// it, and not for the lambda's parameter.
	/// </summary>
	/// <remarks>
	/// The word such a lambda begins with is asked about as a name before the lambda is read —
	/// what an assignment is made to is tried first — and nothing declares it yet, so it was
	/// written down as a name nothing declares. The furthest such name is what a refused text is
	/// answered with, so a mistake anywhere after such a lambda, in its body or well past it, was
	/// told as "nothing named 'a' is declared here", of a parameter declared right there.
	/// </remarks>
	[Theory]
	[InlineData("(int[] xs) => xs.Select(a => a +)", ")")]
	[InlineData("(int[] xs) => xs.Select(a => xs.Where(b => a + b >).Count())", ").Count()")]
	[InlineData("(int[] xs) => xs.Sum(a => xs.Sum(b => xs.Sum(c => a + b + c +)))", ")))")]
	[InlineData("(int[] xs) => { xs.Select(a => { return a + }); return 1; }", "}); return")]
	[InlineData("(int[] xs) => xs.Select(a => a + 1).Count() + ;", ";")]
	public void A_mistake_after_a_lambda_is_told_where_it_is_and_not_as_its_parameter(string body, string part)
	{
		var text  = "using System.Linq; " + body;
		var match = Both.TryParse(text);

		Assert.False(match.IsSuccess, text);
		Assert.DoesNotContain("nothing named", match.Error, StringComparison.Ordinal);
		Assert.Equal(text.LastIndexOf(part, StringComparison.Ordinal), match.Position);
	}

	/// <summary>
	/// A name nothing declares is still told as one: in a lambda's body, before a lambda that
	/// declares it, and where the arrow after it is that of a switch's arm, whose constant it is.
	/// </summary>
	[Theory]
	[InlineData("(int[] xs) => xs.Select(a => a + q)", "q)", "nothing named 'q'")]
	[InlineData("(int[] xs) => a + xs.Select(a => a).Count()", "a + xs", "nothing named 'a'")]
	[InlineData("(int n) => n switch { 1 => 10, lim => 20, _ => 0 }", "lim =>", "nothing named 'lim'")]
	[InlineData("(int n) => n switch { 1 or lim => 10, _ => 0 }", "lim =>", "nothing named 'lim'")]
	[InlineData("(int n) => Missing<int>.Count +", "Missing", "nothing named 'Missing'")]
	[InlineData("(int n) => zz.Count + n +", "zz", "nothing named 'zz'")]
	public void A_name_nothing_declares_is_still_told_as_one(string body, string part, string message)
	{
		var text  = "using System.Linq; " + body;
		var match = Both.TryParse(text);

		Assert.False(match.IsSuccess, text);
		Assert.Contains(message, match.Error, StringComparison.Ordinal);
		Assert.Equal(text.IndexOf(part, StringComparison.Ordinal), match.Position);
	}

	/// <summary>
	/// A name nothing declares is quoted at most eighty characters long, however long it was written: the
	/// message is about the name, and the position says where it is.
	/// </summary>
	[Fact]
	public void A_long_name_nothing_declares_is_quoted_cut()
	{
		var name  = new string('q', 10_000);
		var match = Both.TryParse("(int n) => n + " + name);

		Assert.False(match.IsSuccess);
		Assert.Contains("nothing named '" + new string('q', 79) + "\u2026' is declared here.", match.Error, StringComparison.Ordinal);
		Assert.True(match.Error!.Length < 200, match.Error.Length + " characters");
		Assert.Equal("(int n) => n + ".Length, match.Position);
	}

	/// <summary>
	/// A word that means something where it is written is not told as a name nothing declares:
	/// the text is refused where its mistake is.
	/// </summary>
	/// <remarks>
	/// A word is asked about as a name before anything else it could be, so a type, a namespace,
	/// a member a <c>using static</c> gives and the <c>var</c> of a declaration are each refused as
	/// a name first and then read as what they are. The furthest name refused is what a refused
	/// text is answered with, so a mistake after such a word was told as "nothing named 'Math'".
	/// </remarks>
	[Theory]
	[InlineData("(int[] xs) => Math.Abs(xs.Select(v => v +).Sum())", ").Sum())")]
	[InlineData("(int n) => System.Math.Abs(n +)", ")")]
	[InlineData("(int n) => List<int>.Equals(n +)", ")")]
	[InlineData("(int n) => Dictionary<string, List<int>>.Equals(n +)", ")")]
	[InlineData("using static System.Math; (double n) => Abs(n +)", ")")]
	[InlineData("using static System.Math; (double n) => PI + n +", "")]
	[InlineData("(int n) => { var z = n +; return z; }", "; return")]
	public void A_word_that_means_something_is_not_told_as_a_name(string body, string part)
	{
		var text  = "using System.Linq; " + body;
		var match = Both.TryParse(text);

		Assert.False(match.IsSuccess, text);
		Assert.DoesNotContain("nothing named", match.Error, StringComparison.Ordinal);
		Assert.Equal(part.Length == 0 ? text.Length : text.LastIndexOf(part, StringComparison.Ordinal), match.Position);
	}
}
