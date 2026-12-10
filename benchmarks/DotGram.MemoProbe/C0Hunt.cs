using System.Globalization;

namespace MemoModel;

/// <summary>
/// A search for the grammar and the input on which one ingredient of the memo, left out, gives another answer,
/// and the least such grammar: that is how a family for an ingredient is found rather than thought up.
/// </summary>
static partial class C0Gate
{
	const long HuntLimit = 2_000_000;

	/// <summary>The answers of the plain machine and of the machine with the memo, whole parse and search: null where the plain machine does not end.</summary>
	static (string Plain, string Armed)? Answers(Grammar g, string text, string control, bool find, long more = 1)
	{
		Machine.Broken = "";

		var plain = find ? new Machine(g, text, armed: false, HuntLimit).Find() : new Machine(g, text, armed: false, HuntLimit).Parse();

		if (plain.Gave)
			return null;

		// A guard that reads what a call read: the memo shows it the first reading of each end, which is another
		// sentence than every reading. There the memo is held to the reference of its own sentence, whole parses only.
		if (g.Bodies.Any(Guards))
		{
			if (find)
				return null;

			plain = new Reference(g, text, RefLimit) { FirstOfEachEnd = true }.Parse();

			if (plain.Gave)
				return null;
		}

		Machine.Broken = control;

		Outcome armed;

		try
		{
			armed = find ? new Machine(g, text, armed: true, HuntLimit * more).Find() : new Machine(g, text, armed: true, HuntLimit * more).Parse();
		}
		catch (InvalidOperationException)
		{
			armed = new Outcome { Derivation = "a served reading was not found again" };
		}
		catch (ArgumentOutOfRangeException)
		{
			// A control can leave the machine's own stack of ways in a state the design never has.
			armed = new Outcome { Derivation = "the machine with the control lost its ways" };
		}
		finally
		{
			Machine.Broken = "";
		}

		return (plain.Answer, armed.Gave ? "over the limit" : armed.Answer);
	}

	/// <summary>Whether the design answers as the plain machine does and the control does not: 1 on a whole parse, 2 on a search, 0 where neither.</summary>
	static int Tells(Grammar g, string text, string control)
	{
		foreach (var find in new[] { false, true })
		{
			if (Answers(g, text, "", find) is not var (plain, design) || plain != design)
				return 0;

			if (Answers(g, text, control, find) is var (_, broken) && broken != plain && broken != "over the limit")
				return find ? 2 : 1;
		}

		return 0;
	}

	static Grammar Built(IReadOnlyList<string> names, IReadOnlyList<Node> bodies)
	{
		var g = new Grammar();

		foreach (var name in names)
			g.Rule(name);

		for (var r = 0; r < bodies.Count; r++)
			g.Bodies[r] = C0Lift.Copy(bodies[r]);

		g.Root = 0;
		g.Finish();

		return g;
	}

	/// <summary>Every node one step simpler: a part taken away, or a part in the place of the whole.</summary>
	static IEnumerable<Node> Simpler(Node node)
	{
		switch (node)
		{
			case Seq seq:
				for (var i = 0; i < seq.Items.Length; i++)
				{
					var without = seq.Items.Where((_, at) => at != i).ToArray();

					yield return without.Length == 1 ? without[0] : new Seq(without);
				}

				for (var i = 0; i < seq.Items.Length; i++)
					foreach (var one in Simpler(seq.Items[i]))
						yield return new Seq([.. seq.Items.Select((item, at) => at == i ? one : item)]);

				break;

			case Alt alt:
				for (var i = 0; i < alt.Alts.Length; i++)
				{
					var without = alt.Alts.Where((_, at) => at != i).ToArray();

					yield return without.Length == 1 ? without[0] : new Alt(without);
				}

				for (var i = 0; i < alt.Alts.Length; i++)
					foreach (var one in Simpler(alt.Alts[i]))
						yield return new Alt([.. alt.Alts.Select((item, at) => at == i ? one : item)]);

				break;

			case Rep rep:
				yield return rep.Body;

				if (rep.Min > 1)
					yield return new Rep(rep.Body, rep.Min - 1, rep.Max);

				if (rep.Max != int.MaxValue && rep.Max > 1 && rep.Max > rep.Min)
					yield return new Rep(rep.Body, rep.Min, rep.Max - 1);

				if (rep.Max != int.MaxValue && rep.Max > 1)
					yield return new Rep(rep.Body, rep.Min, int.MaxValue);

				foreach (var one in Simpler(rep.Body))
					yield return new Rep(one, rep.Min, rep.Max);

				break;

			case Look look:
				yield return look.Body;

				foreach (var one in Simpler(look.Body))
					yield return new Look(one, look.Positive);

				break;

			case Atomic group:
				yield return group.Body;

				foreach (var one in Simpler(group.Body))
					yield return new Atomic(one);

				break;

			case Lit lit:
				if (lit.Text.Length > 1)
				{
					yield return new Lit(lit.Text[..1]);
					yield return new Lit(lit.Text[1..]);
				}

				break;

			case Cls cls:
				yield return new Lit("a");

				if (cls.Chars.Contains('b'))
					yield return new Lit("b");

				break;

			case CallN:
				yield return new Lit("a");
				yield return new Lit("b");

				break;
		}
	}

	/// <summary>The least grammar and input the property still holds of: parts taken away one at a time until none can be.</summary>
	static (Grammar G, string Text) Least(Grammar g, string text, Func<Grammar, string, bool> holds)
	{
		var names  = g.Names.ToList();
		var bodies = g.Bodies.Select(C0Lift.Copy).ToList();

		for (var changed = true; changed; )
		{
			changed = false;

			// A shorter input first: it makes every other step cheaper.
			for (var at = 0; at < text.Length; at++)
			{
				var shorter = text.Remove(at, 1);

				if (holds(Built(names, bodies), shorter))
				{
					text    = shorter;
					changed = true;
					at--;
				}
			}

			for (var r = 0; r < bodies.Count; r++)
			{
				foreach (var one in Simpler(bodies[r]))
				{
					var tried = bodies.ToList();

					tried[r] = one;

					if (!holds(Built(names, tried), text))
						continue;

					bodies  = tried;
					changed = true;

					break;
				}
			}

			// A rule nothing calls any more is taken away, its number with it.
			for (var r = bodies.Count - 1; r > 0; r--)
			{
				if (bodies.Where((_, at) => at != r).Any(body => Calls(body, r)) || Calls(bodies[r], r) && bodies.Count == 1)
					continue;

				var fewer = bodies.Where((_, at) => at != r).Select(body => Renumbered(body, r)).ToList();
				var named = names.Where((_, at) => at != r).ToList();

				if (!holds(Built(named, fewer), text))
					continue;

				bodies  = fewer;
				names   = named;
				changed = true;
			}
		}

		return (Built(names, bodies), text);
	}

	static bool Calls(Node node, int rule)
	{
		switch (node)
		{
			case CallN call:   return call.Rule == rule;
			case Guarded g:    return g.Call.Rule == rule;
			case Seq seq:      return seq.Items.Any(item => Calls(item, rule));
			case Alt alt:      return alt.Alts.Any(item => Calls(item, rule));
			case Rep rep:      return Calls(rep.Body, rule);
			case Look look:    return Calls(look.Body, rule);
			case Atomic group: return Calls(group.Body, rule);
			default:           return false;
		}
	}

	/// <summary>A body with the numbers of the rules after a removed one moved down.</summary>
	static Node Renumbered(Node node, int removed)
	{
		switch (node)
		{
			case CallN call:   return new CallN(call.Rule > removed ? call.Rule - 1 : call.Rule);
			case Guarded g:    return new Guarded(new CallN(g.Call.Rule > removed ? g.Call.Rule - 1 : g.Call.Rule), g.Kind);
			case Seq seq:      return new Seq([.. seq.Items.Select(item => Renumbered(item, removed))]);
			case Alt alt:      return new Alt([.. alt.Alts.Select(item => Renumbered(item, removed))]);
			case Rep rep:      return new Rep(Renumbered(rep.Body, removed), rep.Min, rep.Max);
			case Look look:    return new Look(Renumbered(look.Body, removed), look.Positive);
			case Atomic group: return new Atomic(Renumbered(group.Body, removed));
			default:           return C0Lift.Copy(node);
		}
	}

	// c0 hunt <control> <seed> <grammars> <inputs> <profile> [want] [filter]
	//     random grammars until the control answers otherwise than the design; each made least and printed
	static int Hunt(string[] args)
	{
		var control  = args[2];
		var seed     = int.Parse(args[3], CultureInfo.InvariantCulture);
		var grammars = int.Parse(args[4], CultureInfo.InvariantCulture);
		var inputs   = int.Parse(args[5], CultureInfo.InvariantCulture);
		var profile  = Profile.Named(args.Length > 6 ? args[6] : "plain");
		var want     = args.Length > 7 ? int.Parse(args[7], CultureInfo.InvariantCulture) : 3;
		var filter   = args.Length > 8 ? args[8] : "";
		var found    = 0;
		var readings = 0L;
		var told     = 0L;
		var seen     = new HashSet<string>(StringComparer.Ordinal);

		for (var index = 0; index < grammars && found < want; index++)
		{
			var random = C0Gen.Of(seed, index);
			var g      = C0Gen.Grammar(random, profile);

			if (filter == "marked" && !(g.Marked.Any(static marked => marked) && Enumerable.Range(0, g.Counted.Length).All(r => !g.Counted[r] || g.Marked[r])))
				continue;

			if (filter == "uncounted" && g.Counted.Any(static counted => counted))
				continue;

			for (var turn = 0; turn < inputs && found < want; turn++)
			{
				var text = C0Gen.Input(random, profile);

				readings++;

				var how = Tells(g, text, control);

				if (how == 0)
					continue;

				told++;

				var (least, input) = Least(g, text, (one, at) => Tells(one, at, control) != 0);
				var shown = C0Text.Show(least);

				if (!seen.Add(shown + "|" + input))
					continue;

				found++;
				how = Tells(least, input, control);

				Console.WriteLine($"{control}: seed {seed} grammar {index} input '{text}' ({(how == 2 ? "a search" : "a whole parse")}), made least:");
				Console.WriteLine($"    {shown}    on '{input}'");

				var find = how == 2;

				Console.WriteLine($"    plain and the design: {Answers(least, input, "", find)!.Value.Plain}");
				Console.WriteLine($"    without the ingredient: {Answers(least, input, control, find)!.Value.Armed}");

				break;
			}
		}

		Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"hunt {control} seed {seed} profile {args.ElementAtOrDefault(6) ?? "plain"}{(filter.Length > 0 ? " filter " + filter : "")}: {readings} readings, {told} told by the control before {found} distinct least grammars were kept"));

		return found > 0 ? 0 : 1;
	}
}
