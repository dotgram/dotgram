using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DotGram.Grammar.Emit;

/// <summary>
/// What the state table looks like once it is written out, which is not the order it was
/// built in.
/// </summary>
/// <remarks>
/// Compilation reserves a state whenever it needs somewhere to come back to and numbers
/// them as it goes, so the table it leaves behind holds states nothing can reach and states
/// that do nothing but point at another. Deciding what is written, and in what order, is a
/// pass of its own over the finished table — separate from building it, and separate here
/// for the same reason.
/// </remarks>
sealed partial class Machine
{
	// ── Layout (§the state table, as it is finally written) ─────────────────────────

	/// <summary>Each state's text, once every jump in it has been followed to its end.</summary>
	string[] _bodies = [];

	/// <summary>Where a state really goes, for a state that does nothing but go somewhere.</summary>
	int[] _resolved = [];

	/// <summary>The order the states are written in, and which of them are written at all.</summary>
	List<int> _order = [];

	/// <summary>
	/// Decides what the state table looks like once it is written out, which is not the
	/// order it was built in.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Compilation reserves a state whenever it needs somewhere to come back to, and numbers
	/// them as it goes. That leaves two kinds of waste in the text. A state whose whole body
	/// is <c>goto</c> somewhere else is a signpost standing where the road could have gone
	/// directly: it costs a slot in the dispatch table, a label, and a branch. And a state
	/// that ends by jumping to another is written nowhere near it, so the jump is a jump
	/// rather than the next line.
	/// </para>
	/// <para>
	/// Both are decided here, before a character is written. Signposts are followed to
	/// wherever they end and then not written at all, and everything that pointed at one —
	/// a <c>goto</c>, a resume point recorded in the arena, a case of the dispatch — is made
	/// to point where it was really going. What is left is laid out in chains, each state
	/// followed by the one it jumps to where that one is still unplaced, and the jump at the
	/// end of a chained state is dropped: the next line is already where it was going.
	/// </para>
	/// <para>
	/// A jitted method has budgets — for how much it will look at, and how hard — and this
	/// is a generator that inlines freely. Text that says nothing is worth removing before
	/// those budgets are spent on reading it.
	/// </para>
	/// </remarks>
	void PlanLayout()
	{
		var signposts = new int?[_states.Count];

		_bodies = new string[_states.Count];
		_resumed.Clear();

		// Nothing is renumbered while the layout is being decided: every number written or
		// read back between here and `Renumber` is the one compilation gave it.
		_numbers  = [];
		_internal = [];

		_raw = new string[_states.Count];

		for (var i = 0; i < _states.Count; i++)
		{
			_raw[i]      = _states[i].ToString();
			_bodies[i]   = _raw[i];
			signposts[i] = JumpOnly(_bodies[i]);
		}

		Resolve(signposts);
		Rewrite(null);

		// Collapsing one state into another can leave two more saying the same thing, so
		// this runs until it stops finding any. It converges because a state is only ever
		// pointed at an earlier one.
		while (Merge(signposts))
			Rewrite(Resolve(signposts));

		if (Minimise(signposts))
			Rewrite(Resolve(signposts));

		// What is left is what can still be got to. A rule compiled into every one of its
		// callers is called from nowhere, and its own copy — entry, body and all — is text
		// nothing will ever reach. So is a signpost, now that everything which pointed at one
		// points past it.
		var reachable = new bool[_states.Count];
		var pending   = new Stack<int>();

		foreach (var root in _roots)
			pending.Push(Resolved(root));

		// Nothing said where the parse begins: keep everything rather than guess.
		if (_roots.Count == 0)
			for (var i = 0; i < _states.Count; i++)
				pending.Push(i + First);

		while (pending.Count > 0)
		{
			var index = pending.Pop() - First;

			// A signpost is never written: everything that pointed at one now points past it,
			// so its block would be text nothing can reach — which the C# compiler says out
			// loud, and rightly.
			if (index < 0 || index >= reachable.Length || reachable[index] || signposts[index] is not null)
				continue;

			reachable[index] = true;

			// What the sites that wrote this state said about where it can go. Only a
			// resumable kind was ever recorded as a resume: the others name a capture slot
			// or a factory, and there is nothing here to mistake one for the other.
			var edges = Recorded(index);

			foreach (var target in edges.Jumps)
				pending.Push(Resolved(target));

			foreach (var target in edges.Resumes)
			{
				var resumed = Resolved(target);

				_resumed.Add(resumed);
				pending.Push(resumed);
			}
		}

		// Written in the order the parse runs them, not the order they were compiled in.
		// Compilation is continuation-passing — what a state jumps to is compiled before the
		// state that jumps to it — so ascending index order is very nearly *reverse*
		// execution order. It reads backwards, and worse, a state's trailing jump almost
		// never names the state written next, which is the one case `RenderStates` can drop
		// the jump for. Following each chain to its end before starting another puts them
		// side by side and the jumps between them go.
		_order = new List<int>(_states.Count);

		var placed  = new bool[_states.Count];
		var waiting = new Stack<int>();

		foreach (var root in _roots.OrderByDescending(static state => state))
			waiting.Push(Resolved(root));

		if (_roots.Count == 0)
			for (var i = _states.Count - 1; i >= 0; i--)
				waiting.Push(i + First);

		while (waiting.Count > 0)
		{
			var at = waiting.Pop() - First;

			while (at >= 0 && at < placed.Length && reachable[at] && !placed[at])
			{
				placed[at] = true;
				_order.Add(at);

				// The one it ends by jumping to is where the chain goes on; everything else
				// it can reach is a chain of its own, started once this one runs out.
				var tail = Tail(_bodies[at]) is { } ends ? Resolved(ends) : (int?)null;

				var edges = Recorded(at);

				foreach (var jump in edges.Jumps)
					if (Resolved(jump) is var target && target != tail)
						waiting.Push(target);

				foreach (var resume in edges.Resumes)
					waiting.Push(Resolved(resume));

				at = tail is { } onward ? onward - First : -1;
			}
		}

		// Anything reachable the walk did not thread — nothing should be, and a state left
		// out would be a state with no block for the dispatch to jump to.
		for (var i = 0; i < _states.Count; i++)
			if (reachable[i] && !placed[i])
				_order.Add(i);

		_written = reachable;

		// Now that it is settled which states are written and in what order, they are given
		// the numbers they are written under — and every body is settled again to say them.
		Renumber();
		Rewrite(null);

		PlanParts();

		// Everything worked out from the finished bodies and the finished parts is worked
		// out once and held; this is the one moment either of those changes. A machine
		// plans a layout for its engine and again for each lowered recognizer beside it,
		// so the answers do not survive between them.
		_dispatched     = null;
		_dispatching    = null;
		_namedForRender = null;
	}

	/// <summary>The number a state is written under, by its index.</summary>
	int[] _numbers = [];

	/// <summary>And the state a written number is, which is the same map read backwards.</summary>
	int[] _internal = [];

	/// <summary>
	/// Gives the states the numbers they are written under: the order they are written in.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Compilation reserves a state whenever it needs somewhere to come back to and numbers
	/// them as it goes, so the numbers are dealt out before anything is known about which
	/// states survive. Layout then collapses the signposts and drops whatever nothing can
	/// reach — three states in five, across the grammars here — and the numbers that are
	/// left are what a sieve leaves: `Rfc3986` wrote 532 states numbered up to 1304.
	/// </para>
	/// <para>
	/// What that costs is the dispatch. It is a <c>switch</c> over the numbers something can
	/// resume at, and over holes like those the C# compiler cannot lay one jump table: it
	/// bisects instead, and where the table is written in parts it bisects a second time
	/// inside each of them. Numbered in written order the same set is contiguous, each part
	/// is a run of it, and both switches become what a run of consecutive labels compiles
	/// to — a bounds check and an index.
	/// </para>
	/// <para>
	/// A pure renaming: only the numbers change, and every one of them is written by
	/// <see cref="Settle"/> from a mark holding the state it was compiled as. Nothing outside
	/// this file needs to know the difference, and <see cref="Numbered"/> is how the wrappers
	/// ask for it.
	/// </para>
	/// </remarks>
	void Renumber()
	{
		_numbers  = new int[_states.Count];
		_internal = new int[_states.Count];

		var given = 0;

		foreach (var index in _order)
		{
			_numbers[index]  = given + First;
			_internal[given] = index;

			given++;
		}

		// Everything else is a signpost or unreachable, and no state that is written names
		// one — so these numbers reach no file. They are dealt out all the same, because a
		// map with a hole in it is a map that answers wrongly rather than not at all.
		for (var index = 0; index < _states.Count; index++)
			if (_numbers[index] == 0)
			{
				_numbers[index]  = given + First;
				_internal[given] = index;

				given++;
			}
	}

	/// <summary>The number a state is written under.</summary>
	/// <remarks>
	/// The three fixed states are below <see cref="First"/> and are not renamed: they are
	/// not states of the table but the three ways out of it.
	/// </remarks>
	int Number(int state)
	{
		return state - First is var index && index >= 0 && index < _numbers.Length ? _numbers[index] : state;
	}

	/// <summary>And the state a number written in the file is.</summary>
	int Denumber(int number)
	{
		return number - First is var index && index >= 0 && index < _internal.Length
			? _internal[index] + First
			: number;
	}

	/// <summary>
	/// What something outside the table has to say to arrive at a state: where the state
	/// really is, under the number it is written with.
	/// </summary>
	public int Numbered(int state)
	{
		return Number(Resolved(state));
	}

	/// <summary>The numbers a set of states is written under, ascending.</summary>
	List<int> Numbering(IEnumerable<int> states)
	{
		var numbers = new List<int>();

		foreach (var state in states)
			numbers.Add(Number(state));

		numbers.Sort();

		return numbers;
	}

	/// <summary>The same, for the states of one part — which is a run of them.</summary>
	List<int> Numbering(SortedDictionary<int, int> cases, int part)
	{
		var numbers = new List<int>();

		foreach (var one in cases)
			if (one.Value == part)
				numbers.Add(Number(one.Key));

		numbers.Sort();

		return numbers;
	}

	/// <summary>
	/// Points every state that does exactly what an earlier one does at that earlier one.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Compilation writes a rule's shape wherever the rule is used, so the same few lines
	/// come out over and over with only the states around them differing. Once redirection
	/// has been over the bodies those differences are gone as well, and what is left is the
	/// same block written many times. A state cannot know that: it is written by whichever
	/// site needed it, and no site can see the others. It takes the whole table at once, and
	/// this is the first thing here that is an optimization rather than a tidying.
	/// </para>
	/// <para>
	/// Two conditions, and the second is the one that is easy to miss. The bodies have to be
	/// the same text, which after redirection means they do the same thing — every state
	/// either names is the state it really is, and everything else was already literal. And
	/// the body has to end by jumping somewhere, because a body that can fall out of itself
	/// does not say where it goes: what follows it is a matter of layout, two states that
	/// read the same can be laid out before different things, and merging them would send
	/// one of them somewhere it never went.
	/// </para>
	/// </remarks>
	bool Merge(int?[] signposts)
	{
		var first  = new Dictionary<string, int>(StringComparer.Ordinal);
		var merged = false;

		for (var i = 0; i < _states.Count; i++)
		{
			// A signpost is on its way somewhere else already.
			if (signposts[i] is not null || Tail(_bodies[i]) is null)
				continue;

			if (first.TryGetValue(_bodies[i], out var same))
			{
				signposts[i] = same + First;
				merged       = true;
			}
			else
			{
				first.Add(_bodies[i], i);
			}
		}

		return merged;
	}

	/// <summary>
	/// Merges every set of states that behave alike: the same text, where each state either one
	/// names is, in turn, one that behaves alike.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <see cref="Merge"/> finds the states whose text is the same once what they name has been
	/// merged — bottom-up, so it never sees two loops that go round alike, nor two states that
	/// differ only in naming two states that are themselves alike only by the same argument.
	/// This is the other end: every state that ends by jumping starts in one class, and a class
	/// is split by the text of its states with each named state replaced by its class, until no
	/// split is left (Moore's refinement). What is left is the coarsest partition in which every
	/// state of a class runs the same code and goes on to states of the same classes — so each
	/// can stand in for the others wherever the parse is, and the class is written once.
	/// </para>
	/// <para>
	/// Left out, each in a class of its own: a state whose number something reads as data —
	/// an entry the arena is searched for (<see cref="Inspected"/>), a state a publication begins at
	/// (what the trace, the root's <c>on fail</c> and re-entry are told by the number) — and,
	/// for the same reason as in <see cref="Merge"/>, a state that does not end by jumping.
	/// </para>
	/// </remarks>
	bool Minimise(int?[] signposts)
	{
		var count     = _states.Count;
		var candidate = new bool[count];
		var external  = new HashSet<int>();

		foreach (var root in _roots)
			external.Add(Resolved(root));

		foreach (var entry in _entries.Values)
			external.Add(Resolved(entry));

		foreach (var entry in _wholeEntries.Values)
			external.Add(Resolved(entry));

		foreach (var entry in _leadEntries.Values)
			external.Add(Resolved(entry));

		foreach (var root in _tracedRoots.Keys)
			external.Add(Resolved(root));

		foreach (var state in _inspected)
			external.Add(Resolved(state));

		var any = 0;

		for (var i = 0; i < count; i++)
		{
			candidate[i] = signposts[i] is null && Tail(_raw[i]) is not null && !external.Contains(i + First);

			if (candidate[i])
				any++;
		}

		if (any < 2)
			return false;

		// Each body cut once into its literal text and the states it names, by kind.
		var pieces = new List<string>[count];
		var named  = new List<(char Kind, int State)>[count];

		for (var i = 0; i < count; i++)
		{
			if (!candidate[i])
				continue;

			var body = _raw[i];
			var text = new List<string>();
			var refs = new List<(char, int)>();
			var at   = 0;

			while (true)
			{
				var opened = body.IndexOf(Fence, at);

				if (opened < 0)
				{
					text.Add(body.Substring(at));

					break;
				}

				var closed = body.IndexOf(Fence, opened + 1);

				text.Add(body.Substring(at, opened - at));
				refs.Add((body[opened + 1], Resolved(int.Parse(body.Substring(opened + 2, closed - opened - 2), CultureInfo.InvariantCulture))));

				at = closed + 1;
			}

			pieces[i] = text;
			named[i]  = refs;
		}

		// A state outside the candidates is its own class, told apart from every candidate class.
		var classes = new int[count];
		var total   = 1;

		while (true)
		{
			var keys    = new Dictionary<string, int>(StringComparer.Ordinal);
			var next    = new int[count];
			var builder = new StringBuilder();

			for (var i = 0; i < count; i++)
			{
				if (!candidate[i])
					continue;

				builder.Clear();

				for (var k = 0; k < named[i].Count; k++)
				{
					builder.Append(pieces[i][k]).Append(Fence).Append(named[i][k].Kind);

					var index = named[i][k].State - First;

					if (index >= 0 && index < count && candidate[index])
						builder.Append('c').Append(classes[index].ToString(CultureInfo.InvariantCulture));
					else
						builder.Append('s').Append(named[i][k].State.ToString(CultureInfo.InvariantCulture));

					builder.Append(Fence);
				}

				builder.Append(pieces[i][^1]);

				var key = builder.ToString();

				if (!keys.TryGetValue(key, out var id))
					keys.Add(key, id = keys.Count);

				next[i] = id;
			}

			classes = next;

			if (keys.Count == total)
				break;

			total = keys.Count;
		}

		var first  = new Dictionary<int, int>();
		var merged = false;

		for (var i = 0; i < count; i++)
		{
			if (!candidate[i])
				continue;

			if (first.TryGetValue(classes[i], out var same))
			{
				signposts[i] = same + First;
				merged       = true;
			}
			else
			{
				first.Add(classes[i], i);
			}
		}

		return merged;
	}

	/// <summary>
	/// Follows each chain of signposts to its end, so that every state says where it really
	/// is.
	/// </summary>
	/// <remarks>
	/// The guard is against a grammar whose states point round in a circle, which nothing
	/// should produce and which would otherwise not terminate.
	/// </remarks>
	HashSet<int> Resolve(int?[] signposts)
	{
		var before = _resolved;

		_resolved = new int[_states.Count];

		for (var i = 0; i < _states.Count; i++)
		{
			var at    = i + First;
			var steps = 0;

			while (at - First is var index and >= 0 &&
				index < signposts.Length &&
				signposts[index] is { } onward &&
				steps++ <= signposts.Length)
			{
				at = onward;
			}

			_resolved[i] = at;
		}

		var moved = new HashSet<int>();

		for (var i = 0; i < _resolved.Length; i++)
			if (i >= before.Length || before[i] != _resolved[i])
				moved.Add(i + First);

		return moved;
	}

	/// <summary>What each state was written as, before any of it was redirected.</summary>
	string[] _raw = [];

	/// <summary>
	/// The bodies that name a state which has moved, written again to name where it moved to.
	/// </summary>
	/// <remarks>
	/// Redirection is two passes of a regular expression over a body, and merging asks for it
	/// again every time it collapses anything — so doing it to every body each round is most
	/// of the cost of merging and almost all of it is wasted. What a body names is recorded,
	/// so the ones that have to be written again can be asked for by name.
	/// </remarks>
	/// <remarks>
	/// <paramref name="moved"/> null is every body, which the first pass has to be: a body
	/// whose only named state is <c>Return</c> names nothing that can move, and selecting on
	/// what moved would leave its marks standing — in the file, where a mark is not C#.
	/// </remarks>
	void Rewrite(HashSet<int>? moved)
	{
		for (var i = 0; i < _states.Count; i++)
			if (moved is null || Names(i, moved))
				_bodies[i] = Settle(_raw[i]);
	}

	/// <summary>Whether a state names any of them.</summary>
	bool Names(int index, HashSet<int> moved)
	{
		var edges = Recorded(index);

		foreach (var jump in edges.Jumps)
			if (moved.Contains(jump))
				return true;

		foreach (var resume in edges.Resumes)
			if (moved.Contains(resume))
				return true;

		return false;
	}

	/// <summary>
	/// The states the dispatch has to be able to land on, in ascending order.
	/// </summary>
	/// <remarks>
	/// A state is arrived at by the dispatch only when an arena entry names it, and the only
	/// other way into the table is from outside it. Every other state is reached by falling
	/// into it or by a <c>goto</c> written inside the method, and a case for one of those is
	/// a slot in the jump table and a jump stub that nothing can execute. Across every
	/// grammar in this repository that was 82% of the table — 677 cases of 735 in `Url`.
	/// </remarks>
	IEnumerable<int> Dispatched()
	{
		return _dispatched ??= [.. DispatchedNow()];
	}

	/// <summary>The same, held: three places ask and two of them ask once per part.</summary>
	IReadOnlyList<int>? _dispatched;

	IEnumerable<int> DispatchedNow()
	{
		// Nothing said where the parse begins, so anything could be a beginning. `PlanLayout`
		// kept every state for that same reason; the dispatch has to be able to land on every
		// one of them. A grammar that publishes nothing is the case — the emitter writes a
		// recognizer for each of its rules rather than for what was asked for.
		if (_roots.Count == 0)
		{
			var all = new SortedSet<int>();

			for (var i = 0; i < _states.Count; i++)
				if (Resolved(i + First) is var landed && Written(landed))
					all.Add(landed);

			foreach (var state in all)
				yield return state;

			yield break;
		}

		// Resolved, and so is everything else here: what a state resolves to is where it
		// really is, two roots may resolve to the same place, and a case for a signpost is a
		// case for a state that is not written. <see cref="Numbered"/> is how the wrappers
		// say the same thing from outside.
		var live = new SortedSet<int>();

		foreach (var root in _roots)
			live.Add(Resolved(root));

		foreach (var state in _resumed)
			live.Add(state);

		foreach (var state in live)
			// Below `First` are the three fixed cases, which are written whatever happens —
			// a rule's own continuation is `Return`, so entries name them — and the two
			// kinds that carry a nesting count rather than a state, which is always 0.
			if (state >= First && Written(state))
				yield return state;
	}

	/// <summary>Every state an arena entry names, after redirection.</summary>
	readonly HashSet<int> _resumed = [];

	/// <summary>Which states are written at all.</summary>
	bool[] _written = [];

	/// <summary>Whether a state has a label in the output — the three fixed ones always do.</summary>
	bool Written(int state)
	{
		return state - First is var index && (index < 0 || _written.Length == 0 || (index < _written.Length && _written[index]));
	}

	/// <summary>The state a body is, where the body is one unconditional jump and nothing else.</summary>
	static int? JumpOnly(string body)
	{
		int? only = null;

		foreach (var line in body.Split('\n'))
		{
			var written   = line.TrimEnd();
			var statement = written.TrimStart();

			if (statement.Length == 0)
				continue;

			if (only is not null || written.Length != statement.Length || Jump(statement) is not { } target)
				return null;

			only = target;
		}

		return only;
	}

	/// <summary>The state a body ends by jumping to, where its last statement is that jump.</summary>
	static int? Tail(string body)
	{
		var lines = body.Split('\n');

		for (var i = lines.Length - 1; i >= 0; i--)
		{
			var written   = lines[i].TrimEnd();
			var statement = written.TrimStart();

			if (statement.Length == 0)
				continue;

			// Indented means it is inside something — a branch taken only sometimes, which
			// the line after it is not.
			return written.Length == statement.Length ? Jump(statement) : null;
		}

		return null;
	}

	/// <summary>The state a single <c>goto</c> statement names, by mark, label or number.</summary>
	/// <remarks>
	/// Both spellings, because both are asked: a body is read before it has been settled,
	/// where the state it names is a mark, and again afterwards, where it is the name.
	/// </remarks>
	static int? Jump(string statement)
	{
		if (!statement.StartsWith("goto ", StringComparison.Ordinal) ||
			!statement.EndsWith(";", StringComparison.Ordinal))
		{
			return null;
		}

		var label = statement.Substring("goto ".Length, statement.Length - "goto ".Length - 1);

		if (label.Length > 3 && label[0] == Fence && label[^1] == Fence && label[1] == Jumps)
		{
			return int.TryParse(
				label.Substring(2, label.Length - 3),
				NumberStyles.None,
				CultureInfo.InvariantCulture,
				out var marked)
				? marked
				: null;
		}

		return label switch
		{
			"Return" => Return,
			"Accept" => Accept,
			"Fail"   => Fail,
			"S"      => null,
			_        => label.StartsWith("S", StringComparison.Ordinal) &&
						int.TryParse(label.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out var state)
							? state
							: null,
		};
	}

	int Resolved(int state)
	{
		return state - First is var index && index >= 0 && index < _resolved.Length ? _resolved[index] : state;
	}

	static readonly Regex Gotos   = new(@"goto S(\d+);", RegexOptions.Compiled);
}
