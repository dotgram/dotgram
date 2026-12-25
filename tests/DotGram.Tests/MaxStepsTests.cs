using System;
using System.Linq;
using System.Reflection;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// <c>ParserLimits.MaxSteps</c>, the bound on the work of one pass of a parse: what a step is, the count that is let
/// through and the one that is not, nought and no limit, what a grammar that does not ask for it is generated as,
/// and the attribute that asks.
/// </summary>
public sealed class MaxStepsTests
{
	/// <summary>
	/// Brackets read the long way: each level is tried as the first alternative, refused at its end, and read again as
	/// the second, so the work doubles with the nesting — what the generator warns of (GRAM4016, GRAM4054), and what a
	/// limit on the steps is there to stop.
	/// </summary>
	const string Grammar = """
		Start = A & eof
		A = '(' & A & ')' & '!' | '(' & A & ')' | 'a'
		parse Start
		""";

	/// <summary>
	/// A reading of exactly as many steps as the limit is let through, and the step past it throws
	/// <c>TimeoutException</c>, from <c>Try</c> as from <c>Parse</c>: a step is what the counted build counts, a rule a
	/// reader enters or a call an engine makes and a failure it goes back from.
	/// </summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void The_limit_lets_through_its_own_count_and_stops_the_step_past_it(bool direct)
	{
		var type  = Compiled(direct, counted: true, maxSteps: int.MaxValue);
		var text  = "((((a))))";
		var steps = Counted(type, text);

		Assert.True(steps > 10, $"{steps} steps");

		SetLimit(type, steps);
		Assert.True(EmittedCode.Match(type.Assembly, "Grammar", "TryParseStart", text).IsSuccess);

		SetLimit(type, steps - 1);

		var thrown = Assert.Throws<TimeoutException>(() => Unwrapped(() => EmittedCode.Match(type.Assembly, "Grammar", "TryParseStart", text)));

		Assert.Contains("step limit", thrown.Message, StringComparison.Ordinal);
		Assert.Contains((steps - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), thrown.Message, StringComparison.Ordinal);
		Assert.Throws<TimeoutException>(() => Unwrapped(() => type.GetMethod("ParseStart", [typeof(string)])!.Invoke(null, [text])));
	}

	/// <summary>The count is the parse's own: a parse begun after another starts from the limit again.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Each_parse_counts_from_the_limit(bool direct)
	{
		var type  = Compiled(direct, counted: true, maxSteps: int.MaxValue);
		var steps = Counted(type, "((a))");

		SetLimit(type, steps);

		for (var i = 0; i < 3; i++)
			Assert.True(EmittedCode.Match(type.Assembly, "Grammar", "TryParseStart", "((a))").IsSuccess);
	}

	/// <summary>Nought is no step at all; <c>int.MaxValue</c>, written, counts and never stops a parse.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Nought_is_no_step_and_int_MaxValue_is_no_limit(bool direct)
	{
		var none = Compiled(direct, counted: false, maxSteps: 0);

		Assert.Throws<TimeoutException>(() => Unwrapped(() => EmittedCode.Match(none.Assembly, "Grammar", "TryParseStart", "a")));

		var unlimited = Compiled(direct, counted: false, maxSteps: int.MaxValue);
		var deep      = new string('(', 12) + "a" + new string(')', 12);

		Assert.Equal(int.MaxValue, Limit(unlimited));
		Assert.True(EmittedCode.Match(unlimited.Assembly, "Grammar", "TryParseStart", deep).IsSuccess);
	}

	/// <summary>The limit starts as what the grammar was generated with, and a negative one is refused.</summary>
	[Fact]
	public void The_limit_starts_as_generated_and_refuses_a_negative_count()
	{
		var type   = Compiled(direct: true, counted: false, maxSteps: 500);
		var limits = type.GetProperty("Limits")!.GetValue(null)!;

		Assert.Equal(500, Limit(type));
		Assert.Throws<ArgumentOutOfRangeException>(() => Unwrapped(() => limits.GetType().GetMethod("WithMaxSteps")!.Invoke(limits, [-1])));
		Assert.Equal(7, (int)limits.GetType().GetProperty("MaxSteps")!.GetValue(limits.GetType().GetMethod("WithMaxSteps")!.Invoke(limits, [7]))!);
	}

	/// <summary>
	/// A grammar that does not ask is generated as it always was: no count, no member of the limits, nothing on the
	/// failure.
	/// </summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Without_MaxSteps_nothing_of_it_is_written(bool direct)
	{
		var without = Source(direct, counted: false, maxSteps: null);
		var with    = Source(direct, counted: false, maxSteps: int.MaxValue);

		Assert.DoesNotContain("MaxSteps", without, StringComparison.Ordinal);
		Assert.DoesNotContain("StepsLeft", without, StringComparison.Ordinal);
		Assert.Contains("public int MaxSteps { get; }", with, StringComparison.Ordinal);
		Assert.Contains("StepsLeft", with, StringComparison.Ordinal);
	}

	/// <summary>
	/// What an author writes: <c>MaxSteps</c> on the attribute of a grammar of their own, which then stops an input that
	/// takes more work than that and reads one that takes less.
	/// </summary>
	[Fact]
	public void The_attribute_asks_for_the_count_in_a_grammar_of_ones_own()
	{
		var assembly = GeneratorDriverTests.Build(
			"[DotGram.Gram(\"Start = A & eof\\nA = '(' & A & ')' & '!' | '(' & A & ')' | 'a'\\nparse Start\", MaxSteps = 200)]\npublic static partial class Host;",
			"GRAM4016", "GRAM4054");
		var type = assembly.GetType("Host")!;

		Assert.Equal(200, Limit(type));
		Assert.True(EmittedCode.Match(assembly, "Host", "TryParseStart", "((a))").IsSuccess);
		Assert.Throws<TimeoutException>(() => Unwrapped(() => EmittedCode.Match(assembly, "Host", "TryParseStart", new string('(', 40) + "a" + new string(')', 40))));
	}

	/// <summary>The attribute writes the default, and a negative count is said where it is written.</summary>
	[Theory]
	[InlineData(", MaxSteps = 1000", "new ParserLimits(2147483647, 1000);", false)]
	[InlineData(", MaxSteps = 0", "new ParserLimits(2147483647, 0);", false)]
	[InlineData(", MaxSteps = -1", null, true)]
	[InlineData("", "new ParserLimits(2147483647);", false)]
	public void The_attribute_writes_the_default_of_the_limit(string option, string? written, bool refused)
	{
		var run    = GeneratorDriverTests.RunGenerator("[DotGram.Gram(\"Row = 'a'\\nparse Row\"" + option + ")]\npublic partial class Host;");
		var source = string.Join("\n", run.Results.SelectMany(one => one.GeneratedSources).Select(one => one.SourceText.ToString()));

		Assert.Equal(refused, run.Diagnostics.Any(static one => one.Id == Diagnostics.BufferOptionOutOfRange.Id && one.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("MaxSteps", StringComparison.Ordinal)));

		if (written is not null)
			Assert.Contains("public static ParserLimits Default { get; } = " + written, source, StringComparison.Ordinal);
	}

	/// <summary>
	/// The steps a successful reading of <paramref name="text"/> takes, by the counted build's own count: the rules its
	/// readers entered, or the steps its engine took.
	/// </summary>
	static long Counted(Type type, string text)
	{
		var counters = type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
			.Prepend(type)
			.SelectMany(static nested => nested.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static))
			.Where(static field => field.FieldType == typeof(long) && (field.Name.StartsWith("CountEntered", StringComparison.Ordinal) || field.Name.StartsWith("Stepped", StringComparison.Ordinal)))
			.ToList();

		Assert.NotEmpty(counters);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		Assert.True(EmittedCode.Match(type.Assembly, "Grammar", "TryParseStart", text).IsSuccess);

		return counters.Sum(static counter => (long)counter.GetValue(null)!);
	}

	static void SetLimit(Type type, long steps)
	{
		var property = type.GetProperty("Limits")!;
		var limits   = property.GetValue(null)!;

		property.SetValue(null, limits.GetType().GetMethod("WithMaxSteps")!.Invoke(limits, [checked((int)steps)]));
	}

	static int Limit(Type type)
	{
		var limits = type.GetProperty("Limits")!.GetValue(null)!;

		return (int)limits.GetType().GetProperty("MaxSteps")!.GetValue(limits)!;
	}

	static Type Compiled(bool direct, bool counted, int? maxSteps)
	{
		return EmittedCode.Compile(Source(direct, counted, maxSteps), "Grammar", symbols: counted ? ["DOTGRAM_COUNTS"] : null).GetType("Grammar")!;
	}

	static string Source(bool direct, bool counted, int? maxSteps)
	{
		var result = GramCompiler.Compile(Grammar, new GramCompilerOptions
		{
			ClassName     = "Grammar",
			Direct        = direct,
			CountRules    = counted,
			MaxSteps      = maxSteps,
			CSharpScanner = RoslynCSharpScanner.Instance,
		});

		EmittedCode.Quiet(result.Diagnostics, ["GRAM4016", "GRAM4054"]);

		return Assert.Single(result.Sources).Text;
	}

	/// <summary>What a call by reflection threw, as it threw it.</summary>
	static void Unwrapped(Func<object?> call)
	{
		try
		{
			call();
		}
		catch (TargetInvocationException thrown) when (thrown.InnerException is not null)
		{
			System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(thrown.InnerException).Throw();
		}
	}
}
