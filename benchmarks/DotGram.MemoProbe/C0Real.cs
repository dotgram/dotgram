using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace MemoModel;

/// <summary>Counts by name, added up across the processes of a run.</summary>
sealed class Tally
{
	public readonly SortedDictionary<string, long> Counts = new(StringComparer.Ordinal);

	public void Add(string key, long by = 1)
	{
		Counts[key] = Counts.GetValueOrDefault(key) + by;
	}

	public long this[string key] => Counts.GetValueOrDefault(key);

	public string Line()
	{
		return string.Join("|", Counts.Select(static pair => pair.Key + "=" + pair.Value.ToString(CultureInfo.InvariantCulture)));
	}

	public void Merge(string line, int from)
	{
		var parts = line.Split('|');

		for (var at = from; at < parts.Length; at++)
		{
			var sign = parts[at].LastIndexOf('=');

			Add(parts[at][..sign], long.Parse(parts[at][(sign + 1)..], CultureInfo.InvariantCulture));
		}
	}
}

static partial class C0Gate
{
	const long RefLimit   = 300_000;
	/// <summary>How far the plain machine and the machine with the memo are let run (C0_PLAIN): a reading past it is set aside.</summary>
	static readonly long PlainLimit = long.Parse(Environment.GetEnvironmentVariable("C0_PLAIN") ?? "6000000", CultureInfo.InvariantCulture);

	/// <summary>The generator's parser is asked only where the plain machine needed no more steps than this: it has no memo either.</summary>
	const long RealSteps  = 1_500_000;

	const int Batch = 16;

	static volatile string? _doing;
	static long _since;

	/// <summary>Whether the grammars of the run are written with their choices in place: no derivation is compared.</summary>
	static bool _inline;

	// c0 real <seed> <grammars> <inputs> <workers> [profile]      the model and the generator's parsers over random grammars
	static int Real(string[] args)
	{
		var seed     = int.Parse(args[2], CultureInfo.InvariantCulture);
		var grammars = int.Parse(args[3], CultureInfo.InvariantCulture);
		var inputs   = int.Parse(args[4], CultureInfo.InvariantCulture);
		var workers  = int.Parse(args[5], CultureInfo.InvariantCulture);
		var profile  = args.Length > 6 ? args[6] : "plain";
		var chunk    = Math.Max(Batch, (grammars / Math.Max(1, workers * 4) + Batch - 1) / Batch * Batch);
		var queue    = new Queue<(int From, int To, string Skip)>();
		var tally    = new Tally();
		var examples = new Dictionary<string, List<string>>(StringComparer.Ordinal);
		var running  = new List<(Process Process, List<string> Lines, int From, int To, string Skip)>();
		var watch    = Stopwatch.StartNew();
		var entry    = Assembly.GetEntryAssembly()!.Location;

		for (var from = 0; from < grammars; from += chunk)
			queue.Enqueue((from, Math.Min(grammars, from + chunk), ""));

		while (queue.Count > 0 || running.Count > 0)
		{
			while (running.Count < workers && queue.Count > 0)
			{
				var (from, to, skip) = queue.Dequeue();
				var lines = new List<string>();
				var start = new ProcessStartInfo(Environment.ProcessPath!)
				{
					RedirectStandardOutput = true,
					UseShellExecute        = false,
				};

				foreach (var one in new[] { entry, "c0", "real-worker", seed.ToString(CultureInfo.InvariantCulture), from.ToString(CultureInfo.InvariantCulture), to.ToString(CultureInfo.InvariantCulture), inputs.ToString(CultureInfo.InvariantCulture), profile, skip.Length == 0 ? "-" : skip })
					start.ArgumentList.Add(one);

				var process = new Process { StartInfo = start };

				process.OutputDataReceived += (_, data) =>
				{
					if (data.Data != null)
						lock (lines)
							lines.Add(data.Data);
				};

				process.Start();
				process.BeginOutputReadLine();
				running.Add((process, lines, from, to, skip));
			}

			Thread.Sleep(200);

			for (var at = running.Count - 1; at >= 0; at--)
			{
				var (process, lines, from, to, skip) = running[at];

				if (!process.HasExited)
					continue;

				process.WaitForExit();
				running.RemoveAt(at);

				var done = from;

				lock (lines)
				{
					foreach (var line in lines)
					{
						if (line.StartsWith("BATCH|", StringComparison.Ordinal))
						{
							var parts = line.Split('|', 4);

							done = int.Parse(parts[2], CultureInfo.InvariantCulture);
							tally.Merge(line, 3);
						}
						else if (line.StartsWith("EXAMPLE|", StringComparison.Ordinal))
						{
							var kind = line.Split('|', 3)[1];

							if (!examples.TryGetValue(kind, out var list))
								examples[kind] = list = [];

							if (list.Count < 6)
								list.Add(line);
						}
						else if (line.StartsWith("TIMEOUT|", StringComparison.Ordinal))
						{
							var parts = line.Split('|');

							// The fourth subject that does not answer where the engine did answers otherwise: it is not asked again of that grammar.
							if (parts[3] == "fourth")
							{
								tally.Add("DIFFERENT fourth subject against the engine: no answer in 20 s where the engine answered");
								skip = (skip.Length == 0 ? "" : skip + ",") + parts[1] + ":F";
							}
							else
							{
								tally.Add("timeouts (a reading of a generated parser stopped after 20 s)");
								skip = (skip.Length == 0 ? "" : skip + ",") + parts[1] + ":" + parts[2];
							}

							Console.WriteLine(line);
						}
					}
				}

				if (process.ExitCode == 3)
				{
					// What it had finished is kept; the rest is read again without the reading that did not end.
					queue.Enqueue((done, to, skip));
				}
				else if (process.ExitCode != 0)
				{
					tally.Add("worker failures");
					Console.WriteLine($"WORKER FAILED exit {process.ExitCode} on grammars {from}..{to} (finished to {done})");

					lock (lines)
						foreach (var line in lines.Where(static line => !line.StartsWith("BATCH|", StringComparison.Ordinal) && !line.StartsWith("EXAMPLE|", StringComparison.Ordinal)).TakeLast(6))
							Console.WriteLine("  " + line);
				}
			}
		}

		foreach (var (kind, list) in examples)
		{
			Console.WriteLine($"## {kind}");

			foreach (var line in list)
				Console.WriteLine(line.Replace("\u0001", "\n    ", StringComparison.Ordinal));
		}

		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"# c0 real seed {seed}, {grammars} grammars x {inputs} inputs, profile {profile}, {workers} workers, {watch.Elapsed.TotalSeconds:0} s"));

		foreach (var (key, value) in tally.Counts)
			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{value,12}  {key}"));

		var different = tally.Counts.Where(static pair => pair.Key.StartsWith("DIFFERENT", StringComparison.Ordinal)).Sum(static pair => pair.Value);

		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"c0 real seed {seed} profile {profile}: {tally["grammars"]} grammars ({tally["grammars read by the generator's parser, methods"]} by methods, {tally["grammars read by the generator's parser, engine"]} by the engine), {tally["readings compared in the model"]} readings in the model, {tally["readings compared with the generator's parser"]} with the generator's parsers, {different} DIFFERENT"));

		// Held to what the gate asks of a memo, a run in which the fourth subject's memo did nothing has compared nothing.
		if (C0Farm.Strict && tally["memo of the fourth subject: readings it did something in"] == 0)
		{
			Console.WriteLine("c0 real: the fourth subject's memo was NOT REACHED in any reading (it reports nothing done): nothing was compared");

			return 1;
		}

		return different == 0 && tally["worker failures"] == 0 ? 0 : 1;
	}

	// c0 real-worker <seed> <from> <to> <inputs> <profile> <skip>
	static int RealWorker(string[] args)
	{
		var seed    = int.Parse(args[2], CultureInfo.InvariantCulture);
		var from    = int.Parse(args[3], CultureInfo.InvariantCulture);
		var to      = int.Parse(args[4], CultureInfo.InvariantCulture);
		var inputs  = int.Parse(args[5], CultureInfo.InvariantCulture);
		var profile = Profile.Named(args[6]);
		var skip    = args[7] == "-" ? [] : args[7].Split(',').ToHashSet(StringComparer.Ordinal);

		_inline = profile.Inline;

		var watchdog = new Thread(() =>
		{
			while (true)
			{
				Thread.Sleep(250);

				if (_doing is { } doing && Stopwatch.GetElapsedTime(Volatile.Read(ref _since)).TotalSeconds > 20)
				{
					Console.WriteLine("TIMEOUT|" + doing);
					Console.Out.Flush();
					Environment.Exit(3);
				}
			}
		})
		{
			IsBackground = true,
		};

		watchdog.Start();

		for (var first = from; first < to; first += Batch)
		{
			var last     = Math.Min(to, first + Batch);
			var tally    = new Tally();
			var randoms  = new Random[last - first];
			var grammars = new Grammar[last - first];

			for (var i = first; i < last; i++)
			{
				randoms[i - first]  = C0Gen.Of(seed, i);
				grammars[i - first] = C0Gen.Grammar(randoms[i - first], profile);

				// Where a rule comes back to itself where it stands, the generator counts every rule of the cycle, the
				// ones made of a choice or a repeated part too: the model is given the same rules to count.
				// Written with its choices in place, the grammar has the rules it was written with and no others.
				if (profile.Real && !profile.Inline && grammars[i - first].Counted.Any(static counted => counted))
					grammars[i - first] = C0Lift.Lift(grammars[i - first]);
			}

			System.Runtime.Loader.AssemblyLoadContext? context = null;

			var reals = profile.Farm
				? C0Farm.Build(grammars, find: true, out context, inline: profile.Inline)
				: [.. grammars.Select(static _ => new Real { RefusedMethods = "not asked", RefusedEngine = "not asked" })];

			tally.Add("ms generating", C0Farm.GenerateMs);
			tally.Add("ms compiling", C0Farm.CompileMs);
			C0Farm.GenerateMs = 0;
			C0Farm.CompileMs  = 0;

			var reading = Stopwatch.StartNew();

			for (var i = first; i < last; i++)
			{
				var g    = grammars[i - first];
				var real = reals[i - first];
				var seen = new HashSet<string>(StringComparer.Ordinal);

				if (skip.Contains(string.Create(CultureInfo.InvariantCulture, $"{i}:F")))
					real.ParseFourth = null;

				if (real.ParseFourth != null)
					tally.Add("grammars read by the fourth subject");

				tally.Add("grammars");

				if (g.Counted.Any(static counted => counted))
					tally.Add("grammars with a counted rule");

				if (g.Climbs.Any(static climbs => climbs))
					tally.Add("grammars with a rule with strengths");

				if (!profile.Farm)
				{
				}
				else if (real.Rewritten)
				{
					tally.Add("grammars set aside: the generator reads a rule as the left recursion it is, in another order than as written");
				}
				else
				{
					Census(tally, real.RefusedMethods, "methods");
					Census(tally, real.RefusedEngine, "engine");
				}

				if (profile.Farm && !real.Rewritten && real.RefusedMethods is { } why)
					Example("refused by the generator: " + why.Split(':')[0], seed, i, "", g, why);

				for (var turn = 0; turn < inputs; turn++)
				{
					var text = C0Gen.Input(randoms[i - first], profile);

					if (!seen.Add(text) || skip.Contains(string.Create(CultureInfo.InvariantCulture, $"{i}:{turn}")))
						continue;

					One(g, real, text, tally, seed, i, turn);
				}
			}

			context?.Unload();
			tally.Add("ms reading", reading.ElapsedMilliseconds);

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"BATCH|{first}|{last}|{tally.Line()}"));
		}

		return 0;
	}

	static void Census(Tally tally, string? refused, string rendering)
	{
		if (refused == null)
		{
			tally.Add("grammars read by the generator's parser, " + rendering);

			return;
		}

		var id = refused.Split(':')[0];

		tally.Add($"grammars the generator refuses ({rendering}): {id}");
	}

	static void Example(string kind, int seed, int index, string text, Grammar g, params string[] answers)
	{
		Console.WriteLine($"EXAMPLE|{kind}|seed {seed} grammar {index} input '{text}'\u0001{C0Text.Show(g)}\u0001{string.Join("\u0001", answers)}");
	}

	/// <summary>One reading by everything there is: the reference, the machine plain and with the memo, both of the generator's parsers.</summary>
	static void One(Grammar g, Real real, string text, Tally tally, int seed, int index, int turn)
	{
		var reference = new Reference(g, text, RefLimit).Parse();
		var plain     = new Machine(g, text, armed: false, PlainLimit).Parse();
		var past      = reference.Gave;

		if (plain.Gave)
		{
			tally.Add("readings not compared (the plain machine over its limit)");

			return;
		}

		if (past)
			reference = plain;

		var memo  = new Machine(g, text, armed: true, PlainLimit);
		var armed = Held(memo.Parse);

		if (armed.Gave)
		{
			tally.Add("DIFFERENT: over the limit with the memo only");
			Example("over the limit with the memo only", seed, index, text, g, $"plain: {plain.Steps} steps");

			return;
		}

		var plainFind = new Machine(g, text, armed: false, PlainLimit).Find();
		var guards    = g.Bodies.Any(Guards);
		var armedFind = guards ? plainFind : Held(() => new Machine(g, text, armed: true, PlainLimit).Find());

		tally.Add("readings compared in the model");

		if (past)
			tally.Add("readings compared in the model past the reference's limit");

		if (plain.Accepted)
			tally.Add("readings accepted");

		var bad =
			reference.Answer != plain.Answer ? "model: reference against the plain machine" :
			!guards && plain.Answer != armed.Answer ? "model: the memo against the plain machine" :
			!plainFind.Gave && plainFind.Answer != armedFind.Answer ? "model: the memo against the plain machine, find" :
			null;

		// A guard that reads what a call read: the memo shows it the first reading of each end, which is another
		// sentence than the parser's without one (every reading). The memo is held to a reference of its own
		// sentence, and the two sentences are counted against each other.
		if (guards)
		{
			var asking = new Reference(g, text, RefLimit) { FirstOfEachEnd = true };
			var first  = asking.Parse();

			if (!first.Gave)
			{
				tally.Add("guards: readings compared (the memo against the first reading of each end)");
				tally.Add("guards: readings a guard was asked of", asking.Asked > 0 ? 1 : 0);
				tally.Add("guards: readings a guard refused something of", asking.Refused > 0 ? 1 : 0);

				if (armed.Answer != first.Answer)
					bad ??= "model: the memo against the reference that shows a guard the first reading of each end";

				if (first.Accepted != plain.Accepted)
				{
					tally.Add("guards: the two sentences differ in the verdict");
					tally.Add(plain.Accepted ? "guards: accepted by every reading, refused by the first of each end" : "guards: refused by every reading, accepted by the first of each end");
					Example("guards verdict", seed, index, text, g, "every reading:          " + plain.Answer, "first of each end:      " + first.Answer);
				}
				else if (first.Accepted && first.Derivation != plain.Derivation)
				{
					tally.Add("guards: the two sentences differ in the derivation only");
				}
			}
		}

		if (bad != null)
		{
			tally.Add("DIFFERENT " + bad);
			Example(bad, seed, index, text, g, "reference: " + reference.Answer, "plain:     " + plain.Answer, "armed:     " + armed.Answer, "find plain: " + plainFind.Answer, "find armed: " + armedFind.Answer);
		}

		if (Oracle.Applies(g))
		{
			var set = Oracle.Accepts(g, text);

			tally.Add("readings held to the order-free oracle");

			if (set != plain.Accepted)
			{
				tally.Add("DIFFERENT oracle: the set of ends against the plain machine");
				Example("oracle", seed, index, text, g, "oracle: " + (set ? "accepts" : "refuses"), "plain:  " + plain.Answer);
			}

			// What the memo kept, held to the sets: every end listed is one, and a complete list is the whole set.
			if (Oracle.Check(g, text, memo.AllCells) is { } wrong)
			{
				tally.Add("DIFFERENT oracle: a cell of the memo against the set of ends");
				Example("oracle cell", seed, index, text, g, wrong);
			}

			tally.Add("cells held to the order-free oracle", memo.AllCells.Count());
		}

		// A limit on what is kept, somewhere between nothing and all of it: past it nothing more is remembered, and
		// every answer has to stay what it was.
		if (!guards)
		{
			var cap    = (long)((uint)HashCode.Combine(text, index, seed) % (uint)(armed.Kept + 2));
			var capped = Held(() => new Machine(g, text, armed: true, PlainLimit) { Cap = cap, CapWanted = (cap & 1) == 0 }.Parse());
			var found  = Held(() => new Machine(g, text, armed: true, PlainLimit) { Cap = cap, CapWanted = (cap & 1) == 0 }.Find());

			if (!capped.Gave && !found.Gave)
			{
				tally.Add("readings compared under a limit on what is kept");

				if (capped.Kept > cap + 1 || found.Kept > cap + 1)
				{
					tally.Add("DIFFERENT limit: more was kept than the limit allows");
					Example("limit kept", seed, index, text, g, $"limit {cap}, kept {capped.Kept} (parse) and {found.Kept} (search)");
				}

				if (capped.Answer != plain.Answer || !plainFind.Gave && found.Answer != plainFind.Answer)
				{
					tally.Add("DIFFERENT limit: the memo under a limit against the plain machine");
					Example("limit", seed, index, text, g, $"limit {cap}", "plain:  " + plain.Answer, "capped: " + capped.Answer, "find plain:  " + plainFind.Answer, "find capped: " + found.Answer);
				}
			}
			else
			{
				tally.Add("readings under a limit on what is kept that passed the step limit");
			}
		}

		if (real.ParseMethods == null && real.ParseEngine == null || real.Rewritten)
			return;

		if (plain.Steps > RealSteps)
		{
			tally.Add("readings not put to the generator's parser (the plain machine over 1.5 M steps)");

			return;
		}

		string? methods = null, engine = null;

		foreach (var byEngine in new[] { false, true })
		{
			var parse = byEngine ? real.ParseEngine : real.ParseMethods;
			var find  = byEngine ? real.FindEngine : real.FindMethods;
			var name  = byEngine ? "engine" : "methods";

			if (parse == null)
				continue;

			Volatile.Write(ref _since, Stopwatch.GetTimestamp());
			_doing = string.Create(CultureInfo.InvariantCulture, $"{index}|{turn}|{name}|seed {seed}|'{text}'|{C0Text.Show(g)}");

			var said   = parse(text);
			var answer = new RealAnswer(said, false, text.Length);

			_doing = null;

			if (byEngine)
				engine = said;
			else
				methods = said;

			tally.Add("readings compared with the generator's parser");
			tally.Add("readings compared with the generator's parser, " + name);

			var kind =
				answer.Threw != null ? "threw" :
				answer.Accepted != plain.Accepted ? "verdict" :
				answer.Accepted && !_inline && answer.Derivation != plain.Derivation ? "derivation" :
				null;

			if (kind != null)
			{
				tally.Add($"DIFFERENT generator's parser ({name}) against the model: {kind}");
				Example($"generator's parser ({name}): {kind}", seed, index, text, g, "plain model: " + plain.Answer, name + ": " + said);
			}
			else if (!answer.Accepted)
			{
				tally.Add("refusals compared with the generator's parser");

				// Where nothing was recorded (every refusal was a look's), the generator's parser says the place it began at.
				if (answer.Position != Math.Max(0, plain.Furthest))
				{
					tally.Add($"refusals whose furthest place differs from the model's ({name})");
					Example($"refusal place ({name})", seed, index, text, g, "plain model: " + plain.Answer, name + ": " + said);
				}
				else if (answer.Outcome == "Starved" != plain.Starved)
				{
					// The place is the same and the outcome is not: the mark of input that ran out.
					tally.Add($"refusals at the model's place whose outcome differs from the model's ({name})");
					Example($"refusal outcome ({name})", seed, index, text, g, "plain model: " + plain.Answer, name + ": " + said);
				}
				else
				{
					tally.Add($"refusals with the model's place and outcome ({name})");
				}
			}

			if (find == null || plainFind.Gave || plainFind.Steps > RealSteps)
				continue;

			Volatile.Write(ref _since, Stopwatch.GetTimestamp());
			_doing = string.Create(CultureInfo.InvariantCulture, $"{index}|{turn}|{name} find|seed {seed}|'{text}'|{C0Text.Show(g)}");

			var foundSaid = find(text);
			var found     = new RealAnswer(foundSaid, true, text.Length);

			_doing = null;

			tally.Add("searches compared with the generator's parser");

			var findKind =
				found.Threw != null ? "threw" :
				found.Accepted != plainFind.Accepted ? "verdict" :
				found.Accepted && (found.Start != plainFind.Start || found.End != plainFind.End) ? "place" :
				found.Accepted && !_inline && found.Derivation != plainFind.Derivation ? "derivation" :
				null;

			if (findKind != null)
			{
				tally.Add($"DIFFERENT generator's search ({name}) against the model: {findKind}");
				Example($"generator's search ({name}): {findKind}", seed, index, text, g, "plain model find: " + plainFind.Answer, name + " find: " + foundSaid);
			}
		}

		if (methods != null && engine != null && methods != engine)
		{
			tally.Add("readings the generator's two renderings answer differently (message included)");
			Example("the generator's renderings differ", seed, index, text, g, "methods: " + methods, "engine:  " + engine);

			// The place and the outcome are promised alike however the parser reads; the wording is not.
			var one = new RealAnswer(methods, false, text.Length);
			var two = new RealAnswer(engine, false, text.Length);

			if (!one.Accepted && !two.Accepted && one.Threw == null && two.Threw == null && (one.Position != two.Position || one.Outcome != two.Outcome))
			{
				tally.Add(one.Position != two.Position ? "refusals the generator's two renderings place differently" : "refusals the generator's two renderings give different outcomes at one place");
				Example(one.Position != two.Position ? "renderings: place" : "renderings: outcome", seed, index, text, g, "methods: " + methods, "engine:  " + engine);
			}
		}

		// The fourth subject, the engine with the memo: everything it answers, the message included, against the
		// engine without it.
		if (engine != null && real.ParseFourth != null)
		{
			Volatile.Write(ref _since, Stopwatch.GetTimestamp());
			_doing = string.Create(CultureInfo.InvariantCulture, $"{index}|{turn}|fourth|seed {seed}|'{text}'|{C0Text.Show(g)}");

			var fourth = real.ParseFourth(text);
			var search = real.FindFourth != null && real.FindEngine != null && !plainFind.Gave && plainFind.Steps <= RealSteps ? (real.FindEngine(text), real.FindFourth(text)) : ((string, string)?)null;

			_doing = null;

			tally.Add("readings compared with the fourth subject (the engine with the memo against the engine)");

			// What the memo did in the reading: "the same" of a memo that did nothing says nothing.
			var counts = new SortedDictionary<string, long>(StringComparer.Ordinal);

			tally.Add(C0Farm.Did(real.MemoFourth!(), counts) > 0 ? "memo of the fourth subject: readings it did something in" : "memo of the fourth subject: readings it did nothing in");

			foreach (var (name, count) in counts)
				tally.Add("memo of the fourth subject, " + name, count);

			if (fourth != engine && C0Farm.OnPurpose(engine, fourth) is { } rule)
			{
				tally.Add("fourth subject: a message the memo changes on purpose (" + rule + ")");
			}
			else if (fourth != engine)
			{
				tally.Add("DIFFERENT fourth subject against the engine: whole parse");
				Example("fourth subject", seed, index, text, g, "engine: " + engine, "fourth: " + fourth);
			}
			else if (search is var (without, with) && without != with)
			{
				tally.Add("DIFFERENT fourth subject against the engine: search");
				Example("fourth subject, search", seed, index, text, g, "engine find: " + without, "fourth find: " + with);
			}
		}
	}

	static bool Guards(Node node)
	{
		switch (node)
		{
			case Guarded:      return true;
			case Seq seq:      return seq.Items.Any(Guards);
			case Alt alt:      return alt.Alts.Any(Guards);
			case Rep rep:      return Guards(rep.Body);
			case Look look:    return Guards(look.Body);
			case Atomic group: return Guards(group.Body);
			default:           return false;
		}
	}

	/// <summary>A machine's answer, or one that differs from every other where a control made the machine lose a reading.</summary>
	static Outcome Held(Func<Outcome> read)
	{
		try
		{
			return read();
		}
		catch (InvalidOperationException) when (Machine.Broken.Length > 0)
		{
			return new Outcome { Derivation = "a served reading was not found again" };
		}
	}
}
