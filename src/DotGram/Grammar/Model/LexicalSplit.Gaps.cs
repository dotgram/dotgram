using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// Where the reading over characters crosses no seam between two tokens, the reading over
/// tokens asks whether anything stood between them.
/// </summary>
/// <remarks>
/// <para>
/// Over characters, trivia may stand between two tokens only where a seam is woven between
/// them (§4.5): between the operands of a sequence, and between the turns of a repetition
/// whose turn is a sequence. Everywhere else the second token begins where the first ended
/// — between the turns of <c>Lexical.Word*</c>, a run of one valueless thing, so that
/// <c>Several = Word*</c> stops at the space in <c>ab cd</c>; across a <c>~</c>; in a rule of
/// a namespace without trivia. Over tokens the scanner skipped the trivia before any token
/// was made, so a gap is no longer something the syntactic machine can fail to read, and a
/// grammar that read <c>ab cd</c> as one run of words over tokens read a language the same
/// grammar refuses over characters.
/// </para>
/// <para>
/// So the seam is not dropped with the rest of the lexer. The rewrite leaves a mark where
/// each one stood, and this walks the syntactic machine with what the reading so far allows
/// in front of the next token: <see cref="Gap.Free"/> past a seam, or before anything has
/// been read, <see cref="Gap.Tight"/> since a token with no seam after it. Where the next
/// token is reached tight, a <see cref="Node.Glue"/> goes in front of it — the one node that
/// asks the token positions whether the two are adjacent, and what <c>~</c> was always
/// lowered to. The marks then go, and the machine is what it was, with a glue wherever a
/// seam was missing. A <c>~</c> the author wrote is taken out and put back by the same
/// walk, so it stands where the reading is tight and not where an empty operand beside it
/// left a seam in reach: <c>'x' &amp; Word? ~ Num</c> reads <c>x 1</c> over characters, the
/// seam after <c>'x'</c> being the last thing crossed.
/// </para>
/// <para>
/// A glue goes as far out as it can: in front of a call or a choice every way through which
/// reads a token before any seam, rather than in front of each token inside it. That is
/// what lets a rule called once after a seam and once tight be read the same way inside
/// both times. A repetition whose turns meet tight but which is entered past a seam has
/// its first turn taken out in front of it — <c>R*</c> is <c>(R &amp; (~R)*)?</c> — so that
/// every turn after the first is glued and the first is not.
/// </para>
/// <para>
/// What cannot be placed is refused rather than guessed: a token reached tight on one way
/// and past a seam on another, where no glue can stand in front of the one and not the
/// other. The grammar is then read over characters (<c>GRAM5004</c>), which is the reading
/// that says what it means.
/// </para>
/// <para>
/// A lookahead is walked like anything else, with the gap in front of it: <c>Word ~ ?=Num</c>
/// asks for a number that touches the word, and a run inside a look is held together as it
/// is outside one. What a look reads it gives back, so what follows it stands in front of the
/// same gap.
/// </para>
/// <para>
/// The first turn is written out only where it reads differently from the others, and only for a
/// run that can take a second turn. Past a glue the walk placed, what follows is walked as asked:
/// free for a token, whose question was answered, and tight for a glue another way needs, which
/// asks the same pair again. So a run nested in a written-out turn is held together, not written
/// out again, and the copies grow with the depth of nesting and not with its width.
/// </para>
/// </remarks>
sealed partial class LexicalSplit
{
	sealed partial class Rewriter
	{
		/// <summary>Where a seam stood, until <see cref="Glued"/> has read it and taken it out.</summary>
		/// <remarks>Compared by reference; never reaches the syntactic machine.</remarks>
		static readonly Node Seam = new Node.Marked(Node.Empty.Instance, "trivia");

		/// <summary>The ways through a node, seen from one of its ends.</summary>
		[Flags]
		enum Edge
		{
			None    = 0,

			/// <summary>A token is read with no seam between it and this end.</summary>
			Read    = 1,

			/// <summary>A seam is crossed before any token, or the node reads none past one.</summary>
			Seamed  = 2,

			/// <summary>Nothing is read and no seam is crossed.</summary>
			Through = 4,
		}

		/// <summary>What the reading so far allows in front of the next token.</summary>
		[Flags]
		enum Gap
		{
			None  = 0,

			/// <summary>A token was read, and no seam after it.</summary>
			Tight = 1,

			/// <summary>A seam was crossed since the last token, or nothing was read yet.</summary>
			Free  = 2,

			/// <summary>
			/// A glue the walk placed has asked whether the next token touches the last, and nothing
			/// has been read or crossed since.
			/// </summary>
			/// <remarks>
			/// Free for a token: the question has been answered for it. Tight for a glue that
			/// another way needs as well: asked again, it asks the same pair the same question.
			/// </remarks>
			Asked = 4,
		}

		/// <summary>A gap with what was asked settled: tight beside a way that is tight, free otherwise.</summary>
		static Gap Settled(Gap gap)
		{
			if ((gap & Gap.Asked) == 0)
				return gap;

			var rest = gap & ~Gap.Asked;

			return (rest & Gap.Tight) != 0 ? rest : rest | Gap.Free;
		}

		readonly Dictionary<RuleSymbol, (Edge Lead, Edge Trail)> _edges   = [];
		readonly Dictionary<RuleSymbol, Gap>                     _entries = [];
		readonly HashSet<RuleSymbol>                             _walked  = [];
		readonly HashSet<Node>                                   _keyed   = new(NodeIdentity.Instance);
		readonly Dictionary<Node, Node>                          _glued   = new(NodeIdentity.Instance);
		readonly Dictionary<Node, Edge>                          _leads   = new(NodeIdentity.Instance);
		readonly Dictionary<Node, Edge>                          _trails  = new(NodeIdentity.Instance);

		/// <summary>The syntactic rules' bodies as the rewrite left them, which every walk starts from.</summary>
		Dictionary<RuleSymbol, Node> _bodies = [];

		/// <summary>The rules a walk has just widened what they are entered with.</summary>
		readonly HashSet<RuleSymbol> _raised = [];

		/// <summary>Whether every rule's edges are known, so that a node's can be kept.</summary>
		bool _settled;

		/// <summary>
		/// The syntactic rules with a glue wherever the reading over characters crosses no seam
		/// between two tokens, and no mark of a seam left anywhere.
		/// </summary>
		void Glued(IReadOnlyList<RuleSymbol> rules, Dictionary<RuleSymbol, Node> bodies, List<string> blocked)
		{
			_walked.UnionWith(rules);

			// A copy: the final walk replaces each body in `bodies` as it goes, and every walk,
			// `Divided`'s included, starts from what the rewrite left.
			_bodies = new Dictionary<RuleSymbol, Node>(bodies);

			Keyed();
			Summarized(rules, bodies);

			_settled = true;

			// What a rule is entered with is what its callers have read. A call adds to it, so a
			// rule is walked again whenever what it is entered with grows, until nothing grows;
			// then every rule is walked once more with what it is entered with, and that is kept.
			foreach (var rule in rules)
				if (graph.Publications.Any(one => one.Rule == rule))
					_entries[rule] = Gap.Free;

			var pending = new Queue<RuleSymbol>(rules);
			var queued  = new HashSet<RuleSymbol>(rules);

			while (pending.Count > 0)
			{
				var rule = pending.Dequeue();

				queued.Remove(rule);
				Walk(_bodies[rule], Entry(rule), rule, []);

				foreach (var raised in _raised)
					if (queued.Add(raised))
						pending.Enqueue(raised);

				_raised.Clear();
			}

			_glued.Clear();

			var walkedBodies = new Dictionary<RuleSymbol, Node>();
			var undecided    = new List<string>();

			foreach (var rule in rules)
			{
				var (node, _, glued) = Walk(_bodies[rule], Entry(rule), rule, undecided);
				var walked           = glued ? Prepended(node) : node;

				_glued[bodies[rule]] = walked;
				walkedBodies[rule]   = walked;
			}

			// A token reached tight on one way and past a seam on another has no single glue. The
			// gap is then made a token of its own, between every two tokens with trivia between
			// them, and every seam reads it where it stands: the reading over tokens is then the
			// reading over characters with each run of trivia read as one item, and nothing has
			// to be decided before the input is read.
			if (undecided.Count > 0)
			{
				_glued.Clear();

				GapKind = inventory.Kinds.Count + 1;

				foreach (var rule in rules)
				{
					var interleaved = Interleaved(_bodies[rule]);

					_glued[_bodies[rule]] = interleaved;
					bodies[rule]          = interleaved;
				}

				foreach (var one in _became.ToList())
					if (_glued.TryGetValue(one.Value, out var glued))
						_became[one.Key] = glued;
					else if (ReferenceEquals(one.Value, Seam))
						_became[one.Key] = Gapped();

				foreach (var one in _resynced.ToList())
					_resynced[one.Key] = one.Value with { Sync = Interleaved(one.Value.Sync) };

				return;
			}

			foreach (var rule in rules)
				bodies[rule] = walkedBodies[rule];

			// The graph's tables keyed by node follow the nodes they were keyed by into the
			// glued machine, and a recovery's synchronization loses its marks like any body.
			foreach (var one in _became.ToList())
				if (_glued.TryGetValue(one.Value, out var glued))
					_became[one.Key] = glued;
				else if (ReferenceEquals(one.Value, Seam))
					_became[one.Key] = Node.Empty.Instance;

			foreach (var one in _resynced.ToList())
				_resynced[one.Key] = one.Value with { Sync = Unmarked(one.Value.Sync) };
		}

		/// <summary>Every node a table of the graph is keyed by, as the rewrite made it.</summary>
		/// <remarks>A repetition whose turn holds one of them is not unrolled: a copy would not be keyed.</remarks>
		void Keyed()
		{
			var keys = new List<Node>();

			keys.AddRange(graph.Recoveries.Keys);
			keys.AddRange(graph.Forwarded.Keys);
			keys.AddRange(graph.Powers.Keys);
			keys.AddRange(graph.Ceilings.Keys);

			foreach (var climbing in graph.Climbing.Values)
				keys.AddRange(climbing.Keys);

			foreach (var fold in graph.Folds.Values)
			{
				keys.Add(fold.Loop);
				keys.AddRange(fold.Accumulators.Keys);
			}

			foreach (var key in keys)
				if (_became.TryGetValue(key, out var became))
					_keyed.Add(became);
		}

		/// <summary>What a rule is entered with: free where nothing calls it, as a publication is.</summary>
		Gap Entry(RuleSymbol rule)
		{
			return _entries.TryGetValue(rule, out var entry) && entry != Gap.None ? entry : Gap.Free;
		}

		/// <summary>Each rule's edges, to a fixed point: a call is seen through to what it reads.</summary>
		void Summarized(IReadOnlyList<RuleSymbol> rules, Dictionary<RuleSymbol, Node> bodies)
		{
			for (var changed = true; changed;)
			{
				changed = false;

				foreach (var rule in rules)
				{
					var was   = _edges.TryGetValue(rule, out var known) ? known : (Lead: Edge.None, Trail: Edge.None);
					var lead  = was.Lead  | Edges(bodies[rule], true);
					var trail = was.Trail | Edges(bodies[rule], false);

					if ((lead, trail) != was)
					{
						_edges[rule] = (lead, trail);
						changed      = true;
					}
				}
			}
		}

		/// <summary>The ways through a node, from its start (<paramref name="lead"/>) or from its end.</summary>
		/// <remarks>Kept once every rule's edges are settled: the walk asks it of each node it passes, and of each above it.</remarks>
		Edge Edges(Node node, bool lead)
		{
			// Follows nesting, so it is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Edges(node, lead));

			var known = lead ? _leads : _trails;

			if (_settled && known.TryGetValue(node, out var edges))
				return edges;

			edges = EdgesOf(node, lead);

			if (_settled)
				known[node] = edges;

			return edges;
		}

		Edge EdgesOf(Node node, bool lead)
		{
			if (ReferenceEquals(node, Seam))
				return Edge.Seamed;

			switch (node)
			{
				case Node.Literal or Node.Element or Node.External:
					return Edge.Read;

				// A terminal that builds is a call, and reads one token; a syntactic rule is seen
				// through. Nothing else is called from here.
				case Node.Call(var called, _):
				{
					if (!_walked.Contains(called))
						return Edge.Read;

					return _edges.TryGetValue(called, out var edges) ? lead ? edges.Lead : edges.Trail : Edge.None;
				}

				case Node.Sequence(var parts):
				{
					var edges = Edge.None;

					for (var i = 0; i < parts.Count; i++)
					{
						var one = Edges(parts[lead ? i : parts.Count - 1 - i], lead);

						edges |= one & ~Edge.Through;

						if ((one & Edge.Through) == 0)
							return edges;
					}

					return edges | Edge.Through;
				}

				case Node.Choice(var alternatives):
				{
					var edges = Edge.None;

					foreach (var alternative in alternatives)
						edges |= Edges(alternative, lead);

					return edges;
				}

				case Node.Repeat(var body, var min, _):
					return Edges(body, lead) | (min == 0 ? Edge.Through : Edge.None);

				case Node.Atomic(var kept):
					return Edges(kept, lead);

				case Node.Marked(var kept, _):
					return Edges(kept, lead);

				case Node.Capture(_, var held):
					return Edges(held, lead);

				case Node.Construct(var built, _):
					return Edges(built, lead);

				// Empty, a guard, a condition, a look, a glue: read nothing and cross nothing.
				default:
					return Edge.Through;
			}
		}

		/// <summary>What follows a node whose far end is <paramref name="trail"/>, entered with <paramref name="gap"/>.</summary>
		static Gap After(Edge trail, Gap gap)
		{
			return ((trail & Edge.Read)    != 0 ? Gap.Tight : Gap.None) |
				((trail & Edge.Seamed)  != 0 ? Gap.Free  : Gap.None) |
				((trail & Edge.Through) != 0 ? gap       : Gap.None);
		}

		/// <summary>
		/// A node walked with what the reading so far allows in front of its first token: the
		/// node with its glues placed and its marks gone, what it allows after itself, and
		/// whether a glue has to go in front of it.
		/// </summary>
		(Node Node, Gap After, bool Glued) Walk(Node node, Gap gap, RuleSymbol owner, List<string> refused)
		{
			// Follows nesting, so it is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Walk(node, gap, owner, refused));

			// As far out as it goes: in front of everything that reads a token before any seam
			// on every way through it, which then reads on as if past one.
			if (Settled(gap) == Gap.Tight && Edges(node, true) == Edge.Read)
			{
				var (inner, after, _) = Walk(node, Gap.Asked, owner, refused);

				return (inner, after, true);
			}

			if (ReferenceEquals(node, Seam))
				return (Node.Empty.Instance, Gap.Free, false);

			switch (node)
			{
				case Node.Literal or Node.Element or Node.External:
				case Node.Call(var called, _) when !_walked.Contains(called):
				{
					if ((Settled(gap) & Gap.Tight) != 0)
					{
						refused.Add(
							$"in {owner.Name}, trivia may stand before {Written(node)} on one way of reaching it and " +
							"not on another, and over tokens the two are one place");
					}

					return (node, Gap.Tight, false);
				}

				case Node.Call(var called, _):
				{
					var entry = _entries.TryGetValue(called, out var known) ? known : Gap.None;

					if ((entry | gap) != entry)
					{
						_entries[called] = entry | gap;
						_raised.Add(called);
					}

					var trail = _edges.TryGetValue(called, out var edges) ? edges.Trail : Edge.None;

					return (node, After(trail, gap), false);
				}

				// Put back below wherever the reading is tight.
				case Node.Glue:
					return (Node.Empty.Instance, gap, false);

				// A look asks its question of the tokens in front of it as the reading would, so it is
				// walked with the gap in front of it: `Word ~ ?=Num` looks for a number that touches
				// the word. What it reads is given back, so what follows it is in front of the same gap.
				case Node.Lookahead lookahead:
				{
					var (inner, _, glued) = Walk(lookahead.Body, gap, owner, refused);

					inner = glued ? Prepended(inner) : inner;

					if (ReferenceEquals(inner, lookahead.Body))
						return (node, gap, false);

					return (Replaced(node, inner is Node.Empty ? Node.Empty.Instance : lookahead with { Body = inner }), gap, false);
				}

				case Node.Sequence(var parts):
				{
					var kept  = new List<Node>(parts.Count + 1);
					var after = gap;

					foreach (var part in parts)
					{
						var (one, next, glued) = Walk(part, after, owner, refused);

						if (glued)
							kept.Add(Node.Glue.Instance);

						if (one is not Node.Empty)
							kept.Add(one);

						after = next;
					}

					return (Sequence(node, kept, parts), after, false);
				}

				case Node.Choice(var alternatives):
				{
					var kept  = new List<Node>(alternatives.Count);
					var after = Gap.None;

					foreach (var alternative in alternatives)
					{
						var (one, next, glued) = Walk(alternative, gap, owner, refused);

						kept.Add(glued ? Prepended(one) : one);
						after |= next;
					}

					var same = kept.Select((one, i) => ReferenceEquals(one, alternatives[i])).All(static one => one);

					return (same ? node : Replaced(node, ((Node.Choice)node).Rebuild(kept)), after, false);
				}

				case Node.Repeat(var body, var min, var max):
				{
					var trail = Edges(body, false);
					var turn  = After(trail, Gap.None);
					var head  = max == 1 ? gap : gap | After(trail, gap);
					var both  = Settled(head);

					// Entered one way and its turns meeting the other: the first turn goes in front,
					// and every turn after it meets the one before as the rest do. Only where a turn
					// always reads and ends one way, which is what makes the rest one way.
					if (max is null or > 1 && both == (Gap.Tight | Gap.Free) && (trail & Edge.Through) == 0 &&
						turn != both && Unrolls(node) && Divided(body, head, owner))
					{
						var rest     = new Node.Repeat(Copied(body), Math.Max(min - 1, 0), max - 1);
						var unrolled = (Node)new Node.Sequence([body, rest]);

						if (min == 0)
							unrolled = new Node.Repeat(unrolled, 0, 1);

						var (walked, after, glued) = Walk(unrolled, gap, owner, refused);

						_glued[node] = walked;

						return (walked, after, glued);
					}

					var (walkedTurn, next, gluedTurn) = Walk(body, head, owner, refused);

					walkedTurn = gluedTurn ? Prepended(walkedTurn) : walkedTurn;

					if (walkedTurn is Node.Empty)
						return (Replaced(node, Node.Empty.Instance), min == 0 ? gap | next : next, false);

					return (
						ReferenceEquals(walkedTurn, body) ? node : Replaced(node, new Node.Repeat(walkedTurn, min, max)),
						min == 0 ? gap | next : next,
						false);
				}

				case Node.Atomic(var kept):
				{
					var (inner, after, glued) = Walk(kept, gap, owner, refused);

					inner = glued ? Prepended(inner) : inner;

					return (
						ReferenceEquals(inner, kept) ? node
							: Replaced(node, inner is Node.Empty ? Node.Empty.Instance : new Node.Atomic(inner)),
						after,
						false);
				}

				case Node.Marked(var kept, var text):
				{
					var (inner, after, glued) = Walk(kept, gap, owner, refused);

					inner = glued ? Prepended(inner) : inner;

					return (
						ReferenceEquals(inner, kept) ? node
							: Replaced(node, inner is Node.Empty ? Node.Empty.Instance : new Node.Marked(inner, text)),
						after,
						false);
				}

				case Node.Capture(var name, var held):
				{
					var (inner, after, glued) = Walk(held, gap, owner, refused);

					inner = glued ? Prepended(inner) : inner;

					return (ReferenceEquals(inner, held) ? node : Replaced(node, new Node.Capture(name, inner)), after, false);
				}

				case Node.Construct(var built, var how):
				{
					var (inner, after, glued) = Walk(built, gap, owner, refused);

					inner = glued ? Prepended(inner) : inner;

					return (ReferenceEquals(inner, built) ? node : Replaced(node, new Node.Construct(inner, how)), after, false);
				}

				default:
					return (node, gap, false);
			}
		}

		/// <summary>A node as the grammar wrote it, rather than as the kinds it became.</summary>
		string Written(Node node)
		{
			foreach (var one in _became)
				if (ReferenceEquals(one.Value, node))
					return one.Key.ToString();

			return node.ToString();
		}

		/// <summary>
		/// Whether a turn entered both ways reads differently on the two: a token or a look in it is
		/// reached tight on one and past a seam on the other.
		/// </summary>
		/// <remarks>
		/// Asked by walking the turn and putting back what the walk told the rules it calls, so that
		/// a turn that reads the same either way is not written out twice for nothing.
		/// </remarks>
		bool Divided(Node body, Gap head, RuleSymbol owner)
		{
			var entries = new Dictionary<RuleSymbol, Gap>(_entries);
			var raised  = new HashSet<RuleSymbol>(_raised);
			var glued   = new Dictionary<Node, Node>(_glued, NodeIdentity.Instance);
			var refused = new List<string>();

			Walk(body, head, owner, refused);

			// A rule the turn calls, entered both ways by it, is walked so too: what it reads first
			// may be a token or a look as well. Each one once.
			var seen    = new HashSet<RuleSymbol>();
			var pending = new Stack<RuleSymbol>(
				_entries.Where(one => Settled(one.Value) == (Gap.Tight | Gap.Free) && Known(entries, one.Key) != one.Value)
					.Select(one => one.Key));

			while (refused.Count == 0 && pending.Count > 0)
			{
				var rule = pending.Pop();

				if (!seen.Add(rule) || !_bodies.TryGetValue(rule, out var called))
					continue;

				var before = new Dictionary<RuleSymbol, Gap>(_entries);

				Walk(called, Gap.Tight | Gap.Free, rule, refused);

				foreach (var one in _entries)
					if (Settled(one.Value) == (Gap.Tight | Gap.Free) && Known(before, one.Key) != one.Value)
						pending.Push(one.Key);
			}

			var divided = refused.Count > 0;

			_entries.Clear();

			foreach (var one in entries)
				_entries[one.Key] = one.Value;

			_raised.Clear();
			_raised.UnionWith(raised);

			_glued.Clear();

			foreach (var one in glued)
				_glued[one.Key] = one.Value;

			return divided;
		}

		/// <summary>What a rule was entered with, none where nothing had entered it.</summary>
		static Gap Known(Dictionary<RuleSymbol, Gap> entries, RuleSymbol rule)
		{
			return entries.TryGetValue(rule, out var entry) ? entry : Gap.None;
		}

		/// <summary>
		/// A repetition whose first turn can be written out in front of it: nothing in the turn is keyed
		/// or builds.
		/// </summary>
		/// <remarks>
		/// A run inside the turn is written out again only in the first turn. The copy is walked past
		/// the glue in front of it as asked (<see cref="Gap.Asked"/>), so a run inside it meets the
		/// turns before it tight both ways and is glued, not written out: one copy of a run for each
		/// level of nesting, not one for each way down.
		/// </remarks>
		bool Unrolls(Node repeat)
		{
			return !_keyed.Contains(repeat) &&
				!NodeWalk.Descendants(((Node.Repeat)repeat).Body).Any(one =>
					_keyed.Contains(one) ||
					one is Node.Capture or Node.Construct or Node.Bind or Node.Same or Node.Counted);
		}

		/// <summary>The same nodes, new ones, so that no node stands twice in the machine.</summary>
		static Node Copied(Node node)
		{
			if (ReferenceEquals(node, Seam))
				return node;

			return node switch
			{
				Node.Sequence(var parts)        => new Node.Sequence([.. parts.Select(Copied)]),
				Node.Choice(var alternatives)   => ((Node.Choice)node).Rebuild([.. alternatives.Select(Copied)]),
				Node.Repeat(var body, var m, var x) => new Node.Repeat(Copied(body), m, x),
				Node.Atomic(var kept)           => new Node.Atomic(Copied(kept)),
				Node.Marked(var kept, var text) => new Node.Marked(Copied(kept), text),
				Node.Lookahead lookahead        => lookahead with { Body = Copied(lookahead.Body) },
				Node.Empty or Node.Glue         => node,
				_                               => node with { },
			};
		}

		/// <summary>The kind of the gap where seams are read as tokens, 0 where they are not.</summary>
		public int GapKind { get; private set; }

		/// <summary>A seam over gap tokens: the gap where one stands.</summary>
		Node Gapped()
		{
			// Scratch mutant: a seam that does not read the gap.
			if (LexicalSplit.GapMutant == "noread")
				return Node.Empty.Instance;

			return new Node.Repeat(new Node.Literal(((char)GapKind).ToString()), 0, 1);
		}

		/// <summary>
		/// A node with every mark of a seam read as the gap token, and every glue gone: a gap that
		/// no seam reads is a token nothing reads, so two tokens with no seam between them meet
		/// only where nothing stood between them.
		/// </summary>
		Node Interleaved(Node node)
		{
			if (ReferenceEquals(node, Seam))
				return Gapped();

			Node interleaved;

			switch (node)
			{
				case Node.Glue:
					return Node.Empty.Instance;

				case Node.Sequence(var parts):
				{
					var kept = parts.Select(Interleaved).Where(static one => one is not Node.Empty).ToList();

					return Sequence(node, kept, parts);
				}

				case Node.Choice(var alternatives):
				{
					var kept = alternatives.Select(Interleaved).ToList();

					interleaved = kept.Select((one, i) => ReferenceEquals(one, alternatives[i])).All(static one => one)
						? node
						: ((Node.Choice)node).Rebuild(kept);
					break;
				}

				case Node.Repeat(var body, var min, var max):
				{
					var turn = Interleaved(body);

					// `trivia?` is the gap or nothing, which the gap read as a seam already is.
					interleaved = ReferenceEquals(turn, body) ? node
						: turn is Node.Empty ? Node.Empty.Instance
						: ReferenceEquals(body, Seam) && max == 1 ? turn
						: new Node.Repeat(turn, min, max);
					break;
				}

				case Node.Lookahead(_, var seen):
					interleaved = Interleaved(seen) is var watched && ReferenceEquals(watched, seen) ? node
						: watched is Node.Empty ? Node.Empty.Instance : ((Node.Lookahead)node) with { Body = watched };
					break;

				case Node.Atomic(var kept):
					interleaved = Interleaved(kept) is var inner && ReferenceEquals(inner, kept) ? node
						: inner is Node.Empty ? Node.Empty.Instance : new Node.Atomic(inner);
					break;

				case Node.Marked(var kept, var text):
					interleaved = Interleaved(kept) is var noted && ReferenceEquals(noted, kept) ? node
						: noted is Node.Empty ? Node.Empty.Instance : new Node.Marked(noted, text);
					break;

				case Node.Capture(var name, var held):
					interleaved = Interleaved(held) is var captured && ReferenceEquals(captured, held) ? node
						: new Node.Capture(name, captured);
					break;

				case Node.Construct(var built, var how):
					interleaved = Interleaved(built) is var made && ReferenceEquals(made, built) ? node
						: new Node.Construct(made, how);
					break;

				default:
					return node;
			}

			return ReferenceEquals(interleaved, node) ? node : Replaced(node, interleaved);
		}

		/// <summary>A node with every mark of a seam in it taken out, and nothing else changed.</summary>
		Node Unmarked(Node node)
		{
			if (ReferenceEquals(node, Seam))
				return Node.Empty.Instance;

			Node unmarked;

			switch (node)
			{
				case Node.Sequence(var parts):
				{
					var kept = parts.Select(Unmarked).Where(static one => one is not Node.Empty).ToList();

					return Sequence(node, kept, parts);
				}

				case Node.Choice(var alternatives):
				{
					var kept = alternatives.Select(Unmarked).ToList();

					unmarked = kept.Select((one, i) => ReferenceEquals(one, alternatives[i])).All(static one => one)
						? node
						: ((Node.Choice)node).Rebuild(kept);
					break;
				}

				case Node.Repeat(var body, var min, var max):
					unmarked = Unmarked(body) is var turn && ReferenceEquals(turn, body) ? node
						: turn is Node.Empty ? Node.Empty.Instance : new Node.Repeat(turn, min, max);
					break;

				case Node.Lookahead(_, var seen):
					unmarked = Unmarked(seen) is var watched && ReferenceEquals(watched, seen) ? node
						: watched is Node.Empty ? Node.Empty.Instance : ((Node.Lookahead)node) with { Body = watched };
					break;

				case Node.Atomic(var kept):
					unmarked = Unmarked(kept) is var inner && ReferenceEquals(inner, kept) ? node
						: inner is Node.Empty ? Node.Empty.Instance : new Node.Atomic(inner);
					break;

				case Node.Marked(var kept, var text):
					unmarked = Unmarked(kept) is var noted && ReferenceEquals(noted, kept) ? node
						: noted is Node.Empty ? Node.Empty.Instance : new Node.Marked(noted, text);
					break;

				case Node.Capture(var name, var held):
					unmarked = Unmarked(held) is var captured && ReferenceEquals(captured, held) ? node
						: new Node.Capture(name, captured);
					break;

				case Node.Construct(var built, var how):
					unmarked = Unmarked(built) is var made && ReferenceEquals(made, built) ? node
						: new Node.Construct(made, how);
					break;

				default:
					return node;
			}

			return ReferenceEquals(unmarked, node) ? node : Replaced(node, unmarked);
		}

		/// <summary>The parts as a sequence, collapsed as the rewrite collapses one; the same node where nothing changed.</summary>
		Node Sequence(Node node, List<Node> kept, IReadOnlyList<Node> parts)
		{
			if (kept.Count == parts.Count && kept.Select((one, i) => ReferenceEquals(one, parts[i])).All(static one => one))
				return node;

			return Replaced(
				node,
				kept.Count switch
				{
					0 => Node.Empty.Instance,
					1 => kept[0],
					_ => new Node.Sequence(kept),
				});
		}

		/// <summary>A glue in front of a node, inside it where it is a sequence.</summary>
		static Node Prepended(Node node)
		{
			return node is Node.Sequence(var parts)
				? new Node.Sequence([Node.Glue.Instance, .. parts])
				: new Node.Sequence([Node.Glue.Instance, node]);
		}

		/// <summary>Records what a node became, so that the tables keyed by it follow it.</summary>
		Node Replaced(Node node, Node by)
		{
			_glued[node] = by;

			return by;
		}
	}
}
