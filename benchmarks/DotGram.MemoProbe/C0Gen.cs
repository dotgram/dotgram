using System.Globalization;

namespace MemoModel;

/// <summary>What a random grammar is drawn from: the sizes, and how often each shape that an ingredient of the memo answers for is written.</summary>
sealed record Profile
{
	public int Rules    { get; init; } = 3;    // two rules and up to this many more
	public int Depth    { get; init; } = 3;
	public int MaxLen   { get; init; } = 10;

	/// <summary>Choices in a hundred whose alternatives all begin with a call of one rule: a later alternative is served what an earlier one read.</summary>
	public int Share    { get; init; }

	/// <summary>Repetitions in a hundred that are counted and repeat a choice reading a run several ways.</summary>
	public int Counted  { get; init; }

	/// <summary>Repetitions in a hundred whose turn may read nothing.</summary>
	public int NullTurn { get; init; }

	/// <summary>Calls in a hundred that stand behind a recognizer that does not move: a rule that comes back to itself where it stands.</summary>
	public int Standing { get; init; }

	/// <summary>Sequences in a hundred that call one rule twice in a row: two served calls of one rule to different ends.</summary>
	public int Twice    { get; init; }

	/// <summary>
	/// Calls in a hundred whose value a guard reads. Such a grammar is drawn with no rule that comes back to itself
	/// where it stands, and with no guard inside a look (nothing can be captured there).
	/// </summary>
	public int Guards   { get; init; }

	/// <summary>Leaves in a hundred that are a recognizer of the host, which may stand still: a turn or an option that reads nothing.</summary>
	public int Hosts    { get; init; }

	/// <summary>Out of a hundred nodes, how many are looks and how many are groups read once (5 and 5 where nothing is said).</summary>
	public int Looks    { get; init; } = 5;
	public int Groups   { get; init; } = 5;

	/// <summary>
	/// Written for the generator to accept: no repetition whose turn may read nothing, no rule that comes back to
	/// itself where it stands other than behind a recognizer, no end of input inside a repetition.
	/// </summary>
	public bool Real    { get; init; }

	/// <summary>Whether the grammars are also given to the generator and its parsers asked ("model" says no: the model alone, at a model's speed).</summary>
	public bool Farm    { get; init; } = true;

	/// <summary>
	/// Written for the generator with the choices in place and nothing built: the model is not given rules made
	/// of parts, and no derivation is compared.
	/// </summary>
	public bool Inline  { get; init; }

	/// <summary>Grammars in a hundred that have a rule with strengths, called by the others.</summary>
	public int Strengths { get; init; }

	/// <summary>Leaves in a hundred that are a literal of three characters: an input cut short runs out inside it.</summary>
	public int Long     { get; init; }

	public static Profile Named(string name)
	{
		var profile = new Profile();

		foreach (var part in name.Split('+', StringSplitOptions.RemoveEmptyEntries))
		{
			profile = part switch
			{
				"plain"    => profile,
				"real"     => profile with { Real = true },
				"model"    => profile with { Farm = false },
				"hard"     => profile with { Rules = 4, Depth = 4, MaxLen = 14 },
				"share"    => profile with { Share = 60 },
				"counted"  => profile with { Counted = 40 },
				"nullturn" => profile with { NullTurn = 20 },
				"standing" => profile with { Standing = 30 },
				"twice"    => profile with { Twice = 40 },
				"looks"    => profile with { Looks = 20, Groups = 12 },
				"hosts"    => profile with { Hosts = 30 },
				"guards"   => profile with { Guards = 35 },
				"reread"   => profile with { Share = 60, Counted = 40, NullTurn = 20, Twice = 30 },
				"inline"   => profile with { Inline = true },
				"strengths" => profile with { Strengths = 70 },
				"ranout"   => profile with { Long = 30, Looks = 25 },
				_ when part.Contains('=') => Set(profile, part),
				_          => throw new ArgumentException($"no profile '{part}'"),
			};
		}

		return profile;
	}

	static Profile Set(Profile profile, string part)
	{
		var at    = part.IndexOf('=');
		var value = int.Parse(part[(at + 1)..], CultureInfo.InvariantCulture);

		return part[..at] switch
		{
			"rules"    => profile with { Rules = value },
			"depth"    => profile with { Depth = value },
			"maxlen"   => profile with { MaxLen = value },
			"share"    => profile with { Share = value },
			"counted"  => profile with { Counted = value },
			"nullturn" => profile with { NullTurn = value },
			"standing" => profile with { Standing = value },
			"twice"    => profile with { Twice = value },
			"looks"    => profile with { Looks = value },
			"hosts"    => profile with { Hosts = value },
			"guards"   => profile with { Guards = value },
			"groups"   => profile with { Groups = value },
			var other  => throw new ArgumentException($"no setting '{other}'"),
		};
	}
}

/// <summary>Random grammars and inputs, one generator a grammar, so that any grammar of a run can be made again alone.</summary>
static class C0Gen
{
	public static Random Of(int seed, int index)
	{
		return new Random(unchecked(seed * 1_000_003 + index * 7919 + 17));
	}

	public static Grammar Grammar(Random random, Profile profile)
	{
		for (var attempt = 0; ; attempt++)
		{
			var g     = new Grammar();
			var rules = 2 + random.Next(profile.Rules);

			for (var r = 0; r < rules; r++)
				g.Rule("R" + r.ToString(CultureInfo.InvariantCulture));

			for (var r = 0; r < rules; r++)
				g.Bodies[r] = Node(random, profile, profile.Depth, rules, false);

			if (profile.Guards > 0)
				for (var r = 0; r < rules; r++)
					g.Bodies[r] = Unguarded(g.Bodies[r], inLook: false);

			if (profile.Strengths > 0 && random.Next(100) < profile.Strengths)
			{
				var climber = 1 + random.Next(rules - 1);

				g.Bodies[climber] = Climber(random, profile, climber, rules);
			}

			g.Root = 0;
			g.Finish();

			if (profile.Guards > 0 && g.Counted.Any(static counted => counted) && attempt < 200)
				continue;

			if (!profile.Real)
				return g;

			// A rule that comes back to itself where it stands: every such call is put behind a recognizer that does
			// not move, so that the generator marks or counts the rule (or says it reads it as the left recursion it
			// is). Left bare, the generator rewrites a rule that calls itself leftmost into its seeds and a loop of
			// its steps, another order of readings than the model's count, and refuses most others.
			if (g.Counted.Any(static counted => counted))
			{
				for (var r = 0; r < rules; r++)
					if (g.Counted[r])
						g.Bodies[r] = Behind(g, r, g.Bodies[r], Nulls(g), out _);

				g.Finish();
			}

			if (attempt >= 40 || Writable(g))
				return g;
		}
	}

	/// <summary>
	/// A rule with strengths: atoms, and around them prefixes, infixes and postfixes whose operators are drawn from
	/// so few texts that one input reads many ways.
	/// </summary>
	static Node Climber(Random random, Profile profile, int rule, int rules)
	{
		var alts = new List<Node>();

		string Operator()
		{
			return random.Next(4) switch { 0 => "a", 1 => "b", 2 => "ab", _ => "ba" };
		}

		Node Stated()
		{
			return new Strength(random.Next(2) == 0, random.Next(4));
		}

		alts.Add(new Lit(random.Next(2) == 0 ? "a" : "b"));

		if (random.Next(3) == 0)
			alts.Add(new Seq([new Lit("a"), new CallN(rule), new Lit("b")]));

		if (random.Next(4) == 0 && rules > 1)
		{
			var other = random.Next(rules - 1);

			alts.Add(new Seq([new Lit("b"), new CallN(other >= rule ? other + 1 : other)]));
		}

		if (random.Next(2) == 0)
			alts.Add(new Seq([new Lit(Operator()), new CallN(rule), new Strength(false, random.Next(4))]));

		if (random.Next(6) == 0)
			alts.Add(new Seq([new Lit(Operator()), new CallN(rule)]));

		for (var infixes = 1 + random.Next(3); infixes > 0; infixes--)
			alts.Add(new Seq([new CallN(rule), new Lit(Operator()), new CallN(rule), Stated()]));

		if (random.Next(3) == 0)
			alts.Add(new Seq([new CallN(rule), new Lit(Operator()), new Strength(true, random.Next(4))]));

		// A step that may read nothing: a recognizer of the host for its operator. A turn of the loop of steps that
		// stood still ends the loop with its other steps not asked, so which steps the ceiling lets in decides what is read.
		if (profile.Hosts > 0)
		{
			for (var still = random.Next(3); still > 0; still--)
				alts.Add(random.Next(3) == 0
					? new Seq([new CallN(rule), new Host(random.Next(2)), new CallN(rule), Stated()])
					: new Seq([new CallN(rule), new Host(random.Next(2)), new Strength(true, random.Next(4))]));

			// And a second prefix, so that one place is reached under two ceilings.
			if (random.Next(2) == 0)
				alts.Add(new Seq([new Lit(Operator()), new CallN(rule), new Strength(false, random.Next(4))]));
		}

		// In any order: the order of the atoms among themselves and of the steps among themselves is the order they are tried in.
		for (var at = alts.Count - 1; at > 0; at--)
		{
			var with = random.Next(at + 1);

			(alts[at], alts[with]) = (alts[with], alts[at]);
		}

		return new Alt([.. alts]);
	}

	/// <summary>A body with no guard inside a look: there the call stands bare.</summary>
	static Node Unguarded(Node node, bool inLook)
	{
		switch (node)
		{
			case Seq seq:    return new Seq([.. seq.Items.Select(item => Unguarded(item, inLook))]);
			case Alt alt:    return new Alt([.. alt.Alts.Select(item => Unguarded(item, inLook))]);
			case Rep rep:    return new Rep(Unguarded(rep.Body, inLook), rep.Min, rep.Max);
			case Look look:  return new Look(Unguarded(look.Body, true), look.Positive);
			case Atomic one: return new Atomic(Unguarded(one.Body, inLook));
			case Guarded g:  return inLook ? g.Call : node;
			default:         return node;
		}
	}

	/// <summary>
	/// A body with every call that can come back to the rule's own component where the body began put behind a
	/// recognizer that does not move. <paramref name="read"/>: whether the node is certain to have read something.
	/// </summary>
	static Node Behind(Grammar g, int rule, Node node, bool[] nulls, out bool read)
	{
		read = !Nullable(node, nulls);

		switch (node)
		{
			case Seq seq:
			{
				var items = new Node[seq.Items.Length];
				var past  = false;

				for (var at = 0; at < items.Length; at++)
				{
					if (past)
					{
						items[at] = seq.Items[at];

						continue;
					}

					items[at] = Behind(g, rule, seq.Items[at], nulls, out var moved);
					past      = moved;
				}

				return new Seq(items);
			}

			case Alt alt:    return new Alt([.. alt.Alts.Select(item => Behind(g, rule, item, nulls, out _))]);
			case Rep rep:    return new Rep(Behind(g, rule, rep.Body, nulls, out _), rep.Min, rep.Max);
			case Look look:  return new Look(Behind(g, rule, look.Body, nulls, out _), look.Positive);
			case Atomic one: return new Atomic(Behind(g, rule, one.Body, nulls, out _));
			case CallN call: return g.Component[call.Rule] >= 0 && g.Component[call.Rule] == g.Component[rule] ? new Seq([new Host(0), new CallN(call.Rule)]) : node;
			default:         return node;
		}
	}

	/// <summary>Whether the generator is expected to take the grammar: what it refuses by its own rules is not drawn.</summary>
	static bool Writable(Grammar g)
	{
		// A rule that comes back to itself where it stands is one the generator rewrites, counts or refuses by
		// shape; only the ones behind a recognizer are drawn (Standing), and those are told by the grammar itself.
		var nulls = Nulls(g);

		for (var r = 0; r < g.Bodies.Count; r++)
			if (!Turns(g.Bodies[r], nulls))
				return false;

		return true;
	}

	static bool[] Nulls(Grammar g)
	{
		var nulls = new bool[g.Bodies.Count];

		for (var changed = true; changed; )
		{
			changed = false;

			for (var r = 0; r < nulls.Length; r++)
				if (!nulls[r] && Nullable(g.Bodies[r], nulls))
				{
					nulls[r] = true;
					changed  = true;
				}
		}

		return nulls;
	}

	public static bool Nullable(Node node, bool[] nulls)
	{
		switch (node)
		{
			case Lit lit:    return lit.Text.Length == 0;
			case Cls:        return false;
			case Eof:        return true;
			case Host host:  return host.Kind != 2;
			case Seq seq:    return seq.Items.All(item => Nullable(item, nulls));
			case Alt alt:    return alt.Alts.Any(item => Nullable(item, nulls));
			case Rep rep:    return rep.Min == 0 || Nullable(rep.Body, nulls);
			case CallN call: return nulls[call.Rule];
			case Guarded g:  return nulls[g.Call.Rule];
			case Look:       return true;
			case Atomic one: return Nullable(one.Body, nulls);
			case Strength:   return true;
			default:         throw new InvalidOperationException();
		}
	}

	/// <summary>No repetition, other than an option, whose turn may read nothing.</summary>
	static bool Turns(Node node, bool[] nulls)
	{
		switch (node)
		{
			case Seq seq:    return seq.Items.All(item => Turns(item, nulls));
			case Alt alt:    return alt.Alts.All(item => Turns(item, nulls));
			case Rep rep:    return (rep.Max == 1 || !Nullable(rep.Body, nulls)) && Turns(rep.Body, nulls);
			case Look look:  return Turns(look.Body, nulls);
			case Atomic one: return Turns(one.Body, nulls);
			default:         return true;
		}
	}

	internal static Node Node(Random random, Profile profile, int depth, int rules, bool inRep)
	{
		// More looks and groups than five in a hundred each are drawn before anything else.
		if (depth > 0 && (profile.Looks > 5 || profile.Groups > 5))
		{
			var extra = random.Next(100);

			if (extra < profile.Looks - 5)
				return new Look(Node(random, profile, depth - 1, rules, inRep), random.Next(2) == 0);

			if (extra < profile.Looks - 5 + profile.Groups - 5)
				return new Atomic(Node(random, profile, depth - 1, rules, inRep));
		}

		var roll = random.Next(100);

		if (depth <= 0 || roll < 22)
		{
			if (profile.Hosts > 0 && random.Next(100) < profile.Hosts)
				return new Host(random.Next(2));

			switch (random.Next(12))
			{
				case 0: case 1: case 2: return new Lit("a");
				case 3: case 4:         return new Lit("b");
				case 5:                 return new Lit(profile.Long > 0 && random.Next(100) < profile.Long ? "aba" : "ab");
				case 6:                 return new Lit(profile.Long > 0 && random.Next(100) < profile.Long ? "aab" : "aa");
				case 7:                 return new Cls("ab", false);
				case 8:                 return new Cls("a", random.Next(3) == 0);
				case 9:                 return Call(random, profile, rules);
				case 10:                return random.Next(4) == 0 && !(profile.Real && inRep) ? new Eof() : Call(random, profile, rules);
				default:                return random.Next(3) == 0 ? new Host(random.Next(2)) : new Lit("a");
			}
		}

		if (roll < 45)
		{
			// Two calls of one rule in a row: each may be served, to different ends.
			if (profile.Twice > 0 && random.Next(100) < profile.Twice)
			{
				var twice = random.Next(rules);

				return new Seq([new CallN(twice), new CallN(twice), Node(random, profile, depth - 1, rules, inRep)]);
			}

			return new Seq([.. Enumerable.Range(0, 2 + random.Next(2)).Select(_ => Node(random, profile, depth - 1, rules, inRep))]);
		}

		if (roll < 65)
		{
			if (profile.Share > 0 && random.Next(100) < profile.Share)
			{
				var shared = random.Next(rules);

				return new Alt([.. Enumerable.Range(0, 2 + random.Next(2)).Select(_ => (Node)new Seq([new CallN(shared), Node(random, profile, depth - 1, rules, inRep)]))]);
			}

			return new Alt([.. Enumerable.Range(0, 2 + random.Next(2)).Select(_ => Node(random, profile, depth - 1, rules, inRep))]);
		}

		if (roll < 82)
		{
			if (profile.Counted > 0 && random.Next(100) < profile.Counted)
			{
				var turn = new Alt([new Lit("a"), new Lit(random.Next(2) == 0 ? "aa" : "ab"), .. (random.Next(3) == 0 ? new Node[] { new Lit("b") } : [])]);

				switch (random.Next(5))
				{
					case 0:  return new Rep(turn, 2, int.MaxValue);
					case 1:  return new Rep(turn, 3, int.MaxValue);
					case 2:  return new Rep(turn, 2, 3);
					case 3:  return new Rep(turn, 1, 2);
					default: return new Rep(turn, 2, 2);
				}
			}

			if (profile.NullTurn > 0 && random.Next(100) < profile.NullTurn)
			{
				var turn = new Seq([new Rep(new Lit("a"), 0, 1), random.Next(2) == 0 ? new Rep(new Lit("b"), 0, 1) : new Rep(new Alt([new Lit("a"), new Lit("b")]), 0, 1)]);

				return new Rep(turn, random.Next(3), random.Next(2) == 0 ? int.MaxValue : 3);
			}

			var body = Node(random, profile, depth - 1, rules, true);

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
			return Call(random, profile, rules);

		if (roll < 95)
			return new Look(Node(random, profile, depth - 1, rules, inRep), random.Next(2) == 0);

		return new Atomic(Node(random, profile, depth - 1, rules, inRep));
	}

	static Node Call(Random random, Profile profile, int rules)
	{
		var call = new CallN(random.Next(rules));

		if (profile.Guards > 0 && random.Next(100) < profile.Guards)
			return new Guarded(call, random.Next(3));

		// Behind a recognizer that does not move: where the call comes back to its rule, the rule is entered again where it stands.
		if (profile.Standing > 0 && random.Next(100) < profile.Standing)
			return new Seq([new Host(0), call]);

		return call;
	}

	public static string Input(Random random, Profile profile)
	{
		var length = random.Next(profile.MaxLen + 1);
		var chars  = new char[length];

		for (var at = 0; at < length; at++)
			chars[at] = random.Next(10) switch { < 6 => 'a', < 9 => 'b', _ => ' ' };

		return new string(chars);
	}
}
