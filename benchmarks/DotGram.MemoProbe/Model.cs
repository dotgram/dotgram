using System.Globalization;
using System.Text;

namespace MemoModel;

// A model of the memo for readings that give back (over characters): a reference interpreter by
// continuations, and an explicit-stack machine shaped like the engine (ways back on a stack, popped on
// failure), plain and with the memo. Scratch: it exists to check the design's exactness by differential
// and its growth by counting steps, not to be fast.

abstract class Node
{
	public int Id;
}

sealed class Lit(string text) : Node
{
	public readonly string Text = text;

	/// <summary>
	/// How many characters the literals written right before it in its sequence read: the generator reads such a
	/// run as one literal, and the mark of input that ran out is put where the run begins.
	/// </summary>
	public int Before;
}

sealed class Cls(string chars, bool negate) : Node
{
	public readonly string Chars = chars;
	public readonly bool Negate = negate;
}

sealed class Eof : Node;

sealed class Seq(Node[] items) : Node
{
	public readonly Node[] Items = items;
}

sealed class Alt(Node[] alts) : Node
{
	public readonly Node[] Alts = alts;
}

sealed class Rep(Node body, int min, int max) : Node
{
	public readonly Node Body = body;
	public readonly int Min = min;
	public readonly int Max = max;
}

sealed class CallN(int rule) : Node
{
	public readonly int Rule = rule;

	/// <summary>The strength the rule is read at: 0 but for the operand an alternative with a strength ends with.</summary>
	public int Power;

	/// <summary>Whether the strength is one above the alternative's level (<c>&lt;&lt; n</c>: the operand is read one level tighter).</summary>
	public bool Bumped;
}

/// <summary>
/// The strength an alternative states, written last in it: <c>&lt;&lt; n</c> or <c>&gt;&gt; n</c>. It reads nothing; a rule
/// with one is read as its atoms and prefixes followed by a loop of its steps (<see cref="Grammar.Exec"/>).
/// </summary>
sealed class Strength(bool left, int level) : Node
{
	public readonly bool Left = left;
	public readonly int Level = level;
}

/// <summary>A step of a rule with strengths is entered only where its level is no lower than the strength the rule is read at, and lower than the strength its last operand was read at.</summary>
sealed class Gate(int level) : Node
{
	public readonly int Level = level;
}

/// <summary>The strength the operand just read was read at: the next step's level has to be lower.</summary>
sealed class Ceil(int to) : Node
{
	public readonly int To = to;
}

sealed class Look(Node body, bool positive) : Node
{
	public readonly Node Body = body;
	public readonly bool Positive = positive;
}

sealed class Atomic(Node body) : Node
{
	public readonly Node Body = body;
}

/// <summary>
/// A call whose value a guard reads when it has answered: the reading is taken only where the guard holds of what
/// the call read, and where it does not the call is asked for its next reading.
/// </summary>
sealed class Guarded(CallN call, int kind) : Node
{
	public readonly CallN Call = call;

	/// <summary>What is asked of the call's derivation: 0 its events are even in number, 1 they are no multiple of three, 2 its first alternatives taken are even in number.</summary>
	public readonly int Kind = kind;
}

/// <summary>A recognizer of the host: 0 stands still and succeeds, 1 skips spaces and succeeds, 2 reads one of "+-" or fails.</summary>
sealed class Host(int kind) : Node
{
	public readonly int Kind = kind;
}

sealed class Grammar
{
	public readonly List<string> Names = [];
	public readonly List<Node> Bodies = [];
	public int Root;
	public bool[] Counted = [];

	/// <summary>
	/// The rules that come back to themselves where they stand with nothing left to read after the call back: an entry
	/// of one where a live entry of it stands is read exactly as that one, and fails at once. The others are counted.
	/// </summary>
	public bool[] Marked = [];
	public int[] Component = [];
	public int[][] ComponentRules = [];
	public int Nodes;

	/// <summary>
	/// The bodies as they are read. A rule's own body, but for a rule with strengths: that one is its atoms and
	/// prefixes, then a loop of its steps, each step behind a <see cref="Gate"/> and each operand an alternative
	/// ends with followed by a <see cref="Ceil"/>.
	/// </summary>
	public Node[] Exec = [];

	/// <summary>The rules with strengths.</summary>
	public bool[] Climbs = [];

	public const int NoCeiling = 1_000_000;

	public int Rule(string name)
	{
		var at = Names.IndexOf(name);

		if (at >= 0)
			return at;

		Names.Add(name);
		Bodies.Add(null!);

		return Names.Count - 1;
	}

	public void Finish()
	{
		Exec   = new Node[Bodies.Count];
		Climbs = new bool[Bodies.Count];

		for (var r = 0; r < Bodies.Count; r++)
		{
			var climbing = Climbing(r, Bodies[r]);

			Climbs[r] = climbing != null;
			Exec[r]   = climbing ?? Bodies[r];
		}

		// Number the nodes.
		var id = 0;

		foreach (var body in Exec)
		{
			var before = 0;

			Number(body, ref id);
			Runs(body, ref before);
		}

		Nodes = id;

		// Which rules can be entered again where they stand: rules on a cycle of calls made before
		// anything is certain to have been read. A call under a look is one made where the look began.
		var n     = Bodies.Count;
		var nulls = new bool[n];

		for (var changed = true; changed; )
		{
			changed = false;

			for (var r = 0; r < n; r++)
				if (!nulls[r] && Nullable(Exec[r], nulls))
				{
					nulls[r] = true;
					changed  = true;
				}
		}

		var edges = new HashSet<int>[n];

		for (var r = 0; r < n; r++)
		{
			edges[r] = [];
			Standing(Exec[r], nulls, edges[r]);
		}

		// Transitive closure: small grammars.
		var reach = new bool[n, n];

		for (var r = 0; r < n; r++)
			foreach (var to in edges[r])
				reach[r, to] = true;

		for (var k = 0; k < n; k++)
			for (var i = 0; i < n; i++)
				for (var j = 0; j < n; j++)
					if (reach[i, k] && reach[k, j])
						reach[i, j] = true;

		Counted   = new bool[n];
		Component = new int[n];

		var components = new List<int[]>();

		for (var r = 0; r < n; r++)
		{
			Counted[r]   = reach[r, r];
			Component[r] = -1;
		}

		for (var r = 0; r < n; r++)
		{
			if (!Counted[r] || Component[r] >= 0)
				continue;

			var members = new List<int>();

			for (var q = 0; q < n; q++)
				if (q == r || reach[r, q] && reach[q, r])
				{
					Component[q] = components.Count;
					members.Add(q);
				}

			components.Add([.. members]);
		}

		ComponentRules = [.. components];
		Marked         = new bool[n];

		// A component is cut at once where every call back into it that can be reached without moving is the last
		// thing its alternative reads, and stands in no look, group, or repetition that may turn again.
		foreach (var members in ComponentRules)
			{
				var cut = true;

				foreach (var member in members)
					cut &= Passes(Exec[member], Component[member], nulls, last: true, reads: false, inside: false);

				if (cut)
					foreach (var member in members)
						Marked[member] = true;
			}
	}

	/// <summary>
	/// Whether every call into a component that a node reaches without moving passes on what follows it unchanged.
	/// <paramref name="last"/>: nothing is written after the node in its alternative; <paramref name="reads"/>: something
	/// after it has to read; <paramref name="inside"/>: it stands in a look, a group or a repetition that may turn again.
	/// </summary>
	bool Passes(Node node, int component, bool[] nulls, bool last, bool reads, bool inside)
	{
		switch (node)
		{
			case CallN call:
				return Component[call.Rule] != component || !inside && !reads && last;

			// A guard reads what the call answered: the call does not pass on what follows it unchanged.
			case Guarded guarded:
				return Component[guarded.Call.Rule] != component;

			case Seq seq:
			{
				var after = new bool[seq.Items.Length];
				var then  = reads;

				for (var i = seq.Items.Length - 1; i >= 0; i--)
				{
					after[i] = then;
					then    |= !Nullable(seq.Items[i], nulls);
				}

				for (var i = 0; i < seq.Items.Length; i++)
				{
					if (!Passes(seq.Items[i], component, nulls, last && i == seq.Items.Length - 1, after[i], inside))
						return false;

					if (!Nullable(seq.Items[i], nulls))
						break;
				}

				return true;
			}

			case Alt alt:    return alt.Alts.All(item => Passes(item, component, nulls, last, reads, inside));
			case Rep rep:    return Passes(rep.Body, component, nulls, last && rep.Max == 1, reads, inside || rep.Max != 1);
			case Look look:  return Passes(look.Body, component, nulls, false, reads, true);
			case Atomic one: return Passes(one.Body, component, nulls, false, reads, true);
			default:         return true;
		}
	}

	/// <summary>
	/// A rule with strengths as it is read: null where no alternative states one. An alternative that begins with
	/// the rule is a step, entered where its level allows; one that ends with the rule reads that operand at the
	/// strength it states (at 0 where it states none), and the next step's level has to be lower.
	/// </summary>
	Node? Climbing(int rule, Node body)
	{
		var alts = body is Alt alt ? alt.Alts : [body];

		if (!alts.Any(static one => one is Seq seq && seq.Items.Length > 0 && seq.Items[^1] is Strength))
			return null;

		var heads = new List<Node>();
		var steps = new List<Node>();

		bool Self(Node node)
		{
			return node is CallN call && call.Rule == rule;
		}

		foreach (var one in alts)
		{
			var marker = one is Seq marked && marked.Items.Length > 0 ? marked.Items[^1] as Strength : null;
			var items  = (one is Seq seq ? seq.Items : [one]).Where(static item => item is not Strength).Select(MemoModel.C0Lift.Copy).ToList();
			var starts = items.Count >= 2 && Self(items[0]);
			var ends   = items.Count >= 2 && Self(items[^1]);

			if (starts && marker != null)
			{
				var step = new List<Node> { new Gate(marker.Level) };

				if (ends && items.Count >= 3)
				{
					var power = marker.Left ? marker.Level + 1 : marker.Level;

					step.AddRange(items.GetRange(1, items.Count - 2));
					step.Add(new CallN(rule) { Power = power, Bumped = marker.Left });
					step.Add(new Ceil(power));
				}
				else
				{
					step.AddRange(items.Skip(1));
					step.Add(new Ceil(NoCeiling));
				}

				steps.Add(new Seq([.. step]));
			}
			else if (ends && !starts)
			{
				var power = marker == null ? 0 : marker.Left ? marker.Level + 1 : marker.Level;

				items[^1] = new CallN(rule) { Power = power, Bumped = marker is { Left: true } };
				items.Add(new Ceil(power));
				heads.Add(new Seq([.. items]));
			}
			else
			{
				heads.Add(items.Count == 1 ? items[0] : new Seq([.. items]));
			}
		}

		if (heads.Count == 0)
			return null;

		var head = heads.Count == 1 ? heads[0] : new Alt([.. heads]);

		if (steps.Count == 0)
			return head;

		return new Seq([head, new Rep(steps.Count == 1 ? steps[0] : new Alt([.. steps]), 0, int.MaxValue)]);
	}

	/// <summary>The literals written one after another in a sequence: each is told how much the ones before it read.</summary>
	static void Runs(Node node, ref int before)
	{
		var none = 0;

		switch (node)
		{
			// A sequence written inside a sequence is the same sequence: the run goes on through it.
			case Seq seq:
				foreach (var item in seq.Items)
					Runs(item, ref before);

				return;

			case Lit lit:
				lit.Before = before;
				before    += lit.Text.Length;

				return;

			case Alt alt:
				foreach (var item in alt.Alts)
				{
					none = 0;
					Runs(item, ref none);
				}

				break;

			case Rep rep:    Runs(rep.Body, ref none); break;
			case Look look:  Runs(look.Body, ref none); break;
			case Atomic one: Runs(one.Body, ref none); break;
		}

		before = 0;
	}

	static void Number(Node node, ref int id)
	{
		node.Id = id++;

		switch (node)
		{
			case Seq seq:
				foreach (var item in seq.Items)
					Number(item, ref id);
				break;
			case Alt alt:
				foreach (var item in alt.Alts)
					Number(item, ref id);
				break;
			case Rep rep:    Number(rep.Body, ref id); break;
			case Look look:  Number(look.Body, ref id); break;
			case Atomic one: Number(one.Body, ref id); break;
			case Guarded g:  Number(g.Call, ref id); break;
		}
	}

	static bool Nullable(Node node, bool[] nulls)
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
			case Strength or Gate or Ceil: return true;
			default:         throw new InvalidOperationException();
		}
	}

	/// <summary>The rules a node can call before anything is certain to have been read.</summary>
	static void Standing(Node node, bool[] nulls, HashSet<int> calls)
	{
		switch (node)
		{
			case Seq seq:
				foreach (var item in seq.Items)
				{
					Standing(item, nulls, calls);

					if (!Nullable(item, nulls))
						break;
				}
				break;
			case Alt alt:
				foreach (var item in alt.Alts)
					Standing(item, nulls, calls);
				break;
			case Rep rep:    Standing(rep.Body, nulls, calls); break;
			case CallN call: calls.Add(call.Rule); break;
			case Guarded g:  calls.Add(g.Call.Rule); break;
			case Look look:  Standing(look.Body, nulls, calls); break;
			case Atomic one: Standing(one.Body, nulls, calls); break;
		}
	}

	public string Show()
	{
		var text = new StringBuilder();

		for (var r = 0; r < Bodies.Count; r++)
			text.Append(Names[r]).Append(Counted[r] ? Marked[r] ? "!" : "*" : "").Append(" = ").Append(Show(Bodies[r], 0)).Append('\n');

		return text.ToString();
	}

	string Show(Node node, int level)
	{
		switch (node)
		{
			case Lit lit:    return "'" + lit.Text + "'";
			case Cls cls:    return "[" + (cls.Negate ? "^" : "") + cls.Chars + "]";
			case Eof:        return "eof";
			case Host host:  return host.Kind == 0 ? "@Still" : host.Kind == 1 ? "@Ws" : "@Op";
			case Seq seq:    return Wrap(string.Join(" & ", seq.Items.Select(item => Show(item, 1))), level > 1);
			case Alt alt:    return Wrap(string.Join(" | ", alt.Alts.Select(item => Show(item, 0))), level > 0);
			case Rep rep:    return Show(rep.Body, 2) + (rep.Min == 0 && rep.Max == 1 ? "?" : rep.Min == 0 && rep.Max == int.MaxValue ? "*" : rep.Min == 1 && rep.Max == int.MaxValue ? "+" : "{" + rep.Min + "," + (rep.Max == int.MaxValue ? "" : rep.Max.ToString(CultureInfo.InvariantCulture)) + "}");
			case CallN call: return Names[call.Rule];
			case Guarded g:  return Names[g.Call.Rule] + "~" + g.Kind;
			case Look look:  return (look.Positive ? "?=" : "?!") + Show(look.Body, 2);
			case Atomic one: return "{ " + Show(one.Body, 0) + " }";
			case Strength s: return (s.Left ? "<<" : ">>") + s.Level.ToString(CultureInfo.InvariantCulture);
			default:         throw new InvalidOperationException();
		}
	}

	static string Wrap(string text, bool wrap)
	{
		return wrap ? "(" + text + ")" : text;
	}
}

/// <summary>What a reading was: a persistent list of events, compared as text.</summary>
sealed class Tr(Tr? prev, int kind, int a, int b, int[]? stand = null)
{
	public readonly Tr? Prev = prev;
	public readonly int Kind = kind;   // 0 enter rule a at b; 1 exit rule a at b; 2 alternative b of node a; 3 served: rule a from b, end in Stand[^1]
	public readonly int A = a;
	public readonly int B = b;
	public readonly int[]? Stand = stand;

	public static string Show(Tr? last)
	{
		var events = new List<Tr>();

		for (var one = last; one != null; one = one.Prev)
			events.Add(one);

		events.Reverse();

		var text = new StringBuilder();

		foreach (var one in events)
			text.Append(one.Kind switch { 0 => "(" + one.A + "@" + one.B, 1 => ")" + one.B, 2 => "|" + one.A + ":" + one.B, _ => "<served " + one.A + "@" + one.B + ">" }).Append(' ');

		return text.ToString();
	}
}

sealed class Outcome
{
	public bool Accepted;
	public int Start = -1;
	public int End = -1;
	public string Derivation = "";
	public int Furthest = -1;
	public string Expected = "";
	public long Steps;
	public bool Gave;       // over the step limit
	public long Cells, Ends, Marks;
	public long Back, Kept;
	public long[] Tripped = [];

	/// <summary>
	/// A refusal by input that ran out: the furthest place is the end of the input, or a literal that begins there
	/// agreed with everything the input had left (the mark of input that ran out, which no way back takes away).
	/// </summary>
	public bool Starved;

	public string Answer => Gave ? "gave up" : (Accepted ? "ok " + Start + ".." + End + " " + Derivation : Starved ? "no starved" : "no") + " far=" + Furthest + " {" + Expected + "}";

	/// <summary>Whether a refusal at the furthest place is one by input that ran out, given the mark.</summary>
	public static bool Ran(int furthest, int mark, int length)
	{
		var at = Math.Max(0, furthest);

		return mark == at + 1 || at >= length;
	}
}

sealed class GaveUp : Exception;

/// <summary>
/// The one place where the generator's parsers and its documentation part: a turn of a repetition that ended where
/// it began. Both readings are kept, so that whichever the owner chooses is a switch and not a redesign.
/// </summary>
static class Semantics
{
	/// <summary>
	/// The documentation's reading (MODEL_LEGACY=1): past the fewest, a turn that ends where it began is not taken,
	/// as a reading that failed, and the turn is asked for its next reading like any other choice over characters;
	/// an option is a repetition like another. The generator's parsers (the default) end the repetition at such a
	/// turn without asking for its other readings, and take an option's turn whatever it read. Everything else is
	/// the generator's either way: the rules cut at once, the count, and the places of refusals.
	/// </summary>
	public static bool Legacy = Environment.GetEnvironmentVariable("MODEL_LEGACY") == "1";

	public static bool EndsWhenStill(Rep rep)
	{
		return Legacy || rep.Max != 1;
	}
}

/// <summary>What a guard asks of what a call read: a function of the call's derivation, so that two readings to one end can be told apart.</summary>
static class Values
{
	/// <summary>Whether the guard holds of the events from <paramref name="last"/> back to, and not with, <paramref name="enter"/>.</summary>
	public static bool Holds(int kind, Tr? last, Tr? enter)
	{
		var events = 0;
		var firsts = 0;

		for (var one = last; one != enter; one = one!.Prev)
		{
			if (one!.Kind == 3)
				throw new InvalidOperationException("a guard was asked of a served call that was not read again");

			events++;

			if (one.Kind == 2 && one.B == 0)
				firsts++;
		}

		return kind switch
		{
			0 => events % 2 == 0,
			1 => events % 3 != 0,
			_ => firsts % 2 == 0,
		};
	}
}

static class Texts
{
	/// <summary>How many characters of a literal the text holds at a place before the first that differs: a literal refuses there, as the generator's parsers say it.</summary>
	public static int Common(string text, int p, string literal)
	{
		var at = 0;

		while (at < literal.Length && p + at < text.Length && text[p + at] == literal[at])
			at++;

		return at;
	}
}

/// <summary>The reference: readings by continuations, as written, with no memo of anything.</summary>
sealed class Reference(Grammar g, string text, long limit)
{
	readonly int _n = text.Length;
	readonly int[] _standPos = new int[g.Bodies.Count];
	readonly int[] _standCnt = new int[g.Bodies.Count];
	long _steps;
	int _furthest = -1;
	readonly SortedSet<int> _expected = [];
	int _looking;

	// The mark of input that ran out, and how many negative looks are open: nothing is marked inside one.
	int _out;
	int _negating;

	// The strength the rule being read is read at, and the one its last operand was read at.
	int _power;
	int _ceiling = Grammar.NoCeiling;

	/// <summary>
	/// The other sentence for a guard: it is shown the first reading of each place its call ends at, and no later
	/// reading that ends there. The memo answers so by itself; the parser without one would have to be made to.
	/// </summary>
	public bool FirstOfEachEnd;

	/// <summary>How many readings a guard was asked of, and how many of them it refused.</summary>
	public long Asked, Refused;

	public const int EndWanted = 1_000_000;

	public Outcome Parse()
	{
		var outcome = new Outcome();

		try
		{
			Tr? last = null;
			var end  = -1;

			var ok = Call(g.Root, 0, null, (e, tr) =>
			{
				if (e != _n)
				{
					Record(e, EndWanted);

					return false;
				}

				end  = e;
				last = tr;

				return true;
			});

			outcome.Accepted = ok;
			outcome.Starved  = !ok && Outcome.Ran(_furthest, _out, _n);

			if (ok)
			{
				outcome.Start      = 0;
				outcome.End        = end;
				outcome.Derivation = Tr.Show(last);
			}
		}
		catch (GaveUp)
		{
			outcome.Gave = true;
		}

		outcome.Furthest = _furthest;
		outcome.Expected = string.Join(",", _expected);
		outcome.Steps    = _steps;

		return outcome;
	}

	void Record(int p, int what)
	{
		if (_looking > 0)
			return;

		if (p > _furthest)
		{
			_furthest = p;
			_expected.Clear();
		}

		if (p == _furthest)
			_expected.Add(what);
	}

	/// <summary>A refusal that names nothing (a negative look, an entry cut): the place alone is told, as the generator's parsers tell it.</summary>
	void Place(int p)
	{
		if (_looking > 0)
			return;

		if (p > _furthest)
		{
			_furthest = p;
			_expected.Clear();
		}
	}

	bool Call(int rule, int p, Tr? tr, Func<int, Tr?, bool> k, int power = 0)
	{
		var sp = _standPos[rule];
		var sc = _standCnt[rule];
		var op = _power;
		var oc = _ceiling;

		if (g.Counted[rule])
		{
			if (sp == p + 1)
			{
				// Cut at once where the rule is marked; else counted, one deeper than the input left plus one fails.
				if (g.Marked[rule] || sc > _n - p)
				{
					Place(p);

					return false;
				}

				_standCnt[rule] = sc + 1;
			}
			else
			{
				_standPos[rule] = p + 1;
				_standCnt[rule] = 1;
			}
		}

		var ip = _standPos[rule];
		var ic = _standCnt[rule];

		_power   = power;
		_ceiling = Grammar.NoCeiling;

		var ok = Run(g.Exec[rule], p, new Tr(tr, 0, rule, p), (e, t) =>
		{
			var ceiling = _ceiling;

			_standPos[rule] = sp;
			_standCnt[rule] = sc;
			_power          = op;
			_ceiling        = oc;

			if (k(e, new Tr(t, 1, rule, e)))
				return true;

			_standPos[rule] = ip;
			_standCnt[rule] = ic;
			_power          = power;
			_ceiling        = ceiling;

			return false;
		});

		if (!ok)
		{
			_standPos[rule] = sp;
			_standCnt[rule] = sc;
			_power          = op;
			_ceiling        = oc;
		}

		return ok;
	}

	bool Run(Node node, int p, Tr? tr, Func<int, Tr?, bool> k)
	{
		if (++_steps > limit)
			throw new GaveUp();

		switch (node)
		{
			case Lit lit:
				if (p + lit.Text.Length <= _n && string.CompareOrdinal(text, p, lit.Text, 0, lit.Text.Length) == 0)
					return k(p + lit.Text.Length, tr);

				// The input ran out while the literal agreed: marked where the run of literals began, outside every negative look.
				if (p + Texts.Common(text, p, lit.Text) == _n && _negating == 0 && p - lit.Before + 1 > _out)
					_out = p - lit.Before + 1;

				Record(p + Texts.Common(text, p, lit.Text), node.Id);

				return false;

			case Strength:
				return k(p, tr);

			case Gate gate:
				return gate.Level >= _power && gate.Level < _ceiling && k(p, tr);

			case Ceil ceil:
			{
				var before = _ceiling;

				_ceiling = ceil.To;

				if (k(p, tr))
					return true;

				_ceiling = before;

				return false;
			}

			case Cls cls:
				if (p < _n && cls.Chars.Contains(text[p]) != cls.Negate)
					return k(p + 1, tr);

				Record(p, node.Id);

				return false;

			case Eof:
				if (p == _n)
					return k(p, tr);

				Record(p, node.Id);

				return false;

			case Host host:
				switch (host.Kind)
				{
					case 0: return k(p, tr);
					case 1:
						var q = p;

						while (q < _n && text[q] == ' ')
							q++;

						return k(q, tr);
					default:
						if (p < _n && (text[p] == '+' || text[p] == '-'))
							return k(p + 1, tr);

						return false;
				}

			case Seq seq:
				return RunSeq(seq, 0, p, tr, k);

			case Alt alt:
				for (var i = 0; i < alt.Alts.Length; i++)
					if (Run(alt.Alts[i], p, new Tr(tr, 2, alt.Id, i), k))
						return true;

				return false;

			case Rep rep:
				return RunRep(rep, p, 0, tr, k);

			case CallN call:
				return Call(call.Rule, p, tr, k, call.Power);

			case Guarded guarded:
			{
				var shown = FirstOfEachEnd ? new HashSet<int>() : null;

				return Call(guarded.Call.Rule, p, tr, (e, t) =>
				{
					if (shown != null && !shown.Add(e))
						return false;

					Asked++;

					if (!Values.Holds(guarded.Kind, t, tr))
					{
						Refused++;
						Place(e);

						return false;
					}

					return k(e, t);
				});
			}

			case Look look:
			{
				_looking++;

				if (!look.Positive)
					_negating++;

				var ok = Run(look.Body, p, tr, static (_, _) => true);

				_looking--;

				if (!look.Positive)
					_negating--;

				// A look that refuses names nothing: its place alone is told.
				if (ok != look.Positive)
					Place(p);

				return ok == look.Positive && k(p, tr);
			}

			case Atomic one:
			{
				var end  = -1;
				Tr? last = null;

				if (!Run(one.Body, p, tr, (e, t) => { end = e; last = t; return true; }))
					return false;

				return k(end, last);
			}

			default:
				throw new InvalidOperationException();
		}
	}

	bool RunSeq(Seq seq, int index, int p, Tr? tr, Func<int, Tr?, bool> k)
	{
		if (index == seq.Items.Length)
			return k(p, tr);

		return Run(seq.Items[index], p, tr, (e, t) => RunSeq(seq, index + 1, e, t, k));
	}

	bool RunRep(Rep rep, int p, int count, Tr? tr, Func<int, Tr?, bool> k)
	{
		if (count < rep.Max)
		{
			var start = p;
			var stood = false;

			if (Run(rep.Body, p, tr, (e, t) =>
			{
				// Past the fewest, a turn that ends where it began is not taken and ends the repetition: its other
				// readings are not asked for. The search of the turn is stopped here, and the repetition is left
				// below. An option's one turn is a turn whatever it read.
				if (e == start && count >= rep.Min && Semantics.EndsWhenStill(rep))
				{
					if (Semantics.Legacy)
						return false;

					stood = true;

					return true;
				}

				return RunRep(rep, e, count + 1, t, k);
			}))
			{
				if (!stood)
					return true;

				// Left where the turn began, with nothing of the turn kept.
				return k(p, tr);
			}
		}

		return count >= rep.Min && k(p, tr);
	}
}

/// <summary>What is remembered of one rule entered at one place under one count state.</summary>
sealed class Cell(int rule, int start, string kappa)
{
	public readonly int Rule = rule;
	public readonly int Start = start;
	public readonly string Kappa = kappa;
	public readonly List<int> Ends = [];
	public readonly Dictionary<int, int> Index = [];
	public bool Complete;
	public bool Claimed;
	public long Returns;
	public HashSet<(long, long)>? Marks;

	/// <summary>The strength in the cell's key.</summary>
	public int Power;

	/// <summary>An answer of the rule was not kept (the memo was over its limit): the list is never called complete.</summary>
	public bool Lost;
}

/// <summary>A frame of what is still to be read: persistent, so that a way back holds it as it was.</summary>
sealed class K
{
	public int Kind;        // 0 done, 1 sequence, 2 repetition, 3 call, 4 look, 5 atomic
	public Node? Node;
	public int Index;       // sequence: next item; repetition: turns read
	public int Start;       // repetition: where the turn began; call: where the rule began; look/atomic: height of the ways
	public K? Next;
	public int[]? Saved;    // call: the counts as they were before it
	public Cell? Cell;      // call: what it generates into, null where it is read plainly
	public int Gen = -1;    // call: where its sentinel is among the ways
	public Cell? Outer;     // call: the cell the caller generates into
	public int Exit = -1;   // repetition: where the way out pushed before this turn is among the ways, -1 where none was
	public Tr? Enter;       // guard: the events as they were before its call
	public int Wanted = -1; // done: the end a rebuilt reading must have
	public int Power;       // call: the caller's strength
	public int Ceiling;     // call: the caller's ceiling
}

sealed class Entry
{
	public int Kind;        // 0 choice, 1 repetition exit, 2 look, 3 atomic, 4 generator, 5 serving, 6 mark
	public int P;
	public K? K;
	public int[] Stand = [];
	public Tr? Tr;
	public int Look;
	public int Negating;
	public bool Inner;
	public int Power;
	public int Ceiling;
	public Cell? Cur;
	public Node? Node;
	public int Aux;         // choice: the next alternative; generator: delivered; serving: index
	public Cell? Cell;
	public (long, long) Sig;
	public long Returns;
	public bool Would;
}

/// <summary>The machine: ways back on a stack, popped where a reading fails; plain, or with the memo.</summary>
sealed class Machine(Grammar g, string text, bool armed, long limit)
{
	readonly int _n = text.Length;
	readonly List<Entry> _ways = [];
	Dictionary<(int, int, string, int), Cell> _cells = [];
	HashSet<(long, long, string, int)> _failed = [];

	// The mark of input that ran out: a maximum that no way back takes away. Nothing is marked inside a negative look.
	int _out;
	int _negating;
	bool _inner;   // whether the innermost open look is a negative one (for a variant that reads the wrong scope)

	// The strength the rule being read is read at, and the one its last operand was read at.
	int _power;
	int _ceiling = Grammar.NoCeiling;

	// The marks of the cells of one rule from one place, whatever else is in their keys (the variant "marksbyrule").
	readonly Dictionary<(int, int), HashSet<(long, long)>> _marksByRule = [];

	// A served call read again for its derivation: the end its reading must have, the places found to lead to no
	// reading with that end, and whether the next rule entered is the one read again (read, not served).
	int _wanted = -1;
	HashSet<(long, long)>? _wantedFailed;
	HashSet<(long, long)>? _wantedOfAll;   // the control "wantedshared": one set for every reading-again of a reading
	Dictionary<(int, int), HashSet<(long, long)>>? _wantedByRule;
	bool _readNext;
	long _steps;
	int _furthest = -1;
	readonly SortedSet<int> _expected = [];

	// What is being read.
	int _p;
	K? _k;
	int[] _stand = new int[g.Bodies.Count * 2];
	Tr? _tr;
	int _look;
	Cell? _cur;

	public bool Rebuild = true;
	public bool DedupOnly;   // armed without the marks inside a rule: for the positive control

	/// <summary>
	/// The most cells, answers and marks kept together, or -1 where there is no most. Past it nothing more is
	/// remembered and the reading goes on: what is kept still answers, a call with no cell is read plainly, an answer
	/// that is not kept is handed on all the same, and no list that lost one is ever called complete.
	/// </summary>
	public long Cap = -1;

	/// <summary>Whether the marks of a reading-again are kept once the memo is over its limit (they are dropped when its search ends).</summary>
	public bool CapWanted = true;

	long _kept;

	bool Full => Cap >= 0 && _kept >= Cap;

	/// <summary>How much was remembered at the most: cells, answers and marks.</summary>
	public long Kept => _kept;

	/// <summary>
	/// The work that went back over text: where a way back is taken, how far the position went back, plus one.
	/// What the reading is armed by where it passes a budget.
	/// </summary>
	public long Back;

	/// <summary>The steps at which <see cref="Back"/> first passed each budget asked for (<see cref="Budgets"/>), -1 where it never did.</summary>
	public long[] Tripped = [];

	public long[] Budgets = [];

	/// <summary>How a served call is read again: bounded (by what is remembered, with marks by the wanted end), or plainly.</summary>
	public bool RebuildPlain = Environment.GetEnvironmentVariable("MODEL_REBUILD") == "plain";

	/// <summary>One ingredient of the memo left out, to see that the differential tells: the control of the differential itself.</summary>
	public static string Broken = Environment.GetEnvironmentVariable("MODEL_BREAK") ?? "";

	/// <summary>How often each path of the memo was taken, over every machine: that a differential reached them at all.</summary>
	// The Critic's probes: how often a maker was exhausted with a longer list, with the list not yet called complete, with
	// an answer lost; an answer appended to a list after that event; a mark nothing came through that another strength
	// had set, and what came of the reading it would have cut.
	public static long GrowthEnd, GrowthEndIncomplete, GrowthEndLost, AppendAfterGrowthEnd, PowerWouldCut, PowerCameThrough, PowerNothing;

	readonly Dictionary<(long, long, string, int), int> _failedByPower = [];

	/// <summary>Cells made, and calls refused from a list that is complete and empty.</summary>
	public static long CellsMade, ServedNone;

	public static long ServedFirst, ServedNext, SwitchedAtReturn, SwitchedAtEnd, ServedThenRead, Duplicates, CutByCell, CutByPlace, Completed, CutByCount, RereadCount, CutByWanted;

	public Outcome Parse()
	{
		return Guarded(() => From(0, whole: true));
	}

	/// <summary>What was remembered, for an oracle to hold to the sets of ends.</summary>
	public IEnumerable<Cell> AllCells => _cells.Values;

	/// <summary>The first place the root reads from, trying each start in turn: what is remembered is kept across the starts.</summary>
	public Outcome Find()
	{
		return Guarded(() =>
		{
			for (var start = 0; start <= _n; start++)
			{
				var one = From(start, whole: false);

				if (one.Accepted)
					return one;
			}

			return new Outcome();
		});
	}

	Outcome Guarded(Func<Outcome> read)
	{
		Outcome outcome;

		try
		{
			outcome = read();
		}
		catch (GaveUp)
		{
			outcome = new Outcome { Gave = true };
		}

		outcome.Furthest = _furthest;
		outcome.Starved  = !outcome.Accepted && !outcome.Gave && Outcome.Ran(_furthest, _out, _n);
		outcome.Expected = string.Join(",", _expected);
		outcome.Steps    = _steps;
		outcome.Cells    = _cells.Count;
		outcome.Ends     = _cells.Values.Sum(static cell => (long)cell.Ends.Count);
		outcome.Marks    = _cells.Values.Sum(static cell => (long)(cell.Marks?.Count ?? 0)) + _failed.Count;
		outcome.Back     = Back;
		outcome.Tripped  = Tripped;
		outcome.Kept     = _kept;

		return outcome;
	}

	Outcome From(int start, bool whole)
	{
		_ways.Clear();
		_p     = start;
		_stand = new int[g.Bodies.Count * 2];
		_tr    = null;
		_look  = 0;
		_cur   = null;
		_k     = new K { Kind = 0, Index = whole ? 1 : 0 };

		_negating = 0;
		_inner    = false;
		_power    = 0;
		_ceiling  = Grammar.NoCeiling;

		var outcome = new Outcome();

		if (Run(Calling(g.Root)))
		{
			outcome.Accepted   = true;
			outcome.Start      = start;
			outcome.End        = _p;
			outcome.Derivation = Tr.Show(Rebuild ? Expanded(_tr) : _tr);
		}

		return outcome;
	}

	/// <summary>The events after a point, served calls written out: what a guard is asked of.</summary>
	Tr? ExpandedSince(Tr? last, Tr? enter)
	{
		Tr? tail = null;
		var events = new List<Tr>();

		for (var one = last; one != enter; one = one!.Prev)
			events.Add(one!);

		events.Reverse();

		foreach (var one in events)
			tail = new Tr(tail, one.Kind, one.A, one.B, one.Stand);

		return Expanded(tail);
	}

	/// <summary>Served calls written out: each is the first reading of its rule from its place that ends where it was served to.</summary>
	Tr? Expanded(Tr? last)
	{
		var events = new List<Tr>();

		for (var one = last; one != null; one = one.Prev)
			events.Add(one);

		events.Reverse();

		Tr? built = null;

		foreach (var one in events)
		{
			if (one.Kind != 3)
			{
				built = new Tr(built, one.Kind, one.A, one.B);

				continue;
			}

			var stand = one.Stand!;
			var end   = stand[^1];
			var power = stand[^2];
			var sub   = new Machine(g, text, armed: !RebuildPlain, limit - _steps) { Rebuild = false, RebuildPlain = RebuildPlain };

			// Read again with what is remembered: the rules it calls are served as they were, and read again in their turn.
			if (!RebuildPlain)
			{
				sub._cells       = _cells;
				sub._failed      = _failed;
				sub._wantedOfAll  = _wantedOfAll ??= [];
				sub._wantedByRule = _wantedByRule ??= [];
				sub.Cap          = Cap;
				sub.CapWanted    = CapWanted;
				sub._kept        = _kept;
			}

			var read  = sub.Reread(one.A, one.B, stand.AsSpan(0, stand.Length - 2).ToArray(), end, power);

			RereadCount++;

			_steps += sub._steps;
			_kept   = Math.Max(_kept, sub._kept);

			if (read == null)
				throw new InvalidOperationException($"a served reading of rule {one.A} from {one.B} to {end} was not found again");

			if (!RebuildPlain)
				read = Expanded(read);

			var inner = new List<Tr>();

			for (var at = read; at != null; at = at.Prev)
				inner.Add(at);

			inner.Reverse();

			foreach (var at in inner)
				built = new Tr(built, at.Kind, at.A, at.B);
		}

		return built;
	}

	/// <summary>The first reading of a rule from a place that ends at a given place, read plainly and recording nothing.</summary>
	Tr? Reread(int rule, int start, int[] stand, int end, int power)
	{
		_ways.Clear();
		_p     = start;
		_stand = stand;
		_tr    = null;
		_look  = armed ? 0 : 1;
		_cur   = null;
		_k     = new K { Kind = 0, Wanted = Broken == "rereadfirst" ? -2 : end };

		_negating = 0;
		_inner    = false;
		_power    = 0;
		_ceiling  = Grammar.NoCeiling;

		if (armed)
		{
			_wanted       = end;
			_wantedFailed = Broken == "wantedshared" ? _wantedOfAll! : [];

			// (A variant: one set for every reading-again of the rule from the place, whatever end it has to reach.)
			if (Broken == "wantedbyrule" && !_wantedByRule!.TryGetValue((rule, start), out _wantedFailed))
				_wantedByRule[(rule, start)] = _wantedFailed = [];
			_readNext     = true;
		}

		return Run(Calling(rule, power)) ? _tr : null;
	}

	static CallN Calling(int rule, int power = 0)
	{
		return new CallN(rule) { Id = -1, Power = power };
	}

	/// <summary>
	/// The class a cell or a mark is kept in by where it was read: outside every look, inside a look, inside a
	/// negative look. Inside a negative look nothing marks that the input ran out, so what is read there is not what
	/// is read elsewhere, even inside another look.
	/// </summary>
	static int Class(int look, int negating, bool inner)
	{
		if (look == 0 || Broken == "nolook")
			return 0;

		return Broken switch
		{
			"nonegclass" => 1,
			"neginner"   => inner ? 2 : 1,
			_            => negating > 0 ? 2 : 1,
		};
	}

	/// <summary>The strength in a cell's key: the one the call reads the rule at.</summary>
	int KeyPower(Node call)
	{
		var one = (CallN)call;

		return Broken switch
		{
			"nostrength"       => 0,
			"strengthcoarse"   => Math.Min(one.Power, 1),
			"strengthoffbyone" => one.Bumped ? one.Power - 1 : one.Power,
			"strengthcaller"   => _power,
			_                  => one.Power,
		};
	}

	/// <summary>The counts in a cell's key, as a variant reads them.</summary>
	static int KeyCount(int count)
	{
		return Broken switch
		{
			"kappacoarse"   => Math.Min(count, 1),
			"kappaoffbyone" => Math.Max(0, count - 1),
			_               => count,
		};
	}

	/// <summary>How far the turns of a repetition are counted in a mark's key.</summary>
	static int CountClass(Rep rep, int count)
	{
		var most = rep.Max == int.MaxValue ? rep.Min : rep.Max;

		if (Broken == "countclassoff")
			most = Math.Max(0, most - 1);

		return Math.Min(count, most);
	}

	void Record(int p, int what)
	{
		if (_look > 0)
			return;

		if (p > _furthest)
		{
			_furthest = p;
			_expected.Clear();
		}

		if (p == _furthest)
			_expected.Add(what);
	}

	/// <summary>A refusal that names nothing (a negative look, an entry cut): the place alone is told, as the generator's parsers tell it.</summary>
	void Place(int p)
	{
		if (_look > 0)
			return;

		if (p > _furthest)
		{
			_furthest = p;
			_expected.Clear();
		}
	}

	string Kappa(int rule, int p, int[] stand)
	{
		if (!g.Counted[rule])
			return "";

		var text = new StringBuilder();

		foreach (var one in g.ComponentRules[g.Component[rule]])
			if (Broken != "kappaself" || one == rule)
				text.Append(KeyCount(stand[one * 2] == p + 1 ? stand[one * 2 + 1] : 0)).Append(',');

		return text.ToString();
	}

	/// <summary>Runs from a node to an answer: true where the reading was accepted, false where nothing is left to try.</summary>
	bool Run(Node first)
	{
		var node    = first;
		var running = true;   // a node is to be read; otherwise a frame is returned to

		while (true)
		{
			if (++_steps > limit)
				throw new GaveUp();

			if (running)
			{
				switch (node)
				{
					case Lit lit:
						if (_p + lit.Text.Length <= _n && string.CompareOrdinal(text, _p, lit.Text, 0, lit.Text.Length) == 0)
						{
							_p     += lit.Text.Length;
							running = false;

							continue;
						}

						// The input ran out while the literal agreed: marked where the run of literals began, outside every negative look.
						if (_p + Texts.Common(text, _p, lit.Text) == _n && (_negating == 0 || Broken == "markinnegative") && _p - lit.Before + 1 > _out)
							_out = _p - lit.Before + 1;

						Record(_p + Texts.Common(text, _p, lit.Text), node.Id);

						break;

					case Strength:
						running = false;

						continue;

					case Gate gate:
						if (gate.Level >= _power && gate.Level < _ceiling)
						{
							running = false;

							continue;
						}

						break;

					case Ceil ceil:
						_ceiling = ceil.To;
						running  = false;

						continue;

					case Cls cls:
						if (_p < _n && cls.Chars.Contains(text[_p]) != cls.Negate)
						{
							_p++;
							running = false;

							continue;
						}

						Record(_p, node.Id);

						break;

					case Eof:
						if (_p == _n)
						{
							running = false;

							continue;
						}

						Record(_p, node.Id);

						break;

					case Host host:
						if (host.Kind == 0)
						{
							running = false;

							continue;
						}

						if (host.Kind == 1)
						{
							while (_p < _n && text[_p] == ' ')
								_p++;

							running = false;

							continue;
						}

						if (_p < _n && (text[_p] == '+' || text[_p] == '-'))
						{
							_p++;
							running = false;

							continue;
						}

						break;

					case Seq seq:
						if (seq.Items.Length == 0)
						{
							running = false;

							continue;
						}

						_k   = new K { Kind = 1, Node = seq, Index = 1, Next = _k };
						node = seq.Items[0];

						continue;

					case Alt alt:
						if (alt.Alts.Length > 1)
							Push(new Entry { Kind = 0, Node = alt, Aux = 1 });

						_tr  = new Tr(_tr, 2, alt.Id, 0);
						node = alt.Alts[0];

						continue;

					case Rep rep:
						if (Turn(rep, 0, _k, ref node))
							continue;

						running = false;

						continue;

					case CallN call:
					{
						var entered = Enter(call.Rule, ref node);

						if (entered == 1)
							continue;

						if (entered == 2)
						{
							running = false;

							continue;
						}

						break;
					}

					case Guarded guarded:
						_k   = new K { Kind = 6, Node = guarded, Enter = _tr, Next = _k };
						node = guarded.Call;

						continue;

					case Look look:
						Push(new Entry { Kind = 2, Node = look });
						_k = new K { Kind = 4, Node = look, Start = _ways.Count - 1, Next = _k };
						_look++;
						_inner = !look.Positive;

						if (!look.Positive)
							_negating++;

						node = look.Body;

						continue;

					case Atomic one:
						Push(new Entry { Kind = 3 });
						_k   = new K { Kind = 5, Node = one, Start = _ways.Count - 1, Next = _k };
						node = one.Body;

						continue;

					default:
						throw new InvalidOperationException();
				}

				// Failed.
				var resumed = Fail(ref node);

				if (resumed == 0)
					return false;

				running = resumed == 1;

				continue;
			}

			// A frame is returned to, at _p.
			var k = _k!;

			switch (k.Kind)
			{
				case 0:
					// (The variant "rereadfirst": a served call is read again to wherever its first reading ends.)
					if (k.Wanted == -2 || (k.Wanted >= 0 ? _p == k.Wanted : k.Index == 0 || _p == _n))
						return true;

					if (k.Wanted == -1)
						Record(_p, Reference.EndWanted);

					break;

				case 1:
				{
					var seq = (Seq)k.Node!;

					// Where what was just read can be read in more than one way, this place can be reached again.
					if (armed && !DedupOnly && seq.Items[k.Index - 1] is Alt or Rep or CallN &&
						!(_cur != null ? Arrive(seq.Id, k.Index, k.Next) : _wanted < 0 || ArriveWanted(seq.Id, k.Index, k.Next)))
						break;

					if (k.Index == seq.Items.Length)
					{
						_k = k.Next;

						continue;
					}

					_k      = new K { Kind = 1, Node = seq, Index = k.Index + 1, Next = k.Next };
					node    = seq.Items[k.Index];
					running = true;

					continue;
				}

				case 2:
				{
					var rep = (Rep)k.Node!;

					// Past the fewest, a turn that ends where it began is not taken and ends the repetition: what it
					// opened goes, the way out its head pushed with it, and the repetition is left where the turn
					// began. Its other readings are not asked for. An option's one turn is a turn whatever it read.
					if (_p == k.Start && k.Index >= rep.Min && Semantics.EndsWhenStill(rep))
					{
						if (Semantics.Legacy)
							break;

						var way = _ways[k.Exit];

						Drop(k.Exit, "turn");
						Restore(way);

						continue;
					}

					var count = k.Index + 1;

					var head = -1 - (Broken is "nocountclass" or "countclasshead" ? 0 : CountClass(rep, count));

					if (armed && !DedupOnly && !(_cur != null ? Arrive(rep.Id, head, k.Next) : _wanted < 0 || ArriveWanted(rep.Id, Broken == "wantedcoarse" ? -1 : head, k.Next)))
						break;

					if (Turn(rep, count, k.Next, ref node))
					{
						running = true;

						continue;
					}

					continue;
				}

				case 3:
				{
					var rule = ((CallN)k.Node!).Rule;

					if (k.Cell is { } cell)
					{
						var gen = _ways[k.Gen];

						cell.Returns++;

						// Another reading of the same entry added answers since this one last delivered: it is served them.
						if (cell.Ends.Count > gen.Aux && Broken is not ("nogrowth" or "nogrowthreturn"))
						{
							var delivered = gen.Aux;

							SwitchedAtReturn++;
							_ways.RemoveRange(k.Gen, _ways.Count - k.Gen);
							Restore(gen);
							Push(new Entry { Kind = 5, Cell = cell, Aux = delivered, Node = k.Node });
							Serve(cell, delivered, k.Node!);

							continue;
						}

						// An answer already delivered: the reading after it would be the one read before.
						if (cell.Index.ContainsKey(_p))
						{
							Duplicates++;

							break;
						}

						if (Full)
						{
							// Not kept, and handed on all the same: the list has lost an answer and is never complete.
							cell.Lost = true;
						}
						else
						{
							if (cell.Claimed)
								AppendAfterGrowthEnd++;

							cell.Index[_p] = cell.Ends.Count;
							cell.Ends.Add(_p);
							gen.Aux++;
							_kept++;

							if (Broken == "eager")
								cell.Complete = true;
						}
					}

					_stand   = k.Saved!;
					_tr      = new Tr(_tr, 1, rule, _p);
					_cur     = k.Outer;
					_power   = k.Power;
					_ceiling = k.Ceiling;
					_k       = k.Next;

					continue;
				}

				case 4:
				{
					// The look's body read: what it opened is dropped, and the look answers.
					var look = (Look)k.Node!;
					var mark = _ways[k.Start];

					Drop(k.Start, "look");
					Restore(mark);

					if (look.Positive)
						continue;

					Place(_p);

					break;
				}

				case 6:
				{
					// The call answered: the guard is asked of what it read. A call that was served is read again for
					// it, within bounds: that is the first reading that ends here, and the only one the guard is shown.
					var guarded = (Guarded)k.Node!;
					var read    = armed ? ExpandedSince(_tr, k.Enter) : _tr;

					if (!Values.Holds(guarded.Kind, read, armed ? null : k.Enter))
					{
						Place(_p);

						break;
					}

					_k = k.Next;

					continue;
				}

				default:
					// The group read: the ways it opened are dropped, and what it read stands.
					Drop(k.Start, "group");
					_k = k.Next;

					continue;
			}

			var again = Fail(ref node);

			if (again == 0)
				return false;

			running = again == 1;
		}
	}

	/// <summary>A turn of a repetition begun, or the repetition left: true where a node is to be read.</summary>
	bool Turn(Rep rep, int count, K? outer, ref Node node)
	{
		if (count < rep.Max)
		{
			var exit = -1;

			if (count >= rep.Min)
			{
				var saved = _k;

				_k = outer;
				Push(new Entry { Kind = 1 });
				_k   = saved;
				exit = _ways.Count - 1;
			}

			_k   = new K { Kind = 2, Node = rep, Index = count, Start = _p, Next = outer, Exit = exit };
			node = rep.Body;

			return true;
		}

		_k = outer;

		return false;
	}

	/// <summary>
	/// A place inside the rule that is read again for its derivation: false where nothing from here ends where the
	/// reading has to. Kept for this one reading-again, so nothing of who called the rule is in it.
	/// </summary>
	bool ArriveWanted(int slot, int index, K? rest)
	{
		var sig = Signature(slot, index, rest);

		if (Broken == "wantedcoarse")
			sig = (sig.Item1, (long)_p << 32);



		// The reading-again's marks without the bit "a turn began here", the counts kept.
		if (Broken == "wantednoturn")
		{
			long state = 17;

			for (var up = rest; up != null && up.Kind != 3; up = up.Next)
				if (up.Kind == 2)
				{
					var rep = (Rep)up.Node!;

					state = state * 31 + Math.Min(up.Index, rep.Max == int.MaxValue ? rep.Min : rep.Max);
				}

			sig = (sig.Item1, ((long)_p << 32) ^ (state * 31 + _ceiling));
		}

		if (_wantedFailed!.Contains(sig))
		{
			CutByWanted++;

			return false;
		}

		Push(new Entry { Kind = Full && !CapWanted ? 8 : 7, Sig = sig });

		return true;
	}

	/// <summary>What the rest of a rule's body is told at a place: the place, the position, and the state of the repetitions around it.</summary>
	(long, long) Signature(int slot, int index, K? rest)
	{
		// The turns of the repetitions around it, as far as they are counted, and whether a turn began here.
		long state = 17;
		var inner  = true;

		for (var up = rest; up != null && up.Kind != 3; up = up.Next)
			if (up.Kind == 2)
			{
				var rep = (Rep)up.Node!;

				// (Variants: the count of the innermost repetition alone; whether a turn began here, of the innermost alone.)
				if (Broken != "nocountclass" && (inner || Broken != "countclassinner"))
					state = state * 31 + CountClass(rep, up.Index);

				if (Broken != "noturnbit" && (inner || Broken != "turnbitinner"))
					state = state * 31 + (up.Start == _p ? 1 : 0);

				inner = false;
			}

		// The strength the rule's last operand was read at: a step is entered by it.
		if (Broken != "noceiling")
			state = state * 31 + (Broken == "ceilingcoarse" ? _ceiling < Grammar.NoCeiling ? 1 : 0 : _ceiling);

		return (((long)slot << 32) | (uint)(index + 1_000_000), ((long)_p << 32) ^ state);
	}

	/// <summary>A place inside a rule that more than one way can lead to: false where everything from here was read already.</summary>
	bool Arrive(int slot, int index, K? rest)
	{
		var cell = _cur!;
		var sig  = Signature(slot, index, rest);

		// Everything from here was read, and what it answered is in the cell: a reading did come through here.
		if (MarksOf(cell, make: false) is { } marks && marks.Contains(sig))
		{
			if (Broken != "notaint" && (Broken != "taintnotstart" || _p != cell.Start))
				cell.Returns++;

			CutByCell++;

			return false;
		}

		if (_failed.Contains((sig.Item1, sig.Item2, PlaceKappa(cell, _p), PlaceClass(cell, _look, _negating, _inner))))
		{
			CutByPlace++;

			return false;
		}

		var would = _failedByPower.TryGetValue((sig.Item1, sig.Item2, PlaceKappa(cell, _p), PlaceClass(cell, _look, _negating, _inner) & 3), out var power) && power != cell.Power;

		if (would)
			PowerWouldCut++;

		Push(new Entry { Kind = Full ? 8 : 6, Cell = cell, Sig = sig, Returns = cell.Returns, Would = would });

		return true;
	}

	/// <summary>The marks of a cell: its own, or (a variant) those of every cell of its rule from its place.</summary>
	HashSet<(long, long)>? MarksOf(Cell cell, bool make)
	{
		if (Broken == "marksbyrule")
		{
			if (!_marksByRule.TryGetValue((cell.Rule, cell.Start), out var shared) && make)
				_marksByRule[(cell.Rule, cell.Start)] = shared = [];

			return shared;
		}

		if (make)
			cell.Marks ??= [];

		return cell.Marks;
	}

	/// <summary>The count state in the key of a mark nothing came through: the entry's own, at the entry's own start.</summary>
	static string PlaceKappa(Cell cell, int p)
	{
		if (p != cell.Start || Broken == "nokappaplace")
			return "";

		// (A variant: whether the rule stands at all, not how deep.)
		return Broken == "kappaplacecoarse" ? cell.Kappa.Replace("0", "", StringComparison.Ordinal).Trim(',').Length > 0 ? "s" : "" : cell.Kappa;
	}

	/// <summary>The class and the strength in the key of a mark nothing came through.</summary>
	static int PlaceClass(Cell cell, int look, int negating, bool inner)
	{
		// (Variants: the class of a look in the cells' keys and not in these marks'; the strength likewise.)
		var kind = Broken == "nolookplace" ? 0 : Class(look, negating, inner);

		return kind | (Broken == "noplacepower" ? 0 : cell.Power) << 2;
	}

	/// <summary>A rule entered: 1 where its body is to be read, 2 where an answer was served, 0 where it failed.</summary>
	int Enter(int rule, ref Node node)
	{
		var call = node;

		if (!armed || _readNext)
		{
			_readNext = false;

			return Begin(rule, null, call, ref node) ? 1 : 0;
		}

		var power = KeyPower(call);
		var key   = (rule, _p, Broken == "nokappa" ? "" : Kappa(rule, _p, _stand), Class(_look, _negating, _inner) | power << 2);

		if (!_cells.TryGetValue(key, out var cell))
		{
			// Over the limit nothing new is remembered: the rule is read as it would be without the memo.
			if (Full)
				return Begin(rule, null, call, ref node) ? 1 : 0;

			_cells[key] = cell = new Cell(rule, _p, key.Item3) { Power = power };
			_kept++;
			CellsMade++;
		}

		if (cell.Ends.Count > 0)
		{
			ServedFirst++;
			Push(new Entry { Kind = 5, Cell = cell, Aux = 0, Node = call });
			Serve(cell, 0, call);

			return 2;
		}

		if (cell.Complete)
		{
			ServedNone++;

			return 0;
		}

		return Begin(rule, cell, call, ref node) ? 1 : 0;
	}

	/// <summary>A rule's body begun, generating into a cell where it is given one: false where the entry is cut.</summary>
	bool Begin(int rule, Cell? cell, Node call, ref Node node)
	{
		var saved = _stand;

		if (g.Counted[rule])
		{
			var sp = _stand[rule * 2];
			var sc = _stand[rule * 2 + 1];

			if (sp == _p + 1)
			{
				if (g.Marked[rule] || sc > _n - _p)
				{
					if (cell != null)
						cell.Complete = true;

					CutByCount++;
					Place(_p);

					return false;
				}

				_stand = (int[])_stand.Clone();
				_stand[rule * 2 + 1] = sc + 1;
			}
			else
			{
				_stand = (int[])_stand.Clone();
				_stand[rule * 2]     = _p + 1;
				_stand[rule * 2 + 1] = 1;
			}
		}

		var gen = -1;

		if (cell != null)
		{
			var entered = _stand;

			_stand = saved;
			Push(new Entry { Kind = 4, Cell = cell, Aux = cell.Ends.Count, Node = call });
			_stand = entered;
			gen    = _ways.Count - 1;
		}

		_k   = new K { Kind = 3, Node = call, Start = _p, Next = _k, Saved = saved, Cell = cell, Gen = gen, Outer = _cur, Power = _power, Ceiling = _ceiling };
		_tr  = new Tr(_tr, 0, rule, _p);
		_cur = cell;
		node = g.Exec[rule];

		_power   = ((CallN)call).Power;
		_ceiling = Grammar.NoCeiling;

		return true;
	}

	/// <summary>An answer of a cell handed to the call that the state is restored to.</summary>
	void Serve(Cell cell, int index, Node call)
	{
		var stand = new int[_stand.Length + 2];

		_stand.CopyTo(stand, 0);
		stand[^2] = ((CallN)call).Power;
		stand[^1] = cell.Ends[index];

		_tr = new Tr(_tr, 3, cell.Rule, cell.Start, stand);
		_p  = cell.Ends[index];
	}

	void Push(Entry entry)
	{
		entry.P     = _p;
		entry.K     = _k;
		entry.Stand = _stand;
		entry.Tr    = _tr;
		entry.Look  = _look;
		entry.Cur   = _cur;

		entry.Negating = _negating;
		entry.Inner    = _inner;
		entry.Power    = _power;
		entry.Ceiling  = _ceiling;
		_ways.Add(entry);
	}

	void Restore(Entry entry)
	{
		_p     = entry.P;
		_k     = entry.K;
		_stand = entry.Stand;
		_tr    = entry.Tr;
		_look  = entry.Look;
		_cur   = entry.Cur;

		_negating = entry.Negating;
		_inner    = entry.Inner;
		_power    = entry.Power;
		_ceiling  = entry.Ceiling;
	}

	/// <summary>Everything from a marked place was read: the place is remembered, unless nothing more is.</summary>
	void Marked(Entry entry)
	{
		var cell = entry.Cell!;

		if (entry.Would)
		{
			if (cell.Returns == entry.Returns)
				PowerNothing++;
			else
				PowerCameThrough++;
		}

		// Over the limit, and where the cell lost an answer a reading through here may have ended at: not remembered.
		if (Full || cell.Lost)
			return;

		_kept++;

		// No reading of the rule came through here: nothing can, whatever entered the rule.
		if (cell.Returns == entry.Returns)
		{
			_failed.Add((entry.Sig.Item1, entry.Sig.Item2, PlaceKappa(cell, entry.P), PlaceClass(cell, entry.Look, entry.Negating, entry.Inner)));
			_failedByPower[(entry.Sig.Item1, entry.Sig.Item2, PlaceKappa(cell, entry.P), PlaceClass(cell, entry.Look, entry.Negating, entry.Inner) & 3)] = cell.Power;
		}
		else if (Broken == "globalmarks")
			_failed.Add((entry.Sig.Item1, entry.Sig.Item2, "", PlaceClass(cell, entry.Look, entry.Negating, entry.Inner)));
		else
			MarksOf(cell, make: true)!.Add(entry.Sig);
	}

	/// <summary>
	/// The ways from a place on are given up: a look answered, a group was read, a turn stood still. What they
	/// would have said had they been exhausted is not said: a place given up is not marked read, and a rule whose
	/// reading was given up is not called complete. The two controls say it all the same.
	/// </summary>
	void Drop(int from, string by)
	{
		// (Variants: the same of one of the three alone, "abandonmarks-look", "abandoncomplete-turn" and so on.)
		var marks    = Broken == "abandonmarks" || Broken == "abandonmarks-" + by;
		var complete = Broken == "abandoncomplete" || Broken == "abandoncomplete-" + by;

		if (marks || complete)
			for (var at = _ways.Count - 1; at >= from; at--)
			{
				var entry = _ways[at];

				if (marks && entry.Kind == 6)
					Marked(entry);
				else if (marks && entry.Kind == 7)
					_wantedFailed!.Add(entry.Sig);
				else if (complete && entry.Kind == 4)
					entry.Cell!.Complete = true;
			}

		_ways.RemoveRange(from, _ways.Count - from);
	}

	/// <summary>The latest way back taken: 1 where a node is to be read, 2 where a frame is returned to, 0 where none is left.</summary>
	int Fail(ref Node node)
	{
		while (_ways.Count > 0)
		{
			var entry = _ways[^1];

			_ways.RemoveAt(_ways.Count - 1);

			// A way that is taken up again (a choice's next alternative, a repetition left, a look answered).
			if (entry.Kind <= 2 && Budgets.Length > 0)
			{
				Back += Math.Max(0, _p - entry.P) + 1;

				for (var at = 0; at < Budgets.Length; at++)
					if (Tripped[at] < 0 && Back > Budgets[at])
						Tripped[at] = _steps;
			}

			switch (entry.Kind)
			{
				case 0:
				{
					var alt = (Alt)entry.Node!;

					Restore(entry);

					if (entry.Aux + 1 < alt.Alts.Length)
						Push(new Entry { Kind = 0, Node = alt, Aux = entry.Aux + 1 });

					_tr  = new Tr(_tr, 2, alt.Id, entry.Aux);
					node = alt.Alts[entry.Aux];

					return 1;
				}

				case 1:
					Restore(entry);

					return 2;

				case 2:
					// The look's body failed: a negative look answers, a positive one fails on.
					Restore(entry);

					if (!((Look)entry.Node!).Positive)
						return 2;

					Place(_p);

					continue;

				case 3:
					continue;

				case 7:
					// Everything from this place was read, and none of it ended where the reading has to.
					_wantedFailed!.Add(entry.Sig);

					continue;

				case 8:
					// A place that was not to be marked (the memo over its limit): nothing to say of it.
					continue;

				case 4:
				{
					var cell = entry.Cell!;

					// What another reading of the same entry added since is this one's to be served.
					if (cell.Ends.Count > entry.Aux && Broken is not ("nogrowth" or "nogrowthend"))
					{
						GrowthEnd++;

						if (!cell.Complete)
						{
							GrowthEndIncomplete++;

							if (cell.Lost)
								GrowthEndLost++;
							else
								cell.Claimed = true;
						}

						// (A variant: the list is called complete here, one event early.)
						if (Broken == "eagergrowth")
							cell.Complete = true;

						SwitchedAtEnd++;
						Restore(entry);
						Push(new Entry { Kind = 5, Cell = cell, Aux = entry.Aux, Node = entry.Node });
						Serve(cell, entry.Aux, entry.Node!);

						return 2;
					}

					if (!cell.Lost)
					{
						cell.Complete = true;
						Completed++;
					}

					continue;
				}

				case 5:
				{
					var cell = entry.Cell!;
					var next = entry.Aux + 1;

					Restore(entry);

					if (next < cell.Ends.Count)
					{
						ServedNext++;
						Push(new Entry { Kind = 5, Cell = cell, Aux = next, Node = entry.Node });
						Serve(cell, next, entry.Node!);

						return 2;
					}

					if (cell.Complete)
						continue;

					// Every answer there is so far was served: the rule is read on for more.
					ServedThenRead++;

					if (Begin(cell.Rule, cell, entry.Node!, ref node))
						return 1;

					continue;
				}

				default:
					Marked(entry);

					continue;
			}
		}

		return 0;
	}
}
