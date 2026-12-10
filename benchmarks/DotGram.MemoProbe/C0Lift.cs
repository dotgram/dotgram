using System.Globalization;

namespace MemoModel;

/// <summary>
/// A grammar with every choice inside a body, and everything a repetition repeats that holds a call or a choice,
/// made a rule of its own: the rules the generator is given when the grammar is written out for it. Over
/// characters that changes nothing of what is read, except where a rule comes back to itself where it stands:
/// the generator counts the live entries of every rule of such a cycle, the made ones too, so the model has to
/// count the same rules to answer as its parsers do.
/// </summary>
static class C0Lift
{
	public static Grammar Lift(Grammar g)
	{
		var lifted = new Grammar();
		var bodies = new List<Node?>();

		for (var r = 0; r < g.Bodies.Count; r++)
		{
			lifted.Rule(g.Names[r]);
			bodies.Add(null);
		}

		for (var r = 0; r < g.Bodies.Count; r++)
		{
			var body = g.Bodies[r];

			// The rule's own choice stays its own: each alternative is told by the rule.
			bodies[r] = body is Alt alt
				? new Alt([.. alt.Alts.Select(item => Inside(g, lifted, bodies, r, item))])
				: Inside(g, lifted, bodies, r, body);
		}

		for (var r = 0; r < bodies.Count; r++)
			lifted.Bodies[r] = bodies[r]!;

		lifted.Root = g.Root;
		lifted.Finish();

		return lifted;
	}

	static bool Tells(Node node)
	{
		switch (node)
		{
			case CallN or Alt or Guarded: return true;
			case Seq seq:      return seq.Items.Any(Tells);
			case Rep rep:      return Tells(rep.Body);
			case Atomic one:   return Tells(one.Body);
			default:           return false;
		}
	}

	static Node Inside(Grammar g, Grammar lifted, List<Node?> bodies, int rule, Node node)
	{
		switch (node)
		{
			case Seq seq:
				return new Seq([.. seq.Items.Select(item => Inside(g, lifted, bodies, rule, item))]);

			case Alt alt:
				return new CallN(Made(lifted, bodies, rule, "a", new Alt([.. alt.Alts.Select(item => Inside(g, lifted, bodies, rule, item))])));

			case Rep rep:
			{
				if (!Tells(rep.Body) || rep.Body is CallN)
					return new Rep(Copy(rep.Body), rep.Min, rep.Max);

				// A choice that is repeated is the made rule's own choice; anything else is its one alternative.
				var body = rep.Body is Alt turn
					? new Alt([.. turn.Alts.Select(item => Inside(g, lifted, bodies, rule, item))])
					: Inside(g, lifted, bodies, rule, rep.Body);

				return new Rep(new CallN(Made(lifted, bodies, rule, "t", body)), rep.Min, rep.Max);
			}

			case Atomic one:
				return new Atomic(Inside(g, lifted, bodies, rule, one.Body));

			// A look's body is written in place: nothing of it is told.
			default:
				return Copy(node);
		}
	}

	static int Made(Grammar lifted, List<Node?> bodies, int rule, string kind, Node body)
	{
		var made = lifted.Rule(string.Create(CultureInfo.InvariantCulture, $"{lifted.Names[rule]}{kind}{bodies.Count}"));

		bodies.Add(body);

		return made;
	}

	/// <summary>A node of its own: the numbers of a grammar's nodes are written into them.</summary>
	internal static Node Copy(Node node)
	{
		switch (node)
		{
			case Lit lit:    return new Lit(lit.Text);
			case Cls cls:    return new Cls(cls.Chars, cls.Negate);
			case Eof:        return new Eof();
			case Host host:  return new Host(host.Kind);
			case Seq seq:    return new Seq([.. seq.Items.Select(Copy)]);
			case Alt alt:    return new Alt([.. alt.Alts.Select(Copy)]);
			case Rep rep:    return new Rep(Copy(rep.Body), rep.Min, rep.Max);
			case CallN call: return new CallN(call.Rule);
			case Guarded g:  return new Guarded(new CallN(g.Call.Rule), g.Kind);
			case Look look:  return new Look(Copy(look.Body), look.Positive);
			case Atomic one: return new Atomic(Copy(one.Body));
			case Strength s: return new Strength(s.Left, s.Level);
			default:         throw new InvalidOperationException();
		}
	}
}
