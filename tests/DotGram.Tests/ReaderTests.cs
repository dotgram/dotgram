using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The reader (<c>Machine.Reader.cs</c>) against the rendering it is replacing.
/// </summary>
/// <remarks>
/// <para>
/// Two renderings of one grammar have to read the same language, and the only way to
/// believe that is to compile both and ask them the same questions. So every case here is
/// the same grammar twice — once written the way it has been written until now, once by
/// the reader — and the answers are compared rather than either being checked against what
/// the test author expected. <see cref="The_reader_writes_no_jumps"/> is the one case that
/// looks at the code instead, because a reader that quietly declined would pass every
/// other test in this file.
/// </para>
/// <para>
/// What is here is what the reader can write so far: recognition over kinds, with no value
/// kept. It grows one construct at a time and this file grows with it.
/// </para>
/// </remarks>
public sealed class ReaderTests
{
	/// <summary>A split grammar, which is what the reader is for: over kinds a rule's answer stands (§4).</summary>
	const string Lexical =
		"trivia = { ' '* }\n" +
		"namespace Lexical\n" +
		"{\n" +
		"\ttrivia = none\n" +
		"\tName = ['a'..'z']+\n" +
		"\tDigits = ['0'..'9']+\n" +
		"}\n";

	[Theory]
	[InlineData("a b")]
	[InlineData("a")]
	[InlineData("")]
	[InlineData("a b c")]
	public void A_sequence(string input)
	{
		Both("Start = Lexical.Name & Lexical.Name & eof", input);
	}

	[Theory]
	[InlineData("a")]
	[InlineData("1")]
	[InlineData("+")]
	public void A_choice_the_first_token_divides(string input)
	{
		Both("Start = (Lexical.Name | Lexical.Digits) & eof", input);
	}

	[Theory]
	[InlineData("")]
	[InlineData("a a a")]
	[InlineData("a 1")]
	public void A_repetition(string input)
	{
		Both("Start = Lexical.Name* & eof", input);
	}

	[Theory]
	[InlineData("a = 1")]
	[InlineData("a = 1 , b = 2")]
	[InlineData("a =")]
	public void A_rule_calling_a_rule(string input)
	{
		Both("Start = Pair & (',' & Pair)* & eof\nPair = Lexical.Name & '=' & Lexical.Digits", input);
	}

	[Theory]
	[InlineData("a 1")]
	[InlineData("a")]
	[InlineData("1")]
	public void A_choice_of_alternatives_that_begin_alike(string input)
	{
		Both("Start = (Lexical.Name & Lexical.Digits | Lexical.Name) & eof", input);
	}

	/// <summary>
	/// Alternatives that begin alike over more characters than a switch names: `Wide` begins
	/// with 426 of them, and `Latin` with 128 that `Wide` also begins with. Valued, so that the
	/// reader writes it: a recognition over characters alone is lowered instead.
	/// </summary>
	const string WideChoice =
		"Start : @int = w: Wide & '!' & eof => @(1) | l: Latin & '?' & eof => @(2) | '#' & w: Wide & eof => @(3)\n" +
		"Wide = ['a'..'z' | '\\u00C0'..'\\u024F']+\n" +
		"Latin = ['\\u0100'..'\\u017F']+\n";

	/// <summary>
	/// A choice too wide for a switch on its characters is found by a table of its groups,
	/// and reads what the alternatives tried in order read.
	/// </summary>
	[Theory]
	[InlineData("ab!")]
	[InlineData("\u0100\u0101!")]
	[InlineData("\u0100\u0101?")]
	[InlineData("\u0180?")]
	[InlineData("#ab")]
	[InlineData("#")]
	[InlineData("?")]
	[InlineData("")]
	[InlineData("ab?")]
	public void A_choice_too_wide_to_switch_on_is_found_by_a_table(string input)
	{
		var whole = WideChoice + "parse Start";

		Assert.Contains("RecognizeGroups", Written(whole, reader: true, lexical: false), StringComparison.Ordinal);
		Assert.Equal(Reads(whole, input, reader: false, lexical: false), Reads(whole, input, reader: true, lexical: false));
	}

	[Theory]
	[InlineData("a")]
	[InlineData("1")]
	public void A_lookahead(string input)
	{
		Both("Start = ?!Lexical.Digits & Lexical.Name & eof", input);
	}

	/// <summary>A value built from a captured rule and captured text.</summary>
	/// <remarks>
	/// A capture gathered across the turns of a repetition lives on the side stack until
	/// the rule ends, and the reader does not keep one yet, so there is none here.
	/// </remarks>
	[Theory]
	[InlineData("a b 1")]
	[InlineData("22")]
	[InlineData("a b")]
	public void A_value_built_from_captures(string input)
	{
		Same(Valued, input);
	}

	/// <summary>Two rules that keep a value, one built out of the other.</summary>
	const string Valued =
		"Start : @string = only: Value & eof => @(only)\n" +
		"Value : @string = a: Lexical.Name & b: Value => @(a + b) | c: Lexical.Digits => @(c)";

	/// <summary>A value built over a head the alternatives share.</summary>
	/// <remarks>
	/// <para>
	/// The normalizer reads a head every alternative captures under one name once, before
	/// the choice (<c>GrammarNormalizer.Factoring.cs</c>). What is left of each alternative
	/// is then a tail, and a tail written as a method of its own cannot see that head:
	/// it is a local of the method that called it. So the positions are handed over —
	/// by value where the tail only reads them, by reference where the tail captures
	/// something a construction after the choice reads.
	/// </para>
	/// <para>
	/// A literal for the shared head rather than a rule, because sharing has to be shown
	/// to be the same reading: a head that could match several lengths is not shared and
	/// <c>GRAM4016</c> says so instead.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData("let a let 1")]
	[InlineData("let 1")]
	[InlineData("let a")]
	[InlineData("1")]
	public void A_value_built_over_a_shared_head(string input)
	{
		Same(Shared, input);
	}

	/// <summary>Two alternatives that capture one head under one name, which is what lets it be shared.</summary>
	const string Shared =
		"Start : @string = only: Value & eof => @(only)" + Line +
		"Value : @string = k: \"let\" & a: Lexical.Name & b: Value => @(k + a)" +
		" | k: \"let\" & c: Lexical.Digits => @(k + c)";

	/// <summary>
	/// The same two alternatives, with tails the token in hand cannot tell apart — so that
	/// the choice between them is written as one attempt after another, each a method of its
	/// own, and the head has to be handed to it.
	/// </summary>
	/// <remarks>
	/// <see cref="Shared"/>'s tails begin with a name and a number, and a reader switches on
	/// that and writes each tail where it stands, the head's positions in scope and nothing
	/// handed anywhere. That is the better reading and not what this test is about.
	/// </remarks>
	const string SharedAlike =
		"Start : @string = only: Value & eof => @(only)" + Line +
		"Value : @string = k: \"let\" & a: Lexical.Name & b: Value => @(k + a)" +
		" | k: \"let\" & c: Lexical.Name => @(k + c)";

	/// <summary>That the head was handed over, and that the tail keeps what it caught.</summary>
	/// <remarks>
	/// One direction only. The head is read once and its positions are handed down by
	/// value; nothing comes back, because the alternative writes its own record where it
	/// stands — a <c>=&gt;</c> names its own slots and no sibling's, so there is nothing
	/// left for the choice above to build afterwards out of what the tail caught.
	/// </remarks>
	[Fact]
	public void The_reader_hands_a_shared_head_to_the_alternative()
	{
		var written = Written(Lexical + SharedAlike + Line + "parse Start", reader: true, carrier: CarrierKind.Deferred);
		var part    = Reading(written, "ReadPart0_Value");
		var head    = part.Substring(0, part.IndexOf(')'));

		// What the head is read into, which the tail did not read and only uses.
		Assert.Contains("int a0, int b0", head, StringComparison.Ordinal);

		// By value, because what the tail caught stays with the tail.
		Assert.DoesNotContain("ref int", head, StringComparison.Ordinal);

		// And the head is part of the record the tail writes for itself.
		Assert.Contains("ways.Put(a0, b0);", part, StringComparison.Ordinal);
	}


	/// <summary>A grammar that recurses carries a reading onto a new stack when this one runs low.</summary>
	/// <remarks>
	/// The probe is at the top of the rule a back edge re-enters and fires once in every
	/// sixty-four entries; where the runtime says the margin has gone, the reading is
	/// carried onto a stack of its own and goes on from that rule rather than being
	/// thrown away. What is asserted here is the shape of it, since the input that makes
	/// it fire is a hundred thousand brackets and belongs in a benchmark rather than a
	/// test (<c>--depth</c>).
	/// </remarks>
	[Trait("Stack", "small")]
	[Fact]
	public void A_reading_that_runs_the_stack_low_goes_on_over_a_new_one()
	{
		var written = Written(Lexical + Deep + Line + "parse Start", reader: true);

		// Probed at the rule and not at the call: on .NET 5 and later at every entry, by where the
		// entry stands against a floor the runtime's answers set (StackMarginTests reads it at the
		// margin), and below that once in Machine.Interval entries. Sixty-four stepped over the
		// budget at 5.40 KiB a level and killed the process, and so did 16. The arithmetic behind
		// both is held by StackFrameBudgetTests, not by this assertion, which only says the probes
		// are emitted. Three is Machine.Interval - 1, written out because Machine is internal to the
		// generator; if the interval moves, this fails and says which number it expected.
		Assert.Contains("if (StackLow_DotGram())", written, StringComparison.Ordinal);
		Assert.Contains("#if NET5_0_OR_GREATER", written, StringComparison.Ordinal);
		Assert.Contains(
			"return StackAt_DotGram() < this.stackFloor && !this.Room_DotGram();",
			written, StringComparison.Ordinal);
		Assert.Contains(
			"return (this.probes++ & 3) == 0 && !EnoughStack_DotGram();",
			written, StringComparison.Ordinal);

		// And what that asks is the framework's where the framework has it. The older pair
		// is what .NET Framework and netstandard2.0 answer with, which is why the emitted
		// helper exists rather than the call being written where it is made.
		Assert.Contains(
			"RuntimeHelpers.TryEnsureSufficientExecutionStack()", written, StringComparison.Ordinal);
		Assert.Contains(
			"RuntimeHelpers.EnsureSufficientExecutionStack()", written, StringComparison.Ordinal);
		Assert.Contains(
			"catch (global::System.InsufficientExecutionStackException)",
			written, StringComparison.Ordinal);

		// And carried over rather than given up on.
		Assert.Contains("Deepen_DotGram(pos, ", written, StringComparison.Ordinal);
		Assert.Contains("new global::System.Threading.Thread(deep.Loop, 16 * 1024 * 1024)", written, StringComparison.Ordinal);

		// Onto the thread the last hand-off went to while it lingers, rather than a new one each time.
		Assert.Contains("[global::System.ThreadStatic]", written, StringComparison.Ordinal);
		Assert.Contains("Take();", written, StringComparison.Ordinal);

		// How many it may take is the limits the parse began with, carried on its failure to every reading of it.
		Assert.Contains("reader.failure.Limits ??= Limits;", written, StringComparison.Ordinal);
		Assert.Contains("reader.stacksLeft = reader.failure.Limits.MaxExtraStacks;", written, StringComparison.Ordinal);
		Assert.Contains("deep.stacksLeft = this.stacksLeft - 1;", written, StringComparison.Ordinal);
	}

	/// <summary>
	/// And stops where the limits say, which start as what the author said was enough (LimitsTests runs it).
	/// </summary>
	[Trait("Stack", "small")]
	[Fact]
	public void A_reading_takes_no_more_stacks_than_it_was_allowed()
	{
		var result = GramCompiler.Compile(
			Lexical + Deep + Line + "parse Start",
			new GramCompilerOptions
			{
				ClassName     = "Grammar",
				CSharpScanner = RoslynCSharpScanner.Instance,
				Lexical       = true,
				Stacks        = 2,
			});

		var written = Assert.Single(result.Sources).Text;

		Assert.Contains("new ParserLimits(2)", written, StringComparison.Ordinal);
		Assert.Contains("if (this.stacksLeft == 0)", written, StringComparison.Ordinal);
	}

	/// <summary>
	/// What a host keeps for its actions outside the reading goes with a reading handed to another stack where the host
	/// implements the two hooks (docs/syntax.md §6.5), and stays behind where it does not: a thread-static field, with
	/// the context's flow suppressed or not, and handed afresh to a thread that took an earlier reading.
	/// </summary>
	[Fact]
	public void A_host_carries_its_own_state_onto_the_stack_a_reading_is_handed_to()
	{
		const string scoped =
			"\n#nullable enable\n" +
			"[global::System.ThreadStatic] static string? scope;\n" +
			"public static object? Scoped(string text, string? within, bool suppress)\n" +
			"{\n" +
			"\tscope = within;\n" +
			"\tvar flow = suppress ? global::System.Threading.ExecutionContext.SuppressFlow() : default;\n" +
			"\ttry { return TryParseStart(text).Value; }\n" +
			"\tfinally { scope = null; if (suppress) flow.Undo(); }\n" +
			"}\n" +
			"static string Tag(string name) { return (scope ?? \"-\") + name; }\n";
		const string hooks =
			"static partial void OnHandingOff(ref object? state) { state = scope; }\n" +
			"static partial void OnTakingOver(ref object? state) { var mine = scope; scope = (string?)state; state = mine; }\n";

		var grammar =
			"trivia = { ' '* }\nnamespace Lexical\n{\n\ttrivia = none\n\tName = ['a'..'z']+\n}\n" +
			"Start : @string = only: Value & eof => @(only)" + Line +
			"Value : @string = '(' & v: Value & ')' => @(v) | t: Lexical.Name => @(Tag(t))" + Line +
			"parse Start";
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Lexical       = true,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var source = Assert.Single(result.Sources).Text;

		Assert.Contains("static partial void OnHandingOff(ref object? state);", source, StringComparison.Ordinal);
		Assert.Contains("static partial void OnTakingOver(ref object? state);", source, StringComparison.Ordinal);

		var text = new string('(', 20_000) + "a" + new string(')', 20_000);

		// Without the hooks the name is read on the other stack, where the field says nothing: the hand-off happened.
		Assert.Equal(["-a", "-a", "-a", "-a"], Read(EmittedCode.Compile(source, declarationMembers: scoped)));

		// With them, each reading's own, one after another from one thread, so that the later ones go to the thread
		// the first was handed to while it lingers.
		Assert.Equal(["x:a", "y:a", "z:a", "-a"], Read(EmittedCode.Compile(source, declarationMembers: scoped + hooks)));

		object?[] Read(System.Reflection.Assembly assembly)
		{
			var method = assembly.GetType("Grammar")!.GetMethod("Scoped")!;
			var values = new object?[4];
			Exception? thrown = null;

			var thread = new System.Threading.Thread(() =>
			{
				try
				{
					values[0] = method.Invoke(null, [text, "x:", false]);
					values[1] = method.Invoke(null, [text, "y:", false]);
					values[2] = method.Invoke(null, [text, "z:", true]);
					values[3] = method.Invoke(null, [text, null, false]);
				}
				catch (Exception caught)
				{
					thrown = caught;
				}
			}, 256 * 1024);

			thread.Start();
			thread.Join();

			Assert.Null(thrown);

			return values;
		}
	}

	/// <summary>
	/// A hand-off hook that throws fails the reading with what it threw, whichever of the three calls it is: before
	/// the hand-off, as the other thread takes the reading, or as it gives its own state back. Nothing hangs, the
	/// thread the reading was handed to is not left claimed, and the next reading from the same thread works.
	/// </summary>
	[Theory]
	[InlineData(1, "handing")]
	[InlineData(2, "taking")]
	[InlineData(3, "giving back")]
	public void A_hand_off_hook_that_throws_fails_the_reading_and_leaves_no_thread_waiting(int failing, string message)
	{
		const string members =
			"\n#nullable enable\n" +
			"public static int Fail;\n" +
			"public static int Takes;\n" +
			"[global::System.ThreadStatic] static string? scope;\n" +
			"public static object? Scoped(string text, string? within)\n" +
			"{\n" +
			"\tscope = within;\n" +
			"\ttry { return TryParseStart(text).Value; }\n" +
			"\tfinally { scope = null; }\n" +
			"}\n" +
			"static string Tag(string name) { return (scope ?? \"-\") + name; }\n" +
			"static partial void OnHandingOff(ref object? state)\n" +
			"{\n" +
			"\tif (Fail == 1) throw new global::System.InvalidOperationException(\"handing\");\n" +
			"\tstate = scope;\n" +
			"}\n" +
			"static partial void OnTakingOver(ref object? state)\n" +
			"{\n" +
			"\tvar call = global::System.Threading.Interlocked.Increment(ref Takes);\n" +
			"\tif (Fail == 2 && call == 1) throw new global::System.InvalidOperationException(\"taking\");\n" +
			"\tif (Fail == 3 && call == 2) throw new global::System.InvalidOperationException(\"giving back\");\n" +
			"\tvar mine = scope; scope = (string?)state; state = mine;\n" +
			"}\n";

		var grammar =
			"trivia = { ' '* }\nnamespace Lexical\n{\n\ttrivia = none\n\tName = ['a'..'z']+\n}\n" +
			"Start : @string = only: Value & eof => @(only)" + Line +
			"Value : @string = '(' & v: Value & ')' => @(v) | t: Lexical.Name => @(Tag(t))" + Line +
			"parse Start";
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Lexical       = true,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var assembly  = EmittedCode.Compile(Assert.Single(result.Sources).Text, declarationMembers: members);
		var host      = assembly.GetType("Grammar")!;
		var scoped    = host.GetMethod("Scoped")!;
		var deep      = host.GetNestedType("Deep_DotGram", System.Reflection.BindingFlags.NonPublic)!;
		var lingering = deep.GetField("deepLingering", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
		var claim     = deep.GetField("deepState", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
		var text      = new string('(', 20_000) + "a" + new string(')', 20_000);

		object? before = null, after = null, thrown = null, worker = null;
		var state = -1;

		var thread = new System.Threading.Thread(() =>
		{
			before = Read(0, "x:");

			try
			{
				Read(failing, "y:");
			}
			catch (System.Reflection.TargetInvocationException caught)
			{
				thrown = caught.InnerException;
			}

			// The reading is back, so the thread it went to is waiting for the next, or gone: never still claimed.
			worker = lingering.GetValue(null);
			state  = worker is null ? -1 : (int)claim.GetValue(worker)!;
			after  = Read(0, "z:");
		}, 256 * 1024);

		thread.Start();

		Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "the readings did not come back");
		Assert.Equal("x:a", before);
		Assert.Equal(message, Assert.IsType<InvalidOperationException>(thrown).Message);
		Assert.NotNull(worker);
		Assert.NotEqual(1, state);
		Assert.Equal("z:a", after);

		object? Read(int fail, string within)
		{
			host.GetField("Fail")!.SetValue(null, fail);
			host.GetField("Takes")!.SetValue(null, 0);

			return scoped.Invoke(null, [text, within]);
		}
	}

	/// <summary>
	/// A thread whose hook failed to give the host's state back is not handed another reading: it still holds that
	/// state, which the hook here throws before it swaps. The two readings after the failure are not read on that thread's leftover state: what each gives back is
	/// the state of a thread that holds none.
	/// </summary>
	[Fact]
	public void A_thread_whose_hook_failed_to_give_the_state_back_reads_no_more()
	{
		const string members =
			"\n#nullable enable\n" +
			"public static bool Fail;\n" +
			"public static int Takes;\n" +
			"public static readonly global::System.Collections.Concurrent.ConcurrentQueue<string> Log = new global::System.Collections.Concurrent.ConcurrentQueue<string>();\n" +
			"[global::System.ThreadStatic] static string? scope;\n" +
			"public static object? Scoped(string text, string? within)\n" +
			"{\n" +
			"\tscope = within;\n" +
			"\ttry { return TryParseStart(text).Value; }\n" +
			"\tfinally { scope = null; }\n" +
			"}\n" +
			"static string Tag(string name) { return (scope ?? \"-\") + name; }\n" +
			"static partial void OnHandingOff(ref object? state) { state = scope; }\n" +
			"static partial void OnTakingOver(ref object? state)\n" +
			"{\n" +
			"\tvar call = global::System.Threading.Interlocked.Increment(ref Takes);\n" +
			"\tLog.Enqueue(call + \" \" + global::System.Environment.CurrentManagedThreadId + \" \" + ((string?)state ?? \"none\"));\n" +
			"\tif (Fail && call == 2) throw new global::System.InvalidOperationException(\"giving back\");\n" +
			"\tvar mine = scope; scope = (string?)state; state = mine;\n" +
			"}\n";

		var grammar =
			"trivia = { ' '* }\nnamespace Lexical\n{\n\ttrivia = none\n\tName = ['a'..'z']+\n}\n" +
			"Start : @string = only: Value & eof => @(only)" + Line +
			"Value : @string = '(' & v: Value & ')' => @(v) | t: Lexical.Name => @(Tag(t))" + Line +
			"parse Start";
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Lexical       = true,
		});

		EmittedCode.Quiet(result.Diagnostics);

		var host   = EmittedCode.Compile(Assert.Single(result.Sources).Text, declarationMembers: members).GetType("Grammar")!;
		var scoped = host.GetMethod("Scoped")!;
		var log    = (System.Collections.Concurrent.ConcurrentQueue<string>)host.GetField("Log")!.GetValue(null)!;
		var text   = new string('(', 20_000) + "a" + new string(')', 20_000);
		var values = new List<object?>();
		var calls  = new List<string[]>();

		var thread = new System.Threading.Thread(() =>
		{
			foreach (var (within, fail) in new[] { ("w:", true), ("x:", false), ("y:", false) })
			{
				host.GetField("Fail")!.SetValue(null, fail);
				host.GetField("Takes")!.SetValue(null, 0);

				try
				{
					values.Add(scoped.Invoke(null, [text, within]));
				}
				catch (System.Reflection.TargetInvocationException caught)
				{
					values.Add(caught.InnerException?.Message);
				}

				calls.Add([.. log]);
				log.Clear();
			}
		}, 256 * 1024);

		thread.Start();

		Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "the readings did not come back");
		Assert.Equal(["giving back", "x:a", "y:a"], values);

		// Each reading's first call is handed its own state, and the second gives back what the thread had: nothing.
		// A thread that kept the failed reading's state would give that back instead, so this tells the threads apart
		// without comparing their ids, which the pool and the runtime are free to reuse.
		static (string Thread, string Handed) Call(string line, int call)
		{
			var parts = line.Split(' ');

			Assert.Equal(call.ToString(System.Globalization.CultureInfo.InvariantCulture), parts[0]);

			return (parts[1], parts[2]);
		}

		var failed = Call(calls[0][0], 1);

		Assert.Equal("w:", failed.Handed);

		foreach (var (reading, within) in new[] { (1, "x:"), (2, "y:") })
		{
			var taken = Call(calls[reading][0], 1);
			var given = Call(calls[reading][1], 2);

			Assert.Equal(within, taken.Handed);
			Assert.Equal("none", given.Handed);
		}
	}

	/// <summary>A rule that reaches itself, which is what makes a reading able to run out of stack.</summary>
	const string Deep =
		"Start : @string = only: Value & eof => @(only)" + Line +
		"Value : @string = '(' & v: Value & ')' => @(v) | t: Lexical.Name => @(t)";

	/// <summary>A capture gathered across the turns of a repetition.</summary>
	/// <remarks>
	/// A list. Each turn pushes what it kept onto the tape and the record collects
	/// everything pushed since it began — and the tape is shared by every method of the
	/// rule, so nothing has to be handed between them. What a turn that failed pushed is
	/// not the rule's, so the caller puts the tape back.
	/// </remarks>
	[Theory]
	[InlineData("a")]
	[InlineData("a b")]
	[InlineData("a b c")]
	[InlineData("")]
	public void A_capture_gathered_across_turns(string input)
	{
		Same(
			"Start : @string = only: List & eof => @(only)" + Line +
			"List : @string = first: Lexical.Name & rest: Lexical.Name*" +
			" => @(first + string.Concat(rest))",
			input);
	}

	/// <summary>The same, where each turn keeps a record rather than a run of text.</summary>
	[Theory]
	[InlineData("a")]
	[InlineData("a, 1")]
	[InlineData("a, 1, 2")]
	public void A_record_gathered_across_turns(string input)
	{
		Same(
			"Start : @string = only: List & eof => @(only)" + Line +
			"List : @string = first: Lexical.Name & rest: Tail* => @(first + string.Concat(rest))" + Line +
			"Tail : @string = ',' & one: Lexical.Digits => @(one)",
			input);
	}

	/// <summary>A left-recursive rule, which is a base and a loop of steps over it.</summary>
	/// <remarks>
	/// The normalizer rewrites <c>E = E + T | T</c> into the base and a loop of tails, and
	/// each tail takes the value built so far under the name it captured the rule by. That
	/// value is one local, written after every record the rule makes and read by the next
	/// step — and the rule's body and its parts are separate methods here, so it is handed
	/// between them by reference.
	/// </remarks>
	[Theory]
	[InlineData("1")]
	[InlineData("1 + 2")]
	[InlineData("1 + 2 + 3")]
	[InlineData("1 + 2 * 3")]
	[InlineData("1 +")]
	public void A_rule_that_folds(string input)
	{
		Same(Folded, input);
	}

	/// <summary>Two levels of a ladder, both left-recursive.</summary>
	const string Folded =
		"Start : @string = only: Sum & eof => @(only)" + Line +
		"Sum : @string = l: Sum & '+' & r: Product => @(l + \"+\" + r) | one: Product => @(one)" + Line +
		"Product : @string = l: Product & '*' & r: Lexical.Digits => @(l + \"*\" + r)" +
		" | one: Value => @(one)" + Line +
		"Value : @string = a: Lexical.Digits => @(a) | b: Lexical.Name => @(b)";

	/// <summary>That the reader wrote the fold, and not the rendering it stands beside.</summary>
	[Fact]
	public void The_reader_writes_the_value_so_far_into_a_step()
	{
		var written = Written(Lexical + Folded + Line + "parse Start", reader: true, carrier: CarrierKind.Deferred);

		// The base is the rule's own method and the steps are the loop's parts, so the
		// value so far is written into a step and handed to it.
		Assert.Contains(
			"ref int fold", Reading(written, "ReadPart0_Sum"), StringComparison.Ordinal);
		Assert.Contains(
			"ways.Put(fold);", Reading(written, "ReadPart0_Sum"), StringComparison.Ordinal);
		Assert.DoesNotContain("goto", Reading(written, "Read_Sum"), StringComparison.Ordinal);
		Assert.DoesNotContain("goto", Reading(written, "ReadPart0_Sum"), StringComparison.Ordinal);
	}

	/// <summary>A value the alternative that failed had already begun to build.</summary>
	/// <remarks>
	/// <c>Pair</c> writes its record and then <c>Item</c>'s first alternative fails on what
	/// follows, so the second one builds over a tape that is not empty. Nothing of the
	/// abandoned record may reach the answer.
	/// </remarks>
	[Theory]
	[InlineData("a 1")]
	[InlineData("a")]
	[InlineData("1")]
	public void A_value_left_behind_by_an_alternative_that_failed(string input)
	{
		Same(
			"Start : @string = only: Item & eof => @(only)" + Line +
			"Item : @string = x: Pair & Lexical.Digits => @(x) | y: Lexical.Name => @(y)" + Line +
			"Pair : @string = n: Lexical.Name => @(n)",
			input);
	}

	/// <summary>One line of a grammar written as one string.</summary>
	const string Line = "\n";

	/// <summary>That the reader wrote the one that keeps a value too.</summary>
	[Fact]
	public void The_reader_writes_no_jumps_where_it_keeps_a_value()
	{
		var written = Written(Lexical + Valued + "\nparse Start", reader: true, carrier: CarrierKind.Deferred);

		Assert.Contains("ways.Begin", Reading(written, "Read_Value"), StringComparison.Ordinal);

		// But one: `Value` reaches itself, so the reader remembers where it failed, and every failure
		// in it goes through the one place that does (Machine.Memo.cs).
		Assert.DoesNotContain(
			"goto", Reading(written, "Read_Value").Replace("goto Failed;", "", StringComparison.Ordinal), StringComparison.Ordinal);
	}

	/// <summary>A run that swallowed what came after it hands a character back.</summary>
	/// <remarks>
	/// Over characters a rule's answer does not stand: <c>['a'..'z']+</c> takes all three
	/// of <c>aaa</c>, the <c>'a'</c> after it has nothing left, and the run has to be asked
	/// for a shorter reading. That is the tape, and here it is a loop.
	/// </remarks>
	[Theory]
	[InlineData("aaa")]
	[InlineData("a")]
	[InlineData("ab")]
	[InlineData("")]
	public void A_run_gives_a_character_back(string input)
	{
		Characters("Start = ['a'..'z']+ & 'a' & eof", input);
	}

	/// <summary>And gives back as many as it has to.</summary>
	[Theory]
	[InlineData("aaaa")]
	[InlineData("aaa")]
	[InlineData("aa")]
	public void A_run_gives_back_as_many_as_it_must(string input)
	{
		Characters("Start = ['a'..'z']* & 'a' & 'a' & 'a' & eof", input);
	}

	/// <summary>An alternative that matched gives way to the next one.</summary>
	/// <remarks>
	/// Both alternatives read <c>a</c>, so the first matches wherever the second would,
	/// and only what follows the choice can tell them apart. The tape is what lets the
	/// second be reached at all.
	/// </remarks>
	[Theory]
	[InlineData("ab")]
	[InlineData("ac")]
	[InlineData("ad")]
	public void An_alternative_gives_way_to_the_next(string input)
	{
		Characters("Start = ('a' & 'b' | 'a' & 'c') & eof", input);
	}

	/// <summary>A run inside an alternative, given back after the choice moved on.</summary>
	[Theory]
	[InlineData("aab")]
	[InlineData("aac")]
	[InlineData("ac")]
	public void A_run_inside_an_alternative(string input)
	{
		Characters("Start = (['a'..'z']+ & 'b' | ['a'..'z']+ & 'c') & eof", input);
	}

	/// <summary>A look decides once, and what it decided is not reopened.</summary>
	[Theory]
	[InlineData("abc")]
	[InlineData("xbc")]
	public void A_look_over_characters(string input)
	{
		Characters("Start = ?!'x' & ['a'..'z']+ & eof", input);
	}

	/// <summary>One rule calling another, each with a way back of its own.</summary>
	[Theory]
	[InlineData("aaa")]
	[InlineData("aab")]
	[InlineData("ab")]
	public void A_rule_over_characters_calling_a_rule(string input)
	{
		Characters("Start = Run & 'a' & eof\nRun = ['a'..'z']+", input);
	}

	/// <summary>
	/// Shapes that make the tape work, each against every input, both ways.
	/// </summary>
	/// <remarks>
	/// The cases above are one defect each. This one is the opposite: nothing here is aimed
	/// at anything, and what it is for is the combinations nobody thought of — a run inside
	/// an alternative inside a rule called from a run, and the like. Every grammar is asked
	/// every input, and the two renderings have to agree about all of them.
	/// </remarks>
	[Theory]
	[InlineData("Start = ['a'..'b']+ & 'a' & 'b' & eof")]
	[InlineData("Start = ['a'..'b']* & ['a'..'b']* & 'a' & eof")]
	[InlineData("Start = (['a'..'b']+ | 'a') & ['a'..'b']+ & eof")]
	[InlineData("Start = ('a' & 'a' | 'a') & ['a'..'b']+ & 'b' & eof")]
	[InlineData("Start = Run & Run & eof\nRun = ['a'..'b']+")]
	[InlineData("Start = Run & 'b' & eof\nRun = ['a'..'b']+ | 'a' & 'a'")]
	[InlineData("Start = (Run & 'b' | Run & 'a') & eof\nRun = ['a'..'b']*")]
	[InlineData("Start = ?!('a' & 'a') & ['a'..'b']+ & 'a' & eof")]
	[InlineData("Start = ['a'..'b']{1,3} & 'a' & eof")]
	[InlineData("Start = ('a' | 'b')+ & 'b' & eof")]
	[InlineData("Start = ('a' & 'b')* & 'a' & eof")]
	[InlineData("Start = ('a' & 'b' | 'a')+ & 'b' & eof")]
	[InlineData("Start = Pair* & 'a' & eof" + Line + "Pair = 'a' & 'b' | 'a' & 'a'")]
	[InlineData("Start = ('a'* & 'b')* & 'a' & eof")]
	[InlineData("Start = ('a' | 'a' & 'b')* & ['a'..'b']+ & eof")]
	[InlineData("Start = ('a' & 'b'){1,2} & 'a' & eof")]
	[InlineData("Start = (('a' | 'b') & 'a')* & 'b' & eof")]
	[InlineData("Start = (Run & 'b')* & 'a' & eof" + Line + "Run = ['a'..'b']+")]
	[InlineData("Start = ('a' & ['a'..'b']*)+ & 'b' & eof")]
	public void Every_input_reads_the_same_both_ways(string grammar)
	{
		// A grammar the reader declined would compare the old rendering with itself and
		// pass without reading a thing. Asked of the reader's method and not of the way back
		// it may write beside it (`Read_Start_Body`): `('a' & 'b')* & 'a'` gives no completed
		// turn back — the turn that begins as the stop does goes on with 'b', which nothing
		// after the stop begins with — and is read without one.
		Assert.Contains(
			"Read_Start(",
			Written(grammar + Line + "parse Start", reader: true, lexical: false),
			StringComparison.Ordinal);

		// At push depth three characters, half the inputs; the four are read every night.
		var longest = TestDepth.Count($"{nameof(ReaderTests)}.{nameof(Every_input_reads_the_same_both_ways)}/{grammar}", 4, push: 3, "characters at most");

		foreach (var input in Inputs(longest))
			Characters(grammar, input);
	}

	/// <summary>Everything up to <paramref name="longest"/> characters of <c>a</c> and <c>b</c>, and a stray one.</summary>
	static IEnumerable<string> Inputs(int longest)
	{
		yield return "";
		yield return "c";

		for (var length = 1; length <= longest; length++)
			for (var n = 0; n < 1 << length; n++)
			{
				var one = new char[length];

				for (var at = 0; at < length; at++)
					one[at] = (n >> at & 1) == 0 ? 'a' : 'b';

				yield return new string(one);
			}
	}

	/// <summary>
	/// The same grammar read both ways over characters, and the same answer out of both.
	/// </summary>
	/// <remarks>
	/// No <c>Lexical</c>: what is being read here is the input itself, which is the half
	/// the reader learned last.
	/// </remarks>
	static void Characters(string grammar, string input)
	{
		var whole = grammar + "\nparse Start";

		Assert.Equal(
			Reads(whole, input, reader: false, lexical: false),
			Reads(whole, input, reader: true, lexical: false));
	}

	/// <summary>That the reader wrote the half that reads characters too.</summary>
	[Fact]
	public void The_reader_writes_no_jumps_over_characters()
	{
		var grammar = "Start = (['a'..'z']+ & 'b' | ['a'..'z']+ & 'c') & eof\nparse Start";
		var written = Written(grammar, reader: true, lexical: false);

		Assert.DoesNotContain("goto", Reading(written, "Read_Start"), StringComparison.Ordinal);
		Assert.DoesNotContain("goto", Reading(written, "ReadBody_Start"), StringComparison.Ordinal);
		Assert.Contains("ways.Retry", Reading(written, "Read_Start"), StringComparison.Ordinal);
	}

	/// <summary>
	/// That the reader wrote it, and not the rendering it stands beside.
	/// </summary>
	/// <remarks>
	/// Every other test here passes if the reader declines and the old rendering answers
	/// for it, which is exactly the failure that would go unnoticed. A jump is the thing
	/// the reader exists not to write, so counting them says which one ran.
	/// </remarks>
	[Fact]
	public void The_reader_writes_no_jumps()
	{
		var grammar =
			"Start = Pair & (',' & Pair)* & eof\n" +
			"Pair = Lexical.Name & '=' & Value\n" +
			"Value = Lexical.Digits & Lexical.Name | Lexical.Digits | Lexical.Name";
		var written = Written(Lexical + grammar + "\nparse Start", reader: true);

		// The lexer is one automaton and jumps between its states; what is looked at is the
		// reader.
		Assert.DoesNotContain("goto", Reading(written, "Read_Start"), StringComparison.Ordinal);
		Assert.DoesNotContain("goto", Reading(written, "Read_Value"), StringComparison.Ordinal);
	}

	/// <summary>One method out of an emitted file, by its braces.</summary>
	static string Reading(string source, string name)
	{
		// A rule's reader is a member of the reader struct; the entry it is reached through
		// is a static method of the host. Either is what a test wants to read.
		var at = source.IndexOf("public int " + name + "(", StringComparison.Ordinal);

		if (at < 0)
			at = source.IndexOf("static int " + name + "(", StringComparison.Ordinal);

		Assert.True(at >= 0, name + " is not in the emitted file.");

		var depth = 0;

		for (var i = at; i < source.Length; i++)
		{
			depth += source[i] == '{' ? 1 : source[i] == '}' ? -1 : 0;

			if (depth == 0 && source[i] == '}')
				return source.Substring(at, i - at + 1);
		}

		return source.Substring(at);
	}

	/// <summary>
	/// The same grammar both ways, and the same value out of both.
	/// </summary>
	/// <remarks>
	/// What two renderings agreeing actually means: not that they said yes to the same
	/// inputs, but that they built the same thing out of them.
	/// </remarks>
	static void Same(string grammar, string input)
	{
		var whole = Lexical + grammar + "\nparse Start";

		Assert.Equal(Built(whole, input, reader: false), Built(whole, input, reader: true));
	}

	/// <summary>A refusal inside a lookahead: the reader and the engine name the same position.</summary>
	/// <remarks>
	/// <para>
	/// A look is read and given back whatever it says, so what it refuses on the way is not the
	/// parse's refusal. The engine never recorded it. The reader did: the count meant to keep it
	/// quiet had not been kept since the direct path went, so on <c>(a)b</c> it named the look's
	/// refusal at 3, where it wanted <c>=&gt;</c>, instead of the parse's at 1. The shape is
	/// ExpressionParser's lambda head: the look reads a rule with a guard of its own, whose
	/// method is what records.
	/// </para>
	/// <para>
	/// <c>Nested</c> calls itself so that the grammar cannot be lowered to one flat method,
	/// which reads no look and would pass this whatever the reader did; the test checks the
	/// emitted text for which rendering it got.
	/// </para>
	/// </remarks>
	[Theory]
	[InlineData("(a)b")]
	[InlineData("(a) => b")]
	[InlineData("(1)")]
	[InlineData("([1])")]
	[InlineData("(if) => b")]
	public void Reader_and_engine_agree_on_a_refusal_inside_a_lookahead(string input)
	{
		const string Grammar = Lexical +
			"Id = ?!\"if\" & Lexical.Name\n" +
			"Nested = Lexical.Digits | '[' & Nested & ']'\n" +
			"Start = ?=('(' & Id & ')' & \"=>\") & '(' & Id & ')' & \"=>\" & Id\n" +
			"      | '(' & Nested & ')'\n" +
			"parse Start";

		(bool IsSuccess, long Position) Refused(bool reader)
		{
			var written = Written(Grammar, reader);

			Assert.Equal(reader, written.Contains("ref struct Reader_", StringComparison.Ordinal));

			var match = EmittedCode.Match(EmittedCode.Compile(written), "Grammar", "TryParseStart", input);

			return (match.IsSuccess, match.Position);
		}

		var engine = Refused(reader: false);

		Assert.Equal(engine, Refused(reader: true));

		if (input == "(a)b")
			Assert.Equal((false, 1L), engine);
	}

	/// <summary>
	/// Literals holding the characters C# ends a line at inside a literal — U+0085, U+2028,
	/// U+2029 — are written as escapes (CSharpEmitter.Quoted and Char), so that the file compiles,
	/// and read and refused alike in both renderings.
	/// </summary>
	[Theory]
	[InlineData("a\u0085b")]
	[InlineData("a\u2028b")]
	[InlineData("\u2029")]
	[InlineData("a\u2028x")]
	[InlineData("a")]
	public void Line_ends_inside_a_literal_are_written_as_escapes(string input)
	{
		const string Grammar =
			"Start = Word | '(' & Start & ')'\n" +
			"Word = \"a\\u0085b\" | \"a\\u2028b\" | '\\u2029'\n" +
			"parse Start";

		(bool IsSuccess, long Position, string? Error) Read(bool reader)
		{
			var match = EmittedCode.Match(
				EmittedCode.Compile(Written(Grammar, reader, lexical: false)), "Grammar", "TryParseStart", input);

			return (match.IsSuccess, match.Position, match.Error);
		}

		Assert.Equal(Read(reader: false), Read(reader: true));
	}

	/// <summary>A literal refused where the input stops fitting it, by the reader as by the engine.</summary>
	/// <remarks>
	/// The refusal is where the parse refused: four characters into <c>abcxyz</c> on
	/// <c>abcxef</c>, not at the literal's start, which is where the reader used to put it while
	/// the engine and flat said four (found by expr). And input that ends inside a literal is
	/// input that ran out, which the reader did not say. <c>Start</c> calls itself so that the
	/// grammar is not lowered to one flat method; the emitted text is checked for the reader.
	/// </remarks>
	[Theory]
	[InlineData("abcxef")]
	[InlineData("abcdez")]
	[InlineData("[abcxyq]")]
	[InlineData("abc")]
	[InlineData("[abcde")]
	public void A_literal_is_refused_where_it_stops_fitting(string input)
	{
		const string Grammar =
			"Start = Word | '[' & Start & ']'\n" +
			"Word = \"abcdef\" | \"abcxyz\"\n" +
			"parse Start";

		(bool IsSuccess, long Position, string? Error) Refused(bool reader)
		{
			var written = Written(Grammar, reader, lexical: false);

			Assert.Equal(reader, written.Contains("ref struct Reader_", StringComparison.Ordinal));

			var match = EmittedCode.Match(EmittedCode.Compile(written), "Grammar", "TryParseStart", input);

			return (match.IsSuccess, match.Position, match.Error);
		}

		Assert.Equal(Refused(reader: false), Refused(reader: true));
	}

	static string Built(string grammar, string input, bool reader)
	{
		var match = EmittedCode.Match(
			EmittedCode.Compile(Written(grammar, reader)), "Grammar", "TryParseStart", input);

		return match.IsSuccess ? match.Value?.ToString() ?? "<null>" : "<refused>";
	}

	static void Both(string grammar, string input)
	{
		var whole = Lexical + grammar + "\nparse Start";

		Assert.Equal(Reads(whole, input, reader: false), Reads(whole, input, reader: true));
	}

	static bool Reads(string grammar, string input, bool reader, bool lexical = true)
	{
		return EmittedCode
			.Match(
				EmittedCode.Compile(Written(grammar, reader, lexical)), "Grammar", "TryParseStart", input)
			.IsSuccess;
	}

	/// <param name="carrier">
	/// The generator's own choice unless a test is about what one carrier writes: a test that
	/// reads the tape's calls out of the source has to be given the tape.
	/// </param>
	static string Written(string grammar, bool reader, bool lexical = true, CarrierKind carrier = CarrierKind.Auto)
	{
		var result = GramCompiler.Compile(
			grammar,
			new GramCompilerOptions
			{
				ClassName     = "Grammar",
				CSharpScanner = RoslynCSharpScanner.Instance,
				Lexical       = lexical,
				Direct        = reader,
				Carrier       = carrier,
			});

		Assert.DoesNotContain(result.Diagnostics, one => one.Severity == GramSeverity.Error);

		return result.Sources[0].Text;
	}
}
