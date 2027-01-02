using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The emitter checked by compiling what it wrote and running it.
/// </summary>
/// <remarks>
/// Asserting on the text would only say the generator is consistent with itself.
/// Compiling it says it is valid C#, and running it says the grammar recognizes what
/// it claims to — which is the only claim worth making at this stage.
/// </remarks>
public sealed class CSharpEmitterTests
{
	/// <summary>Compiles a grammar the way the generator does, and returns the C#.</summary>
	static string Emit(string grammar, bool steps = false)
	{
		var result = GramCompiler.Compile(
			grammar,
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Direct = false, Steps = steps });

		// Anything but information. A grammar is allowed to be told what it did not get and
		// still be a grammar the emitter should be asked about — that is what `Info` is
		// for, and §6.3's "no reader overload" is one.
		Assert.DoesNotContain(
			result.Diagnostics,
			static diagnostic => diagnostic.Severity != GramSeverity.Info);

		return Assert.Single(result.Sources).Text;
	}

	/// <summary>Compiles a grammar cut into a lexer and a syntactic half, and returns the C#.</summary>
	/// <remarks>
	/// Asserts the cut was made. A grammar that is not cut is read over characters, and a test
	/// of what the lexer does then passes without a lexer — which is what the first tests of a
	/// terminal the host measures did, written against <see cref="Emit"/>, whose options never
	/// asked for one.
	/// </remarks>
	static string EmitSplit(string grammar)
	{
		var result = GramCompiler.Compile(
			grammar,
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = true });

		Assert.DoesNotContain(
			result.Diagnostics,
			static diagnostic => diagnostic.Severity != GramSeverity.Info);

		var text = Assert.Single(result.Sources).Text;

		Assert.Contains("Tokenize_DotGram(", text, StringComparison.Ordinal);

		return text;
	}

	/// <summary>Compiles the emitted source and calls the asking half of a publication.</summary>
	static (bool Matched, object? Value) Invoke(string grammar, string method, string input)
	{
		var (isSuccess, value, _, _) =
			EmittedCode.Match(EmittedCode.Compile(Emit(grammar)), "Grammar", "Try" + method, input);

		return (isSuccess, value);
	}

	/// <summary>The common case: one rule, published with <c>parse</c>.</summary>
	static (bool Matched, string Value) Run(string grammar, string input)
	{
		var (matched, value) = Invoke(grammar + "\nparse Start", "ParseStart", input);

		return (matched, (string)(value ?? ""));
	}

	[Theory]
	[InlineData("abc", true)]
	[InlineData("abd", false)]
	[InlineData("ab", false)]
	[InlineData("abcd", false)]     // parse requires the whole input
	public void Literals(string input, bool expected)
	{
		Assert.Equal(expected, Run("""Start = 'a' & 'b' & 'c'""", input).Matched);
	}

	[Theory]
	[InlineData("42", true)]
	[InlineData("0", true)]
	[InlineData("", false)]
	[InlineData("4x", false)]
	public void Element_sets_and_repetition(string input, bool expected)
	{
		Assert.Equal(expected, Run("Start = ['0'..'9']+", input).Matched);
	}

	/// <summary>A class reaching past a byte table is read from a bit table, from its first character.</summary>
	[Theory]
	[InlineData("abc",          true)]
	[InlineData("\u0100\u0110", true)]
	[InlineData("\u0200a",      true)]
	[InlineData("d",            false)]
	[InlineData("\u0111",       false)]
	[InlineData("\u01FF",       false)]
	[InlineData("\u0211",       false)]
	public void A_class_past_a_byte_table_is_read_from_bits(string input, bool expected)
	{
		const string grammar = "Start = ['a'..'c' | '\\u0100'..'\\u0110' | '\\u0200'..'\\u0210']+";

		Assert.Contains("RecognizeBits", Emit(grammar + "\nparse Start"), StringComparison.Ordinal);
		Assert.Equal(expected, Run(grammar, input).Matched);
	}

	[Fact]
	public void Simple_recursive_rule_uses_the_shared_parser_arena()
	{
		const int depth = 100_000;
		const string grammar = "Start = '(' & Start & ')' | 'x'\nparse Start";

		var source = Emit(grammar);
		var parser = EmittedCode.Compile(source);
		var input = new string('(', depth) + "x" + new string(')', depth);

		Assert.Contains("ParserArena_DotGram Entries", source);
		Assert.DoesNotContain("List<ParserEntry>", source);
		Assert.DoesNotContain("Span<int> calls", source);
		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseStart", input).IsSuccess);
		Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseStart", input + ")").IsSuccess);
	}

	[Fact]
	public void Recursive_invocations_keep_their_repetition_state_apart()
	{
		const int depth = 20_000;
		const string grammar = "Start = 'a'* & ('(' & Start & ')' | 'x')\nparse Start";

		var source = Emit(grammar);
		var parser = EmittedCode.Compile(source);
		var input = string.Concat(Enumerable.Repeat("a(", depth)) + "ax" + new string(')', depth);

		Assert.Contains("ParserEntry.Repeat", source);
		Assert.DoesNotContain("Span<int> calls", source);
		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseStart", input).IsSuccess);
	}

	[Fact]
	public void Mutually_recursive_rules_share_one_automaton()
	{
		const int depth = 50_000;
		const string grammar =
			"A = 'a' & B | 'x'\n" +
			"B = 'b' & A | 'y'\n" +
			"parse A";

		var source = Emit(grammar);
		var parser = EmittedCode.Compile(source);
		var input = string.Concat(Enumerable.Repeat("ab", depth)) + "x";

		Assert.Contains("ParserArena_DotGram Entries", source);
		Assert.DoesNotContain("List<ParserEntry>", source);
		// One automaton, asked of the automaton itself. A per-rule `Recognize_A` says
		// nothing about that any more: a published rule has one of those for every entry
		// it can be read at, and they all select a state in the machine below.
		Assert.Contains("int Recognize_DotGram(", source);
		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseA", input).IsSuccess);
		Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseA", input + "b").IsSuccess);
	}

	[Fact]
	public void A_cycle_of_three_rules_is_a_cycle()
	{
		// Recursion is reachability from a rule to itself, which is not the same as a rule
		// naming itself or two rules naming each other. If a cycle of three were missed, each
		// of them would be compiled into the next — none keeps a value, so nothing else stops
		// it — and the expansion would not terminate.
		const int depth = 20_000;
		const string grammar =
			"A = 'a' & B\n" +
			"B = 'b' & C\n" +
			"C = 'c' & A | 'x'\n" +
			"parse A";

		var source = Emit(grammar, steps: true);
		var input  = string.Concat(Enumerable.Repeat("abc", depth)) + "abx";

		Assert.Contains("call B", source);
		Assert.True(EmittedCode.Match(EmittedCode.Compile(source), "Grammar", "TryParseA", input).IsSuccess);
	}

	[Fact]
	public void A_rule_whose_value_is_kept_has_one_shared_block()
	{
		// Three calls, one block. The value is what needs the block: it is materialized at
		// the rule's own boundary, so the boundary has to be there to materialize it at.
		// The trailing choice needs a way back ("q" continues into "qq"), which keeps the
		// grammar on the engine; Name's two constructions keep it off the sited-call path
		// — a site speaks one factory, and this rule deliberately has two.
		var source = Emit(
			"""
			Start : @string = a: Name & ':' & b: Name & ':' & c: Name & ("q" | "qq") => @(a + b + c)
			Name  : @string = t: 'a' => @(t) | t: 'b' => @(t)
			parse Start
			""", steps: true);

		// Three call sites, and a rule that is called at all is a rule with a block: one
		// that keeps nothing is compiled where it is called and has no call site to count,
		// which is the test below.
		Assert.Equal(3, source.Split(["call Name"], StringSplitOptions.None).Length - 1);
		Assert.Contains("Conditional(\"DOTGRAM_STEPS\")", source);
		Assert.Contains("Debug.Assert", source);
	}

	/// <summary>
	/// A collection of a sited rule: each element is the callee's body compiled in
	/// place, wrapped in one boundary capture, and the array is built at Accept by
	/// walking the boundaries — no call, no completion, no rule capture per element.
	/// </summary>
	[Fact]
	public void A_sited_collection_builds_its_elements_from_boundaries()
	{
		// Wrap's recursion keeps the grammar on the engine; Item's optional suffix
		// exercises a part that some elements have and others do not.
		const string grammar =
			"""
			Item : @string = '@' & t: ['a'..'z']+ & (s: '!')? => @(t + (s ?? ""))
			List : @string[] = (i: Item)* => @(i)
			Wrap : @int = '(' & e: Wrap & ')' => @(e + 1)
			             | l: List => @(l.Length)
			parse Wrap
			""";

		var source = Emit(grammar);

		// No call to Item anywhere, and its factory is reached from the boundary walk
		// rather than from a completed call. `l: List` is still an ordinary rule
		// capture: List collects values, which is the shape a site does not take.
		Assert.DoesNotContain("call Item", source);
		Assert.Contains("Open = --captured", source);
		// Two elements inside, and one added per bracket pair around them.
		Assert.Equal(4, Invoke(grammar, "ParseWrap", "((@ab@cd!))").Value);
		Assert.Equal(1, Invoke(grammar, "ParseWrap", "()").Value);
	}

	/// <summary>
	/// Where nothing needs a way back, the same shape is not a shared block but three
	/// inlined sites: each capture builds its value at Accept from locals of its own,
	/// and no engine is rented for any of it.
	/// </summary>
	[Fact]
	public void A_flat_valued_rule_is_compiled_where_it_is_captured()
	{
		const string grammar =
			"""
			Start : @string = a: Name & ':' & b: Name & ':' & c: Name => @(a + b + c)
			Name  : @string = t: ('a' | 'b') => @(t)
			parse Start
			""";

		var source = Emit(grammar);

		Assert.DoesNotContain("call Name", source);
		Assert.DoesNotContain("RentParser", source);
		Assert.Equal(3, source.Split(["= New_DotGram_Name("], StringSplitOptions.None).Length - 1);
		Assert.Equal("aba", Invoke(grammar, "ParseStart", "a:b:a").Value);
	}

	[Fact]
	public void A_rule_that_keeps_nothing_is_compiled_where_it_is_called()
	{
		// And one that needs no boundary gets none: it is its caller's control flow, three
		// times over, and the block it would have been is never written. What that costs is
		// text, which this project spends; what it buys is the call, the frame and the jump
		// back — and the sight of the body in place, where the analyses that decide how to
		// compile a repetition can see it.
		var source = Emit(
			"""
			Start = Name & ':' & Name & ':' & Name
			Name = 'a' | 'b'
			parse Start
			""");

		Assert.DoesNotContain("call Name", source);
	}

	[Fact]
	public void What_the_rule_matched_is_built_only_where_it_is_asked_for()
	{
		// It is the whole run the rule covered, made into a string on every construction, so
		// a rule that never looks at it would allocate its own text beside the captures it
		// actually keeps — twice the string, for a value that is one of them.
		Assert.DoesNotContain(
			"parserText",
			Emit("Start : @string = t: ['a'..'z']+ => @(t)\nparse Start"));

		Assert.Contains(
			"New_DotGram_Start(string parserText",
			Emit("Start : @string = ['a'..'z']+ => @(parserText)\nparse Start"));
	}

	[Fact]
	public void Text_alternatives_that_cannot_both_match_need_nothing_written_down()
	{
		// At most one of them matches anywhere, so there is no second reading to come back
		// for. What they share is read once, and the position is not moved until one of them
		// has matched whole, which is what makes reading it once possible.
		const string grammar = """Start = "abc_x" | "abc_y" """;

		Assert.DoesNotContain(
			"entries.Add(new ParserEntry(ParserEntry.Choice", Emit(grammar + "\nparse Start"));
		Assert.True(Run(grammar, "abc_y").Matched);
		Assert.False(Run(grammar, "abc_z").Matched);
	}

	[Fact]
	public void But_one_that_begins_another_still_needs_it()
	{
		// Both match at the same place, the shorter is taken, and if what follows the choice
		// then fails the longer has to be tried. That is a way back — held in three locals
		// now, not an arena entry: the checkpoint class keeps the position, the next
		// alternative and the site that was pending before, and `Fail:` resumes it.
		const string grammar = """Start = ("ab" | "abc") & 'c' """;
		var source = Emit(grammar + "\nparse Start");

		Assert.DoesNotContain("entries.Add(new ParserEntry(ParserEntry.Choice", source);
		Assert.Contains("way1 = p;", source);
		Assert.Contains("pending = 1;", source);
		Assert.True(Run(grammar, "abc").Matched);
	}

	[Fact]
	public void Unless_the_longer_comes_first_and_nothing_can_follow_where_the_shorter_would_stand()
	{
		// Taking "https" and failing later would leave "http" standing at the 's' the longer
		// went on with — and "://" does not begin with one, so the shorter reading fails
		// wherever it is tried. An entry that leads only to a failure is one nothing needs.
		const string grammar = """Start = ("https" | "http" | "ftp") & "://" """;

		Assert.DoesNotContain(
			"entries.Add(new ParserEntry(ParserEntry.Choice", Emit(grammar + "\nparse Start"));
		Assert.True(Run(grammar, "https://").Matched);
		Assert.True(Run(grammar, "http://").Matched);
		Assert.True(Run(grammar, "ftp://").Matched);
		Assert.False(Run(grammar, "htt://").Matched);
	}

	[Fact]
	public void The_shorter_written_first_is_still_a_reading_to_come_back_for()
	{
		// The same pair the other way round. "http" is taken first, and coming back for the
		// second alternative is the only thing that can ever match the extra character —
		// docs/syntax.md §11 promises alternatives are never reordered, so this is a fact
		// about the grammar as written and not one to optimize away. The way back is the
		// checkpoint class's: locals and the dispatcher below `Fail:`, no arena.
		const string grammar = """Start = ("http" | "https") & "://" """;
		var source = Emit(grammar + "\nparse Start");

		Assert.DoesNotContain("entries.Add(new ParserEntry(ParserEntry.Choice", source);
		Assert.Contains("way1 = p;", source);
		Assert.True(Run(grammar, "https://").Matched);
		Assert.True(Run(grammar, "http://").Matched);
	}

	[Fact]
	public void Nor_where_what_follows_can_begin_where_the_shorter_would_stand()
	{
		// Longer first, but 'b' is exactly the character "ab" went on with, so taking it and
		// failing leaves "a" standing somewhere 'b' can begin: a real second reading, and
		// the checkpoint site is what reaches it.
		const string grammar = """Start = ("ab" | "a") & 'b' """;
		var source = Emit(grammar + "\nparse Start");

		Assert.DoesNotContain("entries.Add(new ParserEntry(ParserEntry.Choice", source);
		Assert.Contains("way1 = p;", source);
		Assert.True(Run(grammar, "ab").Matched);
	}

	[Fact]
	public void A_guard_is_handed_what_it_names_and_not_what_it_could_have()
	{
		// Every value a guard is given is built to give it — a run cut into a string, a rule's
		// value materialized — and it runs at every position the rule reaches it. A condition
		// asking about one capture used to be handed all of them.
		var source = Emit(
			"""
			Start = a: "xy" & b: "z" & when @(b == "z")
			parse Start
			""");

		Assert.Contains("RecognizeGuard0_DotGram(string b)", source);
		Assert.DoesNotContain("string? a", source);
	}

	/// <summary>A guard may ask where it is, which is what a scope is recorded from.</summary>
	/// <remarks>
	/// §8.1 has always said the supplied names are in scope inside a <c>when</c>, and only
	/// <c>parserText</c> was handed over. A guard runs before its rule is finished, so the
	/// span is the rule from where it began to where the parse now stands — the same extent
	/// <c>parserText</c> cuts, unread.
	/// </remarks>
	[Theory]
	[InlineData("abc", true)]
	[InlineData("ab", false)]
	public void A_guard_may_ask_for_the_span_it_has_reached(string input, bool expected)
	{
		Assert.Equal(
			expected,
			Run("Start = ['a'..'z']+ & when @(parserSpan.Length > 2)", input).Matched);
	}

	[Fact]
	public void Text_captures_are_records_in_the_shared_parser_arena()
	{
		var source = Emit("Start = digits: ['0'..'9']+\nparse Start");

		Assert.Contains("ParserEntry.Capture", source);
		Assert.Contains("int Recognize_DotGram(", source);

		// No longer also `Assert.DoesNotContain("List<string>", source)`: every
		// TryParseX wrapper flattens `Failure.Expected`/`ExpectedMore` into a local
		// `List<string>` once, on an actual overall failure (§11's first-tier
		// diagnostics), unrelated to how a capture is stored — the claim this test
		// makes is about captures, not about the file being free of `List<string>`
		// altogether.
	}

	[Fact]
	public void Construction_is_recorded_and_runs_only_after_acceptance()
	{
		// The choice needs a way back — "a" continues into "ab" — so the rule stays on
		// the engine, where construction is an arena record resolved at Accept. Two
		// alternatives construct, because the record answers which one ran: a rule with
		// one factory writes no record at all.
		var source = Emit(
			"Start : @int = digits: ['0'..'9']+ & (\"a\" | \"ab\") => @int.Parse(digits)\n" +
			"             | \"z\" => @(0)\n" +
			"parse Start");

		Assert.Contains("ParserEntry.Construct", source);
		Assert.Contains("entries[call] = new ParserEntry(ParserEntry.Completed", source);
		Assert.Contains("int Recognize_DotGram(", source);
		Assert.True(
			source.IndexOf("Accept:", StringComparison.Ordinal) <
			 source.LastIndexOf("[completedAt] = New_DotGram_Start(", StringComparison.Ordinal));
	}

	/// <summary>
	/// §10's difference between the capture that did not happen and the run of no turns,
	/// kept by the flat form's sentinel where the engine kept it by a missing entry.
	/// </summary>
	[Fact]
	public void A_lowered_optional_capture_still_tells_null_from_empty()
	{
		const string grammar = "Sign : @string = (s: '-')? & 'x' => @(s ?? \"none\")\nparse Sign";

		Assert.DoesNotContain("RentParser", Emit(grammar));
		Assert.Equal("none", Invoke(grammar, "ParseSign", "x").Value);
		Assert.Equal("-", Invoke(grammar, "ParseSign", "-x").Value);
	}

	/// <summary>
	/// The flat form keeps the same promise without the record: the factory call sits
	/// after the whole-input check, so nothing the author wrote runs on a parse that
	/// then fails.
	/// </summary>
	[Fact]
	public void A_lowered_construction_still_runs_only_after_acceptance()
	{
		var source = Emit("Start : @int = digits: ['0'..'9']+ => @int.Parse(digits)\nparse Start");

		Assert.DoesNotContain("ParserEntry.Construct", source);
		Assert.DoesNotContain("RentParser", source);
		Assert.True(
			source.IndexOf("if (p != text.Length)", StringComparison.Ordinal) <
			 source.IndexOf("value = New_DotGram_Start(", StringComparison.Ordinal));
	}

	[Fact]
	public void Construction_runs_only_for_values_reachable_from_the_accepted_derivation()
	{
		const string grammar =
			"Start : @int = value: Value & 'x' => @(value)\n" +
			"             | 'a'                => @(0)\n" +
			"Value : @int = 'a' => @int.Parse(\"not a number\")\n" +
			"parse Start";

		var result = Invoke(grammar, "ParseStart", "a");

		Assert.True(result.Matched);
		Assert.Equal(0, result.Value);
	}

	[Fact]
	public void Captured_rule_values_are_materialized_from_completed_invocations()
	{
		var source = Emit("Inner = letter: 'x'\nStart = inner: Inner\nparse Start");

		Assert.Contains("ParserEntry.RuleCapture", source);
		Assert.Contains("parser.Materialization(entries.Count)", source);
		Assert.Contains("int Recognize_DotGram(", source);
		Assert.DoesNotContain("List<Inner>", source);
	}

	[Fact]
	public void Captured_rule_sequences_use_exact_arrays_not_typed_lists()
	{
		var source = Emit("Item = letter: 'x'\nStart = items: Item*\nparse Start");

		Assert.Contains("captured0Count", source);
		Assert.Contains("new global::Grammar.Item[captured0Count]", source);
		Assert.DoesNotContain("List<global::Grammar.Item>", source);
	}

	[Fact]
	public void Declared_sequence_results_use_the_shared_arena_and_exact_arrays()
	{
		const string grammar =
			"Start : Items = Items & eof\n" +
			"Items : @string[] = Item*\n" +
			"Item : @string = value: 'a' => @(value)\n" +
			"parse Start";
		var source = Emit(grammar);
		var result = Invoke(grammar, "ParseStart", "aaa");

		Assert.Contains("ParserArena_DotGram Entries", source);
		Assert.DoesNotContain("List<ParserEntry>", source);

		// One repetition and nothing else: the array the materializer built is the
		// result, handed back without being counted into a copy of itself.
		Assert.Contains("item0 ?? global::System.Array.Empty<string>();", source);
		Assert.Contains("int Recognize_DotGram(", source);

		// No longer also `Assert.DoesNotContain("List<string>", source)`: every
		// TryParseX wrapper flattens `Failure.Expected`/`ExpectedMore` into a local
		// `List<string>` once, on an actual overall failure (§11's first-tier
		// diagnostics), unrelated to how a sequence is materialized — the array
		// assertion just above is what actually proves the sequence itself uses no
		// `List<T>`.
		Assert.True(result.Matched);
		Assert.Equal(new[] { "a", "a", "a" }, Assert.IsType<string[]>(result.Value));
	}

	[Fact]
	public void A_deep_fold_is_materialized_iteratively_from_the_shared_arena()
	{
		const int terms = 20_000;
		const string grammar =
			"Start : @int = left: Start & '+' & right: Number => @(left + right)\n" +
			"             | value: Number                    => @(value)\n" +
			"Number : @int = '1' => @(1)\n" +
			"parse Start";
		var source = Emit(grammar);
		var parser = EmittedCode.Compile(source);
		var input = string.Join("+", Enumerable.Repeat("1", terms));
		var match = EmittedCode.Match(parser, "Grammar", "TryParseStart", input);

		Assert.Contains("var hasAccumulated = false;", source);
		Assert.Contains("for (var constructAt = completedAt + 1;", source);
		Assert.Contains("int Recognize_DotGram(", source);
		Assert.True(match.IsSuccess);
		Assert.Equal(terms, match.Value);
	}

	[Fact]
	public void A_text_capture_guard_reads_the_current_path_from_the_shared_arena()
	{
		const string grammar =
			"Start = (value: \"ab\" & when @(value == \"xy\") | value: \"ab\") & 'c'\n" +
			"parse Start";
		var source = Emit(grammar);
		var parser = EmittedCode.Compile(source);
		var match = EmittedCode.Match(parser, "Grammar", "TryParseStart", "abc");

		// No `parserText`: the condition asks about the capture, so the run around it is
		// never built. What the guard reads out of the arena is the capture and nothing else.
		//
		// And not `string?`: the two alternatives share their leading operand, so the fold
		// reads it once in front of them and the capture is written on every path that
		// reaches the guard. It used to be optional because the guard's own alternative was
		// one of two places it could have been written.
		Assert.Contains("RecognizeGuard0_DotGram(string value)", source);
		Assert.Contains("candidate.Kind == ParserEntry.Capture", source);
		Assert.DoesNotContain("bool[] _built", source);
		Assert.Contains("int Recognize_DotGram(", source);
		Assert.True(match.IsSuccess);
	}

	[Fact]
	public void A_typed_capture_guard_materializes_and_reuses_the_captured_value()
	{
		const string grammar =
			"Start : @int = value: Number & when @(value < 3) => @(value)\n" +
			"Number : @int = digit: ['0'..'9'] => @int.Parse(digit)\n" +
			"parse Start";
		var source = Emit(grammar);
		var parser = EmittedCode.Compile(source);

		Assert.Contains("Materialize_DotGram(text, parser, entries);", source);
		Assert.Contains("bool[] _built", source);
		Assert.Contains("parser.Materialized();", source);
		Assert.DoesNotContain("parser.Materialized(entries.Count);", source);
		Assert.Contains("int Recognize_DotGram(", source);
		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseStart", "2").IsSuccess);
		Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseStart", "4").IsSuccess);
	}

	[Fact]
	public void A_typed_sequence_guard_receives_every_value_in_grammar_order()
	{
		const string grammar =
			"Start : @int = values: Number+ & when @(values.Length == 2) => @(values[0] * 10 + values[1])\n" +
			"Number : @int = digit: ['0'..'9'] => @int.Parse(digit)\n" +
			"parse Start";
		var parser = EmittedCode.Compile(Emit(grammar));
		var accepted = EmittedCode.Match(parser, "Grammar", "TryParseStart", "12");

		Assert.True(accepted.IsSuccess);
		Assert.Equal(12, accepted.Value);
		Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseStart", "1").IsSuccess);
	}

	[Fact]
	public void A_typed_sequence_guard_includes_recovered_values()
	{
		const string grammar =
			"Start : @int = rows: Row* recover eol => @(0) & when @(rows.Length == 3) & eof => @(rows.Length)\n" +
			"Row : @int = digit: ['0'..'9'] & eol => @int.Parse(digit)\n" +
			"parse Start";
		var parser = EmittedCode.Compile(Emit(grammar));
		var accepted = EmittedCode.Match(parser, "Grammar", "TryParseStart", "1\n3x\n2\n");

		Assert.True(accepted.IsSuccess);
		Assert.Equal(3, accepted.Value);
	}

	[Fact]
	public void A_positive_lookahead_capture_records_the_extent_it_saw()
	{
		var source = Emit("Word = ['a'..'z']+\nStart = seen: ?=Word & Word\nparse Start", steps: true);

		Assert.Contains("capture lookahead", source);
		Assert.Contains("var seenTo = p;", source);
		Assert.Contains("int Recognize_DotGram(", source);
	}

	[Fact]
	public void A_negative_lookahead_capture_is_recorded_only_on_its_success_path()
	{
		var source = Emit("Start = seen: ?!'z' & 'a'\nparse Start", steps: true);

		Assert.Contains("capture negative lookahead", source);
		Assert.Contains("int Recognize_DotGram(", source);
	}

	[Fact]
	public void Typed_recursive_results_return_through_explicit_frames()
	{
		const int depth = 20_000;
		const string grammar =
			"Start : @int = '(' & inner: Start & ')' => @(inner + 1)\n" +
			"             | 'x'                     => @(1)\n" +
			"parse Start";

		var source = Emit(grammar);
		var parser = EmittedCode.Compile(source);
		var input = new string('(', depth) + "x" + new string(')', depth);
		var match = EmittedCode.Match(parser, "Grammar", "TryParseStart", input);

		Assert.True(match.IsSuccess);
		Assert.Equal(depth + 1, match.Value);
	}

	[Fact]
	public void Recursive_frames_restore_text_and_typed_captures_together()
	{
		const int depth = 10_000;
		const string grammar =
			"Start : @string = '(' & inner: Start & ')' => @(inner)\n" +
			"                | value: 'x'              => @(value)\n" +
			"parse Start";

		var parser = EmittedCode.Compile(Emit(grammar));
		var input = new string('(', depth) + "x" + new string(')', depth);
		var match = EmittedCode.Match(parser, "Grammar", "TryParseStart", input);

		Assert.True(match.IsSuccess);
		Assert.Equal("x", match.Value);
	}

	[Fact]
	public void An_uncaptured_recursive_value_needs_no_return_slot()
	{
		const string grammar =
			"Start : @int = '(' & Start & ')' => @(1)\n" +
			"             | 'x'                 => @(1)\n" +
			"parse Start";

		var parser = EmittedCode.Compile(Emit(grammar));
		var match = EmittedCode.Match(parser, "Grammar", "TryParseStart", "(((x)))");

		Assert.True(match.IsSuccess);
		Assert.Equal(1, match.Value);
	}

	[Fact]
	public void Sequence_captures_use_one_list_with_an_invocation_segment()
	{
		const int depth = 5_000;
		const string grammar =
			"Start : @int = '(' & (item: Item)* & child: Start? & ')' => @(item.Length + (child ?? 0))\n" +
			"             | 'x'                                       => @(0)\n" +
			"Item = 'a'\n" +
			"parse Start";

		var parser = EmittedCode.Compile(Emit(grammar));
		var input = string.Concat(Enumerable.Repeat("(a", depth)) + "x" + new string(')', depth);
		var match = EmittedCode.Match(parser, "Grammar", "TryParseStart", input);

		Assert.True(match.IsSuccess);
		Assert.Equal(depth, match.Value);
	}

	[Theory]
	[InlineData("cat", true)]
	[InlineData("dog", true)]
	[InlineData("cow", false)]
	public void Ordered_choice(string input, bool expected)
	{
		Assert.Equal(expected, Run("""Start = "cat" | "dog" """, input).Matched);
	}

	[Fact]
	public void Ordered_choice_backtracks_across_a_shared_prefix()
	{
		// The case a commit point would have broken: both alternatives begin with the
		// same rule and diverge only after it (docs/syntax.md §11).
		var grammar = """
			Start = Call | Index
			Call  = Name & '(' & ')'
			Index = Name & '[' & ']'
			Name  = ['a'..'z']+
			""";

		Assert.True(Run(grammar, "foo()").Matched);
		Assert.True(Run(grammar, "foo[]").Matched);
		Assert.False(Run(grammar, "foo{}").Matched);
	}

	[Theory]
	[InlineData("ab", true)]
	[InlineData("b", true)]
	[InlineData("aab", false)]
	public void Optional(string input, bool expected)
	{
		Assert.Equal(expected, Run("Start = 'a'? & 'b'", input).Matched);
	}

	[Theory]
	[InlineData("aaa", true)]
	[InlineData("aa", false)]
	[InlineData("aaaa", false)]
	public void Counted_repetition(string input, bool expected)
	{
		Assert.Equal(expected, Run("Start = 'a'{3}", input).Matched);
	}

	[Theory]
	[InlineData("ab", true)]
	[InlineData("ax", false)]
	public void Lookahead_consumes_nothing(string input, bool expected)
	{
		Assert.Equal(expected, Run("Start = 'a' & ?='b' & 'b'", input).Matched);
	}

	[Fact]
	public void A_lookahead_runs_recursive_rules_on_the_same_arena()
	{
		const int depth = 10_000;
		const string grammar =
			"Start = ?=Value & Value\n" +
			"Value = '(' & Value & ')' | 'x'\n" +
			"parse Start";
		var source = Emit(grammar);
		var parser = EmittedCode.Compile(source);
		var input = new string('(', depth) + "x" + new string(')', depth);

		Assert.Contains("ParserEntry.Lookahead", source);
		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseStart", input).IsSuccess);
	}

	[Fact]
	public void The_value_is_the_matched_text()
	{
		Assert.Equal("hello", Run("Start = ['a'..'z']+", "hello").Value);
	}

	[Fact]
	public void Rules_call_each_other()
	{
		var grammar = """
			Start  = Digits & '-' & Digits
			Digits = ['0'..'9']+
			""";

		Assert.True (Run(grammar, "12-34").Matched);
		Assert.False(Run(grammar, "12-").Matched);
	}

	// ── The standard library (§3.1) ──────────────────────────────────────────────

	[Theory]
	[InlineData("a\n", true)]
	[InlineData("a\r\n", true)]
	[InlineData("a\r", true)]
	[InlineData("a", false)]
	public void Eol(string input, bool expected)
	{
		Assert.Equal(expected, Run("Start = 'a' & eol", input).Matched);
	}

	[Theory]
	[InlineData("ab", true)]
	[InlineData("a\n", true)]
	[InlineData("a", false)]
	public void Any_is_one_of_whatever(string input, bool expected)
	{
		Assert.Equal(expected, Run("Start = 'a' & any", input).Matched);
	}

	[Fact]
	public void Eof_consumes_nothing_and_is_only_true_at_the_end()
	{
		Assert.True(Run("Start = 'a' & eof", "a").Matched);
	}

	[Fact]
	public void None_matches_the_empty_sequence()
	{
		Assert.True(Run("Start = 'a' & none", "a").Matched);
	}

	// ── Publication (§6) ─────────────────────────────────────────────────────────

	const string Digits = """
		Start = ['0'..'9']+

		""";

	/// <summary>Compiles the emitted source and walks a <c>find</c>.</summary>
	static object?[] Occurrences(string grammar, string method, string input)
	{
		return EmittedCode.Found(EmittedCode.Compile(Emit(grammar)), "Grammar", method, input);
	}

	[Fact]
	public void Parse_requires_the_input_to_end()
	{
		Assert.False(Run("Start = ['0'..'9']+", "12ab").Matched);
	}

	[Fact]
	public void Find_takes_every_occurrence()
	{
		Assert.Equal(
			new object?[] { "12", "34" },
			Occurrences(Digits + "find Start", "FindStart", "ab12cd34"));
	}

	[Fact]
	public void And_the_first_one_is_LINQ_s_business_rather_than_a_directive_s()
	{
		Assert.Equal("12", Occurrences(Digits + "find Start", "FindStart", "ab12cd34")[0]);
	}

	[Fact]
	public void Find_yields_nothing_rather_than_matching_nothing()
	{
		Assert.Empty(Occurrences(Digits + "find Start", "FindStart", "abc"));
	}

	[Fact]
	public void As_renames_the_pair()
	{
		Assert.True(Invoke(Digits + "parse Start as ReadDigits", "ReadDigits", "12").Matched);
	}

	/// <summary>Balanced angle brackets, measured after the first one by the host.</summary>
	/// <remarks>
	/// Counts what it was asked, so a test can say how often that was. The first bracket is
	/// the grammar's and has been read: the host starts inside, one deep.
	/// </remarks>
	const string BlobReader = """
		static int Asked;

		static bool ReadBlob(global::System.ReadOnlySpan<char> text, ref int pos)
		{
			Asked++;

			var depth = 1;

			for (var p = pos; p < text.Length; p++)
			{
				if (text[p] == '<')
				{
					depth++;
				}
				else if (text[p] == '>' && --depth == 0)
				{
					pos = p + 1;

					return true;
				}
			}

			return false;
		}
		""";

	/// <summary>A terminal the lexer begins and the host ends (§7.1).</summary>
	/// <remarks>
	/// <para>
	/// Balanced angle brackets, which are not a regular language and so are not something a
	/// lexical machine can be asked for at all. The grammar says what one begins with and the
	/// host how far it runs from there — <c>ref int pos</c> is §7.1's way of saying where it
	/// ended.
	/// </para>
	/// <para>
	/// The lexer stays a lexer. It learns no nesting and no brackets: its automaton reads the
	/// <c>&lt;</c> with every other token, and a table says that kind goes on elsewhere.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData("ab <x> cd", true,  "one pair")]
	[InlineData("ab <x<y>z> cd", true,  "nested, which no pattern could match")]
	[InlineData("ab <x<y> cd", false, "unbalanced: the host says no and nothing else takes it")]
	[InlineData("ab cd", false, "absent where the grammar requires one")]
	public void A_terminal_the_host_measures(string input, bool expected, string what)
	{
		Assert.NotNull(what);

		const string Grammar = """
			using Lexical;

			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Name = ['a'..'z']+
				Blob = '<' & @ReadBlob
			}

			Start = Name & Blob & Name
			parse Start
			""";

		var parser = EmittedCode.Compile(EmitSplit(Grammar), declarationMembers: BlobReader);

		Assert.Equal(expected, EmittedCode.Match(parser, "Grammar", "TryParseStart", input).IsSuccess);
	}

	/// <summary>And is asked where its beginning stands, and nowhere else.</summary>
	/// <remarks>
	/// Three tokens and one bracket. A terminal that was nothing but <c>@M</c> had no
	/// beginning to be found by, so the host was asked at every one of the three.
	/// </remarks>
	[Fact]
	public void The_host_is_asked_only_where_the_beginning_stands()
	{
		const string Grammar = """
			using Lexical;

			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Name = ['a'..'z']+
				Blob = '<' & @ReadBlob
			}

			Start = Name & Blob & Name
			parse Start
			""";

		var parser = EmittedCode.Compile(EmitSplit(Grammar), declarationMembers: BlobReader);

		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseStart", "ab <x> cd").IsSuccess);

		var asked = parser.GetType("Grammar")!.GetField("Asked", BindingFlags.NonPublic | BindingFlags.Static)!;

		Assert.Equal(1, asked.GetValue(null));
	}

	/// <summary>A terminal the lexer begins and a rule of the grammar ends.</summary>
	/// <remarks>
	/// Comments that nest. <c>Nested</c> reaches itself, so no automaton reads it; the
	/// automaton reads <c>/*</c>, and the rule's own machine over characters goes on from
	/// there. Nothing about it is written in C#.
	/// </remarks>
	[Theory]
	[InlineData("ab /* x */ cd", true,  "one comment")]
	[InlineData("ab /* x /* y */ z */ cd", true,  "nested, which no automaton reads")]
	[InlineData("ab /* x /* y */ cd", false, "unclosed: the rule reads to the end and finds no close")]
	[InlineData("ab / cd", false, "no beginning, and nothing else reads a slash")]
	public void A_terminal_a_rule_measures(string input, bool expected, string what)
	{
		Assert.NotNull(what);

		const string Grammar = """
			using Lexical;

			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Name    = ['a'..'z']+
				Comment = "/*" & Nested
				Nested  = ([^ '*' | '/'] | '*' & ?!'/' | '/' & ?!'*' | "/*" & Nested)* & "*/"
			}

			Start = Name & Comment & Name
			parse Start
			""";

		var parser = EmittedCode.Compile(EmitSplit(Grammar));

		Assert.Equal(expected, EmittedCode.Match(parser, "Grammar", "TryParseStart", input).IsSuccess);
	}

	/// <summary>Such a terminal builds a value, read over the whole token where it stands.</summary>
	[Fact]
	public void A_terminal_a_rule_measures_is_read_again_for_its_value()
	{
		const string Grammar = """
			using Lexical;

			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Name    = ['a'..'z']+
				Comment : @int = "/*" & Nested => @((int)parserSpan.Start * 100 + parserSpan.Length)
				Nested  = ([^ '*' | '/'] | '*' & ?!'/' | '/' & ?!'*' | "/*" & Nested)* & "*/"
			}

			Start : @int = Name & t: Comment => @(t)
			parse Start
			""";

		var parser = EmittedCode.Compile(EmitSplit(Grammar));
		var match  = EmittedCode.Match(parser, "Grammar", "TryParseStart", "ab /* x /* y */ z */");

		Assert.True(match.IsSuccess);
		Assert.Equal(3 * 100 + 17, match.Value);
	}

	/// <summary>Terminals whose beginnings share a prefix, each ended by one parameterized rule.</summary>
	/// <remarks>
	/// <para>
	/// A fence of three and a fence of four: the automaton tells `###` from `####` by the longest
	/// match, as it tells any two tokens apart, and each is ended by the same rule specialized
	/// for its own closing. What a raw string of C# is, with `#` for the quote and the braces for
	/// its holes — which are what make the rest no regular language, so that a rule measures it.
	/// </para>
	/// <para>
	/// Held against the question it answers: whether two beginnings where one is a prefix of the
	/// other are refused as one string read two ways, and whether a rule called with arguments
	/// can be what ends a terminal.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData("ab ### x ## y ### cd",    true,  "three, with two inside")]
	[InlineData("ab #### x ### y #### cd", true,  "four, with three inside")]
	[InlineData("ab ### {x ### {y}} ### cd", true, "a closing inside braces closes nothing")]
	[InlineData("ab ### x #### cd",        false, "three ends at the first three, and the fourth is a token nothing reads")]
	[InlineData("ab ### x cd",             false, "unclosed")]
	public void Terminals_whose_beginnings_share_a_prefix_are_each_ended_by_their_own_rule(string input, bool expected, string what)
	{
		Assert.NotNull(what);

		const string Grammar = """
			using Lexical;

			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Name         = ['a'..'z']+
				Braces       = '{' & (Braces | [^ '{' | '}'])* & '}'
				Fence(close) = (Braces | ?!close & any)* & close
				Three        = "###" & Fence("###")
				Four         = "####" & Fence("####")
			}

			Start = Name & (Three | Four) & Name
			parse Start
			""";

		var emitted = EmitSplit(Grammar);

		// Measured by the rule and not read by the automaton, or this is some other test.
		Assert.Contains("Measure_", emitted, StringComparison.Ordinal);

		Assert.Equal(
			expected,
			EmittedCode.Match(EmittedCode.Compile(emitted), "Grammar", "TryParseStart", input).IsSuccess);
	}

	/// <summary>A terminal that is nothing but <c>@M</c> is said to be asked at every token.</summary>
	[Fact]
	public void A_terminal_with_no_beginning_is_warned_about()
	{
		var result = GramCompiler.Compile(
			"""
			using Lexical;

			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Name = ['a'..'z']+
				Blob = @ReadBlob
			}

			Start = Name & Blob & Name
			parse Start
			""",
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = true });

		var said = Assert.Single(result.Diagnostics, static one => one.Id == GramCompiler.Unanchored);

		Assert.Equal(GramSeverity.Warning, said.Severity);
		Assert.Contains("'Blob'", said.Message, StringComparison.Ordinal);
	}

	/// <summary>A beginning that is also a token of its own is refused, not guessed at.</summary>
	[Fact]
	public void A_beginning_that_is_also_a_token_is_not_cut()
	{
		var result = GramCompiler.Compile(
			"""
			using Lexical;

			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Name = ['a'..'z']+
				Blob = '<' & @ReadBlob
			}

			Start = Name & (Blob | '<') & Name
			parse Start
			""",
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = true });

		var said = Assert.Single(result.Diagnostics, static one => one.Id == GramCompiler.NotCut);

		Assert.Contains("two ways", said.Message, StringComparison.Ordinal);
	}

	// ── A reading over a window (§6.3) ──────────────────────────────────────────

	const string TwoNames = """
		using Lexical;

		trivia = { ' '* }

		namespace Lexical
		{
			trivia = none

			Name = ['a'..'z']+
		}

		// Recursive, so that it is read by methods rather than lowered to one flat method.
		Start = Name & Rest
		Rest  = Name | '(' & Start & ')'
		positional parse Start
		""";

	/// <summary>
	/// A reading begins at the first token at or after the position it was handed, and says
	/// where it began: a host reading a script a statement at a time hands in the position after
	/// the last one, which is a line break or a comment as often as not (§6.3).
	/// </summary>
	[Fact]
	public void A_reading_begins_at_the_first_token_after_the_position()
	{
		var parser = EmittedCode.Compile(EmitSplit(TwoNames));

		// `  ab cd`: nothing begins at 0, 1 is where the first token is.
		var later = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "  ab cd", 0);

		Assert.True(later.IsSuccess, later.Error);
		Assert.Equal((2L, 5L), (later.Position, later.Length));

		// Inside a token is inside a token still: the reading begins at the next one.
		var inside = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "zz ab cd", 1);

		Assert.True(inside.IsSuccess, inside.Error);
		Assert.Equal((3L, 5L), (inside.Position, inside.Length));

		// Where nothing is left but trivia there is nothing to read.
		var nothing = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "ab cd   ", 5);

		Assert.False(nothing.IsSuccess);
		Assert.Equal("Expected more input.", nothing.Error);
	}

	/// <summary>
	/// A reading from a position is not refused by a character it never read (§6.3).
	/// </summary>
	/// <remarks>
	/// The whole input is cut, and a character no token begins with used to refuse the reading
	/// wherever it stood — so one bad character in the last line of a script made its first
	/// statement unreadable. The tokens end there instead, as they already did inside a window.
	/// The whole form is untouched: it has to reach the end, so what it cannot read refuses it.
	/// </remarks>
	[Fact]
	public void A_reading_from_a_position_is_not_refused_by_what_it_never_read()
	{
		var parser = EmittedCode.Compile(EmitSplit(TwoNames));

		// `#` begins no token here, and it stands past everything the reading needs.
		var read = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "ab cd #", 0);

		Assert.True(read.IsSuccess, read.Error);
		Assert.Equal((0L, 5L), (read.Position, read.Length));

		// The form that answers only whether reads it too, and moves the position it was handed.
		var answered = EmittedCode.Answered(parser, "Grammar", "TryParseStart", "ab cd #", 0);

		Assert.True(answered.Read);
		Assert.Equal(5, answered.At);

		// The whole input is another question: it must be read to the end, and it cannot be.
		var whole = EmittedCode.Match(parser, "Grammar", "TryParseStart", "ab cd #");

		Assert.False(whole.IsSuccess);
		Assert.Equal(6, whole.Position);

		// Where the tokens ended there is nothing left to begin a reading with.
		Assert.False(EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "ab cd #", 6).IsSuccess);
	}

	/// <summary>A window may begin where no token of the whole text does.</summary>
	/// <remarks>
	/// <c>zzab</c> is one token of the whole input, so a reading asked to begin at its third
	/// character is refused by the form that cuts the whole input — and read by the one that
	/// cuts only the window.
	/// </remarks>
	[Fact]
	public void A_window_begins_inside_what_the_whole_text_calls_one_token()
	{
		var parser = EmittedCode.Compile(EmitSplit(TwoNames));

		Assert.False(EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "zzab cd", 2).IsSuccess);

		var window = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "zzab cd", 2, 5);

		Assert.True(window.IsSuccess, window.Error);
		Assert.Equal((2L, 5L), (window.Position, window.Length));
	}

	/// <summary>What stands past the window is not read, whatever it is.</summary>
	[Fact]
	public void A_window_does_not_see_what_follows_it()
	{
		var parser = EmittedCode.Compile(EmitSplit(TwoNames));

		// `<` begins no token, so the whole input cannot be read at all — and a reading from a
		// position past it is not refused by it (§6.3): it reads what the window reads.
		Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseStart", "q<ab cd>q").IsSuccess);

		var positioned = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "q<ab cd>q", 2);

		Assert.True(positioned.IsSuccess, positioned.Error);
		Assert.Equal((2L, 5L), (positioned.Position, positioned.Length));

		var window = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "q<ab cd>q", 2, 5);

		Assert.True(window.IsSuccess, window.Error);
		Assert.Equal((2L, 5L), (window.Position, window.Length));
	}

	/// <summary>
	/// A reading that begins where it is told ends where the rule ends, and reads no trivia
	/// after it (§6.3): the value's own extent is what a host holding the text is asking for.
	/// </summary>
	/// <remarks>
	/// Over characters, where the trivia is a rule of the grammar. Over kinds it was never
	/// otherwise: the lexer eats the trivia and a reading ends at its last token, which the
	/// window tests above already say.
	/// </remarks>
	[Fact]
	public void A_reading_from_a_position_leaves_the_trivia_after_it()
	{
		var parser = EmittedCode.Compile(Emit(
			"""
			trivia = ' '*

			// Recursive, so that it is read by methods rather than lowered to one flat method.
			Start = Name & Rest
			Rest  = Name | '(' & Start & ')'
			Name  = ['a'..'z']+
			positional parse Start
			"""));

		var whole = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "ab cd   ", 0);

		Assert.True(whole.IsSuccess, whole.Error);
		Assert.Equal((0L, 5L), (whole.Position, whole.Length));

		// The trivia before the value is read and is no part of it either: `Position` says where
		// the value began, and `Length` is its own extent.
		var later = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "  ab cd  ef", 0);

		Assert.True(later.IsSuccess, later.Error);
		Assert.Equal((2L, 5L), (later.Position, later.Length));

		var window = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "ab cd   ", 0, 8);

		Assert.True(window.IsSuccess, window.Error);
		Assert.Equal(5L, window.Length);

		// And read by methods, which is the other rendering of the same entry.
		var read = EmittedCode.Compile(Assert.Single(GramCompiler.Compile(
			"""
			trivia = ' '*

			Start = Name & Name
			Name  = ['a'..'z']+
			positional parse Start
			""",
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance }).Sources).Text);

		var directly = EmittedCode.Positioned(read, "Grammar", "TryParseStart", "  ab cd  ef", 0);

		Assert.True(directly.IsSuccess, directly.Error);
		Assert.Equal((2L, 5L), (directly.Position, directly.Length));
	}

	/// <summary>
	/// The form that answers only whether, begun where it is told (§6.3): the value, the
	/// position moved to the end of it, and a refusal that moves nothing and says nothing.
	/// </summary>
	[Fact]
	public void A_reading_that_answers_only_whether_moves_the_position_it_was_handed()
	{
		var parser = EmittedCode.Compile(Emit(
			"""
			trivia = ' '*

			// Recursive, so that it is read by methods rather than lowered to one flat method.
			Start = Name & Rest
			Rest  = Name | '(' & Start & ')'
			Name  = ['a'..'z']+
			positional parse Start
			"""));

		// A loop over a text of several values reads each of them, and the trivia between two
		// is the leading trivia of the next reading.
		var read = new List<string>();
		var at   = 0;

		while (at < "ab cd  ef gh  ij kl".Length &&
			EmittedCode.Answered(parser, "Grammar", "TryParseStart", "ab cd  ef gh  ij kl", at) is { Read: true } one)
		{
			read.Add((string)one.Value!);
			at = one.At;
		}

		// The trivia between two values is read and belongs to neither: each reading hands back
		// the value it read and nothing around it.
		Assert.Equal(["ab cd", "ef gh", "ij kl"], read);
		Assert.Equal(19, at);

		// A refusal moves nothing and hands nothing back. `12 ab` cannot begin a `Start` at all;
		// `ab 12` can, `Name` giving back to `a` and `b`, which is the first derivation that
		// succeeds and the whole of what a reading from a position asks for.
		var refused = EmittedCode.Answered(parser, "Grammar", "TryParseStart", "12 ab", 0);

		Assert.False(refused.Read);
		Assert.Null(refused.Value);
		Assert.Equal(0, refused.At);

		// And inside a window, which sees nothing past it.
		var window = EmittedCode.Answered(parser, "Grammar", "TryParseStart", "ab cd ef", 0, 5);

		Assert.True(window.Read);
		Assert.Equal("ab cd", window.Value);
		Assert.Equal(5, window.At);
	}

	/// <summary>A position of the caller's own making that is nowhere in the input is its mistake.</summary>
	[Fact]
	public void A_position_outside_the_input_is_the_caller_s_mistake()
	{
		var parser = EmittedCode.Compile(Emit(
			"""
			trivia = ' '*

			Start = Name & Rest
			Rest  = Name | '(' & Start & ')'
			Name  = ['a'..'z']+
			positional parse Start
			"""));

		var thrown = Assert.Throws<TargetInvocationException>(
			() => EmittedCode.Answered(parser, "Grammar", "TryParseStart", "ab cd", 6));

		Assert.IsType<ArgumentOutOfRangeException>(thrown.InnerException);
	}

	/// <summary>A character inside the window that begins no token ends its tokens.</summary>
	[Fact]
	public void Inside_a_window_the_lexer_stopping_ends_the_tokens()
	{
		var parser = EmittedCode.Compile(EmitSplit(TwoNames));
		var window = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "ab cd#,##0", 0, 10);

		Assert.True(window.IsSuccess, window.Error);
		Assert.Equal(5L, window.Length);

		var refused = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "ab #cd", 0, 6);

		Assert.False(refused.IsSuccess);
		Assert.Equal(3L, refused.Position);
	}

	[Theory]
	[InlineData(-1, 2, "at")]
	[InlineData(0, 8, "length")]
	[InlineData(3, -1, "length")]
	public void A_window_outside_the_input_is_refused(int at, int length, string named)
	{
		var parser = EmittedCode.Compile(EmitSplit(TwoNames));
		var thrown = Assert.Throws<TargetInvocationException>(() =>
			EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "ab cd", at, length));

		Assert.Equal(named, Assert.IsType<ArgumentOutOfRangeException>(thrown.InnerException).ParamName);
	}

	/// <summary>A guard on the shared engine is handed values of two types, one of them a terminal's.</summary>
	/// <remarks>
	/// The shape the expression language fell into for a moment: a construction asking for the
	/// input sends a split grammar's syntax to the engine (GRAM5005), a guard there is handed a
	/// value built by it and a value a terminal was read again for, and the generated code
	/// indexed the value tables of the one with the numbering of the other.
	/// </remarks>
	[Fact]
	public void A_guard_on_the_engine_reads_each_value_from_its_own_table()
	{
		var result = GramCompiler.Compile(
			"""
			using Lexical;

			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Name = ['a'..'z']+
				Num : @long = t: ['0'..'9']+ => @(long.Parse(t))
			}

			Word  : @string = n: Name => @(parserInput.Length > 0 ? n : "")
			Pair  : @int    = w: Word & k: Num & when @(w.Length + k > 0) => @(w.Length)
			Start : @int    = p: Pair => @(p)
			Other : @bool   = k: Num & d: Deep => @(k > 0 && d.Length > 0)
			Deep  : @string = n: Name => @(n) | '(' & d: Deep & ')' => @(d)
			parse Other
			parse Start
			""",
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = true });

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var parser = EmittedCode.Compile(Assert.Single(result.Sources).Text);
		var match  = EmittedCode.Match(parser, "Grammar", "TryParseStart", "abc 12");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal(3, match.Value);
	}

	/// <summary>Over characters the window's edge is the end of the text.</summary>
	/// <remarks>
	/// On the shared automaton: a rule that reaches itself is not lowered.
	/// </remarks>
	[Fact]
	public void Over_characters_a_window_ends_where_it_says()
	{
		var parser = EmittedCode.Compile(Emit("""
			Start = ['a'..'z'] & Start | ['a'..'z']
			positional parse Start
			"""));

		var window = EmittedCode.Positioned(parser, "Grammar", "TryParseStart", "12abc34", 2, 2);

		Assert.True(window.IsSuccess, window.Error);
		Assert.Equal((2L, 2L), (window.Position, window.Length));
	}

	/// <summary>A terminal read again for its value is read where it stands in the text.</summary>
	/// <remarks>
	/// Its value is built by a second machine over characters, and that machine used to be
	/// handed a copy of the token — so every position inside it started again at zero, and a
	/// construction asking where it stood was told it stood at the beginning of the input.
	/// Now it reads the source itself, up to where the token ends, from where the token
	/// begins. `<cd>` below stands after `ab `, which is three characters in.
	/// </remarks>
	[Fact]
	public void A_terminal_read_again_is_read_where_it_stands()
	{
		const string Grammar = """
			using Lexical;

			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Name = ['a'..'z']+

				Tag : @int = '<' & ['a'..'z']+ & '>' => @((int)parserSpan.Start)
			}

			Start : @int = Name & t: Tag => @(t)
			parse Start
			""";

		var parser = EmittedCode.Compile(EmitSplit(Grammar));
		var match  = EmittedCode.Match(parser, "Grammar", "TryParseStart", "ab <cd>");

		Assert.True(match.IsSuccess);
		Assert.Equal(3, match.Value);
	}

	[Fact]
	public void One_grammar_can_publish_the_same_rule_both_ways()
	{
		var grammar = Digits + """
			parse Start
			find Start
			""";

		Assert.True(Invoke(grammar, "ParseStart", "12").Matched);
		Assert.Single(Occurrences(grammar, "FindStart", "ab12"));
	}

	[Fact]
	public void Parse_and_find_share_one_automaton()
	{
		var source = Emit(Digits + """
			parse Start
			find Start
			""");

		Assert.Equal(1, source.Split("static int Recognize_DotGram(", StringSplitOptions.None).Length - 1);
		Assert.Contains("Recognize_DotGram(text, pos", source, StringComparison.Ordinal);
	}

	[Fact]
	public void Two_directives_wanting_one_name_is_a_diagnostic()
	{
		var result = GramCompiler.Compile("""
			Start = 'a'
			parse Start
			parse Start
			""");

		Assert.Equal(GrammarBinder.DuplicatePublication, Assert.Single(result.Diagnostics).Id);
		Assert.Empty(result.Sources);
	}

	/// <summary>
	/// A rule that named its own type gets a method to build it with, and the captures
	/// are its parameters — which is what lets a <c>=&gt;</c> use their names without
	/// dodging every local the recognizer has.
	/// </summary>
	[Fact]
	public void A_declared_type_is_built_by_a_method_of_its_own()
	{
		var source = Emit("""
			@using System.Globalization;

			Start : @int = digits: ['0'..'9']+ => @int.Parse(digits, @CultureInfo.InvariantCulture)
			parse Start
			""");

		Assert.Contains("using global::System.Globalization;", source);
		Assert.Contains(
			"static int New_DotGram_Start(string digits) =>",
			source);
		Assert.Contains("int.Parse(digits, CultureInfo.InvariantCulture);", source);

		// And the publication hands back that type rather than the matched text.
		Assert.Contains("public static int ParseStart(string input)", source);
	}

	[Fact]
	public void A_broken_grammar_emits_nothing()
	{
		var result = GramCompiler.Compile("Start = Missing");

		Assert.NotEmpty(result.Diagnostics);
		Assert.Empty(result.Sources);
	}

	[Fact]
	public void Blocks_written_in_one_piece_land_at_the_depth_they_are_written_at()
	{
		// `Match<T>`, `Failure` and the parser runtime are raw string literals in the emitter, which
		// carry whatever line endings the emitter's own file was saved with. Read as one
		// line — which is what happens when those endings are not the ones the writer
		// splits on — they arrive indented once and flat after that. The code still
		// compiles, so nothing but this notices.
		// In a namespace, so the depth every one of them sits at is two and not "whatever
		// the class happened to be nested at". Deliberately not silent — the repetition
		// over an ambiguous choice keeps a way back per turn, which no checkpoint site
		// can hold, so this grammar is read by methods over the tape of ways below. A
		// silent grammar pays for none of it.
		var source = Assert.Single(GramCompiler.Compile(
			"Start = ((\"a\" | \"ab\") & 'c')* & 'd'\nparse Start",
			new GramCompilerOptions { ClassName = "Grammar", Namespace = "My.App" }).Sources).Text;

		Assert.Contains("\t\tpublic readonly struct Match<T>\r\n\t\t{\r\n\t\t\tprivate readonly ", source);
		Assert.Contains("\t\tstruct Failure\r\n\t\t{\r\n\t\t\tpublic int Position;",               source);
		Assert.Contains("\t\tsealed class Ways_DotGram\r\n\t\t{\r\n",                                      source);
	}

	[Fact]
	public void Only_a_rule_of_strengths_takes_one()
	{
		var source = Emit("""
			E : @int = left: E & '+' & right: E << 1 => @(left + right)
			         | digits: D+                    => @int.Parse(digits)
			D        = ['0'..'9']
			parse E
			""");

		// The published climbing entry takes the strength. The other rule is a shared label
		// in the same automaton, so it needs neither a method nor a strength parameter.
		Assert.Contains("static int RecWhole_DotGram_E(global::System.ReadOnlySpan<char> text, int pos, int power, ref Failure failure, out int value)", source);
		Assert.DoesNotContain("static int Rec_DotGram_D(", source);
		Assert.Contains("int rootRule, int initialPower, bool whole", source);
		// Over characters a tail is also held under the ceiling the turn before left (§4.3.1),
		// kept in the high half of the strength: one more than it, 0 for none.
		Assert.Contains("if (1 < (power & 0xFFFF) || (uint)((power >> 16) - 1) <= 1u) { expected = null; goto Fail; }", source);

		// `<< 1` reads its right operand at 2 — one tighter, so a `+` cannot appear in it — and
		// leaves the next turn a ceiling of 2.
		Assert.Contains("power = 2;", source);
		Assert.Contains("power = (power & 0xFFFF) | 3 << 16;", source);

		// And publication asks at 0, which admits everything.
		Assert.Contains("RecWhole_DotGram_E(text, 0, 0, ref failure, out var recognized);", source);
	}

	// ── Streaming (§6.3) ─────────────────────────────────────────────────────────

	/// <summary>What the emitted window holds before it has to grow.</summary>
	/// <remarks>
	/// The generator's own constant, and the tests below are about what happens at its
	/// edge — so they read it rather than restating it, and a change to it moves them.
	/// </remarks>
	const int Buffer = 4096;

	/// <summary>An input whose only occurrence straddles the end of the first window.</summary>
	static string AcrossTheBoundary(string occurrence, int before = 6)
	{
		return new string('x', Buffer - before) + occurrence + new string('x', 16);
	}

	[Fact]
	public void A_find_over_a_reader_takes_the_same_occurrences()
	{
		var assembly = EmittedCode.Compile(Emit(Digits + "find Start"));

		Assert.Equal(
			EmittedCode.Found(assembly, "Grammar", "FindStart", "ab12cd34"),
			EmittedCode.Found(assembly, "Grammar", "FindStart", "ab12cd34", typeof(TextReader)));
	}

	[Fact]
	public void An_occurrence_that_straddles_the_buffer_is_one_occurrence()
	{
		// The defect a windowed parse has if it believes what a full buffer tells it: the
		// digits stop at the edge of what is held, which looks exactly like the input
		// stopping. Read naively this is "123456" and "7890" — two occurrences where the
		// input has one.
		var input = AcrossTheBoundary("1234567890");

		Assert.Equal(
			new object?[] { "1234567890" },
			EmittedCode.Found(
				EmittedCode.Compile(Emit(Digits + "find Start")),
				"Grammar",
				"FindStart",
				input,
				typeof(TextReader)));
	}

	[Fact]
	public void And_is_reported_at_its_place_in_the_whole_input()
	{
		// The offset is into the input and not into the buffer, which is the whole reason
		// §6.3 makes it a `long`. This one is past the first window, so a position measured
		// from the buffer would be a small number that means nothing.
		Assert.Equal(
			[Buffer - 6],
			EmittedCode.FoundAt(
				EmittedCode.Compile(Emit(Digits + "find Start")),
				"Grammar",
				"FindStart",
				AcrossTheBoundary("1234567890"),
				typeof(TextReader)));
	}

	/// <summary>
	/// A record the window cut in half is read whole, whatever it was cut in the middle of.
	/// </summary>
	/// <remarks>
	/// <para>
	/// What this is for. A scanner reports how far it followed the input when it refuses
	/// and used to throw that away when it matched — so a <c>Money</c> reading <c>18.25</c>
	/// out of a window ending at <c>18.</c> matched <c>18</c>, and the caller's failure on
	/// the <c>.</c> after it looked like an ordinary mismatch one short of the end. A
	/// stream reads "one short of the end" as a real refusal, closed a repetition that had
	/// not ended, and refused the input at whatever came next.
	/// </para>
	/// <para>
	/// Every alignment, because the defect is one: it needs the cut to land inside the
	/// fraction, and which record that is depends on how the header pushed the rest along.
	/// A single input would have been a coin toss.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	[InlineData(5)]
	[InlineData(6)]
	public void A_record_the_window_cut_in_half_is_read_whole(int shift)
	{
		var text = "H" + new string('x', shift) + Line +
			string.Concat(Enumerable.Repeat("R18.25" + Line, Buffer / 3)) + "T" + Line;

		var assembly = EmittedCode.Compile(Emit(Feed));

		Assert.Equal(
			EmittedCode.Streamed(assembly, "Grammar", "ParseFeed", text),
			EmittedCode.Streamed(assembly, "Grammar", "ParseFeed", text, typeof(TextReader)));
	}

	/// <summary>One line, written where a grammar string cannot carry an escape.</summary>
	const string Line = "\n";

	/// <summary>
	/// A feed whose records end in a fraction the window can cut, read one part at a time.
	/// </summary>
	/// <remarks>
	/// <c>Money</c> is in braces and captured by nobody, which is what makes it a scanner —
	/// the shape that used to lose how far it had followed.
	/// </remarks>
	const string Feed =
		"Feed : @string[] = Header & Row* & Trailer & eof" + Line +
		"Header : @string = \"H\" & ['x']* & eol => @(\"H\")" + Line +
		"Row : @string = \"R\" & Money & eol => @(\"R\")" + Line +
		"Money = { ['0'..'9']+ & ('.' & ['0'..'9']+)? }" + Line +
		"Trailer : @string = \"T\" & eol => @(\"T\")" + Line +
		"parse Feed" + Line;

	[Fact]
	public void An_occurrence_longer_than_the_window_grows_it()
	{
		// The analysis bounds retention by the grammar, not by a constant: an element that
		// does not fit is a long record rather than a runaway, and the window grows for it.
		var digits = new string('7', Buffer * 3);

		Assert.Equal(
			new object?[] { digits },
			EmittedCode.Found(
				EmittedCode.Compile(Emit(Digits + "find Start")),
				"Grammar",
				"FindStart",
				"ab" + digits + "cd",
				typeof(TextReader)));
	}

	[Fact]
	public void A_reader_that_gives_nothing_yields_nothing()
	{
		Assert.Empty(
			EmittedCode.Found(
				EmittedCode.Compile(Emit(Digits + "find Start")),
				"Grammar",
				"FindStart",
				"",
				typeof(TextReader)));
	}

	[Fact]
	public void Only_find_gets_a_reader_so_far()
	{
		// `parse` needs the decomposition of Retention.PlanFor — what lets its window move
		// is a committed repetition inside it — and that is not built yet. Pinned so that
		// the day it is, this test is what says so.
		var source = Emit(Digits + "parse Start\nfind Start");

		Assert.Contains(
			"IEnumerable<Match<string>> FindStart(global::System.IO.TextReader input)",
			source,
			StringComparison.Ordinal);

		Assert.DoesNotContain("TryParseStart(global::System.IO.TextReader", source, StringComparison.Ordinal);
	}

	[Fact]
	public void A_rule_that_would_hold_the_input_gets_no_reader_overload()
	{
		// `any*` reads to the end of the file and can give any of it back, so the window
		// would be the input and streaming would be a word rather than a property (§6.3).
		var source = Emit("Start = any* & 'z'\nfind Start");

		Assert.DoesNotContain("TextReader", source, StringComparison.Ordinal);
		Assert.DoesNotContain("class Window", source, StringComparison.Ordinal);
	}

	[Fact]
	public void A_construction_asking_for_the_whole_input_gets_no_reader_overload()
	{
		// `parserInput` is the input, and a stream is what having no input to hand over is
		// called: a window holds the part being read, and the part it holds is not what a
		// construction asking for this means (§6.3, §8.2). Refused rather than handed the
		// window's own text, which would be one name meaning two different things and the
		// wrong one silently.
		var source = Emit(
			"Start : @Held = 'a'+ => @(new Held(parserInput))\nfind Start");

		Assert.DoesNotContain("TextReader", source, StringComparison.Ordinal);
	}

	[Fact]
	public void And_says_which_rule_asked_for_it()
	{
		var result = GramCompiler.Compile(
			"Start : @Held = 'a'+ => @(new Held(parserInput))\nfind Start",
			new GramCompilerOptions
			{
				ClassName     = "Grammar",
				CSharpScanner = RoslynCSharpScanner.Instance,
			});

		// The one this asks about, and the only one: what the tape defers is offered only
		// to a grammar a carrier could carry, and a `find` is read on the engine.
		var told = Assert.Single(result.Diagnostics);

		Assert.Equal(Retention.NotStreamable, told.Id);
		Assert.Equal(GramSeverity.Info,       told.Severity);
		Assert.Contains("parserInput", told.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void A_second_recover_costs_a_parse_its_reader_overload()
	{
		// A whole parse runs every `recover` a rule marks (§8.2); a stream does not, and
		// not for want of machinery — the driver steps over a bad element one repetition
		// at a time, so a second one would be a `recover` that quietly does not happen.
		// Said where the publication asked for the overload, rather than refusing the
		// grammar: without a reader it parses exactly as it reads.
		var result = GramCompiler.Compile(
			"""
			Row   : @string   = t: ['a'..'z']+ & eol => @(t)
			Sheet : @string[] = "H" & eol & head: Row* recover eol => @("!" + parserText)
			                  & "B" & eol & body: Row* recover eol => @("?" + parserText)
			                  & eof
			                  => @(head)

			parse Sheet
			""",
			new GramCompilerOptions
			{
				ClassName     = "Grammar",
				CSharpScanner = RoslynCSharpScanner.Instance,
			});

		// The one this asks about, and the only one beside the carrier's own refusal of the
		// recovering rule (GRAM5024): what the tape defers is offered only to a grammar a carrier
		// could carry, and a `find` is read on the engine.
		var told = Assert.Single(result.Diagnostics, static one => one.Id != GramCompiler.CarrierFallback);

		Assert.Equal(Retention.NotStreamable, told.Id);
		Assert.Equal(GramSeverity.Info,       told.Severity);
		Assert.Contains("more than one repetition", told.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void And_is_told_so_where_it_asked()
	{
		// The alternative is what the author actually meets: a call that does not bind,
		// naming neither the rule responsible nor anything they could do about it.
		var result = GramCompiler.Compile(
			"Start = any* & 'z'\nfind Start",
			new GramCompilerOptions { ClassName = "Grammar" });

		// The one this asks about, and the only one: what the tape defers is offered only
		// to a grammar a carrier could carry, and a `find` is read on the engine.
		var told = Assert.Single(result.Diagnostics);

		Assert.Equal(Retention.NotStreamable, told.Id);
		Assert.Equal(GramSeverity.Info,       told.Severity);

		// The innermost part that does not fit, rather than the whole body it sits in.
		Assert.Contains("any*",   told.Message, StringComparison.Ordinal);
		Assert.Contains("§6.3",   told.Message, StringComparison.Ordinal);
		Assert.Contains("FindStart", told.Message, StringComparison.Ordinal);

		// Information, so the parser is still generated: what it did not get is an
		// overload, not a method.
		Assert.NotEmpty(result.Sources);
	}

	[Fact]
	public void A_rule_that_streams_is_told_nothing()
	{
		EmittedCode.Quiet(GramCompiler.Compile(
			"Start = ['0'..'9']+\nfind Start",
			new GramCompilerOptions { ClassName = "Grammar" }).Diagnostics);
	}

	[Fact]
	public void And_neither_is_a_parse_that_has_no_reader_overload_yet()
	{
		// The reason there is a fact about this compiler rather than about the grammar in
		// front of it. Saying it on every build of every grammar would be noise, and
		// docs/status.md is where it belongs.
		EmittedCode.Quiet(GramCompiler.Compile(
			"Start = any* & 'z'\nparse Start",
			new GramCompilerOptions { ClassName = "Grammar" }).Diagnostics);
	}

	[Fact]
	public void The_class_goes_where_it_was_asked_to()
	{
		var source = GramCompiler.Compile(
			"Start = 'a'",
			new GramCompilerOptions { ClassName = "Feed", Namespace = "My.App" });

		Assert.Contains("namespace My.App",  Assert.Single(source.Sources).Text);
		Assert.Contains("partial class Feed", source.Sources[0].Text);
	}

	// ── What was expected there (§11's first tier) ───────────────────────────────

	[Fact]
	public void A_terminal_failure_site_records_its_own_display_before_jumping()
	{
		// Not pinned to a specific set number: which number a given occurrence gets depends on
		// how many terminals were visited compiling the rest of the grammar first, which is an
		// implementation detail this test has no business caring about.
		var source = Emit("Start = 'x'\nparse Start");
		var site   = System.Text.RegularExpressions.Regex.Match(source, @"expected = ExpectedSet_DotGram\((\d+)\);");

		Assert.True(site.Success);
		Assert.Equal(
			["'x'"],
			ExpectedTablesTests.SetsOf(source)[int.Parse(site.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)]!);
	}

	[Fact]
	public void A_guard_failure_site_records_itself()
	{
		// A guard is a failure site of no terminal, and it names itself, marked as the weakest thing
		// a refusal can say (Unguarded_DotGram).
		var source = Emit("Start = 'x' & when @(false)\nparse Start");
		var site   = System.Text.RegularExpressions.Regex.Match(
			source,
			@"if \(!RecognizeGuard0_DotGram\(\)\) \{ expected = ExpectedSet_DotGram\((\d+)\); goto Fail; \}");

		Assert.True(site.Success);
		Assert.Equal(
			["\u0002when @(false)"],
			ExpectedTablesTests.SetsOf(source)[int.Parse(site.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)]!);
	}

	[Fact]
	public void The_Fail_label_replaces_on_a_new_furthest_position_and_appends_on_a_tie()
	{
		// A capture keeps this off the flat/no-arena path (Silent has no case for
		// Node.Capture), so the shared Fail: label — the one with a max/tie to make,
		// unlike the flat path's single, unconditional attempt — is the one compiled.
		var source = Emit("Start = a: 'x'\nparse Start");

		// A new furthest position costs a reference assignment, not an allocation —
		// the whole point of the split (Support.cs's own ExpectedField remarks). The
		// tie list is emptied rather than dropped, so a parse that ties again does not
		// buy a second one.
		Assert.Contains("failure.Expected = expected;", source);
		Assert.Contains("failure.ExpectedMore?.Clear();", source);

		// A tie takes the thread's list of arrays, and only on the tie itself; the list is
		// allocated once a thread and handed back with the refusal (Support.cs, TiesSupport).
		Assert.Contains("Tie_DotGram(ref failure, expected);", source);
		Assert.Contains("_spareTies", source);
	}

	// ── Case-insensitive literals ─────────────────────────────────────────────────

	/// <summary>
	/// A case-insensitive literal of ASCII reads one slice, as a case-sensitive one is one
	/// comparison, and works out which character differed only where it has already failed.
	/// </summary>
	/// <remarks>
	/// <para>
	/// It used to be a comparison per character with a failure block beside each, on the
	/// stated grounds that folding "is not the comparison any span method makes". It is:
	/// <c>MemoryExtensions.Equals</c> with <c>OrdinalIgnoreCase</c>, on the netstandard2.0
	/// floor through System.Memory, which the emitted code already needs for the span.
	/// </para>
	/// <para>
	/// Measured before it was believed, because a span method that is not folded into
	/// register compares the way <c>SequenceEqual</c> is could have cost more than the
	/// chain it replaces. Nanoseconds a call on a seven-character word, with the runtime's own
	/// ordinal ignore-case comparison as "folded" (since replaced by a test of each character
	/// over one slice, which does not depend on the runtime's folding beyond ASCII):
	/// </para>
	/// <code>
	///                          chain   folded   exact
	///   a hit                   4.02     2.10    1.90
	///   a miss, first char      2.04     2.10    1.90
	///   a miss, last char       4.03     2.10    1.91
	/// </code>
	/// <para>
	/// Twice as fast on a hit and on a late miss, and within 3% of the chain on an early
	/// miss — which is the case a keyword list is mostly made of, fifty-nine of sixty
	/// words failing at their first character. And within 0.2 ns of the exact compare, so
	/// the folding costs nothing worth naming.
	/// </para>
	/// </remarks>
	[Fact]
	public void A_case_insensitive_literal_compares_folded()
	{
		var source = Emit("""Start = "http"i""");

		Assert.Contains(ExpectedTablesTests.SetsOf(source), static set => set is not null && set.SequenceEqual(["\"http\"i"]));

		// One slice, each character tested against the literal's own cases: the runtime's
		// ordinal folding is not used, whose answer beyond ASCII depends on the runtime.
		Assert.Contains(
			"text.Slice(p, 4) is var folded0 && ((folded0[0] | 0x20) != 'h' || (folded0[1] | 0x20) != 't' || " +
			"(folded0[2] | 0x20) != 't' || (folded0[3] | 0x20) != 'p')",
			source, StringComparison.Ordinal);
		Assert.DoesNotContain("OrdinalIgnoreCase", source, StringComparison.Ordinal);

		// And the per-character work is on the failing branch, folded there too: the two
		// cases of an ASCII letter in one test.
		Assert.Contains("(text[p] | 0x20) == 'h'", source, StringComparison.Ordinal);
		Assert.DoesNotContain("ToUpperInvariant", source, StringComparison.Ordinal);
	}

	/// <summary>
	/// Beyond ASCII it keeps the chain, because that is where ordinal folding stops being the
	/// literal's.
	/// </summary>
	/// <remarks>
	/// Ordinal folding agrees with the literal's (docs/syntax.md) on an ASCII literal and not
	/// beyond: it ties the micro sign to <c>μ</c>, which <c>"μ"i</c> does not read. A literal in
	/// somebody's own alphabet is tested a character at a time, against the characters each
	/// one reads, and folds nothing at run time.
	/// </remarks>
	[Fact]
	public void A_case_insensitive_literal_beyond_ascii_keeps_the_chain()
	{
		var source = Emit("""Start = "привет"i""");

		Assert.DoesNotContain("OrdinalIgnoreCase", source, StringComparison.Ordinal);
		Assert.DoesNotContain("ToUpperInvariant", source, StringComparison.Ordinal);
		Assert.Contains("(text[p] != '\\u041F' && text[p] != '\\u043F')", source, StringComparison.Ordinal);
	}

	[Fact]
	public void A_case_insensitive_run_does_not_join_the_shared_prefix_optimization()
	{
		// "https" and "httpx" share a prefix and merge into one CompileLiterals block;
		// "http"i sits outside that run entirely, on its own case-folded site.
		var source = Emit("""Start = "http"i | "https" | "httpx" """);

		Assert.Contains(
			ExpectedTablesTests.SetsOf(source),
			static set => set is not null && set.SequenceEqual(["\"https\"", "\"httpx\""]));
		Assert.Contains("AsSpan(\"http\")", source);

		// The case-folded site is its own, and it reads one slice rather than four characters.
		Assert.Contains("(folded0[0] | 0x20) != 'h'", source, StringComparison.Ordinal);
	}

	// ── A rule that scans ──────────────────────────────────────────────────

	/// <summary>
	/// An atomic, record-free rule compiles as a plain method, and its calls as calls.
	/// </summary>
	[Fact]
	public void An_atomic_recordless_rule_compiles_as_a_scanner()
	{
		var source = Emit(
			"trivia = { (' ' | \"//\" & [^ '\\n']*)* }" + '\n' +
			"Start = 'a' & 'b'" + '\n' + "parse Start");

		Assert.Contains("static int Scan_DotGram_trivia(", source, StringComparison.Ordinal);
		// Handed back how far it got, too: a comment the input ends inside is refused there (§7.5).
		// Not the failure: a scanner is handed it only where it marks the input as run out inside a
		// literal (Machine.ScannerTakesFailure), and `"//"` here ends a turn of a loop without a
		// minimum, which marks nothing.
		Assert.Contains("p = Scan_DotGram_trivia(text, p, out var scanReached);", source, StringComparison.Ordinal);

		// The seam pays a call, not an arena cycle: no atomic entry anywhere.
		Assert.DoesNotContain("ParserEntry.Atomic, 0", source, StringComparison.Ordinal);
	}

	/// <summary>
	/// The scanner's two shapes that are not the grammar written out literally: one
	/// character deciding the whole choice, and a guarded scan as the search it is.
	/// </summary>
	[Fact]
	public void A_scanner_asks_one_character_first_and_searches_for_its_delimiter()
	{
		const string grammar =
			"""
			namespace S
			{
				trivia = { (' ' | "/*" & (?!"*/" & any)* & "*/")* }

				X : @string = t: ['a'..'z']+ => @(t)
			}
			parse S.X
			""";

		var source = Emit(grammar);

		// Every alternative must begin with a character, so one test refuses them all —
		// the commonest answer at a seam, where there is no trivia to skip.
		Assert.Contains("if (!(c == ' ' || c == '/')) goto", source, StringComparison.Ordinal);

		// `(?!"*/" & any)* & "*/"` is a search: no per-character loop, no rewind, and
		// the delimiter read once instead of twice.
		Assert.Contains("MemoryExtensions.IndexOf(text.Slice(p)", source, StringComparison.Ordinal);
		Assert.DoesNotContain("_scan:", source, StringComparison.Ordinal);

		Assert.Equal("ab", Invoke(grammar, "ParseX", " /* c */ ab /**/ ").Value);
		Assert.Equal("ab", Invoke(grammar, "ParseX", "ab").Value);

		// An unterminated comment is not trivia: the scan gives the position back, and
		// what is left does not parse.
		Assert.False(Invoke(grammar, "ParseX", "ab /* ").Matched);
	}

	// ── A capture that can open before it closes ─────────────────────────

	/// <summary>
	/// A text capture in a rule that can reach itself keeps its start in the arena.
	/// </summary>
	/// <remarks>
	/// A variable is right for as long as nothing opens the same capture between the
	/// opening and the close. A rule that can reach itself does exactly that, and the half
	/// no variable can get right is the failed inner attempt: backtracking puts the arena
	/// back and nothing else, so the start left behind is a position the parse has already
	/// given up. The outer close then reads it and the span comes back inside out — which
	/// is an exception out of the materializer, not a parse that answers wrongly.
	/// </remarks>
	[Fact]
	public void A_capture_that_can_reopen_keeps_its_start_where_backtracking_can_reach_it()
	{
		var source = Emit("Start = text: ('a' & Start?)");

		Assert.Contains("ParserEntry.CaptureOpen, 0, p, call, atomic, repeat, lookahead, 0", source);
		Assert.DoesNotContain("capture0 = p;", source, StringComparison.Ordinal);
		Assert.DoesNotContain("var capture0 = 0;", source, StringComparison.Ordinal);
	}

	/// <summary>The same rule, not recursive: nothing can reopen it, and the variable stays.</summary>
	[Fact]
	public void A_capture_that_cannot_reopen_still_keeps_its_start_in_a_variable()
	{
		var source = Emit("Start = text: ('a' & 'b')");

		Assert.Contains("capture0 = p;", source);
		Assert.DoesNotContain("ParserEntry.CaptureOpen", source, StringComparison.Ordinal);
	}

	[Fact]
	public void A_repetition_reopens_it_too_where_its_body_has_a_way_back_in()
	{
		// The hazard is the body's door, and a repetition is the plainest way to reach it
		// twice: turn two runs the opening again before turn one is final. `Run+` has that
		// door; `'b'` alone does not, so `('a' & 'b')+` below still keeps its variable and
		// pays nothing — which is most captures.
		var reopens = Emit("Run = 'a'+\nStart : @string = t: Run{2} => @(t)");

		Assert.Contains("ParserEntry.CaptureOpen", reopens, StringComparison.Ordinal);
		Assert.DoesNotContain("capture0 = p;", reopens, StringComparison.Ordinal);

		Assert.DoesNotContain(
			"ParserEntry.CaptureOpen", Emit("Start : @string = (t: 'a' & 'b')+ => @(t)"),
			StringComparison.Ordinal);
	}

	/// <summary>And wherever else the close can be reached a second time.</summary>
	/// <remarks>
	/// A repetition is one way and not the only one. The parse reads the same rule again
	/// somewhere else, writes the variable there, and then a failure unwinds to a door
	/// inside the first reading and closes it with the second one's start. Found by
	/// `Math.Max(1, 2)` in the expression language, which threw out of the parser rather
	/// than answering — the capture being a dotted name, and the door the `*` inside it.
	/// </remarks>
	[Fact]
	public void And_wherever_a_second_reading_could_write_the_variable()
	{
		var source = Emit("Dotted = ['a'..'z']+ & ('.' & ['a'..'z']+)*\nStart = name: Dotted & '!'");

		Assert.Contains("ParserEntry.CaptureOpen", source, StringComparison.Ordinal);
		Assert.DoesNotContain("capture0 = p;", source, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("Run = ['0'..'9']+\nStart : @string = t: Run{2} => @(t)", "1234", "1234")]
	[InlineData("Start : @string = t: (['0'..'9']+){2} => @(t)", "1234", "1234")]
	public void And_the_start_it_reads_back_is_the_one_its_own_turn_wrote(
		string grammar, string input, string expected)
	{
		// Both answered "" before the opening went into the arena: turn two had set the
		// variable to where it began, its body failed, and the give-back door came back to
		// turn one's close — which recorded a span starting after it ended.
		Assert.Equal(expected, Run(grammar, input).Value);
	}

	[Theory]
	[InlineData("Start : @string = (t: ['0'..'9']+ & '-'){2} => @(t)", "12-34-", "1234")]
	[InlineData("Start : @string = (t: ['0'..'9']+ & '-')+ => @(t)", "12-34-56-", "123456")]
	[InlineData("D = ['0'..'9']\nStart : @string = (t: D+ & '-')+ => @(t)", "12-34-", "1234")]
	public void A_repeated_text_capture_is_the_turns_joined_and_not_the_span_they_lie_in(
		string grammar, string input, string expected)
	{
		// §10: repeated text is the text joined. The span from the first start to the last
		// end is that only where the turns are adjacent — and the generator still takes it
		// where they are, which is what the measurements are for.
		Assert.Equal(expected, Run(grammar, input).Value);
	}

	/// <summary>A fold keeps naming its own loop when a pass rebuilds it.</summary>
	/// <remarks>
	/// `E` forwards to `P`, so collapsing the call to it rebuilds the sequence holding it —
	/// and with it the repetition around it, which is the loop `P`'s fold named by
	/// reference. Left unhanded, the layout stopped recognizing that loop as the fold's:
	/// every capture in the tails came out a sequence, the fold's own operand went missing
	/// from the factory, and the C# the *consumer* compiles named a parameter that was not
	/// there. Found by `a[i]` in the expression language, where the index is an expression
	/// and an expression leads back into the postfix chain.
	/// </remarks>
	[Fact]
	public void A_capture_in_a_fold_stays_a_value_when_a_forwarder_below_it_collapses()
	{
		var source = Emit(
			"""
			C : @string = t: ['a'..'z']+ => @(t)
			E : @string = e: P => @(e)
			P : @string = t: P & '[' & m: E & ']' => @(t + m) | p: C => @(p)
			parse E
			""");

		Assert.Contains("static string New1_DotGram_P(string t, string m)", source, StringComparison.Ordinal);
		Assert.DoesNotContain("string[] m", source, StringComparison.Ordinal);
	}

	[Fact]
	public void And_the_parse_it_emits_reads_the_chain()
	{
		Assert.Equal(
			"abc",
			Run(
				"""
				C : @string = t: ['a'..'z']+ => @(t)
				Start : @string = e: P => @(e)
				P : @string = t: P & '[' & m: Start & ']' => @(t + m) | p: C => @(p)
				""",
				"a[b][c]").Value);
	}

	/// <summary>Two shapes of the same choice, and the same answer about where it failed.</summary>
	/// <remarks>
	/// A failed literal's position is a selector rather than a caret: `Fail:` keeps the
	/// furthest failure and reports that one's expectation. A run of literal alternatives
	/// used to report the start of the run and name all of them, where the same choice
	/// written one literal per rule named the one that got furthest — the same grammar,
	/// two qualities of message, decided by which shape the author happened to write. Where
	/// neither literal has begun, each form says the literals: a rule that is one literal is
	/// said by it (docs/syntax.md §7.5), and one that also reads a class is named; where a
	/// literal has begun, it is said where it stopped agreeing, as a lexeme that read something.
	/// </remarks>
	[Theory]
	[InlineData("abcdezz", 5L, "Expected \"abcdefx\".", null)]
	[InlineData("abqzzz",  3L, "Expected \"abqy\".", null)]
	[InlineData("abczzzz", 3L, "Expected \"abcdefx\".", null)]
	[InlineData("zbcdefx", 0L, "Expected \"abcdefx\" or \"abqy\".", null)]
	public void A_run_of_literals_fails_where_the_same_choice_of_rules_does(
		string input, long position, string message, string? ofRules)
	{
		foreach (var (grammar, said) in new[]
		{
			("Start = \"abcdefx\" | \"abqy\"", message),
			("A = \"abcdefx\"\nB = \"abqy\"\nStart = A | B", ofRules ?? message),
			("A = \"abcdefx\" | ['0'..'9']\nB = \"abqy\"\nStart = A | B", input == "zbcdefx" ? "Expected A or \"abqy\"." : message),
		})
		{
			var (_, _, error, at) = EmittedCode.Match(
				EmittedCode.Compile(Emit(grammar + "\nparse Start")), "Grammar", "TryParseStart", input);

			Assert.Equal(position, at);
			Assert.Equal(said, error);
		}
	}

	/// <summary>What a parse works out, handed over rather than kept in a static (§7.7).</summary>
	/// <remarks>
	/// Threaded to whatever names it and to nothing else, the way the supplied names of
	/// §8.2 are: a grammar that declares a context and never uses it is compiled exactly as
	/// one that declares none.
	/// </remarks>
	[Fact]
	public void A_declared_context_reaches_whatever_names_it()
	{
		var source = Emit(
			"""
			context : @Names
			Word = ['a'..'z']+
			Start : @string = n: Word & when @(context.Seen(n)) => @(context.Count + n)
			parse Start
			""");

		Assert.Contains("public static string ParseStart(string input, Names context)", source);
		Assert.Contains("Names context, ref Failure failure", source);
		Assert.Contains("RecognizeGuard0_DotGram(Names context, string n)", source);
		Assert.Contains("New_DotGram_Start(Names context, string n)", source);
	}

	[Fact]
	public void And_a_grammar_that_declares_none_is_untouched()
	{
		Assert.DoesNotContain(
			"context",
			Emit(
				"""
				Start : @string = t: ['a'..'z']+ => @(t)
				parse Start
				"""),
			StringComparison.Ordinal);
	}

	[Fact]
	public void And_one_that_declares_it_without_naming_it_is_too()
	{
		// The publication takes no argument nobody asked for.
		Assert.Contains(
			"public static string ParseStart(string input)",
			Emit(
				"""
				context : @Names
				Start : @string = t: ['a'..'z']+ => @(t)
				parse Start
				"""));
	}

	// ── §7.8, the marks a parse places over an extent ────────────────────────────

	[Fact]
	public void A_factory_that_names_the_marks_is_handed_them()
	{
		var source = Emit(
			"""
			state : @Overflow
			Value : @int = t: ['0'..'9']+ => @(Read(t, parserState))
			Start : @int = "checked" & '(' & v: Value with state @(Overflow.Checked) & ')' => @(v)
			parse Start
			""");

		Assert.Contains(
			"New_DotGram_Value(global::System.ReadOnlySpan<Overflow> parserState, string t)", source);
		Assert.Contains("ParserEntry.StateSet, 0, p,", source);
		Assert.Contains("ParserEntry.StateEnd, 0, p,", source);
	}

	[Fact]
	public void And_one_that_does_not_is_not()
	{
		// The same rule the supplied names of §8.2 and `context` follow: what a hook does
		// not name, it is not given.
		Assert.DoesNotContain(
			"parserState",
			Emit(
				"""
				state : @Overflow
				Value : @int = t: ['0'..'9']+ => @(int.Parse(t))
				Start : @int = 'c' & v: Value with state @(Overflow.Checked) => @(v)
				parse Start
				"""),
			StringComparison.Ordinal);
	}

	[Fact]
	public void And_a_grammar_that_places_none_carries_none_of_the_machinery()
	{
		Assert.DoesNotContain(
			"ParserEntry.StateSet",
			Emit(
				"""
				state : @Overflow
				Start : @int = t: ['0'..'9']+ => @(int.Parse(t))
				parse Start
				"""),
			StringComparison.Ordinal);
	}

	/// <summary>A room check cannot overflow, whatever the input's size.</summary>
	/// <remarks>
	/// `p + count > text.Length` is the obvious spelling and is wrong at the edge: a span
	/// may hold `int.MaxValue` characters, so a position near the end plus a literal's
	/// length wraps negative, the check passes, and an ordinary refusal to match becomes an
	/// exception out of a slice. Asked the other way round — `text.Length - p` against the
	/// count — it cannot overflow, because both sides are non-negative and the difference is
	/// between them. Pinned as a generated-code test rather than left to a comment: the
	/// input that would demonstrate it is four gigabytes.
	/// </remarks>
	[Fact]
	public void A_room_check_is_asked_so_that_it_cannot_overflow()
	{
		var source = Emit(
			"""
			Start = "https" | "http" | 'x'
			parse Start
			""");

		Assert.Contains("text.Length - p", source, StringComparison.Ordinal);
		Assert.DoesNotContain("p + 5 >", source, StringComparison.Ordinal);
		Assert.DoesNotContain("p + 5 <=", source, StringComparison.Ordinal);

		// One character keeps the unsigned form — either way up, whichever the site wants —
		// which is the comparison the indexer's own bounds check makes and the whole reason
		// it is written that way. Nothing about that changes here.
		Assert.Contains("(uint)p", source, StringComparison.Ordinal);
	}

	// ── Two contracts over one object (§7.7) ────────────────────────────────────

	/// <summary>
	/// Rules from different grammars see the caller's object through their own types, and
	/// the whole thing compiles.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The point of the design, and the reason it is ordinary subtyping rather than anything
	/// this notation invented: the included rule's guard takes `Names`, the including rule's
	/// factory takes `Outer`, the publication takes `Outer`, and the call from one to the
	/// other upcasts because `Outer` is a `Names`. Virtual dispatch works, and members added
	/// by `Outer` are invisible to the rule that was written against `Names` — which is what
	/// keeps including a grammar from changing what its already-written C# means.
	/// </para>
	/// <para>
	/// Compiled rather than only inspected: two signatures that disagree with their calls is
	/// exactly the failure this whole area has produced four times, and reading the text for
	/// the two types would not have caught any of them.
	/// </para>
	/// </remarks>
	[Fact]
	public void A_rule_sees_the_context_through_its_own_grammar_type()
	{
		var source = Emit(
			"""
			context : @Outer
			namespace Inner
			{
				context : @Names
				Word : @string = t: ['a'..'z']+ & when @(context.Seen(t)) => @(context.Say(t))
			}
			Start : @string = w: Inner.Word => @(context.Wrap(w))
			parse Start
			""");

		// The included rule, against the contract its own grammar named.
		Assert.Contains("Names context, string t", source, StringComparison.Ordinal);

		// The including rule, and the publication, against the effective type.
		Assert.Contains("New_DotGram_Start(Outer context, string w)", source, StringComparison.Ordinal);
		Assert.Contains("ParseStart(string input, Outer context)", source, StringComparison.Ordinal);

		// And the two really are different types, so the upcast is doing work.
		EmittedCode.Compile(
			"public class Names { public bool Seen(string s) => true; public string Say(string s) => s; }\n" +
			"public class Outer : Names { public string Wrap(string s) => s; }\n" + source,
			className: "Grammar");
	}

	[Fact]
	public void And_one_grammar_declaring_one_context_is_unchanged()
	{
		// Where nothing is included the contract and the effective type are the same, which
		// is every grammar written before this existed.
		Assert.Contains(
			"New_DotGram_Start(Names context, string t)",
			Emit(
				"""
				context : @Names
				Start : @string = t: ['a'..'z']+ => @(context.Say(t))
				parse Start
				"""),
			StringComparison.Ordinal);
	}

	// ── What an expression asks for, from its syntax (§8.2) ─────────────────────

	/// <summary>
	/// A supplied name inside a string literal is text, and asks for nothing.
	/// </summary>
	/// <remarks>
	/// It used to ask. `parserInput` found by substring set `UsesInput`, and
	/// `CanLowerValued` opens with `if (UsesInput || …) return false` — so quoting a name
	/// in a message decided which rendering the grammar got. The signature is the visible
	/// half; the rendering was the half nobody would have looked for.
	/// </remarks>
	[Fact]
	public void A_supplied_name_inside_a_literal_asks_for_nothing()
	{
		var source = Emit(
			"""
			Start : @string = t: ['a'..'z']+ => @(Log("parserInput") + t + "parserSpan")
			parse Start
			""");

		Assert.DoesNotContain("string parserInput", source, StringComparison.Ordinal);
		Assert.DoesNotContain("SourceSpan parserSpan", source, StringComparison.Ordinal);

		// And it still reaches the rendering a grammar of this shape should get, which is
		// the half the false positive was quietly taking away.
		Assert.Contains("out string value)", source, StringComparison.Ordinal);
	}

	/// <summary>And a member of that name is a member.</summary>
	/// <remarks>
	/// The other direction: the boundary test counted anything that is not a letter, digit
	/// or underscore as a boundary, so a dot before the name read as the start of one.
	/// </remarks>
	[Fact]
	public void And_a_member_of_that_name_is_not_the_name()
	{
		Assert.DoesNotContain(
			"Names context",
			Emit(
				"""
				context : @Names
				Start : @string = t: ['a'..'z']+ => @(Other.context + t)
				parse Start
				"""),
			StringComparison.Ordinal);
	}

	[Fact]
	public void And_the_name_written_as_itself_is_still_asked_for()
	{
		// The point of the exercise is precision, not silence.
		Assert.Contains(
			"Names context",
			Emit(
				"""
				context : @Names
				Start : @string = t: ['a'..'z']+ => @(context.Say(t))
				parse Start
				"""),
			StringComparison.Ordinal);
	}

	// ── A literal a later alternative continues ─────────────────────────────────

	[Fact]
	public void The_way_back_to_a_longer_alternative_re_reads_it_from_its_start()
	{
		var source = Emit("Start = QhttpQ | QhttpsQNparse Start".Replace("Q", "\"").Replace("N", "\n"));

		// The checkpoint class took this shape off the engine entirely: no arena entry,
		// no dispatch, a plain method. What the engine's form had here and this one does
		// not is the past-the-prefix resume — its way back was pushed after `"http"`
		// advanced and compared the fifth character alone, where the retry rewinds to
		// the site's start and compares `"https"` whole. That is a retry-path read of
		// four extra characters against a straight-line path that no longer rents a
		// parser; teaching `CompileLiterals` to chain into a retry label instead of an
		// arena entry would restore it, and is recorded as the follow-up.
		Assert.DoesNotContain("entries.Add(new ParserEntry(ParserEntry.Choice", source);
		Assert.Matches(@"p = way1;\s*alt1 = 2;", source);
		Assert.Contains("AsSpan(QhttpsQ)".Replace("Q", "\""), source, StringComparison.Ordinal);
	}

	// ── Position sharpening: the character that failed, not the operand's start ──

	[Fact]
	public void A_terminal_failure_advances_p_to_the_character_that_did_not_fit()
	{
		var source = Emit("""Start = "abcd" """);

		// The literal is one comparison, so where it went wrong is worked out afterwards,
		// inside the branch that comparison already failed. The first character needs no
		// adjustment — p is already there — and the last needs no test: if every earlier
		// one matched and the whole did not, it is the one.
		Assert.Contains(
			"if (!global::System.MemoryExtensions.SequenceEqual(" +
			"text.Slice(p, 4), global::System.MemoryExtensions.AsSpan(\"abcd\")))",
			source, StringComparison.Ordinal);

		Assert.Matches(@"if \(text\[p\] == 'a'\)", source);
		Assert.Matches(@"if \(text\[p \+ 1\] != 'b'\)\s*p \+= 1;", source);
		Assert.Matches(@"else if \(text\[p \+ 2\] != 'c'\)\s*p \+= 2;", source);
		Assert.Matches(@"else\s*p \+= 3;", source);
	}

	/// <summary>
	/// Two published rules that can each reach the other share one machine, entered at two
	/// states, rather than each getting a machine that compiles the same grammar.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The same rule published twice has always shared one. This is the other case, and it
	/// arrived with the expression layer of standard SQL: `<search condition>` reaches
	/// `<value expression>` through its predicates and `<value expression>` reaches back
	/// through `CASE`, so publishing both — which a SQL parser wants, since a caller has
	/// either a condition or an expression in hand — wrote the whole grammar twice. 119,722
	/// lines against 60,317.
	/// </para>
	/// <para>
	/// Mutual reachability is the condition and not one-way: a machine is compiled over what
	/// its root reaches, and only where each reaches the other are those two sets the same.
	/// </para>
	/// </remarks>
	[Fact]
	public void Two_publications_that_reach_each_other_share_one_machine()
	{
		var source = Emit("""
			Condition = Value & '=' & Value | '(' & Condition & ')'
			Value     = ['0'..'9']+ | "if" & Condition
			parse Condition
			parse Value
			""");

		// One machine is one untagged recognizer; two would be tagged with their rules.
		Assert.Contains("int Recognize_DotGram(", source, StringComparison.Ordinal);
		Assert.DoesNotContain("Recognize_DotGram_Condition(", source, StringComparison.Ordinal);
		Assert.DoesNotContain("RecognizeValue_DotGram(", source, StringComparison.Ordinal);

		// And both are still entry points of their own.
		Assert.Contains("ParseCondition", source, StringComparison.Ordinal);
		Assert.Contains("ParseValue", source, StringComparison.Ordinal);
	}

	/// <summary>And two that cannot still get a machine each.</summary>
	/// <remarks>
	/// `Left` reaches nothing of `Right` and neither reaches the other, so one machine over
	/// either would compile a grammar the other's entry state is not in. The tagged pair is
	/// what that has always produced and what it must go on producing. Each captures, so that
	/// neither is lowered to a method named by its publication: a machine's tag is in the names
	/// of its recognizer, and the sets that used to carry it too are the class's now.
	/// </remarks>
	[Fact]
	public void Two_publications_that_do_not_reach_each_other_get_one_each()
	{
		var source = Emit("""
			Left  = x: 'a'+
			Right = y: 'b'+
			parse Left
			parse Right
			""");

		Assert.Contains("Recognize_DotGram_Left", source, StringComparison.Ordinal);
		Assert.Contains("Recognize_DotGram_Right", source, StringComparison.Ordinal);
	}

	/// <summary>A publication of a rule named what the file calls one of its own machines.</summary>
	/// <remarks>
	/// A machine's tag names everything it writes, and the second read of a terminal's value is
	/// tagged `_Value`. A grammar publishing a rule called `Value` in a machine of its own wrote
	/// every name of that machine twice, and the file did not compile.
	/// </remarks>
	[Fact]
	public void A_rule_named_value_is_published_beside_the_second_read()
	{
		var result = GramCompiler.Compile(
			"""
			using Lexical;

			trivia = { ' '* }

			namespace Lexical
			{
				trivia = none

				Num : @int = t: ['0'..'9']+ => @(int.Parse(t))
			}

			Value : @int = n: Num => @(n + 1)
			Other : @int = n: Num => @(n * 2)
			parse Value
			parse Other
			""",
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = true });

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var parser = EmittedCode.Compile(Assert.Single(result.Sources).Text);

		Assert.Equal(13, EmittedCode.Match(parser, "Grammar", "TryParseValue", "12").Value);
		Assert.Equal(24, EmittedCode.Match(parser, "Grammar", "TryParseOther", "12").Value);
	}

	const string Nested = """
		Outer = '[' & Inner & ']' | Inner
		Inner = ['0'..'9']+ | '(' & Inner & ')'
		parse Outer
		parse Inner
		""";

	/// <summary>A published rule another publication reaches is read by that one's machine.</summary>
	/// <remarks>
	/// One way only: `Outer` reaches `Inner` and not the other way round. The machine built
	/// over `Outer` holds every rule `Inner` does, so a second machine over `Inner` was a
	/// second copy of it — which is what `ParseHole` beside `ParseLambda` cost the expression
	/// language, a fifth of each file.
	/// </remarks>
	[Fact]
	public void A_publication_another_reaches_is_entered_in_its_machine()
	{
		var source = Emit(Nested);

		Assert.Contains("Recognize_DotGram_Outer(", source, StringComparison.Ordinal);
		Assert.DoesNotContain("Recognize_DotGram_Inner(", source, StringComparison.Ordinal);

		Assert.True(Invoke(Nested, "ParseOuter", "[(2)]").Matched);
		Assert.True(Invoke(Nested, "ParseInner", "((1))").Matched);
		Assert.False(Invoke(Nested, "ParseInner", "[1]").Matched);
	}

	/// <summary>A directive says who may call what it makes, and every method it makes is declared so.</summary>
	/// <remarks>
	/// Every one and not the principal pair: the overloads taking a position and a window are
	/// the same entry, and one left public beside a private pair is what the modifier is for.
	/// </remarks>
	[Fact]
	public void A_directive_declares_its_methods_as_it_says()
	{
		var parser = EmittedCode.Compile(Emit("""
			Outer = '[' & Inner & ']' | Inner
			Inner = ['0'..'9']+ | '(' & Inner & ')'
			internal parse Outer
			private parse Inner
			find Inner as AllInner
			"""));

		const BindingFlags Everything = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

		var methods = parser.GetType("Grammar")!.GetMethods(Everything);

		MethodInfo[] Named(params string[] names)
		{
			return [.. methods.Where(method => names.Contains(method.Name))];
		}

		var outer = Named("ParseOuter", "TryParseOuter");
		var inner = Named("ParseInner", "TryParseInner");

		Assert.True(outer.Length >= 3, "the whole form, a position and a window");
		Assert.True(inner.Length >= 3, "the whole form, a position and a window");
		Assert.All(outer, method => Assert.True(method.IsAssembly, method.ToString()));
		Assert.All(inner, method => Assert.True(method.IsPrivate, method.ToString()));
		Assert.All(Named("AllInner"), method => Assert.True(method.IsPublic, method.ToString()));
	}

	const string NestedNames = """
		using Lexical;

		trivia = { ' '* }

		namespace Lexical
		{
			trivia = none

			Name = ['a'..'z']+
		}

		Outer = '[' & Inner & ']' | Inner
		Inner = Name | '(' & Inner & ')'
		parse Outer
		""";

	/// <summary>And read by the same methods, where the machine is read by methods.</summary>
	[Fact]
	public void A_publication_another_reaches_is_read_by_its_methods()
	{
		var source = EmitSplit(NestedNames + "\nparse Inner\n");

		Assert.Contains("ref struct Reader_DotGram_Outer", source, StringComparison.Ordinal);
		Assert.DoesNotContain("ref struct Reader_DotGram_Inner", source, StringComparison.Ordinal);

		var parser = EmittedCode.Compile(source);

		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseOuter", "[ (ab) ]").IsSuccess);
		Assert.True(EmittedCode.Match(parser, "Grammar", "TryParseInner", "((ab))").IsSuccess);
		Assert.False(EmittedCode.Match(parser, "Grammar", "TryParseInner", "[ab]").IsSuccess);
	}

	/// <summary>But not where joining would change how either is read.</summary>
	/// <remarks>
	/// A `find` runs on the engine and `Outer` is read by methods: one machine for both would
	/// put `Outer` on the engine too, which is slower and, over kinds, a different reading (§4).
	/// </remarks>
	[Fact]
	public void A_find_another_reaches_keeps_its_own_machine()
	{
		var result = GramCompiler.Compile(
			NestedNames + "\nfind Inner\n",
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = true });

		var source = Assert.Single(result.Sources).Text;

		Assert.Contains("ref struct Reader_DotGram_Outer", source, StringComparison.Ordinal);
		Assert.Contains("Recognize_DotGram_Inner(", source, StringComparison.Ordinal);
	}

	/// <summary>A list of keywords is entered through a switch on the first character.</summary>
	/// <remarks>
	/// The alternatives do not have to be told apart by one character — <c>and</c> and
	/// <c>all</c> are not — only the groups do, and a keyword list is a partition by first
	/// letter whether or not any two words share one.
	/// </remarks>
	[Fact]
	public void A_keyword_list_is_entered_through_a_switch()
	{
		var source = Emit("""Start = "and" | "all" | "between" | "case" | "cast" | "default"    """);

		Assert.Contains("switch (c)", source, StringComparison.Ordinal);
		Assert.Contains("case 'a':", source, StringComparison.Ordinal);
		Assert.Contains("case 'b':", source, StringComparison.Ordinal);
		Assert.Contains("case 'c':", source, StringComparison.Ordinal);
		Assert.Contains("case 'd':", source, StringComparison.Ordinal);
	}

	/// <summary>
	/// A case-insensitive one switches on both cases, and on nothing else.
	/// </summary>
	/// <remarks>
	/// <para>
	/// U+017F LATIN SMALL LETTER LONG S upper-cases to <c>S</c>, and it used to be in the
	/// switch for that; an ASCII letter folds only within ASCII (docs/syntax.md), so it is not
	/// in the first set and the switch leaves it to the default.
	/// </para>
	/// <para>
	/// The recursion is there to get the engine rendering. A choice of case-insensitive
	/// literals with nothing around it is one the checkpoint class takes first — a way back
	/// three locals hold, cheaper than anything dispatch could put in its place — and that
	/// class is admitted only where failure routes through <c>Fail:</c>, which the lowered
	/// rendering has and the engine does not.
	/// </para>
	/// </remarks>
	[Fact]
	public void A_case_insensitive_keyword_list_switches_on_every_folding()
	{
		var source = Emit("""
			Word  = "select"i | "some"i | "and"i | "between"i | "case"i
			Start = Word | '(' & Start & ')'
			parse Start
			""");

		Assert.Contains("case 'S': case 's':", source, StringComparison.Ordinal);
		Assert.DoesNotContain("\\u017F", source, StringComparison.Ordinal);
	}

	/// <summary>
	/// And inside a group nothing tests the character the switch already tested.
	/// </summary>
	/// <remarks>
	/// The saving is both halves of what the chain used to ask per alternative: that there
	/// is a character at all, and that it is this alternative's. Neither survives, because
	/// the switch made both and is the only way in.
	/// </remarks>
	[Fact]
	public void A_dispatched_group_tests_its_first_character_no_further()
	{
		var source = Emit("""
			Word  = "select"i | "some"i | "and"i | "between"i | "case"i
			Start = Word | '(' & Start & ')'
			parse Start
			""");

		// Followed from the switch's own `S` arm to the state it names, because the states
		// are laid out by number and the other groups sit in between.
		var arm   = source.IndexOf("case 'S': case 's':", StringComparison.Ordinal);
		var jump  = source.IndexOf("goto ", arm, StringComparison.Ordinal) + "goto ".Length;
		var label = source[jump..source.IndexOf(';', jump)];
		var head  = source.IndexOf(label + ":", StringComparison.Ordinal);

		Assert.True(arm >= 0 && head > 0);

		// From there to the word itself nothing asks again. The literal's own length check
		// stays — that is about what follows the first character, which nothing has proven.
		var group = source[head..source.IndexOf(" is var folded", head, StringComparison.Ordinal)];

		Assert.DoesNotContain("(uint)p", group, StringComparison.Ordinal);
		Assert.DoesNotContain("ToUpperInvariant", group, StringComparison.Ordinal);
	}

	/// <summary>Too few groups and the chain stands: it is already about that short.</summary>
	/// <remarks>
	/// A chain does not test the alternatives one by one but the groups one by one, since a
	/// failed character test jumps past everything that begins the same way. Three groups
	/// are three tests, and a switch is not obviously fewer instructions than that.
	/// </remarks>
	[Fact]
	public void Three_groups_are_not_worth_a_switch()
	{
		var source = Emit("""Start = "and" | "all" | "between" | "case" | "cast"    """);

		Assert.DoesNotContain("switch (c)", source, StringComparison.Ordinal);
	}

	/// <summary>
	/// Sets that overlap without being equal are cut where they overlap.
	/// </summary>
	/// <remarks>
	/// A character in two sets would have to pick one group, and either pick skips an
	/// alternative that could have matched — so it picks neither, and is a group of the
	/// two: <c>b</c> and <c>c</c> begin both of the first alternatives, and a switch on
	/// them tries those two in written order; <c>a</c> begins only the first, <c>d</c>
	/// only the second. Six groups where the sets had five, and a switch where there
	/// used to be a chain.
	/// </remarks>
	[Fact]
	public void Overlapping_groups_are_cut_where_they_overlap()
	{
		var source = Emit("""
			Start = ['a'..'c'] & "nd" | ['b'..'d'] & "ll" | "either" | "for" | "given"
			""");

		Assert.Contains("switch (c)", source, StringComparison.Ordinal);
		Assert.Contains("case 'b': case 'c': ", source, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("and", true)]
	[InlineData("bnd", true)]
	[InlineData("cll", true)]
	[InlineData("dll", true)]
	[InlineData("all", false)]
	[InlineData("dnd", false)]
	[InlineData("either", true)]
	public void A_character_in_two_sets_tries_both_alternatives_in_order(string input, bool matches)
	{
		var (matched, _) = Run("""
			Start = ['a'..'c'] & "nd" | ['b'..'d'] & "ll" | "either" | "for" | "given"
			""", input);

		Assert.Equal(matches, matched);
	}

	/// <summary>
	/// Written order is kept inside a group, which is the whole of what has to be preserved.
	/// </summary>
	/// <remarks>
	/// Between groups order cannot matter — one character decides which group, and no
	/// alternative outside it could have matched. Inside one it matters as much as it ever
	/// did: <c>in</c> written before <c>int</c> takes the input <c>int</c> as <c>in</c> and
	/// leaves <c>t</c>, and the way back to <c>int</c> has to still be there for the <c>&amp;
	/// end</c> to find.
	/// </remarks>
	[Theory]
	[InlineData("in",  true)]
	[InlineData("int", true)]
	[InlineData("is",  true)]
	[InlineData("on",  true)]
	[InlineData("or",  true)]
	[InlineData("to",  true)]
	[InlineData("i",   false)]
	[InlineData("ins", false)]
	public void A_dispatched_choice_keeps_the_order_inside_a_group(string input, bool matches)
	{
		// A publication reads the whole input, so nothing has to be written to say so.
		var (matched, _) = Run("""Start = "in" | "int" | "is" | "on" | "or" | "to" | "up" """, input);

		Assert.Equal(matches, matched);
	}

	/// <summary>
	/// A member kept in a <c>T?</c> local, because not every alternative has it, is handed to a
	/// parameter of <c>T</c> with a cast only where <c>T?</c> is a <c>Nullable&lt;T&gt;</c>: a
	/// struct, or a type no host vouched for. A string and a class the host knows go as
	/// <c>local!</c> alone — the cast was written for every type, and on a class it was redundant.
	/// </summary>
	/// <remarks>
	/// Read as text rather than compiled: the class is the host's, and the two readings differ
	/// only in whether the host answered for it.
	/// </remarks>
	[Fact]
	public void An_optional_member_is_cast_only_where_its_nullable_form_is_a_struct()
	{
		const string grammar =
			"Start : @string = a: Name & '=' & n: Size & '+' & w: Word => @(a + n + w)\n" +
			"                | a: Name => @(a)\n" +
			"Name : @string = t: ['a'..'z']+ => @(t)\n" +
			"Size : @int    = t: ['0'..'9']+ => @(int.Parse(t))\n" +
			"Word : @Node   = t: ['a'..'z']+ => @(new Node(t))\n" +
			"parse Start\n";

		var vouched = Emitted(grammar, new ClassVouchingResolver("Node"));
		var unknown = Emitted(grammar, PermissiveSymbolResolver.Instance);

		foreach (var source in new[] { vouched, unknown })
		{
			Assert.Contains("(int)r", source, StringComparison.Ordinal);
			Assert.DoesNotContain("(string)r", source, StringComparison.Ordinal);
		}

		Assert.DoesNotContain("(Node)r", vouched, StringComparison.Ordinal);
		Assert.Contains("(Node)r", unknown, StringComparison.Ordinal);

		static string Emitted(string grammar, ISymbolResolver resolver)
		{
			var result = GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName      = "Grammar",
				CSharpScanner  = RoslynCSharpScanner.Instance,
				SymbolResolver = resolver,
				Carrier        = CarrierKind.Immediate,
			});

			Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Severity == GramSeverity.Error);

			return Assert.Single(result.Sources).Text;
		}
	}

	/// <summary>Accepts every name, as the permissive resolver does, and vouches for the named types as classes.</summary>
	sealed class ClassVouchingResolver(params string[] classes) : ISymbolResolver
	{
		public bool TypeExists(string qualifiedName)
		{
			return true;
		}

		public bool IsAssignable(string from, string to)
		{
			return true;
		}

		public bool TryResolveConstructors(string qualifiedName, out IReadOnlyList<IReadOnlyList<MethodParameter>> constructors)
		{
			constructors = [];

			return false;
		}

		public bool TryResolveSettableProperties(string qualifiedName, out IReadOnlyList<ObjectMember> properties)
		{
			properties = [];

			return false;
		}

		public ExternalValueResolution TryResolveExternalValue(string methodName, string? against, out string? valueType)
		{
			valueType = null;

			return ExternalValueResolution.NotFound;
		}

		public ExternalMethodResolution ResolveExternalMethod(string methodName, ExternalMethodRole role)
		{
			return ExternalMethodResolution.Found;
		}

		public bool Rewinds(string qualifiedName)
		{
			return false;
		}

		public bool IsReferenceType(string qualifiedName)
		{
			return Array.IndexOf(classes, qualifiedName) >= 0;
		}

		public bool IsNullable(string qualifiedName)
		{
			return false;
		}
	}

	/// <summary>
	/// The methods the emitter writes are each measured as their own for the warning about a method
	/// the JIT will not optimize: a header it did not know was a body counted into the method before
	/// it, which the warning then named.
	/// </summary>
	[Theory]
	[InlineData("\tstatic Tokens_DotGram Tokenize_DotGram(Tokens_DotGram tokens, string input, int from, int to, bool through)", "Tokenize_DotGram")]
	[InlineData("\tstatic string[] ExpectedDecoded_DotGram(int id)", "ExpectedDecoded_DotGram")]
	public void Every_method_the_emitter_writes_is_measured_as_its_own(string line, string name)
	{
		var header = typeof(DotGram.Grammar.Emit.CSharpEmitter).GetMethod("MethodHeader", BindingFlags.NonPublic | BindingFlags.Static)!;

		Assert.Equal(name, header.Invoke(null, [line, 0, line.Length]));
	}
}
