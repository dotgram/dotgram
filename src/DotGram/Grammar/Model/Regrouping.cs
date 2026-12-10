using System;
using System.Collections.Generic;
using System.Diagnostics;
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
/// does <c>'n' &amp; ('+' &amp; E)*</c>, and so does the <c>else</c> of <c>"if" &amp; C &amp; S &amp; ("else" &amp; S)?</c>,
/// given back by the inner <c>if</c> and taken by the outer one. What follows the loop therefore begins with what a turn
/// begins with, the plain proof (<see cref="Determinism.NeverGivesBack"/>) keeps a way back a turn, and a refused input
/// is read in every grouping: three and four times the work for every level.
/// </para>
/// <para>
/// The reading the outer loop makes of a turn the inner one gave back is one the search has already made. Where the
/// inner loop stood it could take that turn itself: the same turn, at the same place, and it is asked first. Whatever
/// follows the outer loop's reading follows that one too: the inner loop stops after the turn, what stands between the
/// two loops reads nothing again, and the outer loop goes on as it did. A continuation that stops without reading — a
/// <c>yield</c>, a positional end, the end of a look, or the end of a group in braces, whether it holds the inner
/// reading alone or both — cannot refuse, so where one follows the inner loop the reading in which that loop took the
/// turn reached it first and was kept. So the first reading that is accepted never has a loop stop where it could have
/// taken a turn that another reading of the same loop then takes. What is left for a
/// turn given back is what follows the loop <em>other</em> than itself (<see cref="FollowSets.Apart"/>), and where that
/// cannot begin with what a turn begins with, the turn is never given back: the proof
/// <see cref="Determinism.NeverGivesBack"/> makes, asked against less.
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
/// <item>The seam may stand between, where it is a run that keeps its first reading, <c>trivia = { ' '* }</c>: read
/// after the turn the inner loop took, it reads the spaces the next reading of the seam would have read, and reads
/// them once. Then nothing else may read what the seam reads, or look at the text, before the seam is read again
/// (<see cref="Ahead.Spaced"/>, <see cref="Ahead.Looks"/>), and nothing may ask for a text that could end where the
/// loop stopped (<see cref="Named"/>): it would hold the spaces in one reading and not in the other.</item>
/// <item>Nothing asks, while reading, for a value the grouping is part of (<see cref="Demand.Kind.Always"/>): a guard
/// that names a capture of a rule that reaches the loop could refuse one grouping and take the other.</item>
/// <item>The grammar does not recover, has no <c>context</c> and enters no rule again where it stands
/// (<see cref="Reentry"/>): what those keep between readings is not followed here. A hook that reads the context may
/// answer by what a reading given up wrote there, and fewer readings are given up.</item>
/// </list>
/// <para>
/// Over characters only. Over kinds a rule's answer stands (docs/syntax.md §4): nothing gives a turn back to a caller.
/// </para>
/// </remarks>
static class Regrouping
{
	/// <summary>What is said of a repetition a turn of which, given back, another reading of its rule could take.</summary>
	public enum Verdict
	{
		/// <summary>It never gives a turn back.</summary>
		Settled,

		/// <summary>The grammar recovers, has a context, or enters a rule again where it stands: what those keep is not followed.</summary>
		Grammar,

		/// <summary>The turn asks a name of its rule, a bound text or a mark: the two readings may read it differently.</summary>
		Turn,

		/// <summary>Something between the two readings may refuse, or keeps what it read: it answers by where the turn was given back.</summary>
		Between,

		/// <summary>Two operators of different strengths begin alike: the outer loop may take a turn the inner one may not.</summary>
		Strengths,

		/// <summary>Something asks while reading for a value the grouping is part of, or for a text that ends where the loop stopped.</summary>
		Value,

		/// <summary>What follows the repetition, other than itself, may begin with what a turn begins with.</summary>
		Follows,
	}

	/// <summary>A repetition that may follow itself, the rule it is written in, and what is said of it.</summary>
	public sealed record Found(RuleSymbol Rule, Node.Repeat Repeat, Verdict Verdict);

	/// <summary>What <see cref="Of"/> found, kept on the graph.</summary>
	internal sealed class Report(IReadOnlyList<Found> all)
	{
		public IReadOnlyList<Found> All { get; } = all;

		public HashSet<Node> Settled { get; } = NodeWalk.ByIdentity(all.Where(static one => one.Verdict == Verdict.Settled).Select(static one => (Node)one.Repeat));
	}

	static readonly Report None = new([]);

	/// <summary>Where a graph's report stands while it is worked out.</summary>
	static readonly Report Finding = new([]);

	/// <summary>Whether a turn of this repetition is never given back, by what is said above.</summary>
	public static bool Settles(Node.Repeat repeat, RecognitionGraph graph)
	{
		return graph.SettlesRegroupings && Reported(graph).Settled.Contains(repeat);
	}

	/// <summary>
	/// Every repetition a turn of which, given back, another reading of its rule could take with nothing read in
	/// between, in the order the rules are written, each with what is said of it. None over kinds.
	/// </summary>
	public static IReadOnlyList<Found> Of(RecognitionGraph graph)
	{
		return Reported(graph ?? throw new ArgumentNullException(nameof(graph))).All;
	}

	static Report Reported(RecognitionGraph graph)
	{
		if (graph.OverKinds)
			return None;

		// Nothing the search asks comes back here. If it did, the answer would be "not settled" for the moment, and
		// Determinism's cache of NeverGivesBack would keep that answer for good, whatever the search then found.
		Debug.Assert(!ReferenceEquals(graph.Regrouped, Finding), "Regrouping asked of a graph while it is being worked out.");

		if (graph.Regrouped is not { } report)
		{
			graph.Regrouped = Finding;
			graph.Regrouped = report = new Report(Find(graph));
		}

		return report;
	}

	static List<Found> Find(RecognitionGraph graph)
	{
		var found   = new List<Found>();
		var refused = graph.Recoveries.Count > 0 || graph.Context is not null || Reentry.Any(graph);

		// What a rule may end with: only a repetition its rule may end with, in a rule another reading may end with, can
		// be followed by a turn of its own with nothing read in between.
		var (ended, last) = Last(graph);

		// The rules whose value something asks for while reading, worked out where a repetition first asks.
		HashSet<RuleSymbol>? asked = null;

		// What a node may read of the seam other than by reading the seam first, by seam: it does not depend on the
		// repetition, and every repetition asks it of most of the grammar.
		var spaced = new Dictionary<RuleSymbol, Dictionary<Node, Ahead>>();

		foreach (var rule in graph.Rules)
		{
			// Another reading of the rule stands inside this one only where the rule comes back to itself.
			if (!ended.Contains(rule) || !graph.Bodies.TryGetValue(rule, out var body) || !graph.Calls.Recurses(rule))
				continue;

			var seam = FollowSets.SeamOf(rule, graph);

			foreach (var node in NodeWalk.Descendants(body))
			{
				if (node is not Node.Repeat { Min: 0 } repeat || repeat.Max == 0 || !last.Contains(repeat))
					continue;

				var reach = new Reach(graph, repeat, seam, SpacedUnder(seam));
				var ahead = reach.After();

				// No turn of it follows where it stops: what it gives back, something else takes.
				if ((ahead & Ahead.Turn) == 0)
					continue;

				var seamed = (ahead & Ahead.Seamed) != 0;

				var verdict =
					refused                                               ? Verdict.Grammar :
					!Plain(repeat.Body)                                   ? Verdict.Turn :
					(ahead & Ahead.Asks) != 0                             ? Verdict.Between :
					seamed && (ahead & (Ahead.Looks | Ahead.Spaced)) != 0 ? Verdict.Between :
					!ToldApart(rule, repeat, seam, graph)                 ? Verdict.Strengths :
					Reads(rule, asked ??= Asked(graph), graph)            ? Verdict.Value :
					seamed && Named(reach, graph)                         ? Verdict.Value :
					!Determinism.GivesNothingBack(repeat, FollowSets.Apart(repeat, graph).Taught, graph, seam) ? Verdict.Follows :
					Verdict.Settled;

				found.Add(new Found(rule, repeat, verdict));
			}
		}

		return found;

		Dictionary<Node, Ahead> SpacedUnder(RuleSymbol? seam)
		{
			if (seam is null)
				return new Dictionary<Node, Ahead>(NodeIdentity.Instance);

			if (!spaced.TryGetValue(seam, out var known))
				spaced[seam] = known = new Dictionary<Node, Ahead>(NodeIdentity.Instance);

			return known;
		}
	}

	/// <summary>
	/// The rules some body may end with a call of, and the repetitions a body may end with: each with nothing after it
	/// in its body but what may read nothing.
	/// </summary>
	static (HashSet<RuleSymbol> Ended, HashSet<Node> Last) Last(RecognitionGraph graph)
	{
		var ended = new HashSet<RuleSymbol>();
		var last  = NodeWalk.ByIdentity([]);

		foreach (var body in graph.Bodies.Values)
			Walk(body);

		return (ended, last);

		void Walk(Node node)
		{
			// Follows the tree, as deep as the grammar writes it (DeepStack).
			if (DeepStack.Low)
			{
				DeepStack.Run(() =>
				{
					Walk(node);

					return true;
				});

				return;
			}

			switch (node)
			{
				case Node.Call(var called, _):
					ended.Add(called);

					return;

				case Node.Sequence(var parts):
					for (var i = parts.Count - 1; i >= 0; i--)
					{
						Walk(parts[i]);

						if (!FirstSets.Nullable(parts[i], graph))
							return;
					}

					return;

				case Node.Choice(var alternatives):
					foreach (var alternative in alternatives)
						Walk(alternative);

					return;

				case Node.Repeat(var turn, _, _):
					last.Add(node);
					Walk(turn);

					return;

				case Node.Counted(var turn, _, _):  Walk(turn); return;
				case Node.Capture(_, var captured): Walk(captured); return;
				case Node.Construct(var built, _):  Walk(built); return;
				case Node.Atomic(var kept):         Walk(kept); return;
				case Node.Marked(var kept, _):      Walk(kept); return;
				case Node.Bind(_, var bound, _):    Walk(bound); return;
			}
		}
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
	/// Whether something that runs while reading names a capture whose text may end where the repetition stopped, with
	/// no reading of the seam in between: with the seam between two readings of the repetition, such a text holds the
	/// spaces after it in one grouping and not in the other.
	/// </summary>
	static bool Named(Reach reach, RecognitionGraph graph)
	{
		var ends = reach.Ending();

		foreach (var body in graph.Bodies.Values)
		{
			List<string>? readers = null;

			foreach (var node in NodeWalk.Descendants(body))
			{
				if (node is not Node.Capture(var name, var held) || !reach.EndsWhereItStops(held, ends))
					continue;

				readers ??= [.. NodeWalk.Descendants(body).Select(static one => one switch
				{
					Node.Guard(var text, _)   => text,
					Node.Marked(_, var text)  => text,
					_                         => null,
				}).OfType<string>()];

				foreach (var text in readers)
					if (Demand.Names(graph, text, name))
						return true;
			}
		}

		return false;
	}

	/// <summary>What stands ahead of a place, before anything is read there but the seam.</summary>
	[Flags]
	internal enum Ahead : byte
	{
		None = 0,

		/// <summary>A turn of the repetition may be taken.</summary>
		Turn = 1,

		/// <summary>Something that may refuse, or that answers by what was read, stands before such a turn.</summary>
		Asks = 2,

		/// <summary>The seam stands before such a turn, and keeps its first reading.</summary>
		Seamed = 4,

		/// <summary>Something that may refuse or looks at the text stands before any reading of the seam.</summary>
		Looks = 8,

		/// <summary>Something other than the seam may read what the seam reads, before any reading of the seam.</summary>
		Spaced = 16,
	}

	/// <summary>
	/// What stands between a place where the repetition stops and the next place a turn of it could be taken, and what
	/// stands after a stop of it before the seam is read (<see cref="Ahead"/>).
	/// </summary>
	/// <remarks>
	/// The walk <see cref="FollowSets"/> makes, asked a smaller question: each node is told what follows it, a rule
	/// what follows any call of it, round until nothing changes. A turn that ends is followed by the repetition's next
	/// turn, and so is what stands before the repetition in its sequence.
	/// </remarks>
	/// <param name="spaced">What <c>Spaced</c> has said of a node under this seam, shared by every repetition asked.</param>
	internal sealed class Reach(RecognitionGraph graph, Node.Repeat repeat, RuleSymbol? seam, Dictionary<Node, Ahead> spaced)
	{
		readonly Node                          _origin  = graph.Original(repeat);
		readonly Dictionary<RuleSymbol, Ahead> _ends    = [];
		readonly Queue<RuleSymbol>             _pending = new();
		readonly HashSet<RuleSymbol>           _queued  = [];
		readonly Dictionary<RuleSymbol, bool>  _bare    = [];

		/// <summary>
		/// What the seam begins with, where a reading of it between two readings of the repetition is one the proof
		/// follows: a run with no fewest and no most that keeps its first reading, so that read twice it reads once.
		/// </summary>
		readonly FirstSets.First? _spaces =
			seam is not null && graph.Bodies.TryGetValue(seam, out var spacing) && spacing is Node.Atomic(Node.Repeat(_, 0, null))
				? FirstSets.Of(spacing, graph)
				: null;

		Ahead _after;

		/// <summary>What follows the repetition where it stops, wherever its rule is read.</summary>
		public Ahead After()
		{
			foreach (var rule in graph.Rules)
			{
				_ends[rule] = Ahead.None;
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

		bool Seam(Node node)
		{
			return _spaces is not null && node is Node.Call(var called, { Count: 0 }) && ReferenceEquals(called, seam);
		}

		void Walk(Node node, Ahead after)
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
					if (_ends.TryGetValue(called, out var held) && (held | after) != held)
					{
						_ends[called] = held | after;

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
						if (ReferenceEquals(node, repeat))
							_after |= after;

						// A turn that ends stands where the next one may begin.
						Walk(body, max == 1 ? after : after | Ahead.Turn);

						return;
					}

					// Another turn of any other repetition reads something, and the seam first or not.
					Walk(body, max == 1 ? after : after | Spaced(body));

					return;

				case Node.Counted(var body, _, _):  Walk(body, after | Spaced(body)); return;
				case Node.Capture(_, var captured): Walk(captured, after); return;
				case Node.Construct(var built, _):  Walk(built, after); return;

				// A group that ends keeps its first reading, whatever follows.
				case Node.Atomic(var kept):         Walk(kept, after); return;

				// The end of a mark before a turn is a place the two readings differ by; the end of a bound text is one
				// wherever the seam has not been read.
				case Node.Marked(var kept, _):      Walk(kept, (after & Ahead.Turn) != 0 ? after | Ahead.Asks : after); return;
				case Node.Bind(_, var bound, _):    Walk(bound, Refusing(after)); return;

				// What a look reads is given back whole: nothing follows its body.
				case Node.Lookahead(_, var seen):   Walk(seen, Ahead.None); return;
			}
		}

		/// <summary>What stands before something that may refuse, or that answers by what was read or by where it stands.</summary>
		static Ahead Refusing(Ahead after)
		{
			return (after & Ahead.Turn) != 0 ? after | Ahead.Asks : after | Ahead.Looks;
		}

		/// <summary>What what stands before a node is followed by, from what the node is.</summary>
		Ahead Before(Node node, Ahead after)
		{
			if (Stands(Bare(node)))
				return after | Ahead.Turn;

			// The seam, read whole: what stands past it is read where every reading is.
			if (Seam(node))
				return (after & ~(Ahead.Looks | Ahead.Spaced)) | ((after & Ahead.Turn) != 0 ? Ahead.Seamed : Ahead.None);

			if (!FirstSets.Nullable(node, graph))
				return Spaced(node);

			return (Unconditional(node) ? after : Refusing(after)) | Spaced(node);
		}

		/// <summary>Whether a node may read what the seam reads other than by reading the seam first.</summary>
		Ahead Spaced(Node node)
		{
			if (_spaces is null)
				return Ahead.None;

			if (!spaced.TryGetValue(node, out var known))
			{
				spaced[node] = known = FollowSets.Precedes(node, FollowSets.Continuation.None, graph, seam).AfterSeam.Overlaps(_spaces)
					? Ahead.Spaced
					: Ahead.None;
			}

			return known;
		}

		/// <summary>
		/// Whether a node can be read as nothing wherever it stands and whatever was read before it: an optional or a
		/// repetition that takes no turn, a choice with such an alternative, a rule that is one of these.
		/// </summary>
		/// <remarks>
		/// Narrower than <see cref="FirstSets.Unfailing"/>, which asks only that the node match: a group that keeps its
		/// first reading matches wherever it stands, and reads what is there.
		/// </remarks>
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

		/// <summary>
		/// The rules a reading of which may end where the repetition stopped, with nothing read after the stop: the
		/// least set that holds for every rule at once.
		/// </summary>
		public HashSet<RuleSymbol> Ending()
		{
			var ending = new HashSet<RuleSymbol>();
			var grows  = true;

			while (grows)
			{
				grows = false;

				foreach (var rule in graph.Rules)
					if (!ending.Contains(rule) && graph.Bodies.TryGetValue(rule, out var body) && EndsWhereItStops(body, ending))
					{
						ending.Add(rule);
						grows = true;
					}
			}

			return ending;
		}

		/// <summary>Whether a reading of a node may end where the repetition stopped, with nothing read after the stop.</summary>
		public bool EndsWhereItStops(Node node, HashSet<RuleSymbol> ending)
		{
			// Follows the tree, as deep as the grammar writes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => EndsWhereItStops(node, ending));

			switch (node)
			{
				case Node.Repeat(var body, _, _):
					return Stands(node) || EndsWhereItStops(body, ending);

				case Node.Sequence(var parts):
					for (var i = parts.Count - 1; i >= 0; i--)
					{
						if (EndsWhereItStops(parts[i], ending))
							return true;

						if (!Unconditional(parts[i]))
							return false;
					}

					return false;

				case Node.Choice(var alternatives):
					foreach (var alternative in alternatives)
						if (EndsWhereItStops(alternative, ending))
							return true;

					return false;

				case Node.Capture(_, var captured): return EndsWhereItStops(captured, ending);
				case Node.Construct(var built, _):  return EndsWhereItStops(built, ending);
				case Node.Atomic(var kept):         return EndsWhereItStops(kept, ending);
				case Node.Marked(var kept, _):      return EndsWhereItStops(kept, ending);
				case Node.Bind(_, var bound, _):    return EndsWhereItStops(bound, ending);
				case Node.Counted(var body, _, _):  return EndsWhereItStops(body, ending);
				case Node.Call(var called, _):      return ending.Contains(called);

				default:
					return false;
			}
		}
	}

	/// <summary>A part of a sequence past what only names or builds it: the repetition it is, where it is one.</summary>
	internal static Node Bare(Node node)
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

				default:
					return node;
			}
		}
	}
}
