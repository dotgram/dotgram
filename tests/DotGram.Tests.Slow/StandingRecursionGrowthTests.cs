using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
/// calls itself back once with what follows read one way, refuses in work that grows with the square of its input, not
/// without end, and so does a search over refused starts: by methods and in the engine. (A rule that calls itself
/// back twice, or whose segment after the call back reads in several ways, refuses in work exponential in its input; that
/// is not held here.)
/// </summary>
/// <remarks>
/// <para>
/// The rule reads the base first and comes back to itself past <c>@Ws</c>, which stands where there is no space; a guard
/// on the base keeps it as written. A refused run of <c>1+</c> is read one level deeper at a time until the count — the
/// input left plus one — fails the next entry, and each level reads the levels under it again: about the square of the
/// input. A search over a text where every start is refused goes as deep from each. The same rule without the guard is
/// read as the left recursion it is, and refuses in the same class of work; it is measured beside it, held to the same
/// bounds.
/// </para>
/// <para>
/// <b>What is held is a count, never a time.</b> The parsers are compiled with their counters (<c>DOTGRAM_COUNTS</c>):
/// the rules' entries, the engine's calls and failures, the characters the runs stepped over, and the recognizer's own
/// calls. The input doubles from <see cref="First"/> units, and the increment exponent of the counts
/// (<see cref="ParseCostHarness.IncrementExponents"/>) is held to the degree, 2 for a reading and for a search over refused starts alike, plus
/// <see cref="ParseCostHarness.Slack"/>. The milliseconds are in the message only. Before the count these inputs were
/// never refused at all: the reading went round until the stack or the memory ran out.
/// </para>
/// </remarks>
[Collection(typeof(Alone))]
public sealed class StandingRecursionGrowthTests
{
	/// <summary>The size the ladder starts at, in units.</summary>
	const int First = 125;

	/// <summary>How many times the input doubles after <see cref="First"/>.</summary>
	const int Doublings = 4;

	const string Host = """
		internal static long CountHost = 0;
		static bool Ws(System.ReadOnlySpan<char> input, ref int p) { CountHost++; while (p < input.Length && input[p] == ' ') p++; return true; }
		""";

	/// <summary>
	/// The rule, published to be read whole. Without the search below, so that by methods it is read by methods: a
	/// grammar that also publishes a search is read by the engine in both renderings.
	/// </summary>
	const string Counted = """
		D : @int = d: ['0'..'9']+ => @(int.Parse(d))
		T : @int = d: D & when @(d >= 0) => @(d) | @Ws & g: T & '+' & d: D => @(g + d)
		parse T
		""";

	/// <summary>The same rule, published to be searched for as well.</summary>
	const string Searched = Counted + "\nfind T";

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
			degree: 2,
			static n => Repeated("1+", n),
			text => Read(parser, text) is not null,
			parser);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void A_search_over_refused_starts_is_in_step_with_its_length(bool direct)
	{
		var parser = Compiled(Searched, direct);

		Assert.Equal(["1", "2", "3"], Found(parser, "x1+2+3"));

		Ladder($"search {(direct ? "by methods" : "in the engine")}", degree: 2, static n => Repeated("+", n * 4), text => Found(parser, text).Count > 0, parser);
	}

	static Type Compiled(string grammar, bool direct)
	{
		// What the rows are told apart by: the reader by methods counts its rules' entries, the engine only its steps.
		var byMethods = direct && !grammar.Contains("find", StringComparison.Ordinal);

		var result = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName     = "Grown",
			CSharpScanner = RoslynCSharpScanner.Instance,
			Direct        = direct,
			CountRules    = true,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		Assert.Equal(byMethods, result.Sources.Any(static one => one.Text.Contains("CountEntered_", StringComparison.Ordinal)));

		return EmittedCode.Compile(
			result.Sources[0].Text, "Grown", declarationMembers: Host,
			sourceParts: result.Sources.Skip(1).Select(static one => one.Text), symbols: ["DOTGRAM_COUNTS"]).GetType("Grown")!;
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

	static void Ladder(string what, int degree, Func<int, string> input, Func<string, bool> accepts, Type parser)
	{
		var counters = ParseCostHarness.Counters(parser);
		var sizes    = Enumerable.Range(0, Doublings + 1).Select(static one => First << one).ToArray();
		var counts   = new List<long>();
		var seen     = new List<string>();

		Assert.True(counters.Count > 1, "the counters of the generated code were not compiled in");

		foreach (var size in sizes)
		{
			var text = input(size);

			foreach (var counter in counters)
				counter.SetValue(null, 0L);

			var watch    = Stopwatch.StartNew();
			var accepted = AcceptedOnce(accepts, text, what, size);
			var count    = counters.Sum(static counter => (long)counter.GetValue(null)!);

			Assert.False(accepted, $"The {what} input of {size} units is accepted, so it measures a refusal of nothing.");

			counts.Add(count);
			seen.Add(string.Create(CultureInfo.InvariantCulture, $"{size}: {count:N0} ({watch.Elapsed.TotalMilliseconds:F1} ms)"));
		}

		TestContext.Current.SendDiagnosticMessage($"{what}: {string.Join(", ", seen)}");

		Assert.Null(ParseCostHarness.Exceeds($"The {what} refusal", sizes, counts, degree));
	}

	/// <summary>Whether the input is accepted, read once on a thread of its own with a deadline: one that never ends fails the test, not the run.</summary>
	static bool AcceptedOnce(Func<string, bool> accepts, string text, string what, int units)
	{
		var result = false;
		var thread = new Thread(() => result = accepts(text), 256 << 20) { IsBackground = true };

		thread.Start();

		Assert.True(
			OwnClock.Within(Deadline, thread.Join),
			$"One refusal of the {what} input took more than {Deadline.TotalSeconds:F0} s at {units} units, which is a time no ladder can be climbed in.");

		return result;
	}

	/// <summary>How long one refusal may take before the ladder is given up: a guard against a reading that does not end, not a bound.</summary>
	static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);

	static string Repeated(string piece, int times)
	{
		var built = new StringBuilder(piece.Length * times);

		for (var at = 0; at < times; at++)
			built.Append(piece);

		return built.ToString();
	}
}
