using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

sealed partial class GrammarNormalizer
{
	/// <summary>Whether <see cref="CommitClimbCalls"/> runs (<see cref="GramCompilerOptions.CommitClimbCalls"/>).</summary>
	bool _commitClimbs;

	/// <summary>What <see cref="RecognitionGraph.SealedClimbs"/> will say.</summary>
	readonly HashSet<RuleSymbol> _sealedClimbs = [];

	/// <summary>
	/// For one test only: <see cref="Committable"/> does not ask that a prefix read its operand at the
	/// highest power the rule reads one at, so that the test can show the parsers then disagree.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> PrefixPowersUnasked = new();

	/// <summary>
	/// For one test only: a sealed climb writes no way into any choice or repetition of its body, braces and looks
	/// included, so that the test can show the parsers then disagree.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> SealedUnderBraces = new();

	/// <summary>
	/// For one test only: every publication is taken to be followed by the end of the input, a <c>find</c>
	/// included, so that the test can show the parsers then disagree.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> PublicationsUnasked = new();

	/// <summary>
	/// For one test only: a word that may end its alternative is apart from a longer one it begins whatever their
	/// order, so that the test can show the parsers then disagree.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> ShorterFirstUnasked = new();

	/// <summary>
	/// For one test only: an alternative that begins with a call or a run is taken to read one character there, and
	/// what it reads after that is the rest of its word, as after a literal, so that the test can show the parsers
	/// then disagree.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> PseudoWordsAfter = new();

	/// <summary>
	/// For one test only: a shorter word is apart from a longer one it begins whatever the shorter one's alternative
	/// reads next, so that the test can show the parsers then disagree.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> AfterUnasked = new();

	/// <summary>
	/// For one test only: what a word's alternative reads next is asked past the seam that leads it, as if the seam
	/// read nothing, so that the test can show the parsers then disagree.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> InnerSeamUnasked = new();

	/// <summary>
	/// For one test only: two tails of a loop are settled by their order alone whatever their strengths, so that the
	/// test can show the parsers then disagree.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> StrengthsUnasked = new();

	/// <summary>
	/// For one test only: a shorter word that may end its alternative is apart from a longer one written before it
	/// whatever follows the choice, so that the test can show the parsers then disagree.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> FollowingUnasked = new();

	/// <summary>
	/// For one test only: a look that refuses a literal of several characters is taken to refuse its first character
	/// alone, so that the test can show the parsers then disagree.
	/// </summary>
	internal static readonly System.Threading.AsyncLocal<bool> FirstLookedCharacter = new();

	/// <summary>A literal's first character as a literal of its own, for <see cref="FirstLookedCharacter"/>; anything else as it is.</summary>
	static Node LeadingCharacter(Node node)
	{
		return Unwrapped(node) is Node.Literal { Text.Length: > 1 } literal ? literal with { Text = literal.Text[..1] } : node;
	}

	/// <summary>What <see cref="RecognitionGraph.SealedNodes"/> will say.</summary>
	readonly HashSet<Node> _sealedNodes = new(NodeIdentity.Instance);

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
	/// carries a ceiling of r or less, which takes only weaker ones: none of them takes it, no other
	/// tail can be read where it was, whatever its strength, since the tails are apart by their
	/// operators' words (<see cref="Apart(IReadOnlyList{Node}, RuleSymbol?, RecognitionGraph, FirstSets.First, IReadOnlyDictionary{Node, int}?)"/>),
	/// and the reading ends there. A prefix that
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
	/// Where every reading of a rule that qualifies, but its own operands', stands where no turn can
	/// begin — every call of it, in any body, and every publication of it — the rule itself is sealed
	/// (<see cref="RecognitionGraph.SealedClimbs"/>): its reader seals what it opened once it has
	/// answered, and writes no way into its own choices and loop, whose ways nothing would ever take.
	/// That reaches a rule published directly, which has no call to brace, and makes an accepted
	/// reading cheaper too. Otherwise its calls that qualify are braced, in rules that do not climb
	/// themselves: a call inside a climbing rule is read under the committed call of that rule, whose
	/// braces drop its ways as well. Over characters only, not in a grammar that recovers, and not in
	/// one with a <c>context</c> or a <c>state</c>, whose constructions a reading dropped would have run
	/// against it.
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

		// A rule every reading of which, outside its own operands, is followed by nothing that can begin its
		// turn — every call of it and every publication of it — gives nothing back to anyone: its reader seals
		// what its body opened once it has answered, as a rule marked `?` does over kinds, so that its loop,
		// its choices of operator and its operands are never asked again. A rule published directly has no
		// call to brace, and this is what it needs; its calls then need no braces either.
		foreach (var rule in Sealable(graph, follow, proved))
		{
			_sealedClimbs.Add(rule);
			Proved(_bodies[rule], _sealedNodes);
			proved.Remove(rule);
		}

		// A node is named in the set alone, not with the rule it stands in, so none of them may stand under braces
		// or a look of a sealed body too, where it needs its way: no pass shares a node so today.
		System.Diagnostics.Debug.Assert(
			SealedUnderBraces.Value || _sealedClimbs.All(rule => !Kept(_bodies[rule]).Any(_sealedNodes.Contains)),
			"A node the seal drops the way of also stands under braces or a look of a sealed body.");

		if (proved.Count == 0)
			return;

		var committed = new HashSet<Node>(NodeIdentity.Instance);

		foreach (var rule in _rules)
			if (!_climbing.ContainsKey(rule) && _bodies.TryGetValue(rule, out var body))
				Reads(
					body, follow[rule], FollowSets.SeamOf(rule, graph), graph, proved,
					(call, _, held) =>
					{
						if (held)
							committed.Add(call);
					});

		if (committed.Count == 0)
			return;

		foreach (var rule in _rules.ToList())
			if (!_climbing.ContainsKey(rule) && _bodies.TryGetValue(rule, out var body))
				_bodies[rule] = Committed(body, committed);
	}

	/// <summary>
	/// The proved rules every reading of which but those of their own operands is followed by nothing that
	/// can begin a turn of theirs: every call in every body (a call in braces is committed already), and
	/// every publication, with what follows it there as the follow sets say it.
	/// </summary>
	List<RuleSymbol> Sealable(
		RecognitionGraph graph, IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation> follow,
		IReadOnlyDictionary<RuleSymbol, Node.Repeat> proved)
	{
		var open     = new HashSet<RuleSymbol>(proved.Keys);
		var operands = proved.Keys.ToDictionary(static rule => rule, Operands);

		foreach (var rule in _rules)
			if (_bodies.TryGetValue(rule, out var body))
				Reads(
					body, follow[rule], FollowSets.SeamOf(rule, graph), graph, proved,
					(call, called, held) =>
					{
						if (!held && !operands[called].Contains(call))
							open.Remove(called);
					});

		foreach (var publication in graph.Publications)
		{
			if (!open.Contains(publication.Rule))
				continue;

			var seam = FollowSets.SeamOf(publication.Rule, graph);
			var loop = proved[publication.Rule];

			foreach (var after in Entered(publication, graph, seam))
				if (!Determinism.NeverGivesBack(loop, after.Taught, graph, seam))
				{
					open.Remove(publication.Rule);

					break;
				}
		}

		return [.. _rules.Where(open.Contains)];
	}

	/// <summary>
	/// What follows a publication's rule where the entry method reads it, as <c>FollowSets</c> says it: the
	/// end of the input for a parse, nothing that can fail for a yield's element, anything for the rest;
	/// the trivia after the rule before it where the rule has some; and, where the graph reads a parse from
	/// a position too, what follows it there.
	/// </summary>
	static IEnumerable<FollowSets.Continuation> Entered(Publication publication, RecognitionGraph graph, RuleSymbol? seam)
	{
		var after = publication.Kind switch
		{
			_ when PublicationsUnasked.Value => FollowSets.Continuation.End,
			PublishKind.Parse => FollowSets.Continuation.End,
			PublishKind.Yield => FollowSets.Continuation.Sealed,
			_                 => FollowSets.Continuation.All,
		};

		yield return graph.Trivia.TryGetValue(publication.Rule, out var around) && publication.Kind != PublishKind.Yield
			? FollowSets.Precedes(around, after, graph, seam)
			: after;

		if (graph.PositionalFollow && publication.Kind == PublishKind.Parse)
			yield return graph.PositionalSplit ? FollowSets.Continuation.Sealed : FollowSets.Continuation.All;
	}

	/// <summary>
	/// The choices and repetitions of a sealed climb's body that <see cref="Committable"/>'s walk proved to have one
	/// reading: every one in the body, but none inside braces or a look, which that walk took whole. A choice inside
	/// braces still needs its way to find the group's one reading (<c>{ ('x' &amp; 'y' | 'x') &amp; 'y' }</c>), and the
	/// group's own seal ends it. A choice is named by its first alternative, as the reader asks about it.
	/// </summary>
	static void Proved(Node node, HashSet<Node> proved)
	{
		// Follows the body only, so it is as deep as the rule is written (DeepStack).
		if (DeepStack.Low)
		{
			DeepStack.Run(() =>
			{
				Proved(node, proved);

				return true;
			});

			return;
		}

		if (node is Node.Atomic or Node.Lookahead && !SealedUnderBraces.Value)
			return;

		if (node is Node.Choice { Nodes.Count: > 0 } choice)
			proved.Add(choice.Nodes[0]);

		if (node is Node.Repeat)
			proved.Add(node);

		foreach (var child in node.Children)
			Proved(child, proved);
	}

	/// <summary>
	/// The choices, by first alternative, and the repetitions of a body that stand under braces or a look, which keep
	/// their ways (<see cref="Proved"/>).
	/// </summary>
	static IEnumerable<Node> Kept(Node body)
	{
		foreach (var held in NodeWalk.Descendants(body))
		{
			if (held is not (Node.Atomic or Node.Lookahead))
				continue;

			foreach (var node in NodeWalk.Descendants(held))
			{
				if (node is Node.Choice { Nodes.Count: > 0 } choice)
					yield return choice.Nodes[0];
				else if (node is Node.Repeat)
					yield return node;
			}
		}
	}

	/// <summary>The operands of a climbing rule: the calls of it each alternative that leaves a ceiling may read last.</summary>
	HashSet<Node> Operands(RuleSymbol rule)
	{
		var operands = new HashSet<Node>(NodeIdentity.Instance);

		foreach (var node in NodeWalk.Descendants(_bodies[rule]))
			if (_ceilings.ContainsKey(node))
				foreach (var call in LastReads(node, rule).Calls)
					operands.Add(call);

		return operands;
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
	/// power any operand is read at; and tails of different strengths are apart by their words past
	/// the seam, as far as that is known without what follows the loop.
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

		// Tails of two strengths are apart by their words past the seam, as far as that can be said without what
		// follows the loop: Committable asks every two tails again with it, and this only spares it the follow sets.
		var spelled = new List<(int Level, IReadOnlyList<Word> Words)>(levels.Count);
		var order   = 0;

		foreach (var tail in levels)
		{
			if (Spelled(tail.Key, order++, seam, graph) is not { } words)
				return false;

			foreach (var other in spelled)
				if (other.Level != tail.Value && !Apart(other.Words, words, following: null))
					return false;

			spelled.Add((tail.Value, words));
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
		var operands = Operands(rule);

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
		// cannot begin its turn, a choice whose alternatives are apart by their words past the seam,
		// or anything with one match where it stands.
		bool OneReading(Node node, FollowSets.Continuation following)
		{
			// Follows the body only, so it is as deep as the rule is written (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => OneReading(node, following));

			switch (node)
			{
				// Not proved through a block: its body is read under a frame of its own.
				case Node.Block:
					return false;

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
					return Apart(choice.Nodes, seam, graph, following.Plain, ReferenceEquals(choice, loop.Body) ? _climbing[rule] : null) &&
						choice.Nodes.All(option => OneReading(option, following));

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
					// And what reads by the block frames in force: read again, it may find others.
					case Node.Guard or Node.External or Node.Counted or Node.Reading or Node.LineStep or Node.Block or Node.BlockWidth:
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
		var read = Unseamed(node, seam);
		var first = FirstSets.Of(read, graph);

		if (first.Anything || first.Nothing || FirstSets.Nullable(read, graph) || FirstSets.LedByRecovery(read, graph))
			return null;

		// Past the seam, nothing the seam itself consumed may begin what is left: else the seam could
		// stop short inside it and the character that decides would be another.
		if (!ReferenceEquals(read, node) && Determinism.Contained(seam!, graph).Overlaps(first))
			return null;

		return first;
	}

	/// <summary>An alternative past the seam it leads with, where it leads with one; the alternative itself otherwise.</summary>
	static Node Unseamed(Node node, RuleSymbol? seam)
	{
		return seam is not null && Unwrapped(node) is Node.Sequence(var parts) && parts.Count > 1 &&
			parts[0] is Node.Call(var leading, _) && ReferenceEquals(leading, seam)
				? new Node.Sequence([.. parts.Skip(1)])
				: node;
	}

	/// <summary>
	/// Whether at most one alternative can be read at any place: one character tells every alternative from every
	/// other, or every two are apart by their words (<see cref="Spelled"/>), what follows the choice beginning with
	/// <paramref name="following"/>.
	/// </summary>
	/// <param name="strengths">The strength of each alternative, where they are the tails of a climb's loop.</param>
	static bool Apart(
		IReadOnlyList<Node> alternatives, RuleSymbol? seam, RecognitionGraph graph, FirstSets.First following,
		IReadOnlyDictionary<Node, int>? strengths = null)
	{
		if (Determinism.Distinguishable(alternatives, graph))
			return true;

		var spelled = new List<IReadOnlyList<Word>>(alternatives.Count);

		for (var i = 0; i < alternatives.Count; i++)
		{
			if (Spelled(alternatives[i], i, seam, graph) is not { } words)
				return false;

			if (strengths is not null)
			{
				if (!strengths.TryGetValue(alternatives[i], out var strength))
					return false;

				words = [.. words.Select(word => word with { Strength = strength })];
			}

			foreach (var other in spelled)
				if (!Apart(other, words, following))
					return false;

			spelled.Add(words);
		}

		return alternatives.Count > 1;
	}

	/// <summary>
	/// One way an alternative can begin: the operator text it must read first, a set of characters a place, and what
	/// the alternative itself may read right after it.
	/// </summary>
	/// <param name="Text">The characters, one set a place; never empty.</param>
	/// <param name="Order">Where the alternative stands in its choice.</param>
	/// <param name="Seamed">Whether the alternative was read past the seam it leads with.</param>
	/// <param name="After">
	/// What the rest of the alternative can begin with, or null where that is not known: a word that is only the first
	/// character of a call, a run or anything else that reads on, whose rest begins inside it.
	/// </param>
	/// <param name="Refused">The characters a look that refuses one character, standing first in the rest, keeps out.</param>
	/// <param name="Ends">Whether the rest may read nothing, so that what follows the choice may stand after the word.</param>
	sealed record Word(
		IReadOnlyList<FirstSets.First> Text, int Order, bool Seamed, FirstSets.First? After, FirstSets.First Refused, bool Ends)
	{
		/// <summary>The strength of the tail the word begins, where its choice is a climb's loop; null elsewhere.</summary>
		public int? Strength { get; init; }
	}

	/// <summary>
	/// The words an alternative must read first, past the seam it leads with (<see cref="Begins"/>'s conditions
	/// first); null where it begins with nothing known.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A word is the run of characters the alternative reads with nothing between them: literals, ignoring case
	/// as the matcher does, single characters, literals glued together, through a capture and through a choice of
	/// such (<c>op: ('+' | "||")</c> is two words). Before it, what reads nothing is stepped over, since it only
	/// narrows where the word can stand (the look behind a keyword). It ends at anything else, and what is left is
	/// the rest: <c>?!wordboundary &amp; seam &amp; operand</c> after a keyword.
	/// </para>
	/// <para>
	/// An alternative that begins with anything else — a call, a run — has one word of one place, the characters it
	/// begins with, and nothing is known of what follows that character: the call may read on.
	/// </para>
	/// </remarks>
	static IReadOnlyList<Word>? Spelled(Node alternative, int order, RuleSymbol? seam, RecognitionGraph graph)
	{
		if (Begins(alternative, seam, graph) is not { } first)
			return null;

		var read   = Unseamed(alternative, seam);
		var seamed = !ReferenceEquals(read, alternative);
		var words  = new List<Word>();
		var paths  = new List<(List<FirstSets.First> Text, List<Node> Past)>();

		if (!Paths([read], [], paths, graph))
			return [new Word([first], order, seamed, null, FirstSets.First.None, false)];

		foreach (var (text, rest) in paths)
		{
			if (text.Count > 0)
			{
				words.Add(Spelling(text, rest));

				continue;
			}

			// Under a test's mutation only: read one character deep as if past it the call read no more.
			if (PseudoWordsAfter.Value && rest.Count > 0)
			{
				words.Add(Spelling([first], rest.GetRange(1, rest.Count - 1)));

				continue;
			}

			// What begins with a call or a run is a word of one place, and the call may read on past it.
			words.Add(new Word([first], order, seamed, null, FirstSets.First.None, false));
		}

		return words;

		Word Spelling(List<FirstSets.First> text, List<Node> rest)
		{
			// A look that refuses one character, first in the rest, keeps that character from standing after the
			// word: `?!wordboundary` behind a keyword, `?!'|'` behind `'|'`.
			var refused = FirstSets.First.None;
			var at      = 0;

			for (; at < rest.Count; at++)
			{
				var part = Unwrapped(rest[at]);

				if (part is Node.Glue or Node.Empty || InnerSeamUnasked.Value && part is Node.Call(var called, _) && ReferenceEquals(called, seam))
					continue;

				if (part is not Node.Lookahead(false, var seen))
					break;

				var one = OneCharacter(seen, graph, []) ?? (FirstLookedCharacter.Value ? OneCharacter(LeadingCharacter(seen), graph, []) : null);

				if (one is null)
					break;

				refused = refused.Or(one);
			}

			if (at == rest.Count)
				return new Word(text, order, seamed, FirstSets.First.None, refused, Ends: true);

			var after  = at == rest.Count - 1 ? rest[at] : new Node.Sequence(rest.GetRange(at, rest.Count - at));
			var begins = FirstSets.Of(after, graph);
			var ends   = FirstSets.Nullable(after, graph);

			// What reads on from there is not known, or knows nothing it must read.
			if (begins.Anything || begins.Nothing && !ends || FirstSets.LedByRecovery(after, graph))
				return new Word(text, order, seamed, null, refused, ends);

			return new Word(text, order, seamed, begins, refused, ends);
		}
	}

	/// <summary>The most ways through the choices of one alternative its words are worked out for.</summary>
	const int MostPaths = 64;

	/// <summary>
	/// Every way through <paramref name="pending"/> to the end of its first word: the word, and what is left after it.
	/// False where there are more than <see cref="MostPaths"/>.
	/// </summary>
	static bool Paths(
		List<Node> pending, List<FirstSets.First> text, List<(List<FirstSets.First> Text, List<Node> Past)> paths,
		RecognitionGraph graph)
	{
		for (var at = 0; at < pending.Count;)
		{
			switch (Unwrapped(pending[at]))
			{
				case Node.Sequence(var parts):
					pending = [.. pending.Take(at), .. parts, .. pending.Skip(at + 1)];

					continue;

				case Node.Glue or Node.Empty or Node.Literal { Text.Length: 0 }:
					at++;

					continue;

				// What reads nothing before the word only narrows where it stands.
				case Node.Behind or Node.Lookahead when text.Count == 0:
					at++;

					continue;

				case Node.Literal literal:
					foreach (var character in literal.Text)
						text.Add(literal.IgnoreCase ? FirstSets.Folded(character) : FirstSets.First.Chars([new CharRange(character, character)]));

					at++;

					continue;

				case Node.Element element when FirstSets.OfElement(element) is { Anything: false, Nothing: false } one:
					text.Add(one);
					at++;

					continue;

				case Node.Choice { Selection: null, Nodes.Count: > 0 } choice:
					foreach (var alternative in choice.Nodes)
						if (!Paths([alternative, .. pending.Skip(at + 1)], [.. text], paths, graph))
							return false;

					return true;
			}

			paths.Add((text, pending.GetRange(at, pending.Count - at)));

			return paths.Count <= MostPaths;
		}

		paths.Add((text, []));

		return paths.Count <= MostPaths;
	}

	/// <summary>
	/// The characters a node reads as one character, or null: a single character, a literal of one, or a call of a rule
	/// that is one, through any chain of calls (<c>wordboundary</c> is a rule).
	/// </summary>
	static FirstSets.First? OneCharacter(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => OneCharacter(node, graph, seen));

		return Unwrapped(node) switch
		{
			Node.Element element                    => FirstSets.OfElement(element) is { Anything: false } one ? one : null,
			Node.Literal { Text.Length: 1 } literal => literal.IgnoreCase
				? FirstSets.Folded(literal.Text[0])
				: FirstSets.First.Chars([new CharRange(literal.Text[0], literal.Text[0])]),
			Node.Call(var called, { Count: 0 }) when seen.Add(called) && graph.Bodies.TryGetValue(called, out var body)
			                                        => OneCharacter(body, graph, seen),
			_                                       => null,
		};
	}

	/// <summary>
	/// Whether no two words of two alternatives can both be read at one place, what follows their choice beginning with
	/// <paramref name="following"/> — or, where that is null, as far as can be said without it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Two words that differ at a place cannot both be read there. Where one begins the other, the shorter one is
	/// read only if what its alternative reads next can begin with the character the longer one goes on with, and
	/// where the rest of it must read something, that is all: <c>-</c> and <c>-&gt;</c> before an operand that cannot
	/// begin with <c>&gt;</c>, <c>Or</c> and <c>OrElse</c> where the look behind <c>Or</c> refuses the <c>E</c>.
	/// </para>
	/// <para>
	/// Where the rest of the shorter one may read nothing, what follows the choice can stand after it, and it decides
	/// nothing either: a way back into the choice is taken exactly because what followed failed. Then only the order
	/// <see cref="Plan.WriteProofs.PrefixSettled"/> settles is settled: the longer word written first, so that the
	/// shorter one is tried only after the longer one failed, and what follows cannot begin with the character the
	/// longer one goes on with. Without what follows (<see cref="Shaped"/>) such a pair is left to be decided where
	/// it is known.
	/// </para>
	/// <para>
	/// Between two tails of a climb's loop the longer one must also be no weaker. A ceiling takes the tails of its
	/// strength or stronger, so one that lets the shorter be read and not the longer leaves the longer untried where
	/// the shorter held inside an operand; that reading gives the shorter back, and a loop further out reads the
	/// longer at the same place: <c>a!=b!=c;</c> with a postfix <c>!</c> stronger than <c>!=</c>, read as
	/// <c>(a != b) != c</c> only by coming back.
	/// </para>
	/// <para>
	/// A word of one place whose rest is not known says nothing past that place.
	/// </para>
	/// </remarks>
	static bool Apart(IReadOnlyList<Word> ones, IReadOnlyList<Word> others, FirstSets.First? following)
	{
		foreach (var one in ones)
			foreach (var other in others)
				if (!Apart(one, other, following))
					return false;

		return true;
	}

	static bool Apart(Word one, Word other, FirstSets.First? following)
	{
		// Read past different seams the places do not line up past the first.
		var common = one.Seamed == other.Seamed ? Math.Min(one.Text.Count, other.Text.Count) : 1;

		for (var at = 0; at < common; at++)
			if (!one.Text[at].Overlaps(other.Text[at]))
				return true;

		if (one.Seamed != other.Seamed || one.Text.Count == other.Text.Count)
			return false;

		var (shorter, longer) = one.Text.Count < other.Text.Count ? (one, other) : (other, one);

		if (AfterUnasked.Value)
			return true;

		if (shorter.After is not { } after)
			return false;

		var next = Without(longer.Text[shorter.Text.Count], shorter.Refused);

		if (next.Overlaps(after))
			return false;

		if (!shorter.Ends || following is null)
			return true;

		// Between the tails of a loop, a ceiling that lets the shorter one be read must let the longer one be read
		// too, or it was never tried where the shorter one held.
		var tried = longer.Strength is not { } stronger || shorter.Strength is { } weaker && stronger >= weaker || StrengthsUnasked.Value;

		var unfollowed = following.IsKnown && !next.Overlaps(following) || FollowingUnasked.Value;

		return (longer.Order < shorter.Order || ShorterFirstUnasked.Value) && tried && unfollowed;
	}

	/// <summary>The characters of <paramref name="set"/> outside <paramref name="refused"/>, a known set.</summary>
	static FirstSets.First Without(FirstSets.First set, FirstSets.First refused)
	{
		if (refused.Nothing || refused.Ranges.Count == 0)
			return set;

		var left = new List<CharRange>();

		foreach (var range in set.Ranges)
		{
			var from = (int)range.From;

			foreach (var cut in refused.Ranges)
			{
				if (cut.To < from || cut.From > range.To)
					continue;

				if (cut.From > from)
					left.Add(new CharRange((char)from, (char)(cut.From - 1)));

				from = cut.To + 1;
			}

			if (from <= range.To)
				left.Add(new CharRange((char)from, range.To));
		}

		return FirstSets.First.Chars(left);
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
	/// Every call in a body of a proved climbing rule, with whether what follows it where it stands cannot
	/// begin a turn of that rule: handed to <paramref name="read"/>. A call inside braces is committed
	/// already and is not handed on; a call with arguments is handed on as one that can.
	/// </summary>
	/// <remarks>
	/// A rule passed as an argument is not walked into here: what the parameterized rule does with it is read
	/// where that rule is specialized, which every such rule is before this pass runs, so its body is one more
	/// body this walk visits. A pass that kept a recognizer passed as an argument until after this one would
	/// hide a reader from it, and widen the seal.
	/// </remarks>
	static void Reads(
		Node node, FollowSets.Continuation after, RuleSymbol? seam, RecognitionGraph graph,
		IReadOnlyDictionary<RuleSymbol, Node.Repeat> proved, Action<Node, RuleSymbol, bool> read)
	{
		// Follows the body only, so it is as deep as the rule is written (DeepStack).
		if (DeepStack.Low)
		{
			DeepStack.Run(() =>
			{
				Reads(node, after, seam, graph, proved, read);

				return true;
			});

			return;
		}

		switch (node)
		{
			case Node.Call(var called, var arguments) when proved.TryGetValue(called, out var loop):
			{
				var calledSeam = FollowSets.SeamOf(called, graph);
				var told       = ReferenceEquals(calledSeam, seam) ? after : after.Unseamed();

				read(node, called, arguments.Count == 0 && Determinism.NeverGivesBack(loop, told.Taught, graph, calledSeam));

				return;
			}

			case Node.Sequence(var parts):
			{
				var next = after;

				for (var i = parts.Count - 1; i >= 0; i--)
				{
					Reads(parts[i], next, seam, graph, proved, read);

					next = FollowSets.Precedes(parts[i], next, graph, seam);
				}

				return;
			}

			case Node.Choice(var alternatives):
				foreach (var alternative in alternatives)
					Reads(alternative, after, seam, graph, proved, read);

				return;

			case Node.Repeat(var body, _, var max):
				Reads(body, max == 1 ? after : FollowSets.Precedes(body, after, graph, seam).Or(after), seam, graph, proved, read);

				return;

			case Node.Counted(var body, _, var max):
				Reads(
					body,
					max is CountBound.Items(1) ? after : FollowSets.Precedes(body, after, graph, seam).Or(after),
					seam, graph, proved, read);

				return;

			case Node.Capture(_, var captured): Reads(captured, after, seam, graph, proved, read); return;
			case Node.Construct(var built, _):  Reads(built,    after, seam, graph, proved, read); return;
			case Node.Marked(var kept, _):      Reads(kept,     after, seam, graph, proved, read); return;
			case Node.Bind(_, var bound, _):    Reads(bound,    after, seam, graph, proved, read); return;

			case Node.Lookahead(_, var seen):
				Reads(seen, FollowSets.Continuation.Sealed, seam, graph, proved, read);

				return;

			// Not proved through a block, as Committable is not: whatever stands after a call in its opener or its body
			// is taken to begin a turn, so no call there is braced and no rule called there is sealed.
			case Node.Block block:
				Reads(block.Opener, FollowSets.Continuation.All, seam, graph, proved, read);
				Reads(block.Body,   FollowSets.Continuation.All, seam, graph, proved, read);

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
