using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using DotGram.Grammar;
using DotGram.Grammar.Model;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// Rules that can read nothing and call one another: the shared-recursion analysis
/// (<see cref="SharedRecursion"/>) ends within the steps it is allowed, and the generator answers
/// such a grammar in seconds and without gigabytes.
/// </summary>
/// <remarks>
/// <para>
/// The analysis follows every way a configuration reaches its next letter. Its cut-offs held how
/// deep that goes and not how wide, and where rules that may read nothing call one another the ways
/// multiply with every order of the calls: a grammar of ten rules, from a generator of random
/// grammars, ran the compiler past ten gigabytes in three minutes and did not come back. It is here,
/// and beside it four of its rules that still do not finish.
/// </para>
/// <para>
/// Then grammars of the same family, at random: rules in an order, where a rule may begin with a
/// call only to a later one, so that nothing is left recursive, and calls back to any rule only after
/// a letter; alternatives that read nothing; and an option before a lookahead into a later rule. Of
/// the first two hundred such grammars, seventeen did not finish in six seconds. Each is held to the
/// search's step budget, to an allocation a runaway passes in a moment, and to a time.
/// </para>
/// <para>
/// Seeded, so a failure is a failure again tomorrow, and the seed is in the message.
/// </para>
/// </remarks>
public sealed class SharedRecursionBudgetTests
{
	/// <summary>
	/// What the search may take past <see cref="SharedRecursion.Effort"/>: a step that finds it spent
	/// ends what it is doing, and every expansion under way pays one step more to learn it.
	/// </summary>
	const long Overshoot = 1_000_000;

	/// <summary>What one grammar of these may allocate while it is compiled. A runaway passes it in seconds.</summary>
	const long Allocation = 4L << 30;

	/// <summary>
	/// How long one grammar may take to be compiled, on a loaded machine. A grammar that reaches the
	/// search's budget takes two seconds alone, and took a minute beside the whole suite on half the
	/// processors; a runaway does not come back in hours.
	/// </summary>
	static readonly TimeSpan Budget = TimeSpan.FromSeconds(300);

	/// <summary>The grammars the generator did not come back from, by name.</summary>
	static readonly Dictionary<string, string> Runaways = new(StringComparer.Ordinal)
	{
		// As the generator of random grammars wrote it: past ten gigabytes in three minutes.
		["reported"] = """
			R0 = R8? | (R3 | R4 & ?!R3) & ?=R7 | (R9 & R9)? & R6 & "x"?
			R1 = "ab" & ['a'..'c'] | (['a'|'b'] & (R8 & R7 & ['a'|'b']* | ('c' & 'b'? & ['a'..'c'] & ['0'..'9'])? & ?!R8 | R1 & ['a'|'b']) | R4 & ['a'|'b'] & R4?) & ('c' & R1)? & R4
			R2 = R9 & R5? & (?!R9 | "If") | ('c' & 'A'? | R6? | ['a'..'c']) | 'y' & (?=R3 & "if"i? & "x" | R6? & R0 & R3?)
			R3 = R3 & 'c' | (('a'i & R6 & R8)* & ("if"i & R5 & ('A' & 'y')* & 'y')+ & ('A' & R0 & R7)?)
			R4 = 'b' | ("if"i & R4?)* & ?=R5
			R5 = R6 & ?=R8 & R6 | R6 & 'a'i & R6
			R6 = R9 | R7? & R8 | R8 & ('a'i & R7 & R0?)?
			R7 = (R8 & R8?) & R9 | ?=R8 & R8 & R9?
			R8 = R9 | (R9 | R9) & R9 | ('A' & R9? & R0 & ?=R3)? & ?=R9 & ('b' & "if"i)
			R9 = ("x" & R9 & R6 | 'b'* & "if"i?) | "ab"* | "if"i
			parse R0
			""",

		// Four of its rules that still do not finish: comparisons for minutes, in a flat 200 MB.
		["small"] = """
			R0 = R7 & R8
			R7 = R8 & R8 & R9
			R8 = 'q' | R9 & R9 | ('A' & R9? & R0)? & ?=R9 & 'b'
			R9 = "x" & R9 & R0 | 'b'* & "if"i? | "ab"* | "if"i
			parse R0
			""",
	};

	public static TheoryData<string> Names { get; } = new() { "reported", "small" };

	[Theory]
	[MemberData(nameof(Names))]
	public void A_runaway_grammar_compiles_within_the_budget(string name)
	{
		var (diagnostics, searched, allocated) = Compiled(Runaways[name], name);

		Assert.DoesNotContain(diagnostics, static one => one.Severity == GramSeverity.Error);
		Assert.NotNull(searched);
		Assert.True(
			searched.Work <= SharedRecursion.Effort + Overshoot,
			$"{name}: the search took {searched.Work} steps, past its budget of {SharedRecursion.Effort}");

		// The budget is what ended it: without one it did not end.
		Assert.True(searched.PastEffort > 0, $"{name}: the search did not reach its budget, and so does not show it");
		Assert.True(allocated < Allocation, $"{name}: compiling it allocated {allocated >> 20} MB");
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	public void A_grammar_of_the_family_compiles_in_bounded_time_and_memory(int seed)
	{
		var random   = new Random(seed * 7907);
		var compiled = 0;

		for (var round = 0; compiled < 12; round++)
		{
			var grammar = Generate(random);
			var context = $"seed {seed}, round {round}";

			var (_, searched, allocated) = Compiled(grammar, context);

			Assert.True(allocated < Allocation, $"{context}: compiling it allocated {allocated >> 20} MB\n\n{grammar}");

			// Refused before the search: nothing of this family to hold.
			if (searched is null)
				continue;

			compiled++;

			Assert.True(
				searched.Work <= SharedRecursion.Effort + Overshoot,
				$"{context}: the search took {searched.Work} steps, past its budget of {SharedRecursion.Effort}\n\n{grammar}");
		}
	}

	/// <summary>
	/// One grammar of the family: three to eight rules, each of one to four alternatives, of which a
	/// rule's leading calls go only to later rules.
	/// </summary>
	static string Generate(Random random)
	{
		var count = random.Next(3, 9);
		var text  = new StringBuilder();

		for (var rule = 0; rule < count; rule++)
		{
			var alternatives = new string[random.Next(1, 5)];

			for (var at = 0; at < alternatives.Length; at++)
				alternatives[at] = Alternative(random, rule, count);

			text.Append(CultureInfo.InvariantCulture, $"R{rule} = {string.Join(" | ", alternatives)}\n");
		}

		text.Append("parse R0\n");

		return text.ToString();
	}

	static string Alternative(Random random, int rule, int count)
	{
		var later = rule + 1 < count;
		var pick  = random.NextDouble();

		// Calls into later rules, some of them optional.
		if (later && pick < 0.35)
		{
			var calls = new string[random.Next(1, 4)];

			for (var at = 0; at < calls.Length; at++)
				calls[at] = Later(random, rule, count) + (random.Next(5) == 0 ? "?" : "");

			return string.Join(" & ", calls);
		}

		// A letter, then calls back into any rule.
		if (pick < 0.6)
		{
			var calls = new string[random.Next(1, 3)];

			for (var at = 0; at < calls.Length; at++)
				calls[at] = $"R{random.Next(count)}" + (random.Next(10) < 3 ? "?" : "");

			return Letter(random) + " & " + string.Join(" & ", calls);
		}

		// Something that may read nothing.
		if (pick < 0.85 || !later)
		{
			return random.Next(5) switch
			{
				0 => "'b'*",
				1 => "\"ab\"*",
				2 => "\"if\"i?",
				3 => "'b'* & \"if\"i?",
				_ => "'c'?",
			};
		}

		return $"({Letter(random)} & R{random.Next(count)}? & R{random.Next(count)})? & ?={Later(random, rule, count)}";
	}

	static string Later(Random random, int rule, int count)
	{
		return $"R{random.Next(rule + 1, count)}";
	}

	static string Letter(Random random)
	{
		return random.Next(7) switch
		{
			0 => "'a'",
			1 => "'b'",
			2 => "'c'",
			3 => "'A'",
			4 => "'x'",
			5 => "\"if\"i",
			_ => "\"ab\"",
		};
	}

	/// <summary>
	/// The grammar compiled on a thread of its own, within <see cref="Budget"/>: its diagnostics, what
	/// the shared-recursion search cost (null where the grammar was refused before it), and what the
	/// thread allocated. The generator does not start threads of its own.
	/// </summary>
	static (GramDiagnostic[] Diagnostics, SharedRecursion.Result? Searched, long Allocated) Compiled(string grammar, string context)
	{
		var work = Task.Factory.StartNew(
			() =>
			{
				SharedRecursion.Result? searched = null;

				var options = new GramCompilerOptions
				{
					ClassName               = "Grammar",
					SharedRecursionSearched = one => searched = one,
				};

				var before = GC.GetAllocatedBytesForCurrentThread();
				var result = GramCompiler.Compile(grammar, options);

				return (result.Diagnostics.ToArray(), searched, GC.GetAllocatedBytesForCurrentThread() - before);
			},
			TaskCreationOptions.LongRunning);

		// A compilation that does not come back cannot be stopped, and is left running: the test
		// fails with the grammar instead of holding the suite.
		Assert.True(work.Wait(Budget), $"{context}: no answer in {Budget.TotalSeconds} s\n\n{grammar}");

		return work.Result;
	}
}
