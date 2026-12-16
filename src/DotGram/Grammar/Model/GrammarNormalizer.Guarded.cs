using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// A rule that comes back to itself past a prefix that may succeed without moving — a recognizer of the host, and
/// whatever stands with it — read as the left recursion it is without the prefix, wherever the prefix can stand at the
/// rule's entry.
/// </summary>
/// <remarks>
/// <para>
/// <c>Sum = Num | @Ws &amp; Sum &amp; '+' &amp; Num</c>. Where <c>Ws</c> moves, the call back is an ordinary call
/// from a later position. Where it stands, it is the same rule at the same position — left recursion, which §4.3
/// reads as a loop over the tails and which the recognizer only hid. A recognizer's answer depends only on the text
/// and the position (§7.2), so whether the prefix can stand is settled once at the entry, and the rule becomes a
/// choice between two rules it is the name of:
/// </para>
/// <code>
/// Sum       = stands(@Ws) &amp; Sum_Left | !stands(@Ws) &amp; Sum_Plain
/// Sum_Left  = Num | moves(@Ws) &amp; Sum &amp; '+' &amp; Num | Sum_Left &amp; '+' &amp; Num   (folded as §4.3 folds it)
/// Sum_Plain = Num | moves(@Ws) &amp; Sum &amp; '+' &amp; Num                          (the rule as written)
/// </code>
/// <para>
/// The prefix is everything read before the call back: recognizers, lookaheads, the seam of trivia §4.5 weaves after
/// them, and rules that read nothing but those. It may be read in several ways (<c>@X &amp; '-'*</c> gives the dashes
/// back one at a time, <c>(@A | @B)</c> tries both), and each reading either moves or stands (<see cref="Readings"/>).
/// The readings that move are kept in every rule of the split, as written, in the order 0.3.0 tried them: the call
/// back after them is a call from a later position. The readings that stand are the call back at the entry, which
/// 0.3.0 read as the rule again, its base first and the steps left to what follows: the left recursion, read here as
/// §4.3 reads it. Whether any reading stands is asked once, at the entry, of a test that reads nothing
/// (<see cref="AnyStands"/>). So every reading 0.3.0 could end with is one the rule still has, and the rule ends
/// where 0.3.0 went round for ever. Where the recursive alternatives have different prefixes, each is asked once and
/// the rule is split once for every set of them that may stand together.
/// </para>
/// <para>
/// A rule is taken only if its twin — the rule with the standing prefixes taken off — is a left recursion §4.3
/// folds (<see cref="TwinRefusal"/>). Where the twin would be refused, the rule is read as written and the build says
/// why in the twin's terms (GRAM5021). Where what is read depends on more than the text and the position — a
/// <c>when</c> or a <c>switch</c> on the way or in a caller, a <c>context</c> — the rule is read as written, as it
/// always was (GRAM5021).
/// </para>
/// <para>
/// The value is the twin's. Built by a <c>=&gt;</c> on every alternative, the parts are folded as §4.3 folds any rule
/// and the dispatch hands their value on. Built by none, a left recursion is the record of what its bases captured
/// (§4.3), and a record is not split into rules, which would each make a type of their own from their own captures:
/// its twin is folded in place, <c>E = stands(@Ws) &amp; Bases &amp; Steps* | !stands(@Ws) &amp; (E as written)</c>,
/// and the type is made from the rule's captures as it always was. A declared type built by no <c>=&gt;</c>, or a
/// record whose steps capture, has a twin with no value, and is read as written (GRAM5021).
/// </para>
/// </remarks>
sealed partial class GrammarNormalizer
{
	/// <summary>What the message of a rule the rewrite cannot take says of it; it is how that message is told from the other GRAM5021 ones.</summary>
	public const string StandingRefusedMarker = "left recursion the rewrite cannot take";

	/// <summary>Whether <paramref name="diagnostic"/> tells a rule the rewrite cannot take (<see cref="Refused"/>).</summary>
	public static bool IsStandingRefused(GramDiagnostic diagnostic)
	{
		return diagnostic.Id == Reentry.Reenters && diagnostic.Message.Contains(StandingRefusedMarker, StringComparison.Ordinal);
	}

	/// <summary>
	/// The most different prefixes a rule is split for: the split makes one rule for each set of them that may stand
	/// together, so each doubles the rules it is split into, and a rule past more is not taken (GRAM5021).
	/// </summary>
	const int MostPrefixes = 3;

	/// <summary>The rules told as ones the rewrite cannot take, which GRAM5021 then says nothing more of (<see cref="Reentry.Check"/>).</summary>
	readonly HashSet<RuleSymbol> _standingRefused = [];

	/// <summary>The rules a split made that are folded as left recursion: their loop is <see cref="StandingLoop"/>.</summary>
	readonly HashSet<RuleSymbol> _standing = [];

	/// <summary>Each rule a split made, and the rule it was made from: the name a message says of it.</summary>
	readonly Dictionary<RuleSymbol, RuleSymbol> _splitFrom = [];

	/// <summary>Each rule a split made a dispatch of, and its body as it was before: what the trivia check judges (TriviaOverlap).</summary>
	readonly Dictionary<RuleSymbol, Node> _splitWritten = [];

	/// <summary>Why each rule that comes back to itself past a prefix that may stand is read as written, where GRAM5021 says it of a cycle.</summary>
	readonly Dictionary<RuleSymbol, string> _standingKept = [];

	/// <summary>
	/// The records read past a prefix that stands, folded in place (<see cref="Folded"/>): a fold the rule keeps, which no
	/// copy of it is made for (<see cref="Settles"/>), since a copy would build a record of its own, named for the copy.
	/// </summary>
	readonly HashSet<RuleSymbol> _folded = [];

	/// <summary>
	/// The loop a rule made by the split reads its tails in: the one place the order of a standing cycle is chosen.
	/// </summary>
	/// <remarks>
	/// As many tails as what follows accepts, given back one at a time from the end — the order §4.3's own loop
	/// reads every left recursion in, so a rule past a prefix that stands answers what its twin answers. Reading the
	/// fewest first instead would be a lazy repetition here and nothing else.
	/// </remarks>
	static Node.Repeat StandingLoop(Node tails)
	{
		return new Node.Repeat(tails, 0, null);
	}

	/// <summary>Whether nullability is worked out for the bodies as they stand: once a grammar asks, and again after a split.</summary>
	bool _standingNullable;

	/// <summary>The rules that may match nothing where every recognizer of the host may: worked out once a pass, and again after a split.</summary>
	readonly Dictionary<RuleSymbol, bool> _mayStand = [];

	/// <summary>The rules that read a recognizer of the host, themselves or through the rules they call.</summary>
	readonly HashSet<RuleSymbol> _hosted = [];

	/// <summary>One alternative of a rule that calls itself: where the call is, and what is read before it.</summary>
	/// <remarks>
	/// <see cref="Through"/> names the rule the call back goes through where it is not to the rule itself: a forwarder
	/// §4.3 makes direct (<see cref="Forwards"/>), or a rule that does something of its own, which it refuses.
	/// </remarks>
	sealed record Recursive(int Index, int Head, IReadOnlyList<Node> Operands, Node.Construct? Built, string? Key)
	{
		public RuleSymbol? Through { get; init; }

		public bool Forwards { get; init; }
	}

	void RewriteGuardedLeftRecursion()
	{
		if (Reentry.Unchecked || !_bodies.Values.Any(static body => NodeWalk.Descendants(body).Any(static node => node is Node.External)))
			return;

		Standing();

		var callers = Callers();

		foreach (var rule in _rules.ToList())
			if (_bodies.TryGetValue(rule, out var body))
				Guard(rule, body, callers);
	}

	/// <summary>Which rules may stand where recognizers may, and which read one: for the bodies as they stand now.</summary>
	void Standing()
	{
		_mayStand.Clear();
		_hosted.Clear();

		foreach (var rule in _bodies.Keys)
			_mayStand[rule] = false;

		for (var changed = true; changed;)
		{
			changed = false;

			foreach (var pair in _bodies)
			{
				var (rule, body) = (pair.Key, pair.Value);

				if (!_mayStand[rule] && FirstSets.Nullable(body, one => _mayStand.TryGetValue(one, out var may) && may, _boundBodies, hosts: true))
					changed = _mayStand[rule] = true;

				if (!_hosted.Contains(rule) &&
					NodeWalk.Descendants(body).Any(node => node is Node.External || node is Node.Call(var called, _) && _hosted.Contains(called)))
					changed = _hosted.Add(rule);
			}
		}
	}

	/// <summary>For each rule, the rules that call it.</summary>
	Dictionary<RuleSymbol, HashSet<RuleSymbol>> Callers()
	{
		var callers = new Dictionary<RuleSymbol, HashSet<RuleSymbol>>();

		foreach (var pair in _bodies)
			foreach (var node in NodeWalk.Descendants(pair.Value))
				if (node is Node.Call(var callee, _))
				{
					if (!callers.TryGetValue(callee, out var set))
						callers[callee] = set = [];

					set.Add(pair.Key);
				}

		return callers;
	}

	/// <summary>The rules that may reach <paramref name="rule"/> by calls, the rule itself among them.</summary>
	static HashSet<RuleSymbol> Reaching(RuleSymbol rule, Dictionary<RuleSymbol, HashSet<RuleSymbol>> callers)
	{
		var found   = new HashSet<RuleSymbol> { rule };
		var pending = new Stack<RuleSymbol>();

		pending.Push(rule);

		while (pending.Count > 0)
			if (callers.TryGetValue(pending.Pop(), out var next))
				foreach (var one in next)
					if (found.Add(one))
						pending.Push(one);

		return found;
	}

	void Guard(RuleSymbol rule, Node body, Dictionary<RuleSymbol, HashSet<RuleSymbol>> callers)
	{
		if (rule.Declaration is not { } declaration)
			return;

		// Said of the rule only where it is on a cycle through a recognizer that stands (Reentry): why it is read as
		// written there.
		if (declaration.Params.Count > 0)
		{
			Kept(rule, "it has parameters");

			return;
		}

		if (body is Node.Choice { Selection: not null })
		{
			Kept(rule, "it is a 'switch'");

			return;
		}

		var alternatives = Alternatives(body);
		var recursive    = new List<Recursive>();

		for (var i = 0; i < alternatives.Count; i++)
			if (Recursion(rule, i, alternatives[i]) is { } found)
				recursive.Add(found);

		var keys = recursive.Where(static one => one.Key is not null).Select(static one => one.Key!).Distinct().ToList();

		if (keys.Count == 0)
			return;

		if (!_standingNullable)
		{
			ComputeNullability();

			_standingNullable = true;
		}

		// Something read after the call back on at least one of them: where nothing is, the cut at once already reads
		// the rule (Reentry).
		if (recursive.All(static one => one.Key is null || one.Operands.Count == one.Head + 1))
			return;

		var prefixes = keys.Select(key => recursive.First(one => one.Key == key)).Select(static one => one.Operands.Take(one.Head).ToList()).ToList();
		var shown    = Shown(prefixes);

		// What is read depends on more than the text and the position: a value guard on the way or in a caller, or the
		// context. Read as written, as it always was, and told so by GRAM5021.
		var reaching = Reaching(rule, callers);

		// Declared by this grammar or by one it is built on: the type handed to the parse is not worked out yet.
		if (DeclaresContext())
		{
			Kept(rule, "the grammar declares a 'context', which a recognizer or a construction may read and write");

			return;
		}

		foreach (var caller in reaching)
			if (_bodies.TryGetValue(caller, out var read) &&
				NodeWalk.Descendants(read).Any(static node => node is Node.Guard or Node.Condition or Node.Choice { Selection: not null }))
			{
				Kept(rule, ReferenceEquals(caller, rule)
					? "it reads a 'when', a 'switch' or a condition, which may read more than the text and the position"
					: $"'{Authored(caller).Name}', which calls into it, reads a 'when', a 'switch' or a condition, which may read more than the text and the position");

				return;
			}

		// What the rule reads keeps its facts by node, and is not copied into several rules here.
		foreach (var node in NodeWalk.Descendants(body))
			if (node is Node.Bind or Node.Same or Node.Counted || node is Node.Repeat && _recoveries.ContainsKey(node))
			{
				Kept(rule, "it has a binding, a back-reference, a count or a 'recover', which keep facts the rule cannot be copied with");

				return;
			}

		// A value as the twin has it: built by every alternative, or by none. Built by some and not the rest, the rule is
		// refused as written (GRAM4008), and it is not rewritten here.
		var builds = alternatives.All(static one => one is Node.Construct);

		if (builds ? !_types.ContainsKey(rule) : NodeWalk.Descendants(body).Any(static node => node is Node.Construct))
		{
			Kept(rule, "some of its alternatives build a value and the rest do not");

			return;
		}

		// Built by none, and captures: the record of what its bases captured, the type made from its captures (§4.1 case 3).
		var record = !builds && !_types.ContainsKey(rule) && NodeWalk.Descendants(body).Any(static node => node is Node.Capture);

		// Built by none, a left recursion is only that record, and its steps only extend what the bases matched (§4.3).
		// A declared type then has nothing to build it from, and a capture in a step — the call back's own, or one after
		// it — nowhere to go: the twin has no value. Read as written, as it always was, and told so by GRAM5021.
		// A string has one without '=>', its seed and steps joined (§4.1 case 4), which the twin gives.
		if (!builds && _types.TryGetValue(rule, out var declared) && !IsText(declared))
		{
			Kept(rule, "it declares a type that no '=>' builds, and the rule without the recognizer has no value to give it (§4.3)");

			return;
		}

		if (!builds && recursive.Any(StepCaptures))
		{
			Kept(rule, "built by no '=>', it captures after the recognizer, and the rule without it, a left recursion, keeps only what its bases capture (§4.3)");

			return;
		}

		if (TwinRefusal(rule, alternatives, recursive) is { } refusal)
		{
			Refused(rule, declaration, prefixes, refusal + " (§4.3)");

			return;
		}

		// One rule for each set of prefixes that may stand together: past more than a few, the rule is not split.
		if (keys.Count > MostPrefixes)
		{
			Refused(rule, declaration, prefixes, $"it is read past {keys.Count} different prefixes, and a rule is split for at most {MostPrefixes}");

			return;
		}

		var how   = new Unfolding();
		var tests = new List<Node>();

		foreach (var prefix in prefixes)
			if (AnyStands(prefix, how) is { } test)
				tests.Add(test);

		// The readings of each prefix that move, the alternative as written after each: kept in every rule of the split,
		// as the alternatives 0.3.0 read before it came back to the rule where it stood.
		var moving = new Dictionary<int, List<List<Node>>>();

		foreach (var one in recursive)
			if (one.Key is not null)
				moving[one.Index] = Readings(new Node.Sequence([.. one.Operands.Take(one.Head)]), [[.. one.Operands.Skip(one.Head)]], [], [], how);

		// Where a prefix stands, a reading of it that moves is read only where it has more than one; and through a
		// forwarder, that reading would capture the forwarder's value beside the twin's own in one rule.
		var mixed = new HashSet<string>(keys.Where((_, at) => Mixed(new Node.Sequence(prefixes[at]), [])));

		if (how.Refusal is null && recursive.Any(one => one.Through is not null && one.Key is not null && mixed.Contains(one.Key)))
			how.Refusal = "the call back goes through a rule that forwards it, past a prefix that may be read both in a way that moves and in a way that stands";

		if (how.Refusal is { } why)
		{
			Refused(rule, declaration, prefixes, why);

			return;
		}

		Split(rule, alternatives, recursive, keys, tests, moving, mixed, builds, record);

		Told(new GramDiagnostic(
			Reentry.Reenters,
			$"'{rule.Name}' comes back to itself past {shown}, which may succeed without moving (docs/syntax.md §7.2). " +
			$"Where it does not move, '{rule.Name}' is read as the left recursion it is without {shown} (§4.3): as many " +
			"steps as what follows accepts, given back one at a time from the end. Where it moves, the rule is read as " +
			"it is written, and so is every way of reading it that moves where another stands.",
			declaration.At.Position,
			declaration.At.Length,
			GramSeverity.Info));
	}

	/// <summary>Why a rule that comes back to itself past a prefix that may stand is read as written: the first reason found.</summary>
	void Kept(RuleSymbol rule, string why)
	{
		if (!_standingKept.ContainsKey(rule))
			_standingKept[rule] = why;
	}

	/// <summary>The rule a message names: the one the author wrote where a split or a specialization made this one.</summary>
	RuleSymbol Authored(RuleSymbol rule)
	{
		return Written(_splitFrom.TryGetValue(rule, out var from) ? from : _lifted.TryGetValue(rule, out var lift) ? lift.Origin : rule);
	}

	/// <summary>A rule the rewrite cannot take, told so (GRAM5021, Information: the build cannot know that a recognizer ever stands).</summary>
	void Refused(RuleSymbol rule, Parsing.Decl.Rule declaration, IReadOnlyList<List<Node>> prefixes, string why)
	{
		_standingRefused.Add(rule);

		var shown = Shown(prefixes);

		Told(new GramDiagnostic(
			Reentry.Reenters,
			$"'{rule.Name}' comes back to itself past {shown}, which may succeed without moving (docs/syntax.md §7.2). " +
			$"Where it does not move, this is {StandingRefusedMarker}: {why}. The rule is read as it is " +
			"written there, and an entry of it deeper than the input left from that position, plus one, fails as an " +
			"alternative does, so every parse ends. Where its cycle is a chain — one call back for each of its rules, read " +
			"past one way, followed round the cycle by nothing or by something that always reads, and nothing else it calls " +
			"coming back to a rule that counts — the count adds at most the square of the input left to what a refusal costs " +
			"without it; where it is not, the rule is refused below (an error, GRAM5021), since a refusal could take time " +
			"that grows faster than any power of the input. " +
			$"Make the rule without {shown} one §4.3 accepts, or {Moving(prefixes, shown)}.",
			declaration.At.Position,
			declaration.At.Length,
			GramSeverity.Info));
	}

	/// <summary>Said once: a rule and the copies a specialization made of it say the same thing at the same place.</summary>
	void Told(GramDiagnostic diagnostic)
	{
		if (!_diagnostics.Contains(diagnostic))
			_diagnostics.Add(diagnostic);
	}

	/// <summary>
	/// Whether an alternative calls <paramref name="rule"/> on the left, either at once or past a prefix that may
	/// stand; the prefix's key tells prefixes apart, and is null for a call at once.
	/// </summary>
	Recursive? Recursion(RuleSymbol rule, int index, Node alternative)
	{
		var built = alternative as Node.Construct;

		if ((built?.Body ?? alternative) is not Node.Sequence(var operands))
			return null;

		for (var at = 0; at < operands.Count; at++)
		{
			var operand = operands[at];
			var head    = operand is Node.Capture(_, var captured) ? captured : operand;

			if (head is Node.Call(var called, var arguments) && ReferenceEquals(called, rule))
			{
				if (arguments.Count > 0)
					return null;

				if (at == 0)
					return new Recursive(index, 0, operands, built, null);

				var prefix = operands.Take(at).ToList();

				return Prefixed(prefix) ? new Recursive(index, at, operands, built, string.Join(" & ", prefix)) : null;
			}

			if (PrefixPart(operand, rule, []))
				continue;

			// The first thing that is no part of a prefix: past a prefix of recognizers, a call back through another
			// rule. Through one that only forwards what it calls, §4.3 makes it direct and the twin folds; through one
			// that does more, it does not, and the rule is told so.
			if (at == 0 || head is not Node.Call(var other, { Count: 0 }) || !Prefixed([.. operands.Take(at)]))
				return null;

			var key = string.Join(" & ", operands.Take(at));

			_forwarders ??= Forwarders();

			if (_forwarders.TryGetValue(other, out var sources) && sources.Contains(rule) &&
				(operand is not Node.Capture || other.Declaration?.Type is not null))
				return new Recursive(index, at, operands, built, key) { Through = other, Forwards = true };

			return LeftReaches(operand, rule) is not null ? new Recursive(index, at, operands, built, key) { Through = other } : null;
		}

		return null;
	}

	/// <summary>
	/// Whether the operands read before a call may be the prefix of a call back: a recognizer of the host among them, and
	/// nothing that does not stand or does more than read.
	/// </summary>
	bool Prefixed(IReadOnlyList<Node> prefix)
	{
		return Hosted(prefix) && prefix.All(part => PrefixPart(part, null, []));
	}

	/// <summary>
	/// Whether a node may be read before the call back as part of a prefix: it reads nothing but the text, records
	/// nothing, and may succeed without moving once recognizers are allowed to.
	/// </summary>
	bool PrefixPart(Node node, RuleSymbol? rule, HashSet<RuleSymbol> seen)
	{
		return MayStand(node) && Pure(node, rule, seen);
	}

	/// <summary>Whether a node reads only the text and does nothing else: no value, no binding, no hook, no call of <paramref name="rule"/>.</summary>
	bool Pure(Node node, RuleSymbol? rule, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Pure(node, rule, seen));

		switch (node)
		{
			case Node.External { HasValue: false, UsesContext: false, Stands: null }:
			case Node.Empty or Node.Element or Node.Literal or Node.Glue or Node.Behind:
				return true;

			case Node.Lookahead or Node.Sequence or Node.Atomic:
			case Node.Choice { Selection: null }:
			case Node.Repeat repeat when !_recoveries.ContainsKey(repeat):
				return node.Children.All(child => Pure(child, rule, seen));

			case Node.Call(var called, var arguments) when arguments.Count == 0 && !ReferenceEquals(called, rule):
				return !seen.Add(called) || _bodies.TryGetValue(called, out var body) && !_types.ContainsKey(called) && Pure(body, rule, seen);

			default:
				return false;
		}
	}

	/// <summary>Whether a node may succeed without moving where every recognizer may: nullable with the hosts.</summary>
	bool MayStand(Node node)
	{
		return FirstSets.Nullable(node, one => _mayStand.TryGetValue(one, out var may) && may, _boundBodies, hosts: true);
	}

	/// <summary>Whether a prefix reads a recognizer of the host, itself or through a rule it calls.</summary>
	bool Hosted(IEnumerable<Node> prefix)
	{
		return prefix.Any(part => NodeWalk.Descendants(part).Any(node => node is Node.External || node is Node.Call(var called, _) && _hosted.Contains(called)));
	}

	/// <summary>The most ways a prefix is read in: each is an alternative of its own in the rules the split makes.</summary>
	const int MostReadings = 32;

	/// <summary>Why the readings of a prefix cannot be told apart, where they cannot (<see cref="Readings"/>).</summary>
	sealed class Unfolding
	{
		public string? Refusal;
	}

	/// <summary>
	/// The readings of <paramref name="node"/>, in the order a parse tries them, each followed by every path of
	/// <paramref name="moved"/> where it moved and by every path of <paramref name="stood"/> where it ended where it
	/// began: a path is a sequence of operands, and the paths are the alternatives of a choice.
	/// </summary>
	/// <remarks>
	/// A recognizer has one reading, asked whether it moved (<see cref="Node.External.Moves"/>) or stood
	/// (<see cref="Node.External.Stands"/>); a choice's are its alternatives'; a sequence's, each reading of its first
	/// part followed, where that moved, by the rest as written, and where it stood, by the readings of the rest; a
	/// repetition's, the readings of its first turn, a turn that stands ending it as the reader ends one, and then none;
	/// an atomic group's, its first, asked whether it stands before it is read. A part that cannot stand is one reading
	/// that moves. Nothing is given up or put in another order, so a path that moved is followed by what 0.3.0 read after
	/// it, in the order 0.3.0 read it.
	/// </remarks>
	List<List<Node>> Readings(Node node, List<List<Node>> moved, List<List<Node>> stood, HashSet<RuleSymbol> seen, Unfolding how)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Readings(node, moved, stood, seen, how));

		if (how.Refusal is not null)
			return [];

		List<List<Node>> found;

		if (!MayStand(node))
			found = Then([node], moved);
		else
		{
			switch (node)
			{
				case Node.External external:
					// A site marked to read something cannot stand, so it never gets here; asked whether it stood, it
					// would throw where it did, in the very test meant to see it stand.
					if (external.Least > 0)
						throw new InvalidOperationException($"{external} is read as one that may stand.");

					found = [.. Then([external with { Moves = true }], moved), .. Then([external with { Stands = true }], stood)];

					break;

				case Node.Empty or Node.Literal { Text.Length: 0 }:
					found = [.. stood];

					break;

				case Node.Lookahead or Node.Behind or Node.Glue:
					found = Then([node], stood);

					break;

				case Node.Sequence(var parts):
					found = Sequence(parts, 0, moved, stood, seen, how);

					break;

				case Node.Choice { Selection: null } choice:
					found = [];

					foreach (var alternative in choice.Nodes)
						found.AddRange(Readings(alternative, moved, stood, seen, how));

					break;

				// One reading, the first of the body: whether that stands is asked of a look at the body's readings. Where
				// it moves, it is the first of the readings that move, which is how it is read there, so that nothing
				// before the call back may match nothing as the analyses see it either.
				case Node.Atomic(var body):
				{
					var test  = FirstStands(body, seen, how);
					var moves = Readings(body, [[]], [], seen, how);

					found = moves.Count == 0 ? [] : Then([NotStands(test), new Node.Atomic(Choice(moves))], moved);

					found.AddRange(Then([test], stood));

					break;
				}

				// The first turn's readings: one that moved goes on with the rest of the turns as written; one that stood
				// ends the repetition, as the reader ends it (counted as the fewest where it is short of them); and with no
				// turn asked for, no turn at all, last, as the greedy loop gives it.
				case Node.Repeat(var body, var least, var most) repeat when !_recoveries.ContainsKey(repeat):
				{
					if (most == 0)
					{
						found = [.. stood];

						break;
					}

					Node? rest = most == 1 ? null : new Node.Repeat(body, Math.Max(least - 1, 0), most - 1);

					var turn = rest is null ? moved : Then([rest], moved);

					found = least == 0
						? [.. Readings(body, turn, [], seen, how), .. stood]
						: Readings(body, turn, rest is null ? stood : Readings(rest, moved, stood, seen, how), seen, how);

					break;
				}

				// The rules on the way to this one, not every rule asked: a rule read twice in a prefix — the seam of trivia
				// woven after each of its parts, a wrapper written twice — is read in place each time.
				case Node.Call(var called, { Count: 0 }) when !seen.Contains(called) && _bodies.TryGetValue(called, out var body):
					seen.Add(called);

					found = Readings(body, moved, stood, seen, how);

					seen.Remove(called);

					break;

				default:
					how.Refusal = "whether what is read before the call back moves cannot be told of it";

					return [];
			}
		}

		if (found.Count > MostReadings)
		{
			how.Refusal = $"what is read before the call back can be read in more than {MostReadings} ways, and each is an alternative of its own";

			return [];
		}

		return found;
	}

	/// <summary>The readings of <paramref name="parts"/> from <paramref name="at"/> on (<see cref="Readings"/>).</summary>
	List<List<Node>> Sequence(IReadOnlyList<Node> parts, int at, List<List<Node>> moved, List<List<Node>> stood, HashSet<RuleSymbol> seen, Unfolding how)
	{
		if (at == parts.Count)
			return [.. stood];

		return Readings(parts[at], Then([.. parts.Skip(at + 1)], moved), Sequence(parts, at + 1, moved, stood, seen, how), seen, how);
	}

	/// <summary>Each path of <paramref name="next"/>, <paramref name="read"/> before it.</summary>
	static List<List<Node>> Then(IReadOnlyList<Node> read, List<List<Node>> next)
	{
		return [.. next.Select(path => (List<Node>)[.. read, .. path])];
	}

	/// <summary>
	/// A node that reads nothing and succeeds where some reading of <paramref name="prefix"/> ends where it began, or
	/// null where that cannot be told of it.
	/// </summary>
	Node? AnyStands(IReadOnlyList<Node> prefix, Unfolding how)
	{
		var paths = Readings(new Node.Sequence(prefix), [], [[]], [], how);

		if (how.Refusal is not null)
			return null;

		// Never: a prefix every reading of which moves where it is read.
		if (paths.Count == 0)
			return new Node.Lookahead(false, new Node.Empty());

		// Tests that read nothing, each with one answer: a choice of them is looked at, so that it answers once.
		return paths.Count == 1 ? Path(paths[0]) : new Node.Lookahead(true, new Node.Choice([.. paths.Select(Path)]));
	}

	/// <summary>
	/// A node that reads nothing and succeeds where the first reading of <paramref name="body"/> that matches ends where
	/// it began: some reading that stands, with every reading before it that moves refused.
	/// </summary>
	Node FirstStands(Node body, HashSet<RuleSymbol> seen, Unfolding how)
	{
		var moves = new Node.Empty();
		var stays = new Node.Empty();
		var paths = Readings(body, [[moves]], [[stays]], seen, how);
		var tests = new List<Node>();
		var fails = new List<Node>();

		foreach (var path in paths)
		{
			var read = path.Take(path.Count - 1).ToList();

			if (ReferenceEquals(path[^1], stays))
				tests.Add(Path([.. fails, .. read]));
			else
				fails.Add(new Node.Lookahead(false, Path(read)));
		}

		return tests.Count switch
		{
			0 => new Node.Lookahead(false, new Node.Empty()),
			1 => new Node.Lookahead(true, tests[0]),
			_ => new Node.Lookahead(true, new Node.Choice(tests)),
		};
	}

	/// <summary>Paths as one node: the one there is, or the choice of them.</summary>
	static Node Choice(List<List<Node>> paths)
	{
		return paths.Count == 1 ? Path(paths[0]) : new Node.Choice([.. paths.Select(Path)]);
	}

	/// <summary>
	/// Whether a prefix may be read both in a way that moves and in a way that stands at one position: a choice or a
	/// repetition that may stand, anywhere in it. A prefix of recognizers, lookaheads and atomic groups has one reading,
	/// which moves or stands; where it stands, no reading of it moves.
	/// </summary>
	bool Mixed(Node node, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Mixed(node, seen));

		if (!MayStand(node))
			return false;

		return node switch
		{
			Node.Sequence(var parts)                     => parts.Any(part => Mixed(part, seen)),
			Node.Choice or Node.Repeat                   => true,
			Node.Call(var called, _) when seen.Add(called) => _bodies.TryGetValue(called, out var body) && Mixed(body, seen),
			_                                            => false,
		};
	}

	/// <summary>A path as one node: nothing, its one operand, or the sequence of them.</summary>
	static Node Path(IReadOnlyList<Node> path)
	{
		return path.Count switch
		{
			0 => new Node.Empty(),
			1 => path[0],
			_ => new Node.Sequence(path),
		};
	}

	/// <summary>
	/// Why the twin — the rule with every prefix that may stand taken off — is not a left recursion §4.3 folds, in its
	/// words, or null where it is.
	/// </summary>
	string? TwinRefusal(RuleSymbol rule, IReadOnlyList<Node> alternatives, IReadOnlyList<Recursive> recursive)
	{
		var bases = alternatives.Where((_, i) => recursive.All(one => one.Index != i)).ToList();

		// Through a forwarder, each rule it forwards other than this one is a base of the twin, as §4.3 makes it.
		foreach (var one in recursive)
			if (one is { Forwards: true, Through: { } forwarder } && _forwarders is { } forwards && forwards.TryGetValue(forwarder, out var sources))
				foreach (var source in sources)
					if (!ReferenceEquals(source, rule))
						bases.Add(new Node.Sequence([new Node.Call(source, []), .. one.Operands.Skip(one.Head + 1)]));

		// The way back first: where the call back goes through a rule that does more than forward it, that rule is what
		// a reader can change, and "no alternative to start from" is only what is left of this one without it.
		if (recursive.FirstOrDefault(static one => one.Through is not null && !one.Forwards) is { Through: { } indirect })
			return $"the call back goes through '{indirect.Name}', which does more than forward what it calls";

		if (bases.Count == 0)
			return "it has no alternative to start from";

		if (alternatives.Any(one => BoundOn(one) is not null))
			return "it states strengths ('<<', '>>', §4.3.1), and a rule past a prefix is not climbed";

		var steps = recursive.Where(static one => one.Operands.Count > one.Head + 1).Select(static one => new Node.Sequence([.. one.Operands.Skip(one.Head + 1)])).ToList();

		foreach (var step in steps)
		{
			if (EndsWith(step, rule) || EndsThrough(step, rule) is not null)
				return "an alternative is recursive on both sides";

			if (IsNullable(step))
				return "a step may read nothing";
		}

		// A base that reaches the rule again before it has read anything, a recognizer that may stand counted as reading
		// nothing: there the twin reaches itself on the left through another rule.
		foreach (var one in bases)
			if (LeftReaches(one, rule) is { } through)
				return $"the call back goes through '{through.Name}', which does more than forward what it calls";

		return null;
	}

	/// <summary>Whether a recursive alternative captures in its step: the call back itself, or what is read after it.</summary>
	static bool StepCaptures(Recursive one)
	{
		return one.Operands.Skip(one.Head).Any(static operand => NodeWalk.Descendants(operand).Any(static node => node is Node.Capture));
	}

	/// <summary>
	/// The rule through which a base reaches <paramref name="rule"/> before it has read anything, a recognizer that may
	/// stand counted as reading nothing, or null where it does not.
	/// </summary>
	RuleSymbol? LeftReaches(Node start, RuleSymbol rule)
	{
		var seen    = new HashSet<RuleSymbol>();
		var pending = new Stack<(Node Node, RuleSymbol? Through)>();

		pending.Push((start, null));

		while (pending.Count > 0)
		{
			var (node, through) = pending.Pop();

			switch (node)
			{
				case Node.Call(var called, _):
					if (ReferenceEquals(called, rule))
						return through ?? called;

					if (seen.Add(called) && _bodies.TryGetValue(called, out var body))
						pending.Push((body, through ?? called));

					break;

				case Node.Sequence(var nodes):
					foreach (var child in nodes)
					{
						pending.Push((child, through));

						if (!MayStand(child))
							break;
					}

					break;

				case Node.Choice or Node.Capture or Node.Bind or Node.Counted or Node.Construct or Node.Atomic or Node.Marked or Node.Repeat or Node.Lookahead:
					foreach (var child in node.Children)
						pending.Push((child, through));

					break;

				// The opener, then the body where the opener may stand; not the role pattern, read only after a
				// line break.
				case Node.Block block:
					pending.Push((block.Opener, through));

					if (MayStand(block.Opener))
						pending.Push((block.Body, through));

					break;
			}
		}

		return null;
	}

	/// <summary>
	/// The rule split: one rule for each set of prefixes that may stand together at the entry, each the rule with those
	/// prefixes taken off, and the rule itself a dispatch on which of them stand.
	/// </summary>
	void Split(RuleSymbol rule, IReadOnlyList<Node> alternatives, IReadOnlyList<Recursive> recursive, IReadOnlyList<string> keys, IReadOnlyList<Node> tests,
		Dictionary<int, List<List<Node>>> moving, HashSet<string> mixed, bool builds, bool record)
	{
		var sets     = 1 << keys.Count;
		var parts    = new RuleSymbol[sets];
		var inline   = new Node[sets];
		var forwards = _forwarders ??= Forwarders();

		// A record is not split into rules: each would be a type of its own, made from its own captures, and the rule's
		// would be made from none. Its twin is folded in place instead, which for a record is the whole of the fold — its
		// steps capture nothing, so there is nothing to hand from one to the next — and the type is made from the
		// captures of the rule as it always was.
		for (var set = 0; set < sets; set++)
			parts[set] = record
				? new RuleSymbol(rule.Name + "_Standing", rule.Namespace, rule.Declaration)
				: Made(rule, keys.Count == 1 ? set == 0 ? "_Plain" : "_Left" : $"_Stood{set}");

		for (var set = 0; set < sets; set++)
		{
			var made  = parts[set];
			var built = new List<Node>();

			for (var i = 0; i < alternatives.Count; i++)
			{
				var one = recursive.FirstOrDefault(each => each.Index == i);

				// A base, as it is: the rule that reads where nothing stands keeps the nodes the passes before know.
				if (one is null)
				{
					built.Add(set == 0 ? alternatives[i] : CloneAndRewrite(alternatives[i], NoTargets, [], "Standing"));

					continue;
				}

				// The readings of the prefix that move, in every rule of the split: the alternative as written after each,
				// the call back a call from a later position. Where the prefix also stands, 0.3.0 read these before it came
				// back to the rule there, and they are the bases of the loop as much as the rule's own.
				var stands = one.Key is null || (set & (1 << IndexOf(keys, one.Key))) != 0;

				if (moving.TryGetValue(i, out var paths) && (!stands || mixed.Contains(one.Key!)))
					foreach (var path in paths)
						built.Add(Rebuilt(one, [.. path.Select(node => CloneAndRewrite(node, NoTargets, [], "Standing"))]));

				// Where it stands, a turn of the loop: the call back is this rule's own, at once.
				if (!stands)
					continue;

				// One with nothing after the call reads only what the entry it came back to reads, and is left out.
				if (one.Operands.Count == one.Head + 1)
					continue;

				// Through a forwarder: the alternative as §4.3 makes it direct, one for each rule it forwards, the call
				// back to this rule's own.
				if (one.Through is not null)
				{
					var twin = Rebuilt(one, [.. one.Operands.Skip(one.Head).Select(node => CloneAndRewrite(node, NoTargets, [], "Standing"))]);

					foreach (var each in Distribute(rule, twin, forwards))
						built.Add(Retargeted(each, rule, made));

					continue;
				}

				var head = one.Operands[one.Head] is Node.Capture(var name, _)
					? (Node)new Node.Capture(name, new Node.Call(made, []))
					: new Node.Call(made, []);

				built.Add(Rebuilt(one, [head, .. one.Operands.Skip(one.Head + 1).Select(node => CloneAndRewrite(node, NoTargets, [], "Standing"))]));
			}

			if (record)
			{
				inline[set] = Folded(built, made);

				_folded.Add(rule);

				continue;
			}

			_bodies[made] = built.Count == 1 ? built[0] : new Node.Choice(built);
			_standing.Add(made);
		}

		// The bodies changed: what stands, what reads a recognizer, what forwards and what is nullable is asked again.
		_standingNullable = false;
		_forwarders       = null;

		Standing();

		var dispatch = new List<Node>();

		for (var set = sets - 1; set >= 0; set--)
		{
			var leads = new List<Node>();

			for (var key = 0; key < keys.Count; key++)
				leads.Add((set & (1 << key)) != 0 ? CloneAndRewrite(tests[key], NoTargets, [], "Standing") : NotStands(tests[key]));

			dispatch.Add(record ? new Node.Sequence([.. leads, inline[set]])
				: builds ? new Node.Construct(new Node.Sequence([.. leads, new Node.Capture("item0", new Node.Call(parts[set], []))]), new Construction.Operand("item0"))
				: new Node.Sequence([.. leads, new Node.Call(parts[set], [])]));
		}

		_splitWritten[rule] = _bodies[rule];
		_bodies[rule]       = new Node.Choice(dispatch);

		static int IndexOf(IReadOnlyList<string> keys, string key)
		{
			for (var i = 0; i < keys.Count; i++)
				if (keys[i] == key)
					return i;

			return -1;
		}
	}

	/// <summary>
	/// The alternatives of a record's twin, folded as §4.3 folds a left recursion: the ones that begin with the call back
	/// to <paramref name="twin"/> are the steps of a loop after the rest.
	/// </summary>
	static Node Folded(IReadOnlyList<Node> alternatives, RuleSymbol twin)
	{
		var bases = new List<Node>();
		var steps = new List<Node>();

		foreach (var alternative in alternatives)
			if (Tail(alternative, twin) is var (step, _))
				steps.Add(step);
			else
				bases.Add(alternative);

		var start = bases.Count == 1 ? bases[0] : new Node.Choice(bases);

		return steps.Count == 0 ? start : new Node.Sequence([start, StandingLoop(steps.Count == 1 ? steps[0] : new Node.Choice(steps))]);
	}

	/// <summary>An alternative whose leading call is to <paramref name="rule"/>, that call made to <paramref name="made"/>.</summary>
	static Node Retargeted(Node alternative, RuleSymbol rule, RuleSymbol made)
	{
		var built = alternative as Node.Construct;

		if ((built?.Body ?? alternative) is not Node.Sequence(var operands))
			return alternative;

		Node head = operands[0] switch
		{
			Node.Capture(var name, Node.Call(var called, _)) when ReferenceEquals(called, rule) => new Node.Capture(name, new Node.Call(made, [])),
			Node.Call(var called, _) when ReferenceEquals(called, rule)                         => new Node.Call(made, []),
			var other                                                                           => other,
		};

		if (ReferenceEquals(head, operands[0]))
			return alternative;

		Node body = new Node.Sequence([head, .. operands.Skip(1)]);

		return built is null ? body : built with { Body = body };
	}

	/// <summary>The alternative a recursive one was, its operands replaced, its <c>=&gt;</c> kept.</summary>
	static Node Rebuilt(Recursive one, IReadOnlyList<Node> operands)
	{
		Node body = new Node.Sequence(operands);

		return one.Built is { } built ? new Node.Construct(body, built.How) : body;
	}

	/// <summary>The test that a prefix does not stand: a recognizer asked so, or the negation of the whole test.</summary>
	Node NotStands(Node test)
	{
		return test is Node.External { Stands: true } external
			? external with { Stands = false }
			: new Node.Lookahead(false, CloneAndRewrite(test, NoTargets, [], "Standing"));
	}

	/// <summary>What a prefix is read as, the way the grammar writes it: its parts but the trivia woven after them.</summary>
	string Spelled(IReadOnlyList<Node> prefix)
	{
		return string.Join(" & ", prefix.Where(part => !Seam(part)).Select(static part => part.ToString()));
	}

	/// <summary>Whether a part of a prefix is the trivia woven after the one before it (§4.5), which the author did not write.</summary>
	bool Seam(Node part)
	{
		return part is Node.Call(var called, _) && _model.Trivia.Values.Contains(called);
	}

	/// <summary>The prefixes of a rule as the grammar writes them, each quoted, for a message to name.</summary>
	string Shown(IReadOnlyList<List<Node>> prefixes)
	{
		var spelled = new List<string>();

		foreach (var prefix in prefixes)
			if (Spelled(prefix) is { Length: > 0 } text && !spelled.Contains(text))
				spelled.Add(text);

		// A text with a quote of its own in it (?!'#') is quoted with the other kind.
		return spelled.Count == 0 ? "what is read before the call back" : string.Join(" and ", spelled.Select(static text => Quoted(text)));
	}

	static string Quoted(string text)
	{
		return text.Contains('\'') && !text.Contains('"') ? $"\"{text}\"" : $"'{text}'";
	}

	/// <summary>
	/// What the author can do so that the prefixes always move, said of what they are: the recognizers of the host
	/// that decide it, which a prefix reads once it has them. An optional element, a lookahead or a repetition that may
	/// match nothing is not one of them: the prefix moves where a recognizer beside it does.
	/// </summary>
	string Moving(IReadOnlyList<List<Node>> prefixes, string shown)
	{
		var hosts   = new List<string>();
		var through = false;

		foreach (var prefix in prefixes)
			foreach (var part in prefix.Where(part => !Seam(part)))
			{
				var found = new List<string>();

				HostCode(part, found, []);

				through |= part is not Node.External && found.Count > 0;

				foreach (var name in found)
					if (!hosts.Contains(name))
						hosts.Add(name);
			}

		if (hosts.Count == 0)
			return $"let {shown} always read something";

		var named = string.Join(" and ", hosts.Select(static name => $"'{name}'"));

		return through ? $"let the host code it reads, {named}, always move" : $"let {named} always move";
	}

	/// <summary>
	/// The recognizers of the host a node reads where it must: not under an element that may be skipped, and not in a
	/// lookahead, which reads nothing.
	/// </summary>
	void HostCode(Node node, List<string> found, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
		{
			DeepStack.Run(() =>
			{
				HostCode(node, found, seen);

				return true;
			});

			return;
		}

		switch (node)
		{
			case Node.External external:
				found.Add("@" + external.Name);

				break;

			case Node.Repeat { Min: 0 } or Node.Lookahead:
				break;

			case Node.Call(var called, { Count: 0 }):
				if (seen.Add(called) && _bodies.TryGetValue(called, out var body))
					HostCode(body, found, seen);

				break;

			default:
				foreach (var child in node.Children)
					HostCode(child, found, seen);

				break;
		}
	}

	/// <summary>A rule made beside <paramref name="rule"/>, of its type and its trivia, named after it.</summary>
	RuleSymbol Made(RuleSymbol rule, string suffix)
	{
		var name = rule.Name + suffix;

		while (_rules.Exists(one => one.Namespace == rule.Namespace && one.Name == name))
			name += "_";

		var made = new RuleSymbol(name, rule.Namespace, rule.Declaration);

		_rules.Add(made);

		if (_types.TryGetValue(rule, out var type))
			_types[made] = type;

		if (_trivia.TryGetValue(rule, out var trivia))
			_trivia[made] = trivia;

		var origin = _lifted.TryGetValue(rule, out var outer) ? outer.Origin : rule;

		_lifted[made] = new Lift(rule, origin, Transparent: false);

		_splitFrom[made] = rule;

		return made;
	}
}
