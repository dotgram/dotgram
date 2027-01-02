using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What a construct can begin with, asked directly.
/// </summary>
/// <remarks>
/// The sets feed every follow-set and every possessiveness decision, so the properties
/// here are the ones those lean on: normalization (exactness of <c>Covers</c>, and with
/// it the follow fixed point stopping), and the three leaves that used to answer
/// "anything" — a category, a negation, a case-insensitive literal — answering with
/// characters.
/// </remarks>
public sealed class FirstSetsTests
{
	[Fact]
	public void Reachability_reuses_roots_and_keeps_graphs_separate()
	{
		static HashSet<RuleSymbol> Reaches(RecognitionGraph graph, RuleSymbol? root)
		{
			return (HashSet<RuleSymbol>)typeof(RecognitionGraph).GetMethod("Reaches",
				System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
				.Invoke(graph, [root])!;
		}

		var graph = Graph("A = 'a' & B?\nB = 'b' & A?\nC = 'c'");
		var a = graph.Rules.Single(rule => rule.Name == "A");
		var b = graph.Rules.Single(rule => rule.Name == "B");
		var c = graph.Rules.Single(rule => rule.Name == "C");
		var reached = Reaches(graph, a);
		Assert.Contains(a, reached);
		Assert.Contains(b, reached);
		Assert.DoesNotContain(c, reached);
		Assert.Same(reached, Reaches(graph, a));
		Assert.Contains(c, Reaches(graph, c));
		Assert.DoesNotContain(a, Reaches(graph, c));
		Assert.Empty(Reaches(graph, null));

		var other = Graph("A = 'a'");
		var otherA = other.Rules.Single(rule => rule.Name == "A");
		Assert.NotSame(reached, Reaches(other, otherA));
		Assert.DoesNotContain(b, Reaches(other, otherA));

		var spaced = Graph("trivia = Space\nSpace = ' '\nA = 'a'");
		var spacedA = spaced.Rules.Single(rule => rule.Name == "A");
		Assert.Contains(spaced.Rules.Single(rule => rule.Name == "Space"), Reaches(spaced, spacedA));
	}

	[Theory]
	[InlineData("a", true)]
	[InlineData("c", true)]
	[InlineData("x", true)]
	[InlineData("z", true)]
	[InlineData("ayz", true)]
	[InlineData("d", false)]
	[InlineData("ay!", false)]
	[InlineData("", false)]
	[InlineData("\uFFFF", true)]
	public void Keyword_boundaries_cover_only_literals_wholly_inside_the_class(string literal, bool bounded)
	{
		var graph = Graph("wordboundary = WordChar\nWordChar = ['a'..'c' | 'x'..'z' | '\uFFFF']\nStart = \"" + literal + "\"");
		var start = graph.Rules.Single(rule => rule.Name == "Start");
		Assert.Equal(bounded, HasBehind(graph.Bodies[start]));
	}

	[Fact]
	public void Boundary_membership_is_reused_without_crossing_normalizations()
	{
		foreach (var boundary in new[] { "'a'..'z'", "'0'..'9'" })
		{
			var graph = Graph("wordboundary = [" + boundary + "]\nA = \"abc\"\nB = \"xyz\"\nC = \"123\"\nD = \"789\"");
			foreach (var name in new[] { "A", "B", "C", "D" })
			{
				var rule = graph.Rules.Single(rule => rule.Name == name);
				var expected = boundary == "'a'..'z'" ? name is "A" or "B" : name is "C" or "D";
				Assert.Equal(expected, HasBehind(graph.Bodies[rule]));
			}
		}
	}

	static bool HasBehind(Node node)
	{
		return node is Node.Behind || node.Children.Any(HasBehind);
	}

	// ── The algebra ──────────────────────────────────────────────────────────────

	[Fact]
	public void Ranges_are_sorted_and_merged()
	{
		var chars = FirstSets.First.Chars(
			[new CharRange('d', 'f'), new CharRange('a', 'b'), new CharRange('c', 'c')]);

		// 'a'..'b' and 'c'..'c' are adjacent, and 'c' meets 'd'..'f': one range.
		Assert.Equal([new CharRange('a', 'f')], chars.Ranges);
	}

	[Fact]
	public void A_union_of_the_same_sets_is_the_same_list()
	{
		var one = FirstSets.First.Chars([new CharRange('a', 'z')]);
		var two = one.Or(FirstSets.First.Chars([new CharRange('b', 'c')]));

		// What the follow fixed point leans on: saying it again does not grow it.
		Assert.Equal(one.Ranges, two.Ranges);
	}

	[Fact]
	public void Union_matches_character_membership_and_preserves_end_markers()
	{
		var random = new Random(1701);

		for (var trial = 0; trial < 1000; trial++)
		{
			var left = Make();
			var right = Make();
			var union = left.Or(right);
			var expected = new bool[256];
			var actual = new bool[256];

			foreach (var range in left.Ranges.Concat(right.Ranges))
				for (var c = (int)range.From; c <= range.To; c++)
					expected[c] = true;
			foreach (var range in union.Ranges)
				for (var c = (int)range.From; c <= range.To; c++)
					actual[c] = true;

			Assert.Equal(expected, actual);
			Assert.Equal(left.Ends || right.Ends, union.Ends);
			for (var i = 1; i < union.Ranges.Count; i++)
				Assert.True(union.Ranges[i - 1].To + 1 < union.Ranges[i].From);
		}

		FirstSets.First Make()
		{
			var ranges = new List<CharRange>();
			var count = random.Next(12);
			for (var i = 0; i < count; i++)
			{
				var start = random.Next(256);
				ranges.Add(new CharRange((char)start, (char)Math.Min(255, start + random.Next(12))));
			}
			return FirstSets.First.Chars(ranges, random.Next(2) == 0);
		}
	}

	[Fact]
	public void Union_normalizes_unsorted_public_ranges_after_a_partial_merge()
	{
		var left = new FirstSets.First(false, false,
			[new CharRange('c', 'e'), new CharRange('z', 'z'), new CharRange('a', 'b')]);
		var right = FirstSets.First.Chars([new CharRange('f', 'm')], ends: true);
		var result = left.Or(right);
		Assert.Equal([new CharRange('a', 'm'), new CharRange('z', 'z')], result.Ranges);
		Assert.True(result.Ends);
	}

	[Fact]
	public void Union_skips_reversed_ranges_and_merges_at_the_character_limit()
	{
		var left = new FirstSets.First(false, false,
			[new CharRange('a', 'a'), new CharRange('z', 'b'), new CharRange('\ufffd', '\ufffe')]);
		var right = FirstSets.First.Chars([new CharRange('b', 'b'), new CharRange('\uffff', '\uffff')]);
		var result = left.Or(right);
		Assert.Equal([new CharRange('a', 'b'), new CharRange('\ufffd', '\uffff')], result.Ranges);
	}

	[Fact]
	public void Union_preserves_sentinel_and_covered_instances()
	{
		var chars = FirstSets.First.Chars([new CharRange('a', 'z')], ends: true);
		Assert.Same(FirstSets.First.All, chars.Or(FirstSets.First.All));
		Assert.Same(chars, FirstSets.First.None.Or(chars));
		Assert.Same(chars, chars.Or(FirstSets.First.End));
		Assert.Same(chars, chars.Or(FirstSets.First.Chars([new CharRange('b', 'c')])));
	}

	[Theory]
	[InlineData('a', 'c', 'c', 'e', true)]
	[InlineData('a', 'c', 'd', 'e', false)]
	[InlineData('a', 'a', 'a', 'a', true)]
	public void Overlap_is_exact_at_the_edges(char aFrom, char aTo, char bFrom, char bTo, bool expected)
	{
		Assert.Equal(
			expected,
			FirstSets.First.Chars([new CharRange(aFrom, aTo)])
				.Overlaps(FirstSets.First.Chars([new CharRange(bFrom, bTo)])));
	}

	[Fact]
	public void Covers_sees_through_a_split_spelling()
	{
		// 'a'..'m' and 'n'..'z' normalize to 'a'..'z', which plainly covers 'k'..'p' —
		// the answer the unnormalized walk got wrong, and with it the fixed point.
		var whole = FirstSets.First.Chars([new CharRange('a', 'm'), new CharRange('n', 'z')]);

		Assert.True(whole.Covers(FirstSets.First.Chars([new CharRange('k', 'p')])));
	}

	// ── The leaves that used to be "anything" ────────────────────────────────────

	[Fact]
	public void A_unicode_category_is_characters_rather_than_anything()
	{
		var first = FirstSets.Of(Body("A = [\\p{Lu}]"), Graph("A = [\\p{Lu}]"));

		Assert.True(first.IsKnown);
		Assert.True(first.Overlaps(FirstSets.First.Chars([new CharRange('A', 'Z')])));
		Assert.False(first.Overlaps(FirstSets.First.Chars([new CharRange('a', 'z')])));
		Assert.False(first.Overlaps(FirstSets.First.Chars([new CharRange('0', '9')])));
	}

	[Fact]
	public void A_negated_set_is_the_complement_rather_than_anything()
	{
		var grammar = "A = [^ 'b'..'y']";
		var first   = FirstSets.Of(Body(grammar), Graph(grammar));

		Assert.True(first.IsKnown);
		Assert.True(first.Overlaps(FirstSets.First.Chars([new CharRange('a', 'a')])));
		Assert.True(first.Overlaps(FirstSets.First.Chars([new CharRange('z', 'z')])));
		Assert.False(first.Overlaps(FirstSets.First.Chars([new CharRange('b', 'y')])));
	}

	[Fact]
	public void A_case_insensitive_literal_is_its_foldings_rather_than_anything()
	{
		var grammar = "A = \"http\"i";
		var first   = FirstSets.Of(Body(grammar), Graph(grammar));

		Assert.True(first.IsKnown);
		Assert.True(first.Overlaps(FirstSets.First.Chars([new CharRange('h', 'h')])));
		Assert.True(first.Overlaps(FirstSets.First.Chars([new CharRange('H', 'H')])));
		Assert.False(first.Overlaps(FirstSets.First.Chars([new CharRange('i', 'i')])));
	}

	[Fact]
	public void A_csharp_predicate_is_still_anything()
	{
		// The one honest "anything" left: what it accepts is the host's knowledge.
		var grammar = "A = [@Allowed]";
		var first   = FirstSets.Of(Body(grammar), Graph(grammar));

		Assert.True(first.Anything);
	}

	// ── What the precision reaches ───────────────────────────────────────────────

	[Fact]
	public void An_identifier_no_longer_poisons_what_follows_it()
	{
		// The cascade this was built for: a rule headed by a category made every follow
		// set behind it "anything", and every possessiveness proof failed on arrival.
		var grammar =
			"Start = Name & ';' & 'x'\n" +
			"Name = [\\p{L}]+";
		var graph  = Graph(grammar);
		var name   = graph.Rules.First(rule => rule.Name == "Name");
		var follow = FollowSets.Of(graph)[name].Plain;

		Assert.True(follow.IsKnown);
		Assert.True(follow.Overlaps(FirstSets.First.Chars([new CharRange(';', ';')])));
	}

	[Fact]
	public void Follow_propagates_backwards_through_rule_order_without_a_publication()
	{
		var graph = Graph("Leaf = 'a'\nMiddle = Leaf\nOuter = Middle\nStart = Outer & ';'");
		var expected = FirstSets.First.Chars([new CharRange(';', ';')]);
		var follow = FollowSets.Of(graph);

		foreach (var name in new[] { "Leaf", "Middle", "Outer" })
			Assert.True(FirstSets.Same(expected, follow[graph.Rules.Single(rule => rule.Name == name)].Plain));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void First_propagates_through_calls_and_lookahead_in_either_rule_order(bool reverse)
	{
		var rules = new[]
		{
			"Start = Prefix? & Tail",
			"Prefix = Middle",
			"Middle = Leaf",
			"Leaf = 'a'",
			"Tail = 'z'",
			"Constrained = ?=Prefix & ['a'..'z']",
			"Excluded = ?!Prefix & ['a'..'z']",
		};
		var graph = Graph(string.Join("\n", reverse ? rules.Reverse() : rules));
		FirstSets.First FirstOf(string name)
		{
			return FirstSets.Of(graph.Bodies[graph.Rules.Single(rule => rule.Name == name)], graph);
		}

		Assert.True(FirstSets.Same(FirstSets.First.Chars([new('a', 'a'), new('z', 'z')]), FirstOf("Start")));
		Assert.True(FirstSets.Same(FirstSets.First.Chars([new('a', 'a')]), FirstOf("Constrained")));
		Assert.True(FirstSets.Same(FirstSets.First.Chars([new('b', 'z')]), FirstOf("Excluded")));
	}

	// ── Nullability ───────────────────────────────────────────────────────────────────

	/// <summary>A repetition is nullable when its body is, not only when it may be skipped.</summary>
	/// <remarks>
	/// This used to be answered in two places, and this is the case they disagreed on: the
	/// normalizer looked inside the body, the copy here stopped at <c>min == 0</c>. A
	/// repetition of exactly one is the shape that separates them — it is not refused the way
	/// a nullable body under <c>*</c> or <c>+</c> is, since it cannot spin.
	/// </remarks>
	[Fact]
	public void A_repetition_of_exactly_one_is_nullable_when_its_body_is()
	{
		const string Grammar = "A = B{1,1}\nB = none\nStart = A";

		var graph = Graph(Grammar);
		var body  = graph.Bodies[graph.Rules.First(rule => rule.Name == "A")];

		// If normalization ever folds this away the test stops testing what it names.
		Assert.IsType<Node.Repeat>(body);
		Assert.Equal(1, ((Node.Repeat)body).Min);

		Assert.True(FirstSets.Nullable(body, graph));
	}

	/// <summary>A lookbehind consumes nothing.</summary>
	/// <remarks>
	/// The other half of the disagreement, the other way round: the normalizer's copy had no
	/// case for it and fell through to "consumes", which would have made a sequence starting
	/// with one opaque to the left-recursion walk. Nothing writes a lookbehind directly — it
	/// comes from lowering a word lexeme, where a consuming literal follows it — so this asks
	/// the node, which is what the walk sees.
	/// </remarks>
	[Fact]
	public void A_lookbehind_is_nullable()
	{
		Assert.True(
			FirstSets.Nullable(
				new Node.Behind(new Node.Element(false, [new CharRange('a', 'z')], [], [])),
				_ => false));
	}

	[Fact]
	public void Contextual_answers_distinguish_continuations_seams_and_graphs()
	{
		var graph = Graph("A = 'a'\nB = 'b'\nStart = A & B");
		var a = graph.Rules.Single(rule => rule.Name == "A");
		var call = new Node.Call(a, []);
		var optional = new Node.Repeat(new Node.Literal("a"), 0, 1);
		var repeat = new Node.Repeat(new Node.Literal("a"), 0, null);

		static FollowSets.Continuation Following(char value)
		{
			return new(
			FirstSets.First.Chars([new CharRange(value, value)]), FirstSets.First.End);
		}

		FollowSets.Continuation last = default;
		for (var i = 0; i < 512; i++)
		{
			last = FollowSets.Precedes(optional, Following('z'), graph, null);
			Assert.True(Determinism.NeverGivesBack(repeat, Following('z'), graph, null));
			Assert.False(Determinism.NeverGivesBack(repeat, Following('a'), graph, null));
			Assert.True(Determinism.Possessive(repeat.Body, Following('z'), graph, null));
			Assert.False(Determinism.Possessive(repeat.Body, Following('a'), graph, null));
		}

		// Equal contents in newly allocated FIRST objects reuse the answer.
		Assert.Same(last.Plain, FollowSets.Precedes(optional, Following('z'), graph, null).Plain);
		Assert.True(FirstSets.Same(FirstSets.First.Chars([new CharRange('a', 'a'), new CharRange('z', 'z')]), last.Plain));
		Assert.True(FirstSets.Same(FirstSets.First.Chars([new CharRange('a', 'a'), new CharRange('y', 'y')]),
			FollowSets.Precedes(optional, Following('y'), graph, null).Plain));

		var plain = FollowSets.Precedes(call, Following('z'), graph, null);
		var seam = FollowSets.Precedes(call, Following('z'), graph, a);
		Assert.True(FirstSets.Same(FirstSets.First.Chars([new CharRange('a', 'a')]), plain.AfterSeam));
		Assert.True(FirstSets.Same(FirstSets.First.Chars([new CharRange('z', 'z')]), seam.AfterSeam));
		Assert.True(FollowSets.Precedes(optional, FollowSets.Continuation.End, graph, null).Plain.Ends);
		Assert.False(last.Plain.Ends);

		// These distinct ranges collide under the content hash; equality must still
		// compare their contents before assigning an ID.
		var wide = new FollowSets.Continuation(FirstSets.First.Chars([new CharRange((char)1, (char)40)]), FirstSets.First.End);
		var narrow = new FollowSets.Continuation(FirstSets.First.Chars([new CharRange((char)2, (char)9)]), FirstSets.First.End);
		Assert.False(FirstSets.Same(FollowSets.Precedes(optional, wide, graph, null).Plain,
			FollowSets.Precedes(optional, narrow, graph, null).Plain));
		Assert.True(FollowSets.Precedes(optional, FollowSets.Continuation.All, graph, null).Plain.Anything);

		var other = Graph("A = 'b'\nStart = A");
		var otherCall = new Node.Call(other.Rules.Single(rule => rule.Name == "A"), []);
		Assert.True(FirstSets.Same(FirstSets.First.Chars([new CharRange('b', 'b')]),
			FollowSets.Precedes(otherCall, Following('z'), other, null).Plain));
	}

	static RecognitionGraph Graph(string text)
	{
		return GrammarNormalizer.Normalize(
			GrammarBinder.Bind(
				GramParser.Parse(GramLexer.Tokenize(text, RoslynCSharpScanner.Instance)).File));
	}

	static Node Body(string text)
	{
		var graph = Graph(text);

		return graph.Bodies[graph.Rules.First(rule => rule.Name == "A")];
	}
	// ── An optional that takes what follows it (GRAM5009) ────────────────────────

	const string Swallowing =
		"""
		wordboundary = ['a'..'z' | '_']
		trivia = { ' '* }
		namespace Lexical
		{
			trivia = none
			Name = ['a'..'z' | '_'] & ['a'..'z' | '_']*
		}
		Alias = Lexical.Name
		Start = "select" & Lexical.Name & Alias? & "into" & Lexical.Name
		parse Start
		""";

	/// <summary>
	/// An optional that can be done after one token, where that token is the one the next
	/// clause needed.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Over characters this is settled by backtracking and the parse succeeds by the second
	/// reading, which is `GRAM5002` and not a defect. Over kinds a rule's answer stands
	/// (§4): the alias takes `into`, `into` is not there any more, and the rule fails one
	/// token past what it ate — which is the least helpful place a parse can stop.
	/// </para>
	/// <para>
	/// Written because the T-SQL grammar paid for this five times before anything said it
	/// out loud: a unit that ate an `ACTION`, a routine option that ate its own `AS`, a
	/// backup file that ate the `TO` before its device, a correlation name that ate a
	/// `PIVOT`, a database setting that ate the `WITH`. Each was found by reading a corpus
	/// and noticing the parse stopped one word past what it should have.
	/// </para>
	/// </remarks>
	[Fact]
	public void An_optional_that_can_take_what_follows_it_is_said_out_loud()
	{
		var reported = Split(Swallowing);

		Assert.Contains(reported, one => one.Id == FirstSets.Swallows);
	}

	/// <summary>
	/// A repetition of a terminal followed by the same terminal is said too, and the message
	/// names the terminal rather than the kind it stands for.
	/// </summary>
	/// <remarks>
	/// <c>Lex.Text* &amp; Lex.Text</c> reads nothing over kinds: the repetition takes every
	/// text and the last one is not there for the terminal after it. The operand was printed as
	/// the node prints, where a kind is a character of its number — a control character between
	/// quotes.
	/// </remarks>
	[Fact]
	public void A_repetition_that_takes_the_terminal_after_it_is_said_with_its_name()
	{
		var reported = Split(
			"""
			trivia = { ' '* }
			namespace Lex
			{
				trivia = none
				Text = '"' & ['a'..'z']* & '"'
			}
			Start = Lex.Text* & Lex.Text
			parse Start
			""");

		var swallows = Assert.Single(reported, one => one.Id == FirstSets.Swallows);

		// Over tokens the turns of a run of one valueless thing are glued (§4.5), and the run is said as it is read.
		Assert.Contains("In 'Start', '(~ & Text)*' can take Text,", swallows.Message, StringComparison.Ordinal);
		Assert.DoesNotContain(swallows.Message, char.IsControl);
	}

	/// <summary>
	/// A repetition of <c>any</c> over kinds takes every kind up to the last character, and
	/// naming what it takes ends.
	/// </summary>
	/// <remarks>
	/// The kinds were walked with a <c>char</c> up to the range's end, and past
	/// U+FFFF a <c>char</c> wraps to zero: with no kind there to name, the walk
	/// never stopped and the compile hung.
	/// </remarks>
	/// <remarks>
	/// The timeout is a hang guard, not a speed test: the compile takes a few seconds alone, and
	/// a loaded machine must not fail it. The defect it guards against never ends.
	/// </remarks>
	[Fact(Timeout = 300_000)]
	public async Task A_repetition_of_any_over_kinds_is_said_and_the_compile_ends()
	{
		var reported = await Task.Run(
			static () => Split(
				"""
				trivia = { ' '* }
				R0 = any+ & any*
				parse R0
				"""),
			TestContext.Current.CancellationToken);

		Assert.Contains(reported, one => one.Id == FirstSets.Swallows);
	}

	/// <summary>And not said where the optional cannot finish on that token.</summary>
	/// <remarks>
	/// The line between a warning worth reading and sixty of them. `Class?` begins with a
	/// name and needs a `::` after it, so it never takes a bare one: it fails, gives nothing
	/// back, and the clause after it reads. The question is what the optional can match in
	/// one token, not what it can begin with.
	/// </remarks>
	[Fact]
	public void And_not_where_it_would_have_to_read_two()
	{
		const string grammar =
			"""
			wordboundary = ['a'..'z' | '_']
			trivia = { ' '* }
			namespace Lexical
			{
				trivia = none
				Name = ['a'..'z' | '_'] & ['a'..'z' | '_']*
			}
			Class = Lexical.Name & "::"
			Start = "select" & Class? & Lexical.Name & "into" & Lexical.Name
			parse Start
			""";

		Assert.DoesNotContain(Split(grammar), one => one.Id == FirstSets.Swallows);
	}

	/// <summary>And a lookahead in front of the optional is what settles it.</summary>
	[Fact]
	public void And_a_lookahead_in_front_of_it_settles_it()
	{
		const string grammar =
			"""
			wordboundary = ['a'..'z' | '_']
			trivia = { ' '* }
			namespace Lexical
			{
				trivia = none
				Name = ['a'..'z' | '_'] & ['a'..'z' | '_']*
			}
			Alias = ?!"into" & Lexical.Name
			Start = "select" & Lexical.Name & Alias? & "into" & Lexical.Name
			parse Start
			""";

		Assert.DoesNotContain(Split(grammar), one => one.Id == FirstSets.Swallows);
	}

	/// <summary>What a grammar cut in two is told about itself.</summary>
	static IReadOnlyList<GramDiagnostic> Split(string grammar)
	{
		return GramCompiler.Compile(
			grammar,
			new GramCompilerOptions
			{
				ClassName = "Grammar",
				CSharpScanner = RoslynCSharpScanner.Instance,
				Lexical = true,
			}).Diagnostics;
	}

	/// <summary>And a lookahead one rule down settles it too.</summary>
	/// <remarks>
	/// Which is how a grammar actually writes it: `CorrelationName = ?!SourceClause &amp;
	/// Identifier` says once what an alias will not take, and every optional that reads an
	/// alias inherits it. A check that only looked at the sequence in front of it would say
	/// nothing useful about a grammar written that way.
	/// </remarks>
	[Fact]
	public void And_a_lookahead_one_rule_down_settles_it_too()
	{
		const string grammar =
			"""
			wordboundary = ['a'..'z' | '_']
			trivia = { ' '* }
			namespace Lexical
			{
				trivia = none
				Name = ['a'..'z' | '_'] & ['a'..'z' | '_']*
			}
			Reserved = "into"
			Alias = ?!Reserved & Lexical.Name
			Start = "select" & Lexical.Name & Alias? & "into" & Lexical.Name
			parse Start
			""";

		Assert.DoesNotContain(Split(grammar), one => one.Id == FirstSets.Swallows);
	}

	/// <summary>And what follows the rule counts as what follows the optional in it.</summary>
	/// <remarks>
	/// The half no local reading can see. `Options` ends with an optional and says nothing
	/// about the `as` after it, because the `as` belongs to the rule that calls it — and two
	/// of the traps this was written for were exactly that: a routine option that ate its
	/// own `AS`, and a key's option that ate the `ENCRYPTION BY` beside it. Both are a rule
	/// reached through a call whose continuation is somewhere else, so the continuation is
	/// fetched from `FollowSets` where the sequence itself has nothing left to read.
	/// </remarks>
	[Fact]
	public void And_what_follows_the_rule_counts_too()
	{
		const string grammar =
			"""
			wordboundary = ['a'..'z' | '_']
			trivia = { ' '* }
			namespace Lexical
			{
				trivia = none
				Name = ['a'..'z' | '_'] & ['a'..'z' | '_']*
			}
			Options = Lexical.Name & Lexical.Name?
			Start   = "select" & Options & "as" & Lexical.Name
			parse Start
			""";

		Assert.Contains(Split(grammar), one => one.Id == FirstSets.Swallows);
	}

	// ── Cures that prove the optional leaves the next part able to begin (D11) ─────

	/// <summary>The lexical half every case below reads: names, and words that are names too.</summary>
	const string Words =
		"""
		wordboundary = ['a'..'z' | '_']
		trivia = { ' '* }
		namespace Lexical
		{
			trivia = none
			Name = ['a'..'z' | '_'] & ['a'..'z' | '_']*
		}
		Type = Lexical.Name | "int"

		""";

	/// <summary>
	/// An optional every way through which ends with a look at what follows it: a name is
	/// taken only where a type comes after it, and a type is what the next part begins with,
	/// so the next part can always begin (form 1).
	/// </summary>
	[Fact]
	public void A_lookahead_at_the_end_of_the_optional_on_what_follows_settles_it()
	{
		const string grammar = Words +
			"""
			Start = "declare" & (Lexical.Name & ?=Type)? & Type & ";"
			parse Start
			""";

		Assert.DoesNotContain(Split(grammar), one => one.Id == FirstSets.Swallows);
	}

	/// <summary>
	/// The same look at the end of the rule the optional calls, and of each of its
	/// alternatives; what follows includes the rule's own follow, the closing bracket
	/// (form 2).
	/// </summary>
	[Theory]
	[InlineData("""Named = Lexical.Name & ?=("order" | ')')""")]
	[InlineData("""Named = Lexical.Name & ?="order" | Lexical.Name & ?=')'""")]
	public void And_a_lookahead_at_the_end_of_the_rule_it_calls(string named)
	{
		var grammar = Words + named + "\n" +
			"""
			Details = Named? & ("order" & Lexical.Name)?
			Start = '(' & Details & ')'
			parse Start
			""";

		Assert.DoesNotContain(Split(grammar), one => one.Id == FirstSets.Swallows);
	}

	/// <summary>
	/// A refusal of two words in front of the optional: the next part begins with `gen` and
	/// goes on only by `always` or `by`, which is what the refusal names, so the optional
	/// never begins where the next part does (form 3).
	/// </summary>
	[Fact]
	public void A_refusal_of_what_the_next_part_begins_with_settles_it()
	{
		const string grammar = Words +
			"""
			Start = "col" & Lexical.Name & (?!("gen" & ("always" | "by")) & Type)? & ("gen" & ("always" | "by") & Lexical.Name)? & ";"
			parse Start
			""";

		Assert.DoesNotContain(Split(grammar), one => one.Id == FirstSets.Swallows);
	}

	/// <summary>An atomic optional says what it takes by being atomic (a control: settled already).</summary>
	[Fact]
	public void An_atomic_optional_is_settled_by_definition()
	{
		const string grammar = Words +
			"""
			Start = "select" & Lexical.Name & { Lexical.Name? } & "into" & Lexical.Name
			parse Start
			""";

		Assert.DoesNotContain(Split(grammar), one => one.Id == FirstSets.Swallows);
	}

	/// <summary>And none of them settles what it does not prove.</summary>
	/// <remarks>
	/// A look at something the next part cannot begin with; a look with something read after
	/// it; a choice only one alternative of which looks; a refusal that leaves the next part
	/// a way on; and a token the rule's follow may read, whose way on this cannot see.
	/// </remarks>
	[Theory]
	[InlineData("""Start = "declare" & (Lexical.Name & ?=';')? & Type & ";" """)]
	[InlineData("""Start = "declare" & (Lexical.Name & ?=Type & "z"?)? & Type & ";" """)]
	[InlineData("""
		Alias = Lexical.Name & ?=Type | Lexical.Name
		Start = "declare" & Alias? & Type & ";"
		""")]
	[InlineData("""Start = "col" & Lexical.Name & (?!("gen" & "always") & Type)? & ("gen" & ("always" | "by") & Lexical.Name)? & ";" """)]
	[InlineData("""
		Column = "col" & Lexical.Name & (?!("gen" & "always") & Type)? & "x"?
		Start = Column & "gen" & "always"
		""")]
	public void And_a_cure_that_does_not_prove_it_is_still_reported(string rules)
	{
		var grammar = Words + rules + "\nparse Start\n";

		Assert.Contains(Split(grammar), one => one.Id == FirstSets.Swallows);
	}

	/// <summary>
	/// A list whose turns take what the clause after it begins with: `UNIQUE (a, p WITHOUT
	/// OVERLAPS)` — a turn takes `, p` and stands, and the period's comma and name are gone.
	/// No turn is done in one token, so the question is asked of two.
	/// </summary>
	[Fact]
	public void A_repetition_whose_turn_goes_on_like_the_next_part_is_said_out_loud()
	{
		const string grammar = Words +
			"""
			Columns = Lexical.Name & (',' & Lexical.Name)*
			Start = '(' & Columns & (',' & Lexical.Name & "without" & "overlaps")? & ')'
			parse Start
			""";

		Assert.Contains(Split(grammar), one => one.Id == FirstSets.Swallows);
	}

	/// <summary>And not where the next part begins otherwise, or is refused in front of each turn.</summary>
	[Theory]
	[InlineData("""
		Columns = Lexical.Name & (',' & Lexical.Name)*
		Start = '(' & Columns & ')'
		""")]
	[InlineData("""
		Columns = Lexical.Name & (?!(',' & Lexical.Name & "without") & ',' & Lexical.Name)*
		Start = '(' & Columns & (',' & Lexical.Name & "without" & "overlaps")? & ')'
		""")]
	public void And_not_where_the_turn_cannot_take_it(string rules)
	{
		var grammar = Words + rules + "\nparse Start\n";

		Assert.DoesNotContain(Split(grammar), one => one.Id == FirstSets.Swallows);
	}

	/// <summary>
	/// What follows a rule reaches the optional at its end through the rule's construction:
	/// a rule with `=>` is its alternative wrapped, and the wrapping stood between the
	/// optional and the rule's follow — so a cure naming `)` was not recognized, and a real
	/// case there was not reported.
	/// </summary>
	[Theory]
	[InlineData("""Details : @string = n: Named? & ("order" & Lexical.Name)? => @("d")""", false)]
	[InlineData("""Details : @string = n: Lexical.Name? & ("order" & Lexical.Name)? => @("d")""", true)]
	public void What_follows_a_rule_that_builds_is_what_follows_its_last_optional(string details, bool reported)
	{
		var grammar = Words +
			"""
			Named = Lexical.Name & ?=("order" | ')')

			""" + details + "\n" +
			"""
			Start = '(' & Details & ')'
			parse Start
			""";

		Assert.Equal(reported, Split(grammar).Any(one => one.Id == FirstSets.Swallows));
	}

	[Fact]
	public void Intersection_containment_and_overlap_hold_for_unsorted_public_ranges()
	{
		var unsorted = new FirstSets.First(false, false, [new CharRange('b', 'b'), new CharRange('a', 'a')]);
		var a        = FirstSets.First.Chars([new CharRange('a', 'a')]);

		Assert.Equal([new CharRange('a', 'a')], unsorted.And(a).Ranges);
		Assert.True(unsorted.Covers(a));
		Assert.True(unsorted.Overlaps(a));
	}
}
