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
/// What the grammars of <see cref="SharedRecursionBudgetTests"/> are and how one is compiled and held: shared with
/// DotGram.Tests.Slow, which reads them all, where DotGram.Tests reads one of the runaways.
/// </summary>
public sealed partial class SharedRecursionBudgetTests
{
	/// <summary>
	/// What the search may take past its budget of steps (<see cref="SharedRecursion.Result.Budget"/>): a step that finds it spent
	/// ends what it is doing, and every expansion under way pays one step more to learn it.
	/// </summary>
	const long Overshoot = 1_000_000;

	/// <summary>What one grammar of these may allocate while it is compiled. A runaway passes it in seconds.</summary>
	const long Allocation = 4L << 30;

	/// <summary>
	/// How long one grammar may take to be compiled. A grammar that reaches the search's budget takes
	/// a few seconds alone; a runaway does not come back in hours.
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

	/// <summary>Twenty-nine rules, nearly all of which may read nothing, that all call one another.</summary>
	const string Beyond = """
		R0 = "ab"* | R26 & R4
		R1 = "if"i? | ('A' & R28? & R28)? & ?=R16
		R2 = R3 & R7?
		R3 = R13 & R8 & R4? | 'c'? | R4?
		R4 = R22 & R26 & R9? | R17 & R20 & R26
		R5 = R11? & R16 | "ab"* | "if"i?
		R6 = 'c' & R25 & R28
		R7 = R11 & R10 & R11
		R8 = R12 & R17 | ('A' & R25? & R3)? & ?=R21 | ("ab" & R5? & R2)? & ?=R17
		R9 = 'a' & R24?
		R10 = 'a' & R6 & R2 | "ab" & R8? | 'c' & R5? | ('a' & R3? & R17)? & ?=R23
		R11 = R12 & R12? | 'b'* & "if"i?
		R12 = R22 & R16 | 'b'* & "if"i? | "if"i?
		R13 = 'b'* & "if"i? | R14 & R19?
		R14 = ("ab" & R8? & R25)? & ?=R20 | ('b' & R0? & R11)? & ?=R16 | "if"i & R16 & R20 | ("ab" & R15? & R4)? & ?=R19
		R15 = R23 & R20 | R24
		R16 = "ab"* | R26 & R23 & R20 | R18 & R23 & R20 | 'A' & R21 & R16?
		R17 = "if"i & R17? & R28 | 'c'? | 'c' & R0? & R18 | ('x' & R28? & R16)? & ?=R23
		R18 = 'b'* & "if"i? | R21?
		R19 = ("if"i & R27? & R6)? & ?=R28
		R20 = 'b'* | R22 & R23 | R23 & R27 & R23 | ('b' & R27? & R9)? & ?=R21
		R21 = ("ab" & R23? & R19)? & ?=R26 | 'c'? | 'c'? | 'b'*
		R22 = R27? | "if"i? | R26 & R27 & R25
		R23 = R27 & R27 & R27 | R26 & R27 & R26? | "if"i & R2 & R5
		R24 = 'b' & R2 | R26? & R28
		R25 = R27 & R27 | 'c' & R8? | "if"i & R17
		R26 = R27? & R27 | 'b' & R12? & R2
		R27 = ("if"i & R25? & R28)? & ?=R28 | R28
		R28 = 'b'* | 'x' & R18? & R17
		parse R0
		""";

	/// <summary>A runaway of <see cref="Runaways"/> is read in full: no error, no expansion cut and within the allocation.</summary>
	static void ReadInFull(string name)
	{
		var (diagnostics, searched, allocated) = Compiled(Runaways[name], name);

		Assert.DoesNotContain(diagnostics, static one => one.Severity == GramSeverity.Error);
		Assert.NotNull(searched);
		Within(searched, name, Runaways[name]);
		Assert.DoesNotContain(diagnostics, static one => one.Id == GramCompiler.SharedRecursionsIncomplete);
		Assert.True(allocated < Allocation, $"{name}: compiling it allocated {allocated >> 20} MB");
	}

	/// <summary>The search finished inside both budgets: nothing it says was cut short.</summary>
	static void Within(SharedRecursion.Result searched, string context, string grammar)
	{
		Assert.True(
			searched.PastSpread == 0 && searched.PastEffort == 0 && searched.Incomplete.Count == 0,
			$"{context}: the search reached its budget ({searched.PastSpread} expansions cut, {searched.PastEffort} pairs cut or not asked, " +
			$"{searched.Work} steps)\n\n{grammar}");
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
