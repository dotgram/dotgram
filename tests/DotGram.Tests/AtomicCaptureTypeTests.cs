using System;
using System.Collections.Generic;

using DotGram.Grammar;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// §3.2, §3.5: <c>{ X }</c> has the same matches and value as <c>X</c>, so a capture of it holds what a
/// capture of <c>X</c> would: the value of a rule that builds one, of that rule's type, and text where
/// <c>X</c> is text. The braces were read as text, and the generated code did not compile where the
/// value was handed on (CS0029, CS1503).
/// </summary>
public sealed class AtomicCaptureTypeTests
{
	public static IEnumerable<object[]> Readings()
	{
		return EmptyRunCaptureTests.Readings();
	}

	const string Item = "Word : @Item = w: ['a'..'z']+ => @(new Item(Shown(w)))\n";

	const string Items = Item + "Words : @Item[] = Word & (' ' & Word)*\n";

	/// <summary>The value handed back whole, and handed to a method that takes the type.</summary>
	[Theory]
	[MemberData(nameof(Readings))]
	public void A_captured_atomic_group_at_a_valued_rule_holds_the_rules_value(CarrierKind carrier, bool direct, bool buffered)
	{
		var assembly = EmptyRunCaptureTests.Compile(
			Items +
			"""

			Group  : @Item[] = '(' & kids: { Words } & ')' => @(kids)
			Shown  : @string = '(' & kids: { Words } & ')' => @(Joined(kids))
			One    : @string = '<' & kid: { Word } & '>' => @(kid.Text)
			parse Group
			parse Shown
			parse One
			""", carrier, direct, buffered, Host);

		LookaheadValueCaptureTests.Same(assembly, "TryParseShown", "(ab cd)", "ab|cd", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseOne", "<ab>", "ab", buffered);

		var group = EmittedCode.Match(assembly, "Grammar", "TryParseGroup", "(ab cd e)");

		Assert.True(group.IsSuccess, group.Error);
		Assert.Equal(3, ((Array)group.Value!).Length);
	}

	/// <summary>
	/// A call with arguments in the braces — a value and a recognizer — holds the value of the
	/// specialization it reads.
	/// </summary>
	[Theory]
	[MemberData(nameof(Readings))]
	public void A_captured_atomic_group_at_a_call_with_arguments_holds_the_calls_value(CarrierKind carrier, bool direct, bool buffered)
	{
		var assembly = EmptyRunCaptureTests.Compile(
			Item +
			"""

			Strong(n: int)    : @Item = w: ['a'..'z']{n} => @(new Item(Shown(w).ToUpperInvariant()))
			Padded(item, pad) : item  = pad* & value: item & pad* => value
			Fixed  : @string = '<' & kid: { Strong(2) } & '>' => @(Shown(kid))
			Spaced : @string = '<' & kid: { Padded(Word, '.') } & '>' => @(Shown(kid))
			parse Fixed
			parse Spaced
			""", carrier, direct, buffered, Host);

		LookaheadValueCaptureTests.Same(assembly, "TryParseFixed", "<ab>", "AB", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseSpaced", "<..ab.>", "ab", buffered);
	}

	/// <summary>
	/// Whatever else stands around the braces and inside them that leaves the value as it is: a
	/// parenthesized group, braces in braces, a binding, a repetition the capture collects under —
	/// an array, handed to a method or back whole — an option, null where it took nothing, and a
	/// lookahead.
	/// </summary>
	[Theory]
	[MemberData(nameof(Readings))]
	public void A_capture_holds_the_value_through_every_wrapper_that_keeps_it(CarrierKind carrier, bool direct, bool buffered)
	{
		var assembly = EmptyRunCaptureTests.Compile(
			Items +
			"""

			Letter : @Item   = w: ['a'..'z'] => @(new Item(Shown(w)))
			Parens : @string = kids: ({ Words }) & ';' => @(Joined(kids))
			Inside : @string = kids: { (Words) } & ';' => @(Joined(kids))
			Twice  : @string = kids: { { Words } } & ';' => @(Joined(kids))
			Bound  : @string = kids: { $q: Words } & ';' & $q => @(Joined(kids))
			Binds  : @string = kids: $q: { Words } & ';' & $q => @(Joined(kids))
			Each   : @string = (kid: { Word } & ';')* => @(Joined(kid))
			Many   : @string = kids: { Letter }* & ';' => @(Joined(kids))
			Items  : @Item[] = kids: { Letter }* => @(kids)
			Maybe  : @string = kid: { Word }? & ';' => @(kid is null ? "null" : kid.Text)
			Looked : @string = kid: ?={ Word } & Word => @(kid.Text)
			InLook : @string = kid: { ?=Word } & Word => @(kid.Text)
			parse Parens
			parse Inside
			parse Twice
			parse Bound
			parse Binds
			parse Each
			parse Many
			parse Items
			parse Maybe
			parse Looked
			parse InLook
			""", carrier, direct, buffered, Host);

		LookaheadValueCaptureTests.Same(assembly, "TryParseParens", "ab cd;", "ab|cd", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseInside", "ab cd;", "ab|cd", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseTwice", "ab cd;", "ab|cd", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseBound", "ab cd;ab cd", "ab|cd", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseBinds", "ab cd;ab cd", "ab|cd", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseEach", "ab;cd;", "ab|cd", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseMany", "abc;", "a|b|c", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseMaybe", "ab;", "ab", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseMaybe", ";", "null", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseLooked", "ab", "ab", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseInLook", "ab", "ab", buffered);

		var items = EmittedCode.Match(assembly, "Grammar", "TryParseItems", "abc");

		Assert.True(items.IsSuccess, items.Error);
		Assert.Equal(3, ((Array)items.Value!).Length);
	}

	/// <summary>
	/// A rule built by no <c>=&gt;</c> is the record of its captures, and a member captured at braces around a call
	/// that builds a value is of that value's type, as it is without the braces: <c>Kid</c> is an <c>Item</c>, not
	/// the text <c>Word</c> matched.
	/// </summary>
	[Theory]
	[MemberData(nameof(Readings))]
	public void A_record_member_captured_at_braces_has_the_values_type(CarrierKind carrier, bool direct, bool buffered)
	{
		var assembly = EmptyRunCaptureTests.Compile(
			Item +
			"""

			Box = '<' & kid: { Word } & '>'
			parse Box
			""", carrier, direct, buffered, Host);

		var box = EmittedCode.Match(assembly, "Grammar", "TryParseBox", "<ab>");

		Assert.True(box.IsSuccess, box.Error);

		var kid = box.Value!.GetType().GetProperty("Kid")!;

		Assert.Equal("Item", kid.PropertyType.Name);
		Assert.Equal("ab", kid.PropertyType.GetProperty("Text")!.GetValue(kid.GetValue(box.Value)));
	}

	/// <summary>
	/// What stays text without the braces stays text with them: a pattern, a rule whose value is its
	/// text, and a sequence of several valued parts, whose capture is the text they matched together. A
	/// group of a call and <c>none</c> is such a sequence, and the way to keep the text of a call that builds.
	/// </summary>
	[Theory]
	[MemberData(nameof(Readings))]
	public void A_captured_atomic_group_at_text_holds_the_text(CarrierKind carrier, bool direct, bool buffered)
	{
		var assembly = EmptyRunCaptureTests.Compile(
			Item +
			"""

			T = ['a'..'z']+ & '-'
			Pattern  : @string = t: { ['a'..'z']+ & '-' } & ';' => @(Shown(t))
			Texted   : @string = t: { T } & ';' => @(Shown(t))
			Several  : @string = t: { Word & '=' & Word } & ';' => @(Shown(t))
			Kept     : @string = t: { Word & none } & ';' => @(Plain(t))
			Looked   : @string = t: { ?=T } & T & ';' => @(Shown(t))
			Nested   : @string = t: { { ?={ T } } } & T & ';' => @(Shown(t))
			LookPat  : @string = t: { ?=(['a'..'z']+) } & T & ';' => @(Shown(t))
			LookBind : @string = t: { $q: ?=T } & T & ';' => @(Shown(t))
			LookEach : @string = (t: { ?=T } & T)* & ';' => @(Shown(t))
			Refused  : @string = t: { ?!'x' } & T & ';' => @(Plain(t))
			Refused2 : @string = t: { { ?!{ 'x' } } } & T & ';' => @(Plain(t))
			parse Pattern
			parse Texted
			parse Several
			parse Kept
			parse Looked
			parse Nested
			parse LookPat
			parse LookBind
			parse LookEach
			parse Refused
			parse Refused2
			""", carrier, direct, buffered, Host);

		LookaheadValueCaptureTests.Same(assembly, "TryParsePattern", "ab-;", "ab-", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseTexted", "ab-;", "ab-", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseSeveral", "ab=cd;", "ab=cd", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseKept", "ab;", "ab", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseLooked", "ab-;", "ab-", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseNested", "ab-;", "ab-", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseLookPat", "ab-;", "ab", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseLookBind", "ab-;", "ab-", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseLookEach", "ab-cd-;", "ab-cd-", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseRefused", "ab-;", "", buffered);
		LookaheadValueCaptureTests.Same(assembly, "TryParseRefused2", "ab-;", "", buffered);
	}

	/// <summary>
	/// The grammars the defect was found in, through the generator on a class: the array handed back whole
	/// (CS0029), and a call with an argument handed to a method of the value's type (CS1503).
	/// </summary>
	[Fact]
	public void The_generator_types_a_captured_atomic_group_as_the_value_it_holds()
	{
		var assembly = GeneratorDriverTests.Build(
			""""
			public sealed record Item(string Text);

			[DotGram.Gram("""
				Word   : @Item   = w: ['a'..'z']+ => @(new Item(w))
				Words  : @Item[] = Word & (' ' & Word)*
				Group  : @Item[] = '(' & kids: { Words } & ')' => @(kids)
				Strong(n: int) : @Item = w: ['a'..'z']{n} => @(new Item(w.ToUpperInvariant()))
				Body   : @string = '<' & kid: { Strong(2) } & '>' => @(Shown(kid))
				parse Group
				parse Body
				""")]
			public static partial class Atomic
			{
				static string Shown(Item item)
				{
					return item.Text;
				}
			}
			"""");

		var type  = assembly.GetType("Atomic")!;
		var group = (Array)type.GetMethod("ParseGroup", [typeof(string)])!.Invoke(null, ["(ab cd e)"])!;

		Assert.Equal(3, group.Length);
		Assert.Equal("AB", type.GetMethod("ParseBody", [typeof(string)])!.Invoke(null, ["<ab>"]));
	}

	const string Host =
		"public sealed class Item { public Item(string text) { Text = text; } public string Text { get; } } " +
		"static string Joined(Item[] items) { return string.Join(\"|\", global::System.Linq.Enumerable.Select(items, item => item.Text)); } " +
		"static string Shown(Item item) { return item.Text; } " +
		"static string Shown(string text) { return text; } " +
		"static string Shown(global::System.ReadOnlySpan<char> text) { return text.ToString(); } " +
		"static string Shown(global::System.ReadOnlySpan<byte> text) { return global::System.Text.Encoding.ASCII.GetString(text.ToArray()); } " +
		"static string Plain(string text) { return text; } " +
		"static string Plain(global::System.ReadOnlySpan<char> text) { return text.ToString(); } " +
		"static string Plain(global::System.ReadOnlySpan<byte> text) { return global::System.Text.Encoding.ASCII.GetString(text.ToArray()); }";
}
