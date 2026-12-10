using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// Whether a construct has at most one match where it stands.
/// </summary>
/// <remarks>
/// <para>
/// One length, not a choice of them. Alternatives settle it when one character tells them
/// apart; a repetition settles it exactly when it is possessive, since where a repetition
/// stops is otherwise the very choice this asks about; a literal, an element and an
/// external recognizer settle it by being what they are.
/// </para>
/// <para>
/// It reads the graph and nothing else, which is why it is here rather than beside the
/// compilation that used to hold it. Two things want it and only one of them is a
/// rendering: the emitter, to know whether a repetition needs a way back written down,
/// and the normalizer, to know whether folding a shared prefix out of a choice can be
/// seen from the outside \u2014 where the prefix has one reading it cannot, and where it has
/// several it can.
/// </para>
/// <para>
/// It has to be told what follows. Possessiveness is a fact about a repetition in a place
/// and not about a repetition, and the same is true of everything built out of one.
/// </para>
/// </remarks>
static class Determinism
{
	/// <summary>Whether this node has at most one match, given what follows it.</summary>
	public static bool Of(
		Node node, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol? seam)
	{
		return Of(node, [], following, graph, seam);
	}

	/// <summary>
	/// Whether a repetition can be run to its end and never asked to give any of it back.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A repetition normally leaves one resume point per turn, because a later failure may
	/// mean it went one turn too far. Two facts together say it never did.
	/// </para>
	/// <para>
	/// The first is that what follows cannot begin with what the body begins with. Every
	/// place the repetition could stop short is a place a turn began, so the character there
	/// is one the body starts with; the continuation would have to start with that same
	/// character and, by disjointness, cannot. The second is that the body matches in one way
	/// only. Without it the first is not enough: a body that can match two lengths can end
	/// the repetition somewhere no turn ever began, and nothing has been said about the
	/// character there. <c>("ab" | "a")*</c> against <c>aab</c> is that case, and it is why
	/// the length has to be settled before the first sets are allowed to decide anything.
	/// </para>
	/// <para>
	/// Both are asked of what is known here. An unknown first set is "anything", which
	/// overlaps; an unknown continuation is nothing, which proves nothing; either answers no,
	/// and the general machinery stays.
	/// </para>
	/// </remarks>
	public static bool Possessive(
		Node body, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol? seam)
	{
		var cache = graph.Continuations;
		if (cache is null)
			return Possessive(body, [], following, graph, seam);
		var key = cache.Of(body, following, seam);
		if (!cache.Possessive.TryGetValue(key, out var result))
			cache.Possessive[key] = result = Possessive(body, [], following, graph, seam);
		return result;
	}

	/// <summary>
	/// Whether a repetition need never hand a completed turn back.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Weaker than <see cref="Possessive"/>, deliberately. That one licenses compiling a
	/// repetition as a plain loop with nothing recorded, so the body must match one way
	/// only. This licenses removing just the repetition's own ways back — everything the
	/// body records stays recorded — and for that the first sets suffice: an exit at a
	/// completed turn's start would have the continuation begin where the turn began,
	/// on a character the turn's first element read, and disjointness says it cannot.
	/// </para>
	/// <para>
	/// A body that leads with the seam is compared past it. Both the turn and the
	/// continuation begin by reading the same trivia, so the characters that decide are
	/// the ones after it — <see cref="FollowSets.Continuation.AfterSeam"/>'s half. Two
	/// more things must then hold: the continuation must not be able to start <em>inside</em>
	/// what the seam consumed, which <see cref="Contained"/> bounds, and the rest of the
	/// turn must consume — a turn that is all trivia decides nothing.
	/// </para>
	/// <para>
	/// Where the plain sets overlap only on a word literal's characters, what stands before the
	/// place decides (<see cref="BehindRefuses"/>).
	/// </para>
	/// <para>
	/// And where what follows begins with what a turn begins with only because the repetition
	/// follows itself, in another reading of its rule, a turn given back is one that reading
	/// could only group the other way (<see cref="Regrouping"/>). That answer is about the
	/// repetition, not about <paramref name="following"/>: it holds for what follows it in the
	/// whole grammar and for any part of that, which is all any caller asks about. A caller that
	/// asked about something wider — anything at all, after a positional end — would be told yes
	/// wrongly.
	/// </para>
	/// </remarks>
	public static bool NeverGivesBack(
		Node.Repeat repeat, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol? seam)
	{
		var cache = graph.Continuations;
		if (cache is null)
			return ComputeNeverGivesBack(repeat, following, graph, seam);
		var key = cache.Of(repeat, following, seam);
		if (!cache.NeverGivesBack.TryGetValue(key, out var result))
			cache.NeverGivesBack[key] = result = ComputeNeverGivesBack(repeat, following, graph, seam);
		return result;
	}

	static bool ComputeNeverGivesBack(
		Node.Repeat repeat, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol? seam)
	{
		if (GivesNothingBack(repeat, following, graph, seam))
			return true;

		// Regrouping answers for the repetition wherever this graph has it, and does not read `following`. A caller that
		// means "unknown" by anything (Machine.Analysis does, for a seam's follow) must not be told yes by it.
		Debug.Assert(
			following != FollowSets.Continuation.All || !Regrouping.Settles(repeat, graph),
			"NeverGivesBack asked against an unknown continuation of a repetition Regrouping settles.");

		return Regrouping.Settles(repeat, graph);
	}

	/// <summary>
	/// <see cref="NeverGivesBack"/> asked of what follows as it is handed over and of nothing else: the proof by
	/// what a turn and what follows it begin with, which <see cref="Regrouping"/> asks against what follows a
	/// repetition other than itself.
	/// </summary>
	internal static bool GivesNothingBack(
		Node.Repeat repeat, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol? seam)
	{
		var body = repeat.Body;

		// The seam's own run, compared with what follows past the next seam: a shorter reading
		// handed to a seam after it ends where the longest would, so only what begins inside
		// the run without being a seam could want one — unless something between two seams can
		// tell the splits apart (SeamSplits).
		if (SeamRun(repeat, graph) is { } own &&
			!Contained(own, graph).Overlaps(following.AfterSeam) &&
			!SeamSplits.Matter(graph))
			return true;

		// A turn that may begin with a repetition that recovers may begin on any character, the
		// one the continuation begins with too.
		if (FirstSets.Nullable(body, graph) || FirstSets.LedByRecovery(body, graph))
			return false;

		// A fold's step is its construction around the sequence: what is read is the same.
		var read = Unbuilt(body);

		// Read until the separator, which is what a scanner mostly is: `(?!Sep & any)+`
		// before `Sep`, and the same shape in a CSV field, a quoted string and FIX's value.
		// A turn begins only where the look refused, so `Sep` cannot match there — however
		// much their first sets overlap, and `' '* & '|' & ' '*` overlaps a turn on the
		// space honestly. Characters cannot see it; the continuation's lead can, being the
		// node every way in begins with rather than the characters it begins with.
		//
		// Two things make it a proof rather than a likeness. The turn must consume, which
		// the nullable test above has already settled: the start of a completed turn has
		// input behind it, so the end of the text is not one of the ways in and a lead of
		// "that rule, or the end" is as good as the rule alone. And the lead is unknown
		// wherever a continuation may read nothing (FollowSets.LeadOf), so nothing here
		// rests on following an empty continuation to whatever stands behind it.
		if (Leading(read) is Node.Lookahead(false, var refused) && following.Lead.Refuses(refused))
			return true;

		// The same, where what follows first reads optional padding: SettlesPaddedRun.
		if (Leading(read) is Node.Lookahead(false, var delimiter) && PaddedLeadRefuses(delimiter, following.Lead, graph))
			return true;

		if (seam is not null &&
			read is Node.Sequence(var parts) && parts.Count > 1 &&
			parts[0] is Node.Call(var called, _) && ReferenceEquals(called, seam))
		{
			var contained = Contained(seam, graph);
			var rest      = parts.Count == 2 ? parts[1] : new Node.Sequence([.. parts.Skip(1)]);
			var decides   = FirstSets.Of(rest, graph);

			return !FirstSets.Nullable(rest, graph) &&
				!decides.Overlaps(following.AfterSeam) &&
				!following.AfterSeam.Overlaps(contained);
		}

		// A turn that is a choice whose every alternative leads with the seam — an operator
		// loop, and what left recursion is rewritten into — is compared past it the same way.
		if (seam is not null && read is Node.Choice(var alternatives) && Rests(alternatives, seam) is { } rests)
		{
			var contained = Contained(seam, graph);
			var decides   = rests.Aggregate(FirstSets.First.None, (set, rest) => set.Or(FirstSets.Of(rest, graph)));

			return !rests.Exists(rest => FirstSets.Nullable(rest, graph)) &&
				!decides.Overlaps(following.AfterSeam) &&
				!following.AfterSeam.Overlaps(contained);
		}

		var first = FirstSets.Of(body, graph);

		return !first.Overlaps(following.Plain) || BehindRefuses(repeat, first, following, graph);
	}

	/// <summary>
	/// Whether every place a repetition could stop short of its longest reading has a character
	/// before it that refuses the ways into what follows on which the turn's first characters could
	/// begin it: <c>Word &amp; WordOrDigit*</c> before <c>("on" &amp; "fail" &amp; String)? &amp; '='</c>
	/// under <c>wordboundary = WordOrDigit</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A completed turn's start is a place where the turn's own first characters stand, and the
	/// character before it ended the turn before or, at the repetition's first turn, whatever ended
	/// before the repetition. The continuation can begin there only with what it begins with behind
	/// such a character (<see cref="FollowSets.Continuation.BeginsBehind"/>): where every character
	/// that can end a turn, and every one that can stand before a repetition that may take none, is
	/// one a look behind refuses, and what is left of the continuation then cannot begin with what a
	/// turn begins with, no give-back can be what it needed.
	/// </para>
	/// <para>
	/// Without it the run before a keyword gave back one character at a time to a continuation that
	/// refused every one of them, and the rule around it was read again for each: the grammar of
	/// grammars took the square of a rule name's length to refuse <c>A = aaa… !</c>.
	/// </para>
	/// </remarks>
	static bool BehindRefuses(Node.Repeat repeat, FirstSets.First first, FollowSets.Continuation following, RecognitionGraph graph)
	{
		if (!graph.NarrowsBehind || graph.OverKinds || graph.Recoveries.ContainsKey(repeat) ||
			following.Behind is not { } behind || following.BeginsBehind is not { } begins || first.Overlaps(begins))
			return false;

		if (Last(repeat.Body, graph, []) is not { } ends || !behind.Covers(ends))
			return false;

		return repeat.Min > 0 || Before(repeat, graph) is { } before && behind.Covers(before);
	}

	/// <summary>
	/// What can stand right before a repetition wherever the bodies hold it: what the part before it in
	/// its sequence can end with; null where it is not known — the first part, a part that may read
	/// nothing before it, or a repetition held anywhere but in a sequence.
	/// </summary>
	static FirstSets.First? Before(Node.Repeat repeat, RecognitionGraph graph)
	{
		var known = graph.BeforeRepeat ??= Preceded(graph);

		return known.TryGetValue(repeat, out var before) ? before : null;
	}

	static Dictionary<Node, FirstSets.First?> Preceded(RecognitionGraph graph)
	{
		var before = new Dictionary<Node, FirstSets.First?>(NodeIdentity.Instance);
		var held   = new Dictionary<Node, int>(NodeIdentity.Instance);
		var parted = new Dictionary<Node, int>(NodeIdentity.Instance);

		foreach (var body in graph.Bodies.Values)
		{
			foreach (var node in NodeWalk.Descendants(body))
			{
				if (node is Node.Repeat)
					held[node] = held.TryGetValue(node, out var count) ? count + 1 : 1;

				if (node is not Node.Sequence(var parts))
					continue;

				for (var i = 0; i < parts.Count; i++)
				{
					if (Wrapped(parts[i]) is not Node.Repeat part)
						continue;

					parted[part] = parted.TryGetValue(part, out var count) ? count + 1 : 1;

					var ends = i > 0 && !FirstSets.Nullable(parts[i - 1], graph) ? Last(parts[i - 1], graph, []) : null;

					if (ends is null)
						before[part] = null;
					else if (!before.TryGetValue(part, out var earlier))
						before[part] = ends;
					else if (earlier is not null)
						before[part] = earlier.Or(ends);
				}
			}
		}

		// A repetition held somewhere else as well has something there before it that nothing above saw.
		foreach (var pair in held)
			if (!parted.TryGetValue(pair.Key, out var inParts) || inParts != pair.Value)
				before[pair.Key] = null;

		return before;
	}

	/// <summary>A part of a sequence, past what only names or builds it.</summary>
	static Node Wrapped(Node node)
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

	/// <summary>
	/// Every character a reading of a node can end with, where the node must read one; null where
	/// that is not known or the node may read nothing.
	/// </summary>
	static FirstSets.First? Last(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Last(node, graph, seen));

		// A turn that recovers ends wherever its recovery stopped: on its synchronization, or at the
		// end of the input, neither of which its body's last characters say.
		if (graph.Recoveries.ContainsKey(node))
			return null;

		switch (node)
		{
			case Node.Element element:
			{
				var set = FirstSets.OfElement(element);

				return set.IsKnown ? set : null;
			}

			case Node.Literal { Text.Length: > 0 } literal:
				return FirstSets.Of(new Node.Literal(literal.Text.Substring(literal.Text.Length - 1)) { IgnoreCase = literal.IgnoreCase }, graph);

			case Node.Call(var rule, { Count: 0 }):
			{
				if (!seen.Add(rule) || !graph.Bodies.TryGetValue(rule, out var body))
					return null;

				var ends = Last(body, graph, seen);

				seen.Remove(rule);

				return ends;
			}

			case Node.Sequence(var parts):
			{
				// The last part that reads, past those that only look; one that may read nothing
				// leaves the end to the parts before it, which is not followed here.
				for (var i = parts.Count - 1; i >= 0; i--)
				{
					if (parts[i] is Node.Empty or Node.Guard or Node.Lookahead or Node.Behind or Node.Glue or Node.Reading)
						continue;

					return FirstSets.Nullable(parts[i], graph) ? null : Last(parts[i], graph, seen);
				}

				return null;
			}

			case Node.Choice { Selection: null } choice:
			{
				var ends = FirstSets.First.None;

				foreach (var alternative in choice.Nodes)
				{
					if (Last(alternative, graph, seen) is not { } one)
						return null;

					ends = ends.Or(one);
				}

				return ends.IsKnown ? ends : null;
			}

			case Node.Repeat(var body, > 0, _):    return Last(body, graph, seen);
			case Node.Capture(_, var captured):    return Last(captured, graph, seen);
			case Node.Construct(var built, _):     return Last(built, graph, seen);
			case Node.Atomic(var kept):            return Last(kept, graph, seen);
			case Node.Marked(var kept, _):         return Last(kept, graph, seen);
			case Node.Bind(_, var bound, _):       return Last(bound, graph, seen);

			default:
				return null;
		}
	}

	/// <summary>
	/// Whether a run up to a padded delimiter need never hand a turn back to a continuation that
	/// reads optional padding first: <c>(?!D &amp; any)+ &amp; ' '* &amp; ('|' &amp; ' '* | eof)</c>
	/// with <c>D = ' '* &amp; '|' &amp; ' '*</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The delimiter is <c>P* &amp; S &amp; Q*</c>, <c>P</c> and <c>S</c> single character classes
	/// with nothing in common. The continuation reads optional padding of classes inside
	/// <c>P</c>, nothing else that could refuse on the way, and then consumes with a node every
	/// way into which begins with a character of <c>S</c>, or with the delimiter itself, or is at
	/// the end of the input (<see cref="FollowSets.Lead.Padding"/>). Say the run gave back to
	/// the start of a completed turn, <c>x</c>. That turn began because <c>D</c> did not match
	/// there. Had the continuation matched at <c>x</c>, it would have read characters of
	/// <c>P</c> up to one of <c>S</c> — and then <c>D</c>, whose <c>P*</c> stops at the same
	/// character because <c>S</c> is not in <c>P</c>, matches at <c>x</c>. So it cannot, and
	/// every such give-back fails.
	/// </para>
	/// <para>
	/// Unless it met the end of the input after the padding. Then every character from
	/// <c>x</c> to the end is padding, the run's longest reading took them all, and the
	/// continuation matches after it too, each padding reading none: both stand at the end with
	/// the same continuation, and only how the padding was split between the run and what follows
	/// differs. Something there can answer by the split only if it is handed it: a guard or a
	/// selector, a captured look, a recognizer the host writes. Where any stands in the grammar,
	/// the end is not admitted.
	/// </para>
	/// <para>
	/// A turn that gives back only to fail was the reader's cube and the engine's square: every
	/// give-back into a run of spaces had the padding read again. Settled, each reads it once
	/// (Machine.CompilePaddedScan, and the reader's EmitScan).
	/// </para>
	/// </remarks>
	public static bool SettlesPaddedRun(Node.Repeat repeat, FollowSets.Continuation following, RecognitionGraph graph)
	{
		return !FirstSets.Nullable(repeat.Body, graph) &&
			Leading(Unbuilt(repeat.Body)) is Node.Lookahead(false, var delimiter) &&
			PaddedLeadRefuses(delimiter, following.Lead, graph);
	}

	static bool PaddedLeadRefuses(Node delimiter, FollowSets.Lead lead, RecognitionGraph graph)
	{
		if (lead.IsUnknown || lead.IsNothing || lead.Padding is null || lead.Still ||
			PaddedDelimiter(delimiter, graph) is not { } found)
			return false;

		var (padding, stop, named) = found;

		if (!padding.Covers(lead.PaddingSet))
			return false;

		if (lead.Ends && Observed(graph))
			return false;

		// Every character the literal can begin with, as its matcher folds case (FirstSets): 's'i
		// begins with U+017F as well as 's' and 'S'.
		if (lead.Literal is { Length: > 0 } literal)
			return stop.Covers(FirstSets.Of(new Node.Literal(literal.Substring(0, 1)) { IgnoreCase = lead.IgnoreCase }, graph));

		if (lead.Rule is { } rule)
		{
			if (ReferenceEquals(rule, named))
				return true;

			var first = FirstSets.Of(new Node.Call(rule, []), graph);

			return graph.Bodies.TryGetValue(rule, out var body) && first.IsKnown && !first.Ends &&
				stop.Covers(first) && !LeadsStill(body, graph, []);
		}

		// Padding and then the end of the input, and nothing else.
		return lead.Ends;
	}

	/// <summary>
	/// <c>P* &amp; S</c> or <c>P* &amp; S &amp; Q*</c>, each a single character class, <c>P</c> and
	/// <c>S</c> apart: the padding, the stop, and the rule where the delimiter is named.
	/// </summary>
	static (FirstSets.First Padding, FirstSets.First Stop, RuleSymbol? Rule)? PaddedDelimiter(Node delimiter, RecognitionGraph graph)
	{
		var named = delimiter is Node.Call(var rule, { Count: 0 }) ? rule : null;

		if (Named(delimiter, graph) is not Node.Sequence(var parts) || parts.Count is < 2 or > 3 ||
			Named(parts[0], graph) is not Node.Repeat(var repeated, 0, null) ||
			FollowSets.PaddingOf(repeated, graph) is not { } padding ||
			FollowSets.PaddingOf(parts[1], graph) is not { } stop ||
			padding.Overlaps(stop))
			return null;

		if (parts.Count == 3 &&
			(Named(parts[2], graph) is not Node.Repeat(var suffix, 0, null) || FollowSets.PaddingOf(suffix, graph) is null))
			return null;

		return (padding, stop, named);
	}

	/// <summary>A node, or the body of the rule it names where it names one with nothing else.</summary>
	static Node Named(Node node, RecognitionGraph graph)
	{
		var seen = new HashSet<RuleSymbol>();

		while (node is Node.Call(var rule, { Count: 0 }) && seen.Add(rule) && graph.Bodies.TryGetValue(rule, out var body))
			node = body;

		return node;
	}

	/// <summary>Whether a node may begin with something that consumes nothing but can refuse.</summary>
	static bool LeadsStill(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => LeadsStill(node, graph, seen));

		switch (node)
		{
			case Node.Guard or Node.Lookahead or Node.Behind or Node.Glue or Node.Reading:
				return true;

			case Node.Choice choice:
				return choice.Selection is not null || choice.Nodes.Any(one => LeadsStill(one, graph, seen));

			case Node.Sequence(var parts):
				foreach (var part in parts)
					if (part is not Node.Empty)
						return LeadsStill(part, graph, seen);

				return false;

			case Node.Capture(_, var held):    return LeadsStill(held, graph, seen);
			case Node.Construct(var built, _): return LeadsStill(built, graph, seen);
			case Node.Atomic(var kept):        return LeadsStill(kept, graph, seen);
			case Node.Marked(var kept, _):     return LeadsStill(kept, graph, seen);
			case Node.Repeat(var body, _, _):  return LeadsStill(body, graph, seen);
			case Node.Bind(_, var bound, _):   return LeadsStill(bound, graph, seen);
			case Node.Counted(var body, _, _): return LeadsStill(body, graph, seen);

			case Node.Call(var rule, _):
				return seen.Add(rule) && graph.Bodies.TryGetValue(rule, out var called) && LeadsStill(called, graph, seen);

			default:
				return false;
		}
	}

	/// <summary>
	/// Whether anything in the grammar can answer by where a run of padding was split rather than
	/// by what was read: a guard or a selector, a look whose reading is captured, a recognizer
	/// the host writes. Asked of the whole grammar, which holds every publication's rules.
	/// </summary>
	static bool Observed(RecognitionGraph graph)
	{
		return (bool)_observed.GetValue(graph, static one =>
		{
			var roots = one.Bodies.Values.Concat(one.Trivia.Values).Concat(one.Recoveries.Values.Select(static recovery => recovery.Sync));

			return roots.SelectMany(static root => NodeWalk.Descendants(root)).Any(static node =>
				node is Node.Guard or Node.External or Node.Capture(_, Node.Lookahead) or Node.Bind(_, Node.Lookahead, _));
		});
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RecognitionGraph, object> _observed = new();

	/// <summary>A node without the captures and constructions around it.</summary>
	static Node Unbuilt(Node node)
	{
		return node switch
		{
			Node.Capture(_, var body) => Unbuilt(body),
			Node.Construct(var body, _) => Unbuilt(body),
			Node.Bind(_, var body, _) => Unbuilt(body),
			_ => node,
		};
	}

	/// <summary>What a turn begins with, past what is written around it rather than read.</summary>
	static Node Leading(Node node)
	{
		return node switch
		{
			Node.Sequence(var parts) when parts.Count > 0 => Leading(parts[0]),
			Node.Capture(_, var held) => Leading(held),
			Node.Construct(var built, _) => Leading(built),
			Node.Marked(var kept, _) => Leading(kept),
			Node.Atomic(var kept) => Leading(kept),
			Node.Bind(_, var bound, _) => Leading(bound),
			_ => node,
		};
	}

	/// <summary>
	/// The characters a continuation could meet by starting inside a span the seam
	/// consumed, rather than after it.
	/// </summary>
	/// <remarks>
	/// A star's shorter readings stop at unit boundaries, so what a boundary can stand
	/// before is a unit's first character — as long as every unit is rigid. A unit that
	/// can itself match several lengths, a comment with a body being the one that
	/// matters, makes a boundary of every position it spans, and everything it can hold
	/// is the answer. An atomic seam has one reading and no boundaries at all, which is
	/// the door §3's braces already give an author whose trivia holds comments.
	/// </remarks>
	/// <summary>
	/// Whether a repetition that stops at one character need never hand a completed turn back,
	/// where a turn may begin with that same character: `("""" | [^ '"'])*` before `'"'`.
	/// </summary>
	/// <remarks>
	/// The first characters say no — the doubled quote begins as the closing quote does. One
	/// more says yes: a turn that read the doubled quote could have been the closing quote only
	/// if what follows the closing quote could begin with the second quote. So every turn that
	/// begins with the stop must be that character written out and then something `beyond` —
	/// what follows the stop — cannot begin with; every other turn must not begin with it at all.
	/// </remarks>
	public static bool NeverGivesBackPast(Node.Repeat repeat, char stop, FollowSets.Continuation beyond, RecognitionGraph graph)
	{
		if (FirstSets.Nullable(repeat.Body, graph) || !beyond.Plain.IsKnown && !beyond.Plain.Ends)
			return false;

		var stopping = FirstSets.First.Chars([new CharRange(stop, stop)]);

		foreach (var alternative in repeat.Body is Node.Choice(var alternatives) ? alternatives : [repeat.Body])
		{
			if (!FirstSets.Of(alternative, graph).Overlaps(stopping))
				continue;

			var read = alternative;

			while (read is Node.Construct(var built, _))
				read = built;

			var parts = read is Node.Sequence(var sequence) ? sequence : [read];

			if (parts.Count == 0 || parts[0] is not Node.Literal { IgnoreCase: false, Text: var text } || text.Length == 0 || text[0] != stop)
				return false;

			// What the turn reads after the stop.
			var rest = text.Length > 1
				? FirstSets.First.Chars([new CharRange(text[1], text[1])])
				: parts.Count > 1 && !FirstSets.Nullable(new Node.Sequence([.. parts.Skip(1)]), graph)
					? FirstSets.Of(new Node.Sequence([.. parts.Skip(1)]), graph)
					: FirstSets.First.All;

			if (rest.Overlaps(beyond.Plain))
				return false;
		}

		return true;
	}

	/// <summary>
	/// What each alternative reads past the seam it leads with — through what builds or names
	/// it, which changes nothing about what is read — or null where one does not lead with it.
	/// </summary>
	internal static List<Node>? Rests(IReadOnlyList<Node> alternatives, RuleSymbol seam)
	{
		var rests = new List<Node>(alternatives.Count);

		foreach (var alternative in alternatives)
		{
			var read = alternative;

			while (read is Node.Construct(var built, _))
				read = built;

			if (read is not Node.Sequence(var parts) || parts.Count < 2 ||
				parts[0] is not Node.Call(var called, _) || !ReferenceEquals(called, seam))
				return null;

			rests.Add(parts.Count == 2 ? parts[1] : new Node.Sequence([.. parts.Skip(1)]));
		}

		return rests;
	}

	/// <summary>
	/// The seam whose whole body is this repetition, where it only reads; null for any other.
	/// </summary>
	/// <remarks>
	/// Written as an optional of a star — <c>trivia = Spacing?</c>, with <c>Spacing</c> a run — it
	/// is the same run, and both the optional and the star inside it are the seam's.
	/// </remarks>
	static RuleSymbol? SeamRun(Node.Repeat repeat, RecognitionGraph graph)
	{
		foreach (var trivia in graph.Trivia.Values)
		{
			if (trivia is not Node.Call(var seam, { Count: 0 }) || !graph.Bodies.TryGetValue(seam, out var body))
				continue;

			if (ReferenceEquals(body, repeat))
				return Reads(body) ? seam : null;

			if (body is Node.Repeat(Node.Call(var inner, { Count: 0 }), 0, 1) &&
				graph.Bodies.TryGetValue(inner, out var run) && ReferenceEquals(run, repeat))
				return Starred(inner, graph) is not null && Reads(run) ? seam : null;
		}

		return null;

		static bool Reads(Node body)
		{
			return !NodeWalk.Descendants(body).Any(static node =>
			node is Node.Guard or Node.Capture or Node.Construct or Node.Marked or Node.Lookahead or Node.Behind or Node.Glue or Node.External or
				// What a binding holds, and so what a reference to it compares, depends on where
				// the run was cut, as what a capture holds does.
				Node.Bind or Node.Same);
		}
	}

	/// <summary>What a rule repeats, where its whole body is a repetition without a bound.</summary>
	internal static Node? Starred(RuleSymbol rule, RecognitionGraph graph)
	{
		return graph.Bodies.TryGetValue(rule, out var body) && body is Node.Repeat(var unit, _, null) ? unit : null;
	}

	/// <summary>
	/// What a continuation could meet where it began inside a span the seam consumed: the characters before which
	/// a reading of the seam other than the one taken could stop.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A seam that reads one way only — in braces, or nothing but parts that do — stops nowhere else. A repetition
	/// stops between its turns, before what a turn begins with, and inside a turn where the turn could stop short.
	/// </para>
	/// <para>
	/// A turn that reads one way only stops short nowhere: <c>trivia = Std.Spacing?</c>, an optional of a run in braces,
	/// reads the whole run or nothing, so a continuation inside it can stand only at its start, on a character the
	/// run begins with. So do <c>{ ' '+ }?</c>, <c>Std.Blank?</c> and a star of any of them, whose turns can stop only
	/// where another begins.
	/// </para>
	/// <para>
	/// A turn that may read more than one way may stop wherever one of its readings ends inside another:
	/// <c>("ab" | 'a')*</c> stops before the <c>b</c> where it took the <c>a</c> alone. Every such stop, and every
	/// other inside the span the seam read, stands on a character the seam read, so what a seam can read at all
	/// bounds it (<see cref="Readable"/>) where nothing narrower is known.
	/// </para>
	/// </remarks>
	internal static FirstSets.First Contained(RuleSymbol seam, RecognitionGraph graph)
	{
		if (!graph.Bodies.TryGetValue(seam, out var body))
			return FirstSets.First.All;

		return body switch
		{
			Node.Atomic                 => FirstSets.First.None,
			Node.Empty                  => FirstSets.First.None,
			_ when graph.NarrowsSeamStops && OneReading(body, graph)
			                            => FirstSets.First.None,
			Node.Repeat(Node.Call(var inner, { Count: 0 }), 0, 1) when Starred(inner, graph) is { } unit
			                            => Boundaries(unit, graph),
			Node.Repeat(var unit, _, _) => Boundaries(unit, graph),
			_                           => Readable(body, graph),
		};
	}

	/// <summary>
	/// Where a repetition of a unit may stop short of a reading it took: before what a turn begins with, where the
	/// turn reads one way only; anywhere the unit reads, where it may read more.
	/// </summary>
	static FirstSets.First Boundaries(Node unit, RecognitionGraph graph)
	{
		return OneReading(unit, graph) ? FirstSets.Of(unit, graph) : Readable(unit, graph);
	}

	/// <summary>
	/// Whether a node reads at most one way from wherever it begins: a character, a literal, a sequence of these, and a
	/// choice of them no two of which can be read at one place. Where the graph
	/// <see cref="RecognitionGraph.NarrowsSeamStops"/>, also: a group in braces, <c>any</c>, a look, a call of a rule
	/// whose body reads one way, <c>Std.Nested</c>, and in a sequence a repetition that reads up to what follows it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// That repetition is the until idiom, <c>(?!X &amp; I)* &amp; X …</c>, with <c>I</c> reading one way and every
	/// reading of what follows beginning with <c>X</c>: it stops at the first place where <c>X</c> reads, or where
	/// <c>I</c> cannot, and it can give no turn back, since the turn it would give back began where <c>X</c> did not
	/// read and what follows has to begin with <c>X</c> there. So <c>Std.BlockComment</c> ends only after the first
	/// <c>close</c>, and <c>Std.Escaped</c>, whose two ways inside a turn are told apart by the escape, reads one way.
	/// </para>
	/// <para>
	/// <c>Std.Nested</c> reaches itself, which no other rule here may; its one reading is what lets a scanner read it
	/// with a counter, and holds wherever the counter's conditions on its arguments do (<see cref="NestedPair"/>).
	/// <c>Std.Quoted</c> reads two ways — it may end on the first quote of a doubled pair — and is not one of these.
	/// </para>
	/// </remarks>
	static bool OneReading(Node node, RecognitionGraph graph)
	{
		return OneReading(node, graph, []);
	}

	static bool OneReading(Node node, RecognitionGraph graph, HashSet<RuleSymbol> entered)
	{
		switch (node)
		{
			case Node.Element or Node.Literal:
				return true;

			// A look reads nothing, and once: what it holds is never asked again for another way.
			case Node.Atomic or Node.Lookahead or Node.Behind or Node.Call({ IsBuiltIn: true, Name: "any" }, { Count: 0 }):
				return graph.NarrowsSeamStops;

			case Node.Call(var called, { Count: 0 }):
			{
				if (!graph.NarrowsSeamStops || !graph.Bodies.TryGetValue(called, out var body))
					return false;

				if (body is Node.Atomic || NestedPair.ReadsOnce(called, graph))
					return true;

				// A rule met again on the way in is one only the proof of Nested reads.
				if (!entered.Add(called))
					return false;

				var once = OneReading(body, graph, entered);

				entered.Remove(called);

				return once;
			}

			case Node.Sequence(var parts):
			{
				for (var i = 0; i < parts.Count; i++)
					if (!OneReading(parts[i], graph, entered) &&
						!(graph.NarrowsSeamStops && Until(parts[i], parts.Skip(i + 1).ToList(), graph, entered)))
						return false;

				return true;
			}

			case Node.Choice(var alternatives):
				return Apart(alternatives, graph, entered);

			default:
				return false;
		}
	}

	/// <summary>
	/// Whether a part of a sequence is <c>(?!X &amp; I)*</c> with <c>I</c> reading one way, and every reading of the
	/// parts after it begins with <c>X</c>: it then stops in one place.
	/// </summary>
	static bool Until(Node part, IReadOnlyList<Node> rest, RecognitionGraph graph, HashSet<RuleSymbol> entered)
	{
		if (part is not Node.Repeat(Node.Sequence({ Count: >= 2 } turn), _, null) ||
			turn[0] is not Node.Lookahead(false, var refused and (Node.Literal { Text.Length: > 0 } or Node.Element)))
			return false;

		var inner = turn.Count == 2 ? turn[1] : new Node.Sequence([.. turn.Skip(1)]);

		return rest.Count > 0 &&
			!FirstSets.Nullable(inner, graph) &&
			OneReading(inner, graph, entered) &&
			!FirstSets.Nullable(new Node.Sequence(rest), graph) &&
			Leads(rest, refused, graph, []);
	}

	/// <summary>
	/// Whether every reading of these parts in turn that reads something begins with a reading of <paramref name="lead"/>,
	/// a literal or a character set.
	/// </summary>
	static bool Leads(IReadOnlyList<Node> parts, Node lead, RecognitionGraph graph, HashSet<RuleSymbol> entered)
	{
		foreach (var part in parts)
		{
			if (!Leads(part, lead, graph, entered))
				return false;

			if (!FirstSets.Nullable(part, graph))
				return true;
		}

		return true;
	}

	static bool Leads(Node node, Node lead, RecognitionGraph graph, HashSet<RuleSymbol> entered)
	{
		switch (node)
		{
			case Node.Literal literal:
				return lead switch
				{
					Node.Literal led => literal.IgnoreCase == led.IgnoreCase && literal.Text.StartsWith(led.Text, StringComparison.Ordinal),
					Node.Element set => literal.Text.Length > 0 && Within(Character(literal.Text[0], literal.IgnoreCase), set),
					_                => false,
				};

			case Node.Element element:
				return lead is Node.Element bounding && Within(FirstSets.OfElement(element), bounding);

			case Node.Sequence(var parts):
				return Leads(parts, lead, graph, entered);

			case Node.Choice(var alternatives):
				return alternatives.All(alternative => Leads(alternative, lead, graph, entered));

			case Node.Repeat(var body, _, _):   return Leads(body, lead, graph, entered);
			case Node.Atomic(var body):         return Leads(body, lead, graph, entered);
			case Node.Capture(_, var body):     return Leads(body, lead, graph, entered);
			case Node.Construct(var body, _):   return Leads(body, lead, graph, entered);
			case Node.Marked(var body, _):      return Leads(body, lead, graph, entered);

			case Node.Call(var called, { Count: 0 }) when graph.Bodies.TryGetValue(called, out var body) && entered.Add(called):
			{
				var leads = Leads(body, lead, graph, entered);

				entered.Remove(called);

				return leads;
			}

			default:
				return false;
		}

		static bool Within(FirstSets.First read, Node.Element bound)
		{
			var allowed = FirstSets.OfElement(bound);

			return read.IsKnown && allowed.IsKnown && allowed.Covers(read);
		}
	}

	/// <summary>
	/// Whether no two of a choice's alternatives can be read at one place, each reads one way and none reads nothing,
	/// so that the choice reads one way.
	/// </summary>
	/// <remarks>
	/// Two alternatives are apart where no character begins both; where the graph
	/// <see cref="RecognitionGraph.NarrowsSeamStops"/>, also where the literals they begin with differ at a place
	/// both reach (<c>"//"</c> and <c>"/*"</c>), and where one refuses what the other begins with
	/// (<c>escape &amp; any | ?!escape &amp; any</c>).
	/// </remarks>
	static bool Apart(IReadOnlyList<Node> alternatives, RecognitionGraph graph, HashSet<RuleSymbol> entered)
	{
		foreach (var alternative in alternatives)
			if (!OneReading(alternative, graph, entered) || FirstSets.Nullable(alternative, graph))
				return false;

		for (var i = 0; i < alternatives.Count; i++)
			for (var j = i + 1; j < alternatives.Count; j++)
				if (!Exclusive(alternatives[i], alternatives[j], graph))
					return false;

		return true;
	}

	static bool Exclusive(Node one, Node other, RecognitionGraph graph)
	{
		var first      = FirstSets.Of(one,   graph);
		var otherFirst = FirstSets.Of(other, graph);

		if (first.IsKnown && otherFirst.IsKnown && !first.Overlaps(otherFirst))
			return true;

		if (!graph.NarrowsSeamStops)
			return false;

		var lead      = Lead(one,   graph);
		var otherLead = Lead(other, graph);

		if (lead is Node.Literal literal && otherLead is Node.Literal otherLiteral)
		{
			for (var i = 0; i < Math.Min(literal.Text.Length, otherLiteral.Text.Length); i++)
				if (!Character(literal.Text[i], literal.IgnoreCase).Overlaps(Character(otherLiteral.Text[i], otherLiteral.IgnoreCase)))
					return true;

			return false;
		}

		return otherLead is Node.Lookahead(false, var refused) && Leads(one, refused, graph, []) ||
			lead is Node.Lookahead(false, var otherRefused) && Leads(other, otherRefused, graph, []);
	}

	/// <summary>What a node reads first, where it must: through a sequence's first part, braces and calls.</summary>
	static Node Lead(Node node, RecognitionGraph graph)
	{
		var entered = new HashSet<RuleSymbol>();

		while (true)
		{
			switch (node)
			{
				case Node.Sequence({ Count: > 0 } parts) when parts[0] is Node.Lookahead || !FirstSets.Nullable(parts[0], graph):
					node = parts[0];
					break;

				case Node.Atomic(var body):       node = body; break;
				case Node.Capture(_, var body):   node = body; break;
				case Node.Construct(var body, _): node = body; break;
				case Node.Marked(var body, _):    node = body; break;

				case Node.Call(var called, { Count: 0 }) when entered.Add(called) && graph.Bodies.TryGetValue(called, out var body):
					node = body;
					break;

				default:
					return node;
			}
		}
	}

	/// <summary>What one character of a literal reads.</summary>
	static FirstSets.First Character(char c, bool ignoreCase)
	{
		return FirstSets.First.Chars(ignoreCase ? CaseFold.Ranges(c) : [new CharRange(c, c)]);
	}

	/// <summary>
	/// Every character a reading of a node could consume: anything where the node reaches something that reads what is
	/// not written out (<c>any</c> or a class past what a set says, a recognizer of the host, a text read again), and
	/// anything where the graph does not <see cref="RecognitionGraph.NarrowsSeamStops"/>.
	/// </summary>
	static FirstSets.First Readable(Node node, RecognitionGraph graph)
	{
		if (!graph.NarrowsSeamStops)
			return FirstSets.First.All;

		var entered = new HashSet<RuleSymbol>();

		return Of(node);

		FirstSets.First Of(Node node)
		{
			switch (node)
			{
				case Node.Element:
					return FirstSets.Of(node, graph);

				case Node.Literal literal:
				{
					var read = FirstSets.First.None;

					foreach (var c in literal.Text)
						read = read.Or(FirstSets.First.Chars(literal.IgnoreCase ? CaseFold.Ranges(c) : [new CharRange(c, c)]));

					return read;
				}

				// What reads nothing.
				case Node.Empty or Node.Guard or Node.Condition or Node.Lookahead or Node.Behind or Node.Glue:
					return FirstSets.First.None;

				case Node.Sequence(var parts):
					return parts.Aggregate(FirstSets.First.None, (read, part) => read.Or(Of(part)));

				case Node.Choice(var alternatives):
					return alternatives.Aggregate(FirstSets.First.None, (read, alternative) => read.Or(Of(alternative)));

				case Node.Repeat(var body, _, _):   return Of(body);
				case Node.Counted(var body, _, _):  return Of(body);
				case Node.Atomic(var body):         return Of(body);
				case Node.Capture(_, var body):     return Of(body);
				case Node.Construct(var body, _):   return Of(body);
				case Node.Marked(var body, _):      return Of(body);
				case Node.Bind(_, var body, _):     return Of(body);

				// A rule met again reads nothing it has not been counted for already.
				case Node.Call(var called, { Count: 0 }):
					return !entered.Add(called)
						? FirstSets.First.None
						: graph.Bodies.TryGetValue(called, out var calledBody) ? Of(calledBody) : FirstSets.First.All;

				default:
					return FirstSets.First.All;
			}
		}
	}

	static bool Possessive(
		Node body, Asked asked, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol? seam)
	{
		return Turns(body, following, graph, seam, out var within) && Of(body, asked, within, graph, seam);
	}

	/// <summary>
	/// What <see cref="Possessive(Node, Asked, FollowSets.Continuation, RecognitionGraph, RuleSymbol?)"/>
	/// asks of a turn before it asks whether the turn matches one way, and the continuation that
	/// question is asked under: what follows the repetition, or another turn.
	/// </summary>
	static bool Turns(
		Node body, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol? seam,
		out FollowSets.Continuation within)
	{
		within = default;

		if (!following.Plain.IsKnown ||
			FirstSets.Nullable(body, graph) ||
			FirstSets.LedByRecovery(body, graph) ||
			Decides(body, graph, seam).Overlaps(Against(body, following, seam)))
			return false;

		within = following.Or(new FollowSets.Continuation(FirstSets.Of(body, graph), FirstSets.Of(body, graph)));

		return true;
	}

	/// <summary>
	/// What tells a turn from the continuation behind it: the turn's own first set, or what
	/// it reads after the trivia where it leads with the trivia.
	/// </summary>
	/// <remarks>
	/// §4.5 weaves <c>trivia</c> between every pair of operands, so a turn and the
	/// continuation behind it both open by reading the same run of it. `trivia` is an atomic
	/// group — it commits its first reading and never gives it back — so that run is the same
	/// either way, and what decides between them is what each reads next. Compared plainly
	/// the two overlap on the trivia itself and the comparison says nothing, which on a
	/// grammar written the way §4.5 recommends is nearly every loop there is.
	/// </remarks>
	static FirstSets.First Decides(Node body, RecognitionGraph graph, RuleSymbol? seam)
	{
		return Past(body, seam) is { } past ? FirstSets.Of(past, graph) : FirstSets.Of(body, graph);
	}

	/// <summary>And the half of the continuation it is compared against.</summary>
	static FirstSets.First Against(Node body, FollowSets.Continuation following, RuleSymbol? seam)
	{
		return Past(body, seam) is null ? following.Plain : following.AfterSeam;
	}

	/// <summary>A turn with the trivia it leads with taken off, or null where it leads with none.</summary>
	static Node? Past(Node body, RuleSymbol? seam)
	{
		return seam is not null &&
		body is Node.Sequence(var parts) &&
		parts.Count > 1 &&
		parts[0] is Node.Call(var called, { Count: 0 }) &&
		ReferenceEquals(called, seam)
			? parts.Count == 2 ? parts[1] : new Node.Sequence([.. parts.Skip(1)])
			: null;
	}

	/// <summary>Whether this node has at most one match, given what follows it, inside the rules <paramref name="asked"/> holds.</summary>
	/// <remarks>
	/// <para>
	/// Every question this asks is a conjunction — a node has one match when each of its parts
	/// has, under the continuation each part is followed by — so the walk is a list of questions
	/// still open, any one of which answering no answers the whole. Held on a stack of its own
	/// rather than as a C# frame per rule and per node: a chain of calls is as long as the
	/// grammar makes it. The questions are asked in the order the recursion asked them, and the
	/// path of rules the walk is inside (<see cref="Asked"/>) is put down and taken up at the same
	/// points, so what is assumed of a rule met again on the way down is what it was.
	/// </para>
	/// </remarks>
	static bool Of(
		Node node, Asked asked, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol? seam)
	{
		var open  = new Stack<Question>();
		var cache = graph.Continuations;

		open.Push(new Question(QuestionKind.Node, node, following));

		while (open.Count > 0)
		{
			var question = open.Pop();

			switch (question.Kind)
			{
				// Out of a rule: taken off the path, as the recursion did on its way back up.
				case QuestionKind.Leave:
					asked[question.Rule!].RemoveAt(asked[question.Rule!].Count - 1);

					continue;

				// Everything under a rule outside every cycle answered yes, which is its answer
				// wherever it is called from (ContinuationCache.Determinate).
				case QuestionKind.Settled:
					cache!.Determinate[question.Key] = true;

					continue;

				// The part at `At` of a sequence, followed by what follows it; the parts are asked
				// right to left, each under what the parts after it begin with.
				case QuestionKind.Part:
					open.Push(question with { Kind = QuestionKind.Passed });
					open.Push(new Question(QuestionKind.Node, question.Parts![question.At], question.Following));

					continue;

				// That part answered yes: the one before it, under what the two of them begin with.
				case QuestionKind.Passed:
					if (question.At > 0)
						open.Push(question with
						{
							Kind      = QuestionKind.Part,
							At        = question.At - 1,
							Following = FollowSets.Precedes(question.Parts![question.At], question.Following, graph, seam),
						});

					continue;
			}

			switch (question.Node)
			{
				case Node.Empty or Node.Guard or Node.Lookahead or Node.Behind or Node.Glue or Node.Reading:
				case Node.Literal or Node.Element or Node.External:
					break;

				case Node.Capture(_, var body):
					open.Push(question with { Node = body });

					break;

				case Node.Construct(var body, _):
					open.Push(question with { Node = body });

					break;

				// An atomic group commits its first reading and never gives one back, which is
				// what "at most one match" says. Looking inside asked a harder question than the
				// braces already answer, and answered it badly wherever the body was a choice or
				// a star — which is every trivia written the way §4.5 recommends, and so nearly
				// every grammar.
				case Node.Atomic:
					break;

				case Node.Marked(var body, _):
					open.Push(question with { Node = body });

					break;

				case Node.Bind(_, var body, _):
					open.Push(question with { Node = body });

					break;

				// The text it reads is one text, matched one way.
				case Node.Same:
					break;

				// How many turns it takes is decided only while reading, so it may take them more
				// than one way.
				case Node.Counted:
					return Refused();

				case Node.Sequence(var parts):
					if (parts.Count > 0)
						open.Push(new Question(QuestionKind.Part, null, question.Following, parts, parts.Count - 1));

					break;

				// Each alternative under the same continuation, the last asked first.
				case Node.Choice(var options):
					if (!Distinguishable(options, graph))
						return Refused();

					foreach (var option in options)
						open.Push(question with { Node = option });

					break;

				case Node.Repeat(var body, _, _):
					if (!Turns(body, question.Following, graph, seam, out var within))
						return Refused();

					open.Push(new Question(QuestionKind.Node, body, within));

					break;

				case Node.Call(var rule, _):
				{
					if (!graph.Bodies.TryGetValue(rule, out var called))
						return Refused();

					// Asked once for a rule outside every cycle: without this a chain of loops, each
					// around a call of the next, asks every rule below each one again.
					var key = default(ContinuationCache.Key);
					var kept = cache is not null && !graph.Recursive.Contains(rule);

					if (kept)
					{
						key = cache!.Of(called, question.Following, seam);

						if (cache.Determinate.TryGetValue(key, out var known))
						{
							if (!known)
								return Refused();

							break;
						}
					}

					if (Entered(rule, question.Following))
						break;

					open.Push(new Question(QuestionKind.Leave, null, question.Following, Rule: rule));

					if (kept)
						open.Push(new Question(QuestionKind.Settled, null, question.Following, Key: key));

					open.Push(question with { Node = called });

					break;
				}

				default:
					return Refused();
			}
		}

		return true;

		// No: and no to every rule outside a cycle the walk is still inside, the question that
		// said no being one of theirs.
		bool Refused()
		{
			if (cache is not null)
				foreach (var pending in open)
					if (pending.Kind == QuestionKind.Settled)
						cache.Determinate[pending.Key] = false;

			return false;
		}

		// Whether a call is to something determinate, guarded against calling round.
		//
		// Met again on the way down, followed by the same thing: the question is the one already
		// being answered, so it is assumed answered yes and the walk goes on. If the rest agrees
		// the assumption held; if anything says no this says no with it, and the assumption goes
		// with the path that made it. Assuming yes and checking is how "never more than one" is
		// proved of a cycle at all.
		//
		// Followed by something else, it is a different question about the same rule, and it is
		// asked. It used to be refused instead, and that refusal is what a real grammar runs
		// into: a reference whose type arguments are optional reaches itself through them under
		// a continuation of their own — `Reference`, `TypeArgs`, `Type`, `Reference` — so the one
		// question that mattered was the one being declined.
		//
		// It terminates for the reason the same-question case does: a pair is put on the path
		// before it is walked and taken off after, so no pair is entered twice on one path, and
		// there are finitely many — a continuation is a union of the grammar's own first sets
		// and there are finitely many of those.
		//
		// True where the question is already being answered; otherwise the pair goes on the path,
		// and the Leave the caller pushes takes it off.
		bool Entered(RuleSymbol rule, FollowSets.Continuation after)
		{
			if (asked.TryGetValue(rule, out var already))
			{
				foreach (var seen in already)
					if (FirstSets.Same(seen.Plain, after.Plain) &&
						FirstSets.Same(seen.AfterSeam, after.AfterSeam))
						return true;
			}
			else
			{
				asked[rule] = already = [];
			}

			already.Add(after);

			return false;
		}
	}

	enum QuestionKind
	{
		/// <summary>Whether <see cref="Question.Node"/> has one match.</summary>
		Node,

		/// <summary>Whether the part at <see cref="Question.At"/> of <see cref="Question.Parts"/> has, and then those before it.</summary>
		Part,

		/// <summary>The part at <see cref="Question.At"/> answered yes; the one before it is next.</summary>
		Passed,

		/// <summary>The walk is out of <see cref="Question.Rule"/>.</summary>
		Leave,

		/// <summary>Everything under a rule outside every cycle answered yes, kept under <see cref="Question.Key"/>.</summary>
		Settled,
	}

	/// <summary>One question <see cref="Of(Node, Asked, FollowSets.Continuation, RecognitionGraph, RuleSymbol?)"/> has still to ask.</summary>
	readonly record struct Question(
		QuestionKind Kind,
		Node? Node,
		FollowSets.Continuation Following,
		IReadOnlyList<Node>? Parts = null,
		int At = 0,
		RuleSymbol? Rule = null,
		ContinuationCache.Key Key = default);

	/// <summary>Whether one character tells every alternative from every other.</summary>
	/// <remarks>
	/// An alternative that can match nothing matches everywhere, so it stays reachable
	/// after another has failed and cannot be told apart by a character at all. First sets
	/// say "anything" where they are unsure, and two of those overlap, so an alternative
	/// this cannot read gives up rather than claims something false.
	/// </remarks>
	public static bool Distinguishable(IReadOnlyList<Node> alternatives, RecognitionGraph graph)
	{
		if (alternatives is null)
			throw new ArgumentNullException(nameof(alternatives));

		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		if (alternatives.Count < 2)
			return false;

		var firsts = new FirstSets.First[alternatives.Count];

		for (var at = 0; at < alternatives.Count; at++)
		{
			var first = FirstSets.Of(alternatives[at], graph);

			// One that may begin with a repetition that recovers begins with anything.
			if (first.Anything || first.Nothing || FirstSets.Nullable(alternatives[at], graph) ||
				FirstSets.LedByRecovery(alternatives[at], graph))
				return false;

			firsts[at] = first;
		}

		for (var one = 0; one < firsts.Length; one++)
			for (var other = one + 1; other < firsts.Length; other++)
				if (firsts[one].Overlaps(firsts[other]))
					return false;

		return true;
	}

	/// <summary>Which rules the walk is inside, and under what continuations.</summary>
	/// <remarks>
	/// The path down rather than everything met on the way: a rule is taken off again on the
	/// way out, so meeting it twice in two places is not mistaken for recursion. More than one
	/// continuation per rule, because a rule reached again under a different one is a
	/// different question and gets asked.
	/// </remarks>
	sealed class Asked : Dictionary<RuleSymbol, List<FollowSets.Continuation>>;
}
