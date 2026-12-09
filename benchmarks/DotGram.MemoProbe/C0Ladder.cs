using System.Diagnostics;
using System.Globalization;

namespace MemoModel;

/// <summary>A door of the design: a grammar, the inputs that grow, and what it stands for.</summary>
sealed record Door(string Name, string What, string Rules, string Input, bool Find = false, string Sizes = "");

static partial class C0Gate
{
	const long LadderLimit = 60_000_000;

	static Outcome Read(Grammar g, string text, bool find, bool armed, bool rebuild, long cap = -1, bool capWanted = true, long limit = LadderLimit)
	{
		var machine = new Machine(g, text, armed, limit) { Rebuild = rebuild, Cap = cap, CapWanted = capWanted };

		return find ? machine.Find() : machine.Parse();
	}

	// c0 ladder "<rules>" "<input family>" <sizes> [find]
	//     steps of the machine, plain and with the memo (recognition, and with the served calls read again), and what is kept
	static int Ladder(string[] args)
	{
		var door = new Door("ladder", "", args[2], args[3], args.Length > 5 && args[5] == "find", args[4]);

		Climb(door, null);

		return 0;
	}

	// c0 doors [name]      every door's ladder
	static int Doors(string[] args)
	{
		var only = args.Length > 2 ? args[2] : "";
		var rows = new List<string>();

		foreach (var door in DoorList.Where(door => only.Length == 0 || door.Name == only))
			Climb(door, rows);

		Console.WriteLine();
		Console.WriteLine("| door | input | plain: last rung | plain: growth a rung | with the memo: last rung (characters: steps) | degree over the last doubling | read again adds | kept at the last rung | held to the plain machine |");
		Console.WriteLine("|---|---|---|---|---|---|---|---|---|");

		foreach (var row in rows)
			Console.WriteLine(row);

		return 0;
	}

	// c0 told [name]     what the generator says of every door today: the diagnostics the memo changes the meaning of
	static int Told(string[] args)
	{
		var only = args.Length > 2 ? args[2] : "";

		foreach (var door in DoorList.Where(door => !door.Find && (only.Length == 0 || door.Name == only)).DistinctBy(static door => door.Rules))
		{
			Console.WriteLine($"## {door.Name}: {C0Text.Show(C0Text.Parse(door.Rules))}");

			foreach (var (id, severity, message) in C0Farm.Diagnostics(C0Text.Parse(door.Rules), engine: false))
				if (id is not ("GRAM5012" or "GRAM4016" or "GRAM5022"))
					Console.WriteLine($"  {id} {severity}: {(message.Length > 330 ? message[..330] + "…" : message)}");
		}

		return 0;
	}

	static void Climb(Door door, List<string>? rows)
	{
		var g = C0Text.Parse(door.Rules);

		Console.WriteLine($"# {door.Name}: {door.What}");
		Console.WriteLine($"#   {C0Text.Show(g)}   input {door.Input}{(door.Find ? "   (a search)" : "")}");

		// The plain machine, a rung at a time until it passes the limit.
		var plainLast   = "";
		var plainGrowth = "";
		var plainBefore = 0L;
		var held        = 0;
		var differs     = 0;

		foreach (var n in new[] { 2, 3, 4, 5, 6, 7, 8, 10, 12, 14, 16, 20, 24, 28, 32, 48, 64, 96, 128, 192, 256, 384, 512, 1024, 2048, 4096 })
		{
			var text  = Ladders.Make(door.Input, n);
			var watch = Stopwatch.StartNew();
			var plain = Read(g, text, door.Find, armed: false, rebuild: false);

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{door.Name} plain n={n} len={text.Length} {(plain.Gave ? "OVER THE LIMIT" : plain.Accepted ? "ok" : "no")} steps={plain.Steps} ms={watch.ElapsedMilliseconds}"));

			if (plain.Gave)
			{
				plainLast += string.Create(CultureInfo.InvariantCulture, $"; over {LadderLimit / 1_000_000} M at {text.Length}");

				break;
			}

			// The memo held to the plain machine where the plain machine ends: verdict, end, derivation, refusal.
			var armed = Read(g, text, door.Find, armed: true, rebuild: true);

			held++;

			if (armed.Answer != plain.Answer)
			{
				differs++;
				Console.WriteLine($"  DIFFERENT at n={n}: plain {plain.Answer} | with the memo {armed.Answer}");
			}

			if (plainBefore > 0)
				plainGrowth = string.Create(CultureInfo.InvariantCulture, $"x{(double)plain.Steps / plainBefore:0.0}");

			plainLast   = string.Create(CultureInfo.InvariantCulture, $"{text.Length}: {plain.Steps:N0}");
			plainBefore = plain.Steps;

			if (plain.Steps > LadderLimit / 8 || watch.ElapsedMilliseconds > 4000)
				break;
		}

		// With the memo: doubling, to a size that takes a few seconds.
		var sizes  = door.Sizes.Length > 0 ? door.Sizes.Split(',').Select(static one => int.Parse(one, CultureInfo.InvariantCulture)).ToArray() : [4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048, 4096];
		var last   = "";
		var degree = "";
		var again  = "";
		var kept   = "";
		var before = 0L;
		var beforeLength = 0;

		foreach (var n in sizes)
		{
			var text  = Ladders.Make(door.Input, n);
			var watch = Stopwatch.StartNew();
			var bare  = Read(g, text, door.Find, armed: true, rebuild: false, limit: LadderLimit * 4);

			if (bare.Gave)
			{
				Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{door.Name} memo n={n} len={text.Length} OVER THE LIMIT"));

				break;
			}

			var full = bare.Accepted ? Read(g, text, door.Find, armed: true, rebuild: true, limit: LadderLimit * 4) : bare;

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{door.Name} memo n={n} len={text.Length} {(bare.Accepted ? "ok" : "no")} steps={bare.Steps} with-derivation={(full.Gave ? "OVER" : full.Steps.ToString(CultureInfo.InvariantCulture))} cells={bare.Cells} ends={bare.Ends} marks={bare.Marks} ms={watch.ElapsedMilliseconds}"));

			if (before > 0)
				degree = string.Create(CultureInfo.InvariantCulture, $"n^{Math.Log((double)bare.Steps / before) / Math.Log((double)text.Length / beforeLength):0.00}");

			last   = string.Create(CultureInfo.InvariantCulture, $"{text.Length}: {bare.Steps:N0}");
			again  = !bare.Accepted ? "refused" : full.Gave ? "OVER" : string.Create(CultureInfo.InvariantCulture, $"+{100.0 * (full.Steps - bare.Steps) / bare.Steps:0}%");
			kept   = string.Create(CultureInfo.InvariantCulture, $"{bare.Cells + bare.Ends + bare.Marks:N0} ({(double)(bare.Cells + bare.Ends + bare.Marks) / Math.Max(1, text.Length):0.0} a character)");
			before = bare.Steps;
			beforeLength = text.Length;

			if (watch.ElapsedMilliseconds > 6000)
				break;
		}

		rows?.Add($"| {door.Name}: {door.What} | `{door.Input}` | {plainLast} | {plainGrowth} | {last} | {degree} | {again} | {kept} | {(differs == 0 ? $"same on {held} rungs" : $"**DIFFERENT on {differs} of {held}**")} |");
	}
}
