using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>One grammar the cost harness reads, and what it is held to.</summary>
/// <param name="Family">The family it comes from, for the report.</param>
/// <param name="Name">What it is, with the seed and index of a generated one.</param>
/// <param name="Grammar">The grammar, with its <c>parse</c> line.</param>
/// <param name="Entry">The rule its publication reads: <c>TryParse</c> and this.</param>
/// <param name="Degree">
/// The degree its refusal is declared polynomial in: its count of work may grow with the pumped units at most to this
/// power, plus <see cref="ParseCostHarness.Slack"/>.
/// </param>
/// <param name="Direct">Whether it is read by methods; otherwise by the engine.</param>
/// <param name="Lexical">Whether it is read over tokens.</param>
/// <param name="Memo">Whether the memos of failures and of successes are on.</param>
/// <param name="Pumps">The pumps to read it with, where they are not found from what it accepts.</param>
/// <param name="Exponential">
/// Whether it is held to be flagged: a control, which proves the harness sees the growth, or a shape tolerated as
/// exponential, which fails the day it stops being.
/// </param>
/// <param name="Unchained">
/// Whether it is compiled with the chain test taken away (<see cref="DotGram.Grammar.Model.Reentry.ChainTestDisabledForTesting"/>):
/// a counted cycle that is no chain, which the build refuses, compiled and counted as it would be without that test. Only
/// for a control, which has to be read to show that the harness flags what such a cycle costs.
/// </param>
sealed record CostSubject(
	string Family,
	string Name,
	string Grammar,
	string Entry = "T",
	int Degree = 3,
	bool Direct = true,
	bool Lexical = false,
	bool Memo = true,
	IReadOnlyList<CostPump>? Pumps = null,
	bool Exponential = false,
	bool Unchained = false)
{
	public override string ToString()
	{
		return $"{Family} | {Name} | {(Direct ? "methods" : "engine")}";
	}
}

/// <summary>
/// An input that grows by a count of units: <c>Before · Pumped^k · Between · Echo^k · After</c>. A pump of one side
/// leaves <see cref="Echo"/> empty; a nest pumps both, its openings and its closings.
/// </summary>
sealed record CostPump(string Before, string Pumped, string Between, string Echo, string After)
{
	public string Text(int units)
	{
		var text = new StringBuilder(Before);

		for (var at = 0; at < units; at++)
			text.Append(Pumped);

		text.Append(Between);

		for (var at = 0; at < units; at++)
			text.Append(Echo);

		return text.Append(After).ToString();
	}

	public override string ToString()
	{
		return Echo.Length == 0
			? $"\"{Before}\" (\"{Pumped}\")^k \"{Between}{After}\""
			: $"\"{Before}\" (\"{Pumped}\")^k \"{Between}\" (\"{Echo}\")^k \"{After}\"";
	}
}

/// <summary>Which input of a pump a ladder reads.</summary>
enum CostVariant
{
	/// <summary>The pump as it was accepted.</summary>
	Accepted,

	/// <summary>The same, and a character no grammar of these reads.</summary>
	Refused,

	/// <summary>The same, its last character cut off.</summary>
	Cut,
}

/// <summary>What one input of one pump cost on each rung, and what the harness says of it.</summary>
/// <param name="Units">The pumped units of each rung read, the additive ones first.</param>
/// <param name="Counts">The work each rung cost; <see cref="long.MaxValue"/> where it went past the cap.</param>
/// <param name="Milliseconds">The time of each rung, for a message only.</param>
/// <param name="Flagged">Whether it grows faster than its declared degree allows.</param>
/// <param name="Why">What decided it.</param>
/// <param name="Exponent">The largest increment exponent the doubling rungs read, or NaN.</param>
sealed record CostLadder(CostPump Pump, CostVariant Variant, List<int> Units, List<long> Counts, List<double> Milliseconds, bool Flagged, string Why, double Exponent)
{
	public string Describe()
	{
		var rungs = string.Join(", ", Units.Select((units, at) =>
			string.Create(CultureInfo.InvariantCulture, $"{units}: {(Counts[at] == long.MaxValue ? "past the cap" : Counts[at].ToString("N0", CultureInfo.InvariantCulture))} ({Milliseconds[at]:F1} ms)")));

		return string.Create(CultureInfo.InvariantCulture, $"{Variant} {Pump}: {Why}; {rungs}");
	}
}

/// <summary>What the harness read of one grammar.</summary>
/// <param name="Refusal">Why it was not read: it did not compile, or no pump was found. Null where it was read.</param>
sealed record CostReport(CostSubject Subject, List<CostLadder> Ladders, string? Refusal)
{
	/// <summary>Whether any of its ladders grows past its degree.</summary>
	public bool Flagged => Ladders.Any(static ladder => ladder.Flagged);

	/// <summary>The largest increment exponent of its ladders, where any was read.</summary>
	public double Exponent => Ladders.Select(static ladder => ladder.Exponent).Where(static one => !double.IsNaN(one)).DefaultIfEmpty(double.NaN).Max();

	public string Describe()
	{
		var text = new StringBuilder();

		text.Append(CultureInfo.InvariantCulture, $"{Subject} (degree {Subject.Degree}{(Subject.Memo ? "" : ", memos off")}{(Subject.Lexical ? ", over tokens" : "")})\n");
		text.Append(Subject.Grammar.TrimEnd()).Append('\n');

		if (Refusal is not null)
			text.Append("  not read: ").Append(Refusal).Append('\n');

		foreach (var ladder in Ladders)
			text.Append("  ").Append(ladder.Describe()).Append('\n');

		return text.ToString();
	}
}

/// <summary>
/// Reads grammars at inputs that grow by a pumped unit, and says whether the work a reading costs grows faster than a
/// polynomial of the grammar's declared degree: the guard against a search that asks the same question a number of
/// times that grows with the nesting.
/// </summary>
/// <remarks>
/// <para>
/// <b>Work, never time.</b> A grammar is compiled with its counters (<c>DOTGRAM_COUNTS</c>): the entries of every
/// rule's method, the engine's calls and failures, the characters its runs stepped over, and the calls of the host's
/// recognizers, which count themselves. The sum is the cost of a reading, the same on every machine and under any load.
/// A time is taken beside it for a failure's message and decides nothing.
/// </para>
/// <para>
/// <b>Inputs.</b> A pump <c>u·v^k·x·y^k·w</c> is found from what the grammar accepts: among the shortest accepted
/// strings, a split whose middle can be repeated and still be accepted. Each pump is read three ways: as accepted, with
/// a character no grammar here reads after it, and cut short by a character.
/// </para>
/// <para>
/// <b>Verdict.</b> First an additive ladder of five rungs from the least <c>k</c> whose reading costs
/// <see cref="AdditiveFloor"/> or more: where each rung costs more than <see cref="AdditiveRatio"/> times the one before,
/// the ratio does not fall, and every ratio is more than a polynomial of the declared degree can grow a unit there, the
/// growth is exponential. A polynomial's ratio falls as <c>k</c> grows; an exponential's stays. Then a doubling ladder,
/// <c>k</c> = 4, 8, 16, 32, 64: the increment exponent <c>log2((C(4k) − C(2k)) / (C(2k) − C(k)))</c>, which a
/// polynomial's constant does not move and which tends to its degree, must stay at most the declared degree plus
/// <see cref="Slack"/> (<see cref="Verdict"/>).
/// </para>
/// <para>
/// <b>The cap.</b> Every rung is read, and none is judged by what it is expected to cost. A reading is stopped in the
/// middle by its own counted work: the harness compiles with <c>DOTGRAM_COUNTS_LIMIT</c>, the generated code asks the
/// host at every rule entered and every step counted, and the host throws past the cap. A rung stopped so, or one that
/// cost more, is explosive: measured past the cap, not foretold. The cap is <see cref="ExplosiveAt"/> of the degree, or,
/// once four units were read, what they cost grown to 64 units at the declared degree, four times over, up to 64 times
/// that: so a shape declared quartic is not called explosive for being quartic, nor a polynomial for a constant up
/// to some hundreds of times the largest any grammar here has.
/// </para>
/// <para>
/// <b>What it cannot see.</b> An exponential of base <c>b</c> a unit moves the last increment exponent by about
/// <c>32·log2 b</c> once it outgrows the polynomial part of the cost; so a base below 2^((d + 0.3)/32) a unit — 1.07 at
/// degree 3, 1.05 at degree 2 — is not seen at all at <c>k</c> ≤ 64, and one above it is seen only where it outgrows the
/// polynomial part by 64 units. Read on this ladder, the least base seen over a linear background of one operation a
/// unit is about 1.07 at degree 2 and 1.09 at degree 3; over ten a unit, 1.10 and 1.12; over a background of the
/// declared degree itself, about 1.15 at degree 2 and 1.19 at degree 3. A unit is the pump's: up to three characters,
/// so a character's base is about the cube root of these. The additive ladder sees a constant ratio above 1.3 only.
/// Nor can a finite ladder tell a degree past 64 units: a cube under a large square, <c>k³ + 1000k²</c>, reads as the
/// square to 64 units (its largest increment exponent is about 2.05) and passes at degree 2.
/// </para>
/// </remarks>
static class ParseCostHarness
{
	/// <summary>What an increment exponent may exceed the declared degree by.</summary>
	public const double Slack = 0.3;

	/// <summary>The ratio a rung of the additive ladder must keep to the one before, on every rung, to be exponential.</summary>
	public const double AdditiveRatio = 1.3;

	/// <summary>The least cost the additive ladder starts at, so that a reading's constant does not hide its growth.</summary>
	public const long AdditiveFloor = 200;

	/// <summary>The rungs of the doubling ladder, in pumped units.</summary>
	public static readonly int[] Doubling = [4, 8, 16, 32, 64];

	/// <summary>Where two increments of the doubling ladder are too small to read an exponent from: a cost that hardly grows.</summary>
	const long LeastIncrement = 16;

	/// <summary>The most pumps a grammar is read with: the costliest of those found.</summary>
	const int MostPumps = 2;

	/// <summary>The calls of the host a short input is read up to while pumps are looked for.</summary>
	const long SearchCap = 100_000;

	/// <summary>The character no grammar here reads, put after an accepted input to have it refused.</summary>
	const char Stranger = '!';

	/// <summary>
	/// The cost past which a rung is explosive at a degree, before four units were read: a million units at degree 2, and
	/// four times as many for every degree more. The costliest reading of a grammar held to its degree here is 0.6 million
	/// units, at 64; a costlier constant raises the cap once four units were read.
	/// </summary>
	public static long ExplosiveAt(int degree)
	{
		return 1_000_000L << (2 * Math.Max(0, degree - 2));
	}

	/// <summary>The recognizers of the host and what the grammars name beside them: each recognizer counts its calls.</summary>
	const string Host = """
		internal static long CountHost = 0;
		static long LimitWork = 0;
		public static long Cap = long.MaxValue;
		public static void ResetLimit() { LimitWork = 0; }
		static void CountLimit() { if (++LimitWork > Cap) throw new System.InvalidOperationException("past the cap"); }
		static void Count() { CountHost++; CountLimit(); }
		static bool Still(System.ReadOnlySpan<char> input, ref int p) { Count(); return true; }
		static bool Ws(System.ReadOnlySpan<char> input, ref int p) { Count(); while (p < input.Length && input[p] == ' ') p++; return true; }
		static bool Half(System.ReadOnlySpan<char> input, ref int p) { Count(); if (p < input.Length && input[p] == '.') p++; return true; }
		static bool Dot(System.ReadOnlySpan<char> input, ref int p) { Count(); if (p < input.Length && input[p] == '.') { p++; return true; } return false; }
		static bool OnB(System.ReadOnlySpan<char> input, ref int p) { Count(); return p < input.Length && input[p] == 'b'; }
		public sealed class Ctx { public int Depth; public int Bump() { return ++Depth; } }
		static string Join(string a, string b) { return a + "|" + b; }
		static string Join(System.ReadOnlySpan<char> a, System.ReadOnlySpan<char> b) { return a.ToString() + "|" + b.ToString(); }
		""";

	/// <summary>The generated C# of a grammar, compiled with its counters, or why there is none.</summary>
	public static (byte[]? Image, string? Refusal) Compile(CostSubject subject)
	{
		var was = DotGram.Grammar.Model.Reentry.ChainTestDisabledForTesting;

		GramCompilation result;

		try
		{
			DotGram.Grammar.Model.Reentry.ChainTestDisabledForTesting = was || subject.Unchained;

			result = GramCompiler.Compile(subject.Grammar, new GramCompilerOptions
			{
				ClassName        = "Probe",
				Direct           = subject.Direct,
				Lexical          = subject.Lexical,
				CountRules       = true,
				MemoiseFailures  = subject.Memo,
				MemoiseSuccesses = subject.Memo,
				SymbolResolver   = PermissiveSymbolResolver.Instance,
				CSharpScanner    = RoslynCSharpScanner.Instance,
			});
		}
		finally
		{
			DotGram.Grammar.Model.Reentry.ChainTestDisabledForTesting = was;
		}

		if (result.Diagnostics.FirstOrDefault(static one => one.Severity == GramSeverity.Error) is { } error)
			return (null, $"{error.Id} {error.Message}");

		if (result.Sources.Count == 0)
			return (null, "nothing generated");

		var image = EmittedCode.Image(
			result.Sources[0].Text, "Probe", declarationMembers: Host,
			sourceParts: result.Sources.Skip(1).Select(static one => one.Text), symbols: ["DOTGRAM_COUNTS", "DOTGRAM_COUNTS_LIMIT"]);

		return (image, null);
	}

	/// <summary>
	/// That a subject compiled with the chain test taken away (<see cref="CostSubject.Unchained"/>) is one the build
	/// refuses: a control flagged as exponential shows what the chain test keeps out only while the build keeps it out.
	/// Nothing for any other subject.
	/// </summary>
	public static void AssertRefusedByTheChainTest(CostSubject subject)
	{
		if (!subject.Unchained)
			return;

		var (_, refusal) = Compile(subject with { Unchained = false });

		Assert.NotNull(refusal);
		Assert.StartsWith("GRAM5021", refusal, StringComparison.Ordinal);
	}

	/// <summary>Compiles a grammar and reads it on every pump and every variant; the parser is let go of afterwards.</summary>
	public static CostReport Read(CostSubject subject)
	{
		var (image, refusal) = Compile(subject);

		if (image is null)
			return new CostReport(subject, [], refusal);

		CostReport? report = null;

		// A thread of its own, with room for a nest as deep as the largest rung, and the context let go of after it.
		CollectibleContext.Run(
			"ParseCost",
			image,
			assembly =>
			{
				report = Read(subject, new Probe(assembly.GetType("Probe")!, subject.Entry, ExplosiveAt(subject.Degree)));
			},
			stackSize: 256 << 20);

		return report!;
	}

	static CostReport Read(CostSubject subject, Probe probe)
	{
		if (!probe.Counts)
			return new CostReport(subject, [], "nothing counted: the grammar has no rule method and no engine");

		var pumps = subject.Pumps ?? Found(subject.Grammar, probe);

		if (pumps.Count == 0)
			return new CostReport(subject, [], "no pump found among the accepted inputs");

		var ladders = new List<CostLadder>();

		// The first ladder flagged decides: a control needs one, and a grammar held to its degree fails on one.
		foreach (var pump in pumps)
			foreach (var variant in new[] { CostVariant.Refused, CostVariant.Cut, CostVariant.Accepted })
			{
				ladders.Add(Climb(probe, pump, variant, subject.Degree, subject.Lexical));

				if (ladders[^1].Flagged)
					return new CostReport(subject, ladders, null);
			}

		return new CostReport(subject, ladders, null);
	}

	/// <summary>
	/// The input of a pump at a count of units, in a variant. Over tokens the refused input ends in the pump's own unit,
	/// which the lexer reads and the grammar does not take there; a stranger character would stop the lexer before any
	/// rule is entered.
	/// </summary>
	static string Input(CostPump pump, CostVariant variant, int units, bool lexical)
	{
		var text = pump.Text(units);

		return variant switch
		{
			CostVariant.Refused => text + (lexical ? pump.Pumped : Stranger.ToString()),
			CostVariant.Cut     => text.Length > 0 ? text[..^1] : text,
			_                   => text,
		};
	}

	/// <summary>Reads one input of one pump up the additive ladder, and then, where that did not flag it, up the doubling one.</summary>
	static CostLadder Climb(Probe probe, CostPump pump, CostVariant variant, int degree, bool lexical)
	{
		return Climb(
			(k, cap) =>
			{
				probe.Cap = cap;

				return probe.Cost(Input(pump, variant, k, lexical));
			},
			pump, variant, degree);
	}

	/// <summary>
	/// The verdict on a cost given as a function of the units, read as a grammar's is: for a test of the verdict itself, on
	/// series whose growth is known.
	/// </summary>
	public static CostLadder Climb(Func<int, long> cost, int degree)
	{
		return Climb((k, _) => (cost(k), 0.0), new CostPump("", "u", "", "", ""), CostVariant.Refused, degree);
	}

	/// <summary>
	/// The verdict on a cost given rung by rung, with the time each rung took for the message: a rung is read with the cap
	/// it may not pass, and is <see cref="long.MaxValue"/> where its reading was stopped there.
	/// </summary>
	static CostLadder Climb(Func<int, long, (long Count, double Milliseconds)> cost, CostPump pump, CostVariant variant, int degree)
	{
		var units   = new List<int>();
		var counts  = new List<long>();
		var times   = new List<double>();
		var allowed = degree + Slack;

		CostLadder Done(bool flagged, string why, double exponent)
		{
			return new CostLadder(pump, variant, units, counts, times, flagged, why, exponent);
		}

		// The cap of the degree, or, once 4 units were read, what those cost grown to 64 units at the declared degree, four
		// times over, up to 64 times the cap of the degree: a polynomial of the degree with a constant up to that
		// stays under it, and an exponential with a large constant is still not read for minutes.
		long Cap()
		{
			var at = units.IndexOf(4);

			return at < 0 || counts[at] == long.MaxValue
				? ExplosiveAt(degree)
				: (long)Math.Clamp(4.0 * counts[at] * Math.Pow(16, allowed), ExplosiveAt(degree), 64.0 * ExplosiveAt(degree));
		}

		long Rung(int k)
		{
			var (count, milliseconds) = cost(k, Cap());

			units.Add(k);
			counts.Add(count);
			times.Add(milliseconds);

			return count;
		}

		// The additive ladder, from where a reading costs enough for its growth to show.
		var start = 1;
		var first = Rung(start);

		while (first < AdditiveFloor && first != long.MaxValue && start < 16)
		{
			start++;
			first = Rung(start);
		}

		if (first == long.MaxValue || first > Cap())
			return Done(true, $"explosive: past the cap at {start} units", double.NaN);

		var additive = new List<long> { first };

		for (var k = start + 1; k <= start + 4; k++)
		{
			var count = Rung(k);

			if (count == long.MaxValue || count > Cap())
				return Done(true, $"explosive: past the cap at {k} units", double.NaN);

			additive.Add(count);
		}

		if (AdditiveExponential(additive, start, degree) is { } ratios)
			return Done(true, $"exponential: each unit from {start} costs {ratios} times the one before", double.NaN);

		// The doubling ladder.
		var doubled  = new List<long>();
		var exponent = double.NaN;

		foreach (var k in Doubling)
		{
			var count = Rung(k);

			if (count == long.MaxValue || count > Cap())
				return Done(true, string.Create(CultureInfo.InvariantCulture, $"explosive: past {Cap():N0} at {k} units"), exponent);

			doubled.Add(count);

			exponent = Verdict(doubled, degree, out var over);

			if (over)
				return Done(true, string.Create(CultureInfo.InvariantCulture, $"increment exponent {exponent:F2} over {allowed:F1}"), exponent);
		}

		return Done(false, string.Create(CultureInfo.InvariantCulture, $"increment exponent {(double.IsNaN(exponent) ? "none" : exponent.ToString("F2", CultureInfo.InvariantCulture))}"), exponent);
	}

	/// <summary>
	/// The rule the harness is built around, on the rungs of a doubling ladder read so far: the largest increment exponent
	/// (<see cref="IncrementExponents"/>), NaN where none can be read yet, and whether it is over the declared degree plus
	/// <see cref="Slack"/>.
	/// </summary>
	public static double Verdict(IReadOnlyList<long> doubled, int degree, out bool over)
	{
		var increments = IncrementExponents(doubled);
		var exponent   = increments.Count > 0 ? increments.Max() : double.NaN;

		over = exponent > degree + Slack;

		return exponent;
	}

	/// <summary>
	/// The ratios of an additive ladder from <paramref name="start"/> units where they say it is exponential, or null:
	/// every one above <see cref="AdditiveRatio"/>, the last not below the first by more than a twentieth — a constant
	/// ratio, where a polynomial's falls as the units grow — and every one above what a polynomial of the declared degree
	/// can grow a unit at its size, <c>((k + 1)/k)^(degree + 0.3)</c>. A polynomial with a constant beside it can hold its
	/// ratio for a few small units; it cannot pass that bound, so the shortcut never overrules the declared degree.
	/// </summary>
	public static string? AdditiveExponential(IReadOnlyList<long> counts, int start, int degree)
	{
		var ratios = new List<double>();

		for (var at = 1; at < counts.Count; at++)
			ratios.Add(counts[at - 1] <= 0 ? 0 : (double)counts[at] / counts[at - 1]);

		if (ratios.Count == 0 || ratios.Any(static one => one <= AdditiveRatio) || ratios[^1] < 0.95 * ratios[0])
			return null;

		for (var at = 0; at < ratios.Count; at++)
			if (ratios[at] <= Math.Pow((start + at + 1.0) / (start + at), degree + Slack))
				return null;

		return string.Join(", ", ratios.Select(static one => one.ToString("F2", CultureInfo.InvariantCulture)));
	}

	/// <summary>
	/// The increment exponents of a doubling ladder: for each three rungs in a row,
	/// <c>log2((C(4k) − C(2k)) / (C(2k) − C(k)))</c>, where the increments are large enough to read.
	/// </summary>
	public static List<double> IncrementExponents(IReadOnlyList<long> counts)
	{
		var exponents = new List<double>();

		for (var at = 2; at < counts.Count; at++)
		{
			var before = counts[at - 1] - counts[at - 2];
			var after  = counts[at] - counts[at - 1];

			if (before < LeastIncrement && after < LeastIncrement)
				continue;

			exponents.Add(Math.Log2((double)Math.Max(after, 1) / Math.Max(before, 1)));
		}

		return exponents;
	}

	/// <summary>
	/// What a doubling ladder of any sizes says against a degree: null where every increment exponent is within it, or
	/// where the cost hardly grows at all; otherwise the message that says which is not, with the counts.
	/// </summary>
	public static string? Exceeds(string what, IReadOnlyList<int> sizes, IReadOnlyList<long> counts, double degree)
	{
		var exponents = IncrementExponents(counts);

		if (exponents.Count == 0 || exponents.Max() <= degree + Slack)
			return null;

		var rungs = string.Join(", ", sizes.Select((size, at) => string.Create(CultureInfo.InvariantCulture, $"{size}: {counts[at]:N0}")));

		return string.Create(CultureInfo.InvariantCulture,
			$"{what}: increment exponents {string.Join(", ", exponents.Select(static one => one.ToString("F2", CultureInfo.InvariantCulture)))} against {degree + Slack:F1} ({rungs})");
	}

	/// <summary>
	/// The names the counters of a generated parser begin with: the entries of a rule's method and the characters its runs
	/// stepped over (<c>Count…</c>), the engine's steps and runs, the records a close searched back over, a commit put out
	/// and the end of a recovering turn looked at, and the sets of ties looked at. A walk a counter of its own counts and
	/// nothing else does is cost that rule entries and engine steps do not see.
	/// </summary>
	static readonly string[] Counted = ["Count", "Stepped", "Scanned", "Searched", "PassedOver", "TurnWalked", "TiesVisited"];

	/// <summary>
	/// The counters of a generated parser compiled with them (<c>DOTGRAM_COUNTS</c>): the entries of its rules' methods, its
	/// engine's steps, the characters its runs stepped over and its other walks (<c>Count…</c>, <c>Stepped…</c>,
	/// <c>Scanned…</c>), and a host's own <c>CountHost</c>; every static <see cref="long"/> of those names in its class and
	/// the classes inside it.
	/// </summary>
	public static List<FieldInfo> Counters(Type type)
	{
		return
		[
			.. new[] { type }
				.Concat(type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
				.Where(static one => !one.ContainsGenericParameters)
				.SelectMany(static one => one.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static))
				.Where(static field => field.FieldType == typeof(long) && !field.IsLiteral && !field.IsInitOnly &&
					Counted.Any(prefix => field.Name.StartsWith(prefix, StringComparison.Ordinal))),
		];
	}

	/// <summary>
	/// The pumps of a grammar: among its shortest accepted strings, the splits whose middle, and the part that echoes it,
	/// can be repeated with the string still accepted; the costliest refusals of them, one for each middle.
	/// </summary>
	static List<CostPump> Found(string grammar, Probe probe)
	{
		var alphabet  = Alphabet(grammar);
		var longest   = 1;

		while (longest < 7 && Math.Pow(alphabet.Length, longest + 1) <= 4000)
			longest++;

		// Short inputs read with a low cap: a grammar that is exponential in them is not read to the explosive cap for each.
		var cap = probe.Cap;

		probe.Cap = SearchCap;

		var accepted = Strings(alphabet, longest).Where(probe.Accepts).Take(12).ToList();
		var found    = new Dictionary<(string, string), CostPump>();

		foreach (var text in accepted)
			for (var i = 0; i < text.Length; i++)
				for (var j = i + 1; j <= Math.Min(text.Length, i + 3); j++)
					for (var l = j; l <= text.Length; l++)
						for (var m = l; m <= Math.Min(text.Length, l + 3); m++)
						{
							var pump = new CostPump(text[..i], text[i..j], text[j..l], text[l..m], text[m..]);

							if (found.ContainsKey((pump.Pumped, pump.Echo)) || found.Count >= 24)
								continue;

							if (probe.Accepts(pump.Text(2)) && probe.Accepts(pump.Text(3)))
								found[(pump.Pumped, pump.Echo)] = pump;
						}

		List<CostPump> chosen =
		[
			.. found.Values
				.OrderByDescending(pump => probe.Cost(Input(pump, CostVariant.Refused, 3, lexical: false)).Count)
				.ThenBy(static pump => pump.Text(1).Length)
				.Take(MostPumps),
		];

		probe.Cap = cap;

		return chosen;
	}

	/// <summary>The characters a grammar's literals name, and those its recognizers move over.</summary>
	static string Alphabet(string grammar)
	{
		var letters = new SortedSet<char>();

		for (var at = 0; at < grammar.Length; at++)
		{
			if (grammar[at] is not ('\'' or '"'))
				continue;

			var quote = grammar[at];
			var end   = grammar.IndexOf(quote, at + 1);

			if (end < 0)
				break;

			foreach (var one in grammar[(at + 1)..end])
				if (one != '\\')
					letters.Add(one);

			at = end;
		}

		if (grammar.Contains("..", StringComparison.Ordinal))
			letters.Remove('.');

		if (grammar.Contains("'0'..'9'", StringComparison.Ordinal))
			letters.Add('1');

		if (grammar.Contains("@Ws", StringComparison.Ordinal))
			letters.Add(' ');

		if (grammar.Contains("@Half", StringComparison.Ordinal) || grammar.Contains("@Dot", StringComparison.Ordinal))
			letters.Add('.');

		if (grammar.Contains("@OnB", StringComparison.Ordinal))
			letters.Add('b');

		letters.Remove(Stranger);

		return string.Concat(letters);
	}

	/// <summary>Every string over an alphabet up to a length, the shorter first.</summary>
	static IEnumerable<string> Strings(string alphabet, int longest)
	{
		var level = new List<string> { "" };

		yield return "";

		for (var length = 1; length <= longest; length++)
		{
			level = [.. level.SelectMany(prefix => alphabet.Select(c => prefix + c))];

			foreach (var one in level)
				yield return one;
		}
	}

	/// <summary>A compiled grammar's publication and its counters, read on the thread that loaded it.</summary>
	sealed class Probe
	{
		readonly MethodInfo _read;
		readonly Type? _context;
		readonly List<FieldInfo> _counters;

		public Probe(Type type, string entry, long cap)
		{
			_context = type.GetNestedType("Ctx");
			_read    = type.GetMethods().First(one =>
				one.Name == "TryParse" + entry && one.ReturnType != typeof(bool) &&
				one.GetParameters().Select(static parameter => parameter.ParameterType).SequenceEqual(
					one.GetParameters().Length == 2 && one.GetParameters()[1].ParameterType == _context ? [typeof(string), _context!] : new[] { typeof(string) }));

			_counters = Counters(type);

			Assert.Contains(_counters, static field => field.Name == "CountHost");

			_cap        = type.GetField("Cap")!;
			_resetLimit = type.GetMethod("ResetLimit")!;
			_cap.SetValue(null, cap);
		}

		readonly FieldInfo _cap;

		readonly MethodInfo _resetLimit;

		/// <summary>The work past which a reading is given up in the middle, as the cap it is set to now.</summary>
		public long Cap
		{
			get { return (long)_cap.GetValue(null)!; }
			set { _cap.SetValue(null, value); }
		}

		/// <summary>
		/// Whether the generated code counts anything besides the host: a grammar compiled whole into a scanner has no
		/// rule to enter and no engine, and what it costs is not seen here.
		/// </summary>
		public bool Counts => _counters.Count > 1;

		/// <summary>Whether a short input is accepted; one whose reading passes the cap is not.</summary>
		public bool Accepts(string text)
		{
			return Run(text).Accepted;
		}

		/// <summary>The work of one reading from a fresh zero, <see cref="long.MaxValue"/> past the cap, and its time.</summary>
		public (long Count, double Milliseconds) Cost(string text)
		{
			var watch = Stopwatch.StartNew();

			var (_, passed) = Run(text);

			var elapsed = watch.Elapsed.TotalMilliseconds;

			return (passed ? long.MaxValue : _counters.Sum(static field => (long)field.GetValue(null)!), elapsed);
		}

		(bool Accepted, bool Passed) Run(string text)
		{
			foreach (var counter in _counters)
				counter.SetValue(null, 0L);

			_resetLimit.Invoke(null, null);

			object match;

			try
			{
				match = _read.Invoke(null, _read.GetParameters().Length == 2 ? [text, Activator.CreateInstance(_context!)] : [text])!;
			}
			catch (TargetInvocationException thrown) when (thrown.InnerException is InvalidOperationException { Message: "past the cap" })
			{
				return (false, true);
			}

			return ((bool)match.GetType().GetProperty("IsSuccess")!.GetValue(match)!, false);
		}
	}
}
