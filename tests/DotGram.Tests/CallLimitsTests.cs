using System;
using System.IO;
using System.Reflection;
using System.Threading;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The limits of one call (<c>Limited_DotGram_&lt;Name&gt;</c>, <c>LimitedTry_DotGram_&lt;Name&gt;</c>): what code beside a
/// grammar hands the generated forms where it keeps limits of its own rather than the class's. Each is held against a
/// class setting it differs from, so that the one the reading obeys is the one it was handed; null is the class's.
/// </summary>
public sealed class CallLimitsTests
{
	/// <summary>
	/// A nest deeper than a stack: fewer stacks than it needs, handed to the call, stop it where the class allows any
	/// number, and any number handed to the call lets it through where the class allows too few. Over every form of a
	/// whole reading and from a position.
	/// </summary>
	/// <remarks>
	/// How many stacks the nest takes is not a property of the code, and no run is held to a count read on another.
	/// A stack is as large as the operating system makes it: on Linux the C library gives a new thread a stack an
	/// ended thread left behind when that is up to four times the size asked for, so the 16 MiB a reading asks for
	/// can be 64 MiB, and the nest then takes fewer stacks whenever a test beside this one has just ended a thread
	/// with a large stack. So each run is held to what its limit means for that run alone: it takes no more stacks
	/// than the limit allows, and where it is refused it took every one it was allowed, so that the limit and nothing
	/// else refused it. The answer itself is fixed only where no stack size can change it: none allowed, one allowed
	/// (the nest needs more than a 1 MiB stack and a 64 MiB one hold), and any number.
	/// </remarks>
	[Trait("Stack", "small")]
	[Theory]
	[InlineData("Parse")]
	[InlineData("Try")]
	[InlineData("TryValue")]
	[InlineData("At")]
	[InlineData("Window")]
	public void The_call_s_limits_bound_the_stacks_a_parse_takes(string form)
	{
		var host = Deep();

		// The class allows any number, and so does a call that says nothing; the call one or none.
		Call(host, "SetStacks", int.MaxValue);

		var taken = Expect(Depth, host, form, null, int.MaxValue, "A call that says nothing, over a class that allows any number");

		Assert.True(taken >= 2, $"the nest took {taken} extra stacks");

		Expect("deep", host, form, 1, 1, "A call that allows one, over a class that allows any number");
		Expect("deep", host, form, 0, 0, "A call that allows none, over a class that allows any number");

		// The class one; the call any number, then two, which bound the run whether or not they are enough.
		Call(host, "SetStacks", 1);
		Expect(Depth, host, form, int.MaxValue, int.MaxValue, "A call that allows any number, over a class that allows one");
		Expect(null, host, form, 2, 2, "A call that allows two, over a class that allows one");
		Expect("deep", host, form, null, 1, "A call that says nothing, over a class that allows one");

		// The class none.
		Call(host, "SetStacks", 0);
		Expect("deep", host, form, null, 0, "A call that says nothing, over a class that allows none");
		Expect(Depth, host, form, int.MaxValue, int.MaxValue, "A call that allows any number, over a class that allows none");
	}

	/// <summary>
	/// A buffered parse holds no more than the call's limits say where the call passes no <c>maxBufferedInputLength</c>, whatever
	/// the class's say; <c>maxBufferedInputLength</c> still wins over both, and null is the class's.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void The_call_s_limits_bound_what_a_buffered_parse_holds(bool bytes)
	{
		var host = Buffered();

		// The class holds four, which a record of ten exceeds; the call raises it.
		Assert.Contains("more than 4 retained", Refused(host, bytes, null, null), StringComparison.Ordinal);
		Assert.Equal(10, Call(host, "Rows", bytes, 64, null));

		// The class raised; the call lowers it.
		Call(host, "SetRetained", 64);
		Assert.Contains("more than 3 retained", Refused(host, bytes, 3, null), StringComparison.Ordinal);
		Assert.Equal(10, Call(host, "Rows", bytes, null, null));

		// What the call passes as maxBufferedInputLength wins over the limits it is handed.
		Assert.Equal(10, Call(host, "Rows", bytes, 3, 64));
		Assert.Contains("more than 5 retained", Refused(host, bytes, 64, 5), StringComparison.Ordinal);
	}

	/// <summary>
	/// The same through the lazy forms over a reader, which hand the limits on to the iterator they return.
	/// </summary>
	[Fact]
	public void The_call_s_limits_bound_what_a_buffered_find_holds()
	{
		var host = Buffered();

		Assert.Contains("more than 4 retained", Assert.IsType<IOException>(Thrown(() => Call(host, "Found", (object?)null))).Message, StringComparison.Ordinal);
		Assert.Equal(1, Call(host, "Found", 64));

		Call(host, "SetRetained", 64);
		Assert.Contains("more than 3 retained", Assert.IsType<IOException>(Thrown(() => Call(host, "Found", 3))).Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// A reading that shares the host's limits takes the host's for a call too: one value bounds a call of any reading
	/// of the class, and the setting of the class stays as it was.
	/// </summary>
	[Trait("Stack", "small")]
	[Fact]
	public void A_reading_sharing_the_host_s_limits_takes_the_host_s_for_a_call()
	{
		const string Grammar = "Row : @int = t: ['a'..'z']+ & ';' => @(t.Length)\\nRows : @int[] = Row*\\nparse Rows as All stream";

		var assembly = GeneratorDriverTests.Build(
			$"[DotGram.Gram(\"{Grammar}\", MaxBufferedInputLength = 4)]\n" +
			"[DotGram.GramParserVariant(\"Deferred\", Carrier = DotGram.GramCarrier.Deferred)]\n" +
			"public static partial class Host\n" +
			"{\n" +
			"\tpublic static int Rows(int retained)\n" +
			"\t{\n" +
			"\t\tvar limits = ParserLimits.Default.WithMaxBufferedInputLength(retained);\n" +
			"\n" +
			"\t\treturn Deferred.LimitedTry_DotGram_All(limits, new System.IO.StringReader(\"abcdefghij;\"), null, null).Value[0];\n" +
			"\t}\n" +
			"}\n");
		var host = assembly.GetType("Host")!;

		Assert.Null(host.GetNestedType("Deferred")!.GetNestedType("ParserLimits"));
		Assert.Equal(10, Call(host, "Rows", 64));
		Assert.Contains("more than 3 retained", Assert.IsType<IOException>(Thrown(() => Call(host, "Rows", 3))).Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// How deep the nest is: deeper than the first stack and one extra stack hold, however large the operating system
	/// makes them. Read by the methods of <see cref="Deep"/>, a level takes 168 bytes on Linux and more on Windows, so
	/// the nest is about 96 MiB of frames, half as much again as the most those two can hold: the run asks for 256 KiB
	/// and a reading moves to 16 MiB, and either can be given four times that.
	/// </summary>
	const int Depth = 600_000;

	static readonly string Nest = new string('(', Depth) + "a" + new string(')', Depth);

	/// <summary>
	/// The members the tests call the generated class through, written beside it as code that wraps it would be.
	/// </summary>
	const string DeepMembers = """

		#nullable enable
		public static int Handed;

		public static void SetStacks(int most)
		{
			Limits = Limits.WithMaxExtraStacks(most);
		}

		public static readonly global::System.Collections.Concurrent.ConcurrentQueue<string> Trail = new global::System.Collections.Concurrent.ConcurrentQueue<string>();

		static partial void OnHandingOff(ref object? state)
		{
			global::System.Threading.Interlocked.Increment(ref Handed);

			byte here = 0;

			var thread  = global::System.Threading.Thread.CurrentThread;
			var address = (ulong)(long)global::System.Runtime.CompilerServices.Unsafe.ByteOffset(ref global::System.Runtime.CompilerServices.Unsafe.NullRef<byte>(), ref here);
			var enough  = global::System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack();

			Trail.Enqueue(
				"hand-off " + Handed + ": managed thread " + thread.ManagedThreadId + ", pool thread " + thread.IsThreadPoolThread +
				", stack address 0x" + address.ToString("x") + ", the runtime still finds room for another probe: " + enough);
		}

		public static object Run(string form, string text, int? stacks)
		{
			var limits = stacks is int most ? ParserLimits.Default.WithMaxExtraStacks(most) : null;

			try
			{
				switch (form)
				{
					case "Parse":
						return Limited_DotGram_ParseStart(limits, text);
					case "Try":
						return LimitedTry_DotGram_ParseStart(limits, text).Value;
					case "TryValue":
						return LimitedTry_DotGram_ParseStart(limits, text, out var value) ? (object)value : "refused";
					case "At":
						return LimitedTry_DotGram_ParseStart(limits, text, 0).Value;
					default:
						return LimitedTry_DotGram_ParseStart(limits, text, 0, text.Length).Value;
				}
			}
			catch (global::System.InsufficientExecutionStackException)
			{
				return "deep";
			}
		}
		""";

	/// <summary>A grammar that recurses, read by methods that take another stack where theirs runs low.</summary>
	static Type Deep()
	{
		var grammar =
			"trivia = { ' '* }\nnamespace Lexical\n{\n\ttrivia = none\n\tName = ['a'..'z']+\n}\n" +
			"Start : @int = only: Value => @(only)\n" +
			"Value : @int = '(' & v: Value & ')' => @(v + 1) | Lexical.Name => @(0)\n" +
			"positional parse Start";
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Lexical       = true,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(Assert.Single(result.Sources).Text, declarationMembers: DeepMembers).GetType("Grammar")!;
	}

	/// <summary>
	/// A run of the nest held to what its limit means: it takes no more stacks than <paramref name="allowed"/>, and an
	/// answer of "deep" comes only once it has taken all of them; where <paramref name="expected"/> is not null, the
	/// answer is that too. Answers with the stacks the run took.
	/// </summary>
	/// <remarks>
	/// The run is held to nothing a stack size decides, so a miss is the limit's: it says what the run took and how
	/// each stack stood when it was handed on from.
	/// </remarks>
	static int Expect(object? expected, Type host, string form, int? stacks, int allowed, string what)
	{
		var trail = (System.Collections.Concurrent.ConcurrentQueue<string>)host.GetField("Trail")!.GetValue(null)!;
		var field = host.GetField("Handed")!;

		trail.Clear();
		field.SetValue(null, 0);

		var answer = Run(host, form, stacks);
		var taken  = (int)field.GetValue(null)!;

		var miss =
			answer is not ("deep" or Depth)               ? "the answer is neither the depth nor deep" :
			taken > allowed                               ? $"it took more stacks than the {allowed} allowed" :
			Equals(answer, "deep") && taken != allowed    ? $"it was refused after {taken} of the {allowed} stacks allowed" :
			expected != null && !Equals(expected, answer) ? $"expected {expected}" :
			null;

		if (miss is null)
			return taken;

		Assert.Fail(
			$"{what}: form {form}, limit {(stacks?.ToString() ?? "the class's")}, got {answer} after taking {taken} stacks: {miss}.\n" +
			string.Join("\n", trail));

		return taken;
	}

	/// <summary>The stack the thread a reading starts on is made with, so that it runs low early and the reading moves.</summary>
	const int RunStackSize = 256 * 1024;

	/// <summary>Reads the nest on a thread whose stack runs low early, so that the reading moves.</summary>
	static object? Run(Type host, string form, int? stacks)
	{
		object? answer = null;
		Exception? thrown = null;

		var thread = new Thread(() =>
		{
			try
			{
				answer = Call(host, "Run", form, Nest, stacks);
			}
			catch (Exception caught)
			{
				thrown = caught;
			}
		}, RunStackSize);

		thread.Start();
		thread.Join();

		Assert.Null(thrown);

		return answer;
	}

	/// <summary>
	/// No lazy form reads a recursion by methods, so none takes another stack and a stack limit has nothing to bound
	/// there: a find, and a yield over a string, are read by the engine whatever their rules, and a recursion read
	/// through a buffer or a window is read by the engine too, which a reading that deep cannot leave. Their limited
	/// forms take the limits for one signature with the other forms, and read of them only what bounds a buffer.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void No_lazy_form_reads_a_recursion_by_methods(bool buffered)
	{
		var bytes  = buffered ? " stream bytes" : "";
		var result = GramCompiler.Compile(
			"Value : @int = '(' & v: Value & ')' => @(v + 1) | 'a' => @(0)\n" +
			"Values : @int[] = Value+\n" +
			$"find Value as Each{bytes}\n" +
			$"parse Values as All{bytes} yield",
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, BufferedInput = buffered });

		EmittedCode.Quiet(result.Diagnostics);

		var source = Assert.Single(result.Sources).Text;

		Assert.DoesNotContain("stacksLeft", source, StringComparison.Ordinal);
		Assert.Contains("Limited_DotGram_Each(ParserLimits? limits, ", source, StringComparison.Ordinal);
		Assert.Contains("Limited_DotGram_All(ParserLimits? limits, ", source, StringComparison.Ordinal);

		// And the forms compile, the limits they do not read said to be unread.
		EmittedCode.Compile(source);
	}

	/// <summary>
	/// Every limited form, over every carrier, is never inlined into its caller, and no other form is: the attribute
	/// stands directly above each limited form and nowhere else.
	/// </summary>
	[Fact]
	public void Only_the_limited_forms_are_marked_not_to_be_inlined()
	{
		var result = GramCompiler.Compile(
			"Value : @int = '(' & v: Value & ')' => @(v + 1) | 'a' => @(0)\n" +
			"Values : @int[] = Value+\n" +
			"parse Value\n" +
			"positional parse Value as Positioned stream\n" +
			"parse Value as Streamed stream\n" +
			"parse Value as Octets stream bytes\n" +
			"find Value as Each\n" +
			"parse Values as All yield",
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance });

		EmittedCode.Quiet(result.Diagnostics);

		var lines     = Assert.Single(result.Sources).Text.Split('\n');
		var attribute = "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]";
		var limited   = 0;
		var marked    = 0;

		for (var index = 0; index < lines.Length; index++)
		{
			var line = lines[index].Trim();

			if (line == attribute)
			{
				marked++;

				Assert.Contains("(ParserLimits? limits, ", lines[index + 1], StringComparison.Ordinal);
			}
			else if (line.Contains("static ", StringComparison.Ordinal) && line.Contains("Limited", StringComparison.Ordinal) && line.Contains("_DotGram_", StringComparison.Ordinal) && line.Contains("(ParserLimits? limits, ", StringComparison.Ordinal))
			{
				limited++;

				Assert.Equal(attribute, lines[index - 1].Trim());
			}
		}

		Assert.True(limited >= 4, $"only {limited} limited forms were found");
		Assert.Equal(limited, marked);
	}

	/// <summary>
	/// A rule called <c>limits</c> names methods and messages after itself; whether a form reads the limits is said by
	/// the emitter and not read off that text, so its forms declare no local nobody reads, which a build that treats
	/// warnings as errors refuses. Over a string and buffered.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void A_rule_called_limits_compiles_cleanly(bool buffered)
	{
		var bytes  = buffered ? " stream bytes" : "";
		var result = GramCompiler.Compile(
			$"limits = 'a'+\nparse limits{bytes}\nfind limits{bytes}",
			new GramCompilerOptions { ClassName = "Grammar", CSharpScanner = RoslynCSharpScanner.Instance, BufferedInput = buffered });

		EmittedCode.Quiet(result.Diagnostics);

		// Compiled with every warning a failure: a local declared and never read is one (CS0219).
		EmittedCode.Compile(Assert.Single(result.Sources).Text);
	}

	const string BufferedMembers = """

		#nullable enable
		public static void SetRetained(int most)
		{
			Limits = Limits.WithMaxBufferedInputLength(most);
		}

		public static int Rows(bool bytes, int? retained, int? maxRetained)
		{
			var limits = retained is int most ? ParserLimits.Default.WithMaxBufferedInputLength(most) : null;
			var match  = bytes
				? LimitedTry_DotGram_All(limits, new global::System.IO.MemoryStream(global::System.Text.Encoding.ASCII.GetBytes("abcdefghij;")), null, maxRetained)
				: LimitedTry_DotGram_All(limits, new global::System.IO.StringReader("abcdefghij;"), null, maxRetained);

			return match.Value[0];
		}

		public static int Found(int? retained)
		{
			var limits = retained is int most ? ParserLimits.Default.WithMaxBufferedInputLength(most) : null;
			var count  = 0;

			foreach (var found in Limited_DotGram_Each(limits, new global::System.IO.StringReader("abcdefghij;"), null, null))
				count++;

			return count;
		}
		""";

	/// <summary>A grammar of rows over a reader, held to the limits of what it buffers.</summary>
	static Type Buffered()
	{
		var result = GramCompiler.Compile("""
			Row : @int = t: ['a'..'z']+ & ';' => @(t.Length)
			Rows : @int[] = Row*
			parse Rows as All stream bytes
			find Row as Each stream
			""", new GramCompilerOptions { CSharpScanner = RoslynCSharpScanner.Instance, BufferedInput = true, MaxRetained = 4 });

		EmittedCode.Quiet(result.Diagnostics);

		return EmittedCode.Compile(Assert.Single(result.Sources).Text, declarationMembers: BufferedMembers).GetType("Grammar")!;
	}

	static string Refused(Type host, bool bytes, int? retained, int? maxRetained)
	{
		return Assert.IsType<IOException>(Thrown(() => Call(host, "Rows", bytes, retained, maxRetained))).Message;
	}

	static object? Call(Type host, string method, params object?[] arguments)
	{
		try
		{
			return host.GetMethod(method)!.Invoke(null, arguments);
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is not null)
		{
			throw thrown.InnerException;
		}
	}

	static Exception Thrown(Func<object?> action)
	{
		var thrown = Record.Exception(action);

		Assert.NotNull(thrown);

		return thrown is TargetInvocationException { InnerException: { } inner } ? inner : thrown;
	}
}
