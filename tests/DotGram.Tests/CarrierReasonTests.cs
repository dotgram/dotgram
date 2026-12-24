using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Plan;
using DotGram.Language;

using Microsoft.CodeAnalysis;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// What a grammar left to choose is told about the carrier it gets: the immediate one wherever
/// that carrier does not refuse a machine, with a warning (GRAM5016) where the carrier changes
/// what the grammar answers or what a refusal costs, and information (GRAM5012) where the tape
/// would only hold constructions back.
/// </summary>
/// <remarks>
/// <para>
/// The warning has two reasons. Constructions and the hooks that run during recognition — a
/// <c>when</c>, a <c>switch</c> selector, an external recognizer handed the context — that share
/// <c>context</c>, where a reading may not stand: carried immediately a construction runs as its
/// alternative is read, interleaved with those hooks, and on the tape after the parse has
/// accepted, so either can see what the other wrote at a different time, and what is accepted or
/// the value built can differ. Each fixture asserts the difference as well as the warning, so that
/// the warning's claim is held to the parsers rather than merely printed. The other is a loop that
/// rebuilds what it read each time a turn is given back, which the reader does not defer in a
/// grammar with a context or a recovery, or for a rule whose own guard asks for its value so far.
/// </para>
/// <para>
/// A carrier the author named is told none of it, and a machine the immediate carrier refuses is
/// on the tape under the default, which is information (GRAM5024); asked for by name, the refusal is a
/// warning (GRAM5007).
/// </para>
/// </remarks>
public sealed class CarrierReasonTests
{
	// ── Constructions and hooks sharing the context ──────────────────────────

	/// <summary>
	/// A construction that reads the context before a guard that writes it: carried immediately the
	/// construction runs as <c>Value</c> is read, before the guard, and sees nothing written yet; on
	/// the tape it runs after the parse has accepted, after the guard.
	/// </summary>
	/// <remarks>
	/// Both alternatives go on with <c>'!'</c>, so the way into the choice after <c>Value</c> is written
	/// and <c>Value</c> is read for a derivation that may not stand, which is what the warning looks for
	/// today. Where the second alternative reads nothing more, the choice is settled
	/// (<c>WriteProofs.NullableLast</c>) and the warning is lost though the values still differ: the test
	/// after this one.
	/// </remarks>
	[Fact]
	public void A_construction_reading_what_a_guard_writes_later_warns_and_builds_another_value()
	{
		var host = Hosted(
			"""
			context : @Ctx
			Start : @int = v: Value & when @((context.N = 1) == 1) & '!' => @(v)
			             | v: Value & "!!" => @(v)
			Value : @int = 'a'+ => @(context.N)
			parse Start
			""");

		Warned(host.Told, "Value");

		Assert.Equal("1", Answer(host.Tape, "aa!"));
		Assert.Equal("0", Answer(host.Auto, "aa!"));
	}

	/// <summary>
	/// The same construction and guard where the second alternative reads nothing more: a known gap,
	/// held as it stands. The choice after <c>Value</c> is settled (<c>WriteProofs.NullableLast</c>), so no
	/// derivation of <c>Value</c> may fail to stand and GRAM5016 is not said, yet the two carriers still
	/// build different values, on the text the first alternative accepts and on the one the second does.
	/// </summary>
	/// <remarks>
	/// Not what the warning is meant to do: the order of a construction and a guard that share the context
	/// differs between the carriers whether or not a derivation is given up. When the warning is asked of
	/// that order rather than of a way back, this test fails and is turned into the one above.
	/// </remarks>
	[Fact]
	public void A_construction_reading_what_a_guard_writes_later_in_a_settled_choice_builds_another_value_unwarned()
	{
		var host = Hosted(
			"""
			context : @Ctx
			Start : @int = v: Value & when @((context.N = 1) == 1) & '!' => @(v)
			             | v: Value => @(v)
			Value : @int = 'a'+ => @(context.N)
			parse Start
			""");

		Assert.Equal(["GRAM5013"], host.Told.Select(static one => one.Id));

		Assert.Equal("1", Answer(host.Tape, "aa!"));
		Assert.Equal("0", Answer(host.Auto, "aa!"));
		Assert.Equal("1", Answer(host.Tape, "aa"));
		Assert.Equal("0", Answer(host.Auto, "aa"));
	}

	/// <summary>
	/// A construction that writes the context before an external recognizer that reads it: carried
	/// immediately the recognizer sees what the construction wrote, and reads what the tape refuses.
	/// </summary>
	[Fact]
	public void A_construction_writing_what_a_recognizer_reads_warns_and_accepts_another_text()
	{
		var host = Hosted(
			"""
			context : @Ctx
			Start : @string = v: Value & t: Tail => @(t)
			Tail  : @string = @Bang & eof => @("bang") | eof => @("plain")
			Value : @int = 'a'+ => @(context.N = 1)
			parse Start
			""",
			"static bool Bang(ParserInput<char> input, ref int pos, Ctx context) " +
			"{ if (context.N != 1 || !input.Peek(pos, out var c) || c != '!') return false; pos++; return true; }");

		Warned(host.Told, "Value");

		Assert.Equal("<refused>", Answer(host.Tape, "a!"));
		Assert.Equal("bang",      Answer(host.Auto, "a!"));
		Assert.Equal("plain",     Answer(host.Tape, "a"));
		Assert.Equal("plain",     Answer(host.Auto, "a"));
	}

	/// <summary>The same with a <c>switch</c> whose selector reads the context: each carrier reads a text the other refuses.</summary>
	[Fact]
	public void A_construction_writing_what_a_selector_reads_warns_and_accepts_another_text()
	{
		var host = Hosted(
			"""
			context : @Ctx
			Start : @string = v: Value & switch @(context.N) { case 1: '!' default: '?' } & eof => @("x")
			                | v: Value & '#' => @("y")
			Value : @int = 'a'+ => @(context.N = 1)
			parse Start
			""");

		Warned(host.Told, "Value");

		Assert.Equal("<refused>", Answer(host.Tape, "a!"));
		Assert.Equal("x",         Answer(host.Auto, "a!"));
		Assert.Equal("x",         Answer(host.Tape, "a?"));
		Assert.Equal("<refused>", Answer(host.Auto, "a?"));
	}

	// ── Lists rebuilt on every turn given back ───────────────────────────────

	/// <summary>
	/// A list whose last turn is given back, so that a refused input rebuilds it once a turn: the
	/// reader defers that rebuilding in a plain grammar, and does not where the grammar has a context
	/// or a recovery, or where a rule's own guard asks for its value so far.
	/// </summary>
	const string Listed =
		"""
		trivia = none
		Ows  = [' ']*
		Item : @string = t: ['a'..'z']+ => @(t)
		Rest : @string = Ows & ',' & Ows & i: Item => @(i)
		List : @string = first: Item & rest: Rest* & Ows => @(first + string.Concat(rest))
		Pair : @string = l: List & ',' & Ows & 'z' & '!' => @(l)
		parse Pair

		""";

	const string SelfAsking =
		"""
		trivia = none
		Ows = [' ']*
		Start : @string = f: Fold & Ows & ';' => @(f)
		Fold : @string = l: Fold & Ows & ',' & Ows & when @(l.Length > 0) & d: Digit => @(l + d) | d: Digit => @(d)
		Digit : @string = t: ['0'..'9'] => @(t)
		parse Start
		""";

	[Theory]
	[InlineData("a context",  "context : @object\n" + Listed,                                                              "the grammar has a context")]
	[InlineData("a recovery", Listed + "Row : @string = 'R' & t: ['a'..'z']+ & ';' => @(t)\nRows : @string = rows: Row* recover ';' => @(\"!\") & eof => @(string.Join(\",\", rows))\nparse Rows\n", "the grammar has a recovery")]
	[InlineData("its guard",  SelfAsking,                                                                                   "a rule's own guard asks for its value so far")]
	public void A_list_rebuilt_on_every_turn_given_back_warns(string where, string grammar, string because)
	{
		var said = Assert.Single(Told(grammar), static one => one.Id == GramCompiler.CarrierCaution);

		Assert.True(said.Severity == GramSeverity.Warning, where);
		Assert.Contains("quadratic in its length", said.Message, StringComparison.Ordinal);
		Assert.Contains(because,                   said.Message, StringComparison.Ordinal);

		// A trace build decides the same of every loop, though it defers none.
		Assert.Equal(
			Told(grammar).Select(static one => one.Id + one.Message),
			Told(grammar, trace: true).Select(static one => one.Id + one.Message));
	}

	/// <summary>
	/// What the warning says of constructions and hooks sharing the context: what each carrier does, and
	/// neither called the safer, since each reads its own way; "safer" and "keep it deferred" are said of
	/// what a refused input costs only.
	/// </summary>
	[Fact]
	public void The_warning_names_what_each_carrier_does_with_a_shared_context()
	{
		const string shared =
			"""
			context : @object
			Tag : @int = t: ['0'..'9']+ => @(context.GetHashCode() + t.Length)
			Start : @string = n: Tag & '=' & when @(context != null) & 'a' => @("a") | n: Tag & '=' & 'b' => @("b")
			parse Start
			""";

		var said = Assert.Single(Told(shared), static one => one.Id == GramCompiler.CarrierCaution);

		Assert.Equal(
			"This grammar is carried as Immediate, and the carrier changes what it answers and what a refused input costs: " +
			"what this grammar accepts, and the values it builds, depend on the order in which the constructions of Tag and " +
			"its `when`/`switch`/recognizers that use `context` run, which share it: carried immediately, a construction runs " +
			"as it is read, also for a reading the parse then gives up, and a hook after it sees what it wrote; carried " +
			"deferred, every construction runs once the parse is accepted, and no hook sees what any of them wrote; a refused " +
			"input can allocate memory quadratic in its length: what Start read is built again each time a way back is taken, " +
			"a list once a turn given back (the grammar has a context); for untrusted input keep it deferred. Set " +
			"Carrier = GramCarrier.Deferred to hold constructions until a parse is accepted, or Carrier = GramCarrier.Immediate " +
			"once you have checked; a carrier named explicitly silences this, and every reason found later.",
			said.Message);

		var rebuilt = Assert.Single(Told("context : @object\n" + Listed), static one => one.Id == GramCompiler.CarrierCaution);

		Assert.StartsWith("This grammar is carried as Immediate, and the carrier changes what a refused input costs: ", rebuilt.Message, StringComparison.Ordinal);
		Assert.Contains("for untrusted input keep it deferred", rebuilt.Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// A machine on the engine whose constructions are built in order, but which left the methods for a reason of its
	/// own, is told that reason, as any other is: a recovery once for the grammar, not a rule the generator wrote for a
	/// yield beside it, and with the methods not asked for, that the option keeps it off them.
	/// </summary>
	[Fact]
	public void An_ordered_machine_off_the_methods_for_its_own_reason_is_told_that_reason()
	{
		const string grammar =
			"""
			context : @object
			Sep = ';'
			Tag : @int = t: ['0'..'9']+ => @(context.GetHashCode() + t.Length)
			Field : @string = n: Tag & '=' & when @(context != null) & ['a'..'z']+ & Sep => @("f")
			Fields : @string[] = Field* recover Sep
			parse Fields as ParseFields
			parse Fields as ReadFields yield : @string
			""";

		var refused = Assert.Single(Told(grammar, CarrierKind.Immediate), static one => one.Id == GramCompiler.CarrierRefused);

		Assert.DoesNotContain("_YieldStep", refused.Message, StringComparison.Ordinal);

		const string order =
			"The engine builds the constructions that use `context` ahead of a hook that reads it as they are read, as the " +
			"methods would, and the rest after the parse is accepted.";

		Assert.Equal($"This grammar is read by the engine rather than by methods: it recovers. {order}", refused.Message);

		const string single =
			"""
			context : @object
			Tag : @int = t: ['0'..'9']+ => @(context.GetHashCode() + t.Length)
			Start : @string = n: Tag & '=' & when @(context != null) & 'a' => @("a") | n: Tag & '=' & 'b' => @("b")
			parse Start
			""";

		var off = Assert.Single(Told(single, CarrierKind.Immediate, direct: false), static one => one.Id == GramCompiler.CarrierRefused);

		Assert.Equal($"This grammar is read by the engine rather than by methods: methods are not asked for (Direct = false). {order}", off.Message);
	}

	/// <summary>The plain list defers, buffered input included, and is told only what the tape would hold back.</summary>
	[Fact]
	public void A_plain_list_defers_and_is_not_warned_of()
	{
		foreach (var buffered in new[] { false, true })
		{
			var told = Told(Listed, buffered: buffered);

			Assert.DoesNotContain(told, static one => one.Id == GramCompiler.CarrierCaution);
			Assert.Contains(told, static one => one.Id == GramCompiler.CarrierChosen && one.Severity == GramSeverity.Info);
		}
	}

	// ── What a named carrier and a refused machine are told ──────────────────

	/// <summary>
	/// A grammar the generator lets interleave on purpose — a construction recording into the context
	/// what the guard after it checks, read only where the reading stands — is told nothing: the
	/// warning is for what the tape would hold back, and here it holds nothing back.
	/// </summary>
	[Fact]
	public void A_context_shared_where_every_reading_stands_is_silent()
	{
		var told = Told(
			"""
			context : @object
			Start : @string = v: Value & when @(context != null) & '!' => @(v)
			Value : @string = t: 'a' => @(context.ToString() + t)
			parse Start
			""");

		Assert.DoesNotContain(told, static one => one.Id is GramCompiler.CarrierCaution or GramCompiler.CarrierChosen);
	}

	/// <summary>An explicit carrier, either of them, is told no reason at all.</summary>
	[Fact]
	public void A_carrier_named_is_told_no_reason()
	{
		foreach (var carrier in new[] { CarrierKind.Immediate, CarrierKind.Deferred })
		{
			Assert.DoesNotContain(
				Told("context : @object\n" + Listed, carrier),
				static one => one.Id is GramCompiler.CarrierCaution or GramCompiler.CarrierChosen);
			Assert.DoesNotContain(
				Told(SelfAsking, carrier),
				static one => one.Id is GramCompiler.CarrierCaution or GramCompiler.CarrierChosen);
		}
	}

	/// <summary>
	/// A machine whose methods the immediate carrier refuses, whose constructions and guard share the
	/// context: on the tape the guard would read the context before the constructions ahead of it had
	/// run, so it is read by the engine, which runs them where they are read. Under the default that is
	/// information naming why; named, a warning; the tape named keeps the methods.
	/// </summary>
	[Fact]
	public void A_refused_machine_sharing_the_context_is_read_by_the_engine()
	{
		const string grammar =
			"""
			context : @object
			X : @string = t: ['a'..'z'] => @(t + context.ToString())
			S : @string = a: X* & ';' & b: X* & when @(context != null) & eof => @(string.Concat(a) + "|" + string.Concat(b))
			            | c: X* & '?' => @(string.Concat(c))
			parse S
			""";

		Assert.DoesNotContain(
			Told(grammar),
			static one => one.Id is GramCompiler.CarrierCaution or GramCompiler.CarrierChosen or GramCompiler.CarrierRefused);

		const string cause =
			"'S' cannot be read by methods because the immediate carrier refuses it ('S' gathers two members onto one stack " +
			"(string)), and the tape that would carry it instead builds every construction after the parse is accepted, so a " +
			"hook that reads `context` would not see what the constructions ahead of it wrote";
		const string order =
			"The engine builds the constructions that use `context` ahead of a hook that reads it as they are read, as the " +
			"methods would, and the rest after the parse is accepted.";

		var fallback = Assert.Single(Told(grammar), static one => one.Id == GramCompiler.CarrierFallback);

		Assert.Equal(GramSeverity.Info, fallback.Severity);
		Assert.Equal(
			$"ParseS [whole] is read by the engine rather than by methods, the default being Immediate: {cause}. {order} The " +
			"engine reads several times more slowly than methods. To get methods, change 'S'; writing Carrier = " +
			"GramCarrier.Deferred silences this, and builds every construction after the parse is accepted, so that a hook no " +
			"longer sees what a construction ahead of it wrote.",
			fallback.Message);

		var refused = Assert.Single(Told(grammar, CarrierKind.Immediate), static one => one.Id == GramCompiler.CarrierRefused);

		Assert.Equal(GramSeverity.Warning, refused.Severity);
		Assert.Equal($"This grammar is read by the engine rather than by methods: {cause}. {order}", refused.Message);

		Assert.All(Compiled(grammar, CarrierKind.Auto).Plan!.Machines, static one => Assert.Equal(ReadingStrategy.Jump, one.Strategy));
		Assert.Contains(Compiled(grammar, CarrierKind.Deferred).Plan!.Machines, static one => one.Strategy == ReadingStrategy.Reader);
	}

	/// <summary>
	/// Every kind of refusal the immediate carrier has: the default falls back to the tape, says why
	/// as information and writes the tape's parser byte for byte; the carrier named warns, naming why.
	/// </summary>
	[Theory]
	[InlineData("an extent gathered",   "Where : @SourceSpan = ['a'..'z']\nStart : @SourceSpan[] = items: Where+ => @(items)\nparse Start\n",                                       "is an extent collected across turns")]
	[InlineData("a shared stack",       "X : @string = t: ['a'..'z'] => @(t)\nS : @string = a: X* & ';' & b: X* & eof => @(string.Concat(a) + string.Concat(b))\nparse S\n", "gathers two members onto one stack")]
	[InlineData("an unsettled recovery", "Mark : @string = t: ';' => @(\";\")\nRow : @string = 'R' & t: ['a'..'z']+ & ';' => @(t)\nStart : @string = rows: Row* recover Mark => @(\"!\") & eof => @(string.Join(\",\", rows))\nparse Start\n", "recovers")]
	public void Every_refusal_falls_back_with_information_and_warns_where_named(string kind, string grammar, string why)
	{
		Assert.DoesNotContain(Told(grammar), static one => one.Severity != GramSeverity.Info);
		Assert.Contains(Told(grammar), one => one.Id == GramCompiler.CarrierFallback && one.Message.Contains(why, StringComparison.Ordinal));
		Assert.Equal(Source(grammar, CarrierKind.Deferred), Source(grammar, CarrierKind.Auto));

		var refused = Assert.Single(Told(grammar, CarrierKind.Immediate), static one => one.Id == GramCompiler.CarrierRefused);

		Assert.True(refused.Severity == GramSeverity.Warning, kind);
		Assert.Contains(why, refused.Message, StringComparison.Ordinal);
	}

	/// <summary>A sequence gathered from several types, which needs the host's types to be compiled at all.</summary>
	[Fact]
	public void A_sequence_of_several_types_falls_back_with_information_and_warns_where_named()
	{
		static string Host(string carrier)
		{
			return
				"using DotGram;\n" +
				"public abstract class Shape { }\n" +
				"public sealed class Circle : Shape { }\n" +
				"public sealed class Square : Shape { }\n" +
				"[Gram(@\"Shapes : @Shape[] = (C | S)+ & eof\nC : @Circle = 'c' => @(new Circle())\nS : @Square = 's' => @(new Square())\nparse Shapes\"" +
				carrier + ")]\n" +
				"public static partial class P { }\n";
		}

		var auto  = GeneratorDriverTests.RunGenerator(Host(""));
		var named = GeneratorDriverTests.RunGenerator(Host(", Carrier = GramCarrier.Immediate"));
		var tape  = GeneratorDriverTests.RunGenerator(Host(", Carrier = GramCarrier.Deferred"));

		Assert.DoesNotContain(auto.Diagnostics, static one => one.Severity != DiagnosticSeverity.Info);
		Assert.Contains(
			auto.Diagnostics,
			static one => one.Id == GramCompiler.CarrierFallback &&
				one.GetMessage().Contains("gathers values of several types into one sequence", StringComparison.Ordinal));
		Assert.Equal(GeneratorDriverTests.GetGeneratedSource(tape, "P.g.cs"), GeneratorDriverTests.GetGeneratedSource(auto, "P.g.cs"));

		var refused = Assert.Single(named.Diagnostics, static one => one.Id == GramCompiler.CarrierRefused);

		Assert.Equal(DiagnosticSeverity.Warning, refused.Severity);
		Assert.Contains("gathers values of several types into one sequence", refused.GetMessage(), StringComparison.Ordinal);
	}

	// ── A grammar left to choose and put on the tape ─────────────────────────

	/// <summary>
	/// A host class with a recognizer of its own, <c>Rest</c>, used by the grammar with or without
	/// an <c>out</c> value, and the carrier named or not.
	/// </summary>
	static string Recognizing(bool valued, string carrier)
	{
		var grammar = valued
			? "Start : @int = 'a' & n: @Rest => @(n)\\nparse Start"
			: "Start : @string = t: 'a' & @Rest => @(t.ToString())\\nparse Start";
		var method  = valued
			? "static bool Rest(ReadOnlySpan<char> input, ref int p, out int value) { value = input.Length - p; p = input.Length; return true; }"
			: "static bool Rest(ReadOnlySpan<char> input, ref int p) { p = input.Length; return true; }";

		return
			"using System;\n" +
			"using DotGram;\n" +
			$"[Gram(\"{grammar}\"{carrier})]\n" +
			"public static partial class Probe\n" +
			"{\n" +
			$"\t{method}\n" +
			"}\n";
	}

	/// <summary>
	/// A recognizer of the host that keeps a value cannot be read by methods, so a grammar left to
	/// choose is carried deferred: information naming the recognizer, on its rule, and how to keep
	/// the immediate carrier. The parser is the one <c>Deferred</c> writes, byte for byte.
	/// </summary>
	[Fact]
	public void A_recognizer_with_a_value_puts_a_grammar_left_to_choose_on_the_tape_and_says_so()
	{
		var auto     = GeneratorDriverTests.RunGenerator(Recognizing(valued: true, ""));
		var deferred = GeneratorDriverTests.RunGenerator(Recognizing(valued: true, ", Carrier = GramCarrier.Deferred"));
		var said     = Assert.Single(auto.Diagnostics, static one => one.Id == GramCompiler.CarrierFallback);
		var message  = said.GetMessage();

		Assert.Equal(DiagnosticSeverity.Info, said.Severity);
		Assert.Contains("ParseStart [whole] is read by the engine rather than by methods, and carried deferred instead of Immediate", message, StringComparison.Ordinal);
		Assert.Contains("'@Rest' cannot be read by methods because it is an external recognizer that keeps a value", message, StringComparison.Ordinal);
		Assert.Contains("a recognizer of the host that only moves the position", message, StringComparison.Ordinal);
		Assert.StartsWith("Start", said.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(said.Location.SourceSpan), StringComparison.Ordinal);
		Assert.Contains("Carrier = GramCarrier.Deferred", message, StringComparison.Ordinal);
		Assert.DoesNotContain(auto.Diagnostics, static one => one.Severity != DiagnosticSeverity.Info);
		Assert.Equal(GeneratorDriverTests.GetGeneratedSource(deferred, "Probe.g.cs"), GeneratorDriverTests.GetGeneratedSource(auto, "Probe.g.cs"));
	}

	/// <summary>The same grammar naming the immediate carrier is warned as before (GRAM5007), and told nothing else.</summary>
	[Fact]
	public void A_recognizer_with_a_value_under_the_immediate_carrier_named_warns_as_before()
	{
		var named = GeneratorDriverTests.RunGenerator(Recognizing(valued: true, ", Carrier = GramCarrier.Immediate"));
		var said  = Assert.Single(named.Diagnostics, static one => one.Id == GramCompiler.CarrierRefused);

		Assert.Equal(DiagnosticSeverity.Warning, said.Severity);
		Assert.Contains("This grammar is carried deferred rather than as Immediate", said.GetMessage(), StringComparison.Ordinal);
		Assert.Contains("external recognizer that keeps a value", said.GetMessage(), StringComparison.Ordinal);
		Assert.DoesNotContain(named.Diagnostics, static one => one.Id == GramCompiler.CarrierFallback);
	}

	/// <summary>The same grammar naming the deferred carrier has chosen it, and is told nothing of it.</summary>
	[Fact]
	public void A_recognizer_with_a_value_under_the_deferred_carrier_named_is_told_nothing()
	{
		var named = GeneratorDriverTests.RunGenerator(Recognizing(valued: true, ", Carrier = GramCarrier.Deferred"));

		Assert.DoesNotContain(
			named.Diagnostics,
			static one => one.Id is GramCompiler.CarrierFallback or GramCompiler.CarrierRefused or GramCompiler.CarrierChosen or GramCompiler.CarrierCaution);
	}

	/// <summary>A recognizer that only moves the position is read by methods, and the grammar stays immediate in silence.</summary>
	[Fact]
	public void A_recognizer_without_a_value_keeps_the_immediate_carrier_in_silence()
	{
		var auto = GeneratorDriverTests.RunGenerator(Recognizing(valued: false, ""));

		Assert.DoesNotContain(auto.Diagnostics, static one => one.Id.StartsWith("GRAM", StringComparison.Ordinal));
	}

	/// <summary>
	/// A grammar left to choose with nothing that refuses the immediate carrier, and one compiled
	/// flat, which builds as it reads already: neither is told of a fallback.
	/// </summary>
	[Theory]
	[InlineData("Expr : @string = '(' & e: Expr & ')' => @(e) | t: ['0'..'9']+ => @(t.ToString())\nparse Expr\n")]
	[InlineData("Word : @string = t: ['a'..'z']+ => @(t.ToString())\nparse Word\n")]
	public void A_grammar_that_stays_immediate_is_told_no_fallback(string grammar)
	{
		Assert.DoesNotContain(Told(grammar), static one => one.Id == GramCompiler.CarrierFallback);
	}

	/// <summary>
	/// The carrier's refusal is said at the rule it names, not at the publication's: <c>Inner</c>
	/// gathers two members onto one stack, and <c>S</c>, which publishes it, does nothing wrong.
	/// </summary>
	[Fact]
	public void A_refusal_is_said_at_the_rule_it_names()
	{
		const string grammar =
			"X : @string = t: ['a'..'z'] => @(t)\n" +
			"Inner : @string = a: X* & ';' & b: X* => @(string.Concat(a) + string.Concat(b))\n" +
			"S : @string = '<' & i: Inner & '>' & eof => @(i)\n" +
			"parse S\n";

		var said = Assert.Single(Told(grammar), static one => one.Id == GramCompiler.CarrierFallback);

		Assert.StartsWith("Inner", At(grammar, said), StringComparison.Ordinal);
		Assert.Contains("'Inner' gathers two members onto one stack", said.Message, StringComparison.Ordinal);
		Assert.Contains("To get Immediate, change 'Inner'", said.Message, StringComparison.Ordinal);
	}

	/// <summary>Two rules refused for two reasons are told twice, each at its own rule.</summary>
	[Fact]
	public void Two_refused_rules_are_told_once_each_at_each()
	{
		const string grammar =
			"Where : @SourceSpan = ['a'..'z']\n" +
			"E : @SourceSpan[] = items: Where+ => @(items)\n" +
			"X : @string = t: ['0'..'9'] => @(t)\n" +
			"Inner : @string = a: X* & ';' & b: X* => @(string.Concat(a) + string.Concat(b))\n" +
			"S : @string = e: E & ':' & i: Inner & eof => @(i)\n" +
			"parse S\n";

		var said = Told(grammar).Where(static one => one.Id == GramCompiler.CarrierFallback).ToList();

		Assert.Equal(2, said.Count);
		Assert.Contains(said, one => At(grammar, one).StartsWith("Where", StringComparison.Ordinal) && one.Message.Contains("'Where' is an extent", StringComparison.Ordinal));
		Assert.Contains(said, one => At(grammar, one).StartsWith("Inner", StringComparison.Ordinal) && one.Message.Contains("'Inner' gathers two members", StringComparison.Ordinal));
	}

	/// <summary>
	/// A grammar on the engine that builds a value is told why it is not read by methods, at the rule
	/// the reason names; one that builds nothing has nothing the carrier would build later, and one
	/// that recovers where the methods do not read it yet has no rule to change: neither is told.
	/// </summary>
	[Fact]
	public void The_engine_is_told_only_where_the_grammar_builds_and_has_a_rule_to_change()
	{
		const string valued = "Word : @string = t: ['a'..'z']+ => @(t)\nStart : @string = p: Word & peek: ?=Word & eof => @(p)\nparse Start\n";

		var said = Assert.Single(Told(valued), static one => one.Id == GramCompiler.CarrierFallback);

		Assert.Contains("ParseStart [whole] is read by the engine rather than by methods", said.Message, StringComparison.Ordinal);
		Assert.Contains("'Start' cannot be read by methods because it captures what a lookahead saw", said.Message, StringComparison.Ordinal);
		Assert.StartsWith("Start", At(valued, said), StringComparison.Ordinal);

		foreach (var grammar in new[]
		{
			"Word = ['a'..'z']+\nStart = Word & peek: ?=Word & eof\nparse Start\n",
			"Row = ['a'..'z']\nRows = Row* recover eol\nparse Rows\n",
			"Row : @string = t: ['a'..'z']+ => @(t)\nRows : @string[] = r: Row* recover eol & eof => @(r)\nparse Rows : @string[]\n",
		})
			Assert.DoesNotContain(Told(grammar), static one => one.Id == GramCompiler.CarrierFallback);
	}

	/// <summary>Over kinds a machine on the engine is GRAM5005's, a warning on the same rule: it is not said twice.</summary>
	[Theory]
	[InlineData("trivia = { ' '* }\nnamespace Lex\n{\n\ttrivia = none\n\tNum : @int = ['0'..'9']+ => @(int.Parse(parserText))\n}\nStart : @int = v: Lex.Num & peek: ?=Lex.Num & Lex.Num & eof => @(v)\nparse Start\n")]
	[InlineData("trivia = { ' '* }\nnamespace Lex\n{\n\ttrivia = none\n\tNum : @int = ['0'..'9']+ => @(int.Parse(parserText))\n}\nRow : @int = v: Lex.Num & ';' => @(v)\nStart : @string = r: Row* recover ';' & '.' & eof => @(string.Join(\",\", r))\nparse Start\n")]
	public void Over_kinds_the_engine_is_said_by_GRAM5005_alone(string grammar)
	{
		var told = Told(grammar, lexical: true);

		Assert.Contains(told, static one => one.Id == "GRAM5005");
		Assert.DoesNotContain(told, static one => one.Id == GramCompiler.CarrierFallback);
	}

	/// <summary>A machine kept off the methods by an option, not by the grammar, is not told.</summary>
	[Fact]
	public void A_machine_kept_off_the_methods_by_an_option_is_not_told()
	{
		const string grammar =
			"X : @string = t: ['a'..'z'] => @(t)\nS : @string = a: X* & ';' & b: X* & eof => @(string.Concat(a) + string.Concat(b))\nparse S\n";

		Assert.DoesNotContain(Told(grammar, direct: false), static one => one.Id == GramCompiler.CarrierFallback);
	}

	// ── Helpers ──────────────────────────────────────────────────────────────

	static void Warned(IReadOnlyList<Diagnostic> told, string rule)
	{
		var said = Assert.Single(told, static one => one.Id == GramCompiler.CarrierCaution);

		Assert.Equal(DiagnosticSeverity.Warning, said.Severity);
		Assert.Contains($"constructions of {rule} and its `when`/`switch`/recognizers", said.GetMessage(), StringComparison.Ordinal);
		Assert.Contains("Carrier = GramCarrier.Deferred", said.GetMessage(), StringComparison.Ordinal);
		Assert.DoesNotContain(told, static one => one.Id == GramCompiler.CarrierChosen);
	}

	/// <summary>
	/// The grammar compiled twice into one host: left to choose (<c>Probe</c>), and on the tape
	/// (<c>Probe.Tape</c>), which is told nothing because it named its carrier.
	/// </summary>
	static (Type Auto, Type Tape, IReadOnlyList<Diagnostic> Told) Hosted(string grammar, string members = "")
	{
		var code =
			"using System;\n" +
			"using DotGram;\n" +
			"[Gram(@\"" + grammar.Replace("\"", "\"\"", StringComparison.Ordinal) + "\")]\n" +
			"[GramParserVariant(\"Tape\", Carrier = GramCarrier.Deferred)]\n" +
			"public static partial class Probe\n" +
			"{\n" +
			"\tpublic sealed class Ctx { public int N; }\n" +
			"\t" + members + "\n" +
			"}\n";

		var told  = GeneratorDriverTests.RunGenerator(code).Diagnostics;
		var probe = GeneratorDriverTests.Build(code, permittedWarning: GramCompiler.CarrierCaution).GetType("Probe")!;

		return (probe, probe.GetNestedType("Tape")!, told);
	}

	/// <summary>The value read from a fresh context, or <c>&lt;refused&gt;</c>.</summary>
	static string Answer(Type host, string input)
	{
		var context = Activator.CreateInstance((host.DeclaringType ?? host).GetNestedType("Ctx")!)!;
		var parse   = host.GetMethods().Single(static one => one.Name == "TryParseStart" &&
			one.GetParameters() is [{ ParameterType: var text }, { ParameterType.Name: "Ctx" }] && text == typeof(string));
		var match   = parse.Invoke(null, [input, context])!;

		return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!
			? match.GetType().GetProperty("Value")!.GetValue(match)!.ToString()!
			: "<refused>";
	}

	static IReadOnlyList<GramDiagnostic> Told(
		string grammar, CarrierKind carrier = CarrierKind.Auto, bool trace = false, bool buffered = false, bool lexical = false,
		bool direct = true)
	{
		return Compiled(grammar, carrier, trace, buffered, lexical, direct).Diagnostics;
	}

	/// <summary>The grammar's text where a diagnostic is said.</summary>
	static string At(string grammar, GramDiagnostic said)
	{
		return grammar.Substring(said.Position, said.Length);
	}

	static string Source(string grammar, CarrierKind carrier)
	{
		return Assert.Single(Compiled(grammar, carrier).Sources).Text;
	}

	static GramCompilation Compiled(
		string grammar, CarrierKind carrier, bool trace = false, bool buffered = false, bool lexical = false, bool direct = true)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Carrier       = carrier,
			Trace         = trace,
			BufferedInput = buffered,
			Lexical       = lexical,
			Direct        = direct,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return result;
	}
}
