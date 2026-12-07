using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A rule read as it is written past a recognizer that may not move, whose entries at one position are counted, and which
/// calls itself back once with what follows read one way, refuses in time that grows with the square of its input, not
/// without end: by methods and in the engine, read whole and searched. (A rule that calls itself back twice, or whose
/// segment after the call back reads in several ways, refuses in time exponential in its input; that is not held here.)
/// </summary>
/// <remarks>
/// <para>
/// The rule reads the base first and comes back to itself past <c>@Ws</c>, which stands where there is no space; a guard
/// on the base keeps it as written. A refused run of <c>1+</c> is read one level deeper at a time until the count — the
/// input left plus one — fails the next entry, and each level reads the levels under it again: about the square of the
/// input. A search over a text where every start is refused goes as deep from each. The same rule without the guard is
/// read as the left recursion it is, and refuses in the same class of time; it is measured beside it, held to the same
/// bounds.
/// </para>
/// <para>
/// <b>What is held is a ratio, never a time</b>, as in <see cref="ExampleRefusalGrowthTests"/>: the input doubles from
/// <see cref="First"/> units, a doubling may cost at most <see cref="Step"/> times the size before it (a quadratic reading
/// is 4), and the whole ladder at most <see cref="Whole"/> times a quadratic reading's growth. Before the count these
/// inputs were never refused at all: the reading went round until the stack or the memory ran out.
/// </para>
/// </remarks>
[Collection(typeof(Alone))]
public sealed class StandingRecursionGrowthTests
{
	/// <summary>The size the ladder starts at, in units.</summary>
	const int First = 125;

	/// <summary>How many times the input doubles after <see cref="First"/>.</summary>
	const int Doublings = 4;

	/// <summary>What one doubling of the input may cost, as a multiple: a quadratic reading is 4.</summary>
	const double Step = 8;

	/// <summary>What the whole ladder may cost, as a multiple of a quadratic reading's growth.</summary>
	const double Whole = 2;

	/// <summary>How long one refusal may take before the ladder is given up.</summary>
	static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

	const string Host = """
		static bool Ws(System.ReadOnlySpan<char> input, ref int p) { while (p < input.Length && input[p] == ' ') p++; return true; }
		""";

	const string Counted = """
		D : @int = d: ['0'..'9']+ => @(int.Parse(d))
		T : @int = d: D & when @(d >= 0) => @(d) | @Ws & g: T & '+' & d: D => @(g + d)
		parse T
		find T
		""";

	[Theory]
	[InlineData(true, true)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(false, false)]
	public void A_refused_run_is_refused_in_step_with_its_length(bool direct, bool counted)
	{
		var parser = Compiled(counted ? Counted : Counted.Replace(" & when @(d >= 0)", "", StringComparison.Ordinal), direct);

		Assert.Equal(6, Read(parser, "1+2+3"));

		Ladder(
			$"{(counted ? "counted" : "left recursion")} {(direct ? "by methods" : "in the engine")}",
			static n => Repeated("1+", n),
			text => Read(parser, text) is not null);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void A_search_over_refused_starts_is_in_step_with_its_length(bool direct)
	{
		var parser = Compiled(Counted, direct);

		Assert.Equal(["1", "2", "3"], Found(parser, "x1+2+3"));

		Ladder($"search {(direct ? "by methods" : "in the engine")}", static n => Repeated("+", n * 4), text => Found(parser, text).Count > 0);
	}

	static Type Compiled(string grammar, bool direct)
	{
		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grown",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Direct        = direct,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return EmittedCode.Compile(
			result.Sources[0].Text, "Grown", declarationMembers: Host,
			sourceParts: result.Sources.Skip(1).Select(static one => one.Text)).GetType("Grown")!;
	}

	/// <summary>The value read, or null where the input is refused.</summary>
	static int? Read(Type parser, string text)
	{
		var match = parser.GetMethod("TryParseT", [typeof(string)])!.Invoke(null, [text])!;

		return (bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)! ? (int)match.GetType().GetProperty("Value")!.GetValue(match)! : null;
	}

	/// <summary>The text of each match a search finds.</summary>
	static List<string> Found(Type parser, string text)
	{
		var found = new List<string>();

		foreach (var match in (System.Collections.IEnumerable)parser.GetMethod("FindT", [typeof(string)])!.Invoke(null, [text])!)
		{
			var at     = Convert.ToInt32(match.GetType().GetProperty("Position")!.GetValue(match)!, System.Globalization.CultureInfo.InvariantCulture);
			var length = Convert.ToInt32(match.GetType().GetProperty("Length")!.GetValue(match)!, System.Globalization.CultureInfo.InvariantCulture);

			found.Add(text.Substring(at, length));
		}

		return found;
	}

	static void Ladder(string what, Func<int, string> input, Func<string, bool> accepts)
	{
		var sizes = Enumerable.Range(0, Doublings + 1).Select(static one => First << one).ToArray();
		var texts = new string[sizes.Length];
		var seen  = new List<string>();

		for (var at = 0; at < sizes.Length; at++)
		{
			texts[at] = input(sizes[at]);

			Assert.False(AcceptedOnce(accepts, texts[at], what, sizes[at]), $"The {what} input of {sizes[at]} units is accepted, so it measures a refusal of nothing.");

			if (at == 0)
				continue;

			var small   = texts[at - 1];
			var large   = texts[at];
			var reading = ScalingClock.Settle(() => accepts(small), () => accepts(large), Step);

			seen.Add($"{sizes[at]}: {reading.Longer / 1000:F3} ms (x{reading.Ratio:F1}, exponent {reading.Exponent(2):F2})");
			TestContext.Current.SendDiagnosticMessage($"{what}: {string.Join(", ", seen)}");

			Assert.True(
				reading.Within,
				$"The {what} refusal went from {reading.Shorter / 1000:F3} ms at {sizes[at - 1]} units to {reading.Longer / 1000:F3} ms at {sizes[at]}: " +
				$"{reading.Ratio:F1} times for twice the input, against a bound of {Step}, on every one of {ScalingClock.Attempts} measurements ({reading.Readings}).");
		}

		var first = texts[0];
		var last  = texts[^1];
		var bound = Whole * Math.Pow(sizes[^1] / (double)sizes[0], 2);
		var whole = ScalingClock.Settle(() => accepts(first), () => accepts(last), bound);

		Assert.True(
			whole.Within,
			$"The {what} refusal grew {whole.Ratio:F1} times over {sizes[0]} to {sizes[^1]} units, against a bound of {bound:F0}, " +
			$"on every one of {ScalingClock.Attempts} measurements ({whole.Readings}).");
	}

	/// <summary>Whether the input is accepted, read once on a thread of its own with a deadline: one that never ends fails the test, not the run.</summary>
	static bool AcceptedOnce(Func<string, bool> accepts, string text, string what, int units)
	{
		var result = false;
		var thread = new Thread(() => result = accepts(text), 256 << 20) { IsBackground = true };

		thread.Start();

		Assert.True(
			thread.Join(Deadline),
			$"One refusal of the {what} input took more than {Deadline.TotalSeconds:F0} s at {units} units, which is a time no ladder can be climbed in.");

		return result;
	}

	static string Repeated(string piece, int times)
	{
		var built = new StringBuilder(piece.Length * times);

		for (var at = 0; at < times; at++)
			built.Append(piece);

		return built.ToString();
	}
}
