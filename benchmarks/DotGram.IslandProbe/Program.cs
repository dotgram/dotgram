using System.Diagnostics;
using System.Globalization;

using IslandProbe;

// run <gram> <alphabet> <maxlen>                        every input up to maxlen: both renderings' answers
// diff <a.gram> <b.gram> <alphabet> <maxlen>            every input up to maxlen: where the two grammars' answers differ
// ladder <gram> <prefix> <unit> <suffix> <sizes,...>    time of each rendering on prefix + unit*n + suffix
// census <list-file>                                     see Census.cs
var cmd = args[0];

static IEnumerable<string> Inputs(string alphabet, int max)
{
	var current = new List<string> { "" };

	yield return "";

	for (var len = 1; len <= max; len++)
	{
		var next = new List<string>();

		foreach (var prefix in current)
			foreach (var c in alphabet)
			{
				var one = prefix + c;

				next.Add(one);

				yield return one;
			}

		current = next;
	}
}

static string Gram(string path)
{
	return File.ReadAllText(path);
}

switch (cmd)
{
	case "run":
	{
		var p = Farm.Build(Gram(args[1]), out var ctx);

		Console.WriteLine($"notes: {p.Notes} {p.Refused}");

		foreach (var input in Inputs(args[2], int.Parse(args[3], CultureInfo.InvariantCulture)))
			Console.WriteLine($"{input,-10}\tM {p.Methods?.Invoke(input)}\tE {p.Engine?.Invoke(input)}");

		ctx.Unload();
		break;
	}
	case "diff":
	{
		var a = Farm.Build(Gram(args[1]), out var ca);
		var b = Farm.Build(Gram(args[2]), out var cb);

		Console.WriteLine($"A notes: {a.Notes} {a.Refused}");
		Console.WriteLine($"B notes: {b.Notes} {b.Refused}");

		int total = 0, differM = 0, differE = 0, differMsgOnly = 0;

		foreach (var input in Inputs(args[3], int.Parse(args[4], CultureInfo.InvariantCulture)))
		{
			total++;

			foreach (var (side, fa, fb) in new[] { ("M", a.Methods, b.Methods), ("E", a.Engine, b.Engine) })
			{
				var ra = fa?.Invoke(input) ?? "missing";
				var rb = fb?.Invoke(input) ?? "missing";

				if (ra == rb)
					continue;

				var pa = ra.Split('|');
				var pb = rb.Split('|');
				var messageOnly = pa[0] == "no" && pb[0] == "no" && pa.Length == 4 && pb.Length == 4 && pa[1] == pb[1] && pa[2] == pb[2];

				if (messageOnly && side == "M")
					differMsgOnly++;

				if (side == "M")
					differM++;
				else
					differE++;

				if (differM + differE <= 30)
					Console.WriteLine($"DIFF {side} {(messageOnly ? "(message only)" : "")} '{input}'\n   A {ra}\n   B {rb}");
			}
		}

		Console.WriteLine($"inputs {total}; differ methods {differM}, engine {differE}; of the methods differences message only (same position and outcome) {differMsgOnly}");
		ca.Unload();
		cb.Unload();
		break;
	}
	case "ladder":
	{
		var p = Farm.Build(Gram(args[1]), out var ctx);

		Console.WriteLine($"notes: {p.Notes} {p.Refused}");

		foreach (var (side, f) in new[] { ("methods", p.Methods), ("engine", p.Engine) })
		{
			if (f is null)
				continue;

			f(args[2] + args[3] + args[4]);

			foreach (var n in args[5].Split(',').Select(static s => int.Parse(s, CultureInfo.InvariantCulture)))
			{
				var text = args[2] + string.Concat(Enumerable.Repeat(args[3], n)) + args[4];
				var w = Stopwatch.StartNew();
				var r = f(text);
				var ms = w.Elapsed.TotalMilliseconds;

				Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{side}\tlen={text.Length}\t{ms:0.###} ms\t{(r.Length > 90 ? r[..90] + "…" : r)}"));

				if (ms > 3000)
					break;
			}
		}

		ctx.Unload();
		break;
	}
	case "census":
		return Census.Run(args);
}

return 0;
