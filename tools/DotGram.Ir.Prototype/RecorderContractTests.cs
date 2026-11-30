using System;
using System.Globalization;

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
/// <item>A place that records nothing (<see cref="IrEvaluator.Unrecorded"/>) records not even how far.</item>
/// <item>At the furthest position a set ties, after the first, in the order said; it is not said again where
/// it is the first, or the last that tied, and a guard's set is said once however often it is asked.</item>
/// <item>Sets are told apart by identity, never by their items: the C# parser keeps one array for one list
/// of items (its own of each machine) and compares arrays by reference; the IR numbers a list of items once
/// and every target compares the numbers (<see cref="SiteGrammars.Shared"/>).</item>
/// <item>Past <see cref="IrEvaluator.TieCap"/> ties the list is cut: the mark of the cut once, then nothing; a
/// guard's set enters only below the cap and at the cap gives its place up to a set that names something
/// (<see cref="TheTiesOfARefusalAreCutAsTheGeneratedParserCutsThem"/>).</item>
/// <item>A choice's set said over the call that begins its widest group (<c>Refuse_DotGram_Over</c>): what the
/// call said there goes for it — all of it where nothing stood there before the call, else the ties after
/// the first so many — unless a rule's own words are there; the call's own set is dropped.</item>
/// <item>The quiet reading records only how far it got, and a place that does not write that down
/// (a door's set below the fewest, not furthest; a run's walk) keeps to it.</item>
/// <item>A rule's own words (<c>on fail</c>) are recorded where its call failed having read nothing.</item>
/// <item>A dispatched choice with one group led by a guard asks the guard where it is refused, on the
/// reading that records, and says what it wanted without that group where the guard says no.</item>
/// <item>A run of literals is refused as one: past the deepest character any agrees with, naming those
/// still agreeing there.</item>
/// <item>What is kept of a refusal across an attempt that stood and is read once more (a deferral) is put
/// back whole: the position, the sets and their order.</item>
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
	static string Set(IrProgram program, int index)
	{
		return index == IrEvaluator.Truncated ? "<cut>" : program.Guarding.Contains(index) ? "<guard>" : program.Expected[index];
	}

	static string Set(string[] items)
	{
		if (items.Length == 1 && items[0] == "\u0001")
			return "<cut>";

		return items.Length == 1 && items[0].Length > 0 && items[0][0] == '\u0002' ? "<guard>" : string.Join(" | ", items);
	}

	/// <summary>What the evaluator says of a refused input, read quietly first: where, and the sets in order.</summary>
	static (string Head, List<string> Log) Evaluated(IrProgram program, Cases.Fixture fixture, string input, Func<IrFragment, object?[], bool>? guards)
	{
		var host        = new RecordingHost(guards);
		var (said, _, _) = new IrEvaluator(program, host).ParseQuietlyFirst(fixture.Entry, input);

		if (said.Accepted)
			return ("A", host.Log);

		var sets = said.Said.Select(label => label == IrEvaluator.TruncatedItem ? "<cut>" : program.Guarding.Contains(program.Expected.IndexOf(label)) ? "<guard>" : label);

		return ("R " + said.Position.ToString(CultureInfo.InvariantCulture) + " " + string.Join(" ¦ ", sets), host.Log);
	}

	/// <summary>What the generated C# parser says of it, in the same words.</summary>
	static string Generated(Cases.Fixture fixture, string input)
	{
		var (outcome, _, _) = Reading.Generated(fixture.Parser, fixture.Entry, input);

		if (outcome.Accepted)
			return "A";

		var (first, tied, _) = RecordSiteParityTests.Theirs(fixture.Parser, fixture.Entry, input);
		var sets             = new List<string>();

		if (first is not null)
			sets.Add(Set(first));

		foreach (var one in tied ?? [])
			sets.Add(Set(one));

		return "R " + outcome.Position.ToString(CultureInfo.InvariantCulture) + " " + string.Join(" ¦ ", sets);
	}

	/// <summary>What a printed parser says of it, in the same words.</summary>
	static string Printed(IrProgram program, SliceAnswer answer)
	{
		if (answer.Head.StartsWith('A'))
			return "A";

		if (!answer.Head.StartsWith('R') || answer.Said is null)
			return answer.Head;

		var position = answer.Head.Split(' ')[1];
		var sets     = answer.Said.Length == 0 ? [] : answer.Said.Split(',').Select(one => Set(program, int.Parse(one, CultureInfo.InvariantCulture)));

		return "R " + position + " " + string.Join(" ¦ ", sets);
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
	/// Every refused input of every fixture, said alike by the evaluator, TypeScript, C and the generated C#
	/// parser — the C# parser where it reads the fixture by its readers, whose places the plan holds; a fixture
	/// it reads by its flat machine (Commit, Resumption) is held among the three others alone.
	/// </summary>
	[Theory]
	[MemberData(nameof(Fixtures))]
	public void EveryTargetSaysARefusalAsTheGeneratedParser(string name)
	{
		var fixture = Cases.Fixtures[name];
		var program = Lowered(fixture.Grammar);
		var inputs  = InputsOf(name);
		var reader  = RecordSiteParityTests.Strategy(fixture) == "reader";

		var evaluated = inputs.Select(input => Evaluated(program, fixture, input, fixture.Guards)).ToList();
		var answers   = evaluated.SelectMany(static one => one.Log).Where(static call => call.StartsWith('g')).Distinct().ToList();

		var targets = new (string Name, List<SliceAnswer> Answers)[]
		{
			("TypeScript", Slices.TypeScript("Recorder-" + name, program, fixture.Entry, inputs, guardAnswers: answers, frames: SliceFrames.None, said: true)),
			("TypeScript in machines", Slices.TypeScript("Recorder-" + name, program, fixture.Entry, inputs, guardAnswers: answers, frames: SliceFrames.All, said: true)),
			("C", Slices.InC("Recorder-" + name, program, fixture.Entry, inputs, guardAnswers: answers, said: true)),
		};

		var faults  = new List<string>();
		var refused = 0;

		for (var i = 0; i < inputs.Count; i++)
		{
			var expected = evaluated[i].Head;

			if (reader && Generated(fixture, inputs[i]) is var theirs && theirs != expected)
				faults.Add($"{Twin.Quoted(inputs[i])}: C# {theirs}, evaluator {expected}");

			foreach (var (target, read) in targets)
				if (Printed(program, read[i]) is var printed && printed != expected)
					faults.Add($"{Twin.Quoted(inputs[i])}: {target} {printed}, evaluator {expected}");

			refused += expected.StartsWith('R') ? 1 : 0;
		}

		Assert.True(refused > 0, "no input of " + name + " is refused");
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

		var (expected, log) = Evaluated(program, fixture, input, fixture.Guards);
		var answers         = log.Where(static call => call.StartsWith('g')).Distinct().ToList();

		Assert.Contains("<cut>", expected, StringComparison.Ordinal);
		// The first set, the ties the cap keeps, and the mark of the cut.
		Assert.Equal(1 + IrEvaluator.TieCap + 1, expected.Split(" ¦ ").Length);

		Assert.Equal("reader", RecordSiteParityTests.Strategy(fixture));
		Assert.True(Generated(fixture, input) == expected, "C# and the evaluator differ");

		Assert.True(Printed(program, Slices.TypeScript("Cap-" + name, program, fixture.Entry, [input], guardAnswers: answers, frames: SliceFrames.None, said: true)[0]) == expected,
			"TypeScript and the evaluator differ");
		Assert.True(Printed(program, Slices.InC("Cap-" + name, program, fixture.Entry, [input], guardAnswers: answers, said: true)[0]) == expected,
			"C and the evaluator differ");
	}
}
