using System;
using System.Globalization;

using Xunit;

namespace DotGram.Ir.Prototype;

/// <summary>
/// The lowering asks the generator's plan whether a choice or a repetition writes a way, rather than
/// proving it again: what the C# reader decided is what the tree does, and the calls it makes to the
/// host are the reader's.
/// </summary>
public sealed class PlanTests(ITestOutputHelper output)
{
	/// <summary>
	/// <c>Csv</c> on a refused second row: the plan says the line end of a row (<c>eol</c>, a choice of
	/// texts) needs no way back, as the C# reader reads it, and the tree no longer goes back into the
	/// first row to try it another way, reading that row again and building it a second time. What is
	/// left of the C# parser's calls is its second reading of a refused input, which asks the guards
	/// and builds nothing (<see cref="ContractTests.TheEvaluatorAnswersAsTheGeneratedParser"/>).
	/// </summary>
	[Fact]
	public void TheCsvRefusalCallsTheHostAsTheCSharpReaderDoes()
	{
		var fixture = Cases.Fixtures["Csv"];

		var (ours, ourLog, _)     = Reading.Evaluated(fixture.Grammar, fixture.Entry, "a,1\nb;2\n", fixture.Guards);
		var (theirs, theirLog, _) = Reading.Generated(fixture.Parser, fixture.Entry, "a,1\nb;2\n");

		Assert.False(ours.Accepted);
		Assert.Equal(theirs.Line, ours.Line);
		Assert.Equal(theirLog.Take(ourLog.Count), ourLog);
		Assert.Equal(["g1(\"a\")=true", "g1(\"b\")=true"], theirLog.Skip(ourLog.Count));
	}

	/// <summary>
	/// How often a fixture's lowering found no answer in the plan and asked its own proofs: a choice
	/// the reader read by a switch on its first character, or a node of a rule the reader wrote in
	/// place where it is called, has none under the rule's own name.
	/// </summary>
	[Fact]
	public void TheMissesOfThePlanAreCounted()
	{
		var asked  = 0;
		var missed = 0;

		// One lowering a grammar: two fixtures may read one grammar from two entries.
		foreach (var (name, fixture) in Cases.Fixtures.DistinctBy(static one => one.Value.Grammar))
		{
			var program = Reading.Program(fixture.Grammar);

			output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name}: asked {program.PlanAsked}, missed {program.PlanMisses}"));

			asked  += program.PlanAsked;
			missed += program.PlanMisses;
		}

		output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"all: asked {asked}, missed {missed}"));

		Assert.Equal((Asked, Missed), (asked, missed));
	}

	/// <summary>
	/// How often a fixture's lowering asked the plan what a place records (<see cref="IrLowering.Options.AsRecorded"/>),
	/// and found no answer, or held one the lowering does not read. A grammar the C# generator reads by its flat
	/// machine has no readers, and so no places, and is not asked.
	/// </summary>
	[Fact]
	public void TheMissesOfTheRecordSitesAreCounted()
	{
		var asked  = 0;
		var missed = 0;
		var kinds  = new SortedDictionary<string, int>(StringComparer.Ordinal);

		foreach (var (name, fixture) in Cases.Fixtures.DistinctBy(static one => one.Value.Grammar))
		{
			var program = IrLowering.Lower(Graphs.Of(fixture.Grammar), new IrLowering.Options(AsRecorded: true));

			output.WriteLine(string.Create(CultureInfo.InvariantCulture,
				$"{name}: asked {program.SitesAsked}, missed {program.SiteMisses} {string.Join(", ", program.UnreadKinds.Select(static one => $"{one.Key} {one.Value}"))}; read {string.Join(", ", program.ReadKinds.Select(static one => $"{one.Key} {one.Value}"))}"));

			asked  += program.SitesAsked;
			missed += program.SiteMisses;

			foreach (var (kind, count) in program.UnreadKinds)
				kinds[kind] = kinds.GetValueOrDefault(kind) + count;
		}

		var unread = string.Join(", ", kinds.Select(static one => $"{one.Key} {one.Value}"));

		output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"all: asked {asked}, missed {missed}; not read: {unread}"));

		Assert.Equal((SitesAsked, SitesMissed, SitesUnread), (asked, missed, unread));
	}

	/// <summary>
	/// The places of the fixtures that record a refusal, those the plan has no answer for or the lowering does not
	/// read, and of these the kinds: none. A call of a rule that reads one lexeme is counted where the plan names
	/// it there (<c>LexemeSite</c>), as a call of a rule that says its own words is, and a call of a rule
	/// the engine scans first, where the plan says what it gives back (<c>GaveSite</c>).
	/// </summary>
	const int    SitesAsked  = 846;
	const int    SitesMissed = 0;
	const string SitesUnread = "";

	/// <summary>
	/// Every kind of place the plan's readers record at is read by the lowering of some fixture, and so held to
	/// the C# parser by the parity of the refusals (<see cref="RecordSiteParityTests"/>) — but four, pinned here
	/// as not reached, by kind:
	/// <list type="bullet">
	/// <item><c>NamedSite</c> and <c>OverSite</c>, the end of the input a rule the engine scans names, and a dispatched
	/// group's set said over its call's refusal: a reader that says its refusals by the rule records neither (it says
	/// the end of the input there, and says no set over another), and the fixtures that reached them are read so.</item>
	/// <item><c>TailsSite</c>, what a fold's loop could have gone on with: no fixture here recurses on its left;
	/// the folds and the calculator are read, and the place held, by <see cref="FoldTests"/>.</item>
	/// <item><c>OptionalSite</c>, a choice ending in an empty alternative read behind a door: the reader prints
	/// it only for a choice the normalizer leaves ending in nothing, and no grammar tried here gives one — an
	/// optional (<c>X?</c>) is a repetition of at most one turn, behind a repetition's door, and an empty
	/// alternative written out is refused by the lowering. Its lowering (a gate that ends the choice as nothing
	/// read) stands unexercised.</item>
	/// </list>
	/// A door that says what a turn would have begun with below the fewest is counted apart (<c>DoorSite short</c>).
	/// </summary>
	[Fact]
	public void EveryKindOfPlaceIsReadByAFixture()
	{
		var kinds = new SortedSet<string>(StringComparer.Ordinal);

		foreach (var (_, fixture) in Cases.Fixtures.DistinctBy(static one => one.Value.Grammar))
			kinds.UnionWith(IrLowering.Lower(Graphs.Of(fixture.Grammar), new IrLowering.Options(AsRecorded: true)).ReadKinds.Keys);

		var all = typeof(DotGram.Grammar.Plan.RecordSite).Assembly.GetTypes()
			.Where(static type => type.IsSubclassOf(typeof(DotGram.Grammar.Plan.RecordSite)))
			.Select(static type => type.Name)
			.Append("DoorSite short")
			.Order(StringComparer.Ordinal);

		Assert.Equal("NamedSite, OptionalSite, OverSite, TailsSite", string.Join(", ", all.Except(kinds)));
	}

	/// <summary>
	/// The choices and repetitions of the fixtures, and those the plan has no reader's answer for: a
	/// grammar the C# generator reads by its flat machine has no readers, and so no such decisions.
	/// </summary>
	const int Asked  = 220;
	const int Missed = 2;
}
