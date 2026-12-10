namespace MemoModel;

/// <summary>
/// An oracle that shares nothing with the reference's order: for a rule and a place, the set of places its
/// readings end at, worked out by sets alone. It says whether an input is accepted, and what a cell of the
/// memo may hold, on grammars where the order cannot matter to either: no group read once, and no rule that
/// comes back to itself where it stands (whose readings a count cuts).
/// </summary>
sealed class Oracle
{
	readonly Grammar _g;
	readonly string _text;
	readonly Dictionary<(int, int), SortedSet<int>> _rules = [];

	Oracle(Grammar g, string text)
	{
		_g    = g;
		_text = text;
	}

	public static bool Applies(Grammar g)
	{
		if (g.Counted.Any(static counted => counted) || g.Climbs.Any(static climbs => climbs))
			return false;

		var nulls = new bool[g.Bodies.Count];

		for (var changed = true; changed; )
		{
			changed = false;

			for (var r = 0; r < nulls.Length; r++)
				if (!nulls[r] && C0Gen.Nullable(g.Bodies[r], nulls))
				{
					nulls[r] = true;
					changed  = true;
				}
		}

		return !g.Bodies.Any(body => Holds(body, nulls));
	}

	/// <summary>
	/// Whether a body holds what makes the order matter: a group read once, or a repetition whose turn may read
	/// nothing, which ends at the first turn that does (an option's turn is a turn whatever it read).
	/// </summary>
	static bool Holds(Node node, bool[] nulls)
	{
		switch (node)
		{
			case Atomic:     return true;
			case Guarded:    return true;
			case Seq seq:    return seq.Items.Any(item => Holds(item, nulls));
			case Alt alt:    return alt.Alts.Any(item => Holds(item, nulls));
			case Rep rep:    return rep.Max != 1 && C0Gen.Nullable(rep.Body, nulls) || Holds(rep.Body, nulls);
			case Look look:  return Holds(look.Body, nulls);
			default:         return false;
		}
	}

	public static bool Accepts(Grammar g, string text)
	{
		return new Oracle(g, text).Rule(g.Root, 0).Contains(text.Length);
	}

	/// <summary>
	/// What a machine with the memo remembered, held to the sets: every end it lists is one, and a list it calls
	/// complete is the whole set. Null where it is; otherwise what is wrong.
	/// </summary>
	public static string? Check(Grammar g, string text, IEnumerable<Cell> cells)
	{
		var oracle = new Oracle(g, text);

		foreach (var cell in cells)
		{
			var ends = oracle.Rule(cell.Rule, cell.Start);

			foreach (var end in cell.Ends)
				if (!ends.Contains(end))
					return $"the cell of rule {cell.Rule} at {cell.Start} lists the end {end}, which no reading has (the set: {string.Join(",", ends)})";

			if (cell.Ends.Distinct().Count() != cell.Ends.Count)
				return $"the cell of rule {cell.Rule} at {cell.Start} lists an end twice";

			if (cell.Complete && cell.Ends.Count != ends.Count)
				return $"the cell of rule {cell.Rule} at {cell.Start} is called complete with {string.Join(",", cell.Ends)} of {string.Join(",", ends)}";
		}

		return null;
	}

	SortedSet<int> Rule(int rule, int p)
	{
		if (_rules.TryGetValue((rule, p), out var known))
			return known;

		// No rule comes back to itself where it stands, so this is asked of nothing that is being worked out.
		var ends = Ends(_g.Bodies[rule], p);

		_rules[(rule, p)] = ends;

		return ends;
	}

	SortedSet<int> Ends(Node node, int p)
	{
		var n    = _text.Length;
		var ends = new SortedSet<int>();

		switch (node)
		{
			case Lit lit:
				if (p + lit.Text.Length <= n && string.CompareOrdinal(_text, p, lit.Text, 0, lit.Text.Length) == 0)
					ends.Add(p + lit.Text.Length);

				break;

			case Cls cls:
				if (p < n && cls.Chars.Contains(_text[p]) != cls.Negate)
					ends.Add(p + 1);

				break;

			case Eof:
				if (p == n)
					ends.Add(p);

				break;

			case Host host:
				if (host.Kind == 0)
				{
					ends.Add(p);
				}
				else if (host.Kind == 1)
				{
					var q = p;

					while (q < n && _text[q] == ' ')
						q++;

					ends.Add(q);
				}
				else if (p < n && (_text[p] == '+' || _text[p] == '-'))
				{
					ends.Add(p + 1);
				}

				break;

			case Seq seq:
			{
				var at = new SortedSet<int> { p };

				foreach (var item in seq.Items)
				{
					var next = new SortedSet<int>();

					foreach (var q in at)
						next.UnionWith(Ends(item, q));

					at = next;
				}

				ends = at;

				break;
			}

			case Alt alt:
				foreach (var item in alt.Alts)
					ends.UnionWith(Ends(item, p));

				break;

			case Rep rep:
			{
				// Turns counted as far as the count is asked: to the fewest where there is no most.
				var cap   = rep.Max == int.MaxValue ? rep.Min : rep.Max;
				var seen  = new HashSet<(int, int)> { (p, 0) };
				var queue = new Queue<(int, int)>();

				queue.Enqueue((p, 0));

				while (queue.Count > 0)
				{
					var (q, count) = queue.Dequeue();

					if (count >= rep.Min)
						ends.Add(q);

					if (rep.Max != int.MaxValue && count >= rep.Max)
						continue;

					foreach (var e in Ends(rep.Body, q))
					{
						// A turn that ends where it began adds no end past the fewest (here no turn but an option's can).
						if (e == q && count >= rep.Min)
							continue;

						var next = (e, Math.Min(count + 1, cap));

						if (seen.Add(next))
							queue.Enqueue(next);
					}
				}

				break;
			}

			case CallN call:
				ends = Rule(call.Rule, p);

				break;

			case Look look:
				if ((Ends(look.Body, p).Count > 0) == look.Positive)
					ends.Add(p);

				break;

			default:
				throw new InvalidOperationException();
		}

		return ends;
	}
}
