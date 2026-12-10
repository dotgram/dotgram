using System.Globalization;

namespace MemoModel;

/// <summary>
/// The Critic's probes of the two variants no grammar tells: how often the design comes to the event each one
/// changes, and whether what the variant assumes there ever fails.
/// </summary>
static partial class C0Gate
{
	// c0 critic <seed> <grammars> <inputs> [cap]
	static int Critic(string[] args)
	{
		var seed     = int.Parse(args[2], CultureInfo.InvariantCulture);
		var grammars = int.Parse(args[3], CultureInfo.InvariantCulture);
		var inputs   = int.Parse(args[4], CultureInfo.InvariantCulture);
		var capped   = args.Length > 5 && args[5] == "cap";
		var readings = 0L;
		var over     = 0L;
		var differ   = 0L;

		Machine.Broken = "";

		for (var index = 0; index < grammars; index++)
		{
			var profile = Profile.Named(SweepProfiles[index % SweepProfiles.Length]);
			var random  = C0Gen.Of(seed, index);
			var g       = C0Gen.Grammar(random, profile);

			if (index % 100 == 0)
				Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{index} {readings} growth-end {Machine.GrowthEnd}/{Machine.GrowthEndIncomplete}/{Machine.GrowthEndLost} after {Machine.AppendAfterGrowthEnd} power {Machine.PowerWouldCut}/{Machine.PowerNothing}/{Machine.PowerCameThrough} switched {Machine.SwitchedAtReturn}/{Machine.SwitchedAtEnd}"));

			for (var turn = 0; turn < inputs; turn++)
			{
				var text = C0Gen.Input(random, profile);

				readings++;

				foreach (var find in new[] { false, true })
				{
					try
					{
						var plain = find ? new Machine(g, text, armed: false, 200_000).Find() : new Machine(g, text, armed: false, 200_000).Parse();

						if (plain.Gave || g.Bodies.Any(Guards))
						{
							over++;

							continue;
						}

						var machine = new Machine(g, text, armed: true, 200_000) { Cap = capped ? 1 + (index * 7 + turn) % 40 : -1, CapWanted = (turn & 1) == 0 };
						var armed   = find ? machine.Find() : machine.Parse();

						if (!armed.Gave && armed.Answer != plain.Answer)
							differ++;
					}
					catch (GaveUp)
					{
						over++;
					}
				}
			}
		}

		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"critic seed {seed}{(capped ? " capped" : "")}: {grammars} grammars, {readings} readings, {over} over the limit or guarded, {differ} where the design differs"));
		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"    a maker exhausted with a longer list: {Machine.GrowthEnd}; the list not yet called complete: {Machine.GrowthEndIncomplete} (an answer lost: {Machine.GrowthEndLost}); an answer appended after that: {Machine.AppendAfterGrowthEnd}"));
		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"    a place another strength had marked as one nothing comes through: {Machine.PowerWouldCut}; nothing came through: {Machine.PowerNothing}; a reading came through: {Machine.PowerCameThrough}"));
		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"    switched at a return {Machine.SwitchedAtReturn}, at the end {Machine.SwitchedAtEnd}; cut by a cell's mark {Machine.CutByCell}, by a mark nothing came through {Machine.CutByPlace}"));

		return Machine.AppendAfterGrowthEnd == 0 && Machine.PowerCameThrough == 0 ? 0 : 1;
	}
}
