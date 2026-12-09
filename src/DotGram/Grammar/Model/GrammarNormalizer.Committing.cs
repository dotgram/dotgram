using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

sealed partial class GrammarNormalizer
{
	/// <summary>Whether <see cref="CommitClimbCalls"/> runs (<see cref="GramCompilerOptions.CommitClimbCalls"/>).</summary>
	bool _commitClimbs;

	/// <summary>
	/// For one test only: <see cref="Committable"/> does not ask that a prefix read its operand at the
	/// highest power the rule reads one at, so that the test can show the parsers then disagree.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> PrefixPowersUnasked = new();

	/// <summary>
	/// Reads a call of a climbing rule committed, as <c>{ }</c> would, where nothing after the call
	/// can begin where a turn of the rule's loop begins.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A climbing rule over characters gives back: every turn of its loop leaves a way, and so does
	/// whatever chose the operator past the seam. Where what follows the call refuses, the reader
	/// takes the latest of those ways and reads the whole call again from its start, one turn
	/// shorter, and again: <c>e: Expr &amp; ';'</c> refused a chain of n operators in time growing
	/// with n². The braces of <c>{ e: Expr }</c> drop the ways when the call answers, and the refusal
	/// is at once.
	/// </para>
	/// <para>
	/// They change nothing where every reading of the call but its first ends where a turn begins
	/// and what follows the call cannot begin there. The first holds of a rule that satisfies
	/// <see cref="Committable"/>. A turn its own loop gives back leaves the reading at that turn's
	/// start. An operand read at power r takes only operators of strength r or more, and so does
	/// everything read inside it, at any depth outside parentheses: a tail reads its operand at its
	/// own strength or one above, and every prefix reads its operand at the highest power the rule
	/// reads one at, which is never below r. So whatever an operand gives back, at any depth, is an
	/// operator of strength r or more, and every loop between it and the operand's own alternative
	/// carries a ceiling of r or less, which takes only weaker ones: none of them takes it, no turn
	/// of another strength begins with the same character, and the reading ends there. A prefix that
	/// read its operand lower would let its operand take a weak operator inside a strong operand,
	/// and give it back to a loop further out, which takes it: a second reading, grouped otherwise,
	/// ending where the first did, which a guard after the call reading the value tells apart
	/// (<c>'-' &amp; o: Expr &gt;&gt; 1</c> under <c>'*' … &lt;&lt; 3</c>, <c>1*-1+1</c>). Every other part of
	/// the rule has one reading, or is a call proved the same way and followed by nothing that can
	/// begin a turn of its own. The second is <see cref="Determinism.NeverGivesBack"/> asked of the
	/// loop under what follows the call, which is the question of where a turn begins and what can
	/// stand there, seam and look behind included.
	/// </para>
	/// <para>
	/// So a committed call drops only readings that end where a turn begins, which what follows it
	/// refuses there whatever their value: the verdict, the end and the value are the first reading's
	/// either way. The readings dropped read again only text the first reading read, and a turn the
	/// ceiling refuses reads nothing, so nothing they refuse stands further than the first reading's
	/// own refusals.
	/// </para>
	/// <para>
	/// Calls are wrapped only in rules that do not climb themselves: a call inside a climbing rule
	/// is read under the committed call of that rule, whose braces drop its ways as well. A call a
	/// publication makes is not in a body and stays as it was. Over characters only, not in a grammar
	/// that recovers, and not in one with a <c>context</c> or a <c>state</c>, whose constructions a
	/// reading dropped would have run against it.
	/// </para>
	/// <para>
	/// The checks that read no follow set run first, and the follow sets are worked out only for a
	/// grammar where some rule passes them.
	/// </para>
	/// </remarks>
	void CommitClimbCalls()
	{
		if (!_commitClimbs || _climbing.Count == 0 || _recoveries.Count > 0 ||
			_diagnostics.Any(static one => one.Severity == GramSeverity.Error))
			return;

		var graph  = Settling();
		var proved = new Dictionary<RuleSymbol, Node.Repeat>();

		// What a rule can be asked without its follow: its shape, what it reaches, its ceilings and
		// powers, and what its tails begin with.
		foreach (var rule in _rules)
			if (Loop(rule) is { } loop && Shaped(rule, graph))
				proved[rule] = loop;

		if (proved.Count == 0)
			return;

		var follow = FollowSets.Of(graph);

		// The climbing rules that qualify, with their loops. A rule may read another one, and the two
		// each other through parentheses, so this is the largest set every member of which qualifies
		// with the others assumed to: every climbing rule at first, and those that do not given up
		// until none is. Each reading of one is a finite tree, and what is assumed of a rule read
		// inside it is assumed of a smaller tree, so the assumption is the induction's.
		for (var shrank = true; shrank;)
		{
			shrank = false;

			foreach (var rule in proved.Keys.ToList())
				if (!Committable(rule, graph, follow, proved))
				{
					proved.Remove(rule);
					shrank = true;
				}
		}

		if (proved.Count == 0)
			return;

		var committed = new HashSet<Node>(NodeIdentity.Instance);

		foreach (var rule in _rules)
			if (!_climbing.ContainsKey(rule) && _bodies.TryGetValue(rule, out var body))
				CommittedSites(body, follow[rule], FollowSets.SeamOf(rule, graph), graph, proved, committed);

		if (committed.Count == 0)
			return;

		foreach (var rule in _rules.ToList())
			if (!_climbing.ContainsKey(rule) && _bodies.TryGetValue(rule, out var body))
				_bodies[rule] = Committed(body, committed);
	}

	/// <summary>
	/// The loop of a climbing rule whose body is what comes before the loop and then the loop, the
	/// shape the binding powers' rewrite left; null for any other rule or shape.
	/// </summary>
	Node.Repeat? Loop(RuleSymbol rule)
	{
		if (!_climbing.TryGetValue(rule, out var levels) || levels.Count == 0 ||
			!_folds.TryGetValue(rule, out var fold) || fold.Loop is not Node.Repeat { Min: 0, Max: null } loop ||
			!_bodies.TryGetValue(rule, out var body) ||
			body is not Node.Sequence { Nodes.Count: >= 2 } sequence || !ReferenceEquals(sequence.Nodes[sequence.Nodes.Count - 1], loop))
			return null;

		return loop;
	}

	/// <summary>
	/// What <see cref="Committable"/> asks that needs no follow set: nothing the rule reaches reads
	/// state or the host (<see cref="Plain"/>); every alternative that may end with an operand leaves
	/// the loop a ceiling (one operand, at one power); every prefix reads its operand at the highest
	/// power any operand is read at; and tails of different strengths begin, past the seam, with
	/// different characters.
	/// </summary>
	bool Shaped(RuleSymbol rule, RecognitionGraph graph)
	{
		var levels = _climbing[rule];
		var body   = _bodies[rule];
		var seam   = FollowSets.SeamOf(rule, graph);

		if (!Plain(rule, graph))
			return false;

		// Every alternative that may end with an operand leaves a ceiling: the power it read it at.
		var highest  = int.MinValue;
		var prefixes = new List<int>();

		foreach (var node in NodeWalk.Descendants(body))
		{
			if (!_ceilings.TryGetValue(node, out var ceiling))
				continue;

			if (LastReads(node, rule).Calls.Count == 0)
				continue;

			if (ceiling < 0)
				return false;

			highest = Math.Max(highest, ceiling);

			if (!levels.ContainsKey(node))
				prefixes.Add(ceiling);
		}

		// The powers never drop down an operand: a prefix reads its operand at the highest power any is
		// read at, so nothing inside an operand read at r takes an operator weaker than r.
		if (!PrefixPowersUnasked.Value && prefixes.Any(power => power < highest))
			return false;

		// Tails of two strengths cannot begin with one character past the seam: what an operand gave
		// back is not taken by a weaker turn of the loop around it.
		var begins = new List<(int Level, FirstSets.First First)>(levels.Count);

		foreach (var tail in levels)
		{
			if (Begins(tail.Key, seam, graph) is not { } first)
				return false;

			foreach (var other in begins)
				if (other.Level != tail.Value && other.First.Overlaps(first))
					return false;

			begins.Add((tail.Value, first));
		}

		return true;
	}

	/// <summary>
	/// Whether every reading of a climbing rule but the first ends where a turn of its loop begins
	/// (<see cref="CommitClimbCalls"/>), the rules of <paramref name="proved"/> taken to qualify: they
	/// passed <see cref="Shaped"/>, and every part of the rule but the operands has one reading where
	/// it stands (<see cref="OneReading"/>).
	/// </summary>
	bool Committable(
		RuleSymbol rule, RecognitionGraph graph, IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation> follow,
		IReadOnlyDictionary<RuleSymbol, Node.Repeat> proved)
	{
		var loop     = proved[rule];
		var body     = _bodies[rule];
		var sequence = (Node.Sequence)body;
		var seam     = FollowSets.SeamOf(rule, graph);
		var operands = new HashSet<Node>(NodeIdentity.Instance);

		foreach (var node in NodeWalk.Descendants(body))
			if (_ceilings.ContainsKey(node))
				foreach (var call in LastReads(node, rule).Calls)
					operands.Add(call);

		var afterTurn = FollowSets.Precedes(loop, follow[rule], graph, seam);

		if (!OneReading(loop.Body, afterTurn))
			return false;

		var next = afterTurn;

		for (var i = sequence.Nodes.Count - 2; i >= 0; i--)
		{
			if (!OneReading(sequence.Nodes[i], next))
				return false;

			next = FollowSets.Precedes(sequence.Nodes[i], next, graph, seam);
		}

		return true;

		// Whether a node has one reading that what follows it can take: an operand of the rule (the
		// ceiling sees to it), a call of the rule or of another proved one under a continuation that
		// cannot begin its turn, a choice told apart by a character past the seam, or anything with
		// one match where it stands.
		bool OneReading(Node node, FollowSets.Continuation following)
		{
			// Follows the body only, so it is as deep as the rule is written (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => OneReading(node, following));

			switch (node)
			{
				case Node.Call(var called, { Count: 0 }) when ReferenceEquals(called, rule):
					return operands.Contains(node) || Determinism.NeverGivesBack(loop, following.Taught, graph, seam);

				case Node.Call(var called, { Count: 0 }) when proved.TryGetValue(called, out var its):
				{
					var calledSeam = FollowSets.SeamOf(called, graph);
					var told       = ReferenceEquals(calledSeam, seam) ? following : following.Unseamed();

					return Determinism.NeverGivesBack(its, told.Taught, graph, calledSeam);
				}

				case Node.Sequence(var parts):
				{
					var after = following;

					for (var i = parts.Count - 1; i >= 0; i--)
					{
						if (!OneReading(parts[i], after))
							return false;

						after = FollowSets.Precedes(parts[i], after, graph, seam);
					}

					return true;
				}

				case Node.Choice { Selection: null } choice:
					return Apart(choice.Nodes, seam, graph) && choice.Nodes.All(option => OneReading(option, following));

				case Node.Capture(_, var captured): return OneReading(captured, following);
				case Node.Construct(var built, _):  return OneReading(built,    following);
				case Node.Marked(var kept, _):      return OneReading(kept,     following);
				case Node.Bind(_, var bound, _):    return OneReading(bound,    following);
				case Node.Atomic:                   return true;

				default:
					return Determinism.Of(node, following, graph, seam);
			}
		}
	}

	/// <summary>
	/// Whether nothing a rule reaches reads state that a reading again could find changed, or decides
	/// by anything but the characters: no guard, no recognizer of the host, no count, no recovery.
	/// </summary>
	static bool Plain(RuleSymbol rule, RecognitionGraph graph)
	{
		var seen    = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		pending.Push(rule);

		while (pending.Count > 0)
		{
			var one = pending.Pop();

			if (!seen.Add(one))
				continue;

			if (!graph.Bodies.TryGetValue(one, out var body))
				return false;

			foreach (var node in NodeWalk.Descendants(body))
			{
				switch (node)
				{
					case Node.Guard or Node.External or Node.Counted or Node.Reading:
						return false;

					case Node.Call(var called, var arguments):
						if (arguments.Count > 0 || graph.Externals.ContainsKey(called))
							return false;

						pending.Push(called);

						break;
				}
			}
		}

		return true;
	}

	/// <summary>
	/// What a tail or an alternative begins with past the seam where it leads with it, and as it
	/// is otherwise; null where that is not a known set of characters it must read.
	/// </summary>
	static FirstSets.First? Begins(Node node, RuleSymbol? seam, RecognitionGraph graph)
	{
		var read = seam is not null && Unwrapped(node) is Node.Sequence(var parts) && parts.Count > 1 &&
			parts[0] is Node.Call(var leading, _) && ReferenceEquals(leading, seam)
				? new Node.Sequence([.. parts.Skip(1)])
				: node;

		var first = FirstSets.Of(read, graph);

		if (first.Anything || first.Nothing || FirstSets.Nullable(read, graph) || FirstSets.LedByRecovery(read, graph))
			return null;

		// Past the seam, nothing the seam itself consumed may begin what is left: else the seam could
		// stop short inside it and the character that decides would be another.
		if (!ReferenceEquals(read, node) && Determinism.Contained(seam!, graph).Overlaps(first))
			return null;

		return first;
	}

	/// <summary>Whether a character past the seam tells every alternative from every other.</summary>
	static bool Apart(IReadOnlyList<Node> alternatives, RuleSymbol? seam, RecognitionGraph graph)
	{
		if (Determinism.Distinguishable(alternatives, graph))
			return true;

		var firsts = new List<FirstSets.First>(alternatives.Count);

		foreach (var alternative in alternatives)
		{
			if (Begins(alternative, seam, graph) is not { } first || firsts.Any(other => other.Overlaps(first)))
				return false;

			firsts.Add(first);
		}

		return alternatives.Count > 1;
	}

	/// <summary>A node past what only names, builds, marks or binds it.</summary>
	static Node Unwrapped(Node node)
	{
		while (true)
		{
			switch (node)
			{
				case Node.Capture(_, var captured): node = captured; continue;
				case Node.Construct(var built, _):  node = built;    continue;
				case Node.Marked(var kept, _):      node = kept;     continue;
				case Node.Bind(_, var bound, _):    node = bound;    continue;
				default:                            return node;
			}
		}
	}

	/// <summary>
	/// The calls in a body, of a proved climbing rule, that what follows them where they stand cannot
	/// begin a turn of: added to <paramref name="committed"/>. A call already inside braces is left.
	/// </summary>
	static void CommittedSites(
		Node node, FollowSets.Continuation after, RuleSymbol? seam, RecognitionGraph graph,
		IReadOnlyDictionary<RuleSymbol, Node.Repeat> proved, HashSet<Node> committed)
	{
		// Follows the body only, so it is as deep as the rule is written (DeepStack).
		if (DeepStack.Low)
		{
			DeepStack.Run(() =>
			{
				CommittedSites(node, after, seam, graph, proved, committed);

				return true;
			});

			return;
		}

		switch (node)
		{
			case Node.Call(var called, { Count: 0 }) when proved.TryGetValue(called, out var loop):
			{
				var calledSeam = FollowSets.SeamOf(called, graph);
				var told       = ReferenceEquals(calledSeam, seam) ? after : after.Unseamed();

				if (Determinism.NeverGivesBack(loop, told.Taught, graph, calledSeam))
					committed.Add(node);

				return;
			}

			case Node.Sequence(var parts):
			{
				var next = after;

				for (var i = parts.Count - 1; i >= 0; i--)
				{
					CommittedSites(parts[i], next, seam, graph, proved, committed);

					next = FollowSets.Precedes(parts[i], next, graph, seam);
				}

				return;
			}

			case Node.Choice(var alternatives):
				foreach (var alternative in alternatives)
					CommittedSites(alternative, after, seam, graph, proved, committed);

				return;

			case Node.Repeat(var body, _, var max):
				CommittedSites(
					body, max == 1 ? after : FollowSets.Precedes(body, after, graph, seam).Or(after), seam, graph, proved, committed);

				return;

			case Node.Counted(var body, _, var max):
				CommittedSites(
					body,
					max is CountBound.Items(1) ? after : FollowSets.Precedes(body, after, graph, seam).Or(after),
					seam, graph, proved, committed);

				return;

			case Node.Capture(_, var captured): CommittedSites(captured, after, seam, graph, proved, committed); return;
			case Node.Construct(var built, _):  CommittedSites(built,    after, seam, graph, proved, committed); return;
			case Node.Marked(var kept, _):      CommittedSites(kept,     after, seam, graph, proved, committed); return;
			case Node.Bind(_, var bound, _):    CommittedSites(bound,    after, seam, graph, proved, committed); return;

			case Node.Lookahead(_, var seen):
				CommittedSites(seen, FollowSets.Continuation.Sealed, seam, graph, proved, committed);

				return;
		}
	}

	/// <summary>
	/// A body with each call of <paramref name="calls"/> in braces — with the capture that names it,
	/// where one does, as <c>{ e: Expr }</c> is written.
	/// </summary>
	Node Committed(Node node, HashSet<Node> calls)
	{
		// Follows the body only, so it is as deep as the rule is written (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Committed(node, calls));

		var rebuilt = node switch
		{
			Node.Call when calls.Contains(node)                                  => new Node.Atomic(node),
			Node.Capture(_, var captured) when calls.Contains(captured)          => new Node.Atomic(node),
			Node.Call                                                            => node,
			Node.Atomic                                                          => node,
			Node.Sequence sequence => Each(sequence.Nodes, nodes => sequence with { Nodes = nodes }),
			Node.Choice choice     => Each(choice.Nodes, choice.Rebuild),
			Node.Capture capture   => One(capture.Body, body => capture with { Body = body }),
			Node.Construct built   => One(built.Body,   body => built with { Body = body }),
			Node.Marked marked     => One(marked.Body,  body => marked with { Body = body }),
			Node.Repeat repeat     => One(repeat.Body,  body => repeat with { Body = body }),
			Node.Counted counted   => One(counted.Body, body => counted with { Body = body }),
			Node.Lookahead look    => One(look.Body,    body => look with { Body = body }),
			Node.Bind bind         => One(bind.Body,    body => bind with { Body = body }),
			_                      => node,
		};

		// The braces are new and stand for nothing; a node rebuilt around them stands for the one it was.
		if (rebuilt is not Node.Atomic || node is Node.Atomic)
			Carry(node, rebuilt);

		return rebuilt;

		Node One(Node inner, Func<Node, Node> with)
		{
			var changed = Committed(inner, calls);

			return ReferenceEquals(changed, inner) ? node : with(changed);
		}

		Node Each(IReadOnlyList<Node> parts, Func<IReadOnlyList<Node>, Node> with)
		{
			var changed = parts.Select(part => Committed(part, calls)).ToList();

			return changed.Where((part, i) => !ReferenceEquals(part, parts[i])).Any() ? with(changed) : node;
		}
	}
}
