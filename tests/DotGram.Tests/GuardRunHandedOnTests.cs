using System;
using System.Collections.Generic;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A guard that ends an alternative, and the construction written straight after it, name the same
/// gathered member: where the reader builds as it reads, the construction takes the array the guard
/// was handed rather than the member collected a second time.
/// </summary>
/// <remarks>
/// <para>
/// <c>first: Item &amp; (',' &amp; rest: Item)* &amp; when @(Fits(first, rest)) =&gt; @(Build(first, rest))</c> is
/// how a rule checks what it gathered before it builds from it, and every such rule made the array
/// twice: once for the guard and once for the construction, with nothing pushed between the two.
/// SQL:2023 reads every operand, every conjunction and every disjunction through a rule of that
/// shape.
/// </para>
/// <para>
/// Held here: that the two are one array, and that what the rule builds is what it built before;
/// that the stack is back at the rule's mark afterwards, by lists inside lists that share a stack
/// and by a reading after a refused one; and where the array is collected again as it always was —
/// a guard with something read after it, a guard inside a choice, and a reader that keeps a tape.
/// </para>
/// </remarks>
public sealed class GuardRunHandedOnTests
{
	/// <summary>The record taking the array a guard was handed, as it is written.</summary>
	const string Taken = "values.Taken";

	const string Host =
		"""
		public static string[] Handed = new string[0];
		public static string[] Built  = new string[0];

		static bool Few(string[] rest)
		{
			Handed = rest;

			return rest.Length < 3;
		}

		static string Made(string first, string[] rest)
		{
			Built = rest;

			return first + ":" + string.Join(",", rest);
		}
		""";

	const string Over =
		"""
		trivia = { ' '* }
		Item : @string = t: ['a'..'z']+ => @(t)

		""";

	const string Words =
		"""
		trivia = { ' '* }
		namespace Lexical
		{
			trivia = none
			Word = ['a'..'z']+
		}
		Item : @string = t: Lexical.Word => @(t)

		""";

	/// <summary>A list checked before it is built from: the guard ends the alternative.</summary>
	const string Checked =
		"""
		Start : @string = first: Item & (',' & rest: Item)* & when @(Few(rest)) on fail "Expected three items at most." => @(Made(first, rest))
		parse Start
		""";

	/// <summary>The same with a token read after the guard: the record is not written straight after it.</summary>
	const string Closed =
		"""
		Start : @string = first: Item & (',' & rest: Item)* & when @(Few(rest)) on fail "Expected three items at most." & '.' => @(Made(first, rest))
		parse Start
		""";

	/// <summary>The guard as one way of two to end the list: what is written last is the choice.</summary>
	const string Either =
		"""
		Start : @string = first: Item & (',' & rest: Item)* & (when @(Few(rest)) | '!') => @(Made(first, rest))
		parse Start
		""";

	/// <summary>Lists inside a list, all of them of strings: the three rules gather onto one stack.</summary>
	const string Nested =
		"""
		Start : @string = first: Group & (';' & more: Group)* & when @(Few(more)) => @(Made(first, more))
		Group : @string = '(' & first: Item & (',' & rest: Item)* & ')' & when @(Few(rest)) => @(Made(first, rest))
		parse Start
		""";

	/// <summary>The list, and a token after it that a text may lack: the list is then read a second time, building nothing.</summary>
	const string Ended =
		"""
		Start : @string = l: List & ';' => @(l)
		List  : @string = first: Item & (',' & rest: Item)* & when @(Few(rest)) => @(Made(first, rest))
		parse Start
		""";

	public static IEnumerable<object[]> Readings()
	{
		foreach (var lexical in new[] { false, true })
			foreach (var carrier in new[] { CarrierKind.Auto, CarrierKind.Deferred, CarrierKind.Immediate })
				yield return [lexical, carrier];
	}

	[Theory]
	[MemberData(nameof(Readings))]
	public void The_construction_is_handed_what_the_guard_was(bool lexical, CarrierKind carrier)
	{
		var (type, source) = Compiled(Checked, lexical, carrier);

		// Only a reader that builds as it reads has an array of its own to hand on.
		if (carrier == CarrierKind.Immediate)
			Assert.Contains(Taken, source, StringComparison.Ordinal);

		if (carrier == CarrierKind.Deferred)
			Assert.DoesNotContain(Taken, source, StringComparison.Ordinal);

		foreach (var (input, value, rest) in new[] { ("a", "a:", 0), ("a, b", "a:b", 1), ("a ,b, c", "a:b,c", 2) })
		{
			var match = Read(type, input);

			Assert.True(match.IsSuccess, match.Error);
			Assert.Equal(value, match.Value);
			Assert.Equal(rest, Held(type, "Built")!.Length);
			Assert.Equal(Held(type, "Handed"), Held(type, "Built"));

			if (source.Contains(Taken, StringComparison.Ordinal))
				Assert.Same(Held(type, "Handed"), Held(type, "Built"));
		}
	}

	[Theory]
	[MemberData(nameof(Readings))]
	public void A_refusal_leaves_nothing_for_the_next_reading(bool lexical, CarrierKind carrier)
	{
		var (type, _) = Compiled(Checked, lexical, carrier);

		// Refused by the guard where the text ends, which is also where the list might have gone on:
		// what is said there is said by every reader alike. The guard is said only where nothing else
		// is; over characters the trivia that may follow the item is said beside the comma.
		var refused = Read(type, "a, b, c, d");

		Assert.False(refused.IsSuccess);
		Assert.Equal(lexical ? "Expected ','." : "Expected ',' or ' '.", refused.Error);
		Assert.Equal(10, refused.Position);

		// What the refused reading gathered is not the next one's: the stack went back to its mark.
		var match = Read(type, "x, y");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal("x:y", match.Value);
		Assert.Equal(["y"], Held(type, "Handed")!);
	}

	[Theory]
	[MemberData(nameof(Readings))]
	public void Lists_inside_lists_keep_to_their_own_items(bool lexical, CarrierKind carrier)
	{
		var (type, source) = Compiled(Nested, lexical, carrier);

		if (carrier == CarrierKind.Immediate)
			Assert.Contains(Taken, source, StringComparison.Ordinal);

		var match = Read(type, "(a, b); (c); (d, e, f)");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal("a:b:c:,d:e,f", match.Value);
		Assert.Equal(["c:", "d:e,f"], Held(type, "Built")!);

		// A group of four is refused by its own guard, and the list around it with it.
		Assert.False(Read(type, "(a); (b, c, d, e)").IsSuccess);

		match = Read(type, "(x)");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal("x::", match.Value);
	}

	[Theory]
	[MemberData(nameof(Readings))]
	public void A_guard_with_something_read_after_it_is_collected_as_it_was(bool lexical, CarrierKind carrier)
	{
		// Between the guard and the record a rule may gather more; the record collects what stands then.
		var (type, source) = Compiled(Closed, lexical, carrier);

		Assert.DoesNotContain(Taken, source, StringComparison.Ordinal);

		var match = Read(type, "a, b.");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal("a:b", match.Value);
		Assert.Equal(Held(type, "Handed"), Held(type, "Built"));
		Assert.NotSame(Held(type, "Handed"), Held(type, "Built"));
	}

	[Theory]
	[MemberData(nameof(Readings))]
	public void A_guard_inside_a_choice_is_collected_as_it_was(bool lexical, CarrierKind carrier)
	{
		// The guard's own array is a local of the alternative it is written in, which the record is not in.
		var (type, source) = Compiled(Either, lexical, carrier);

		Assert.DoesNotContain(Taken, source, StringComparison.Ordinal);

		var match = Read(type, "a, b");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal("a:b", match.Value);

		match = Read(type, "a, b, c, d!");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal("a:b,c,d", match.Value);
	}

	[Theory]
	[MemberData(nameof(Readings))]
	public void A_reading_that_builds_nothing_drops_what_it_gathered(bool lexical, CarrierKind carrier)
	{
		var (type, _) = Compiled(Ended, lexical, carrier);

		// Refused past the list: the reading that says so reads the list again and builds nothing.
		var refused = Read(type, "a, b");

		Assert.False(refused.IsSuccess);
		Assert.Equal(4, refused.Position);

		var match = Read(type, "x, y, z;");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal("x:y,z", match.Value);
	}

	static (Type Type, string Source) Compiled(string grammar, bool lexical, CarrierKind carrier)
	{
		var compiled = GramCompiler.Compile((lexical ? Words : Over) + grammar, new GramCompilerOptions
		{
			ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, Lexical = lexical, Carrier = carrier,
		});

		EmittedCode.Quiet(compiled.Diagnostics);

		var source = compiled.Sources[0].Text;

		Assert.Equal(lexical, source.Contains("Tokenize_DotGram(", StringComparison.Ordinal));

		return (EmittedCode.Compile(source, declarationMembers: Host).GetType("Grammar")!, source);
	}

	static (bool IsSuccess, object? Value, string? Error, long Position) Read(Type type, string input)
	{
		type.GetField("Handed")!.SetValue(null, null);
		type.GetField("Built")!.SetValue(null, null);

		return EmittedCode.Match(type.Assembly, "Grammar", "TryParseStart", input);
	}

	static string[]? Held(Type type, string field)
	{
		return (string[]?)type.GetField(field)!.GetValue(null);
	}
}
