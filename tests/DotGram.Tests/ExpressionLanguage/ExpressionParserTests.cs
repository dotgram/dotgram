extern alias tape;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;

using DotGram.ExpressionLanguage;

using TapeExpressions = tape::DotGram.ExpressionLanguage.ExpressionParser;

using Xunit;

namespace DotGram.Tests.ExpressionLanguage;

/// <summary>
/// The expression language of <c>DotGram.ExpressionLanguage</c>, read and run.
/// </summary>
/// <remarks>
/// A parser that ships is held to what it does, not to what it emits: every test here
/// compiles the tree and calls it, because a lambda that builds and answers wrongly is
/// the failure a snapshot cannot see.
/// </remarks>
public sealed class ExpressionParserTests
{
	[Theory]
	[InlineData("(int x) => x", 3, 3)]
	[InlineData("(int x) => x + 1", 3, 4)]
	[InlineData("(int x) => x * x - 1", 3, 8)]
	[InlineData("(int x) => -x", 3, -3)]
	[InlineData("(int x) => (x + 1) * 2", 3, 8)]
	[InlineData("(int x) => x % 2", 3, 1)]
	public void An_expression_body_reads_and_runs(string text, int argument, int expected)
	{
		Assert.Equal(expected, Both.Compile<Func<int, int>>(text)(argument));
	}

	/// <summary>A `return` inside a lambda written in an expression leaves that lambda.</summary>
	/// <remarks>
	/// Which is what a `return` means in C#: it leaves the method it is written in, not the
	/// one around it. So the label belongs to an extent rather than to the reading — the same
	/// answer a `break` gets, and for the same reason, since both are built before the thing
	/// they leave.
	/// </remarks>
	[Fact]
	public void A_return_inside_a_nested_lambda_leaves_that_lambda()
	{
		Assert.Equal(
			4,
			Both.Compile<Func<int, int>>(
				"(int x) => { var f = (int y) => { return y + 1; }; f(x) }")(3));
	}

	/// <summary>And two of them in one text are two labels, each its own lambda's.</summary>
	[Fact]
	public void And_two_returns_in_one_text_leave_two_different_lambdas()
	{
		Assert.Equal(
			7,
			Both.Compile<Func<int, int>>(
				"(int x) => { var f = (int y) => { return y * 2; }; return f(x) + 1; }")(3));
	}

	/// <summary>`foreach`, which this API has no node for and the host writes out.</summary>
	/// <remarks>
	/// Both forms, because the element type is known at a different moment in each: written,
	/// it is known where it is written; left to `var`, not until the source is a tree.
	/// </remarks>
	[Theory]
	[InlineData("(int[] a) => { int sum = 0; foreach (int n in a) sum += n; sum }")]
	[InlineData("(int[] a) => { int sum = 0; foreach (var n in a) { sum += n; } sum }")]
	public void A_foreach_reads_and_runs(string text)
	{
		Assert.Equal(6, Both.Compile<Func<int[], int>>(text)([1, 2, 3]));
	}

	/// <summary>And a `break` and a `continue` in it name the loop it makes.</summary>
	[Fact]
	public void A_jump_inside_a_foreach_names_the_loop_it_makes()
	{
		Assert.Equal(
			4,
			Both.Compile<Func<int[], int>>(
				"(int[] a) => { int sum = 0; foreach (var n in a) " +
				"{ if (n < 0) continue; if (n > 3) break; sum += n; } sum }")([1, -5, 3, 9, 2]));
	}

	/// <summary>A string is iterated as its characters, by the enumerator it declares itself.</summary>
	[Fact]
	public void A_string_is_iterated_as_its_characters()
	{
		Assert.Equal(
			3,
			Both.Compile<Func<string, int>>(
				"(string s) => { int n = 0; foreach (char c in s) n += 1; n }")("abc"));
	}

	/// <summary>And a list through the struct enumerator it declares, which is disposed.</summary>
	[Fact]
	public void A_list_is_iterated_through_the_enumerator_it_declares()
	{
		Assert.Equal(
			6,
			Both.Compile<Func<List<int>, int>>(
				"using System.Collections.Generic; " +
				"(List<int> l) => { int sum = 0; foreach (var n in l) sum += n; sum }")([1, 2, 3]));
	}

	/// <summary>A caller may name its assembly instead of being asked which it is.</summary>
	/// <remarks>
	/// Asking the call itself is a stack crawl — about 296 ns, a quarter of the shortest parse
	/// there is — and it is paid for every reading, so a caller reading many texts would rather
	/// ask once and hand the answer over. What the two forms build has to be the same tree, or
	/// the cheaper one is a different language.
	/// </remarks>
	[Theory]
	[InlineData("(int x) => x + 1")]
	[InlineData("(string s) => s.Trim().Length")]
	[InlineData("using System; (int x) => Math.Max(x, 1)")]
	public void A_caller_may_name_its_assembly_instead_of_being_asked(string text)
	{
		var here  = typeof(ExpressionParserTests).Assembly;
		var asked = Both.Parse(text).ToString();

		Assert.Equal(asked, Both.Parse(text, here).ToString());
		Assert.Equal(asked, Both.TryParse(text, here).Value!.ToString());
	}

	/// <summary>And which assembly it names is what the text may reach into.</summary>
	/// <remarks>
	/// The saving is the lesser half of that overload. What a text may name is what C# written
	/// in the calling assembly could — public types, and that assembly's internal ones — so
	/// naming another assembly reads the text with that assembly's reach. <c>Held</c> is
	/// internal to this one; read on behalf of the assembly that declares <c>object</c> it is
	/// no name at all.
	/// </remarks>
	[Fact]
	public void And_which_assembly_it_names_is_what_the_text_may_reach_into()
	{
		const string Text = "(int x) => new DotGram.Tests.ExpressionLanguage.Held().Twice()";

		Assert.Equal(
			2,
			Both.Compile<Func<int, int>>(Text, typeof(ExpressionParserTests).Assembly)(0));

		Assert.False(Both.TryParse(Text, typeof(object).Assembly).IsSuccess);
	}

	[Fact]
	public void Precedence_is_C_sharp_precedence()
	{
		// One rule per level (§4.3's default), so `*` binds tighter than `+` and the
		// grammar says which by which rule calls which.
		Assert.Equal(7, Both.Compile<Func<int, int>>("(int x) => 1 + x * 2")(3));
	}

	[Fact]
	public void And_the_same_operator_groups_to_the_left()
	{
		// Left recursion is where the associativity is: `10 - 3 - 2` is `(10 - 3) - 2`,
		// which is 5 and not 9.
		Assert.Equal(5, Both.Compile<Func<int, int>>("(int x) => 10 - 3 - x")(2));
	}

	/// <summary>What could have stood here, each thing named once.</summary>
	/// <remarks>
	/// A failure keeps every expectation recorded against the furthest position, and a
	/// language this size has several sites wanting the same character — the `&lt;` that
	/// opens a type argument list is written in more than one rule. Joined as they came,
	/// the message said "Expected '&lt;' or '&lt;'.", which reads like a defect because it
	/// is one: what a reader is owed is the set of what could have stood there.
	/// Written as a property rather than against the exact text, which is a separate
	/// question and one §7.5 is still the authority on.
	/// </remarks>
	[Fact]
	public void What_could_have_stood_here_is_named_once_each()
	{
		var error = Both.TryParseLambda(
			"(int x) => x + return", new ExpressionParser.State()).Error!;

		Assert.StartsWith("Expected ", error, StringComparison.Ordinal);

		var terms = error
			.Substring("Expected ".Length)
			.TrimEnd('.')
			.Split([", ", " or "], StringSplitOptions.None);

		Assert.Equal(terms.Length, terms.Distinct().Count());
	}

	/// <summary>A refusal says what the grammar wrote, and not the numbers its lexer made up.</summary>
	/// <remarks>
	/// The syntactic half reads kinds, and a kind printed as a character — `['\u0001'..')']`
	/// — is what every refusal said before the generator printed it as the literal or the
	/// class it stands for. And where the lexer itself stops, the character it stopped at is
	/// what there is to say.
	///
	/// A rule with an `on fail` of its own (§4) says that instead, where the refusal is the
	/// rule's: `Expression` and `Binary` say what they are, and `Word` — a token among the
	/// tokens that could stand there — says what the list should call it.
	/// </remarks>
	[Theory]
	[InlineData("int x => x", "Expected \"using\" or '('.")]
	[InlineData("(int x) x", "Expected \"=>\".")]
	[InlineData("(int x) => x @ 1", "Unexpected character '@'.")]

	// And what the rule itself says, where the rule is the refusal: it was entered here and
	// read nothing, so what it is beats a list of everything it could have begun with. Where a
	// rule it reached there says words of its own, the innermost words are said: the operand
	// after `+` begins with a name, which says what it is.
	[InlineData("(int x) => x +", "Expected a name.")]
	[InlineData("(int x) => { int y = ; y }", "Expected an expression.")]
	[InlineData("(int x) => x.", "Expected a name.")]
	public void A_refusal_says_what_the_grammar_wrote(string text, string said)
	{
		Assert.Equal(said, Both.TryParse(text).Error);
	}

	[Theory]
	[InlineData("(int x) => x +")]
	// `s?.Length` stood here until the guard was written and it began to read. What is left of
	// it that still refuses is the guard with nothing after it.
	[InlineData("(string s) => s?.")]
	[InlineData("(int x) => { return x }")]
	[InlineData("(int x) => x + return")]
	public void And_nothing_it_says_is_a_character_nobody_wrote(string text)
	{
		var error = Both.TryParse(text).Error!;

		Assert.DoesNotContain(error, char.IsControl);

		// `return` is a keyword and no type's name: read as the head of one, it sent the parse
		// looking for a `.` past the end, and the refusal came back as the input running out.
		Assert.DoesNotContain("more input", error, StringComparison.Ordinal);
	}

	[Fact]
	public void And_after_an_operand_it_names_the_operators_that_could_have_continued_it()
	{
		// The operator ladder is one left-recursive rule, and a loop of its tails is what that
		// became: the loop ending is not a failure and recorded nothing, so the operators were
		// the one thing missing from a message about the token that ended it.
		var error = Both.TryParse("(int x) => { return x }").Error!;

		foreach (var written in new[] { "'+'", "'*'", "\"&&\"", "\"==\"", "';'" })
			Assert.Contains(written, error, StringComparison.Ordinal);
	}

	// ── Nested initializers: the three the API has and one syntax says ───────────

	/// <summary>A collection whose `Add` takes two things, which is what `ElementInit` is for.</summary>
	/// <remarks>
	/// A list of values could not have said this: `Add` is not obliged to take one thing,
	/// and a dictionary's takes two. C# writes each call's arguments in braces of their
	/// own and so does this — the grammar reads a braced group as one element and a bare
	/// expression as an element of one.
	/// </remarks>
	[Fact]
	public void A_collection_initializer_may_call_Add_with_more_than_one_thing()
	{
		var made = Both.Compile<Func<Dictionary<int, string>>>(
			"using System.Collections.Generic; " +
			"() => new Dictionary<int, string>() { { 1, \"one\" }, { 2, \"two\" } }")();

		Assert.Equal(["one", "two"], new[] { made[1], made[2] });
	}

	[Fact]
	public void And_one_whose_Add_takes_one_is_written_without_them()
	{
		Assert.Equal(
			[10, 20],
			Both.Compile<Func<List<int>>>(
				"using System.Collections.Generic; () => new List<int>() { 10, 20 }")());
	}

	/// <summary>`Inner = { X = 1 }` sets what is already there rather than replacing it.</summary>
	/// <remarks>
	/// `MemberBind`, and the difference from an assignment is the whole point: no `new`
	/// stands after the `=`, so the object the member already holds is the one initialized.
	/// Which member's type the nested braces are read against is not known where they are
	/// read — it is one step further in than the name — so the settings travel as text and
	/// a value, and are bound where the member is in hand.
	/// </remarks>
	[Fact]
	public void A_member_initializer_may_nest()
	{
		var made = Both.Compile<Func<Holder>>(
			"using DotGram.Tests.ExpressionLanguage; () => new Holder() { Inner = { Count = 7 } }")();

		Assert.Equal(7, made.Inner.Count);
	}

	[Fact]
	public void And_a_nested_one_may_be_a_collection()
	{
		// `ListBind`: the list the member already holds is added to, not replaced.
		Assert.Equal(
			[3, 4],
			Both.Compile<Func<Holder>>(
				"using DotGram.Tests.ExpressionLanguage; () => new Holder() { Items = { 3, 4 } }")().Items);
	}

	[Fact]
	public void And_the_three_forms_stand_side_by_side()
	{
		var made = Both.Compile<Func<Holder>>(
			"using DotGram.Tests.ExpressionLanguage; " +
			"() => new Holder() { Name = \"a\", Inner = { Count = 1 }, Items = { 5 } }")();

		Assert.Equal("a", made.Name);
		Assert.Equal(1,   made.Inner.Count);
		Assert.Equal([5], made.Items);
	}

	[Fact]
	public void And_a_collection_with_no_such_Add_says_so()
	{
		Assert.Contains(
			"no method 'Add' taking",
			Assert.Throws<InvalidOperationException>(
				() => Both.Compile<Func<List<int>>>(
					"using System.Collections.Generic; () => new List<int>() { { 1, 2 } }")).Message);
	}

	// ── checked and unchecked: §7.8's marks, in the language they were built for ──

	/// <summary>
	/// The same arithmetic, read the same way, building two different trees.
	/// </summary>
	/// <remarks>
	/// `Additive` is one rule and has one alternative for `+`. What differs between these
	/// two is not what was read — same characters, same route — but which of
	/// <c>Expression.Add</c> and <c>Expression.AddChecked</c> the host was asked for, which
	/// it decides from the mark standing over the construction (§7.8).
	/// </remarks>
	[Fact]
	public void Overflow_wraps_where_nothing_says_otherwise()
	{
		Assert.Equal(
			int.MinValue,
			Both.Compile<Func<int, int>>("(int x) => x + 1")(int.MaxValue));
	}

	[Fact]
	public void And_throws_inside_checked()
	{
		Assert.Throws<OverflowException>(
			() => Both.Compile<Func<int, int>>("(int x) => checked(x + 1)")(int.MaxValue));
	}

	[Theory]
	[InlineData("(int x) => checked(x - 1)", "Subtract")]
	[InlineData("(int x) => checked(x * 2)", "Multiply")]
	[InlineData("(int x) => checked(-x)", "Negate")]
	public void And_every_arithmetic_node_that_has_a_checked_form_uses_it(string text, string _)
	{
		Assert.Throws<OverflowException>(
			() => Both.Compile<Func<int, int>>(text)(int.MinValue));
	}

	[Fact]
	public void And_a_cast_is_where_the_difference_shows_most()
	{
		// `(byte)300` is 44 unchecked and throws checked, and neither is something the C#
		// compiler could have said anything about here: the value is not a constant until
		// the tree is compiled.
		Assert.Equal(44, Both.Compile<Func<int, byte>>("(int x) => (byte)x")(300));
	}

	[Fact]
	public void And_the_same_cast_throws_inside_checked()
	{
		Assert.Throws<OverflowException>(
			() => Both.Compile<Func<int, byte>>("(int x) => checked((byte)x)")(300));
	}

	[Fact]
	public void And_a_compound_assignment_is_marked_like_the_operator_it_stands_for()
	{
		Assert.Throws<OverflowException>(
			() => Both.Compile<Func<int, int>>(
				"(int x) => { int a = x; return checked(a += 1); }")(int.MaxValue));
	}

	/// <summary>The shape a pair of flags cancelling each other cannot express.</summary>
	/// <remarks>
	/// `unchecked` does not turn `checked` off — it stands over its own protraction and the
	/// outer mark is in force again after it. So the inner sum wraps and the outer one, over
	/// the same reading of the same rule, throws.
	/// </remarks>
	[Fact]
	public void A_mark_nests_rather_than_cancelling()
	{
		var wraps = Both.Compile<Func<int, int>>("(int x) => unchecked(x + 1)");

		Assert.Equal(int.MinValue, wraps(int.MaxValue));

		var outer = Both.Compile<Func<int, int>>(
			"(int x) => checked(unchecked(x + 1) + 1)");

		// The inner `x + 1` wrapped to int.MinValue without complaint; the outer `+ 1` is
		// under `checked` again and has nothing to overflow, so this is an ordinary answer
		// and the point is that it is one.
		Assert.Equal(int.MinValue + 1, outer(int.MaxValue));

		Assert.Throws<OverflowException>(
			() => Both.Compile<Func<int, int>>(
				"(int x) => checked(unchecked(x + 0) + 1)")(int.MaxValue));
	}

	[Fact]
	public void And_a_mark_reaches_through_a_call_to_another_rule()
	{
		// The mark is over `Expression`, and everything under it — a parenthesized group,
		// a whole other level of the ladder — is inside. Nothing about that is written at
		// the sites: they say what they are, and the extent does the rest.
		Assert.Throws<OverflowException>(
			() => Both.Compile<Func<int, int>>("(int x) => checked((x + 0) * 2 + x)")(
				int.MaxValue));
	}

	[Fact]
	public void And_checked_is_not_a_name()
	{
		// §4.6: a keyword does not match inside a word, so a variable may be called
		// `checkedTotal` without the reading stopping after seven characters.
		Assert.Equal(
			7,
			Both.Compile<Func<int, int>>(
				"(int x) => { int checkedTotal = x + 2; return checkedTotal; }")(5));
	}

	[Theory]
	[InlineData("(int if) => 1")]
	[InlineData("(int x, int return) => x")]
	[InlineData("(int x) => { var f = (int new) => 1; x }")]
	[InlineData("using System.Linq; (int[] a) => a.Select(if => 1).ToArray()")]
	[InlineData("using System.Linq; (int[] a) => a.Select((x, if) => 1).ToArray()")]
	[InlineData("(int x) => { int return = 1; x }")]
	[InlineData("(int x) => { var if = 1; x }")]
	[InlineData("(int x) => { foreach (int return in new int[0]) { x += 1; } x }")]
	[InlineData("(int x) => { foreach (var return in new int[0]) { x += 1; } x }")]
	[InlineData("using System; (int x) => { try { x += 1; } catch (Exception do) { x = 0; } x }")]
	[InlineData("(int x) => new System.Text.StringBuilder() { int = 1 }")]
	[InlineData("(string s) => s.int")]
	[InlineData("(string s) => s.if()")]
	[InlineData("(string s) => s?.int")]
	[InlineData("(string s) => s?.Trim().int")]
	[InlineData("(int x) => int.int")]
	[InlineData("(int x) => nameof(if)")]
	[InlineData("(int x) => nameof(x.int)")]
	[InlineData("using System.if; (int x) => x")]
	[InlineData("using if; (int x) => x")]
	[InlineData("(int x) => System.int.MaxValue")]
	public void And_no_keyword_is_a_name_anywhere_a_name_is_given(string text)
	{
		// C#'s identifier is a word that is not a keyword, wherever a name is declared or
		// reached: a parameter, a local, a `catch` or `foreach` variable, a member after a
		// dot, the name an initializer sets, the parts of `nameof` and of a `using`. The
		// publication itself is asked, so that a refusal is the grammar's and not an API's
		// throw that the public `TryParse` would answer for.
		Assert.False(Both.TryParseLambda(text, new ExpressionParser.State { Text = text }).IsSuccess);
	}

	[Fact]
	public void But_a_word_that_merely_begins_with_one_is_a_name_everywhere()
	{
		Assert.Equal(
			7,
			Both.Compile<Func<int, int>>(
				"(int iff) => { int returned = iff + 2; foreach (var news in new int[0]) { returned += news; } returned }")(5));
	}

	// ── Blocks: locals, and a return that is a jump ─────────────────────────────

	[Fact]
	public void A_block_declares_locals_and_returns()
	{
		Assert.Equal(
			25,
			Both.Compile<Func<int, int, int>>(
				"(int x, int y) => { int sum = x + y; return sum * sum; }")(2, 3));
	}

	[Fact]
	public void And_a_local_may_be_read_by_the_next_one()
	{
		Assert.Equal(
			12,
			Both.Compile<Func<int, int>>(
				"(int x) => { int doubled = x * 2; int more = doubled + 2; return more; }")(5));
	}

	[Theory]
	// An `if` with no `else` reads its branch as each of its two forms.
	[InlineData("(int x) => { if (x > 0) { int y = 1; x += y; } x }")]
	// A body whose lambda says no types is read before they are known and again after.
	[InlineData("using System.Linq; (int[] a) => a.Select(n => { var m = n * 2; return m; }).Sum()")]
	[InlineData("using System.Linq; (int[] a) => a.Select(n => { int m = n * 2; return m; }).Sum()")]
	public void A_declaration_read_twice_is_one_variable(string text)
	{
		var declared = new Declared();

		declared.Visit(Both.Parse(text));

		var variable = Assert.Single(declared.Variables);

		Assert.Equal(typeof(int), variable.Type);
	}

	/// <summary>Every variable a block of the tree declares.</summary>
	sealed class Declared : ExpressionVisitor
	{
		public List<ParameterExpression> Variables { get; } = [];

		protected override Expression VisitBlock(BlockExpression node)
		{
			Variables.AddRange(node.Variables);

			return base.VisitBlock(node);
		}
	}

	[Fact]
	public void And_a_local_may_say_its_type()
	{
		// `Expression.Variable` wants a type at the declaration, and a written one is there
		// to be handed over before anything else is read.
		Assert.Equal(
			2.5,
			Both.Compile<Func<double, double>>(
				"(double x) => { double half = x / 2.0; return half; }")(5));
	}

	[Fact]
	public void Or_take_it_from_what_it_is_given()
	{
		// `var`, which the API has nothing to say about: the initializer is a tree and a tree
		// carries its type, so the declaration is made after it is read rather than before.
		Assert.Equal(
			2.5,
			Both.Compile<Func<double, double>>(
				"(double x) => { var half = x / 2.0; return half; }")(5));
	}

	[Fact]
	public void And_the_type_taken_is_the_initializer_s_own()
	{
		// Not what it is later assigned to and not `object`: over two `int`s the division is
		// integer division, and `half` is an `int` holding 2 before the return widens it.
		Assert.Equal(
			2.0,
			Both.Compile<Func<int, double>>(
				"(int x) => { var half = x / 2; return half; }")(5));
	}

	[Fact]
	public void And_a_for_may_declare_its_counter_that_way_too()
	{
		Assert.Equal(
			10,
			Both.Compile<Func<int, int>>(
				"(int n) => { int sum = 0; for (var i = 0; i < n; i++) { sum += i; } sum }")(5));
	}

	[Fact]
	public void But_nothing_is_taken_from_null_or_from_a_statement()
	{
		// C# refuses both: the literal is typed by where it stands, and a loop is worth
		// nothing. A refusal, not a throw, so the reading falls to the alternatives after it.
		Assert.All(
			new[]
			{
				"(int x) => { var nothing = null; x }",
				"(int x) => { var done = while (x > 0) { x -= 1; }; x }",
			},
			text => Assert.False(Both.TryParse(text).IsSuccess));
	}

	[Fact]
	public void And_var_is_a_word_before_it_is_anything_else()
	{
		// Contextual, as C# has it: it means inference only where a type could stand, and
		// everywhere else it is a name like any other.
		Assert.Equal(
			7,
			Both.Compile<Func<int, int>>("(int var) => { var += 2; var }")(5));
	}

	// ── `?.`, and how far its guard reaches ─────────────────────────────────────

	[Fact]
	public void A_guarded_chain_is_null_where_its_receiver_is()
	{
		// And worth the nullable of what it would be worth: `s?.Length` is an `int?`.
		var read = Both.Compile<Func<string, int?>>("(string s) => s?.Length");

		Assert.Equal(new int?[] { null, 3 }, new[] { read(null!), read("abc") });
	}

	[Fact]
	public void And_the_guard_reaches_over_the_whole_chain_after_it()
	{
		// The difference between right and nearly right. `s?.Trim().Length` is
		// `s == null ? null : s.Trim().Length`, so a null receiver never reaches `Trim`.
		// Folded the other way — the guard over its own step only — `.Trim()` would be called
		// on the null the first step handed back, and this would throw instead of answering.
		var read = Both.Compile<Func<string, int?>>("(string s) => s?.Trim().Length");

		Assert.Equal(new int?[] { null, 1 }, new[] { read(null!), read(" x ") });
	}

	[Fact]
	public void And_an_index_may_be_guarded_as_a_member_is()
	{
		var read = Both.Compile<Func<int[], int?>>("(int[] a) => a?[0]");

		Assert.Equal(new int?[] { null, 7 }, new[] { read(null!), read([7]) });
	}

	[Fact]
	public void And_a_guard_may_stand_on_what_a_nullable_holds()
	{
		// C# looks the member up on the underlying type, so this is `int.ToString()` and not
		// anything of `Nullable<int>`'s — reached past the test, where the value is there.
		var read = Both.Compile<Func<string, string>>(
			"(string s) => (s?.Length)?.ToString()");

		Assert.Equal(new string?[] { null, "3" }, new[] { read(null!), read("abc") });
	}

	[Fact]
	public void And_a_guarded_call_worth_nothing_is_a_statement_that_runs_or_does_not()
	{
		var read = Both.Compile<Func<System.Collections.Generic.List<int>, int>>(
			"using System.Collections.Generic; (List<int> l) => { l?.Add(7); l == null ? 0 : l.Count }");

		Assert.Equal([0, 1], new[] { read(null!), read([]) });
	}

	[Fact]
	public void But_what_is_never_null_has_nothing_for_a_guard_to_ask()
	{
		// C#'s own refusal, said the way this language says a binder's: a throw, and not a
		// refusal to read. `Postfix` is a fold and a fold builds its operand after the text
		// is read, so no guard can ask what the receiver's type is while it is being read —
		// the same reason `Member` decides what `a.b` is where it does.
		//
		// `(s?.Length)?.ToString()` reads, because the parentheses make an `int?` of it.
		// `s?.Length?.ToString()` does not: inside one chain `Length` is an `int`.
		foreach (var text in new[] { "(int x) => x?.ToString()", "(string s) => s?.Length?.ToString()" })
			Assert.Contains(
				"never null",
				Assert.Throws<FormatException>(() => Both.Parse(text)).Message);
	}

	[Fact]
	public void And_a_ternary_keeps_the_point_that_belongs_to_its_number()
	{
		// Why `?.` is read as two tokens: a lexer takes the longest match, and a `"?."` of
		// its own would take the `?` and the point of `.5` with it.
		Assert.Equal(
			0.5,
			Both.Compile<Func<int, double>>("(int x) => x > 0 ? .5 : 1.5")(1));
	}

	// ── Extension methods, found through the text's `using`s ────────────────────

	[Fact]
	public void And_it_takes_its_arguments_as_any_other_call_does()
	{
		Assert.Equal(
			"hi!",
			Both.Compile<Func<string, string>>(
				"using DotGram.Tests.ExpressionLanguage; (string s) => s.Shout(\"!\")")("hi"));
	}

	[Fact]
	public void But_a_method_the_type_declares_is_the_one_chosen()
	{
		// C#'s order: an extension is looked for only where nothing of the receiver's own
		// fits, so a `using` can change what names mean and never what a type does.
		Assert.Equal(
			2,
			Both.Compile<Func<int>>(
				"using DotGram.Tests.ExpressionLanguage; () => new Held().Twice()")());
	}

	[Fact]
	public void An_internal_extension_is_found_for_its_own_assembly_and_for_no_other()
	{
		const string Text = "using DotGram.Tests.ExpressionLanguage; (int x) => x.Doubled()";

		// Asked first for the assembly that declares it, so that what is kept about it is kept
		// for that assembly, and then for one that may not see it: what the first found is no
		// answer to the second.
		Assert.Equal(10, Both.Compile<Func<int, int>>(Text, typeof(Extras).Assembly)(5));

		Assert.False(Both.TryParse(Text, typeof(object).Assembly).IsSuccess);

		Assert.Equal(10, Both.Compile<Func<int, int>>(Text, typeof(Extras).Assembly)(5));
	}

	[Fact]
	public void And_without_the_using_there_is_no_such_method()
	{
		Assert.Contains(
			"has no method 'Doubled'",
			Assert.Throws<InvalidOperationException>(
				() => Both.Parse("(int x) => x.Doubled()")).Message);
	}

	[Fact]
	public void And_a_guarded_chain_finds_one_too()
	{
		// A step of a chain is a call like any other, which it would not be if the `using`s
		// reached one and not the other.
		Assert.Equal(
			"hi!",
			Both.Compile<Func<string, string>>(
				"using DotGram.Tests.ExpressionLanguage; (string s) => s?.Shout(\"!\")")("hi"));
	}

	// ── A generic method's type arguments, taken from what it is handed ─────────

	[Fact]
	public void A_generic_method_takes_its_type_arguments_from_its_arguments()
	{
		// LINQ, which is the whole of what the three pieces were for: an extension method,
		// found through a `using`, whose type arguments nobody wrote, taking a lambda written
		// where a value is wanted.
		Assert.Equal(
			[4, 6],
			Both.Compile<Func<System.Collections.Generic.List<int>, int[]>>(
				"using System.Collections.Generic; using System.Linq; " +
				"(List<int> l) => l.Where((int n) => n > 1).Select((int n) => n * 2).ToArray()")(
				new System.Collections.Generic.List<int> { 1, 2, 3 }));
	}

	/// <summary>A lambda whose parameters say no types takes them from what it is handed to.</summary>
	/// <remarks>Held against C# itself: each text is also written below as the C# it is.</remarks>
	[Fact]
	public void A_lambda_takes_its_parameter_types_from_what_it_is_handed_to()
	{
		const string Imports = "using System.Collections.Generic; using System.Linq; ";

		var l = new List<int> { 1, 2, 3 };
		var k = 3;

		(string Text, object Expected)[] cases =
		[
			("l.Where(n => n > 1).Select(n => n * 2).ToArray()", l.Where(n => n > 1).Select(n => n * 2).ToArray()),
			("l.Aggregate((a, b) => a + b)",                      l.Aggregate((a, b) => a + b)),
			("l.Select(n => n * k).Sum()",                        l.Select(n => n * k).Sum()),
			("l.Select(n => l.Where(m => m > n).Count()).ToArray()", l.Select(n => l.Where(m => m > n).Count()).ToArray()),
			("l.Select(n => { int m = n * 2; return m + 1; }).ToArray()", l.Select(n => { int m = n * 2; return m + 1; }).ToArray()),
			("l.Select(n => n.ToString()).ToArray()",             l.Select(n => n.ToString()).ToArray()),
			("(l.Count) + 1",                                     (l.Count) + 1),
			// Overloads told apart only by what the delegate gives back (§12.6.4.5): `Sum` and
			// its kin take ten delegates of one parameter each, and the body says which.
			("l.Sum(n => n * 2)",                                 l.Sum(n => n * 2)),
			("l.Sum(n => n * 2L)",                                l.Sum(n => n * 2L)),
			("l.Max(n => n / 2.0)",                               l.Max(n => n / 2.0)),
			("l.Average(n => n)",                                 l.Average(n => n)),
			("l.Select(n => n.ToString()).Sum(s => s.Length)",    l.Select(n => n.ToString()).Sum(s => s.Length)),
			// A body read before its parameters have types, and read again once they do: what asks
			// what a value is worth — `var`, `foreach (var …)` — waits for the second reading.
			("l.Select(n => { var m = n * 2; return m + 1; }).ToArray()", l.Select(n => { var m = n * 2; return m + 1; }).ToArray()),
			("l.Select(n => { var s = n.ToString(); return s.Length; }).ToArray()", l.Select(n => { var s = n.ToString(); return s.Length; }).ToArray()),
			("l.Select(n => n.ToString()).Select(s => { int t = 0; foreach (var c in s) t += c; return t; }).ToArray()", l.Select(n => n.ToString()).Select(s => { int t = 0; foreach (var c in s) t += c; return t; }).ToArray()),
			("l.Select(n => l.Where(m => { var d = m - n; return d > 0; }).Count()).ToArray()", l.Select(n => l.Where(m => { var d = m - n; return d > 0; }).Count()).ToArray()),
			("l.Select(n => n.ToString()?.Length).ToArray()",     l.Select(n => n.ToString()?.Length).ToArray()),
			("l.Select(n => { int s = 0; foreach (var c in n.ToString()) s += c; return s; }).ToArray()", l.Select(n => { int s = 0; foreach (var c in n.ToString()) s += c; return s; }).ToArray()),
			("l.Select(n => n.CompareTo(2)).ToArray()",           l.Select(n => n.CompareTo(2)).ToArray()),
			("l.Select(n => n.ToString().Length).ToArray()",      l.Select(n => n.ToString().Length).ToArray()),
		];

		var wrong = cases
			.Select(one => (one.Text, one.Expected, Actual: Answered(() =>
				Both.Compile<Func<List<int>, int, object>>($"{Imports}(List<int> l, int k) => (object)({one.Text})")(l, k))))
			.Where(one => !Same(one.Actual, one.Expected))
			.ToArray();

		Assert.Empty(wrong);

		static bool Same(object actual, object expected)
		{
			return actual is System.Collections.IEnumerable many && expected is System.Collections.IEnumerable all && actual is not string
				? many.Cast<object>().SequenceEqual(all.Cast<object>())
				: Equals(actual, expected);
		}

		static object Answered(Func<object> run)
		{
			try
			{
				return run();
			}
			catch (Exception thrown)
			{
				return thrown.GetType().Name + ": " + thrown.Message;
			}
		}
	}

	[Fact]
	public void A_lambda_that_says_no_types_and_is_handed_to_nothing_is_refused()
	{
		Assert.False(Both.TryParse("(int x) => { var f = n => n; return x; }").IsSuccess);
	}

	/// <summary>
	/// A lambda that says no types takes them from the delegate type of the variable it is put
	/// in, as from a parameter it is handed to.
	/// </summary>
	/// <remarks>
	/// A declaration or an assignment names the delegate as plainly as a parameter does. Such a
	/// lambda was never built for the type it was converted to, and the text was refused in the
	/// API's words, "Expression of type 'System.Delegate' cannot be used for assignment to type
	/// 'System.Func`2[…]'". Held against C# itself: each text is also written below as the C# it is.
	/// </remarks>
	[Fact]
	public void A_lambda_takes_its_parameter_types_from_the_variable_it_is_put_in()
	{
		var x     = 5;
		var wrong = new List<(string Text, int Expected, int Actual)>();

		Held("{ Func<int, int> f = y => y + x; return f(x); }", () =>
		{
			Func<int, int> f = y => y + x;

			return f(x);
		});

		Held("{ Func<int, int> f = y => y; f = y => y * x; return f(x); }", () =>
		{
			Func<int, int> f = y => y;

			f = y => y * x;

			return f(x);
		});

		Held("{ Func<int, int> f = y => y; if (x > 0) f = y => y + x; else f = y => y - x; return f(1); }", () =>
		{
			Func<int, int> f = y => y;

			if (x > 0)
				f = y => y + x;
			else
				f = y => y - x;

			return f(1);
		});

		// The body is worth an `int` and the delegate gives a `long`: widened where it is built.
		Held("{ Func<int, long> f = y => y + x; return (int)f(x); }", () =>
		{
			Func<int, long> f = y => y + x;

			return (int)f(x);
		});

		Held("{ Func<int, int, int> f = (a, b) => a * b + x; return f(2, 3); }", () =>
		{
			Func<int, int, int> f = (a, b) => a * b + x;

			return f(2, 3);
		});

		Held("{ int z = 0; Action<int> f = y => z = y + x; f(7); return z; }", () =>
		{
			int         z = 0;
			Action<int> f = y => z = y + x;

			f(7);

			return z;
		});

		// A body read before its parameters have types, and read again once they do.
		Held("{ Func<int, int> f = y => { var z = y * 2; return z + x; }; return f(x); }", () =>
		{
			Func<int, int> f = y =>
			{
				var z = y * 2;

				return z + x;
			};

			return f(x);
		});

		// An element of an array of delegates, assigned and written in the array's initializer.
		Held("{ Func<int, int>[] fs = new Func<int, int>[1]; fs[0] = y => y + x; return fs[0].Invoke(x); }", () =>
		{
			var fs = new Func<int, int>[1];

			fs[0] = y => y + x;

			return fs[0](x);
		});

		Held("{ var fs = new Func<int, int>[] { y => y * x }; return fs[0].Invoke(x); }", () =>
		{
			var fs = new Func<int, int>[] { y => y * x };

			return fs[0](x);
		});

		Held("{ Func<int> f = () => { Func<int, int> g = y => y + x; return g(1); }; return f(); }", () =>
		{
			Func<int> f = () =>
			{
				Func<int, int> g = y => y + x;

				return g(1);
			};

			return f();
		});

		Assert.Empty(wrong);

		void Held(string text, Func<int> written)
		{
			var expected = written();
			var actual   = Both.Compile<Func<int, int>>("using System; (int x) => " + text)(x);

			if (actual != expected)
				wrong.Add((text, expected, actual));
		}
	}

	/// <summary>A lambda put in a variable it does not fit, or one that names no parameters, is refused as C# refuses it.</summary>
	[Theory]
	[InlineData("(int x) => { Func<string, int> f = y => y + x; return 1; }")]
	[InlineData("(int x) => { Func<int, int> f = (a, b) => a + b; return 1; }")]
	[InlineData("(int x) => { Delegate f = y => y + x; return 1; }")]
	[InlineData("(int x) => { object f = y => y + x; return 1; }")]
	public void A_lambda_put_in_a_variable_it_does_not_fit_is_refused(string text)
	{
		Assert.False(Both.TryParse("using System; " + text).IsSuccess);
	}

	[Fact]
	public void And_from_what_the_lambda_gives_back_as_well()
	{
		// `Select<TSource, TResult>` learns `TResult` from the `Func<int, string>` it is
		// handed, which is what a built lambda is able to say.
		Assert.Equal(
			["1", "2"],
			Both.Compile<Func<System.Collections.Generic.List<int>, string[]>>(
				"using System.Collections.Generic; using System.Linq; " +
				"(List<int> l) => l.Select((int n) => n.ToString()).ToArray()")(
				new System.Collections.Generic.List<int> { 1, 2 }));
	}

	[Fact]
	public void And_a_method_needing_no_inference_is_the_better_of_two()
	{
		// C#'s tie-breaker, and the only thing that tells `Kind(int)` from `Kind<T>` when
		// both of them apply.
		Assert.Equal(
			["int", "any"],
			new[]
			{
				Both.Compile<Func<int, string>>(
					"using DotGram.Tests.ExpressionLanguage; (int x) => x.Kind()")(1),
				Both.Compile<Func<string, string>>(
					"using DotGram.Tests.ExpressionLanguage; (string s) => s.Kind()")("a"),
			});
	}

	[Fact]
	public void But_a_constraint_the_inference_breaks_leaves_no_candidate()
	{
		// Not a refusal of its own: what `MakeGenericMethod` will not make is a method C#
		// would not have found either, and a method that is not there is said in those words.
		Assert.Contains(
			"has no method 'Sized'",
			Assert.Throws<InvalidOperationException>(
				() => Both.Parse(
					"using DotGram.Tests.ExpressionLanguage; (string s) => s.Sized()")).Message);
	}

	// ── A lambda written inside an expression ───────────────────────────────────

	[Fact]
	public void A_lambda_may_be_written_where_a_value_is_wanted()
	{
		Assert.Equal(
			10,
			Both.Compile<Func<int, int>>(
				"(int x) => { var f = (int y) => y * 2; f(x) }")(5));
	}

	[Fact]
	public void And_it_may_take_nothing_and_it_may_close_over_what_is_around_it()
	{
		Assert.Equal(
			[7, 6],
			new[]
			{
				Both.Compile<Func<int, int>>("(int x) => { var f = () => 7; f() }")(5),
				Both.Compile<Func<int, int>>("(int x) => { var f = (int y) => y + x; f(1) }")(5),
			});
	}

	[Fact]
	public void And_its_parameter_is_a_name_inside_it_and_nowhere_else()
	{
		// The guard records the extent, and a name is looked up by where it is written. So
		// two lambdas beside each other may each take a `y`, and neither `y` is a name in the
		// block that holds them.
		Assert.Equal(
			6,
			Both.Compile<Func<int, int>>(
				"(int x) => { var f = (int y) => y + 1; var g = (int y) => y * 2; f(1) + g(2) }")(0));
	}

	[Fact]
	public void And_a_name_of_its_own_is_not_one_outside_it()
	{
		Assert.Contains(
			"nothing named 'y'",
			Assert.Throws<FormatException>(
				() => Both.Parse("(int x) => { var f = (int y) => y * 2; y }")).Message);
	}

	[Fact]
	public void And_a_return_inside_one_leaves_it_carrying_its_own_type()
	{
		// Two lambdas, two labels, and each label is worth what the `return`s in its own
		// lambda are worth: the inner one a string, the outer one an int. One label for the
		// text could not have been both, which is what this text is here to say — it was
		// refused outright until the label moved onto the lambda's extent.
		Assert.Equal(
			2,
			Both.Compile<Func<int, int>>(
				"(int x) => { var f = (int y) => { return \"n\" + y; }; return f(x).Length; }")(3));
	}

	// ── A block is an expression, and it holds a scope ──────────────────────────

	[Fact]
	public void A_block_is_worth_its_last_expression()
	{
		// Which is what `Expression.Block` is worth, so the language says it too: no
		// `return`, no label, just the value the block ends on.
		Assert.Equal(
			25,
			Both.Compile<Func<int, int, int>>(
				"(int x, int y) => { int sum = x + y; sum * sum }")(2, 3));
	}

	[Fact]
	public void And_being_an_expression_it_stands_wherever_one_does()
	{
		Assert.Equal(
			10,
			Both.Compile<Func<int, int>>(
				"(int x) => { int doubled = { int half = x; half * 2 }; doubled }")(5));
	}

	[Fact]
	public void And_it_stands_where_a_value_is_expected_rather_than_anywhere_at_all()
	{
		// An initializer, a `return`, a branch, the last thing in a block. Not an operand in
		// the middle of an expression: a construct reachable both as a statement and as a
		// primary is read once as each, at every level of a nest of them, and that is what
		// made a chain of three `else if`s take 1.6 seconds.
		Assert.Equal(
			[7, 7],
			new[]
			{
				Both.Compile<Func<int, int>>("(int x) => { int t = { x * 2 }; t + 1 }")(3),
				Both.Compile<Func<int, int>>("(int x) => { return { x * 2 + 1 }; }")(3),
			});
	}

	[Fact]
	public void Two_blocks_beside_each_other_may_each_declare_the_same_name()
	{
		// The case a table by name gets wrong and the reason a name is looked up by where
		// it is written: these are two variables, and legal C#. The second `t` is 100, and
		// an answer of 200 would mean the first block's `t` had been overwritten.
		Assert.Equal(
			101,
			Both.Compile<Func<int>>(
				"() => { int a = { int t = 1; t }; int b = { int t = 100; t }; a + b }")());
	}

	[Fact]
	public void And_an_inner_block_shadows_the_name_around_it()
	{
		// C# refuses this outright (CS0136); reading the nearer name is the more permissive
		// of the two answers and turns no valid C# into something else.
		Assert.Equal(
			2,
			Both.Compile<Func<int>>("() => { int t = 1; { int t = 2; t } }")());
	}

	/// <summary>The outer name again once the block that shadowed it has closed.</summary>
	/// <remarks>
	/// The case the reading of declarations turns on. They are read from the last one backwards
	/// and the first visible one is the answer, which is right because of two visible
	/// declarations the later is the inner — so here, where the inner is no longer visible, the
	/// walk has to pass it and go on to the outer rather than stop at it.
	/// </remarks>
	[Fact]
	public void And_the_name_around_it_is_itself_again_once_the_inner_block_has_closed()
	{
		Assert.Equal(
			3,
			Both.Compile<Func<int>>("() => { int t = 1; int a = { int t = 2; t }; t + a }")());
	}

	[Fact]
	public void And_a_name_the_block_beside_it_declared_is_not_in_scope()
	{
		Assert.Contains(
			"nothing named 't'",
			Assert.Throws<FormatException>(
				() => Both.Parse("() => { int a = { int t = 1; t }; t }")).Message);
	}

	[Fact]
	public void And_a_block_with_nothing_in_it_says_so()
	{
		// Nothing else refuses a block: `Expression.Block` is worth its last expression
		// whatever that is, so `{ int a = x; }` is worth the assignment and reads. Only a
		// block with no expressions at all has nothing to be worth, and the tree has no
		// such node.
		Assert.Contains(
			"has to hold something",
			Assert.Throws<FormatException>(
				() => Both.Parse("(int x) => { }")).Message);
	}

	[Fact]
	public void A_return_still_leaves_the_whole_lambda()
	{
		// The C# form, unchanged — and from a block inside a block, which is what a label
		// on the lambda rather than on a block is for.
		Assert.Equal(
			9,
			Both.Compile<Func<int, int>>(
				"(int x) => { int t = x; { return t * 3; } }")(3));
	}

	[Fact]
	public void And_a_name_nothing_declares_is_refused_by_the_binder()
	{
		// The grammar reads it — a name is a word — and the binder is what knows there is
		// no such variable, which is where docs/syntax.md §7 puts a question about scope.
		Assert.Contains(
			"nothing named 'y'",
			Assert.Throws<FormatException>(
				() => Both.Parse("(int x) => x + y")).Message);
	}

	[Fact]
	public void And_a_type_the_language_does_not_have_is_not_a_declaration()
	{
		// The guard answers rather than throws — it runs during the match, on readings
		// the parse may abandon — so a word that is not a type simply does not read as a
		// declaration, and the text is refused as text.
		Assert.False(Both.TryParse("(Widget w) => w").IsSuccess);
	}

	// ── Types, and what mixing them means ───────────────────────────────────────

	// ── Conversions C# makes without being asked ────────────────────────────────

	/// <summary>Binary numeric promotion, which is C#'s overload resolution over its operators.</summary>
	/// <remarks>
	/// Every type of the operator's list both operands convert to is a candidate, and the one
	/// better than the rest is the answer — so a constant that fits keeps `uint + 1` a
	/// `uint`, and two bytes add as `int`s.
	/// </remarks>
	[Fact]
	public void A_narrower_operand_widens_to_meet_the_wider_one()
	{
		Assert.Equal(
			[typeof(double), typeof(long), typeof(long), typeof(int), typeof(uint), typeof(decimal)],
			new[]
			{
				"(int x) => x + 1.5",
				"(long x) => x + 1",
				"(int x, uint y) => x + y",
				"(byte a, byte b) => a + b",
				"(uint x) => x + 1",
				"(decimal m) => m * 2",
			}
			.Select(text => Both.Parse(text).Body.Type));
	}

	[Fact]
	public void And_computes_what_C_sharp_computes()
	{
		Assert.Equal(4.5, Both.Compile<Func<int, double>>("(int x) => x + 1.5")(3));
	}

	[Theory]
	[InlineData("(long x, ulong y) => x + y")]   // CS0034: no one type both convert to
	[InlineData("(decimal m) => m + 1.5")]       // CS0019: a double does not widen to a decimal
	[InlineData("(ulong x) => -x")]              // CS0023: no minus over an unsigned type
	public void And_where_C_sharp_finds_no_operator_neither_does_this(string text)
	{
		Assert.False(Both.TryParse(text).IsSuccess);
	}

	[Fact]
	public void A_uint_is_negated_as_the_long_C_sharp_makes_of_it()
	{
		Assert.Equal(-3000000000L, Both.Compile<Func<long>>("() => -3000000000")());
	}

	[Fact]
	public void An_assignment_converts_what_it_assigns()
	{
		Assert.Equal(
			201.0,
			Both.Compile<Func<double>>("() => { long a = 1; byte b = 200; double d = a; d + b }")());
	}

	[Fact]
	public void And_a_constant_with_a_minus_is_still_a_constant_that_fits()
	{
		Assert.Equal((sbyte)-1, Both.Compile<Func<sbyte>>("() => { sbyte s = -1; s }")());
	}

	[Theory]
	[InlineData("() => { int a = 1.5; a }")]    // CS0266: a double does not narrow on its own
	[InlineData("() => { byte b = 300; b }")]   // CS0031: a constant that does not fit
	[InlineData("() => { sbyte s = 1u; s }")]   // only an int constant narrows
	public void But_nothing_narrows_on_its_own(string text)
	{
		Assert.False(Both.TryParse(text).IsSuccess);
	}

	[Fact]
	public void A_compound_assignment_narrows_back_to_its_target()
	{
		// C#'s `b += 10` is `b = (byte)(b + 10)`: the sum is an `int`, and it is cast back.
		Assert.Equal((byte)4, Both.Compile<Func<byte>>("() => { byte b = 250; b += 10; b }")());
	}

	[Fact]
	public void And_the_cast_back_is_checked_inside_checked()
	{
		Assert.Throws<OverflowException>(
			() => Both.Compile<Func<byte>>("() => { byte b = 250; checked(b += 10); b }")());
	}

	[Fact]
	public void A_plus_beside_text_is_concatenation()
	{
		Assert.Equal(
			["a1", "a", "1a", "ab"],
			new[]
			{
				Both.Compile<Func<string, int, string>>("(string s, int n) => s + n")("a", 1),
				Both.Compile<Func<string, string>>("(string s) => s + null")("a"),
				Both.Compile<Func<string, string>>("(string s) => 1 + s")("a"),
				Both.Compile<Func<string, string>>("(string s) => { s += \"b\"; s }")("a"),
			});
	}

	[Fact]
	public void A_conditional_is_the_type_both_branches_meet_in()
	{
		Assert.Equal(
			[typeof(long), typeof(string), typeof(int)],
			new[] { "(bool c) => c ? 1 : 2L", "(bool c) => c ? \"a\" : null", "(bool c) => c ? (byte)1 : 1" }
				.Select(text => Both.Parse(text).Body.Type));
	}

	[Fact]
	public void And_where_they_meet_in_none_it_is_refused_as_C_sharp_refuses_it()
	{
		Assert.Contains(
			"no implicit conversion between 'Int32' and 'String'",
			Both.TryParse("(bool c) => c ? 1 : \"a\"").Error,
			StringComparison.Ordinal);
	}

	[Fact]
	public void A_nullable_meets_its_value_and_null()
	{
		Assert.Equal(
			[true, false, true, 3L],
			new object[]
			{
				Both.Compile<Func<int?, bool>>("using System; (Nullable<int> n) => n == null")(null),
				Both.Compile<Func<int?, bool>>("using System; (Nullable<int> n) => n == 3")(4),
				Both.Compile<Func<int?, bool>>("using System; (Nullable<int> n) => n + 1 == 4")(3),
				Both.Compile<Func<int?, long>>("using System; (Nullable<int> n) => n ?? 3L")(null),
			});
	}

	[Fact]
	public void An_enum_combines_and_orders_as_its_number()
	{
		Assert.Equal(
			[BindingFlags.Public | BindingFlags.Static, true, true],
			new object[]
			{
				Both.Compile<Func<BindingFlags>>(
					"using System.Reflection; () => BindingFlags.Public | BindingFlags.Static")(),
				Both.Compile<Func<DayOfWeek, bool>>(
					"using System; (DayOfWeek d) => d > DayOfWeek.Monday")(DayOfWeek.Friday),
				Both.Compile<Func<DayOfWeek, bool>>(
					"using System; (DayOfWeek d) => d == 0")(DayOfWeek.Sunday),
			});
	}

	[Fact]
	public void What_a_text_names_is_remembered_only_so_far()
	{
		// What reflection answers is kept so that a name is not looked up twice — and a cache
		// keyed by what the text said is one a text can grow, since every name that is not
		// there is an answer saying so. Past the bound they are forgotten whole and worked out
		// again, which is the only thing a caller can tell from outside.
		for (var at = 0; at < 5000; at++)
			Assert.False(Both.TryParse($"(string s) => s.Nothing{at}").IsSuccess);

		Assert.Equal(3, Both.Compile<Func<string, int>>("(string s) => s.Length")("abc"));
	}

	// ── typeof, default and nameof ──────────────────────────────────────────────

	[Fact]
	public void A_type_may_stand_where_a_value_is_wanted()
	{
		// `Type` is the same rule a cast and a declaration read, so everything it can say —
		// a keyword, an array of one, a generic named through a `using` — is said here too.
		Assert.Equal(
			[typeof(int), typeof(int[]), typeof(string), typeof(List<int>)],
			new[]
			{
				"() => typeof(int)",
				"() => typeof(int[])",
				"() => typeof(string)",
				"using System.Collections.Generic; () => typeof(List<int>)",
			}
			.Select(text => Both.Compile<Func<Type>>(text)()));
	}

	[Fact]
	public void And_a_type_says_what_it_defaults_to()
	{
		Assert.Equal(
			[0, 0.0, false, null!],
			new object?[]
			{
				Both.Compile<Func<int>>("() => default(int)")(),
				Both.Compile<Func<double>>("() => default(double)")(),
				Both.Compile<Func<bool>>("() => default(bool)")(),
				Both.Compile<Func<string>>("() => default(string)")(),
			});
	}

	[Fact]
	public void And_a_bare_default_is_not_written_here()
	{
		// C# types it by what it stands against, which is the pass this language does not make.
		Assert.False(Both.TryParse("() => { int a = default; a }").IsSuccess);
	}

	[Fact]
	public void A_name_may_be_asked_for_as_it_was_written()
	{
		// The last part of it, as C#'s answer is, and nothing is looked up: `nameof(s.Nothing)`
		// is a string where `s.Nothing` is an error.
		Assert.Equal(
			["x", "Length", "Nothing"],
			new[] { "(int x) => nameof(x)", "(string s) => nameof(s.Length)", "(string s) => nameof(s.Nothing)" }
				.Select(text => Both.Parse(text).Body)
				.Select(body => (string)((ConstantExpression)body).Value!));
	}

	[Fact]
	public void And_none_of_the_three_words_stops_a_name_that_begins_with_one()
	{
		// §4.6: a keyword is a whole word, so `typeofSomething` is a name like any other.
		Assert.Equal(
			7,
			Both.Compile<Func<int, int>>(
				"(int x) => { int nameofTotal = x + 2; nameofTotal }")(5));
	}

	// ── using: what a name written as a type may mean ───────────────────────────

	[Fact]
	public void The_namespaces_a_new_project_gets_are_imported_and_no_others()
	{
		// Igor, 2026-09-26: the set the older template gives a new project, and nothing beyond
		// it. `Math` is in `System` and needs no `using`; `Twofold` is in a namespace of this
		// test assembly's and needs one, or to be written whole.
		Assert.Equal(
			[true, true, false, true, true],
			new[]
			{
				"() => Math.PI",
				"() => new System.Text.StringBuilder().Length",
				"() => Twofold.Where()",
				"using DotGram.Tests.ExpressionLanguage.Elsewhere; () => Twofold.Where()",
				"() => DotGram.Tests.ExpressionLanguage.Elsewhere.Twofold.Where()",
			}
				.Select(text => Both.TryParse(text).IsSuccess));
	}

	[Fact]
	public void A_using_lasts_as_long_as_its_text()
	{
		// Read by one parse and gone for the next: nothing about it outlives the reading.
		// Not over `System`, which every text now gets (ResolutionScope.DefaultImports) and
		// which would make the second reading succeed for a reason that is not this one.
		Assert.True(Both.TryParse(
			"using DotGram.Tests.ExpressionLanguage.Elsewhere; () => Twofold.Where()").IsSuccess);

		Assert.False(Both.TryParse("() => Twofold.Where()").IsSuccess);
	}

	[Fact]
	public void A_name_two_usings_both_give_is_ambiguous()
	{
		// C#'s CS0104, and not whichever namespace happened to be named first.
		Assert.Contains(
			"'Twin' is an ambiguous reference",
			Both.TryParse(
				"using DotGram.Tests.ExpressionLanguage.Left; using DotGram.Tests.ExpressionLanguage.Right; " +
				"() => Twin.Value").Error,
			StringComparison.Ordinal);
	}

	[Fact]
	public void And_either_alone_is_not()
	{
		Assert.Equal(
			[1, 2],
			new[] { "Left", "Right" }.Select(
				side => Both.Compile<Func<int>>(
					$"using DotGram.Tests.ExpressionLanguage.{side}; () => Twin.Value")()));
	}

	[Fact]
	public void A_nested_type_is_named_through_the_type_that_holds_it()
	{
		// Metadata calls it `System.Environment+SpecialFolder`, which no name written with
		// dots reaches: `Environment` is found first, and `SpecialFolder` inside it.
		Assert.Equal(
			Environment.SpecialFolder.Desktop,
			Both.Compile<Func<Environment.SpecialFolder>>(
				"using System; () => Environment.SpecialFolder.Desktop")());
	}

	[Fact]
	public void The_calling_assembly_names_its_internal_types_and_members_as_its_own_code_does()
	{
		// `Hidden` is internal to this assembly, which is the one calling: C# written here
		// names it, its internal constructor and its internal members, and so does a text
		// read for it — through `Compile`, so the compiled tree is what reaches them.
		Assert.Equal(
			[42, 3, 7],
			new[] { "() => new Hidden(21).Twice()", "() => new Hidden(3).Value", "() => Hidden.Seven" }.Select(
				text => Both.Compile<Func<int>>("using DotGram.Tests.ExpressionLanguage; " + text)()));
	}

	[Fact]
	public void But_not_another_assembly_s()
	{
		// `System.SR` is internal to the runtime's own library: nameable there, and not here.
		Assert.NotNull(typeof(object).Assembly.GetType("System.SR"));
		Assert.False(Both.TryParse("() => System.SR.ArgumentNull_Generic").IsSuccess);
	}

	// ── Calls: the overload C# would choose ─────────────────────────────────────

	[Fact]
	public void An_argument_converts_to_its_parameter_as_C_sharp_converts_it()
	{
		Assert.Equal(
			[2.0, "a1", true],
			new object[]
			{
				Both.Compile<Func<int, double>>("using System; (int x) => Math.Sqrt(x)")(4),
				Both.Compile<Func<int, string>>("using System; (int x) => String.Concat(\"a\", x)")(1),
				Both.Compile<Func<object, bool>>("(object o) => o.Equals(1)")(1),
			});
	}

	[Fact]
	public void And_of_several_that_fit_the_better_one_is_called()
	{
		// `Math.Abs(-3)` is the `int` overload, the exact one; `Math.Max(2, 3L)` the `long`
		// one, the `int` widening to meet it; two strings are joined as strings and not as
		// objects.
		Assert.Equal(
			[typeof(int), typeof(long), typeof(string)],
			new[] { "() => Math.Abs(-3)", "() => Math.Max(2, 3L)", "(string s) => String.Concat(s, s)" }
				.Select(text => Both.Parse("using System; " + text).Body.Type));
	}

	[Fact]
	public void A_params_array_may_be_written_out_and_a_default_left_out()
	{
		Assert.Equal(
			["1-2-3", "30", "7"],
			new[]
			{
				Both.Compile<Func<string>>("using System; () => String.Join(\"-\", 1, 2, 3)")(),
				Both.Compile<Func<string>>(
					"using DotGram.Tests.ExpressionLanguage; () => Tools.Scaled(3).ToString()")(),
				Both.Compile<Func<string>>(
					"using DotGram.Tests.ExpressionLanguage; () => Tools.Scaled(7, 1).ToString()")(),
			});
	}

	[Theory]
	[InlineData("using DotGram.Tests.ExpressionLanguage; (long x) => Tools.Pick(x)", "ambiguous")]
	[InlineData("(string s) => s.substring(1)",                                   "no method 'substring'")]
	[InlineData("(string s) => s.length",                                         "no property or field named 'length'")]
	public void And_where_C_sharp_would_refuse_the_call_so_does_this(string text, string said)
	{
		var match = Both.TryParse(text);

		Assert.False(match.IsSuccess);
		Assert.Contains(said, match.Error, StringComparison.Ordinal);
	}

	[Fact]
	public void A_delegate_an_array_a_collection_and_a_case_convert_what_they_are_given()
	{
		Assert.Equal(
			[4L, 3.5, 3L, 10, 5L],
			new object[]
			{
				Both.Compile<Func<Func<long, long>, long>>(
					"using System; (Func<long, long> f) => f(1)")(n => n + 3),
				Both.Compile<Func<double>>("() => new double[] { 1, 2.5 }[0] + 2.5")(),
				Both.Compile<Func<long>>(
					"using System.Collections.Generic; () => new List<long>() { 1, 2 }[1] + 1")(),
				Both.Compile<Func<byte, int>>(
					"(byte b) => { int r = 0; switch (b) { case 1: r = 10; break; } r }")(1),
				Both.Compile<Func<int, long>>("(int x) => x")(5),
			});
	}

	[Fact]
	public void And_two_doubles_add_as_doubles()
	{
		Assert.Equal(3.5, Both.Compile<Func<double, double>>("(double x) => x + 1.5")(2));
	}

	// ── Constants say their type the way C# does ────────────────────────────────

	[Fact]
	public void A_suffix_says_which_type_a_constant_is()
	{
		Assert.Equal(
			[typeof(int), typeof(long), typeof(decimal), typeof(double), typeof(double), typeof(decimal)],
			new[] { "1", "1L", "1m", "1d", "1.5", "1.5m" }
				.Select(text => Both.Parse($"() => {text}").Body.Type));
	}

	[Theory]
	[InlineData("(long x) => x + 1L", 3L, 4L)]
	[InlineData("(long x) => x * 2L", 3L, 6L)]
	public void And_a_suffixed_constant_computes_in_its_own_type(string text, long argument, long expected)
	{
		Assert.Equal(expected, Both.Compile<Func<long, long>>(text)(argument));
	}

	[Fact]
	public void And_a_decimal_stays_a_decimal()
	{
		Assert.Equal(
			7.5m,
			Both.Compile<Func<decimal, decimal>>("(decimal x) => x * 1.5m")(5m));
	}

	[Fact]
	public void And_the_suffix_belongs_to_the_number_rather_than_standing_beside_it()
	{
		// Lexical, so nothing may come between: `1 L` is a constant and then a name, and
		// a lambda made of those two is not this language.
		Assert.False(Both.TryParse("() => 1 L").IsSuccess);
	}

	[Fact]
	public void And_a_name_may_still_begin_with_a_suffix_letter()
	{
		// The suffix is a character set rather than a word literal, so it carries no
		// §4.6 boundary of its own — and `m` and `L` remain perfectly good names.
		Assert.Equal(4, Both.Compile<Func<int, int>>("(int m) => m + 1")(3));
	}

	// ── Bases, text and characters ──────────────────────────────────────────────

	[Theory]
	[InlineData("0x1F", 31)]
	[InlineData("0xff", 255)]
	[InlineData("0B1010", 10)]
	[InlineData("0b1", 1)]
	public void A_base_is_a_prefix_and_the_digits_are_its_own(string text, int expected)
	{
		Assert.Equal(expected, Both.Compile<Func<int>>($"() => {text}")());
	}

	[Fact]
	public void And_a_base_takes_the_long_suffix_too()
	{
		Assert.Equal(255L, Both.Compile<Func<long>>("() => 0xFFL")());
	}

	[Theory]
	[InlineData("\"\"", "")]
	[InlineData("\"abc\"", "abc")]
	[InlineData("\"a b\"", "a b")]
	[InlineData("\"a\\tb\"", "a\tb")]
	[InlineData("\"a\\\\b\"", "a\\b")]
	[InlineData("\"say \\\"x\\\"\"", "say \"x\"")]
	[InlineData("\"\\u0041\"", "A")]
	public void A_string_is_its_parts_joined(string text, string expected)
	{
		// An escape is an alternative of the grammar naming the character it stands for,
		// and a run that needs none is one part — so the decoding is the grammar's, and
		// `string.Concat` is what puts them back together.
		Assert.Equal(expected, Both.Compile<Func<string>>($"() => {text}")());
	}

	[Theory]
	[InlineData("'a'", 'a')]
	[InlineData("'\\n'", '\n')]
	[InlineData("'\\''", '\'')]
	[InlineData("'\\\\'", '\\')]
	[InlineData("'\\u0041'", 'A')]
	public void A_character_is_one_part_of_the_same_kind(string text, char expected)
	{
		Assert.Equal(expected, Both.Compile<Func<char>>($"() => {text}")());
	}

	[Fact]
	public void And_text_compares_as_text()
	{
		Assert.True(Both.Compile<Func<string, bool>>("(string s) => s == \"yes\"")("yes"));
	}

	[Fact]
	public void And_an_unterminated_string_is_not_this_language()
	{
		Assert.False(Both.TryParse("() => \"abc").IsSuccess);
	}

	/// <summary>
	/// And it is not yet one: the text ends inside it, and more text could finish it, so the
	/// reading is starved rather than refused (§7.5) — a string of every kind, a character, the
	/// hole of an interpolated one, and the beginning of one.
	/// </summary>
	[Theory]
	[InlineData("() => \"abc")]
	[InlineData("() => \"a\\u00")]
	[InlineData("() => '\\")]
	[InlineData("() => @\"a\"\"")]
	[InlineData("() => $\"{1 + ")]
	[InlineData("() => $\"a}")]
	[InlineData("() => $$\"\"\"{{1}")]
	[InlineData("() => \"\"\"\nabc")]
	[InlineData("() => \"\"\"\"\"\"\"")]
	[InlineData("() => $")]
	[InlineData("() => @")]
	public void And_a_string_the_text_ends_inside_of_is_starved(string text)
	{
		Assert.Equal(ExpressionParser.Outcome.Incomplete, Both.TryParse(text).Outcome);
	}

	/// <summary>
	/// But one that could not be finished is refused where it went wrong: an escape C# does not
	/// have, a brace closing nothing, a character no token begins with.
	/// </summary>
	[Theory]
	[InlineData("() => \"\\q")]
	[InlineData("() => $\"\"\"a}x\"")]
	[InlineData("() => 'ab")]
	[InlineData("() => 1 #")]
	public void But_a_string_that_cannot_be_finished_is_refused(string text)
	{
		Assert.Equal(ExpressionParser.Outcome.NoMatch, Both.TryParse(text).Outcome);
	}

	[Fact]
	public void A_comparison_answers_bool()
	{
		Assert.True(Both.Compile<Func<int, bool>>("(int x) => x > 2 && x < 10")(5));
	}

	[Fact]
	public void And_the_word_true_is_a_value_rather_than_a_name()
	{
		// §4.6 weaves a boundary round a keyword, so `trueish` would be a name — which is
		// the whole reason this grammar declares a `wordboundary`.
		Assert.True(Both.Compile<Func<int, bool>>("(int x) => true")(0));
	}

	// ── Types by name, and everything a name in metadata unlocks ────────────────

	[Fact]
	public void A_name_is_a_type_where_the_namespaces_say_it_is()
	{
		// The keywords are the grammar's, written as `typeof(int)` where C# reads them. A
		// name is the text's: what `Exception` means is a question about which namespaces to
		// look in, and a `using` is how the text says which.
		Assert.Equal(
			[typeof(Exception), typeof(string), typeof(long)],
			new[] { "(object o) => o as Exception", "(object o) => o as String", "(int x) => (long)x" }
				.Select(text => Both.Parse("using System; " + text).Body.Type));
	}

	[Fact]
	public void An_instance_member_and_a_call_are_found_as_C_sharp_finds_them()
	{
		// A property by its exact name, and of the methods by a name the one C# would call.
		Assert.Equal(
			[3, 2, "ABC"],
			new object[]
			{
				Both.Compile<Func<string, int>>("(string s) => s.Length")("abc"),
				Both.Compile<Func<string, int>>("(string s) => s.IndexOf(\"c\")")("abc"),
				Both.Compile<Func<string, string>>("(string s) => s.ToUpperInvariant()")("abc"),
			});
	}

	[Fact]
	public void A_member_is_found_on_the_interface_that_declares_it()
	{
		// `Count` is `ICollection<T>`'s and an `IList<T>` inherits it — through its base
		// interfaces, which are not its base type, so a search up `BaseType` never meets it.
		Assert.Equal(
			3,
			Both.Compile<Func<IList<int>, int>>(
				"using System.Collections.Generic; (IList<int> l) => l.Count")([1, 2, 3]));
	}

	[Theory]
	[InlineData("using System; (Exception e) => e._message")]
	[InlineData("(string s) => { s.Empty = \"\"; s }")]
	public void And_a_member_C_sharp_could_not_reach_from_here_is_not_one(string text)
	{
		// A private field, and a static one read through a value: C# reads neither, and the
		// API's own `PropertyOrField` reached the first.
		Assert.False(Both.TryParse(text).IsSuccess);
	}

	[Fact]
	public void A_static_member_names_its_type_first()
	{
		Assert.Equal(
			[7, 3.0, ""],
			new object[]
			{
				Both.Compile<Func<int, int>>("using System; (int x) => Math.Max(x, 7)")(3),
				Both.Compile<Func<double>>("using System; () => Math.Floor(3.7)")(),
				Both.Compile<Func<string>>("using System; () => String.Empty")(),
			});
	}

	[Fact]
	public void And_a_dotted_name_is_a_type_only_as_far_as_it_resolves()
	{
		// `System.Math.Max` resolves whole; `s.Length` does not resolve at all and is read
		// as a name and a member of it. The greedy name gives back a part at a time.
		Assert.Equal(7, Both.Compile<Func<int, int>>("(int x) => System.Math.Max(x, 7)")(3));
	}

	[Fact]
	public void A_constructor_is_chosen_by_what_fits_its_arguments()
	{
		Assert.Equal(
			"boom",
			Both.Compile<Func<string, string>>(
				"using System; (string s) => new Exception(s).Message")("boom"));
	}

	[Fact]
	public void An_array_is_made_by_size_or_by_what_is_in_it()
	{
		Assert.Equal(
			[4, 3, 20],
			new[]
			{
				Both.Compile<Func<int>>("() => new int[4].Length")(),
				Both.Compile<Func<int>>("() => new int[] { 10, 20, 30 }.Length")(),
				Both.Compile<Func<int>>("() => new int[] { 10, 20, 30 }[1]")(),
			});
	}

	[Fact]
	public void And_an_index_is_the_array_node_or_the_indexer_by_what_it_reads()
	{
		// Two factories and one syntax, told apart by the operand rather than by the text:
		// an array's element is a node of this tree, anything else's is a property.
		Assert.Equal(
			['b', 20],
			new object[]
			{
				Both.Compile<Func<string, char>>("(string s) => s[1]")("abc"),
				Both.Compile<Func<int>>("() => new int[] { 10, 20 }[1]")(),
			});
	}

	[Theory]
	[InlineData("(object o) => o is string", "abc", true)]
	[InlineData("(object o) => o is string", 42, false)]
	public void Is_asks_the_type_and_as_answers_null(string text, object argument, bool expected)
	{
		Assert.Equal(expected, Both.Compile<Func<object, bool>>(text)(argument));
	}

	[Fact]
	public void And_as_answers_null_where_it_is_not_that()
	{
		Assert.Null(Both.Compile<Func<object, string>>("(object o) => o as string")(42));
	}

	[Fact]
	public void A_generic_type_is_named_with_what_it_is_over()
	{
		// Metadata names it by arity — `Func`2` — which is one more thing about the runtime
		// rather than about the language, and so is the host's. The grammar reads a name, a
		// `<`, some types and a `>`, which is what every language calls a generic type.
		Assert.Equal(
			8,
			Both.Compile<Func<Func<int, int>, int, int>>(
				"using System; (Func<int, int> f, int x) => f(x) * 2")(n => n + 3, 1));
	}

	[Fact]
	public void And_a_type_may_be_an_array_of_one()
	{
		Assert.Equal(
			[3, 20],
			new[]
			{
				Both.Compile<Func<int[], int>>("(int[] a) => a.Length")([1, 2, 3]),
				Both.Compile<Func<int[], int>>("(int[] a) => a[1] * 10")([1, 2, 3]),
			});
	}

	[Fact]
	public void An_initializer_sets_what_it_names()
	{
		// Which member a name is cannot be known where the name is read — the type is a
		// sibling of the braces rather than something above them — so the pair travels as
		// text and a value, and the member is found where the type is in hand.
		Assert.Equal(
			"boom",
			Both.Compile<Func<string, string>>(
				"using System; (string s) => new Exception() { Source = s }.Source")("boom"));
	}

	[Fact]
	public void And_a_collection_initializer_adds_what_it_lists()
	{
		// `List` is in a namespace the text has to name, which is what a `using` is for.
		Assert.Equal(
			3,
			Both.Compile<Func<int>>(
				"using System.Collections.Generic; () => new List<int>() { 10, 20, 30 }.Count")());
	}

	[Fact]
	public void A_member_and_an_element_may_be_written_to()
	{
		// The API keeps reading an element apart from writing one — `ArrayIndex` answers
		// with a value and `ArrayAccess` with the element — and which is meant is decided by
		// which side of the `=` it stands on, which the grammar knows and the API cannot.
		Assert.Equal(
			[7, "set"],
			new object[]
			{
				Both.Compile<Func<int[], int>>("(int[] a) => { a[1] = 7; a[1] }")([1, 2, 3]),
				Both.Compile<Func<string>>(
					"using System; () => { Exception e = new Exception(); e.Source = \"set\"; e.Source }")(),
			});
	}

	[Fact]
	public void And_a_compound_assignment_writes_to_a_name_or_a_member()
	{
		// Not to an element, and that is a measurement rather than a taste: an index is an
		// expression, and eleven alternatives reading it eleven times before finding out
		// which operator they are made `a[a[a[a[0]]]] = 1` take most of a second.
		Assert.False(Both.TryParse("(int[] a) => { a[1] += 7; a[1] }").IsSuccess);
	}

	// ── try, catch, finally, throw ──────────────────────────────────────────────

	[Theory]
	[InlineData(2, 5)]
	[InlineData(0, -1)]
	public void A_try_catches_what_the_runtime_throws(int argument, int expected)
	{
		Assert.Equal(
			expected,
			Both.Compile<Func<int, int>>(
				"using System; " +
				"(int n) => { int r = 0; try { r = 10 / n; } catch (DivideByZeroException e) { r = -1; } r }")
				(argument));
	}

	[Fact]
	public void And_a_finally_runs_either_way()
	{
		// Three shapes and three factories, and the grammar says which by what is written.
		// A `finally` with no `catch` does not swallow what it runs after, so the last of
		// these leaves by the exception with its `r += 1` already done.
		Assert.Equal(
			[11, 0, 6],
			new[]
			{
				Both.Compile<Func<int, int>>(
					"using System; " +
					"(int n) => { int r = 0; try { r = 10 / n; } catch (Exception e) { r = -1; } finally { r += 1; } r }")(1),
				Both.Compile<Func<int, int>>(
					"using System; " +
					"(int n) => { int r = 0; try { r = 10 / n; } catch (Exception e) { r = -1; } finally { r += 1; } r }")(0),
				Both.Compile<Func<int, int>>(
					"(int n) => { int r = 0; try { r = 10 / n; } finally { r += 1; } r }")(2),
			});
	}

	[Fact]
	public void And_the_caught_variable_belongs_to_its_handler()
	{
		Assert.Equal(
			"Attempted to divide by zero.",
			Both.Compile<Func<string>>(
				"using System; " +
				"() => { string m = \"\"; int z = 0; try { m = (10 / z).ToString(); } catch (Exception e) { m = e.Message; } m }")());
	}

	[Fact]
	public void And_a_throw_is_a_statement_that_never_comes_back()
	{
		Assert.Equal(
			"no",
			Assert.Throws<InvalidOperationException>(
				() => Both.Compile<Func<int, int>>(
					"using System; (int n) => { if (n < 0) throw new InvalidOperationException(\"no\"); n }")(-1))
				.Message);
	}

	// ── Statements ──────────────────────────────────────────────────────────────

	[Theory]
	[InlineData("(int x) => { int a = 0; if (x > 0) a = 1; else a = 2; a }", 3, 1)]
	[InlineData("(int x) => { int a = 0; if (x > 0) a = 1; else a = 2; a }", -3, 2)]
	[InlineData("(int x) => { int a = 5; if (x > 0) a = 1; a }", -3, 5)]
	public void An_if_reads_as_a_statement(string text, int argument, int expected)
	{
		Assert.Equal(expected, Both.Compile<Func<int, int>>(text)(argument));
	}

	[Fact]
	public void And_with_an_else_it_is_worth_what_its_branches_are()
	{
		// `Expression.Condition` with both branches the same type is a value, so the `if`
		// is one — which `?:` cannot stand in for, because a branch of `?:` is an
		// expression and this one takes a statement, blocks and declarations included.
		Assert.Equal(
			[1, 12],
			new[]
			{
				Both.Compile<Func<int, int>>("(int x) => if (x > 0) 1 else -1")(3),
				Both.Compile<Func<int, int>>(
					"(int x) => { int n = if (x > 0) { int t = x; t * 4 } else 0; n }")(3),
			});
	}

	[Theory]
	[InlineData(3, 1)]
	[InlineData(-3, 0)]
	public void And_branches_worth_different_things_make_it_worth_nothing(int argument, int expected)
	{
		// `Expression.Condition` is one factory with two answers, and which one an `if` meant
		// is a question about this API rather than about the language — so the host answers
		// it and the grammar stays the shape every language writes. Here the branches have
		// no type in common, one of them being a `return`, so the `if` is worth nothing and
		// the block is worth what follows it.
		Assert.Equal(
			expected,
			Both.Compile<Func<int, int>>(
				"(int x) => { int a = 0; if (x > 0) a = 1; else { return 0; } a }")(argument));
	}

	[Fact]
	public void A_while_loop_runs_until_its_test_says_otherwise()
	{
		Assert.Equal(
			120,
			Both.Compile<Func<int, int>>(
				"(int n) => { int i = 0; int f = 1; while (i < n) { i++; f *= i; } f }")(5));
	}

	[Fact]
	public void A_do_loop_runs_once_before_it_asks()
	{
		Assert.Equal(
			[6, 1],
			new[]
			{
				Both.Compile<Func<int, int>>(
					"(int n) => { int i = 0; int c = 0; do { i++; c += i; } while (i < n); c }")(3),
				Both.Compile<Func<int, int>>(
					"(int n) => { int i = 0; int c = 0; do { i++; c += i; } while (i < n); c }")(0),
			});
	}

	[Fact]
	public void A_for_loop_holds_its_own_variable()
	{
		// The initializer's `i` belongs to the loop and not to what is around it, which is
		// the same scope machinery a block uses — a `for` records an extent of its own.
		Assert.Equal(
			10,
			Both.Compile<Func<int, int>>(
				"(int n) => { int sum = 0; for (int i = 0; i < n; i++) { sum += i; } sum }")(5));
	}

	[Fact]
	public void And_a_name_the_loop_declared_is_not_in_scope_after_it()
	{
		Assert.Contains(
			"nothing named 'i'",
			Assert.Throws<FormatException>(
				() => Both.Parse("(int n) => { for (int i = 0; i < n; i++) { n += 1; } i }"))
				.Message);
	}

	[Fact]
	public void Break_and_continue_name_the_loop_they_are_written_in()
	{
		Assert.Equal(
			25,
			Both.Compile<Func<int, int>>(
				"(int n) => { int sum = 0; for (int i = 0; i < n; i++) { if (i % 2 == 0) continue; sum += i; } sum }")(10));
	}

	[Fact]
	public void And_a_break_leaves_the_innermost_one()
	{
		Assert.Equal(
			3,
			Both.Compile<Func<int, int>>(
				"(int n) => { int c = 0; for (int i = 0; i < n; i++) { for (int j = 0; j < n; j++) { if (j == 1) break; c++; } } c }")(3));
	}

	[Fact]
	public void And_a_break_outside_every_loop_is_refused()
	{
		Assert.Contains(
			"inside no loop and no switch",
			Assert.Throws<FormatException>(
				() => Both.Parse("(int x) => { break; x }")).Message);
	}

	[Theory]
	[InlineData(1, 10)]
	[InlineData(2, 20)]
	[InlineData(9, -1)]
	public void A_switch_chooses_by_value(int argument, int expected)
	{
		Assert.Equal(
			expected,
			Both.Compile<Func<int, int>>(
				"(int n) => { int r = 0; switch (n) { case 1: r = 10; break; case 2: r = 20; break; default: r = -1; } r }")
				(argument));
	}

	/// <summary>A case holds one body under several labels, stacked or joined by `or`.</summary>
	[Theory]
	[InlineData("(int n) => { int r = 0; switch (n) { case 1: case 2: r = 10; break; default: r = -1; } r }")]
	[InlineData("(int n) => { int r = 0; switch (n) { case 1 or 2: r = 10; break; default: r = -1; } r }")]
	public void A_case_holds_one_body_under_several_labels(string text)
	{
		var chosen = Both.Compile<Func<int, int>>(text);

		Assert.Equal(10, chosen(1));
		Assert.Equal(10, chosen(2));
		Assert.Equal(-1, chosen(3));
	}

	// ── `x switch { … }`, the expression ────────────────────────────────────────

	[Theory]
	[InlineData(1, 10)]
	[InlineData(2, 10)]
	[InlineData(3, 30)]
	[InlineData(9, -1)]
	public void A_switch_expression_is_worth_the_arm_that_matches(int argument, int expected)
	{
		Assert.Equal(
			expected,
			Both.Compile<Func<int, int>>("(int n) => n switch { 1 or 2 => 10, 3 => 30, _ => -1 }")(argument));
	}

	/// <summary>
	/// Over what a case label takes: a character, a string — seven of them, the count from which
	/// the API hashes rather than compares — and two types with an equality of their own.
	/// </summary>
	[Fact]
	public void And_over_a_character_a_string_a_decimal_and_a_big_integer()
	{
		var letter = Both.Compile<Func<char, int>>("(char c) => c switch { 'a' or 'b' => 1, 'c' => 2, _ => 0 }");
		var word   = Both.Compile<Func<string, int>>(
			"(string s) => s switch { \"a\" => 1, \"b\" => 2, \"c\" => 3, \"d\" => 4, \"e\" => 5, \"f\" => 6, \"g\" => 7, _ => 0 }");
		var amount = Both.Compile<Func<decimal, int>>("(decimal d) => d switch { 1 or 2.5m => 1, _ => 0 }");
		var whole  = Both.Compile<Func<BigInteger, bool>>("using System.Numerics;\n(BigInteger n) => n switch { 1 or 2 => true, _ => false }");

		Assert.Equal((1, 1, 2, 0), (letter('a'), letter('b'), letter('c'), letter('z')));
		Assert.Equal((1, 7, 0), (word("a"), word("g"), word("z")));
		Assert.Equal((1, 1, 0), (amount(1m), amount(2.5m), amount(3m)));
		Assert.Equal((true, true, false), (whole(1), whole(2), whole(3)));
	}

	/// <summary>A constant put through the author's implicit operator is a constant of the target, made once.</summary>
	[Fact]
	public void And_a_constant_through_an_implicit_operator_is_folded()
	{
		var chosen = Assert.IsAssignableFrom<SwitchExpression>(
			Both.Parse("using System.Numerics;\n(BigInteger n) => n switch { 1 => true, _ => false }").Body);

		var test = Assert.IsAssignableFrom<ConstantExpression>(Assert.Single(Assert.Single(chosen.Cases).TestValues));

		Assert.Equal(BigInteger.One, test.Value);
	}

	/// <summary>Where C# puts it: over a unary and under the ladder.</summary>
	[Fact]
	public void And_it_stands_over_a_unary_and_under_the_ladder()
	{
		Assert.Equal(20, Both.Compile<Func<int, int>>("(int n) => 2 * n switch { 1 => 10, _ => 1 }")(1));
		Assert.Equal(5,  Both.Compile<Func<int, int>>("(int n) => -n switch { -1 => 5, _ => 0 }")(1));
	}

	/// <summary>Typed as a `?:` is: the one type every arm converts to, and refused where there is none.</summary>
	[Fact]
	public void And_it_is_typed_as_a_conditional_is()
	{
		Assert.Equal(typeof(double), Both.Parse("(int n) => n switch { 1 => 1, _ => 2.5 }").Body.Type);
		Assert.Equal(typeof(string), Both.Parse("(int n) => n switch { 1 => null, _ => \"a\" }").Body.Type);

		Assert.Contains(
			"no implicit conversion between 'Int32' and 'String'",
			Both.TryParse("(int n) => n switch { 1 => 1, _ => \"a\" }").Error,
			StringComparison.Ordinal);
	}

	/// <summary>Without `_`, a value no arm matches throws, as C#'s does.</summary>
	[Fact]
	public void And_without_a_discard_a_value_no_arm_matches_throws()
	{
		var chosen = Both.Compile<Func<int, int>>("(int n) => n switch { 1 => 10 }");

		Assert.Equal(10, chosen(1));
		Assert.Contains(
			"Non-exhaustive",
			Assert.Throws<InvalidOperationException>(() => chosen(2)).Message,
			StringComparison.Ordinal);
	}

	/// <summary>An arm after `_` is never reached, and is refused rather than dropped.</summary>
	[Fact]
	public void And_an_arm_after_the_discard_is_refused()
	{
		Assert.Contains(
			"never reached",
			Both.TryParse("(int n) => n switch { _ => 0, 1 => 1 }").Error,
			StringComparison.Ordinal);
	}

	/// <summary>A bare name in a pattern is the name and not a lambda's parameter, and the last arm may end in a comma.</summary>
	[Fact]
	public void And_a_pattern_may_be_a_name_and_the_last_arm_may_end_in_a_comma()
	{
		var chosen = Both.Compile<Func<int, int, int>>("(int n, int limit) => n switch { limit => 10, _ => 0, }");

		Assert.Equal(10, chosen(3, 3));
		Assert.Equal(0,  chosen(3, 4));
	}

	[Fact]
	public void And_a_break_in_a_case_leaves_the_switch_and_not_the_loop()
	{
		// C#'s rule, and the reason a switch records an extent of its own: were the jump to
		// name the loop, this would stop at 2 and answer 1 rather than 8.
		Assert.Equal(
			8,
			Both.Compile<Func<int, int>>(
				"(int n) => { int sum = 0; for (int i = 0; i < n; i++) { switch (i) { case 2: break; default: sum += i; } } sum }")(5));
	}

	/// <summary>A `continue` passes a switch by, since a switch is nothing a `continue` may name.</summary>
	[Fact]
	public void A_continue_inside_a_switch_names_the_loop_around_it()
	{
		Assert.Equal(
			5,
			Both.Compile<Func<int, int>>(
				"(int n) => { int s = 0; for (int i = 0; i < n; i++) { switch (i) { case 1: continue; } s += i; } s }")(4));
	}

	/// <summary>And a `break` in a loop inside a case leaves the loop and not the switch.</summary>
	[Fact]
	public void A_break_inside_a_loop_inside_a_case_leaves_the_loop()
	{
		Assert.Equal(
			5,
			Both.Compile<Func<int, int>>(
				"(int n) => { switch (n) { case 1: while (true) { break; } n = 5; break; } n }")(1));
	}

	/// <summary>A lambda is where a jump's reach ends: one written inside a loop is inside no loop.</summary>
	[Fact]
	public void A_break_inside_a_lambda_inside_a_loop_is_refused()
	{
		Assert.Contains(
			"inside no loop and no switch",
			Assert.Throws<FormatException>(
				() => Both.Parse("(int n) => { while (n > 0) { var f = (int y) => { break; }; n--; } n }")).Message);
	}

	/// <summary>The initializer of a `for` is no part of the loop, so a jump there leaves nothing.</summary>
	[Fact]
	public void A_break_in_the_initializer_of_a_for_is_refused()
	{
		Assert.Contains(
			"inside no loop and no switch",
			Assert.Throws<FormatException>(
				() => Both.Parse("(int n) => { for (break; n < 1; n++) { } n }")).Message);
	}

	/// <summary>A `return` in a lambda written in a loop leaves that lambda, and one after the loop the outer.</summary>
	[Fact]
	public void A_return_inside_a_lambda_inside_a_loop_leaves_that_lambda()
	{
		Assert.Equal(
			6,
			Both.Compile<Func<int, int>>(
				"(int n) => { int s = 0; for (int i = 0; i < n; i++) { var f = (int y) => { return y * 2; }; s += f(i); } return s; }")(3));
	}

	/// <summary>
	/// And one in a lambda that says no types, whose body is read again once it has them — under
	/// the mark the body places itself, and not the one the lambda around it placed.
	/// </summary>
	[Fact]
	public void A_return_inside_an_untyped_lambda_inside_a_loop_leaves_that_lambda()
	{
		Assert.Equal(
			3,
			Both.Compile<Func<int[], int>>(
				"using System.Linq; (int[] a) => { int s = 0; foreach (var n in a) " +
				"{ s += a.Select(m => { if (m > n) return 1; return 0; }).Sum(); } return s; }")([1, 2, 3]));
	}

	// ── Assignment, which is where a statement gets its work done ───────────────

	[Theory]
	[InlineData("(int x) => { int a = x; a += 5; a *= 2; a }", 1, 12)]
	[InlineData("(int x) => { int a = x; a -= 1; a }", 5, 4)]
	[InlineData("(int x) => { int a = x; a /= 2; a }", 9, 4)]
	[InlineData("(int x) => { int a = x; a %= 3; a }", 8, 2)]
	[InlineData("(int x) => { int a = x; a <<= 2; a }", 3, 12)]
	[InlineData("(int x) => { int a = x; a >>= 1; a }", 8, 4)]
	[InlineData("(int x) => { int a = x; a &= 6; a }", 3, 2)]
	[InlineData("(int x) => { int a = x; a |= 4; a }", 3, 7)]
	[InlineData("(int x) => { int a = x; a ^= 1; a }", 3, 2)]
	public void Every_compound_assignment_C_sharp_writes_is_here(string text, int argument, int expected)
	{
		Assert.Equal(expected, Both.Compile<Func<int, int>>(text)(argument));
	}

	[Fact]
	public void And_an_assignment_is_worth_what_it_assigned()
	{
		// Which is C#'s rule and the API's both, and is what makes `a = b = c` read.
		Assert.Equal(
			7,
			Both.Compile<Func<int>>("() => { int a = 0; int b = 0; a = b = 7; a }")());
	}

	[Theory]
	[InlineData("(int x) => { int a = x; int b = a++; b * 10 + a }", 1, 12)]
	[InlineData("(int x) => { int a = x; int b = ++a; b * 10 + a }", 1, 22)]
	[InlineData("(int x) => { int a = x; int b = a--; b * 10 + a }", 1, 10)]
	[InlineData("(int x) => { int a = x; int b = --a; b * 10 + a }", 1, 0)]
	public void And_increment_says_which_value_it_is_worth_by_where_it_stands(
		string text, int argument, int expected)
	{
		Assert.Equal(expected, Both.Compile<Func<int, int>>(text)(argument));
	}

	// ── The rest of C#'s ladder ─────────────────────────────────────────────────

	[Theory]
	[InlineData("(int x) => x & 6", 3, 2)]
	[InlineData("(int x) => x | 4", 3, 7)]
	[InlineData("(int x) => x ^ 1", 3, 2)]
	[InlineData("(int x) => ~x", 3, -4)]
	[InlineData("(int x) => x << 2", 3, 12)]
	[InlineData("(int x) => x >> 1", 6, 3)]
	[InlineData("(int x) => +x", 3, 3)]
	public void The_bitwise_operators_and_the_shifts_are_there(string text, int argument, int expected)
	{
		Assert.Equal(expected, Both.Compile<Func<int, int>>(text)(argument));
	}

	[Theory]
	[InlineData("() => 1 | 2 ^ 3 & 4", 3)]    // 1 | (2 ^ (3 & 4))
	[InlineData("() => 1 << 2 + 3", 32)]    // 1 << (2 + 3): additive binds tighter
	[InlineData("() => 6 >> 1 + 1", 1)]    // 6 >> 2
	[InlineData("() => 1 + 2 << 1", 6)]    // (1 + 2) << 1
	public void And_they_sit_where_C_sharp_puts_them(string text, int expected)
	{
		// The ladder is the point, not the operators: each level is a rule that calls the
		// next, so the order in the file is the order in the spec and reads as one.
		Assert.Equal(expected, Both.Compile<Func<int>>(text)());
	}

	[Fact]
	public void And_a_single_character_operator_does_not_eat_half_of_a_double_one()
	{
		// `?!'|'` is what keeps `||` out of `|`'s reach — and `1 | 0` still reads as the
		// bitwise one, which is the half that would be lost by refusing `|` outright.
		Assert.Equal(
			[false, true, 1],
			new object[]
			{
				Both.Compile<Func<bool>>("() => false || false")(),
				Both.Compile<Func<bool>>("() => false || true")(),
				Both.Compile<Func<int>>("() => 1 | 0")(),
			});
	}

	[Fact]
	public void And_a_shift_is_told_from_a_comparison_the_same_way()
	{
		Assert.True(Both.Compile<Func<int, bool>>("(int x) => x >> 1 > 2")(6));
	}

	[Theory]
	[InlineData("(int x) => x > 2 ? 1 : 0", 3, 1)]
	[InlineData("(int x) => x > 2 ? 1 : 0", 1, 0)]
	[InlineData("(int x) => x > 2 ? 1 : x > 0 ? 2 : 3", 1, 2)]   // groups to the right
	public void A_conditional_chooses_and_groups_to_the_right(string text, int argument, int expected)
	{
		Assert.Equal(expected, Both.Compile<Func<int, int>>(text)(argument));
	}

	[Theory]
	[InlineData("yes", "yes")]
	[InlineData(null, "none")]
	public void And_a_coalesce_answers_the_left_where_it_has_one(string? argument, string expected)
	{
		Assert.Equal(expected, Both.Compile<Func<string?, string>>("(string s) => s ?? \"none\"")(argument));
	}

	[Fact]
	public void And_null_is_a_word_like_any_other()
	{
		Assert.True(Both.Compile<Func<string?, bool>>("(string s) => s == null")(null));
	}

	[Fact]
	public void A_cast_is_a_type_in_parentheses_and_a_parenthesis_is_still_a_parenthesis()
	{
		// The two readings differ by what stands inside: a type is a keyword, and a
		// keyword is no name — so no rule of the C# kind is needed to choose.
		Assert.Equal(
			[6L, 8],
			new object[]
			{
				Both.Compile<Func<int, long>>("(int x) => (long)x * 2L")(3),
				Both.Compile<Func<int, int>>("(int x) => (x + 1) * 2")(3),
			});
	}

	[Fact]
	public void And_a_cast_is_still_how_a_narrowing_is_asked_for()
	{
		// A widening is made unasked, as C# makes it; a narrowing is not, and the cast is how
		// the author says they meant it.
		Assert.Equal(4, Both.Compile<Func<double, int>>("(double x) => (int)x + 1")(3.7));
	}

	// ── The literal forms, down to the ones that are easy to forget ─────────────

	[Fact]
	public void A_separator_stands_between_digits_and_is_no_part_of_the_value()
	{
		Assert.Equal(
			[1000000, 0xFFFF, 0b1010],
			new[]
			{
				Both.Compile<Func<int>>("() => 1_000_000")(),
				Both.Compile<Func<int>>("() => 0xFF_FF")(),
				Both.Compile<Func<int>>("() => 0b1_010")(),
			});
	}

	[Fact]
	public void An_exponent_and_a_leading_point_are_reals_too()
	{
		Assert.Equal(
			[1500.0, 0.5, 0.0015],
			new[]
			{
				Both.Compile<Func<double>>("() => 1.5e3")(),
				Both.Compile<Func<double>>("() => .5")(),
				Both.Compile<Func<double>>("() => 1.5E-3")(),
			});
	}

	[Fact]
	public void And_every_suffix_C_sharp_writes_says_its_type()
	{
		Assert.Equal(
			[
				typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(ulong),
				typeof(float), typeof(double), typeof(decimal), typeof(long),
			],
			new[] { "1", "1u", "1L", "1UL", "1lu", "1f", "1d", "1m", "0xFFL" }
				.Select(text => Both.Parse($"() => {text}").Body.Type));
	}

	[Fact]
	public void And_an_integer_is_the_first_type_that_holds_it_as_it_is_in_C_sharp()
	{
		// `int`, `uint`, `long`, `ulong`, in that order and whatever the base: hex digits are
		// a value and not an `int`'s bits, so `0xFFFFFFFF` is 4294967295 and not -1. Compared
		// as boxed values, so a right number of the wrong type is still a failure.
		Assert.Equal(
			[
				2147483647, 2147483648u, 4294967296L, 9223372036854775808ul,
				4294967295u, 2147483648u, 8589934591L, 18446744073709551615ul, 4294967295u,
			],
			new[]
			{
				"2147483647", "2147483648", "4294967296", "9223372036854775808",
				"0xFFFFFFFF", "0x80000000", "0x1FFFFFFFF", "0xFFFFFFFFFFFFFFFF",
				"0b11111111111111111111111111111111",
			}
			.Select(text => ((ConstantExpression)Both.Parse($"() => {text}").Body).Value));
	}

	[Fact]
	public void And_a_suffix_strikes_types_off_the_list_rather_than_naming_one()
	{
		// `u` is `uint` then `ulong`, `l` is `long` then `ulong`: the suffix says which list,
		// and the value says where in it.
		Assert.Equal(
			[4294967296ul, 9223372036854775808ul, 18446744073709551615ul, 1ul],
			new[] { "4294967296u", "9223372036854775808L", "0xFFFFFFFFFFFFFFFFL", "0b1UL" }
				.Select(text => ((ConstantExpression)Both.Parse($"() => {text}").Body).Value));
	}

	[Fact]
	public void And_the_two_minimums_are_read_whole_after_a_minus()
	{
		// `2147483648` alone is a `uint`, and `-2147483648` is still the `int` it looks like:
		// C# reads it as one literal across the minus, and its `long` twin the same way.
		Assert.Equal(
			[int.MinValue, long.MinValue],
			new object[]
			{
				Both.Compile<Func<int>>("() => -2147483648")(),
				Both.Compile<Func<long>>("() => -9223372036854775808")(),
			});
	}

	[Theory]
	[InlineData("\"\\x41\"", "A")]
	[InlineData("\"\\U00000041\"", "A")]
	[InlineData("\"a\\vb\"", "a\vb")]
	[InlineData("@\"a\\b\"", "a\\b")]
	[InlineData("@\"say \"\"x\"\"\"", "say \"x\"")]
	public void And_the_escapes_and_the_verbatim_form_read_as_C_sharp_reads_them(string text, string expected)
	{
		Assert.Equal(expected, Both.Compile<Func<string>>($"() => {text}")());
	}

	// ── An interpolated string ──────────────────────────────────────────────────

	/// <summary>Held against C# itself: each text is also written below as the C# it is.</summary>
	/// <remarks>
	/// The holes are read over their windows of the text, so the parameter <c>x</c> is found
	/// from inside the string; the brackets, strings and the nested literal are what the
	/// rule measuring the token balances.
	/// </remarks>
	[Fact]
	public void An_interpolated_string_reads_as_C_sharp_reads_it()
	{
		var x = 5;

		(string Text, string Expected)[] cases =
		[
			("$\"abc\"",                     $"abc"),
			("$@\"a\\{x}\"",                 $@"a\{x}"),
			("@$\"a\\{x}\"",                 @$"a\{x}"),
			("$@\"say \"\"{x}\"\"\"",        $@"say ""{x}"""),
			("$@\"{{{x,3}}}\"",              $@"{{{x,3}}}"),
			("$\"<{$@\"\\{x}\"}>\"",         $"<{$@"\{x}"}>"),
			("$\"a{x}b\"",                   $"a{x}b"),
			("$\"{{{x}}}\"",                 $"{{{x}}}"),
			("$\"a\\tb{x}\"",                $"a\tb{x}"),
			("$\"[{x,4}]\"",                 $"[{x,4}]"),
			("$\"[{x, -4}]\"",               $"[{x, -4}]"),
			("$\"{x:D3}\"",                  $"{x:D3}"),
			("$\"{x,5:D2}|\"",               $"{x,5:D2}|"),
			("$\"{(x > 1 ? 1 : 2)}\"",       $"{(x > 1 ? 1 : 2)}"),
			("$\"{\"}\" + x}\"",             $"{"}" + x}"),
			("$\"{$\"<{x}>\"}\"",            $"{$"<{x}>"}"),
			("$\"{x}{x + 1}{x + 2}{x + 3}\"", $"{x}{x + 1}{x + 2}{x + 3}"),
			("$\"{x.ToString(\"D3\").PadLeft(5, '*'),6}\"", $"{x.ToString("D3").PadLeft(5, '*'),6}"),
			("$\"{\"{\" + x}\"",             $"{"{" + x}"),
			("$\"{x.ToString(\"a:0\")}\"",   $"{x.ToString("a:0")}"),
		];

		// Every disagreement at once, each with its text: one case failing hides the rest.
		var wrong = cases
			.Select(one => (one.Text, one.Expected, Actual: Answered(() =>
				Both.Compile<Func<int, string>>($"(int x) => {one.Text}")(x))))
			.Where(one => one.Actual != one.Expected)
			.ToArray();

		Assert.Empty(wrong);

		static string Answered(Func<string> run)
		{
			try
			{
				return run();
			}
			catch (Exception thrown)
			{
				return thrown.GetType().Name + ": " + thrown.Message;
			}
		}
	}

	/// <summary>A keyword that names a type names its static members, as C#'s does.</summary>
	/// <remarks>Held against C# itself: each text is also written below as the C# it is.</remarks>
	[Fact]
	public void A_keyword_type_reaches_its_static_members()
	{
		const string s = "12";

		(string Text, object Expected)[] cases =
		[
			("string.Concat(s, \"3\")",        string.Concat(s, "3")),
			("string.Empty + s",               string.Empty + s),
			("int.Parse(s)",                   int.Parse(s)),
			("int.MaxValue",                   int.MaxValue),
			("char.IsDigit(s[0])",             char.IsDigit(s[0])),
			("long.MinValue",                  long.MinValue),
			("double.IsNaN(double.NaN)",       double.IsNaN(double.NaN)),
			("object.ReferenceEquals(s, s)",   object.ReferenceEquals(s, s)),
			("decimal.One",                    decimal.One),
		];

		var wrong = cases
			.Select(one => (one.Text, one.Expected, Actual: Answered(() =>
				Both.Compile<Func<string, object>>($"(string s) => (object)({one.Text})")(s))))
			.Where(one => !Equals(one.Actual, one.Expected))
			.ToArray();

		Assert.Empty(wrong);

		static object Answered(Func<object> run)
		{
			try
			{
				return run();
			}
			catch (Exception thrown)
			{
				return thrown.GetType().Name + ": " + thrown.Message;
			}
		}
	}

	[Fact]
	public void A_conditional_in_a_hole_needs_its_brackets_as_in_C_sharp()
	{
		Assert.Contains(
			"Parenthesize the conditional expression",
			Both.TryParse("(bool c) => $\"{c ? 1 : 2}\"").Error,
			StringComparison.Ordinal);
	}

	/// <summary>A raw string, held against C# itself: each text is also written as the C# it is.</summary>
	/// <remarks>
	/// Up to five quotes and two dollars the grammar reads the literal; past that it is measured
	/// and cut by hand, and the last rows are those.
	/// </remarks>
	[Fact]
	public void A_raw_string_reads_as_C_sharp_reads_it()
	{
		var x = 5;

		(string Text, string Expected)[] cases =
		[
			("\"\"\"abc\"\"\"",                         """abc"""),
			("\"\"\"a \"b\" c\"\"\"",                """a "b" c"""),
			("\"\"\"\"a\"\"\"b\"\"\"\"",             """"a"""b""""),
			("\"\"\"\"\"a\"\"\"\"b\"\"\"\"\"",       """""a""""b"""""),
			("$\"\"\"a{x}b\"\"\"",                      $"""a{x}b"""),
			("$\"\"\"{x,3}|{x:D3}\"\"\"",               $"""{x,3}|{x:D3}"""),
			("$$\"\"\"{x} and {{x}}\"\"\"",             $$"""{x} and {{x}}"""),
			("$$\"\"\"{{{x}}}\"\"\"",                    $$"""{{{x}}}"""),
			("$\"\"\"\"a\"\"\"{x}\"\"\"\"",           $""""a"""{x}""""),
			("$\"\"\"{\"}\" + x}\"\"\"",                $"""{"}" + x}"""),
			("$\"\"\"\n    a {x}\n      b\n    \"\"\"",    "a 5\n  b"),
			("\"\"\"\r\n\tline\r\n\t\"\"\"",               "line"),
			("\"\"\"\n  one\n\n  two\n  \"\"\"",         "one\n\ntwo"),
			// By hand: six quotes, three dollars.
			("\"\"\"\"\"\"a\"\"\"\"\"b\"\"\"\"\"\"", """"""a"""""b""""""),
			("$$$\"\"\"{{{x}}} {{x}}\"\"\"",           $$$"""{{{x}}} {{x}}"""),
			("$\"\"\"\"\"\"{x}\"\"\"\"\"\"",           $""""""{x}""""""),
			("$$$\"\"\"\n  {{{x}}}\n\n  z\n  \"\"\"",     "5\n\nz"),
			("$\"\"\"{$$$\"\"\"<{{{x}}}>\"\"\"}\"\"\"",    "<5>"),
		];

		var wrong = cases
			.Select(one => (one.Text, one.Expected, Actual: Answered(() =>
				Both.Compile<Func<int, string>>($"(int x) => {one.Text}")(x))))
			.Where(one => one.Actual != one.Expected)
			.ToArray();

		Assert.Empty(wrong);

		static string Answered(Func<string> run)
		{
			try
			{
				return run();
			}
			catch (Exception e)
			{
				return e.GetType().Name + ": " + e.Message;
			}
		}
	}

	/// <summary>And a raw string C# refuses is refused.</summary>
	[Theory]
	[InlineData("\"\"\"a\"\"\"\"",               "a run of quotes at the end would have closed it sooner")]
	[InlineData("$\"\"\"}\"\"\"",                  "a closing brace outside a hole")]
	[InlineData("\"\"\"\n  a\n b\n  \"\"\"",     "a line that does not begin with the closing line's indentation")]
	[InlineData("\"\"\"a\n  \"\"\"",               "text after the opening quotes of a multi-line one")]
	[InlineData("\"\"\"\n  a\n  b \"\"\"",         "the closing quotes not on a line of their own")]
	[InlineData("$$$\"\"\"{{{{{{x}}}}}}\"\"\"",     "a run of braces twice the dollars")]
	public void A_raw_string_C_sharp_refuses_is_refused(string text, string why)
	{
		Assert.NotNull(why);
		Assert.False(Both.TryParse($"(int x) => {text}").IsSuccess);
	}

	/// <summary>
	/// A plain raw string of any number of quotes is one rule on the quotes it opened with: the
	/// text may hold runs of quotes shorter than that, and the first run as long closes it.
	/// </summary>
	[Theory]
	[InlineData(3)]
	[InlineData(4)]
	[InlineData(5)]
	[InlineData(6)]
	[InlineData(7)]
	[InlineData(10)]
	public void A_raw_string_of_any_number_of_quotes_ends_at_as_many_as_opened_it(int quotes)
	{
		var open    = new string('"', quotes);
		var shorter = new string('"', quotes - 1);

		(string Body, string Expected)[] cases =
		[
			("abc",                                                        "abc"),
			($"a{shorter}b",                                               $"a{shorter}b"),
			($"a\"b{shorter}c\"d",                                         $"a\"b{shorter}c\"d"),
			($"x {new string('"', 1)} y {shorter} z",                      $"x \" y {shorter} z"),
			("\n  one\n  " + shorter + "\n  ",                             "one\n" + shorter),
		];

		foreach (var (body, expected) in cases)
		{
			var actual = Both.Compile<Func<string>>($"() => {open}{body}{open}")();

			Assert.Equal(expected, actual);
		}
	}

	/// <summary>
	/// A plain string and a raw one side by side, each read to its own end: two quotes are an empty
	/// string, three begin a raw one, and what follows a raw one is read afresh.
	/// </summary>
	[Theory]
	[InlineData("\"a\" + \"\"\"b\"\"\"",                           "ab")]
	[InlineData("\"\"\"b\"\"\" + \"a\"",                           "ba")]
	[InlineData("\"\" + \"\"\"b\"c\"\"\" + \"\"",                  "b\"c")]
	[InlineData("\"\"\"a\"\"\"+\"\"+\"\"\"\"b\"\"\"\"",           "ab")]
	[InlineData("\"x\\\"y\" + \"\"\"x\\\"\"\"",                    "x\"yx\\")]
	// A plain string with escaped quotes and a backslash before its end is one token read whole,
	// as long as the automaton reads it, and its text is the escapes' values.
	[InlineData("\"a\\\\\" + \"b\\\"c\\\"d\" + \"\\\"\"",          "a\\b\"c\"d\"")]
	[InlineData("\"\"\"\"\"\"a\"\"\"\"\"\" + \"\"\"b\"\"\"",       "ab")]
	[InlineData("\"\"\"\"\"\"\"a\"\"\"\"\"\"\" + \"b\"",           "ab")]
	public void A_plain_string_stands_beside_a_raw_one(string text, string expected)
	{
		Assert.Equal(expected, Both.Compile<Func<string>>($"() => {text}")());
	}

	/// <summary>
	/// A raw string that is not finished is refused where the scannerless reading refuses it: the
	/// text running out inside it is a string not yet finished, and a closing run that is shorter
	/// than the opening one is none. Three to five quotes that open nothing are an empty string
	/// first, and six or more are only ever a raw string.
	/// </summary>
	[Theory]
	[InlineData(3)]
	[InlineData(4)]
	[InlineData(5)]
	[InlineData(6)]
	[InlineData(7)]
	[InlineData(10)]
	public void A_raw_string_that_is_not_finished_is_refused_as_the_scannerless_reading_refuses_it(int quotes)
	{
		var open    = new string('"', quotes);
		var shorter = new string('"', quotes - 1);

		// The agreement with the hand-written reading, position and message included, is Both's.
		var runsOut = Both.TryParse($"() => {open}abc");
		var short_  = Both.TryParse($"() => {open}a{shorter}");
		var bare    = Both.TryParse($"() => {open}");
		var longer  = Both.TryParse($"() => {open}a{open}\"");

		// Four and five quotes that find no end are two empty strings and the text after them, which is
		// no more an expression than a string beside a string is; three begin a string the text may
		// still finish, and six or more can be nothing else.
		var unfinished = quotes == 3 || quotes >= 6;

		Assert.Equal(unfinished ? ExpressionParser.Outcome.Incomplete : ExpressionParser.Outcome.NoMatch, runsOut.Outcome);
		Assert.Equal(unfinished ? 6 + quotes + 3 : 8, runsOut.Position);
		Assert.Equal(quotes >= 6 ? ExpressionParser.Outcome.Incomplete : ExpressionParser.Outcome.NoMatch, short_.Outcome);
		Assert.Equal(unfinished ? ExpressionParser.Outcome.Incomplete : ExpressionParser.Outcome.NoMatch, bare.Outcome);
		Assert.False(longer.IsSuccess);
	}

	/// <summary>
	/// The plain string and the raw ones are one token, and the lexer reads it by the opening
	/// quotes it found rather than by reading over characters: the rule that measures it from its
	/// start is in the generated parser.
	/// </summary>
	[Fact]
	public void A_string_is_one_token_the_lexer_begins_and_the_rule_ends()
	{
		var measures = typeof(ExpressionParser).Assembly
			.GetTypes()
			.Where(type => type.Namespace == typeof(ExpressionParser).Namespace)
			.SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
			.Where(method => method.Name == "Measure_DotGram_Lexical_Str");

		Assert.NotEmpty(measures);
	}

	/// <summary>
	/// An interpolated string is a <c>FormattableString</c> or an <c>IFormattable</c> where one is
	/// wanted, held against C# itself.
	/// </summary>
	[Fact]
	public void An_interpolated_string_is_formattable_where_that_is_wanted()
	{
		const string Imports = "using System; using DotGram.Tests.ExpressionLanguage; ";

		var x = 5;

		(string Text, string Expected)[] cases =
		[
			("Formats.Kind($\"a{x}\")",                          Formats.Kind($"a{x}")),
			("Formats.Shape($\"a{x}b{x,3}c{x:D2}\")",            Formats.Shape($"a{x}b{x,3}c{x:D2}")),
			("Formats.Shape($\"abc\")",                          Formats.Shape($"abc")),
			("Formats.Shape($\"{{x}}\")",                        Formats.Shape($"{{x}}")),
			("Formats.Invariant($\"{x / 2.0}\")",                Formats.Invariant($"{x / 2.0}")),
			("Formats.Shape($$\"\"\"{{x}}\"\"\")",               Formats.Shape($$"""{{x}}""")),
			("((FormattableString)$\"<{x}>\").Format",           ((FormattableString)$"<{x}>").Format),
			("((IFormattable)$\"<{x}>\").ToString(null, null)",  ((IFormattable)$"<{x}>").ToString(null, null)),
		];

		var wrong = cases
			.Select(one => (one.Text, one.Expected, Actual: Answered(() =>
				Both.Compile<Func<int, string>>($"{Imports}(int x) => {one.Text}")(x))))
			.Where(one => one.Actual != one.Expected)
			.ToArray();

		Assert.Empty(wrong);

		// And held where it is declared rather than handed over.
		Assert.Equal(
			"{0}|1",
			Both.Compile<Func<int, string>>(
				$"{Imports}(int x) => {{ FormattableString f = $\"{{x}}\"; return Formats.Shape(f); }}")(x));

		static string Answered(Func<string> run)
		{
			try
			{
				return run();
			}
			catch (Exception e)
			{
				return e.GetType().Name + ": " + e.Message;
			}
		}
	}

	/// <summary>And what is made of one, or a string that was never one, is only a string.</summary>
	[Theory]
	[InlineData("Formats.Shape(\"a\")")]
	[InlineData("Formats.Shape($\"a{x}\" + \"b\")")]
	[InlineData("(FormattableString)\"a\"")]
	public void But_a_string_that_was_not_interpolated_is_not_formattable(string text)
	{
		Assert.False(Both.TryParse($"using System; using DotGram.Tests.ExpressionLanguage; (int x) => {text}").IsSuccess);
	}

	[Fact]
	public void A_hole_is_read_by_both_carriers_alike()
	{
		Assert.Equal(
			Both.Compile<Func<int, string>>("(int x) => $\"<{x,3}>\"")(7),
			TapeExpressions.Tape.TryParseLambda("(int x) => $\"<{x,3}>\"", new TapeExpressions.State(typeof(ExpressionParserTests).Assembly)).Value!
				.Compile().DynamicInvoke(7));
	}

	// ── What it refuses to read at all ──────────────────────────────────────────

	[Theory]
	[InlineData("(int x) => ")]
	[InlineData("(int x) => x +")]
	[InlineData("(int x) => { return x }")]
	[InlineData("int x => x")]
	[InlineData("(int using) => using")]
	public void A_text_that_is_not_this_language_is_refused_with_a_position(string text)
	{
		var match = Both.TryParse(text);

		Assert.False(match.IsSuccess);
		Assert.NotNull(match.Error);
	}

	/// <summary>And one that is this language and means nothing in it is refused the same way.</summary>
	/// <remarks>
	/// A caller holding text somebody typed cannot tell a name nothing declares, or an
	/// operator its operands do not support, from a mistake in the syntax before asking —
	/// so <c>TryParse</c> answers for all of them, with what <c>Parse</c> would have thrown.
	/// </remarks>
	[Theory]
	[InlineData("(int x) => x + y",                           "nothing named 'y'")]
	[InlineData("(string s) => s - 1",                        "not defined for the types")]
	[InlineData("using System; (int x) => new Exception(x)",  "no constructor taking")]
	[InlineData("(string s) => s.Nothing",                    "no property or field named 'Nothing'")]
	[InlineData("() => 18446744073709551616",                 "too large")]
	[InlineData("using System.Nowhere; () => 1",              "'System.Nowhere' could not be found")]
	public void TryParse_answers_where_Parse_would_throw(string text, string said)
	{
		var match = Both.TryParse(text);

		Assert.False(match.IsSuccess);
		Assert.Contains(said, match.Error, StringComparison.Ordinal);
	}
}

/// <summary>What the nested-initializer tests are written against.</summary>
/// <remarks>
/// Top level, so that a text reaches it with a `using` and its own name.
/// Its two initializable members are get-only and already populated, which is what tells
/// `MemberBind` and `ListBind` from an assignment: the object is the one already there.
/// </remarks>
public sealed class Holder
{
	public string    Name  { get; set; } = "";
	public Counter   Inner { get; }      = new();
	public List<int> Items { get; }      = [];
}

public sealed class Counter
{
	public int Count { get; set; }
}

/// <summary>What the call tests are written against.</summary>
/// <remarks>
/// An optional parameter to leave out, and two overloads a <c>long</c> converts to equally
/// well — neither <c>float</c> nor <c>decimal</c> converts to the other, so C# calls a call
/// of them with a <c>long</c> ambiguous.
/// </remarks>
public static class Tools
{
	public static int Scaled(int x, int by = 10)
	{
		return x * by;
	}

	public static string Pick(float value)
	{
		return "float";
	}

	public static string Pick(decimal value)
	{
		return "decimal";
	}
}

/// <summary>
/// A type internal to this assembly, with internal members, which a text this assembly
/// reads may name and one read for another may not.
/// </summary>
sealed class Hidden
{
	internal Hidden(int value)
	{
		Value = value;
	}

	internal static int Seven => 7;

	internal int Value;

	internal int Twice()
	{
		return Value * 2;
	}
}
