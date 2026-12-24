using System;
using System.Collections.Generic;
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
	[Trait("Stack", "small")]
	[Theory]
	[InlineData("Parse")]
	[InlineData("Try")]
	[InlineData("TryValue")]
	[InlineData("At")]
	[InlineData("Window")]
	public void The_call_s_limits_bound_the_stacks_a_parse_takes(string form)
	{
		var host  = Deep();
		var taken = Taken(host, form);

		Assert.True(taken >= 2, $"the nest took {taken} extra stacks");

		// The class allows any number; the call too few: half of what the nest takes, so that a frame a little smaller
		// than the one counted does not let it through.
		Call(host, "SetStacks", int.MaxValue);
		Expect("deep", host, form, taken / 2, taken, "A call allowed too few stacks");
		Expect(Depth, host, form, null, taken, "A call that says nothing, over a class that allows any number");

		// The class too few; the call any number, and then enough: twice what it took, the headroom the half above
		// gives the other way.
		Call(host, "SetStacks", taken / 2);
		Expect(Depth, host, form, int.MaxValue, taken, "A call that allows any number, over a class that allows too few");
		Expect(Depth, host, form, taken * 2, taken, "With twice the stacks it measured, the run still hit the depth limit");
		Expect("deep", host, form, null, taken, "A call that says nothing, over a class that allows too few");

		// Nought is no extra stack at all, from the call and from the class, in every form.
		Call(host, "SetStacks", int.MaxValue);
		Assert.Equal("deep", Run(host, form, 0));

		Call(host, "SetStacks", 0);
		Assert.Equal("deep", Run(host, form, null));
		Assert.Equal(Depth, Run(host, form, int.MaxValue));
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

	/// <summary>How deep the nest is: deeper than one extra stack holds.</summary>
	const int Depth = 400_000;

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

	/// <summary>How many extra stacks a parse of the nest takes through a form, with nothing limiting them.</summary>
	/// <remarks>
	/// Counted once the code has settled: the nest is read a few times first, since the frames of the code the
	/// runtime compiles first are larger than those it compiles once the methods are hot, and a parse that needed
	/// a stack more as it began would be let through by a limit of one fewer later on.
	/// <para>
	/// The highest of three readings: with tests running beside it, the stacks one reading takes vary slightly from
	/// the next (a warmed reading has taken four where the others took five), for a reason not pinned down. So the
	/// bounds the test holds a reading to have headroom both ways: half of this stops it, twice this lets it through.
	/// </para>
	/// </remarks>
	static int Taken(Type host, string form)
	{
		Readings.Clear();

		var field = host.GetField("Handed")!;

		Call(host, "SetStacks", int.MaxValue);

		for (var warm = 0; warm < 3; warm++)
			Assert.Equal(Depth, Run(host, form, null));

		var most = 0;

		for (var reading = 0; reading < 3; reading++)
		{
			field.SetValue(null, 0);
			Assert.Equal(Depth, Run(host, form, null));

			Readings.Add((int)field.GetValue(null)!);
			most = Math.Max(most, (int)field.GetValue(null)!);
		}

		return most;
	}

	/// <summary>What the measuring readings took, kept to explain a failure of the checks that follow them.</summary>
	[ThreadStatic]
	static List<int>? readings;

	static List<int> Readings
	{
		get
		{
			return readings ??= [];
		}
	}

	/// <summary>
	/// A run that is held to an answer. The answer a stack limit gives has been seen to differ from the one the
	/// measured count predicts, without a cause found; so a miss says everything that may explain it: what was
	/// measured, what the failing run took and on which threads, how each stack stood when it was handed on from,
	/// and how the runtime was compiling.
	/// </summary>
	static void Expect(object expected, Type host, string form, int? stacks, int measured, string what)
	{
		var trail = (System.Collections.Concurrent.ConcurrentQueue<string>)host.GetField("Trail")!.GetValue(null)!;

		trail.Clear();

		var answer = Run(host, form, stacks);

		if (Equals(expected, answer))
			return;

		Assert.Fail(
			$"{what}: form {form}, limit {(stacks?.ToString() ?? "the class's")}, expected {expected}, got {answer}.\n" +
			$"Measured {measured} stacks (readings {string.Join(", ", Readings)}); this run handed off {trail.Count} times, " +
			$"the measuring thread of the test is pool thread {Thread.CurrentThread.IsThreadPoolThread}, " +
			$"and every run reads on a dedicated thread with a stack of {RunStackSize} bytes; the stacks it moved to are 16 MiB.\n" +
			$"Tiering: TieredCompilation {AppContext.GetData("System.Runtime.TieredCompilation") ?? "unset"}, " +
			$"TieredPGO {AppContext.GetData("System.Runtime.TieredPGO") ?? "unset"}, " +
			$"DOTNET_TieredCompilation {Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ?? "unset"}, " +
			$"DOTNET_TieredPGO {Environment.GetEnvironmentVariable("DOTNET_TieredPGO") ?? "unset"}, " +
			$"DOTNET_TC_QuickJitForLoops {Environment.GetEnvironmentVariable("DOTNET_TC_QuickJitForLoops") ?? "unset"}, " +
			$"processors {Environment.ProcessorCount}.\n" +
			string.Join("\n", trail));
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
