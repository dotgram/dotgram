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
/// guard stands (§4.1), wherever the rule is read: inside a look or outside one, by the engine and by methods.
/// </summary>
/// <remarks>
/// The engine writes a small rule that keeps no value into its caller, where the frame it stands in is the
/// caller's; a guard there was handed the caller's text from the caller's start. So the engine refused what the
/// methods accepted, and a guard at every turn of a repetition cut a longer string at every turn. Each grammar
/// below is read by the machine its row names, and the test says so: the flat machine reads no guard at all.
/// </remarks>
public sealed class GuardOwnTextTests
{
	const string Word = "Word  : @SourceSpan = ['a'..'z']+";

	/// <summary>The engine by the arena, and the methods, over the same grammar.</summary>
	public static IEnumerable<object[]> Machines()
	{
		yield return [RefusalParityMatrix.Engine];
		yield return [RefusalParityMatrix.Methods];
	}

	/// <summary>
	/// The repro: the look reads <c>Start</c>, whose guard asks for its own text. Only the engine reads this
	/// grammar, as a guard of <c>Doc</c> is handed a value whose factory asks for the input.
	/// </summary>
	[Fact]
	public void A_guard_read_inside_a_look_sees_its_own_rule()
	{
		var assembly = Compile(
			$"""
			{Word}
			Start = "x" & when @(parserText == "x")
			Doc   : @string = w: Word & ' ' & when @(w.Length > 0) & ?=Start & "x" => @(parserInput)
			""", RefusalParityMatrix.Engine);

		var match = EmittedCode.Match(assembly, "Grammar", "TryParseDoc", "ab x");

		Assert.True(match.IsSuccess, match.Error);
		Assert.Equal("ab x", match.Value);
	}

	/// <summary>The same look in a grammar both machines read.</summary>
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
			Doc   : @string = w: Word & ' ' & ?=Start & "x" => @(parserInput)
			""", machine);

		var match = EmittedCode.Match(assembly, "Grammar", "TryParseDoc", "ab x");

		Assert.True(match.IsSuccess, match.Error);
	}

	/// <summary>A guard before anything its rule reads is handed nothing yet, placed where the rule begins.</summary>
	[Theory]
	[MemberData(nameof(Machines))]
	public void A_guard_that_opens_its_rule_is_handed_nothing_yet(string machine)
	{
		var assembly = Compile(
			$"""
			{Word}
			Start = when @(parserText.Length == 0 && parserSpan.Start == 3 && parserSpan.Length == 0) & "x"
			Doc   : @string = w: Word & ' ' & Start => @(parserInput)
			""", machine);

		var match = EmittedCode.Match(assembly, "Grammar", "TryParseDoc", "ab x");

		Assert.True(match.IsSuccess, match.Error);
	}

	/// <summary>
	/// A way back into a turn the repetition read before: the guard there reads where that turn's rule began,
	/// though the turn after it began a reading of the same rule and was given back.
	/// </summary>
	[Theory]
	[MemberData(nameof(Machines))]
	public void A_guard_given_back_into_an_earlier_turn_sees_that_turn(string machine)
	{
		var assembly = Compile(
			"""
			Item = "x" & ("y" | "yy") & when @((parserText == "xy" || parserText == "xyy") && parserSpan.Length == parserText.Length)
			Doc  : @string = "a" & Item+ & "end" => @(parserInput)
			""", machine);

		foreach (var input in new[] { "axyend", "axyyend", "axyxyyend", "axyyxyend" })
		{
			var match = EmittedCode.Match(assembly, "Grammar", "TryParseDoc", input);

			Assert.True(match.IsSuccess, $"{input}: {match.Error}");
		}
	}

	/// <summary>The other ways a guard's rule reaches the engine, each read there with its own extent.</summary>
	[Theory]
	[InlineData("parameterized", "Start(n: int) = \"x\"{n} & when @(parserText.Length == n)", "Start(1)", "ab x", true)]
	[InlineData("inside a rule written in place", "Start = \"x\" & when @(parserText == \"x\")\nOuter = Start", "Outer", "ab x", true)]
	[InlineData("a negative look", "Start = \"x\" & when @(parserSpan.Start == 3)", "?!Start & \"x\"", "ab x", false)]
	[InlineData("braces", "Start = \"x\" & when @(parserText == \"x\")", "{ Start }", "ab x", true)]
	[InlineData("read after reading", "Start = \"x\" & \"y\" & when @(parserText == \"xy\" && parserSpan.Start == 3)", "Start", "ab xy", true)]
	public void A_guard_reached_on_the_engine_sees_its_own_rule(string shape, string rules, string called, string input, bool accepted)
	{
		var assembly = Compile(
			$"""
			{Word}
			{rules}
			Doc   : @string = w: Word & ' ' & when @(w.Length > 0) & {called} => @(parserInput)
			""", RefusalParityMatrix.Engine);

		var match = EmittedCode.Match(assembly, "Grammar", "TryParseDoc", input);

		Assert.True(accepted == match.IsSuccess, $"{shape}: {match.Error}");
	}

	/// <summary>The trivia's own guard reads the trivia it stands in, not the rule around the seam.</summary>
	[Fact]
	public void A_guard_of_the_trivia_sees_the_trivia()
	{
		var assembly = Compile(
			"""
			trivia = Ws
			Ws    = ' '* & when @(parserText.Length < 3)
			Word  : @SourceSpan = ['a'..'z']+
			Doc   : @string = w: Word & when @(w.Length > 0) & v: Word & v: Word => @(parserInput)
			""", RefusalParityMatrix.Engine);

		var match = EmittedCode.Match(assembly, "Grammar", "TryParseDoc", "ab  cd  ef");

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
			Doc   : @string = w: Word & (' ' & ?=Start & "x")* => @(parserInput)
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

	/// <summary>The grammar compiled for one machine, and read by it: the publication's plan says which.</summary>
	static Assembly Compile(string grammar, string machine)
	{
		var result = GramCompiler.Compile(grammar + "\nparse Doc", new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Direct        = machine != RefusalParityMatrix.Engine,
			Flat          = false,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		var read = Assert.Single(
			result.Plan!.Machines,
			static one => !one.PositionalOnly && one.Publications.Any(static publication => publication.MethodName == "ParseDoc"));

		Assert.True(
			(machine == RefusalParityMatrix.Engine ? ReadingStrategy.Jump : ReadingStrategy.Reader) == read.Strategy,
			$"{machine} asked for, {read.Strategy} read it: {read.Reason}");

		return EmittedCode.Compile(Assert.Single(result.Sources).Text);
	}
}
