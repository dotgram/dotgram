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
				Rebuild   = false,
				DedupOnly = mode == "dedup",
			};

			var watch   = Stopwatch.StartNew();
			var outcome = find ? machine.Find() : machine.Parse();

			watch.Stop();

			var ratio = before > 0 ? ((double)outcome.Steps / before).ToString("0.00", CultureInfo.InvariantCulture) : "";

			Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name} {mode} n={n} len={text.Length} {(outcome.Gave ? "GAVE UP" : outcome.Accepted ? "ok" : "no")} steps={outcome.Steps} x{ratio} cells={outcome.Cells} ends={outcome.Ends} marks={outcome.Marks} ms={watch.ElapsedMilliseconds}"));

			if (outcome.Gave)
				break;

			before = outcome.Steps;
		}

		return 0;
	}

	// ── The differential ───────────────────────────────────────────────────────────────────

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
			return new Alt([.. Enumerable.Range(0, 2 + random.Next(2)).Select(_ => Random(random, depth - 1, rules, inRep))]);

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
		var rules = 2 + random.Next(3);

		for (var r = 0; r < rules; r++)
			g.Rule("R" + r.ToString(CultureInfo.InvariantCulture));

		for (var r = 0; r < rules; r++)
			g.Bodies[r] = Random(random, 3, rules, false);

		g.Root = 0;
		g.Finish();

		return g;
	}

	static string RandomInput(Random random)
	{
		var length = random.Next(11);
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

				if (reference.Gave)
				{
					skipped++;

					continue;
				}

				var plain = new Machine(g, text, armed: false, Limit * 50).Parse();
				var armed = new Machine(g, text, armed: true, Limit * 50).Parse();
				var dedup = new Machine(g, text, armed: true, Limit * 50) { DedupOnly = true }.Parse();

				var plainFind = new Machine(g, text, armed: false, Limit * 50).Find();
				var armedFind = new Machine(g, text, armed: true, Limit * 50).Find();

				compared++;
				served += armed.Ends;

				if (reference.Accepted)
					accepted++;

				var bad =
					reference.Answer != plain.Answer ? "reference/plain" :
					plain.Answer != armed.Answer ? "plain/armed" :
					plain.Answer != dedup.Answer ? "plain/dedup" :
					!plainFind.Gave && plainFind.Answer != armedFind.Answer ? "find plain/armed" :
					null;

				if (plain.Gave || armed.Gave || dedup.Gave)
				{
					skipped++;

					continue;
				}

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

		Console.WriteLine($"paths: served first {Machine.ServedFirst}, served next {Machine.ServedNext}, switched at a return {Machine.SwitchedAtReturn}, switched at the end {Machine.SwitchedAtEnd}, served then read on {Machine.ServedThenRead}, duplicates {Machine.Duplicates}, cut by a cell's mark {Machine.CutByCell}, cut by a place {Machine.CutByPlace}, completed {Machine.Completed}, cut by the count {Machine.CutByCount}, served readings read again {Machine.RereadCount}");
		Console.WriteLine($"differential seed {seed}: {grammars} grammars ({counted} with a counted rule), {compared} readings compared, {accepted} accepted, {skipped} skipped over the limit, {served} answers remembered, {different} DIFFERENT");

		return different == 0 ? 0 : 1;
	}
}
