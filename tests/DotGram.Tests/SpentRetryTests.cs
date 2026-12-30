using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;

using DotGram.Grammar;
using DotGram.Language;

using Xunit;

namespace DotGram.Tests;

/// <summary>
/// A refusal that comes back through many levels of a rule that opens a way: read by methods, each level asks the tape
/// for a way that still has an alternative, finds none, and leaves the ways it looked at for a replay. The retry that
/// found none leaves a pointer over them, so that the levels around it step over them in one move, and the refusal
/// looks at a number of ways linear in its depth, as the engine's steps are.
/// </summary>
/// <remarks>
/// Without the pointer each level walked every way the levels inside it had spent: the square of the depth, which a
/// counted rule (docs/syntax.md §7.2) reaches at a character a level on any input it cannot begin, and an ordinary
/// choice of two alternatives that begin alike on a run of what they share. The work is counted, not timed.
/// </remarks>
public sealed class SpentRetryTests
{
	/// <summary>
	/// The recognizer that never moves, counted beside the generated code's own counters, and how many stacks a reading
	/// may take beyond its own.
	/// </summary>
	const string Host = """
		internal static long CountHost = 0;
		public static void SetStacks(int most) { Limits = ParserLimits.Default.WithMaxExtraStacks(most); }
		static bool Still(System.ReadOnlySpan<char> input, ref int p) { CountHost++; return true; }
		""";

	const string Counted = "T = A & 'c'\nA = 'a' | @Still & A & 'b' & when @(true)";

	const string Braced = """
		trivia = none
		T    = Nest & eof
		Nest = '(' & { Item* } & ')' | '(' & '!' & ')'
		Item = Nest | Word
		Word = ['a'..'z']+ | ' '
		""";

	/// <summary>
	/// The shapes: a grammar, what a level of a refused input is written as, the alphabet and length of the short
	/// inputs it is read on with and without the pointer, and whether the pointer saves the retries anything on those.
	/// </summary>
	/// <remarks>
	/// It saves nothing on the short inputs of <c>braced</c>, where the seals' own pointers already step over what the
	/// levels inside spent, nor of <c>mixed</c>, whose retries look at the same ways either way.
	/// </remarks>
	static readonly (string Name, string Grammar, string Level, string Alphabet, int Longest, bool Fewer)[] Shapes =
	[
		("counted",  Counted,                                                                                    "b",  "abc",    7, true),
		("prefix",   "T = A & 'c'\nA = 'x' & 'y' | 'x' & A & 'z'",                                               "x",  "xyzc",   7, true),
		("mutual",   "T = A & 'c'\nA = 'x' & 'y' | 'x' & B & 'z'\nB = 'x' & 'w' | 'x' & A & 'v'",                "x",  "xyzwvc", 5, true),
		("braced",   Braced,                                                                                     "(a", "(a!)",   7, false),
		("sealed",   "T = A & 'c'\nA = 'x' & { W } & 'y' | 'x' & { W } & A & 'z'\nW = 'w' | 'w' & 'w' | none",   "xw", "xwyzc",  6, true),
		("sealover", "T = A & 'c'\nA = 'x' & { C } & 'y' | 'x' & A & 'z'\nC = ?!('x' & A & 'q') & 'x'* | 'w'",       "",   "xyzqwc", 6, true),
		("list",     "T = S & 'c'\nS = P & S | P\nP = 'x' & 'y' | 'x' & S & 'z' | 'x'",                          "",   "xyzc",   6, true),
		("turns",    "T = A & 'c'\nA = ('x' | 'x' & 'x')* & 'y' | 'x' & A & 'z'",                                "",   "xyzc",   6, true),
		("optional", "T = A & 'c'\nA = 'x'? & 'x' & A? & 'z'? & 'y' | 'x' & A",                                  "",   "xyzc",   6, true),
		("look",     "T = A & 'c'\nA = ?=('x' & A | 'y') & ('x' & 'y' | 'x' & A & 'z'?) | 'y'",                  "",   "xyzc",   6, true),
		("mixed",    "T = A & eof\nA = @Still & A | 'a' & A | 'b' | @Still & A & 'z'",                           "",   "abz",    7, false),
		("valued",   "T : @int = a: A & 'c' => @(a)\nA : @int = 'x' & 'y' => @(1) | 'x' & n: A & 'z' => @(n + 1) | 'x' & n: A => @(n * 10)", "", "xyzc", 6, true),
	];

	public static TheoryData<string> Ladders()
	{
		var names = new TheoryData<string>();

		foreach (var shape in Shapes)
			if (shape.Level.Length > 0)
				names.Add(shape.Name);

		return names;
	}

	public static TheoryData<string> Names()
	{
		var names = new TheoryData<string>();

		foreach (var shape in Shapes)
			names.Add(shape.Name);

		return names;
	}

	/// <summary>What a refusal may cost for each level of its input, in counted work.</summary>
	const long PerLevel = 32;

	/// <summary>What a refusal may cost besides, whatever its depth.</summary>
	const long Besides = 256;

	/// <summary>
	/// A refusal 1,000, 2,000, 4,000 and 8,000 levels deep, by methods and by the engine: the same verdict and place
	/// from both, and work that grows as the depth does. Each doubling adds about twice what the one before did.
	/// </summary>
	/// <remarks>
	/// The work is every counter of the generated code, the host's calls, and by methods the ways the retries looked at.
	/// Read on a thread with a stack that holds the deepest of them, so that the count is of the reading alone.
	/// </remarks>
	[Theory]
	[MemberData(nameof(Ladders))]
	public void A_refusal_many_levels_deep_costs_work_linear_in_its_depth(string name)
	{
		var (_, grammar, level, _, _, _) = Shapes.Single(shape => shape.Name == name);

		var methods = Build(grammar, direct: true, pointer: true, counts: true);
		var engine  = Build(grammar, direct: false, pointer: true, counts: true);

		var (byMethods, byEngine) = (new List<long>(), new List<long>());

		foreach (var depth in new[] { 1000, 2000, 4000, 8000 })
		{
			var input = string.Concat(Enumerable.Repeat(level, depth));

			var (answer, work)         = Worked(methods, input, stack: 64 << 20);
			var (expected, engineWork) = Worked(engine, input, stack: 64 << 20);

			// Where and how the input was refused, not the words: methods say a refusal by the rule, the engine as it did.
			Assert.StartsWith("no@", answer, StringComparison.Ordinal);
			Assert.Equal(Refused(expected), Refused(answer));

			Assert.True(
				work <= PerLevel * depth + Besides && engineWork <= PerLevel * depth + Besides,
				$"{name} at {depth} levels: {work:N0} counted by methods, {engineWork:N0} by the engine, against {PerLevel} a level and {Besides}.");

			byMethods.Add(work);
			byEngine.Add(engineWork);
		}

		foreach (var counts in new[] { byMethods, byEngine })
			Assert.True(
				counts[0] > 0 && counts[3] - counts[2] <= 2.2 * (counts[2] - counts[1]) && counts[2] - counts[1] <= 2.2 * (counts[1] - counts[0]),
				$"{name}: {string.Join(", ", counts)} counted at 1000, 2000, 4000 and 8000 levels.");

		TestContext.Current.SendDiagnosticMessage($"{name}: by methods {string.Join(", ", byMethods)}; by the engine {string.Join(", ", byEngine)}");
	}

	/// <summary>
	/// A counted rule refuses a run of 20,000, 40,000 and 80,000 characters none of which it can begin with, by methods,
	/// on a thread whose stack holds a fraction of that depth: the reading is carried onto stacks of its own, and its
	/// work is still linear in the input. The engine, which keeps its entries in an arena, refuses the same inputs at the
	/// same place.
	/// </summary>
	/// <remarks>
	/// The two are held to each other's verdict and place here, and to each other's message on the ladder above: this deep,
	/// the engine's message says that more alternatives stood at the place than it lists.
	/// </remarks>
	[Trait("Stack", "small")]
	[Fact]
	public void A_counted_rule_refuses_a_long_run_on_extra_stacks_in_linear_work()
	{
		var methods = Build(Counted, direct: true, pointer: true, counts: true);
		var engine  = Build(Counted, direct: false, pointer: true, counts: true);
		var said    = new List<string>();

		foreach (var length in new[] { 20_000, 40_000, 80_000 })
		{
			var input = new string('b', length);

			var (answer, work) = Worked(methods, input, stack: 1 << 20);
			var (expected, _)  = Worked(engine, input, stack: 1 << 20);

			Assert.StartsWith("no@0 NoMatch ", answer, StringComparison.Ordinal);
			Assert.StartsWith("no@0 NoMatch ", expected, StringComparison.Ordinal);

			Assert.True(
				work <= PerLevel * length + Besides,
				$"{length} characters: {work:N0} counted by methods, against {PerLevel} a character and {Besides}.");

			said.Add($"{length}: {work:N0}");
		}

		TestContext.Current.SendDiagnosticMessage("counted by methods, " + string.Join("; ", said));
	}

	/// <summary>
	/// What docs/untrusted-input.md says of each under a limit: with <c>MaxExtraStacks</c> set, a refusal of a counted
	/// rule deeper than those stacks hold ends by methods in <see cref="InsufficientExecutionStackException"/>, and the
	/// engine, whose levels are entries in its arena, refuses it.
	/// </summary>
	/// <remarks>
	/// Read on a thread of a stack of 1 MiB. An extra stack holds some 50,000 levels of a reader the runtime has not yet
	/// compiled again, and more than twice that of one it has, so the input is 400,000 characters: more than one extra
	/// stack either way.
	/// </remarks>
	[Fact]
	public void Under_a_limit_of_stacks_a_long_refusal_throws_by_methods_and_is_refused_by_the_engine()
	{
		var methods = Build(Counted, direct: true, pointer: true, counts: true);
		var engine  = Build(Counted, direct: false, pointer: true, counts: true);
		var input   = new string('b', 400_000);

		foreach (var parser in new[] { methods, engine })
			parser.GetMethod("SetStacks")!.Invoke(null, [1]);

		try
		{
			Assert.Equal("threw InsufficientExecutionStackException", Worked(methods, input, stack: 1 << 20).Answer);
			Assert.StartsWith("no@0 NoMatch ", Worked(engine, input, stack: 1 << 20).Answer, StringComparison.Ordinal);
		}
		finally
		{
			foreach (var parser in new[] { methods, engine })
				parser.GetMethod("SetStacks")!.Invoke(null, [int.MaxValue]);
		}

		Assert.StartsWith("no@0 NoMatch ", Worked(methods, input, stack: 1 << 20).Answer, StringComparison.Ordinal);
	}

	/// <summary>
	/// The pointer changes no answer: every input up to a few characters over each shape's alphabet is answered by the
	/// parser with it as by the same parser with the one line that writes it taken out — the verdict, the place, the
	/// outcome, the message and the value — and the retries of the parser with it look at no more ways, and over the
	/// inputs of a shape at fewer, where it has anything to step over.
	/// </summary>
	[Theory]
	[MemberData(nameof(Names))]
	public void A_pointer_over_spent_ways_changes_no_answer(string name)
	{
		var (_, grammar, _, alphabet, longest, fewer) = Shapes.Single(shape => shape.Name == name);

		var with    = Build(grammar, direct: true, pointer: true, counts: true);
		var without = Build(grammar, direct: true, pointer: false, counts: true);

		// The shapes with braces or a look seal, and are read with the seals' pointers beside the tape as well.
		Assert.Equal(name is "braced" or "sealed" or "sealover" or "look", with.GetNestedType("Ways_DotGram", BindingFlags.NonPublic)!.GetField("Skip", BindingFlags.NonPublic | BindingFlags.Instance) is not null);

		var (compared, looked, lookedWithout) = (0, 0L, 0L);

		foreach (var input in Inputs(alphabet, longest))
		{
			var (answer, steps)          = Looked(with, input);
			var (expected, stepsWithout) = Looked(without, input);

			Assert.True(expected == answer, $"{name} \"{input}\": without the pointer {expected} | with it {answer}");
			Assert.True(steps <= stepsWithout, $"{name} \"{input}\": {steps} ways looked at with the pointer, {stepsWithout} without");

			looked        += steps;
			lookedWithout += stepsWithout;
			compared++;
		}

		Assert.True(
			fewer ? looked < lookedWithout : looked == lookedWithout,
			$"{name}: {looked} ways looked at with the pointer and {lookedWithout} without, over {compared} inputs.");

		TestContext.Current.SendDiagnosticMessage($"{name}: {compared} inputs answered alike; ways looked at {looked:N0} with the pointer, {lookedWithout:N0} without");
	}

	/// <summary>
	/// Where a retry's pointer and a seal's stand at one way, the retry's, which is asked first, reaches at least as far:
	/// also where the retry found none first and a seal that began before it then ended at the same way, as the group of
	/// <c>sealover</c> does after a negative look whose body was refused. Counted over every input to six characters; on
	/// <c>xxxxx</c> a seal's pointer reached further twice a reading before the seal moved the retry's on.
	/// </summary>
	[Fact]
	public void A_retry_pointer_reaches_at_least_as_far_as_a_seal_pointer_at_the_same_way()
	{
		var (_, grammar, _, alphabet, longest, _) = Shapes.Single(static shape => shape.Name == "sealover");

		var ways    = Build(grammar, direct: true, pointer: true, counts: true).GetNestedType("Ways_DotGram", BindingFlags.NonPublic)!;
		var both    = ways.GetField("MetBoth", BindingFlags.NonPublic | BindingFlags.Static)!;
		var further = ways.GetField("SealFurther", BindingFlags.NonPublic | BindingFlags.Static)!;

		both.SetValue(null, 0L);
		further.SetValue(null, 0L);

		foreach (var input in Inputs(alphabet, longest).Prepend("xxxxx"))
		{
			Worked(ways.DeclaringType!, input);

			Assert.True((long)further.GetValue(null)! == 0, $"\"{input}\": a seal's pointer reached further than the retry's at the same way.");
		}

		Assert.True((long)both.GetValue(null)! > 0, "no retry met both pointers at one way.");
	}

	/// <summary>The line of the support that writes the pointer, which <see cref="Build"/> takes out for the parser without it.</summary>
	const string Pointer = "Items[Cursor * 2 - 1] = -way - 2;";

	static readonly Dictionary<(string, bool, bool, bool), Type> _built = [];

	static Type Build(string grammar, bool direct, bool pointer, bool counts)
	{
		lock (_built)
		{
			if (_built.TryGetValue((grammar, direct, pointer, counts), out var known))
				return known;

			var result = GramCompiler.Compile(grammar + "\nparse T", new GramCompilerOptions
			{
				ClassName      = "Probe",
				Direct         = direct,
				CountRules     = counts,
				SymbolResolver = PermissiveSymbolResolver.Instance,
				CSharpScanner  = RoslynCSharpScanner.Instance,
			});

			Assert.DoesNotContain(result.Diagnostics, static one => one.Severity == GramSeverity.Error);

			var sources = result.Sources.Select(static one => one.Text).ToList();

			if (direct)
				Assert.Single(sources, static one => one.Contains(Pointer, StringComparison.Ordinal));

			if (!pointer)
				sources = [.. sources.Select(static one => one.Replace(Pointer, "{ }", StringComparison.Ordinal))];

			// Where the parser seals, two counts of its own: the ways at which a retry met both pointers, and those
			// of them where the seal's reached further than the retry's, which is asked first.
			if (direct && sources.Exists(static one => one.Contains("internal int[] Skip", StringComparison.Ordinal)))
				sources =
				[
					.. sources.Select(static one => one
						.Replace("internal static long RetrySteps = 0;", "internal static long RetrySteps = 0; internal static long MetBoth = 0; internal static long SealFurther = 0;", StringComparison.Ordinal)
						.Replace("way = -last - 2;", "if (Skip[way] > 0) { MetBoth++; if (Skip[way] - 2 < -last - 2) SealFurther++; } way = -last - 2;", StringComparison.Ordinal)),
				];

			var parser = EmittedCode.Compile(
				sources[0], className: "Probe", declarationMembers: Host, sourceParts: sources.Skip(1),
				symbols: counts ? ["DOTGRAM_COUNTS"] : null).GetType("Probe")!;

			_built[(grammar, direct, pointer, counts)] = parser;

			return parser;
		}
	}

	/// <summary>The answer of one reading by methods, and the ways its retries looked at.</summary>
	static (string Answer, long Steps) Looked(Type parser, string input)
	{
		var steps = parser.GetNestedType("Ways_DotGram", BindingFlags.NonPublic)!.GetField("RetrySteps", BindingFlags.NonPublic | BindingFlags.Static)!;

		var (answer, _) = Worked(parser, input);

		return (answer, (long)steps.GetValue(null)!);
	}

	/// <summary>
	/// The answer of one reading and the work it counted from a fresh zero: every counter the parser was compiled with,
	/// and the ways its retries looked at. Read on a thread of its own where a stack is asked for.
	/// </summary>
	static (string Answer, long Work) Worked(Type parser, string input, int stack = 0)
	{
		var counters = ParseCostHarness.Counters(parser);
		var retries  = parser.GetNestedType("Ways_DotGram", BindingFlags.NonPublic)?.GetField("RetrySteps", BindingFlags.NonPublic | BindingFlags.Static);

		if (retries is not null)
			counters.Add(retries);

		Assert.True(counters.Count > 1, "the counters of the generated code were not compiled in");

		foreach (var counter in counters)
			counter.SetValue(null, 0L);

		var answer = "";

		if (stack == 0)
		{
			answer = Answer(parser, input);
		}
		else
		{
			var thread = new Thread(() => answer = Answer(parser, input), stack);

			thread.Start();
			thread.Join();
		}

		return (answer, counters.Sum(static counter => (long)counter.GetValue(null)!));
	}

	/// <summary>The verdict, where it ended, and its value, or for a refusal its outcome and message; what it threw, where it did.</summary>
	static string Answer(Type parser, string input)
	{
		object match;

		try
		{
			match = parser.GetMethod("TryParseT", [typeof(string)])!.Invoke(null, [input])!;
		}
		catch (TargetInvocationException thrown)
		{
			return "threw " + thrown.InnerException!.GetType().Name;
		}

		object? Read(string property)
		{
			return match.GetType().GetProperty(property)!.GetValue(match);
		}

		return (bool)Read("IsSuccess")!
			? $"ok@{(long)Read("Position")! + (int)Read("Length")!} {Read("Value")}"
			: $"no@{Read("Position")} {Read("Outcome")} {Read("Error")}";
	}

	static IEnumerable<string> Inputs(string alphabet, int longest)
	{
		var level = new List<string> { "" };

		yield return "";

		for (var length = 1; length <= longest; length++)
		{
			level = [.. level.SelectMany(prefix => alphabet.Select(c => prefix + c))];

			foreach (var input in level)
				yield return input;
		}
	}

	/// <summary>An answer's outcome and place, before its message.</summary>
	static string Refused(string answer)
	{
		var parts = answer.Split(' ', 3);

		return parts.Length < 2 ? answer : parts[0] + " " + parts[1];
	}
}
