using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;

using DotGram.Tests.SlowShapes;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Entries into a recursive rule, counted, for three small grammars whose refusal or acceptance reads the same continuation through a rule once for
/// every reading of the nest below it: the numbers a later change to how such a rule is read is judged against.
/// </summary>
/// <remarks>
/// <para>
/// Each grammar nests a rule (<c>R</c>, <c>P</c>) whose inner part is two runs that can split the same characters in every way. In <c>nest</c> the rule is
/// reached from two places in itself, so that a refusal after the nest reads it again once for every way the nest below was read: the entries into
/// <c>R</c> double with every level, 6,291,452 at twenty. In <c>lookok</c> and <c>notlook</c> a lookahead stands after the nest, one that succeeds and one that
/// fails, and the text is refused after it with the nest read once: the entries into <c>P</c> grow with the square root of the length, which is what a change
/// that remembers answers must not make worse.
/// </para>
/// <para>
/// A row holds the entries from above, to the count recorded when this was written: a change that reads the rule fewer times passes, and says so, and the line
/// to lower is in the message. The counters are static, so this is in <see cref="Alone"/>. <c>SLOWSHAPES_REPORT</c> names a directory the table is appended to.
/// </para>
/// </remarks>
[Collection(typeof(Alone))]
public sealed class CountedRecursionProbeTests(Xunit.ITestOutputHelper output)
{
	const string Nest =
		"""
		using DotGram;
		namespace DotGram.Probes.Nest { [Gram(@"
			Start = R & '!'
			R     = '[' & P & R & ']' | 'e'
			P     = '(' & P & ')' | Bs & Cs
			Bs    = 'b'*
			Cs    = 'b'*
			parse Start
			")] public static partial class G { } }
		""";

	const string LookOk =
		"""
		using DotGram;
		namespace DotGram.Probes.LookOk { [Gram(@"
			Start = P & ?=(As & 'c') & '!'
			P     = '(' & P & ')' | Bs & Cs
			Bs    = 'b'*
			Cs    = 'b'*
			As    = 'a'*
			parse Start
			")] public static partial class G { } }
		""";

	const string NotLook =
		"""
		using DotGram;
		namespace DotGram.Probes.NotLook { [Gram(@"
			Start = P & ?!(As & 'c') & As
			P     = '(' & P & ')' | Bs & Cs
			Bs    = 'b'*
			Cs    = 'b'*
			As    = 'a'*
			parse Start
			")] public static partial class G { } }
		""";

	static string Copies(string text, int count)
	{
		return string.Concat(Enumerable.Repeat(text, Math.Max(0, count)));
	}

	/// <summary>A probe: its namespace, its source, the rule whose entries are held, and the text at a size.</summary>
	sealed record Probe(string Name, string Namespace, string Source, string Rule, Func<int, string> Text, bool Accepted);

	static readonly Probe[] Probes =
	[
		new("nest", "DotGram.Probes.Nest", Nest, "R", static m => Copies("[b", m) + "z", false),

		// The head is `b` twice the square root of n times, then n of `a`: the nest of `P` is a run that splits in as many ways as it has characters.
		new("lookok", "DotGram.Probes.LookOk", LookOk, "P", static n => Copies("b", 2 * (int)Math.Sqrt(n)) + Copies("a", n) + "c", false),
		new("notlook", "DotGram.Probes.NotLook", NotLook, "P", static n => Copies("b", 2 * (int)Math.Sqrt(n)) + Copies("a", n) + "c", false),
	];

	/// <summary>The entries into the rule at each size on the build this was written on, with no guard: what a change is held under.</summary>
	static readonly Dictionary<(string Probe, int Size), long> Recorded = new()
	{
		[("nest", 4)]        = 92,
		[("nest", 8)]        = 1_532,
		[("nest", 12)]       = 24_572,
		[("nest", 16)]       = 393_212,
		[("nest", 20)]       = 6_291_452,
		[("lookok", 8192)]   = 362,
		[("lookok", 16384)]  = 514,
		[("lookok", 32768)]  = 726,
		[("lookok", 65536)]  = 1_026,
		[("notlook", 8192)]  = 362,
		[("notlook", 16384)] = 514,
		[("notlook", 32768)] = 726,
		[("notlook", 65536)] = 1_026,
	};

	public static IEnumerable<TheoryDataRow<string, int>> Rows()
	{
		return Recorded.Keys.Select(static key => new TheoryDataRow<string, int>(key.Probe, key.Size));
	}

	[Theory]
	[MemberData(nameof(Rows))]
	public void A_recursive_rule_is_entered_no_more_often_than_it_was_recorded(string name, int size)
	{
		var probe  = Probes.Single(one => one.Name == name);
		var parser = SlowShapeCompiler.Compile("Probe" + name, probe.Namespace, "G", probe.Source);
		var text   = probe.Text(size);

		var counters = parser.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
			.SelectMany(static type => type.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static))
			.Where(static field => field.Name.StartsWith("Count", StringComparison.Ordinal) && field.FieldType == typeof(long))
			.ToList();

		Assert.NotEmpty(counters);

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		var read = parser.GetMethod("TryParseStart", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, binder: null, [typeof(string)], modifiers: null)!;

		object? match = null;

		// On a stack with room for the nest, as the kept shapes are read.
		var thread = new Thread(() => match = read.Invoke(null, [text]), 512 * 1024 * 1024);

		thread.Start();
		thread.Join();

		Assert.Equal(probe.Accepted, (bool)match!.GetType().GetProperty("IsSuccess")!.GetValue(match)!);

		var byRule = counters.GroupBy(static field => field.Name["Count".Length..])
			.ToDictionary(static group => group.Key, static group => group.Sum(static field => (long)field.GetValue(null)!));

		var entries = byRule.GetValueOrDefault("Entered_" + probe.Rule);
		var others  = string.Join(" ", byRule.Where(static pair => pair.Value > 0 && pair.Key.StartsWith("Entered_", StringComparison.Ordinal)).OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => pair.Key + "=" + pair.Value));
		var lines   = new List<string>
		{
			FormattableString.Invariant($"{name} | size {size:N0} | {text.Length:N0} characters | entries into {probe.Rule} {entries:N0} | {others}"),
		};

		foreach (var line in lines)
			output.WriteLine(line);

		SlowShapeLadder.Report(lines);

		var recorded = Recorded[(name, size)];

		Assert.True(entries <= recorded, $"{name} at {size}: {entries:N0} entries into {probe.Rule}, recorded {recorded:N0}: the rule is entered more often than it was.");

		if (entries < recorded)
			output.WriteLine($"{name} at {size}: IMPROVED, {entries:N0} entries into {probe.Rule}, recorded {recorded:N0}; lower the record.");
	}
}
