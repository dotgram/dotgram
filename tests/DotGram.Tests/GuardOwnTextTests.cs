using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using DotGram.Grammar;
using DotGram.Grammar.Plan;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A guard's <c>parserText</c> and <c>parserSpan</c> are its own rule's, from where that rule began to where the
/// guard stands (§7.2), wherever the rule is read: inside a look or outside one, by every machine.
/// </summary>
/// <remarks>
/// The engine writes a small rule that keeps no value into its caller, where the frame it stands in is the
/// caller's; a guard there was handed the caller's text from the caller's start. So the engine refused what the
/// methods accepted, and a guard at every turn of a repetition cut a longer string at every turn.
/// </remarks>
public sealed class GuardOwnTextTests
{
	const string Word = "Word  : @SourceSpan = ['a'..'z']+";

	/// <summary>The three machines, as <see cref="RefusalParityMatrix"/> names them.</summary>
	public static IEnumerable<object[]> Machines()
	{
		foreach (var machine in RefusalParityMatrix.Machines)
			yield return [machine];
	}

	/// <summary>
	/// The repro: the look reads <c>Start</c>, whose guard asks for its own text. Only the engine reads this
	/// grammar (a guard of <c>Doc</c> is handed a value whose factory asks for the input), whatever is asked for.
	/// </summary>
	[Theory]
	[MemberData(nameof(Machines))]
	public void A_guard_read_inside_a_look_sees_its_own_rule(string machine)
	{
		var assembly = Compile(
			$"""
			{Word}
			Start = "x" & when @(parserText == "x")
			Doc   : @string = w: Word & ' ' & when @(w.Length > 0) & ?=Start & "x" => @(parserInput)
			""", machine);

		var match = EmittedCode.Match(assembly, "Grammar", "TryParseDoc", "ab x");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal("ab x", match.Value);
	}

	/// <summary>The same look in a grammar every machine may read.</summary>
	[Theory]
	[MemberData(nameof(Machines))]
	public void A_guard_read_inside_a_look_of_a_plain_rule_sees_its_own_rule(string machine)
	{
		var assembly = Compile(
			$"""
			{Word}
			Start = "x" & when @(parserText == "x")
			Doc   : @string = w: Word & ' ' & ?=Start & "x" => @(parserInput)
			""", machine);

		var match = EmittedCode.Match(assembly, "Grammar", "TryParseDoc", "ab x");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal("ab x", match.Value);
	}

	/// <summary>The rule called outside a look: written into its caller as well, and its text still its own.</summary>
	[Theory]
	[MemberData(nameof(Machines))]
	public void A_guard_of_a_rule_written_into_its_caller_sees_its_own_rule(string machine)
	{
		var assembly = Compile(
			$"""
			{Word}
			Start = "x" & when @(parserText == "x")
			Doc   : @string = w: Word & ' ' & Start => @(parserInput)
			""", machine);

		var match = EmittedCode.Match(assembly, "Grammar", "TryParseDoc", "ab x");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal("ab x", match.Value);

		Assert.False(EmittedCode.Match(assembly, "Grammar", "TryParseDoc", "ab y").IsSuccess);
	}

	/// <summary>Where it stands, too: the span begins where the rule does, not where its caller did.</summary>
	[Theory]
	[MemberData(nameof(Machines))]
	public void A_guard_read_inside_a_look_is_placed_at_its_own_rule(string machine)
	{
		var assembly = Compile(
			$"""
			{Word}
			Start = "x" & when @(parserSpan.Start == 3 && parserSpan.Length == 1)
			Doc   : @string = w: Word & ' ' & when @(w.Length > 0) & ?=Start & "x" => @(parserInput)
			""", machine);

		var match = EmittedCode.Match(assembly, "Grammar", "TryParseDoc", "ab x");

		Assert.True(match.IsSuccess, match.Error);
	}

	/// <summary>
	/// A look at every turn of a repetition: what the guard is handed is one character, not everything before it,
	/// so twice the turns allocate about twice as much. The condition holds of the caller's text as well, so the
	/// reading the engine made of it accepted, and allocated the square of the turns.
	/// </summary>
	[Theory]
	[MemberData(nameof(Machines))]
	public void A_guard_inside_a_repeated_look_allocates_in_proportion_to_the_input(string machine)
	{
		var assembly = Compile(
			$"""
			{Word}
			Start = "x" & when @(parserText.EndsWith("x"))
			Doc  : @string = w: Word & (' ' & when @(w.Length > 0) & ?=Start & "x")* => @(parserInput)
			""", machine);

		var method = assembly.GetType("Grammar")!.GetMethod("TryParseDoc", [typeof(string)])!;

		long Allocated(int turns)
		{
			var input = "ab" + string.Concat(Enumerable.Repeat(" x", turns));
			var first = method.Invoke(null, [input])!;

			Assert.True((bool)first.GetType().GetProperty("IsSuccess")!.GetValue(first)!, $"{turns:N0} turns refused");

			var before = GC.GetAllocatedBytesForCurrentThread();

			method.Invoke(null, [input]);

			return GC.GetAllocatedBytesForCurrentThread() - before;
		}

		var small = Allocated(2_000);
		var large = Allocated(4_000);

		Assert.True(large <= small * 2.5, $"{small:N0} bytes at 2,000 turns, {large:N0} at 4,000");
	}

	/// <summary>The grammar compiled for one machine; asked for the engine, the engine is what reads it.</summary>
	static Assembly Compile(string grammar, string machine)
	{
		var result = GramCompiler.Compile(grammar + "\nparse Doc", new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Direct        = machine != RefusalParityMatrix.Engine,
			Flat          = machine == RefusalParityMatrix.Flat,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		if (machine == RefusalParityMatrix.Engine)
			Assert.All(result.Plan!.Machines, static one => Assert.Equal(ReadingStrategy.Jump, one.Strategy));

		return EmittedCode.Compile(Assert.Single(result.Sources).Text);
	}
}
