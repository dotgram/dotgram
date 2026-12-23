using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

using DotGram.Generation;
using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// The generator over a diamond of rules — each a choice of two alternatives that reach the one below — held to a
/// polynomial in its depth by counts, never by a clock: the bytes the normalizer allocates and the characters of C# the
/// generator writes, on a ladder of doubling depths.
/// </summary>
/// <remarks>
/// <para>
/// A diamond has two to its depth paths down and only as many rules as it is deep, so whatever is done once a path and
/// not once a rule shows here at once. Two such things did. The forwarding rules were resolved down every path, which
/// took the normalizer hundreds of megabytes at twenty levels and gigabytes past that, more where the rules were
/// declared top down; and a small rule was written into its callers as long as its copy stayed under sixty-five
/// thousand nodes, so a diamond of them came to megabytes of C# a rule.
/// </para>
/// <para>
/// Each ladder is climbed only while it holds: a rung past the bound is the last one read, so a regression fails here in
/// seconds rather than running the machine out of memory.
/// </para>
/// <para>
/// Run alone. The bytes are counted on this thread, but what this thread allocates is not the same with the whole
/// suite beside it: the normalizer reads through Roslyn, whose pools and caches are the process's, and a reading that
/// finds the pooled one taken by another thread builds its own. With threads parsing C# beside it, the normalizer's
/// bytes for one diamond went from 541 thousand, the same in every quiet run, to as much as three million, and a
/// ladder read an increment exponent of 2.72 at sixteen levels on a full run where alone it is 1.14. A minimum of three
/// readings a rung did not hold either: the pools stay taken for as long as the neighbours run.
/// </para>
/// </remarks>
[Collection(typeof(GeneratorCostTests.Alone))]
public sealed class DiamondGrowthTests
{
	/// <summary>The degree the counts are held to in the depth.</summary>
	const double Degree = 2;

	/// <summary>What an increment exponent may exceed <see cref="Degree"/> by.</summary>
	const double Slack = 0.3;

	/// <summary>The part of a count below which an increment of it is too small to read an exponent from.</summary>
	const long Unreadable = 16;

	/// <summary>
	/// The rules of a diamond <paramref name="depth"/> deep over a base that reads one character of two, its top named
	/// <c>B</c> and the depth.
	/// </summary>
	/// <param name="family">
	/// <c>forwarders</c>: each rule a choice of two calls of the one below and nothing else (<c>B1 = B0 | B0</c>);
	/// <c>valued forwarders</c>: the same, each handing back the value it captured; <c>host diamond</c>: each a choice of
	/// the one below and a letter, over a base that calls a recognizer of the host, so that none of it is read as one
	/// lexeme.
	/// </param>
	/// <param name="topDown">Whether the rules are declared from the top down rather than from the base up.</param>
	internal static string Rules(string family, int depth, bool topDown = false)
	{
		var handed = family.EndsWith(Handed, StringComparison.Ordinal);
		var shape  = handed ? family.Substring(0, family.Length - Handed.Length) : family;
		var guard  = handed ? " & when @(context.On)" : "";
		var lines  = new List<string>
		{
			shape switch
			{
				"valued forwarders" => $"B0 : @string = 'a'{guard} => @(\"a\") | 'b' => @(\"b\")",
				"host diamond"      => "B0 = @Ws & 'a' | 'b'",
				_                   => $"B0 = 'a'{guard} | 'b'",
			},
		};

		for (var level = 1; level <= depth; level++)
		{
			lines.Add(shape switch
			{
				"valued forwarders" => string.Create(CultureInfo.InvariantCulture, $"B{level} : @string = x: B{level - 1} => @(x) | y: B{level - 1} => @(y)"),
				"host diamond"      => string.Create(CultureInfo.InvariantCulture, $"B{level} = B{level - 1} & 'x' | B{level - 1} & 'y'"),
				_                   => string.Create(CultureInfo.InvariantCulture, $"B{level} = B{level - 1} | B{level - 1}"),
			});
		}

		if (topDown)
			lines.Reverse();

		return (handed ? "context : @Ctx\n" : "") + string.Join("\n", lines) + "\n";
	}

	/// <summary>
	/// What a family's name ends with where its base has a guard that is handed the grammar's context: every way down is
	/// then a reading the grammar asks for, and what is held is that none of them is written out.
	/// </summary>
	const string Handed = ", context";

	/// <summary>The bytes this thread allocates normalizing the family with its top published.</summary>
	static long NormalizerBytes(string family, int depth, bool topDown)
	{
		var grammar = Rules(family, depth, topDown) + string.Create(CultureInfo.InvariantCulture, $"parse B{depth}\n");
		var parsed  = GramCompiler.Read(grammar, RoslynCSharpScanner.Instance);
		var model   = GrammarBinder.Bind(parsed.File, null, grammar.Length);
		var before  = GC.GetAllocatedBytesForCurrentThread();

		GrammarNormalizer.Normalize(model, scanner: RoslynCSharpScanner.Instance);

		return GC.GetAllocatedBytesForCurrentThread() - before;
	}

	/// <summary>The characters of C# the generator writes for a publication of the top of the family.</summary>
	static long GeneratedSize(string family, int depth, bool direct)
	{
		var grammar = Rules(family, depth) + string.Create(CultureInfo.InvariantCulture, $"Start = B{depth} & eof\nparse Start\n");
		var result  = GramCompiler.Compile(grammar, new GramCompilerOptions
		{
			ClassName      = "Probe",
			Direct         = direct,
			SymbolResolver = PermissiveSymbolResolver.Instance,
			CSharpScanner  = RoslynCSharpScanner.Instance,
		});

		Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

		return result.Sources.Sum(static one => (long)one.Text.Length);
	}

	/// <summary>
	/// Why a ladder of counts is not within <see cref="Degree"/>, or null where it is: an increment exponent past it
	/// (<c>log2((C(4k) − C(2k)) / (C(2k) − C(k)))</c>), or a rung past what the first one grows to at that degree.
	/// </summary>
	/// <remarks>
	/// The second test is for a count that stops growing where a ceiling takes over: there the increments shrink, and
	/// only the rung itself says how far it got first. An exponent is read only from an increment of at least a
	/// <see cref="Unreadable"/>th of the count it grew from: below that, a step of the copies' boundary moves it more
	/// than the depth does.
	/// </remarks>
	static string? Exceeds(IReadOnlyList<int> depths, IReadOnlyList<long> counts)
	{
		var allowed = Degree + Slack;
		var said    = string.Join(", ", depths.Zip(counts, static (depth, count) => string.Create(CultureInfo.InvariantCulture, $"{depth}: {count:N0}")));

		for (var at = 1; at < counts.Count; at++)
		{
			if (counts[at] > counts[0] * Math.Pow((double)depths[at] / depths[0], allowed))
				return string.Create(CultureInfo.InvariantCulture, $"depth {depths[at]} past {allowed:F1} of depth {depths[0]} ({said})");

			if (at < 2)
				continue;

			var before = counts[at - 1] - counts[at - 2];
			var after  = Math.Max(counts[at] - counts[at - 1], 1);

			// An increment too small against the count to read a growth from: the count hardly grew, or fell.
			if (before < counts[at - 1] / Unreadable)
				continue;

			if (Math.Log2((double)after / before) > allowed)
				return string.Create(CultureInfo.InvariantCulture, $"increment exponent {Math.Log2((double)after / before):F2} at depth {depths[at]} past {allowed:F1} ({said})");
		}

		return null;
	}

	/// <summary>Climbs a ladder and stops at the first rung past the degree, which is then what it says.</summary>
	internal static string? Climb(IReadOnlyList<int> ladder, Func<int, long> count)
	{
		var depths = new List<int>();
		var counts = new List<long>();

		foreach (var depth in ladder)
		{
			depths.Add(depth);
			counts.Add(count(depth));

			if (Exceeds(depths, counts) is { } why)
				return why;
		}

		TestContext.Current.SendDiagnosticMessage(string.Join(", ", depths.Zip(counts, static (depth, one) => string.Create(CultureInfo.InvariantCulture, $"{depth}: {one:N0}"))));

		return null;
	}

	public static TheoryData<string, bool> Forwarders => new()
	{
		{ "forwarders", false },
		{ "forwarders", true },
		{ "valued forwarders", false },
		{ "valued forwarders", true },
		{ "forwarders" + Handed, false },
		{ "forwarders" + Handed, true },
		{ "valued forwarders" + Handed, false },
		{ "valued forwarders" + Handed, true },
	};

	/// <summary>
	/// The normalizer resolves each forwarding rule of a diamond once, in either order of declaration: its memory grows
	/// with the depth to sixty-four levels, where once it was two to the depth and was out of reach by thirty. The same
	/// where a hook is handed the context and every way down is read: a rule that reaches a source twice is then left a
	/// rule, and no list holds a source once a way.
	/// </summary>
	[Theory]
	[MemberData(nameof(Forwarders))]
	public void The_normalizer_resolves_a_diamond_of_forwarders_once_a_rule(string family, bool topDown)
	{
		// Once before, so that what the first call allocates of its own is not read as the work of the smallest: cold,
		// the first rung reads three times what it does after.
		NormalizerBytes(family, 4, topDown);

		Assert.Null(Climb([4, 8, 16, 32, 64], depth => NormalizerBytes(family, depth, topDown)));
	}

	public static TheoryData<string, bool> Families => new()
	{
		{ "forwarders", true },
		{ "forwarders", false },
		{ "valued forwarders", true },
		{ "valued forwarders", false },
		{ "host diamond", true },
		{ "host diamond", false },
		{ "forwarders" + Handed, true },
		{ "forwarders" + Handed, false },
		{ "valued forwarders" + Handed, true },
		{ "valued forwarders" + Handed, false },
	};

	/// <summary>
	/// What the generator writes for a diamond grows with its depth at most to the degree, by methods and in the engine:
	/// forwarders come to the rule they forward, and a diamond of small rules keeps a rule's boundary where copying it
	/// into its callers would write it many times over.
	/// </summary>
	/// <remarks>
	/// The levels below the first boundary are copied, so what is written doubles with each of them up to that boundary,
	/// eight or nine levels down: the ladder starts at six, where a copy as far as the old ceiling was a hundred times what
	/// it is now. The engine writes the rule at the boundary with both its copies of the level below in it, as many
	/// nodes as the boundary allows twice over, so its ladder starts past the boundary.
	/// </remarks>
	[Theory]
	[MemberData(nameof(Families))]
	public void What_is_written_for_a_diamond_grows_within_the_degree(string family, bool direct)
	{
		int[] ladder = family == "host diamond" && !direct ? [10, 20, 40] : [6, 12, 24, 48];

		Assert.Null(Climb(ladder, depth => GeneratedSize(family, depth, direct)));
	}

	/// <summary>
	/// What is written into one rule grows with its calls and not with what each call would copy. A rule that comes to
	/// three thousand nodes and is called forty times by one rule keeps a boundary of its own: written out forty times
	/// it was a hundred and twenty thousand nodes in one method, fourteen megabytes the C# compiler ran out of memory
	/// on. A few calls are copies still.
	/// </summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void A_rule_one_rule_calls_many_times_is_written_once(bool direct)
	{
		const int depth = 8;

		long Written(int calls)
		{
			var grammar = Rules("host diamond", depth) +
				string.Create(CultureInfo.InvariantCulture, $"Start = {string.Join(" & ", Enumerable.Repeat($"B{depth}", calls))} & eof\nparse Start\n");
			var result  = GramCompiler.Compile(grammar, new GramCompilerOptions
			{
				ClassName      = "Probe",
				Direct         = direct,
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});

			Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

			return result.Sources.Sum(static one => (long)one.Text.Length);
		}

		var once   = Written(1);
		var twice  = Written(2);
		var forty  = Written(40);
		var eighty = Written(80);

		Assert.True(twice > once * 3 / 2, $"two calls are two copies: {once:N0}, {twice:N0}");
		Assert.True(forty < once * 2, $"forty calls are forty calls: {once:N0}, {forty:N0}");
		Assert.True(eighty - forty < once / 4, $"and eighty are forty more: {forty:N0}, {eighty:N0}");
	}
}
