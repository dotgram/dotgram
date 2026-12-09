using System.Diagnostics;
using System.Globalization;

namespace MemoModel;

/// <summary>The model's grammars, its differential over random grammars, and its ladders.</summary>
static class Driver
{
	const string Digits = "0123456789";

	sealed class Builder
	{
		public readonly Grammar G = new();

		public Node L(string text) { return new Lit(text); }
		public Node C(string chars, bool negate = false) { return new Cls(chars, negate); }
		public Node S(params Node[] items) { return new Seq(items); }
		public Node A(params Node[] alts) { return new Alt(alts); }
		public Node Opt(Node body) { return new Rep(body, 0, 1); }
		public Node Star(Node body) { return new Rep(body, 0, int.MaxValue); }
		public Node Plus(Node body) { return new Rep(body, 1, int.MaxValue); }
		public Node R(string name) { return new CallN(G.Rule(name)); }
		public Node Still() { return new Host(0); }
		public Node Ws() { return new Host(1); }
		public Node End() { return new Eof(); }

		public void Def(string name, Node body)
		{
			G.Bodies[G.Rule(name)] = body;
		}

		public Grammar Done(string root)
		{
			G.Root = G.Rule(root);
			G.Finish();

			return G;
		}
	}

	internal static (Grammar G, Func<int, string> Input, bool Find, string What) Named(string name)
	{
		var b = new Builder();

		switch (name)
		{
			// A choice reading a recursion in both alternatives, over characters.
			case "g9-refused":
			case "g9-accepted":
				b.Def("Start", b.S(b.R("C"), b.L(";")));
				b.Def("C", b.A(b.S(b.Opt(b.L("b")), b.R("A")), b.R("A")));
				b.Def("A", b.A(b.L("a"), b.S(b.L("h"), b.R("C"))));

				return (b.Done("Start"), n => new string('h', n) + (name == "g9-refused" ? "ax" : "a;"), false, "C = 'b'? & A | A; A = 'a' | 'h' & C");

			// The same with tails that differ: the second alternative has to be offered every reading of the prefix.
			case "g9-tails":
				b.Def("Start", b.S(b.R("C"), b.End()));
				b.Def("C", b.A(b.S(b.R("A"), b.L("x")), b.S(b.R("A"), b.L("y"))));
				b.Def("A", b.A(b.L("a"), b.S(b.L("("), b.R("C"), b.L(")"))));

				return (b.Done("Start"), n => new string('(', n) + "ay" + string.Concat(Enumerable.Repeat(")y", n)) + "!", false, "C = A & 'x' | A & 'y'; A = 'a' | '(' & C & ')'");

			// A repetition that reads a run two ways, inside one rule.
			case "g10":
				b.Def("Start", b.S(b.Plus(b.A(b.L("a"), b.L("aa"))), b.L("b")));

				return (b.Done("Start"), n => new string('a', n) + "c", false, "Start = ('a' | 'aa')+ & 'b'");

			// The same across a rule's boundary: every reading of Xs ends alike, and what refuses is in the caller.
			case "g10x":
				b.Def("Start", b.S(b.R("Xs"), b.L("b")));
				b.Def("Xs", b.Plus(b.A(b.L("a"), b.L("aa"))));

				return (b.Done("Start"), n => new string('a', n) + "c", false, "Start = Xs & 'b'; Xs = ('a' | 'aa')+");

			// (X+)* : a run cut every way.
			case "g10s":
				b.Def("Start", b.S(b.Star(b.Plus(b.L("a"))), b.L("b")));

				return (b.Done("Start"), n => new string('a', n) + "c", false, "Start = ('a'+)* & 'b'");

			// A rule that comes back to itself where it stands, twice in one alternative.
			case "r1":
				b.Def("Start", b.S(b.R("A"), b.End()));
				b.Def("A", b.A(b.S(b.Opt(b.S(b.Still(), b.R("A"))), b.Still(), b.R("A")), b.S(b.L("b"), b.R("A"))));

				return (b.Done("Start"), n => new string('b', n), false, "A = (@Still & A)? & @Still & A | 'b' & A");

			// A rule that comes back to itself where it stands, and reads a sum two ways.
			case "e8b":
				b.Def("Start", b.S(b.R("E"), b.End()));
				b.Def("E", b.A(b.L("a"), b.S(b.Still(), b.R("E"), b.L("+"), b.R("E"))));

				return (b.Done("Start"), n => "a" + string.Concat(Enumerable.Repeat("+a", n)) + "!", false, "E = 'a' | @Still & E & '+' & E");

			// A counted chain whose operand holds the expression again (the closed nest then refused).
			case "nest-x":
			case "nest-open":
				b.Def("Start", b.S(b.R("G"), b.End()));
				b.Def("G", b.A(b.S(b.Ws(), b.R("G"), b.L("+"), b.R("D")), b.R("D")));
				b.Def("D", b.A(b.Plus(b.C(Digits)), b.S(b.L("("), b.R("G"), b.L(")"))));

				return (b.Done("Start"), n => name == "nest-x" ? new string('(', n) + "1" + new string(')', n) + "x" : new string('(', n) + "1", false, "G = @Ws & G & '+' & D | D; D = digits | '(' & G & ')'");

			// The same chain on what it is for: a sum, accepted and refused.
			case "chain-ok":
			case "chain-bad":
				b.Def("Start", b.S(b.R("G"), b.End()));
				b.Def("G", b.A(b.S(b.Ws(), b.R("G"), b.L("+"), b.R("D")), b.R("D")));
				b.Def("D", b.A(b.Plus(b.C(Digits)), b.S(b.L("("), b.R("G"), b.L(")"))));

				return (b.Done("Start"), n => "1" + string.Concat(Enumerable.Repeat("+1", n)) + (name == "chain-ok" ? "" : "!"), false, "G = @Ws & G & '+' & D | D on a sum");

			// Three searches a regular-expression engine with a table of visited places reads in linear time.
			case "trim":
				b.Def("T", b.S(b.Plus(b.L(" ")), b.End()));

				return (b.Done("T"), n => "x" + new string(' ', n) + "x", true, @"find: ' '+ & eof   (\s+$)");

			case "num":
				b.Def("T", b.S(b.Plus(b.C(Digits)), b.L("-"), b.Plus(b.C(Digits)), b.L("x")));

				return (b.Done("T"), n => string.Concat(Enumerable.Repeat("12-", n)), true, @"find: (\d+)-(\d+)x");

			case "num-run":
				b.Def("T", b.S(b.Plus(b.C(Digits)), b.L("-"), b.Plus(b.C(Digits)), b.L("x")));

				return (b.Done("T"), n => new string('1', n) + "-" + new string('2', n), true, @"find: (\d+)-(\d+)x over two long runs");

			case "word":
				b.Def("T", b.S(b.Plus(b.C("ab")), b.L(" "), b.Plus(b.C("ab")), b.L("x")));

				return (b.Done("T"), n => string.Concat(Enumerable.Repeat("ab ", n)), true, @"find: (\w+) (\w+)x");

			// The same search with the runs in rules of their own.
			case "word-rules":
				b.Def("T", b.S(b.R("W"), b.L(" "), b.R("W"), b.L("x")));
				b.Def("W", b.Plus(b.C("ab")));

				return (b.Done("T"), n => string.Concat(Enumerable.Repeat("ab ", n)), true, @"find: W & ' ' & W & 'x'; W = [ab]+");

			// An accepted input whose derivation holds a served call that is not the rule's first reading.
			// Start = Xs & 'c' | Xs & M & eof; Xs = ('a' | 'aa')+; M = 'a' & M & 'b' | 'ab'. Input a^(n) a^(n) b^(n).
			case "rebuild":
				b.Def("Start", b.A(b.S(b.R("Xs"), b.L("c")), b.S(b.R("Xs"), b.R("M"), b.End())));
				b.Def("Xs", b.Plus(b.A(b.L("a"), b.L("aa"))));
				b.Def("M", b.A(b.S(b.L("a"), b.R("M"), b.L("b")), b.L("ab")));

				return (b.Done("Start"), n => new string('a', n) + new string('a', n) + new string('b', n), false, "Start = Xs & 'c' | Xs & M & eof; Xs = ('a' | 'aa')+; M = 'a' & M & 'b' | 'ab'");

			// The same with the run across two calls: the served call is a rule of rules.
			case "rebuild2":
				b.Def("Start", b.A(b.S(b.R("P"), b.L("c")), b.S(b.R("P"), b.R("M"), b.End())));
				b.Def("P", b.S(b.R("X"), b.Opt(b.R("P"))));
				b.Def("X", b.A(b.L("a"), b.L("aa")));
				b.Def("M", b.A(b.S(b.L("a"), b.R("M"), b.L("b")), b.L("ab")));

				return (b.Done("Start"), n => new string('a', n) + new string('a', n) + new string('b', n), false, "Start = P & 'c' | P & M & eof; P = X & P?; X = 'a' | 'aa'; M = 'a' & M & 'b' | 'ab'");

			// A served call read again, whose rule comes to one place with two counts of a counted repetition: the first
			// cannot leave the repetition there and the second can. Start = X & 'c' | X & 'aab'; X = ('aa' | 'a'){2,}.
			case "wanted-count":
				b.Def("Start", b.A(b.S(b.R("X"), b.L("c")), b.S(b.R("X"), b.L("aab"))));
				b.Def("X", new Rep(b.A(b.L("aa"), b.L("a")), 2, int.MaxValue));

				return (b.Done("Start"), n => new string('a', 2 * n + 2) + "b", false, "Start = X & 'c' | X & 'aab'; X = ('aa' | 'a'){2,}");

			// Two served calls of one rule read again in one reading, to different ends: what the first search found
			// to lead nowhere leads to the end of the second. Start = X & X & 'c' | X & X & 'b'; X = 'a'+.
			case "wanted-two":
				b.Def("Start", b.A(b.S(b.R("X"), b.R("X"), b.L("c")), b.S(b.R("X"), b.R("X"), b.L("b"))));
				b.Def("X", b.Plus(b.L("a")));

				return (b.Done("Start"), n => new string('a', n + 2) + "b", false, "Start = X & X & 'c' | X & X & 'b'; X = 'a'+");

			default:
				throw new ArgumentException($"no model grammar '{name}'");
		}
	}

	internal static int Ladder(string name, int[] sizes, string mode)
	{
		var (g, input, find, what) = Named(name);

		Console.WriteLine($"# {name}: {what}");
		Console.Write(g.Show());

		long before = 0;

		foreach (var n in sizes)
		{
			var text    = input(n);
			var machine = new Machine(g, text, armed: mode != "plain", limit: long.Parse(Environment.GetEnvironmentVariable("MODEL_LIMIT") ?? "400000000", CultureInfo.InvariantCulture))
			{
				Rebuild   = Environment.GetEnvironmentVariable("MODEL_REBUILD") is "1" or "plain",
				DedupOnly = mode == "dedup",
			};

			var watch   = Stopwatch.StartNew();
			var outcome = find ? machine.Find() : machine.Parse();

			watch.Stop();

			var ratio = before > 0 ? ((double)outcome.Steps / before).ToString("0.00", CultureInfo.InvariantCulture) : "";

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name} {mode} n={n} len={text.Length} {(outcome.Gave ? "GAVE UP" : outcome.Accepted ? "ok" : "no")} steps={outcome.Steps} x{ratio} cells={outcome.Cells} ends={outcome.Ends} marks={outcome.Marks} ms={watch.ElapsedMilliseconds}"));

			// MODEL_CHECK=1: the answer, derivation included, held to the reference and to the plain machine where they end.
			if (Environment.GetEnvironmentVariable("MODEL_CHECK") == "1" && !find && !outcome.Gave)
			{
				var reference = new Reference(g, text, 20_000_000).Parse();
				var plain     = new Machine(g, text, armed: false, 20_000_000).Parse();

				Console.WriteLine($"  held to the reference: {(reference.Gave ? "over its limit" : reference.Answer == outcome.Answer ? "same" : "DIFFERENT")}; to the plain machine: {(plain.Gave ? "over its limit" : plain.Answer == outcome.Answer ? "same" : "DIFFERENT")}");
			}

			if (outcome.Gave)
				break;

			before = outcome.Steps;
		}

		return 0;
	}

	// ── The differential ───────────────────────────────────────────────────────────────────

	/// <summary>How many choices in a hundred begin every alternative with a call of one rule (MODEL_SHARE).</summary>
	static readonly int Share = int.Parse(Environment.GetEnvironmentVariable("MODEL_SHARE") ?? "0", CultureInfo.InvariantCulture);

	static Node Random(Random random, int depth, int rules, bool inRep)
	{
		var roll = random.Next(100);

		if (depth <= 0 || roll < 22)
		{
			switch (random.Next(12))
			{
				case 0: case 1: case 2: return new Lit("a");
				case 3: case 4:         return new Lit("b");
				case 5:                 return new Lit("ab");
				case 6:                 return new Lit("aa");
				case 7:                 return new Cls("ab", false);
				case 8:                 return new Cls("a", random.Next(3) == 0);
				case 9:                 return new CallN(random.Next(rules));
				case 10:                return random.Next(4) == 0 ? new Eof() : new CallN(random.Next(rules));
				default:                return random.Next(3) == 0 ? new Host(random.Next(2)) : new Lit("a");
			}
		}

		if (roll < 45)
			return new Seq([.. Enumerable.Range(0, 2 + random.Next(2)).Select(_ => Random(random, depth - 1, rules, inRep))]);

		if (roll < 65)
		{
			// Biased (MODEL_SHARE percent of the choices): every alternative begins with a call of the same rule, so
			// that a later alternative is served what an earlier one read. Nothing is drawn for it where it is off.
			if (Share > 0 && random.Next(100) < Share)
			{
				var shared = random.Next(rules);

				return new Alt([.. Enumerable.Range(0, 2 + random.Next(2)).Select(_ => (Node)new Seq([new CallN(shared), Random(random, depth - 1, rules, inRep)]))]);
			}

			return new Alt([.. Enumerable.Range(0, 2 + random.Next(2)).Select(_ => Random(random, depth - 1, rules, inRep))]);
		}

		if (roll < 82)
		{
			var body = Random(random, depth - 1, rules, true);

			switch (random.Next(6))
			{
				case 0:  return new Rep(body, 0, 1);
				case 1:  return new Rep(body, 0, int.MaxValue);
				case 2:  return new Rep(body, 1, int.MaxValue);
				case 3:  return new Rep(body, 1, 2);
				case 4:  return new Rep(body, 2, int.MaxValue);
				default: return new Rep(body, 0, 2);
			}
		}

		if (roll < 90)
			return new CallN(random.Next(rules));

		if (roll < 95)
			return new Look(Random(random, depth - 1, rules, inRep), random.Next(2) == 0);

		return new Atomic(Random(random, depth - 1, rules, inRep));
	}

	static Grammar RandomGrammar(Random random)
	{
		var g     = new Grammar();
		var rules = 2 + random.Next(int.Parse(Environment.GetEnvironmentVariable("MODEL_RULES") ?? "3", CultureInfo.InvariantCulture));

		for (var r = 0; r < rules; r++)
			g.Rule("R" + r.ToString(CultureInfo.InvariantCulture));

		for (var r = 0; r < rules; r++)
			g.Bodies[r] = Random(random, int.Parse(Environment.GetEnvironmentVariable("MODEL_DEPTH") ?? "3", CultureInfo.InvariantCulture), rules, false);

		g.Root = 0;
		g.Finish();

		return g;
	}

	static string RandomInput(Random random)
	{
		var length = random.Next(int.Parse(Environment.GetEnvironmentVariable("MODEL_MAXLEN") ?? "10", CultureInfo.InvariantCulture) + 1);
		var chars  = new char[length];

		for (var at = 0; at < length; at++)
			chars[at] = random.Next(10) switch { < 6 => 'a', < 9 => 'b', _ => ' ' };

		return new string(chars);
	}

	internal static int Differential(int grammars, int seed, int inputs)
	{
		var random    = new Random(seed);
		var compared  = 0;
		var skipped   = 0;
		var accepted  = 0;
		var different = 0;
		var counted   = 0;
		var served    = 0L;
		var beyond    = 0;
		var armedOver = 0;
		var dedupOver = 0;
		var again     = 0L;
		var recognise = 0L;
		var plainly   = 0L;
		var plainOver = 0;
		var worst     = 0.0;
		var worstWhat = "";
		const long Limit = 300_000;

		for (var one = 0; one < grammars; one++)
		{
			var g = RandomGrammar(random);

			if (g.Counted.Any(static c => c))
				counted++;

			for (var turn = 0; turn < inputs; turn++)
			{
				var text      = RandomInput(random);
				var reference = new Reference(g, text, Limit).Parse();

				var plain = new Machine(g, text, armed: false, Limit * 50).Parse();

				// Past the reference's limit the plain machine is the reference: it runs fifty times as far.
				var past = reference.Gave;

				if (past)
				{
					if (plain.Gave)
					{
						skipped++;

						continue;
					}

					reference = plain;
				}

				// A control that breaks an ingredient can lose a served reading: that is a different answer, not a crash.
				var armed = Held(() => new Machine(g, text, armed: true, Limit * 50).Parse());
				var dedup = Held(() => new Machine(g, text, armed: true, Limit * 50) { DedupOnly = true }.Parse());

				var plainFind = new Machine(g, text, armed: false, Limit * 50).Find();
				var armedFind = Held(() => new Machine(g, text, armed: true, Limit * 50).Find());

				// The plain machine past its own limit where the reference was not: nothing to hold the others to.
				if (plain.Gave)
				{
					skipped++;

					continue;
				}

				// The machine with the memo past the limit where the plain one was not: a reading the memo makes worse.
				if (armed.Gave)
				{
					armedOver++;

					if (armedOver <= 3)
					{
						Console.WriteLine($"OVER THE LIMIT WITH THE MEMO grammar {one} input '{text}' (plain: {plain.Steps} steps):");
						Console.Write(g.Show());
					}

					continue;
				}

				// The control without marks is exponential by design: past the limit it is left out, not the reading.
				if (dedup.Gave)
					dedupOver++;

				compared++;
				served += armed.Ends;

				if (past)
					beyond++;

				if (reference.Accepted)
					accepted++;

				// What reading the served calls again costs: the same reading with the memo and no derivation, and
				// the derivation read again plainly, as a search with no memo.
				if (armed.Accepted)
				{
					var bare  = Held(() => new Machine(g, text, armed: true, Limit * 50) { Rebuild = false }.Parse());
					var plaid = Held(() => new Machine(g, text, armed: true, Limit * 50) { RebuildPlain = true }.Parse());

					recognise += bare.Steps;
					again     += armed.Steps - bare.Steps;

					if (plaid.Gave)
						plainOver++;
					else
						plainly += plaid.Steps - bare.Steps;

					var ratio = (double)armed.Steps / Math.Max(1, bare.Steps);

					if (ratio > worst)
					{
						worst     = ratio;
						worstWhat = string.Create(CultureInfo.InvariantCulture, $"grammar {one} input '{text}': {bare.Steps} steps to recognise, {armed.Steps} with the served calls read again, {(plaid.Gave ? "over the limit" : plaid.Steps.ToString(CultureInfo.InvariantCulture))} read again plainly");
					}
				}

				var bad =
					reference.Answer != plain.Answer ? "reference/plain" :
					plain.Answer != armed.Answer ? "plain/armed" :
					!dedup.Gave && plain.Answer != dedup.Answer ? "plain/dedup" :
					!plainFind.Gave && plainFind.Answer != armedFind.Answer ? "find plain/armed" :
					null;

				if (bad == null)
					continue;

				different++;

				if (different <= 6)
				{
					Console.WriteLine($"DIFFERENT ({bad}) grammar {one} input '{text}':");
					Console.Write(g.Show());
					Console.WriteLine("  reference: " + reference.Answer);
					Console.WriteLine("  plain:     " + plain.Answer);
					Console.WriteLine("  armed:     " + armed.Answer);
					Console.WriteLine("  dedup:     " + dedup.Answer);
					Console.WriteLine("  find plain: " + plainFind.Answer);
					Console.WriteLine("  find armed: " + armedFind.Answer);
				}
			}
		}

		Console.WriteLine($"paths: served first {Machine.ServedFirst}, served next {Machine.ServedNext}, switched at a return {Machine.SwitchedAtReturn}, switched at the end {Machine.SwitchedAtEnd}, served then read on {Machine.ServedThenRead}, duplicates {Machine.Duplicates}, cut by a cell's mark {Machine.CutByCell}, cut by a place {Machine.CutByPlace}, completed {Machine.Completed}, cut by the count {Machine.CutByCount}, served readings read again {Machine.RereadCount}, cut while reading again {Machine.CutByWanted}");
		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"reading again: {recognise} steps to recognise the accepted readings, {again} more with their served calls read again within bounds, {plainly} more with them read again plainly ({plainOver} of those over the limit); the worst within bounds x{worst:0.00}: {worstWhat}"));
		Console.WriteLine($"differential seed {seed}: {grammars} grammars ({counted} with a counted rule), {compared} readings compared ({beyond} of them past the reference's limit, held to the plain machine), {accepted} accepted, {skipped} not compared (the plain machine over its limit), {armedOver} over the limit with the memo only, {dedupOver} compared without the control that has no marks (over its limit), {served} answers remembered, {different} DIFFERENT");

		return different == 0 && armedOver == 0 ? 0 : 1;
	}

	/// <summary>
	/// What reading the served calls again costs on inputs long enough to show a degree: an accepted input of a random
	/// grammar with one or two of its characters repeated 8 and 32 times, both read with the memo, with and without
	/// the derivation; the growth of the steps from the one to the other, and the plain machine's answer where it ends.
	/// </summary>
	internal static int Pump(int grammars, int seed, int inputs)
	{
		var random    = new Random(seed);
		var pairs     = 0;
		var over      = 0;
		var overBare  = 0;
		var held      = 0;
		var different = 0;
		var bins      = new int[7];
		var worst     = 0.0;
		var worstWhat = "";
		var share     = 0.0;
		var shareWhat = "";
		const long Limit = 20_000_000;

		for (var one = 0; one < grammars; one++)
		{
			var g    = RandomGrammar(random);
			var seen = new HashSet<string>(StringComparer.Ordinal);

			for (var turn = 0; turn < inputs; turn++)
			{
				var text = RandomInput(random);

				if (text.Length == 0)
					continue;

				var at    = random.Next(text.Length);
				var width = 1 + random.Next(Math.Min(2, text.Length - at));

				if (!new Machine(g, text, armed: true, 300_000) { Rebuild = false }.Parse().Accepted)
					continue;

				// One case looked at closely (MODEL_PUMP_ONE=grammar,turn): its grammar and a ladder of repeats.
				if (Environment.GetEnvironmentVariable("MODEL_PUMP_ONE") == string.Create(CultureInfo.InvariantCulture, $"{one},{turn}"))
				{
					Console.WriteLine($"grammar {one} turn {turn} seed {seed}, '{text}' with {width} at {at} repeated:");
					Console.Write(g.Show());

					foreach (var times in new[] { 2, 4, 8, 16, 32, 64, 128 })
					{
						var pumped = Pumped(text, at, width, times);
						var bare   = new Machine(g, pumped, armed: true, Limit * 20) { Rebuild = false }.Parse();
						var read   = bare.Gave ? bare : new Machine(g, pumped, armed: true, Limit * 20).Parse();
						var unarmed = new Machine(g, pumped, armed: false, Limit).Parse();

						Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  repeated {times}: {pumped.Length} characters, {(bare.Gave ? "over the limit" : bare.Accepted ? "ok" : "no")}, {bare.Steps} steps to recognise, {(read.Gave ? "over the limit" : read.Steps.ToString(CultureInfo.InvariantCulture))} with the derivation, {(unarmed.Gave ? "over the limit" : unarmed.Steps.ToString(CultureInfo.InvariantCulture))} plain, cells {bare.Cells} ends {bare.Ends} marks {bare.Marks}"));

						if (bare.Gave)
							break;
					}

					return 0;
				}

				var small = Pumped(text, at, width, 8);
				var large = Pumped(text, at, width, 32);

				if (!seen.Add(small))
					continue;

				var bareSmall = new Machine(g, small, armed: true, Limit) { Rebuild = false }.Parse();
				var bareLarge = new Machine(g, large, armed: true, Limit) { Rebuild = false }.Parse();

				if (bareSmall.Gave || bareLarge.Gave)
				{
					overBare++;

					if (overBare <= 12)
						Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"over the limit recognising: grammar {one} turn {turn}, '{text}' with {width} at {at} repeated: {small.Length} characters {(bareSmall.Gave ? "over" : bareSmall.Steps.ToString(CultureInfo.InvariantCulture))}, {large.Length} characters over"));

					continue;
				}

				if (!bareSmall.Accepted || !bareLarge.Accepted)
					continue;

				var readSmall = new Machine(g, small, armed: true, Limit).Parse();
				var readLarge = new Machine(g, large, armed: true, Limit).Parse();

				if (readSmall.Gave || readLarge.Gave)
				{
					over++;

					if (over <= 3)
					{
						Console.WriteLine($"OVER THE LIMIT READING AGAIN grammar {one} input '{large}' ({bareLarge.Steps} steps to recognise):");
						Console.Write(g.Show());
					}

					continue;
				}

				pairs++;

				// The degree the steps grow with between the two lengths, the derivation included.
				var degree = Math.Log((double)readLarge.Steps / readSmall.Steps) / Math.Log((double)large.Length / small.Length);

				bins[degree < 1.25 ? 0 : degree < 1.75 ? 1 : degree < 2.25 ? 2 : degree < 2.75 ? 3 : degree < 3.25 ? 4 : degree < 4.25 ? 5 : 6]++;

				if (degree > worst)
				{
					worst     = degree;
					worstWhat = string.Create(CultureInfo.InvariantCulture, $"grammar {one} turn {turn} seed {seed}, '{text}' with {width} at {at} repeated: {small.Length} characters {bareSmall.Steps} steps to recognise and {readSmall.Steps} with the derivation, {large.Length} characters {bareLarge.Steps} and {readLarge.Steps}");
				}

				// How much the reading-again adds to the recognition, at the larger length.
				var added = (double)(readLarge.Steps - bareLarge.Steps) / bareLarge.Steps;

				if (added > share)
				{
					share     = added;
					shareWhat = string.Create(CultureInfo.InvariantCulture, $"grammar {one} turn {turn} seed {seed}, '{text}' with {width} at {at} repeated: {large.Length} characters, {bareLarge.Steps} steps to recognise and {readLarge.Steps} with the derivation");
				}

				// The plain machine where it ends: the same answer, derivation included.
				var plain = new Machine(g, large, armed: false, Limit).Parse();

				if (plain.Gave)
					continue;

				held++;

				if (plain.Answer == readLarge.Answer)
					continue;

				different++;

				if (different <= 3)
				{
					Console.WriteLine($"DIFFERENT grammar {one} input '{large}':");
					Console.Write(g.Show());
					Console.WriteLine("  plain: " + plain.Answer);
					Console.WriteLine("  armed: " + readLarge.Answer);
				}
			}
		}

		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"steepest x^{worst:0.00}: {worstWhat}"));
		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"reading again adds most +{share * 100:0}%: {shareWhat}"));
		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"pump seed {seed}: {grammars} grammars, {pairs} accepted inputs at two lengths (a part repeated 8 and 32 times), degree of the steps with the derivation: under 1.25: {bins[0]}, to 1.75: {bins[1]}, to 2.25: {bins[2]}, to 2.75: {bins[3]}, to 3.25: {bins[4]}, to 4.25: {bins[5]}, above: {bins[6]}; {over} over the limit reading again, {overBare} over the limit recognising; {held} of the longer held to the plain machine, {different} DIFFERENT"));

		return different == 0 && over == 0 ? 0 : 1;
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

	static string Pumped(string text, int at, int width, int times)
	{
		return text[..at] + string.Concat(Enumerable.Repeat(text.Substring(at, width), times)) + text[(at + width)..];
	}
}
