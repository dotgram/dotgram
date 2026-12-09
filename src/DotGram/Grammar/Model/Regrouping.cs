using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// The repetitions a turn of which, once given back, could be taken only by the same repetition in another reading of
/// its rule: taken there it reads the same text grouped the other way, so nothing is ever given the turn back for.
/// </summary>
/// <remarks>
/// <para>
/// <c>E = P | E &amp; '+' &amp; P</c> with <c>P = 'n' | "let" &amp; E</c>: the loop of the <c>E</c> after <c>let</c> stands at
/// the right edge of a turn of the loop of the <c>E</c> around it. A turn the inner loop gives back begins where the
/// outer loop stands next, and the outer loop takes it: the same text, <c>(let n) + n</c> for <c>let (n + n)</c>. So
/// does <c>'n' &amp; ('+' &amp; E)*</c>, and so does the <c>else</c> of <c>'i' &amp; S &amp; ('e' &amp; S)?</c>, given back by
/// the inner <c>if</c> and taken by the outer one. What follows the loop therefore begins with what a turn begins with,
/// the plain proof (<see cref="Determinism.NeverGivesBack"/>) keeps a way back a turn, and a refused input is read in
/// every grouping: twice the work a level, and more.
/// </para>
/// <para>
/// The reading the outer loop makes of a turn the inner one gave back is one the search has already made. Where the
/// inner loop stood it could take that turn itself: the same turn, at the same place, and it is asked first. Whatever
/// follows the outer loop's reading follows that one too, at the same place: the inner loop stops after the turn, what
/// stands between the two loops reads nothing again, and the outer loop goes on as it did. So the first reading that is
/// accepted never has a loop stop where it could have taken a turn that another reading of the same loop then takes.
/// What is left for a turn given back is what follows the loop <em>other</em> than itself
/// (<see cref="FollowSets.Apart"/>), and where that cannot begin with what a turn begins with, the turn is never given
/// back: the proof <see cref="Determinism.NeverGivesBack"/> makes, asked against less.
/// </para>
/// <para>
/// It holds where the two readings differ in nothing but the grouping, which is asked of the graph:
/// </para>
/// <list type="bullet">
/// <item>The turn is read the same by whichever loop reads it (<see cref="Plain"/>): nothing in it asks the rule's
/// own names or the text bound in it, and in a rule with strengths no two operators of different strengths begin
/// alike (<see cref="ToldApart"/>), so that a turn the outer loop may take the inner one may too.</item>
/// <item>What stands between the inner loop's end and the outer loop reads nothing whatever was read before
/// (<see cref="Reach"/>): an optional, a repetition, a capture, the end of a rule. A lookahead, a guard, the end of the
/// input, a reference to a bound text, a mark or a group that keeps its first reading there answers by where the
/// inner loop stopped, and then the loop is left as it was: <c>P = "let" &amp; E &amp; ?='+'</c> accepts
/// <c>let n+n</c> only through the turn given back.</item>
/// <item>Nothing asks, while reading, for a value the grouping is part of (<see cref="Demand.Kind.Always"/>): a guard
/// that names a capture of a rule that reaches the loop could refuse one grouping and take the other.</item>
/// <item>The grammar does not recover and enters no rule again where it stands (<see cref="Reentry"/>): what those
/// keep between readings is not followed here.</item>
/// </list>
/// <para>
/// Over characters only. Over kinds a rule's answer stands (docs/syntax.md §4): nothing gives a turn back to a caller.
/// </para>
/// </remarks>
static class Regrouping
{
	/// <summary>Whether a turn of this repetition is never given back, by what is said above.</summary>
	public static bool Settles(Node.Repeat repeat, RecognitionGraph graph)
	{
		if (!graph.SettlesRegroupings || graph.OverKinds)
			return false;

		if (graph.Regrouped is not { } settled)
		{
			// Said empty first: a proof asked on the way is answered by the plain one.
			graph.Regrouped = NodeWalk.ByIdentity([]);
			graph.Regrouped = settled = Found(graph);
		}

		return settled.Contains(repeat);
	}

	static HashSet<Node> Found(RecognitionGraph graph)
	{
		var found = NodeWalk.ByIdentity([]);

		if (graph.Recoveries.Count > 0 || Reentry.Any(graph))
			return found;

		// The rules whose value something asks for while reading, worked out where a repetition first asks.
		HashSet<RuleSymbol>? asked = null;

		foreach (var rule in graph.Rules)
		{
			// Another reading of the rule stands inside this one only where the rule comes back to itself.
			if (!graph.Bodies.TryGetValue(rule, out var body) || !graph.Calls.Recurses(rule))
				continue;

			var seam = FollowSets.SeamOf(rule, graph);

			foreach (var node in NodeWalk.Descendants(body))
			{
				if (node is not Node.Repeat { Min: 0 } repeat || repeat.Max == 0 || !Plain(repeat.Body))
					continue;

				// A turn given back to the loop itself, and by nothing that could answer otherwise in between.
				if (new Reach(graph, repeat).After() != Reach.Bare)
					continue;

				if (!ToldApart(rule, repeat, seam, graph))
					continue;

				if (Reads(rule, asked ??= Asked(graph), graph))
					continue;

				if (Determinism.GivesNothingBack(repeat, FollowSets.Apart(repeat, graph).Taught, graph, seam))
					found.Add(repeat);
			}
		}

		return found;
	}

	/// <summary>
	/// Whether a turn is read the same by whichever reading of the rule reads it: nothing written in it — in the rules
	/// it calls a name is that rule's own — asks a name of the rule, the text bound in it, or the marks over it.
	/// </summary>
	static bool Plain(Node turn)
	{
		foreach (var node in NodeWalk.Descendants(turn))
			if (node is Node.Guard or Node.Condition or Node.Choice { Selection: not null } or Node.Same or Node.Bind or
				Node.Counted or Node.Marked or Node.External { Stands: not null } or Node.External { Moves: true })
				return false;

		return true;
	}

	/// <summary>
	/// In a rule with strengths, whether a turn of its loop that one reading may take, every reading that could take a
	/// turn at that place may: no two operators of different strengths can begin alike there.
	/// </summary>
	/// <remarks>
	/// A turn is entered on its strength, against the strength the rule was called at and the ceiling the turn before
	/// left (§4.3.1), and those differ between the two readings. A turn the inner loop gave back was one it could
	/// enter; where every operator that can begin at that place has that turn's strength, the inner loop can enter the
	/// one the outer loop takes. The ceilings need nothing more: what the outer loop takes after it is weaker than the
	/// operand of that turn, so weaker than the ceiling the outer loop stood under before it.
	/// </remarks>
	static bool ToldApart(RuleSymbol rule, Node.Repeat repeat, RuleSymbol? seam, RecognitionGraph graph)
	{
		if (!graph.Climbing.TryGetValue(rule, out var levels))
			return true;

		// Another repetition of a rule with strengths is entered on no strength.
		if (!graph.Folds.TryGetValue(rule, out var fold) || !ReferenceEquals(fold.Loop, repeat))
			return true;

		var tails = repeat.Body is Node.Choice { Selection: null } choice ? choice.Nodes : [repeat.Body];
		var rests = seam is null ? null : Determinism.Rests(tails, seam);
		var past  = rests is null ? FirstSets.First.None : Determinism.Contained(seam!, graph);
		var read  = new List<(int Level, FirstSets.First Begins)>(tails.Count);

		for (var i = 0; i < tails.Count; i++)
		{
			if (!levels.TryGetValue(tails[i], out var level))
				return false;

			var begins = FirstSets.Of(rests is null ? tails[i] : rests[i], graph);

			if (!begins.IsKnown || begins.Overlaps(past))
				return false;

			foreach (var other in read)
				if (other.Level != level && other.Begins.Overlaps(begins))
					return false;

			read.Add((level, begins));
		}

		return true;
	}

	/// <summary>The rules that build a value something names while reading: a guard, the text of a mark.</summary>
	static HashSet<RuleSymbol> Asked(RecognitionGraph graph)
	{
		var demand = Demand.Of(graph);
		var asked  = new HashSet<RuleSymbol>();

		foreach (var body in graph.Bodies.Values)
			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Call call && demand.Of(call) == Demand.Kind.Always)
					asked.Add(call.Rule);

		return asked;
	}

	/// <summary>Whether a value asked for while reading may hold a reading of the rule: its own, or that of a rule that reaches it.</summary>
	static bool Reads(RuleSymbol rule, HashSet<RuleSymbol> asked, RecognitionGraph graph)
	{
		if (asked.Count == 0)
			return false;

		var seen    = new HashSet<RuleSymbol> { rule };
		var pending = new Stack<RuleSymbol>();

		pending.Push(rule);

		while (pending.Count > 0)
		{
			var one = pending.Pop();

			if (asked.Contains(one))
				return true;

			foreach (var caller in graph.Calls.CalledBy(one))
				if (seen.Add(caller))
					pending.Push(caller);
		}

		return false;
	}

	/// <summary>
	/// What stands between a place where the repetition stops and the next place a turn of it could be taken with
	/// nothing read in between: none, or only what reads nothing whatever stands there, or something that may refuse.
	/// </summary>
	/// <remarks>
	/// The walk <see cref="FollowSets"/> makes, asked a smaller question: each node is told what follows it, a rule
	/// what follows any call of it, round until nothing changes. A turn that ends is followed by the repetition's next
	/// turn, and so is what stands before the repetition in its sequence.
	/// </remarks>
	sealed class Reach(RecognitionGraph graph, Node.Repeat repeat)
	{
		/// <summary>No turn of the repetition can follow with nothing read.</summary>
		public const byte None = 0;

		/// <summary>One can, and whatever stands on the way to it reads nothing wherever it stands.</summary>
		public const byte Bare = 1;

		/// <summary>One can, past something that may refuse or keep what it read.</summary>
		public const byte Held = 2;

		readonly Node                         _origin  = graph.Original(repeat);
		readonly Dictionary<RuleSymbol, byte> _ends    = [];
		readonly Queue<RuleSymbol>            _pending = new();
		readonly HashSet<RuleSymbol>          _queued  = [];
		readonly Dictionary<RuleSymbol, bool> _bare    = [];

		byte _after;

		/// <summary>What follows the repetition where it stops, wherever its rule is read.</summary>
		public byte After()
		{
			foreach (var rule in graph.Rules)
			{
				_ends[rule] = None;
				_pending.Enqueue(rule);
				_queued.Add(rule);
			}

			while (_pending.Count > 0)
			{
				var rule = _pending.Dequeue();

				_queued.Remove(rule);

				if (graph.Bodies.TryGetValue(rule, out var body))
					Walk(body, _ends[rule]);
			}

			return _after;
		}

		bool Stands(Node node)
		{
			return node is Node.Repeat && ReferenceEquals(graph.Original(node), _origin);
		}

		void Walk(Node node, byte after)
		{
			// Follows the tree, as deep as the grammar writes it (DeepStack).
			if (DeepStack.Low)
			{
				DeepStack.Run(() =>
				{
					Walk(node, after);

					return true;
				});

				return;
			}

			switch (node)
			{
				case Node.Call(var called, _):
					if (_ends.TryGetValue(called, out var held) && held < after)
					{
						_ends[called] = after;

						if (_queued.Add(called))
							_pending.Enqueue(called);
					}

					return;

				case Node.Sequence(var parts):
				{
					var next = after;

					for (var i = parts.Count - 1; i >= 0; i--)
					{
						Walk(parts[i], next);

						next = Before(parts[i], next);
					}

					return;
				}

				case Node.Choice(var alternatives):
					foreach (var alternative in alternatives)
						Walk(alternative, after);

					return;

				case Node.Repeat(var body, _, var max):
					if (Stands(node))
					{
						if (ReferenceEquals(node, repeat) && _after < after)
							_after = after;

						// A turn that ends stands where the next one may begin.
						Walk(body, max == 1 ? after : Math.Max(Bare, after));

						return;
					}

					// Another turn of any other repetition reads something.
					Walk(body, after);

					return;

				case Node.Counted(var body, _, _):  Walk(body, after); return;
				case Node.Capture(_, var captured): Walk(captured, after); return;
				case Node.Construct(var built, _):  Walk(built, after); return;

				// A group that ends keeps its first reading, whatever follows.
				case Node.Atomic(var kept):         Walk(kept, after); return;

				// The end of a mark or of a bound text is a place the two readings differ by.
				case Node.Marked(var kept, _):      Walk(kept, after == None ? None : Held); return;
				case Node.Bind(_, var bound, _):    Walk(bound, after == None ? None : Held); return;

				// What a look reads is given back whole: nothing follows its body.
				case Node.Lookahead(_, var seen):   Walk(seen, None); return;
			}
		}

		/// <summary>What what stands before a node is followed by, from what the node is.</summary>
		byte Before(Node node, byte after)
		{
			if (Stands(Regrouping.Bare(node, graph)))
				return Math.Max(Bare, after);

			if (after == None || !FirstSets.Nullable(node, graph))
				return None;

			return Unconditional(node) ? after : Held;
		}

		/// <summary>
		/// Whether a node can be read as nothing wherever it stands and whatever was read before it: an optional or a
		/// repetition that takes no turn, a choice with such an alternative, a rule that is one of these.
		/// </summary>
		bool Unconditional(Node node)
		{
			switch (node)
			{
				case Node.Empty:
				case Node.Literal { Text.Length: 0 }:
					return true;

				case Node.Repeat { Min: 0 }:
					return !graph.Recoveries.ContainsKey(node);

				case Node.Sequence(var parts):
					foreach (var part in parts)
						if (!Unconditional(part))
							return false;

					return true;

				case Node.Choice { Selection: null } choice:
					foreach (var alternative in choice.Nodes)
						if (Unconditional(alternative))
							return true;

					return false;

				case Node.Capture(_, var captured): return Unconditional(captured);
				case Node.Construct(var built, _):  return Unconditional(built);

				case Node.Call(var called, { Count: 0 }):
				{
					if (_bare.TryGetValue(called, out var known))
						return known;

					// A rule met again on the way down is taken not to be one, which is never wrong.
					_bare[called] = false;

					return _bare[called] = graph.Bodies.TryGetValue(called, out var body) && Unconditional(body);
				}

				default:
					return false;
			}
		}
	}

	/// <summary>
	/// A part of a sequence past what only names or builds it, and past a rule that is nothing but a repetition: the
	/// repetition it reads.
	/// </summary>
	internal static Node Bare(Node node, RecognitionGraph graph)
	{
		while (true)
		{
			switch (node)
			{
				case Node.Capture(_, var captured):
					node = captured;

					continue;

				case Node.Construct(var built, _):
					node = built;

					continue;

				case Node.Call(var called, { Count: 0 }) when graph.Bodies.TryGetValue(called, out var body) && Named(body) is Node.Repeat run:
					return run;

				default:
					return node;
			}
		}

		static Node Named(Node body)
		{
			while (body is Node.Capture or Node.Construct)
				body = body is Node.Capture(_, var captured) ? captured : ((Node.Construct)body).Body;

			return body;
		}
	}
}
