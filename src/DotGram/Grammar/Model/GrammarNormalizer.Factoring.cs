using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

sealed partial class GrammarNormalizer
{
	/// <summary>Shares committed token prefixes after lexical splitting has succeeded.</summary>
	internal static void FactorCommittedPrefixes(
		RecognitionGraph source, IReadOnlyList<RuleSymbol> rules,
		Dictionary<RuleSymbol, Node> bodies,
		Dictionary<RuleSymbol, IReadOnlyList<ResultMember>> results)
	{
		if (source.Recoveries.Count != 0)
			return;

		foreach (var rule in rules)
		{
			// These rules attach metadata to particular alternatives. Keep their shape.
			if (rule.GivesBack || source.Folds.ContainsKey(rule) || source.Climbing.ContainsKey(rule))
				continue;

			var body = bodies[rule];
			if (NodeWalk.Descendants(body).Any(source.Powers.ContainsKey))
				continue;

			var rewritten = Walk(body, top: true);
			if (ReferenceEquals(body, rewritten))
				continue;

			bodies[rule] = rewritten;
			var slots = CaptureLayout.Of(rewritten,
				called => source.Types.ContainsKey(called) ||
					source.Results.TryGetValue(called, out var members) && members.Count != 0).Slots;
			results[rule] = results[rule].Select(member => member with
			{
				Slots = slots.Where(slot => member.Takes(slot.Name)).Select(slot => slot.Index).ToList(),
			}).ToList();
		}

		// `top` where the choice is the rule's body. Runs are folded only there: a fold leaves
		// a run's alternatives behind its head, and the alternatives of a rule are found at the
		// top of its body or behind one head at the end of it (Fold.Of) — a choice nested behind
		// a head of its own is a layout the rest of the compiler does not have. Behind a head,
		// only a choice all of whose alternatives begin alike is folded, which joins that head.
		Node Walk(Node node, bool top = false)
		{
			if (node is Node.Choice { Selection: not null }) return node;
			if (node is Node.Sequence(var sequence))
			{
				var changed = sequence.Select(part => Walk(part)).ToList();
				return changed.Where((part, i) => !ReferenceEquals(part, sequence[i])).Any()
					? Sequence(changed) : node;
			}

			// Preserve the established layout: one shared head followed by a choice
			// of constructions. Nested groups of factories require a different layout.
			if (node is not Node.Choice(var alternatives) || alternatives.Count < 2)
				return node;

			// An alternative that is not a construction is one the fold over characters has
			// already made: a head and a choice of constructions behind it. Its choice begins
			// alike again where every construction in it reads the same capture first — the
			// three `new`s of an expression each read a type — and is folded as any choice
			// behind a head is. Runs are not gathered across such an alternative.
			if (alternatives.Any(one => one is not Node.Construct))
			{
				var walked = alternatives.Select(one => one is Node.Construct ? one : Walk(one)).ToList();

				return walked.Where((one, i) => !ReferenceEquals(one, alternatives[i])).Any()
					? ((Node.Choice)node).Rebuild(walked)
					: node;
			}

			// The alternatives that begin alike, gathered into runs: all of them where all do,
			// and otherwise every run of them (Q7.1's C, docs/internal/design/shared-beginnings-over-kinds-
			// 2026-09-18.md §4). A run keeps the order of its members and takes the place of its
			// first. An alternative between two members that does not join them is passed over
			// only where it cannot begin as they do and cannot match nothing — then no input
			// both it and the later member can read, and moving the member ahead of it changes
			// no answer; any other stops the run there.
			var used   = new bool[alternatives.Count];
			var folded = new List<Node>();
			var moved  = false;

			// Each alternative's parts once: a choice of T-SQL has a hundred alternatives, and the
			// runs are asked about every pair of them.
			var split = new IReadOnlyList<Node>[alternatives.Count];
			for (var one = 0; one < alternatives.Count; one++)
				split[one] = Parts(alternatives[one]);

			for (var at = 0; at < alternatives.Count; at++)
			{
				if (used[at])
					continue;

				used[at] = true;

				var lead    = split[at];
				var run     = new List<int> { at };
				var between = new List<int>();

				for (var next = at + 1; next < alternatives.Count && lead.Count > 1; next++)
				{
					if (used[next])
						continue;

					var parts = split[next];

					if (parts.Count > 1 && Shareable(lead[0], parts[0]) &&
						between.All(passed => Apart(split[passed][0], lead[0])))
					{
						run.Add(next);
						used[next] = true;
					}
					else
						between.Add(next);
				}

				if (run.Count < 2)
				{
					folded.Add(alternatives[at]);

					continue;
				}

				var take = lead.Count - 1;
				foreach (var member in run.Skip(1))
				{
					var other = split[member];
					var shared = 0;
					while (shared < take && shared < other.Count - 1 &&
						Shareable(lead[shared], other[shared]))
						shared++;
					take = shared;
				}

				var tails = new List<Node>();
				foreach (var member in run)
				{
					Splits(alternatives[member], take, out var how, out _, out var tail);
					tails.Add(new Node.Construct(tail!, how!));
				}
				Splits(alternatives[at], take, out _, out var head, out _);
				folded.Add(Sequence([head, new Node.Choice(tails)]));
				moved = true;
			}

			return !moved || folded.Count > 1 && !top
				? node
				: folded.Count == 1 ? folded[0] : ((Node.Choice)node).Rebuild(folded);
		}

		// Whether an alternative beginning with `one` can be passed over by alternatives that
		// begin with `lead`: over kinds each is a test of one token, and two tests that admit no
		// kind in common never read the same token — nor does either match nothing. Anything
		// else, a call or a test of every kind, is not shown apart and is not passed over.
		static bool Apart(Node one, Node lead)
		{
			if (one is Node.Capture(_, var captured))
				return Apart(captured, lead);

			if (lead is Node.Capture(_, var led))
				return Apart(one, led);

			return Kinds(one) is { } these && Kinds(lead) is { } those &&
				!these.Any(a => those.Any(b => a.From <= b.To && b.From <= a.To));

			static IReadOnlyList<CharRange>? Kinds(Node node)
			{
				return node switch
				{
					Node.Literal { Text.Length: 1, IgnoreCase: false } literal => [new CharRange(literal.Text[0], literal.Text[0])],
					Node.Element { IsNegated: false, Ranges.Count: > 0, Categories.Count: 0, References.Count: 0 } element => element.Ranges,
					_ => null,
				};
			}
		}

		static Node Sequence(IReadOnlyList<Node> parts)
		{
			return new Node.Sequence(parts.SelectMany(part =>
				part is Node.Sequence(var nested) ? nested : new[] { part }).ToList());
		}

		// Only identical bindings may survive together: never rewrite user C# names.
		// A token rule commits its answer unless explicitly marked as giving back.
		static bool Shareable(Node one, Node other)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Shareable(one, other));

			return (one, other) switch
			{
				(Node.Capture(var a, var x), Node.Capture(var b, var y)) =>
					a == b && Shareable(x, y),
				(Node.Call(var a, { Count: 0 }), Node.Call(var b, { Count: 0 })) =>
					ReferenceEquals(a, b) && !a.GivesBack,
				(Node.Literal, Node.Literal) or (Node.Element, Node.Element) => SameShape(one, other),
				_ => false,
			};
		}
	}

	/// <summary>
	/// Reads a shared leading operand once instead of once per alternative, where doing so
	/// cannot be seen from the outside.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Ordered choice is not obliged to be spelled with a common prefix shared, and the
	/// author who does not share it writes the same language and gets a different parser:
	/// every alternative after the first reads the prefix again, and the doubling compounds
	/// through nesting. Making the author write for the machine is what a generator is for
	/// avoiding, so the fold is done here.
	/// </para>
	/// <para>
	/// <b>Only where it is invisible.</b> <c>A &amp; X | A &amp; Y</c> and <c>A &amp; (X |
	/// Y)</c> are the same grammar exactly when <c>A</c> has one reading where it stands.
	/// Where it has several the two prefer different ones: the alternatives prefer a shorter
	/// reading of <c>A</c> that lets a tail fit, and the folded form takes <c>A</c>'s own
	/// reading and then chooses. That is not a subtlety about performance, it decides which
	/// alternative matched and so which <c>=&gt;</c> runs. <see cref="Determinism"/> is the
	/// proof, and where it does not reach, nothing is folded and <c>GRAM4016</c> is left to
	/// say so to the author, whose choice it then is.
	/// </para>
	/// <para>
	/// <b>After the checks, and before nothing.</b> The grammar is checked as it was
	/// written — a <c>=&gt;</c> is refused anywhere but on an alternative of the rule, and
	/// the folded shape puts one after a shared head, which the author may not write and the
	/// compiler may. Then the results are computed again, because a fold drops a duplicate
	/// capture and the numbering of the slots is what the emitter will lay out from.
	/// </para>
	/// </remarks>
	void Factor()
	{
		// A recovery is a decision about a shape, and this moves the shape. Left out of the
		// first cut rather than reasoned about carelessly.
		if (_recoveries.Count > 0)
			return;

		var graph  = Provisional();
		var follow = FollowSets.Of(graph);
		var folded = false;

		foreach (var rule in _rules)
		{
			if (!_bodies.TryGetValue(rule, out var body) ||
				!follow.TryGetValue(rule, out var after))
				continue;

			// What this rule's own guards can see, for the commit decision below: a
			// residue folded inside a capture one of them names is a residue whose
			// choice of factory a guard can read back, and it is left uncommitted.
			_guardNamed  = GuardNamed(body);
			_insideNamed = false;

			// A rule whose alternatives all hand on the same capture is written with one `=>`
			// outside the choice, and `CollapseTransparent` makes that shape out of a
			// forwarding rule whether anyone wrote it or not. Given to each alternative
			// instead it says the same thing, and says it where an alternative can be
			// replaced by the body it would have called.
			//
			// A rule's body and nowhere else. An alternative that is itself a choice — which
			// is what collapsing a forwarding rule into one alternative leaves — would become
			// a choice of constructions nested inside the choice above it, and the
			// alternatives of a rule are the ones at the top: nothing would ever give those
			// constructions a factory. Distributing there is not a fold that does not pay, it
			// is a shape the rest of the compiler does not have.
			var given = Given(body) ?? body;
			var rewritten = Folded(given, after, graph, rule);

			// The distribution on its own is a rearrangement worth nothing, so it is kept
			// only where the fold that follows it took.
			if (ReferenceEquals(rewritten, given))
				continue;

			_bodies[rule] = rewritten;
			folded        = true;
		}

		if (folded)
			ComputeResults();
	}

	/// <summary>
	/// Puts a rule's body where a bare pass-through call to it stood, so that a prefix one
	/// call down becomes a prefix the fold can see.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The shape that motivated left-factoring is not two alternatives sharing an operand.
	/// It is one alternative whose prefix <em>is</em> the other alternative, a call down:
	/// </para>
	/// <code>
	/// Primary   = … | c: Call | r: Reference | …
	/// Call      = target: Reference &amp; '(' &amp; … &amp; ')' =&gt; …
	/// Reference = …
	/// </code>
	/// <para>
	/// Every bare reference is read twice — once inside the `Call` that then fails for want
	/// of a bracket, once as itself — and references are most of what a grammar is made of.
	/// Nothing about the two alternatives says so where they are written; what says it is
	/// `Call`'s own first operand.
	/// </para>
	/// <para>
	/// So the alternative that only passes the call's value along is replaced by the body it
	/// would have called. That is an equality, not an approximation: the alternative built
	/// the rule's value out of the callee's value and nothing else, and the callee's body
	/// builds the callee's value. Then the prefix is a prefix where the fold can see it, and
	/// the fold decides on its own terms whether sharing it is invisible.
	/// </para>
	/// <para>
	/// Both alternatives have to be pass-throughs of a call, the two rules and this one have
	/// to declare the same type — the value travels from one to the other unchanged — and
	/// nothing the body captures may already be captured elsewhere in this rule, since after
	/// this it is captured here.
	/// </para>
	/// </remarks>
	Node Inlined(Node node, RuleSymbol owner)
	{
		if (node is not Node.Choice(var alternatives) { Selection: null })
			return node;

		List<Node>? rewritten = null;

		for (var at = 0; at + 1 < alternatives.Count; at++)
		{
			if (!Reaching(alternatives[at], out var longer) ||
				!Reaching(alternatives[at + 1], out var shorter) ||
				!Opens(longer, shorter, owner, out var head, out var name))
				continue;

			rewritten ??= [.. alternatives];

			rewritten[at]     = CloneBody(_bodies[longer], NoTargets, [], owner.Name);
			rewritten[at + 1] = new Node.Construct(head, new Construction.Expression("(" + name + ")"));

			// Where either call stood for a collapsed forwarding rule, what replaces it does.
			if (alternatives[at] is Node.Construct(Node.Capture(_, var longerCall), _))
				CarryFrames(longerCall, rewritten[at]);

			if (alternatives[at + 1] is Node.Construct(Node.Capture(_, var shorterCall), _))
				CarryFrames(shorterCall, rewritten[at + 1]);

			// One pair per choice. A second would be looking at alternatives this one has
			// just replaced, and the fold that follows is what makes anything of either.
			break;
		}

		return rewritten is null ? node : new Node.Choice(rewritten);
	}

	/// <summary>
	/// The one name an expression hands straight back, or null where it does anything else.
	/// </summary>
	/// <remarks>
	/// <c>@(c)</c> arrives here as the text <c>(c)</c> — the parentheses belong to the
	/// notation that introduced the C#, not to the C#, and they are kept because what is
	/// emitted is the text as written. So the brackets come off before the name is compared,
	/// as many layers as there are.
	/// </remarks>
	string? Handed(string text)
	{
		return _language.SoleName(text, SoleNameRule.WrappingBrackets);
	}

	/// <summary>Whether every alternative captures the one name the choice hands on.</summary>
	static bool Handing(IReadOnlyList<Node> alternatives, string name)
	{
		if (alternatives.Count < 2)
			return false;

		foreach (var one in alternatives)
			if (one is not Node.Capture(var captured, _) ||
				!string.Equals(captured, name, StringComparison.Ordinal))
				return false;

		return true;
	}

	/// <summary>
	/// The rule an alternative does nothing with but call and hand on, or false where it
	/// does anything else.
	/// </summary>
	bool Reaching(Node alternative, out RuleSymbol called)
	{
		called = null!;

		return alternative is Node.Construct(
				Node.Capture(var name, Node.Call(var rule, { Count: 0 })),
				Construction.Expression(var text, _)) &&
			string.Equals(Handed(text), name, StringComparison.Ordinal) &&
			(called = rule) is not null;
	}

	/// <summary>
	/// Whether one rule's body opens with a call to the other, and everything else this
	/// needs is true of them.
	/// </summary>
	bool Opens(RuleSymbol longer, RuleSymbol shorter, RuleSymbol owner, out Node head, out string name)
	{
		head = null!;
		name = "";

		if (ReferenceEquals(longer, shorter) ||
			_folds.ContainsKey(longer) ||
			longer.Declaration is null ||
			!_bodies.TryGetValue(longer, out var body) ||
			!_types.TryGetValue(owner, out var mine) ||
			!_types.TryGetValue(longer, out var his) ||
			!_types.TryGetValue(shorter, out var hers) ||
			!string.Equals(mine, his, StringComparison.Ordinal) ||
			!string.Equals(mine, hers, StringComparison.Ordinal))
			return false;

		var inner = body is Node.Construct(var built, _) ? built : body;

		if (inner is not Node.Sequence(var parts) ||
			parts.Count < 2 ||
			parts[0] is not Node.Capture(var opening, Node.Call(var first, { Count: 0 })) ||
			!ReferenceEquals(first, shorter))
			return false;

		// After this the callee's captures are this rule's, so a name it uses must not
		// already mean something else here.
		var taken = new HashSet<string>(StringComparer.Ordinal);

		foreach (var node in NodeWalk.Descendants(_bodies[owner]))
			if (node is Node.Capture(var used, _))
				taken.Add(used);

		foreach (var node in NodeWalk.Descendants(body))
			if (node is Node.Capture(var used, _) && taken.Contains(used) &&
				!string.Equals(used, opening, StringComparison.Ordinal))
				return false;

		head = parts[0];
		name = opening;

		return true;
	}

	/// <summary>
	/// A body written as one construction over a choice, given to each alternative instead —
	/// or null where it is not that shape.
	/// </summary>
	/// <remarks>
	/// The choice given out is the one the construction stood over, and keeps what it stood for
	/// where a collapsed forwarding rule made it (<see cref="CarryFrames"/>).
	/// </remarks>
	Node.Choice? Given(Node body)
	{
		if (body is not Node.Construct(Node.Choice(var shared) { Selection: null } choice, Construction.Expression(var text, _) how) ||
			Handed(text) is not { } handed ||
			!Handing(shared, handed))
			return null;

		var given = new Node.Choice([.. shared.Select(one => (Node)new Node.Construct(one, how))]);

		CarryFrames(choice, given);

		return given;
	}

	/// <summary>The graph as it stands, for the sets this pass reasons with.</summary>
	/// <remarks>
	/// FIRST and FOLLOW are asked of the grammar before the fold and used to decide it,
	/// which is sound in the direction it matters: a fold rearranges the inside of a choice
	/// and changes nothing about what can follow that choice, so what these say about the
	/// position is what they would still say afterwards.
	/// </remarks>
	RecognitionGraph Provisional()
	{
		return new(_rules, _bodies, _nullable, _results, _types, [], _publications, _diagnostics)
		{
			Language = _language,
			Folds = _folds,
			Trivia = _trivia,
			Recoveries = _recoveries,
			Says = _says,
			Climbing = _climbing,
			Powers = _powers,
			Ceilings = _ceilings,
			NarrowsSeamStops = _seamStops,
		};
	}

	/// <summary>This node with every choice inside it folded where one can be.</summary>
	Node Folded(Node node, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol owner)
	{
		switch (node)
		{
			case Node.Choice(var alternatives):
			{
				var inner = Each(alternatives, following, graph, owner, sequence: false) ?? alternatives;
				if (node is Node.Choice { Selection: not null } selected) return Instead(node, selected.Rebuild(inner));

				// An alternative that only hands on a call is replaced by the body it would
				// have called, but only where the fold then takes: on its own it duplicates
				// a body and saves nothing, so an inline that does not lead to a shared
				// operand is put back.
				if (Inlined(new Node.Choice(inner), owner) is Node.Choice(var opened) &&
					Share(opened, following, graph, owner) is var wider &&
					(wider is not Node.Choice(var kept) || kept.Count < opened.Count))
					return Instead(node, wider);

				return Instead(node, Share(inner, following, graph, owner));
			}

			case Node.Sequence(var parts):
			{
				var inner = Each(parts, following, graph, owner);

				return inner is null ? node : Instead(node, new Node.Sequence(inner));
			}

			case Node.Capture(var name, var body):
			{
				var outer = _insideNamed;

				_insideNamed = outer || _guardNamed is null || _guardNamed.Contains(name);

				var inner = Folded(body, following, graph, owner);

				_insideNamed = outer;

				return ReferenceEquals(inner, body) ? node : Instead(node, new Node.Capture(name, inner));
			}

			case Node.Construct(var body, var how):
			{
				var inner = Folded(body, following, graph, owner);

				return ReferenceEquals(inner, body) ? node : Instead(node, new Node.Construct(inner, how));
			}

			// The contents are told what FollowSets tells a rule called inside the group: what
			// follows may begin as it did, and none of it can ask the contents back for another
			// reading (Continuation.Committed). The proof in Sharing reads that view; the commit
			// decision reads the halves, which are what they were.
			case Node.Atomic(var body):
			{
				var inner = Folded(body, following.Committed(), graph, owner);

				return ReferenceEquals(inner, body) ? node : Instead(node, new Node.Atomic(inner));
			}

			case Node.Repeat(var body, var min, var max):
			{
				// A turn is followed by another turn or by what follows the repetition.
				var inner = Folded(
					body,
					following.Or(new FollowSets.Continuation(
						FirstSets.Of(body, graph), FirstSets.Of(body, graph))),
					graph,
					owner);

				return ReferenceEquals(inner, body) ? node : Instead(node, new Node.Repeat(inner, min, max));
			}

			// A binding records what its body read, which folding inside it does not change. A
			// guard never names it, so it does not change what is named either.
			case Node.Bind bind:
			{
				var inner = Folded(bind.Body, following, graph, owner);

				return ReferenceEquals(inner, bind.Body) ? node : Instead(node, bind with { Body = inner });
			}

			case Node.Counted(var body, var min, var max):
			{
				var inner = Folded(
					body,
					following.Or(new FollowSets.Continuation(
						FirstSets.Of(body, graph), FirstSets.Of(body, graph))),
					graph,
					owner);

				return ReferenceEquals(inner, body) ? node : Instead(node, new Node.Counted(inner, min, max));
			}

			// Left alone rather than walked into. A mark stands over an extent and a
			// lookahead is rewound; both are shapes this first cut does not move.
			default: return node;
		}
	}

	/// <summary>
	/// One node in place of another, with everything recorded against the first handed to
	/// the second.
	/// </summary>
	/// <remarks>
	/// Which is what <see cref="Carry"/> is for, and why this pass may run over a rule whose
	/// shape something else names by node identity: a binding power, a fold's loop, a
	/// recovery. Rebuilding a node without this is how those come to name nothing.
	/// </remarks>
	Node Instead(Node from, Node to)
	{
		Carry(from, to);

		return to;
	}

	/// <summary>
	/// The alternatives with every run of them that shares a determinate leading operand
	/// replaced by one alternative that reads it once.
	/// </summary>
	Node Share(IReadOnlyList<Node> alternatives, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol owner)
	{
		List<Node>? folded = null;

		for (var at = 0; at < alternatives.Count; at++)
		{
			var last = Run(alternatives, at, graph, owner);

			if (last > at)
			{
				if (Sharing(alternatives, at, last, following, graph, owner) is { } one)
				{
					folded ??= [.. alternatives.Take(at)];
					folded.Add(one);
					at = last;

					continue;
				}

				Declined(last - at + 1, owner);
			}

			folded?.Add(alternatives[at]);
		}

		if (folded is null)
			return new Node.Choice(alternatives);

		return folded.Count == 1 ? folded[0] : new Node.Choice(folded);
	}

	/// <summary>
	/// Says that a run of alternatives sharing an operand was found and not shared.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Said here rather than by a check of its own, and that is the whole of the point.
	/// A check has to guess at what this pass will do — it asked <c>Doors</c> where this
	/// asks <c>Determinism</c>, which are not the same question — so it spoke where the
	/// operand was shared anyway and stayed silent where it was not. Here there is nothing
	/// to guess: the run was found, the proof was asked for, and the answer was no.
	/// </para>
	/// <para>
	/// Once per rule. A rule whose alternatives share an operand usually has one place
	/// where they do, and a body walked to a fixed point would otherwise say it again on
	/// every round.
	/// </para>
	/// </remarks>
	void Declined(int run, RuleSymbol owner)
	{
		if (owner.Declaration is not null && !_declined.Exists(one => one.Owner == owner))
			_declined.Add((owner, run));
	}

	/// <summary>
	/// What the fold declined to share, one rule at a time and in the order it declined them
	/// (GRAM4016).
	/// </summary>
	/// <remarks>
	/// The fold only records a decline: it changes the shape of the graph and says nothing
	/// about it, so that it can be run again over a graph it has already folded without
	/// saying the same thing twice (D14). What it could not do is a check on the graph it
	/// leaves, made once it is done.
	/// </remarks>
	void ReportDeclines()
	{
		foreach (var (owner, run) in _declined)
			Warn(
				SharedPrefix,
				$"{run} alternatives of '{owner.Name}' begin with the same operand, and ordered choice " +
				$"reads it once for each of them — {run} readings where one would do. It is not shared " +
				"for you because it is not shown to have one reading where it stands: two alternatives " +
				"prefer a shorter reading of it that lets their own tail fit, and one shared reading " +
				"prefers its own, so sharing it would be a different grammar rather than the same one " +
				"written once. Saying the operand is read once — braces around the lexeme it is, §4.5 — " +
				"is what lets it be shared; writing the alternatives with the shared operand in front " +
				"and the rest of each behind it is the same choice made by hand.",
				owner.Declaration!.At);
	}

	/// <summary>The rules the fold declined to share a beginning in, with how many alternatives began alike, in the order it declined them.</summary>
	readonly List<(RuleSymbol Owner, int Run)> _declined = [];

	/// <summary>How far a run of alternatives sharing one leading operand reaches.</summary>
	int Run(IReadOnlyList<Node> alternatives, int from, RecognitionGraph graph, RuleSymbol owner)
	{
		if (Spoken(alternatives[from], owner) ||
			!Splits(alternatives[from], out _, out var head, out _) ||
			!Movable(head))
			return from;

		var last = from;

		for (var at = from + 1; at < alternatives.Count; at++)
		{
			if (Spoken(alternatives[at], owner) ||
				!Splits(alternatives[at], out _, out var other, out _) ||
				!Movable(other) ||
				!SameShape(head, other) ||
				!Renamable(alternatives[at], Named(head)) ||
				Reads(alternatives, from, at, graph) == 0)
				break;

			last = at;
		}

		return last;
	}

	/// <summary>
	/// How much of a run of alternatives is one and the same prefix — and zero where
	/// sharing it would read nothing, which is a rearrangement that costs a reader a
	/// nesting level and saves it nothing.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A prefix and not a head. Two alternatives of a lexical grammar begin with a word
	/// boundary, a keyword, a lookahead for the end of that word, and the trivia between
	/// tokens — four nodes before anything tells them apart — and sharing only the first
	/// of those leaves the keyword read twice, which is what it cost `CASE x WHEN` and
	/// `CASE WHEN` in standard SQL.
	/// </para>
	/// <para>
	/// Only the first node of the prefix may be a capture. What follows it is dropped
	/// from every alternative but one, and the name a capture binds is not this pass's
	/// to move: the one head that survives is handled by <see cref="Renamable"/>, and a
	/// second would need the author's C# rewritten.
	/// </para>
	/// </remarks>
	static int Reads(
		IReadOnlyList<Node> alternatives, int from, int last, RecognitionGraph graph)
	{
		var parts = Parts(alternatives[from]);
		var take  = parts.Count;
		var room  = parts.Count - 1;

		for (var at = from + 1; at <= last; at++)
		{
			var mine = Parts(alternatives[at]);

			if (mine.Count < take)
				take = mine.Count;

			if (mine.Count - 1 < room)
				room = mine.Count - 1;

			for (var one = 0; one < take; one++)
				if (!SameShape(parts[one], mine[one]))
				{
					take = one;

					break;
				}
		}

		if (take >= parts.Count)
			take = parts.Count - 1;

		// A prefix of more than one node is shared only where every alternative keeps a
		// tail. One folded away to nothing is an empty alternative in the residue, which
		// matches everywhere and turns a repetition above it into a loop that reads
		// nothing — a generated parser that never answers. A prefix of one is the shape
		// this pass always had, empty tails and all, and `Committed` is what answers for
		// them.
		if (take > 1 && take > room)
			take = room > 0 ? room : 1;

		var reads = false;

		for (var one = 0; one < take; one++)
		{
			if (!Movable(parts[one]) || one > 0 && parts[one] is Node.Capture)
			{
				take = one;

				break;
			}

			reads |= parts[one] is not (Node.Behind or Node.Lookahead or Node.Empty or Node.Glue or Node.Reading);
		}

		return reads ? take : 0;
	}

	/// <summary>An alternative as the nodes it is a sequence of, its construction set aside.</summary>
	static IReadOnlyList<Node> Parts(Node alternative)
	{
		var inner = alternative is Node.Construct(var built, _) ? built : alternative;

		return inner is Node.Sequence(var parts) ? parts : [inner];
	}

	/// <summary>
	/// The one alternative a run becomes, or null where the shared operand is not shown to
	/// have a single reading and the fold would therefore be visible.
	/// </summary>
	Node? Sharing(
		IReadOnlyList<Node> alternatives, int from, int last, FollowSets.Continuation following,
		RecognitionGraph graph, RuleSymbol owner)
	{
		var tails = new List<Node>(last - from + 1);
		var after = FollowSets.Continuation.None;
		var named = Named(Head(alternatives[from]));
		var take  = Reads(alternatives, from, last, graph);

		if (take == 0)
			return null;

		for (var at = from; at <= last; at++)
		{
			Splits(alternatives[at], take, out var how, out var mine, out var tail);

			var rest = tail ?? new Node.Empty();

			// Its own name is about to stop existing, and what it did with it was hand it
			// back, so it hands back the one that survives instead.
			if (!string.Equals(Named(mine), named, StringComparison.Ordinal))
				how = new Construction.Expression("(" + named + ")");

			// What follows the shared operand in this alternative is this tail, and past it
			// whatever follows the choice, where the tail can match nothing.
			after = after.Or(FollowSets.Precedes(rest, following, graph, FollowSets.SeamOf(owner, graph)));
			tails.Add(how is null ? rest : new Node.Construct(rest, how));
		}

		Splits(alternatives[from], take, out _, out var head, out _);

		// The whole condition. Reading it once instead of once per alternative is the same
		// reading only where there was one reading to begin with.
		//
		// Asked of the view, read for a proof that reorders (Continuation.Reordering): inside
		// braces, and in a rule whose reading can end a braced group, the group keeps the first
		// reading of its contents whatever follows it, so "one reading what follows the group can
		// use" is not enough there, and the operand needs one reading whatever stands after the
		// group. The view says where that is (Continuation.Committed, composed through the
		// tails). The commit below keeps reading the halves: a commit keeps the first reading,
		// which is what the group keeps as well.
		if (!Determinism.Of(head, after.Reordering, graph, FollowSets.SeamOf(owner, graph)))
			return null;

		return new Node.Sequence(
			[head, Committed(new Node.Choice(tails), following, graph, owner)]);
	}

	/// <summary>
	/// The residue of a fold, committed where coming back to it could never change the
	/// parse — wrapped in an atomic group, so the first tail to succeed is final.
	/// </summary>
	/// <remarks>
	/// <para>
	/// What the fold leaves behind is a choice among tails, and the engine keeps every
	/// untried tail alive in case a later failure means another should have been taken.
	/// Where the tails read input that is the machinery working; where they read none it
	/// is a trap. A guarded pair over one operand — <c>t: Dec &amp; when @(fits) =&gt;
	/// int | t: Dec =&gt; long</c> — folds into tails that consume nothing, so resuming
	/// the second can only end where the first did and rerun everything after it toward
	/// the same failure. Every such site multiplies a refusal by two, and a nest of them
	/// made refusing exponential where accepting was linear.
	/// </para>
	/// <para>
	/// Three things have to hold, and each guards a way the commit could be seen.
	/// <b>The tails must read nothing</b> — guards, factories, and at most the woven
	/// trivia, which every tail of a spaced rule leads with. <b>Positions must
	/// converge</b>: a tail that read the trivia ends past it and the bare tail does not,
	/// so the trivia must have one reading (atomic or empty) and nothing that can follow
	/// this choice may begin with a character the trivia begins with, unless it begins by
	/// reading the same trivia itself — which is what <see
	/// cref="FollowSets.Continuation.AfterSeam"/> holds, escalated to "anything" exactly
	/// where a continuation crosses into another namespace or could open mid-span.
	/// <b>The choice of factory must not be readable back</b>: a <c>when</c> elsewhere
	/// that materializes a value built over this rule would see which tail ran, so a rule
	/// any guard-named capture can reach is left uncommitted, and so is a residue folded
	/// inside a capture the rule's own guards name.
	/// </para>
	/// <para>
	/// What a commit forgoes beyond the rereading is the rerunning of downstream guards
	/// on those doomed retries — fewer spurious <c>context</c> mutations, not more.
	/// </para>
	/// </remarks>
	Node Committed(
		Node.Choice residue, FollowSets.Continuation following, RecognitionGraph graph,
		RuleSymbol owner)
	{
		if (_insideNamed || residue.Selection is not null)
			return residue;

		var seam     = FollowSets.SeamOf(owner, graph);
		var seamSeen = false;

		foreach (var tail in residue.Nodes)
			if (!Ethereal(tail, seam, ref seamSeen))
				return residue;

		if (seamSeen)
		{
			if (seam is null || !graph.Bodies.TryGetValue(seam, out var trivia) ||
				trivia is not (Node.Atomic or Node.Empty) ||
				following.AfterSeam.Overlaps(FirstSets.Of(trivia, graph)))
				return residue;
		}

		if (Observed().Contains(owner))
			return residue;

		return new Node.Atomic(residue);
	}

	/// <summary>
	/// Whether a tail reads nothing: guards, factories, and the rule's own woven trivia,
	/// in any arrangement — and nothing else.
	/// </summary>
	static bool Ethereal(Node node, RuleSymbol? seam, ref bool seamSeen)
	{
		switch (node)
		{
			case Node.Empty or Node.Guard:
				return true;

			case Node.Call(var called, { Count: 0 }) when
				seam is not null && ReferenceEquals(called, seam):
			{
				seamSeen = true;

				return true;
			}

			case Node.Construct(var body, _):
				return Ethereal(body, seam, ref seamSeen);

			case Node.Sequence(var parts):
			{
				foreach (var part in parts)
					if (!Ethereal(part, seam, ref seamSeen))
						return false;

				return true;
			}

			default:
				return false;
		}
	}

	/// <summary>
	/// The rules whose values some guard can read back: everything reachable through
	/// calls from a capture a guard names. Materializing such a capture replays the
	/// factories of everything inside it, so which factory a committed residue chose
	/// would be visible there.
	/// </summary>
	/// <remarks>
	/// Which captures a guard names is the scanner's answer; without one, every capture
	/// of a rule that has guards is assumed named, which refuses the commit rather than
	/// risks it.
	/// </remarks>
	HashSet<RuleSymbol> Observed()
	{
		if (_observed is not null)
			return _observed;

		_observed = [];

		foreach (var body in _bodies.Values)
		{
			var names = GuardNamed(body);

			if (names is { Count: 0 })
				continue;

			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Capture(var name, var captured) &&
					(names is null || names.Contains(name)))
					Reach(captured);
		}

		return _observed;

		void Reach(Node from)
		{
			var pending = new Stack<Node>();

			pending.Push(from);

			while (pending.Count > 0)
				foreach (var node in NodeWalk.Descendants(pending.Pop()))
					if (node is Node.Call(var called, _) && _observed.Add(called) &&
						_bodies.TryGetValue(called, out var next))
						pending.Push(next);
		}
	}

	HashSet<RuleSymbol>? _observed;

	/// <summary>
	/// The capture names a body's guards use. Empty for a body with no guards; null —
	/// every name — where a guard's C# could not be asked.
	/// </summary>
	HashSet<string>? GuardNamed(Node body)
	{
		HashSet<string>? names = [];

		foreach (var node in NodeWalk.Descendants(body))
		{
			if (node is not Node.Guard(var text))
				continue;

			if (_language.NamesUsed(text) is { } free)
				names?.UnionWith(free);
			else
				names = null;
		}

		return names;
	}

	/// <summary>The current rule's <see cref="GuardNamed"/>, for the walk to consult.</summary>
	HashSet<string>? _guardNamed = [];

	/// <summary>Whether the walk stands inside a capture one of those guards names.</summary>
	bool _insideNamed;

	/// <summary>
	/// Whether something outside this pass names this node, and would be talking about
	/// nothing if two alternatives became one.
	/// </summary>
	/// <remarks>
	/// A rebuild is a bookkeeping problem and <see cref="Instead"/> answers it. This is the
	/// other kind: an alternative of a climbing rule carries a binding power, and a step of a
	/// left-recursive fold carries the name of the accumulator it takes — facts about *that*
	/// alternative, which folding a run of them into one would not move but destroy. So those
	/// are left where they are, and the rest of the rule is still walked. So is a base of a
	/// climbing rule that ends with its operand: what it leaves the loop is said of it (§4.3.1),
	/// and shared with a base that reads on after the operand, it would end either way and say
	/// nothing.
	/// </remarks>
	bool Spoken(Node alternative, RuleSymbol owner)
	{
		return _climbing.TryGetValue(owner, out var levels) && levels.ContainsKey(alternative) ||
		_ceilings.TryGetValue(alternative, out var ceiling) && ceiling >= 0 ||
		_folds.TryGetValue(owner, out var fold) &&
			(fold.Accumulators.ContainsKey(alternative) || ReferenceEquals(fold.Loop, alternative));
	}

	/// <summary>An alternative as its leading operand and what comes after it.</summary>
	static bool Splits(Node alternative, out Construction? how, out Node head, out Node? tail)
	{
		return Splits(alternative, 1, out how, out head, out tail);
	}

	/// <summary>An alternative as its leading <paramref name="take"/> nodes and what follows them.</summary>
	static bool Splits(Node alternative, int take, out Construction? how, out Node head, out Node? tail)
	{
		how = null;

		var inner = alternative;

		if (alternative is Node.Construct(var built, var construction))
		{
			how   = construction;
			inner = built;
		}

		if (inner is Node.Sequence(var parts))
		{
			if (parts.Count == 0)
			{
				head = inner;
				tail = null;

				return false;
			}

			head = take == 1 ? parts[0] : new Node.Sequence([.. parts.Take(take)]);
			tail = (parts.Count - take) switch
			{
				0 => null,
				1 => parts[take],
				_ => new Node.Sequence([.. parts.Skip(take)]),
			};

			return true;
		}

		head = inner;
		tail = null;

		return true;
	}

	/// <summary>The name the operand is captured under, or the empty string for none.</summary>
	/// <remarks>
	/// A shared prefix of several nodes is one node here, and the name it goes under is the
	/// name its first node binds — the rest of the prefix is a keyword, a boundary, the
	/// trivia between tokens, and binds nothing.
	/// </remarks>
	static string Named(Node head)
	{
		return head switch
		{
			Node.Sequence({ Count: > 0 } parts) => Named(parts[0]),
			Node.Capture(var name, _) => name,
			_ => "",
		};
	}

	/// <summary>
	/// Whether an alternative can live with the run's operand being called something else.
	/// </summary>
	/// <remarks>
	/// <para>
	/// One operand survives a fold and the rest are dropped, so the name the survivor is
	/// captured under is the name everything in the run will see. An alternative that already
	/// uses that name has nothing to do. One that uses another has to be rewritten, and this
	/// pass rewrites exactly the case it can be sure of: an alternative that does nothing with
	/// the operand but hand it straight back, whose whole `=&gt;` is that one name.
	/// </para>
	/// <para>
	/// Anything else names its own capture inside C# the author wrote — <c>@(f(b))</c> — and
	/// renaming it would mean editing that text. Declined rather than attempted: an author's
	/// expression is not this pass's to rewrite.
	/// </para>
	/// </remarks>
	bool Renamable(Node alternative, string name)
	{
		return string.Equals(Named(Head(alternative)), name, StringComparison.Ordinal) ||
		HandsBack(alternative);
	}

	static Node Head(Node alternative)
	{
		Splits(alternative, out _, out var head, out _);

		return head;
	}

	/// <summary>Whether an alternative is the operand and a `=&gt;` that hands it back.</summary>
	bool HandsBack(Node alternative)
	{
		return alternative is Node.Construct(Node.Capture(var name, _), Construction.Expression(var text, _)) &&
		string.Equals(Handed(text), name, StringComparison.Ordinal);
	}

	/// <summary>
	/// Whether an operand may be the one that survives, which is to say whether dropping the
	/// copies of it loses nothing.
	/// </summary>
	/// <remarks>
	/// A capture of the whole operand is kept by keeping the operand. Anything written down
	/// inside it — another capture, a construction, a mark, a guard — belongs to the copies
	/// being dropped as much as to the one being kept, and this does not move those.
	/// </remarks>
	static bool Movable(Node head)
	{
		var core = head is Node.Capture(_, var body) ? body : head;

		if (core is Node.Marked)
			return false;

		foreach (var node in NodeWalk.Descendants(core))
			if (node is Node.Capture or Node.Construct or Node.Marked or Node.Guard)
				return false;

		return true;
	}

	/// <summary>
	/// Each of them, folded, threading what follows — or null where none of them changed.
	/// </summary>
	IReadOnlyList<Node>? Each(
		IReadOnlyList<Node> nodes, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol owner,
		bool sequence = true)
	{
		List<Node>? rewritten = null;
		var         after     = following;

		for (var at = nodes.Count - 1; at >= 0; at--)
		{
			var one = Folded(nodes[at], after, graph, owner);

			if (!ReferenceEquals(one, nodes[at]))
			{
				rewritten ??= [.. nodes];
				rewritten[at] = one;
			}

			if (sequence)
				after = FollowSets.Precedes(nodes[at], after, graph, FollowSets.SeamOf(owner, graph));
		}

		return rewritten;
	}
}
