using System.Globalization;

namespace MemoModel;

/// <summary>What the questions on the memory limit and on arming need: steps under a limit on what is kept, and the work a reading gives back against a budget.</summary>
static partial class C0Gate
{
	static readonly (string Door, int Size)[] CapRows =
	[
		("g9-refused", 24), ("g10", 28), ("g10s", 22), ("c2-let", 12), ("c2-dangling", 10), ("rebuild", 14), ("rebuild2", 12), ("e8b", 6), ("r1", 5), ("chain-bad", 256), ("trim", 512),
	];

	// c0 caps      steps of each door under a limit on what is kept: all of it, a half, a quarter…, nothing
	static int Caps(string[] args)
	{
		Console.WriteLine("| door | characters | plain | kept with no limit | steps with no limit | limit 1/2 | 1/4 | 1/8 | 1/16 | 16 a character | 4 a character | 0 | every answer the plain machine's |");
		Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|");

		foreach (var (name, size) in CapRows)
		{
			var door  = DoorList.First(door => door.Name == name);
			var g     = C0Text.Parse(door.Rules);
			var text  = Ladders.Make(door.Input, size);
			var plain = Read(g, text, door.Find, armed: false, rebuild: false, limit: LadderLimit);
			var full  = Read(g, text, door.Find, armed: true, rebuild: true);
			var kept  = full.Kept;
			var same  = true;
			var cells = new List<string>();

			foreach (var cap in new[] { kept / 2, kept / 4, kept / 8, kept / 16, 16L * text.Length, 4L * text.Length, 0L })
			{
				var capped = Read(g, text, door.Find, armed: true, rebuild: true, cap: cap, limit: LadderLimit);

				cells.Add(capped.Gave ? "over 60 M" : capped.Steps.ToString("N0", CultureInfo.InvariantCulture));

				if (!capped.Gave && !plain.Gave && capped.Answer != plain.Answer || !capped.Gave && capped.Answer != full.Answer)
					same = false;
			}

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {name} | {text.Length} | {(plain.Gave ? "over 60 M" : plain.Steps.ToString("N0", CultureInfo.InvariantCulture))} | {kept:N0} | {full.Steps:N0} | {string.Join(" | ", cells)} | {(same ? "yes" : "**NO**")} |"));
		}

		// The reading-again once the limit is passed: with its own marks kept for the one search, and without.
		Console.WriteLine();
		Console.WriteLine("| door (accepted) | characters | to recognise | with the derivation, no limit | limit 0, the search's own marks kept | limit 0, none kept |");
		Console.WriteLine("|---|---:|---:|---:|---:|---:|");

		foreach (var (name, size) in new[] { ("rebuild", 8), ("rebuild", 10), ("rebuild", 12), ("rebuild2", 8), ("rebuild2", 10), ("c2-let-ok", 64), ("chain-ok", 64) })
		{
			var door = DoorList.First(door => door.Name == name);
			var g    = C0Text.Parse(door.Rules);
			var text = Ladders.Make(door.Input, size);
			var bare = Read(g, text, door.Find, armed: true, rebuild: false);
			var full = Read(g, text, door.Find, armed: true, rebuild: true);
			var with = Read(g, text, door.Find, armed: true, rebuild: true, cap: 0, capWanted: true, limit: LadderLimit);
			var none = Read(g, text, door.Find, armed: true, rebuild: true, cap: 0, capWanted: false, limit: LadderLimit);

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {name} | {text.Length} | {bare.Steps:N0} | {full.Steps:N0} | {(with.Gave ? "over 60 M" : with.Steps.ToString("N0", CultureInfo.InvariantCulture))} | {(none.Gave ? "over 60 M" : none.Steps.ToString("N0", CultureInfo.InvariantCulture))} |"));
		}

		return 0;
	}

	static readonly long[] Factors = [1, 2, 4, 8, 16, 32, 64];

	static Outcome Budgeted(Grammar g, string text, bool find, long limit = LadderLimit)
	{
		var machine = new Machine(g, text, armed: false, limit)
		{
			Rebuild = false,
			Budgets = [.. Factors.Select(factor => factor * (text.Length + 1))],
			Tripped = [.. Factors.Select(static _ => -1L)],
		};

		return find ? machine.Find() : machine.Parse();
	}

	// c0 arming    every door: the work its reading gives back against budgets of c·(n+1), and what arming costs
	static int Arming(string[] args)
	{
		Console.WriteLine("| door | characters | verdict | plain steps | given back, per character | first budget not passed (c of c·(n+1)) | armed from the first character: steps (x plain) | armed at c = 4: plain to the budget + armed | kept, per character |");
		Console.WriteLine("|---|---:|---|---:|---:|---|---:|---:|---:|");

		foreach (var door in DoorList)
		{
			var g = C0Text.Parse(door.Rules);

			foreach (var size in new[] { 16, 256 })
			{
				var text  = Ladders.Make(door.Input, size);
				var plain = Budgeted(g, text, door.Find);
				var armed = Read(g, text, door.Find, armed: true, rebuild: true, limit: LadderLimit);

				if (armed.Gave)
					continue;

				var first = Array.FindIndex(plain.Tripped, static at => at < 0);
				var at4   = plain.Tripped.Length > 2 ? plain.Tripped[2] : -1;
				var kept  = armed.Cells + armed.Ends + armed.Marks;

				Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {door.Name} | {text.Length} | {(armed.Accepted ? "accepted" : "refused")} | {(plain.Gave ? "over 60 M" : plain.Steps.ToString("N0", CultureInfo.InvariantCulture))} | {(plain.Gave ? "—" : ((double)plain.Back / (text.Length + 1)).ToString("0.0", CultureInfo.InvariantCulture))} | {(plain.Gave ? "passes every one" : first < 0 ? "passes 64" : Factors[first].ToString(CultureInfo.InvariantCulture))} | {armed.Steps:N0}{(plain.Gave ? "" : string.Create(CultureInfo.InvariantCulture, $" (x{(double)armed.Steps / plain.Steps:0.00})"))} | {(at4 < 0 ? "never armed" : (at4 + armed.Steps).ToString("N0", CultureInfo.InvariantCulture))} | {(double)kept / text.Length:0.0} |"));
			}
		}

		return 0;
	}

	// c0 honest <seed> <grammars> <inputs> <profile>
	//     readings of random grammars the plain machine reads in few steps: how many pass a budget, and what the memo costs them
	static int Honest(string[] args)
	{
		var seed     = int.Parse(args[2], CultureInfo.InvariantCulture);
		var grammars = int.Parse(args[3], CultureInfo.InvariantCulture);
		var inputs   = int.Parse(args[4], CultureInfo.InvariantCulture);
		var profile  = Profile.Named(args.Length > 5 ? args[5] : "real");
		var passed   = new long[2, Factors.Length];
		var count    = new long[2];
		var plainSum = new long[2];
		var armedSum = new long[2];
		var bareSum  = new long[2];
		var keptSum  = new long[2];
		var chars    = new long[2];
		var worst    = new double[2];
		var slower   = new long[2];
		var over     = 0L;

		for (var index = 0; index < grammars; index++)
		{
			var random = C0Gen.Of(seed, index);
			var g      = C0Gen.Grammar(random, profile);

			for (var turn = 0; turn < inputs; turn++)
			{
				var text  = C0Gen.Input(random, profile);
				// An honest reading: one the plain machine ends in a step count of the input's own order.
				if (text.Length == 0)
					continue;

				var plain = Budgeted(g, text, find: false, 200L * (text.Length + 1));

				if (plain.Gave)
					continue;

				var armed = Read(g, text, find: false, armed: true, rebuild: true, limit: 2_000_000);
				var bare  = Read(g, text, find: false, armed: true, rebuild: false, limit: 2_000_000);

				if (armed.Gave || bare.Gave)
				{
					over++;

					continue;
				}

				var which = plain.Accepted ? 0 : 1;

				count[which]++;
				plainSum[which] += plain.Steps;
				armedSum[which] += armed.Steps;
				bareSum[which]  += bare.Steps;
				keptSum[which]  += armed.Cells + armed.Ends + armed.Marks;
				chars[which]    += text.Length;
				worst[which]     = Math.Max(worst[which], (double)armed.Steps / plain.Steps);

				if (armed.Steps > plain.Steps)
					slower[which]++;

				for (var at = 0; at < Factors.Length; at++)
					if (plain.Tripped[at] >= 0)
						passed[which, at]++;
			}
		}

		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"# c0 honest seed {seed}, {grammars} grammars x {inputs} inputs, profile {args.ElementAtOrDefault(5) ?? "real"}: readings the plain machine ends within 200 steps a character"));
		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"# {over} of them passed 2 M steps with the memo and are left out"));
		Console.WriteLine("| readings | how many | pass c = 1 | 2 | 4 | 8 | 16 | 32 | 64 | steps with the memo / plain, all together | recognition alone | the worst one | read in more steps with the memo | kept, per character |");
		Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");

		for (var which = 0; which < 2; which++)
		{
			var shares = string.Join(" | ", Enumerable.Range(0, Factors.Length).Select(at => (100.0 * passed[which, at] / Math.Max(1, count[which])).ToString("0.00", CultureInfo.InvariantCulture) + " %"));

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {(which == 0 ? "accepted" : "refused")} | {count[which]:N0} | {shares} | x{(double)armedSum[which] / Math.Max(1, plainSum[which]):0.00} | x{(double)bareSum[which] / Math.Max(1, plainSum[which]):0.00} | x{worst[which]:0.00} | {100.0 * slower[which] / Math.Max(1, count[which]):0.0} % | {(double)keptSum[which] / Math.Max(1, chars[which]):0.0} |"));
		}

		return 0;
	}
}
