using System;
using System.Globalization;
using System.Reflection;

using DotGram.Grammar.Ir;

using Xunit;

namespace DotGram.Ir.Prototype;

/// <summary>
/// What a refusal records, as a contract every target is held to: lowered as the generator's plan says its
/// readers record (<see cref="IrLowering.Options.AsRecorded"/>), every refused input of every fixture is said
/// at the same position with the same sets, set for set in order, by the evaluator, the printed TypeScript,
/// the printed C and the generated C# parser.
/// </summary>
/// <remarks>
/// <para>
/// Each target reads as a published C# parse does: quietly first, writing down only how far it got, and where
/// that reading refuses, a second time, building nothing, for what the refusal says. What it says is the
/// sets in the order the C# parser keeps them: the first, then each that tied with it.
/// </para>
/// <para>
/// The items of the contract, each held here or by a fixture of its own:
/// <list type="number">
/// <item>The furthest refusal wins: a further one clears everything said short of it, one that names
/// nothing too, and is the first set.</item>
/// <item>A refusal that names nothing (<see cref="IrEvaluator.Nothing"/>, a look the reader says nothing of)
/// stands furthest where it is further, and says no set.</item>
/// <item>A place that records nothing (<see cref="IrEvaluator.Unrecorded"/>) records not even how far: the printer
/// prints no refusal there, so the runtimes never see one.</item>
/// <item>At the furthest position a set ties, after the first, in the order said; it is not said again where
/// it is the first, or the last that tied, and a guard's set is said once however often it is asked
/// (<see cref="SiteGrammars.GuardOnce"/>).</item>
/// <item>Sets are told apart by identity, never by their items: the C# parser keeps one array for one list
/// of items (its own of each machine) and compares arrays by reference; the IR numbers a list of items once
/// and every target compares the numbers (<see cref="SiteGrammars.Shared"/>).</item>
/// <item>Past <see cref="IrEvaluator.TieCap"/> ties the list is cut: the mark of the cut once, then nothing; a
/// guard's set enters only below the cap and at the cap gives its place up to a set that names something
/// (<see cref="TheTiesOfARefusalAreCutAsTheGeneratedParserCutsThem"/>).</item>
/// <item>A choice's set said over the call that begins its widest group (<c>Refuse_DotGram_Over</c>): what the
/// call said there goes for it — all of it where nothing stood there before the call, else the ties after
/// the first so many — unless a rule's own words are there; the call's own set is dropped
/// (<see cref="SiteGrammars.OverWords"/>).</item>
/// <item>The quiet reading records only how far it got, and a place that does not write that down
/// (a door's set below the fewest, not furthest; a run's walk) keeps to it
/// (<see cref="TheQuietReadingWritesDownOnlyHowFar"/>).</item>
/// <item>A rule's own words (<c>on fail</c>) are recorded where its call failed having read nothing.</item>
/// <item>A dispatched choice with one group led by a guard asks the guard where it is refused, on the
/// reading that records, and says what it wanted without that group where the guard says no.</item>
/// <item>A run of literals is refused as one: past the deepest character any agrees with, naming those
/// still agreeing there.</item>
/// <item>A refusal is starved, not unmatched, where it stands at the end of the input, or where a positive look
/// began that was refused and something in it ran out: a refusal inside it stood at the end, or a positive look
/// inside it was so refused. A look that holds, and a negative look, keep what ran out inside them to themselves
/// (<see cref="EveryTargetSaysARefusalAsTheGeneratedParser"/>).</item>
/// <item>What is kept of a refusal across an attempt that stood and is read once more (a deferral) is put
/// back whole: the position, the sets and their order. Only a reading that records and builds at once defers, which
/// a published C# parse never is (its recording reading builds nothing), and only one that does not resume says
/// anything again there
/// (<see cref="ReadOnceThePrintedParsersSayARefusalAsTheEvaluator"/>).</item>
/// </list>
/// </para>
/// </remarks>
public sealed class RecorderContractTests
{
	static IrProgram Lowered(string grammar)
	{
		return Reading.Program(grammar, new IrLowering.Options(AsRecorded: true));
	}

	/// <summary>One set as compared: a guard's as <c>&lt;guard&gt;</c>, as the targets spell guards apart.</summary>
	internal static string Set(IrProgram program, int index)
	{
		return index == IrEvaluator.Truncated ? "<cut>" : program.Guarding.Contains(index) ? "<guard>" : program.Expected[index];
	}

	static string Set(string[] items)
	{
		if (items.Length == 1 && items[0] == "\u0001")
			return "<cut>";

		return items.Length == 1 && items[0].Length > 0 && items[0][0] == '\u0002' ? "<guard>" : string.Join(" | ", items);
	}

	/// <summary>What the evaluator says of a refused input, read quietly first (or once, recording): where, the sets in order, and whether it starved.</summary>
	static (string Head, List<string> Log, bool Starved) Evaluated(IrProgram program, Cases.Fixture fixture, string input, Func<IrFragment, object?[], bool>? guards, bool once = false)
	{
		var host = new RecordingHost(guards);
		var said = once ? new IrEvaluator(program, host).Parse(fixture.Entry, input) : new IrEvaluator(program, host).ParseQuietlyFirst(fixture.Entry, input).Outcome;

		if (said.Accepted)
			return ("A", host.Log, false);

		return ("R " + said.Position.ToString(CultureInfo.InvariantCulture) + " " + string.Join(" ¦ ", said.SaidSets.Select(index => Set(program, index))), host.Log, said.Starved);
	}

	/// <summary>What the generated C# parser says of it, in the same words, and whether it starved.</summary>
	/// <remarks>Of a parser that says by the rule, the head is where it refused and no sets (<see cref="Upto"/>).</remarks>
	static (string Head, bool Starved, bool ByRule) Generated(Cases.Fixture fixture, string input)
	{
		var (outcome, _, _) = Reading.Generated(fixture.Parser, fixture.Entry, input);

		if (outcome.Accepted)
			return ("A", false, false);

		var (first, tied, _, byRule, _) = RecordSiteParityTests.Theirs(fixture.Parser, fixture.Entry, input);
		var sets                        = new List<string>();

		if (byRule)
			return ("R " + outcome.Position.ToString(CultureInfo.InvariantCulture), outcome.Starved, true);

		if (first is not null)
			sets.Add(Set(first));

		foreach (var one in tied ?? [])
			sets.Add(Set(one));

		return ("R " + outcome.Position.ToString(CultureInfo.InvariantCulture) + " " + string.Join(" ¦ ", sets), outcome.Starved, false);
	}

	/// <summary>As much of a reading's head as a C# parser's can be held to: all of it, or the verdict and the place.</summary>
	static string Upto(string head, bool byRule)
	{
		return byRule && head.StartsWith('R') ? string.Join(" ", head.Split(' ').Take(2)) : head;
	}

	/// <summary>What a printed parser says of it, in the same words.</summary>
	internal static string Printed(IrProgram program, SliceAnswer answer)
	{
		if (answer.Head.StartsWith('A'))
			return "A";

		if (!answer.Head.StartsWith('R') || answer.Said is null)
			return answer.Head;

		var position = answer.Head.Split(' ')[1];
		var sets     = answer.Said.Length == 0 ? [] : answer.Said.Split(',').Select(one => Set(program, int.Parse(one, CultureInfo.InvariantCulture)));

		return "R " + position + " " + string.Join(" ¦ ", sets);
	}

	static int[] Numbers(string? said)
	{
		return string.IsNullOrEmpty(said) ? [] : [.. said.Split(',').Select(static one => int.Parse(one, CultureInfo.InvariantCulture))];
	}

	public static TheoryData<string> Fixtures()
	{
		return [.. Cases.Fixtures.Keys];
	}

	static List<string> InputsOf(string name)
	{
		return name == "Json" ? [.. Cases.InputsOf(name).Concat(HostTests.JsonCorpus().Select(static one => one.Text))] : Cases.InputsOf(name);
	}

	/// <summary>
	/// What the generated C# parser says otherwise than every other target, where it reads a fixture by its flat machine
	/// (Commit, Resumption), whose places the plan does not hold. Both are one thing: the flat machine reads the literals
	/// <c>"xy" | "x"</c> inside braces as one run of literals, which records nothing while one of them reads and is
	/// refused as one set where all fail; lowered without the plan's places, each literal says itself. On <c>""</c> the
	/// run's one set is two; on <c>"x"</c>, where <c>"x"</c> reads, <c>"xy"</c>'s own refusal at 1 ties with <c>'y'</c>.
	/// Without the braces <c>Name</c> is said by its two literals, one set, where neither begins (Resumption).
	/// </summary>
	static readonly Dictionary<(string Fixture, string Input), string> FlatMachineSaysOtherwise = new()
	{
		[("Commit", "")]      = "R 0 \"xy\" | 'x'",
		[("Commit", "x")]     = "R 1 'y'",
		[("Resumption", "")]  = "R 0 \"xy\" | 'x'",
		[("Resumption", "y")] = "R 0 \"xy\" | 'x'",
	};

	/// <summary>
	/// Every refused input of every fixture, said alike by the evaluator, TypeScript, C and the generated C#
	/// parser — but where the C# parser reads it by its flat machine, whose two answers otherwise are pinned
	/// (<see cref="FlatMachineSaysOtherwise"/>) — and starved alike by all of them.
	/// </summary>
	[Theory]
	[MemberData(nameof(Fixtures))]
	public void EveryTargetSaysARefusalAsTheGeneratedParser(string name)
	{
		var fixture = Cases.Fixtures[name];
		var program = Lowered(fixture.Grammar);
		var inputs  = InputsOf(name);

		var evaluated = inputs.Select(input => Evaluated(program, fixture, input, fixture.Guards)).ToList();
		var answers   = evaluated.SelectMany(static one => one.Log).Where(static call => call.StartsWith('g')).Distinct().ToList();

		var targets = new (string Name, List<SliceAnswer> Answers)[]
		{
			("TypeScript", Slices.TypeScript("Recorder-" + name, program, fixture.Entry, inputs, guardAnswers: answers, frames: SliceFrames.None, said: true)),
			("TypeScript in machines", Slices.TypeScript("Recorder-" + name, program, fixture.Entry, inputs, guardAnswers: answers, frames: SliceFrames.All, said: true)),
			("C", Slices.InC("Recorder-" + name, program, fixture.Entry, inputs, guardAnswers: answers, said: true)),
		};

		var faults       = new List<string>();
		var refused      = 0;
		var starvedCount = 0;

		for (var i = 0; i < inputs.Count; i++)
		{
			var expected = evaluated[i].Head;
			var starved  = evaluated[i].Starved;

			var (theirs, theirsStarved, byRule) = Generated(fixture, inputs[i]);

			if (FlatMachineSaysOtherwise.TryGetValue((name, inputs[i]), out var otherwise))
			{
				Assert.Equal("flat", RecordSiteParityTests.Strategy(fixture));

				if (theirs != otherwise || theirs == expected)
					faults.Add($"{Twin.Quoted(inputs[i])}: C# {theirs}, pinned as {otherwise}, evaluator {expected}");
			}
			else if (theirs != Upto(expected, byRule))
				faults.Add($"{Twin.Quoted(inputs[i])}: C# {theirs}, evaluator {expected}");

			foreach (var (target, read) in targets)
				if (Printed(program, read[i]) is var printed && printed != expected)
					faults.Add($"{Twin.Quoted(inputs[i])}: {target} {printed}, evaluator {expected}");

			if (expected.StartsWith('R'))
			{
				refused++;
				starvedCount += starved ? 1 : 0;

				if (theirsStarved != starved)
					faults.Add($"{Twin.Quoted(inputs[i])}: C# {Kind(theirsStarved)}, evaluator {Kind(starved)}");

				foreach (var (target, read) in targets)
					if (read[i].Starved != starved)
						faults.Add($"{Twin.Quoted(inputs[i])}: {target} {(read[i].Starved is { } kind ? Kind(kind) : "says neither")}, evaluator {Kind(starved)}");
			}
		}

		if (Environment.GetEnvironmentVariable("IR_REPORT") is { } report)
			lock (Shapes)
				File.AppendAllText(Path.Combine(report, "fixture-starved.tsv"), string.Create(CultureInfo.InvariantCulture, $"{name}\t{refused}\t{starvedCount}\n"));

		Assert.True(refused > 0, "no input of " + name + " is refused");
		Assert.True(faults.Count == 0, string.Join("\n", faults.Take(20)));

		static string Kind(bool starved)
		{
			return starved ? "Incomplete" : "NoMatch";
		}
	}

	/// <summary>
	/// Every refusal the printed TypeScript parser lists as the generated C# parser does, it says in the C# parser's
	/// words: the message its runtime renders over the sets, in the items the C# parser keeps of each, is that parser's
	/// <c>Error</c> — the rule's and the guard's own words, a guard that said no, a cut list, a refusal that names nothing.
	/// </summary>
	static readonly object Shapes = new();

	[Theory]
	[MemberData(nameof(Fixtures))]
	public void EveryRefusalListedAlikeIsSaidInTheGeneratedParsersWords(string name)
	{
		var fixture = Cases.Fixtures[name];
		var program = Lowered(fixture.Grammar);
		var inputs  = InputsOf(name);
		var rule    = Graphs.Of(fixture.Grammar).Publications.First(one => one.MethodName == fixture.Entry).Rule.Name;
		var method  = fixture.Parser.GetMethod("Try" + fixture.Entry, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, [typeof(string)])!;

		var evaluated = inputs.Select(input => Evaluated(program, fixture, input, fixture.Guards)).ToList();
		var answers   = evaluated.SelectMany(static one => one.Log).Where(static call => call.StartsWith('g')).Distinct().ToList();
		var printed   = Slices.TypeScript("Words-" + name, program, fixture.Entry, inputs, guardAnswers: answers, frames: SliceFrames.None, said: true, messageOf: rule);

		var faults = new List<string>();
		var said   = 0;
		var shapes = new int[4];

		for (var i = 0; i < inputs.Count; i++)
		{
			var (theirs, starved, byRule) = Generated(fixture, inputs[i]);

			if (!printed[i].Head.StartsWith('R') || Upto(Printed(program, printed[i]), byRule) != theirs)
				continue;

			object? match = null;

			Twin.Record(() => match = method.Invoke(null, [inputs[i]]));

			// A parser that says by the rule lists other things: its renderer is asked over the sets the printed parser said.
			var error = byRule
				? TargetRuntimeTests.CSharpWords(starved, rule, TargetRuntimeTests.SetsOf(program, Numbers(printed[i].Said)))
				: (string?)match!.GetType().GetProperty("Error")!.GetValue(match);

			said++;

			// Which of the rarer ways of saying a refusal the fixture reaches: naming nothing, a cut list, guards that said no, an author's own words.
			var shape = error is "Expected more input." || error!.StartsWith("Input does not match", StringComparison.Ordinal) ? 0
				: error.EndsWith(", among others.", StringComparison.Ordinal) ? 1
				: error.EndsWith(" said no.", StringComparison.Ordinal) ? 2
				: error.StartsWith("Expected ", StringComparison.Ordinal) ? -1
				: 3;

			if (shape >= 0)
				shapes[shape]++;

			if (printed[i].Message != error)
				faults.Add($"{Twin.Quoted(inputs[i])}: TypeScript says {Twin.Quoted(printed[i].Message ?? "null")}, C# {Twin.Quoted(error ?? "null")}");
		}

		if (Environment.GetEnvironmentVariable("IR_REPORT") is { } report)
			lock (Shapes)
				File.AppendAllText(Path.Combine(report, "fixture-messages.tsv"), string.Create(CultureInfo.InvariantCulture, $"{name}\t{said}\t{shapes[0]}\t{shapes[1]}\t{shapes[2]}\t{shapes[3]}\n"));

		Assert.True(said > 0, "no refusal of " + name + " is listed alike");
		Assert.True(faults.Count == 0, string.Join("\n", faults.Take(20)));
	}

	/// <summary>
	/// Read once, recording and building, without resuming, as no published C# parse reads: the printed parsers say
	/// every refusal as the evaluator does. Only so does a deferral read an attempt that stood once more, built, the
	/// whole of it again, while the refusal has ties (<c>StoodInRecursion</c> on <c>((x)ab</c>): what was said before
	/// is put back whole, else the sets said again in that reading stay. A reading that resumes goes straight past
	/// what it read, says nothing again, and leaves the put-back nothing to undo on any input here.
	/// </summary>
	[Theory]
	[MemberData(nameof(Fixtures))]
	public void ReadOnceThePrintedParsersSayARefusalAsTheEvaluator(string name)
	{
		// As the fixture is held to the C# parser everywhere else: a reading no C# parse makes has no plan of its own to follow.
		var fixture = Cases.Fixtures[name];
		var program = Reading.Program(fixture.Grammar);
		var inputs  = InputsOf(name);

		var evaluated = inputs.Select(input => Evaluated(program, fixture, input, fixture.Guards, once: true)).ToList();
		var answers   = evaluated.SelectMany(static one => one.Log).Where(static call => call.StartsWith('g')).Distinct().ToList();

		var targets = new (string Name, List<SliceAnswer> Answers)[]
		{
			("TypeScript", Slices.TypeScript("Once-" + name, program, fixture.Entry, inputs, guardAnswers: answers, frames: SliceFrames.None, said: true, reading: SliceReading.Once)),
			("TypeScript in machines", Slices.TypeScript("Once-" + name, program, fixture.Entry, inputs, guardAnswers: answers, frames: SliceFrames.All, said: true, reading: SliceReading.Once)),
			("C", Slices.InC("Once-" + name, program, fixture.Entry, inputs, guardAnswers: answers, said: true, reading: SliceReading.Once)),
		};

		var faults = new List<string>();

		for (var i = 0; i < inputs.Count; i++)
			foreach (var (target, read) in targets)
				if (Printed(program, read[i]) is var printed && printed != evaluated[i].Head)
					faults.Add($"{Twin.Quoted(inputs[i])}: {target} {printed}, evaluator {evaluated[i].Head}");

		Assert.True(faults.Count == 0, string.Join("\n", faults.Take(20)));
	}

	/// <summary>
	/// The quiet reading alone, as a published C# parse reads first: every printed parser writes down where it was refused
	/// as far as the evaluator's quiet reading, and says no set at all.
	/// </summary>
	[Theory]
	[MemberData(nameof(Fixtures))]
	public void TheQuietReadingWritesDownOnlyHowFar(string name)
	{
		var fixture = Cases.Fixtures[name];
		var program = Lowered(fixture.Grammar);
		var inputs  = InputsOf(name);
		var quiet   = new List<string>();
		var answers = new List<string>();

		foreach (var input in inputs)
		{
			var host           = new RecordingHost(fixture.Guards);
			var (_, alone, _)  = new IrEvaluator(program, host).ParseQuietlyFirst(fixture.Entry, input);

			quiet.Add(alone.Accepted ? "A" : "R " + alone.Position.ToString(CultureInfo.InvariantCulture) + " ");
			answers.AddRange(host.Log.Where(static call => call.StartsWith('g')));
		}

		answers = [.. answers.Distinct()];

		var targets = new (string Name, List<SliceAnswer> Answers)[]
		{
			("TypeScript", Slices.TypeScript("Quiet-" + name, program, fixture.Entry, inputs, guardAnswers: answers, frames: SliceFrames.None, said: true, reading: SliceReading.QuietOnly)),
			("C", Slices.InC("Quiet-" + name, program, fixture.Entry, inputs, guardAnswers: answers, said: true, reading: SliceReading.QuietOnly)),
		};

		var faults = new List<string>();

		for (var i = 0; i < inputs.Count; i++)
			foreach (var (target, read) in targets)
				if (Printed(program, read[i]) is var printed && printed != quiet[i])
					faults.Add($"{Twin.Quoted(inputs[i])}: {target} {printed}, the evaluator's quiet reading {quiet[i]}");

		Assert.True(faults.Count == 0, string.Join("\n", faults.Take(20)));
	}

	/// <summary>
	/// The cap: a refusal reached by every way of splitting sixteen characters ties far more sets at the end
	/// than the C# parser keeps, and every target keeps the same first 16,384, then the mark of the cut; where
	/// guards tie, they give their places up to sets that name something; and where the choice's set is said
	/// over a call's at every way, it is so past the cap too.
	/// </summary>
	[Theory]
	[InlineData("TakingTurns", 16, "")]
	[InlineData("CalledOver", 12, "?")]
	[InlineData("Guarded", 16, "")]
	public void TheTiesOfARefusalAreCutAsTheGeneratedParserCutsThem(string name, int length, string after)
	{
		var (grammar, parser) = name switch
		{
			"TakingTurns" => (CapGrammars.TakingTurns, typeof(TakingTurnsParser)),
			"CalledOver"  => (CapGrammars.CalledOver, typeof(CalledOverParser)),
			_             => (CapGrammars.Guarded, typeof(GuardedCapParser)),
		};

		var fixture = new Cases.Fixture(grammar, parser, "ParseT", static (fragment, _) => !fragment.Text.Contains("false", StringComparison.Ordinal) && !fragment.Text.Contains("1 == 2", StringComparison.Ordinal));
		var program = Lowered(grammar);
		var input   = new string('b', length) + after;

		var (expected, log, _) = Evaluated(program, fixture, input, fixture.Guards);
		var answers            = log.Where(static call => call.StartsWith('g')).Distinct().ToList();

		Assert.Contains("<cut>", expected, StringComparison.Ordinal);
		// The first set, the ties the cap keeps, and the mark of the cut.
		Assert.Equal(1 + IrEvaluator.TieCap + 1, expected.Split(" ¦ ").Length);

		Assert.Equal("reader", RecordSiteParityTests.Strategy(fixture));
		var (theirs, _, byRule) = Generated(fixture, input);

		Assert.True(theirs == Upto(expected, byRule), "C# and the evaluator differ");

		Assert.True(Printed(program, Slices.TypeScript("Cap-" + name, program, fixture.Entry, [input], guardAnswers: answers, frames: SliceFrames.None, said: true)[0]) == expected,
			"TypeScript and the evaluator differ");
		Assert.True(Printed(program, Slices.InC("Cap-" + name, program, fixture.Entry, [input], guardAnswers: answers, said: true)[0]) == expected,
			"C and the evaluator differ");
	}
}
