using System;
using System.Linq;
using System.Reflection;
using System.Threading;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// <c>ParserLimits.MaxDepth</c> (docs/untrusted-input.md): asked for by writing <c>MaxDepth</c> on <c>[Gram]</c>, it
/// counts the open calls back into a rule the reading is still inside and refuses the one past the limit; not asked
/// for, nothing of it is written.
/// </summary>
public sealed class MaxDepthTests
{
	/// <summary>
	/// Where the attribute does not write it, the class has no such member and the reader no count: what a grammar that
	/// does not ask for it generates is what it always generated.
	/// </summary>
	[Fact]
	public void Not_asked_for_nothing_of_it_is_written()
	{
		var plain   = DeepSource(depth: null);
		var counted = DeepSource(depth: int.MaxValue);

		Assert.DoesNotContain("MaxDepth", plain, StringComparison.Ordinal);
		Assert.DoesNotContain("depthLeft", plain, StringComparison.Ordinal);

		Assert.Contains("public int MaxDepth { get; }", counted, StringComparison.Ordinal);
		Assert.Contains("public ParserLimits WithMaxDepth(int value)", counted, StringComparison.Ordinal);
		Assert.Contains("if (this.depthLeft-- == 0) TooDeep_DotGram();", counted, StringComparison.Ordinal);
	}

	/// <summary>
	/// The attribute writes the default, as it writes the other limits; left out, the limits are as they were.
	/// </summary>
	[Theory]
	[InlineData(", MaxDepth = 7",            "new ParserLimits(2147483647, 7);")]
	[InlineData(", MaxDepth = int.MaxValue", "new ParserLimits(2147483647, 2147483647);")]
	[InlineData("",                          "new ParserLimits(2147483647);")]
	public void The_attribute_asks_for_it_and_sets_its_default(string option, string written)
	{
		var run = GeneratorDriverTests.RunGenerator(
			"[DotGram.Gram(\"V = '(' & V & ')' | 'a'\\nparse V\"" + option + ")]\npublic partial class Host;");
		var source = string.Join("\n", run.Results.SelectMany(one => one.GeneratedSources).Select(one => one.SourceText.ToString()));

		Assert.Contains("public static ParserLimits Default { get; } = " + written, source, StringComparison.Ordinal);
		Assert.Equal(option.Length > 0, source.Contains("public int MaxDepth { get; }", StringComparison.Ordinal));
	}

	/// <summary>
	/// A depth of nought reads nothing: refused on the attribute, as the other limits out of range are.
	/// </summary>
	[Theory]
	[InlineData(0)]
	[InlineData(-1)]
	public void A_depth_below_one_is_refused_on_the_attribute(int depth)
	{
		var run = GeneratorDriverTests.RunGenerator(
			"[DotGram.Gram(\"V = '(' & V & ')' | 'a'\\nparse V\", MaxDepth = " + depth + ")]\npublic partial class Host;");

		Assert.Contains(run.Diagnostics, static one => one.Id == "GRAM0009" && one.GetMessage().Contains("MaxDepth", StringComparison.Ordinal));
	}

	/// <summary>
	/// The engine counts no levels, so where it reads a publication of a grammar that nests, MaxDepth would hold nothing
	/// there and the build says so, at the publication (GRAM5026); read by methods, or where nothing nests, it is silent.
	/// </summary>
	[Theory]
	[InlineData("V = '(' & V & ')' | 'a'\nparse V", false, true)]
	[InlineData("V = '(' & V & ')' | 'a'\nparse V", true, false)]
	[InlineData("V = '(' & 'a'* & ')' | 'a'\nparse V", false, false)]
	[InlineData("V = '(' & V & ')' | 'a'\nparse V stream", true, true)]
	public void Where_the_engine_reads_what_nests_the_build_says_that_MaxDepth_holds_nothing(string grammar, bool methods, bool told)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			CSharpScanner = RoslynCSharpScanner.Instance,
			Direct        = methods,
			Depth         = 64,
		});

		var said = result.Diagnostics.Where(static one => one.Id == GramCompiler.DepthUncounted).ToArray();

		if (!told)
		{
			Assert.Empty(said);

			return;
		}

		var warning = Assert.Single(said);

		Assert.Equal(GramSeverity.Warning, warning.Severity);
		Assert.Contains("MaxDepth", warning.Message, StringComparison.Ordinal);
		Assert.InRange(warning.Position, grammar.IndexOf("parse V", StringComparison.Ordinal), grammar.Length);
	}

	/// <summary>
	/// D levels are read and the one past them is refused, before it is read, with the exception <c>MaxExtraStacks</c>
	/// throws and a message that names the limit. A level is a bracket: the call of <c>Value</c> inside one is the call
	/// back into the rule the reading is in; the first call of it, from <c>Start</c>, is none.
	/// </summary>
	[Theory]
	[InlineData(false, 1)]
	[InlineData(false, 5)]
	[InlineData(true,  5)]
	[InlineData(true,  64)]
	public void D_levels_are_read_and_the_next_is_refused(bool address, int depth)
	{
		var host = Deep(address, depth);

		Assert.Equal(depth, Get(host, "MaxDepth"));
		Assert.Equal(depth, Run(host, Nested(depth)));
		Assert.Equal("deep", Run(host, Nested(depth + 1)));
		Assert.StartsWith("The input nests deeper than MaxDepth allows (" + depth + (depth == 1 ? " level)" : " levels)"), (string)Call(host, "Message", Nested(depth + 1))!, StringComparison.Ordinal);

		// Raised, the same text reads; lowered, a shallower one is refused.
		Call(host, "SetDepth", depth + 1);
		Assert.Equal(depth + 1, Run(host, Nested(depth + 1)));
		Call(host, "SetDepth", Math.Max(1, depth - 1));
		Assert.Equal("deep", Run(host, Nested(depth + 1)));
	}

	/// <summary>
	/// The count travels with a reading handed to another stack: a nest deep enough to move several times is
	/// refused at exactly the same level as a shallow one, and read whole one level short of it.
	/// </summary>
	[Trait("Stack", "small")]
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void The_count_is_exact_across_the_stacks_a_reading_is_handed_to(bool address)
	{
		const int Depth = 200_000;

		var host = Deep(address, Depth);

		Assert.Equal(Depth, Run(host, Nested(Depth)));
		Assert.True((int)host.GetField("Handed")!.GetValue(null)! >= 1, "the nest was read on the stack it began on");
		Assert.Equal("deep", Run(host, Nested(Depth + 1)));
	}

	/// <summary>
	/// A refused input is read again for its message, and that reading is counted afresh: an unclosed nest within
	/// the limit is refused as starved, one past it as too deep.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void A_refused_input_is_counted_on_every_reading_of_it(bool address)
	{
		var host = Deep(address, 8);

		Assert.Equal("Incomplete", Call(host, "Try", new string('(', 8) + "a"));
		Assert.Equal("deep", Call(host, "Try", new string('(', 9) + "a"));
	}

	/// <summary>
	/// A repetition is no level, and neither is left recursion, which is read as a loop: a long flat list and a long
	/// sum read under a limit of two.
	/// </summary>
	[Fact]
	public void Repetition_and_left_recursion_are_no_levels()
	{
		var grammar =
			"Start : @int = s: Sum & eof => @(s)\n" +
			"Sum : @int = l: Sum & '+' & r: Term => @(l + r) | t: Term => @(t)\n" +
			"Term : @int = '(' & s: Sum & ')' => @(s) | d: ['0'..'9']+ => @(d.Length)\n" +
			"parse Start";
		var host = EmittedCode.Compile(Source(grammar, 2, lexical: false), declarationMembers: Members).GetType("Grammar")!;
		var flat = string.Join("+", Enumerable.Repeat("1", 10_000));

		Assert.Equal(10_000, Call(host, "Run", flat));
		Assert.Equal(1, Call(host, "Run", "((1))"));
		Assert.Equal("deep", Call(host, "Run", "(((1)))"));
	}

	/// <summary>
	/// The limits are values: each <c>With</c> keeps the others, and a depth below one is refused where it is made.
	/// </summary>
	[Fact]
	public void The_other_limits_keep_the_depth_and_it_keeps_them()
	{
		var host = Deep(true, 9);

		Call(host, "SetStacks", 3);
		Assert.Equal(9, Get(host, "MaxDepth"));

		Call(host, "SetDepth", 4);
		Assert.Equal(3, Get(host, "MaxExtraStacks"));
		Assert.Equal(4, Get(host, "MaxDepth"));

		Assert.IsType<ArgumentOutOfRangeException>(Thrown(() => Call(host, "SetDepth", 0)));
		Assert.Equal(4, Get(host, "MaxDepth"));
	}

	/// <summary>A name inside that many brackets.</summary>
	static string Nested(int levels)
	{
		return new string('(', levels) + "a" + new string(')', levels);
	}

	/// <summary>The members the tests call the generated class through, written beside it as an author would.</summary>
	const string Members =
		"\n#nullable enable\n" +
		"public static void SetStacks(int most) { Limits = Limits.WithMaxExtraStacks(most); }\n" +
		"public static void SetDepth(int most) { Limits = Limits.WithMaxDepth(most); }\n" +
		"public static int MaxExtraStacks() { return Limits.MaxExtraStacks; }\n" +
		"public static int MaxDepth() { return Limits.MaxDepth; }\n" +
		"public static int Handed;\n" +
		"static partial void OnHandingOff(ref object? state) { global::System.Threading.Interlocked.Increment(ref Handed); }\n" +
		"public static object Try(string text)\n" +
		"{\n" +
		"\ttry { return TryParseStart(text).Outcome.ToString(); }\n" +
		"\tcatch (global::System.InsufficientExecutionStackException) { return \"deep\"; }\n" +
		"}\n" +
		"public static object Run(string text)\n" +
		"{\n" +
		"\ttry { return ParseStart(text); }\n" +
		"\tcatch (global::System.InsufficientExecutionStackException) { return \"deep\"; }\n" +
		"}\n" +
		"public static string? Message(string text)\n" +
		"{\n" +
		"\ttry { ParseStart(text); return null; }\n" +
		"\tcatch (global::System.InsufficientExecutionStackException thrown) { return thrown.Message; }\n" +
		"}\n";

	/// <summary>
	/// A grammar that recurses, counted to the depth given, and probed by the address of the entry, as on .NET 5 and
	/// later, or by a count of entries, as below.
	/// </summary>
	static Type Deep(bool address, int depth)
	{
		return EmittedCode.Compile(
			DeepSource(depth), declarationMembers: Members, symbols: address ? ["NET5_0_OR_GREATER"] : null).GetType("Grammar")!;
	}

	static string DeepSource(int? depth)
	{
		var grammar =
			"trivia = { ' '* }\nnamespace Lexical\n{\n\ttrivia = none\n\tName = ['a'..'z']+\n}\n" +
			"Start : @int = only: Value & eof => @(only)\n" +
			"Value : @int = '(' & v: Value & ')' => @(v + 1) | Lexical.Name => @(0)\n" +
			"parse Start";

		return Source(grammar, depth, lexical: true);
	}

	static string Source(string grammar, int? depth, bool lexical)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Lexical       = lexical,
			Depth         = depth,
		});

		EmittedCode.Quiet(result.Diagnostics);

		return Assert.Single(result.Sources).Text;
	}

	/// <summary>Reads the text on a thread whose stack runs low early, so that a deep reading moves.</summary>
	static object? Run(Type host, string text)
	{
		object? answer = null;
		Exception? thrown = null;

		var thread = new Thread(() =>
		{
			try
			{
				answer = Call(host, "Run", text);
			}
			catch (Exception caught)
			{
				thrown = caught;
			}
		}, 256 * 1024);

		thread.Start();
		thread.Join();

		Assert.Null(thrown);

		return answer;
	}

	static int Get(Type host, string limit)
	{
		return (int)Call(host, limit)!;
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
