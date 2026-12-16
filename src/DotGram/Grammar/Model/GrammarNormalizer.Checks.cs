using System;
using System.Collections.Generic;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>
/// What the graph is asked once it is built: everything a grammar can get wrong that
/// only the whole of it shows.
/// </summary>
sealed partial class GrammarNormalizer
{
	/// <summary>A rule nothing reaches, reported once, where it was declared.</summary>
	/// <remarks>
	/// <para>
	/// What reaches a rule is a publication, a call from a rule already reached, or a
	/// rebinding naming it as a replacement — <c>with (Word = AsciiWord)</c> is the only
	/// thing in a grammar that reaches <c>AsciiWord</c>, and it reaches it as surely as a
	/// call would. A seam and a word boundary are calls like any other by the time this
	/// runs, so what <c>trivia</c> is made of is reached through <c>trivia</c>.
	/// </para>
	/// <para>
	/// The built-in rules' own names are never reported. Declaring <c>trivia</c> or
	/// <c>wordboundary</c> is configuration rather than a rule anything calls (§4.5,
	/// §4.6): a grammar that sets whitespace handling and then has no seam to weave it
	/// into has still said what it meant, and a grammar with no keyword in it has still
	/// said what a word is.
	/// </para>
	/// <para>
	/// Nor the rules a grammar built on another brought with it, included or inherited (§6.7). That
	/// grammar is a library the including one calls into: what it publishes and what reaches what in
	/// it is its own, and its own compilation says what nothing there reaches, where it publishes
	/// something (a grammar written only to be included publishes nothing, and is asked by no
	/// compilation, as the standard library is not). Asked from here, every rule the includer happens not to call was told of, at the
	/// included grammar's text, in every grammar that included it — rules its own parses read
	/// among them — and the one way to quiet it there quieted its own compilation too.
	/// </para>
	/// <para>
	/// A warning and not a refusal. An unreached rule is dead grammar — a rule renamed
	/// in one place and not the other, a publication deleted, an alternative rewritten
	/// past its last operand — and it is also what a grammar under construction looks
	/// like halfway through being written.
	/// </para>
	/// </remarks>
	void CheckUnused()
	{
		// A grammar that publishes nothing has no roots, so everything in it is unreached
		// and saying so of every rule says nothing. What that grammar is missing is a
		// publication, which is a different remark and not this one.
		if (_model.Publications.Count == 0)
			return;

		var reached = Reached(_model.Publications, rebindings: true);

		// Nor about the standard library, whose whole text comes along for one rule of it
		// and whose unused remainder is the expected case rather than a remark; nor about a
		// grammar included or inherited, which is a library in the same way and answers for
		// its own rules where it is compiled itself.
		foreach (var rule in _rules)
			if (rule.Declaration is { } declared && !reached.Contains(rule) &&
				Array.IndexOf(GrammarBinder.BuiltIn, rule.Name) < 0 &&
				!IsSpliced(rule))
			{
				Remark(
					UnusedRule,
					$"Nothing reaches '{rule.Name}': no publication names it, no rule the grammar " +
					"reads calls it, and no rebinding puts it in place of one. Publish it, call it, " +
					"or delete it.",
					declared.At);
			}

	}

	/// <summary>Whether a rule is the standard library's (§5.2): declared under <c>Std</c> at the top.</summary>
	static bool IsStandardLibrary(RuleSymbol rule)
	{
		for (var ns = rule.Namespace; ns is not null; ns = ns.Parent)
			if (ns.Name == StandardLibrary.Name && ns.Parent is { Name.Length: 0 })
				return true;

		return false;
	}

	/// <summary>
	/// Whether a rule came in with a spliced grammar — an included one, or the standard
	/// library — rather than being written by the author (<see cref="GrammarNamespace.IsRoot"/>).
	/// </summary>
	static bool IsSpliced(RuleSymbol rule)
	{
		for (var ns = rule.Namespace; ns is not null; ns = ns.Parent)
			if (ns.IsRoot)
				return true;

		return false;
	}

	/// <summary>
	/// What a set of publications can reach: themselves, what they call, and what is called
	/// from there.
	/// </summary>
	/// <remarks>
	/// The built-in rules' names are roots whether anything calls them or not — a seam is
	/// woven rather than called until lowering has run, and a word boundary is read rather
	/// than called at all (§4.5, §4.6).
	/// </remarks>
	/// <param name="rebindings">
	/// Whether a rule some rebinding names as a replacement counts as reached. It does while
	/// the grammar is still the author's — <c>with (Word = AsciiWord)</c> is the only thing
	/// that reaches <c>AsciiWord</c> — and it does not once the rebindings have been applied,
	/// because by then a replacement that is used is reached through the clone that uses it
	/// and one that is not is dead.
	/// </param>
	/// <param name="roots">Rules that count as reached besides what the publications name.</param>
	HashSet<RuleSymbol> Reached(
		IReadOnlyList<Publication> publications, bool rebindings, IReadOnlyList<RuleSymbol>? roots = null)
	{
		var reached = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		foreach (var publication in publications)
			Enter(publication.Rule);

		foreach (var root in roots ?? [])
			Enter(root);

		// The seam and the boundary are roots however they are used; `any` and its fellows
		// are called like any rule, and once a pruning is under way one of them that only
		// a pruned rule called — the library's `Escaped` reaching for `any` — is as dead as
		// the rule that called it.
		foreach (var rule in _rules)
			if (Array.IndexOf(GrammarBinder.BuiltIn, rule.Name) >= 0 &&
				(rebindings || rule.Name is "trivia" or "wordboundary" or "word"))
				Enter(rule);

		if (rebindings)
			foreach (var replacement in Replacements())
				Enter(replacement);

		foreach (var merged in _mergedElements)
			Enter(merged);

		while (pending.Count > 0)
		{
			var rule = pending.Pop();

			if (!_bodies.TryGetValue(rule, out var body))
				continue;

			Follow(body);

			if (_trivia.TryGetValue(rule, out var seam))
				Follow(seam);
		}

		return reached;

		void Enter(RuleSymbol rule)
		{
			if (reached.Add(rule))
				pending.Push(rule);
		}

		void Follow(Node from)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
			{
				DeepStack.Run(() =>
				{
					Follow(from);

					return true;
				});

				return;
			}

			foreach (var node in NodeWalk.Descendants(from))
			{
				if (node is Node.Call(var called, _))
					Enter(called);

				// A recovery's synchronizer hangs off the repetition rather than standing in
				// it, so walking the body alone never meets it.
				if (_recoveries.TryGetValue(node, out var recovery))
					Follow(recovery.Sync);
			}
		}
	}

	/// <summary>
	/// The rules <see cref="Prune"/> keeps: what the publications reach, or, where there are none,
	/// what the author's rules reach.
	/// </summary>
	/// <remarks>
	/// A rule whose generated type the grammar names is kept for its type, whether or not a parse
	/// reaches it, and so is what it calls, which its members are typed by.
	/// </remarks>
	HashSet<RuleSymbol> Kept()
	{
		var named = _namedTypes.Values.Where(HasGeneratedType).Distinct().ToList();

		return _publications.Count > 0
			? Reached(_publications, rebindings: false, named)
			: Reached(_publications, rebindings: false, [.. _rules.Where(static one => !IsSpliced(one) && !one.IsBuiltIn)]);
	}

	/// <summary>
	/// Drop what the finished grammar cannot reach.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A second walk and not the one <see cref="CheckUnused"/> makes, because they answer
	/// different questions at different times. That one asks what the <em>author</em> wrote
	/// and runs before the rewrites, so that a rule a later pass empties or clones is not
	/// reported at somebody who did nothing wrong. This one asks what the <em>parser</em>
	/// needs and runs after all of them, so that what it drops is dead in the thing being
	/// emitted.
	/// </para>
	/// <para>
	/// What it is for: a rule nothing reaches is compiled, given states and written into the
	/// generated file, and none of that can ever run. That was tolerable while a grammar was
	/// one file somebody wrote; it stops being tolerable the moment a grammar can include
	/// another — a library of lexemes is worth having only if what you do not call costs you
	/// nothing.
	/// </para>
	/// <para>
	/// A grammar that publishes nothing is every rule the author wrote: it is a grammar
	/// being written, or one written to be included, and either way each of its own rules
	/// is a root. What was spliced onto it is not — the standard library, an included
	/// grammar — and of that only what its own rules reach stays.
	/// </para>
	/// </remarks>
	void Prune()
	{
		var reached = Kept();

		if (reached.Count == _rules.Count)
			return;

		_rules.RemoveAll(one => !reached.Contains(one));

		Drop(_bodies);
		Drop(_types);
		Drop(_results);
		Drop(_nullable);
		Drop(_folds);
		Drop(_climbing);

		// What hangs off a node rather than a rule goes with the node: a recovery, a binding power
		// or a ceiling that belonged to a dropped rule would otherwise be counted by everything that
		// asks the whole grammar what it recovers or climbs, and the file would be sized for a
		// recovery that is not in it.
		var live = NodeWalk.ByIdentity(NodeWalk.Descendants(
			_bodies.Values.Concat(_folds.Values.Select(static fold => fold.Loop)).Concat(_trivia.Values)));

		DropNodes(_recoveries);
		DropNodes(_powers);
		DropNodes(_ceilings);

		void Drop<T>(Dictionary<RuleSymbol, T> from)
		{
			foreach (var rule in from.Keys.Where(one => !reached.Contains(one)).ToList())
				from.Remove(rule);
		}

		void DropNodes<T>(Dictionary<Node, T> from)
		{
			foreach (var node in from.Keys.Where(one => !live.Contains(one)).ToList())
				from.Remove(node);
		}
	}

	/// <summary>Every rule a rebinding anywhere in the grammar puts in place of another.</summary>
	IEnumerable<RuleSymbol> Replacements()
	{
		foreach (var site in _pendingWith)
			foreach (var replacement in site.Targets.Values)
				yield return replacement;

		foreach (var publication in _model.Publications)
			foreach (var replacement in publication.Rebindings.Values)
				yield return replacement;

		foreach (var replacement in Headers(_model.Root))
			yield return replacement;

		static IEnumerable<RuleSymbol> Headers(GrammarNamespace ns)
		{
			foreach (var rebinding in ns.OwnRebindings)
				yield return rebinding.Right;

			foreach (var nested in ns.Nested)
				foreach (var replacement in Headers(nested))
					yield return replacement;
		}
	}

	void Check()
	{
		var doors = Doors.ByRule(_rules, _bodies);

		// Over the bodies as the checks find them.
		_leftCalls = null;

		var cancellation = Ambient.Current.Cancellation;

		foreach (var rule in _rules)
		{
			cancellation.ThrowIfCancellationRequested();

			// A Std.Nested refused for its arguments (GRAM4037) has said what is wrong with it;
			// what follows from that inside the library's text is the same mistake told again.
			if (_refusedPairs.Contains(rule))
				continue;

			CheckRepetitions  (_bodies[rule], rule);
			CheckCaptures     (_bodies[rule], rule);
			CheckParameterNames(rule);
			CheckMarks        (_bodies[rule], rule);
			CheckConstruction (rule);
			CheckLeftRecursion(rule);
			CheckRecovery     (rule);
			CheckFoldGuards   (rule);
			CheckBindingNames (rule);
			CheckLookedCaptures(rule);
		}

		CheckTrivia();
		CheckLookaheadRecoveries();
	}

	/// <summary>
	/// A <c>=&gt;</c> builds the rule's value, so it has to be somewhere that is the
	/// rule's value and there has to be a type for it to build.
	/// </summary>
	void CheckConstruction(RuleSymbol rule)
	{
		// Every built-in and every synthesized rule (a value-returning external
		// recognizer's own, §7.1) has no declaration to report against. A built-in is
		// never `declared` (never in `_types`), so it never reached a reporting branch
		// below anyway; a synthesized external rule *is* declared — its type is set
		// directly rather than through a `: @T` this rule reads — so without this guard
		// it would reach one and dereference a null `Declaration`.
		if (rule.Declaration is null || _unsaid.Contains(rule))
			return;

		var body     = _bodies[rule];
		var declared = _types.ContainsKey(rule);
		var offered  = Fold.Of(body, _folds.TryGetValue(rule, out var fold) ? fold : null);
		var building = 0;

		foreach (var alternative in offered)
			if (alternative is Node.Construct)
				building++;

		// By value, as a list's Contains asked, and hashed: a rule unfolded into many alternatives
		// offers as many constructions as it holds, and a scan of the list for each was quadratic.
		var onOffer = new HashSet<Node>(offered);

		// Typed group factories have already become internal rules. Any construction
		// left inside this body has no independent value boundary.
		foreach (var construct in Constructs(body))
			if (!onOffer.Contains(construct))
			{
				Report(
					UnbuiltConstruction,
					$"A '=>' in '{Shown(rule)}' is not on an alternative of the rule. It builds the rule's " +
					"value, so it belongs at the end of one.",
					rule.Declaration!.At);

				return;
			}

		if (building > 0 && !declared)
			Report(
				UnbuiltConstruction,
				$"'{Shown(rule)}' says how to build its value with '=>' but does not say what type that is. " +
				"Declare one with ': @T'.",
				rule.Declaration!.At);

		// §4.1 case 4: a rule that builds nothing and captures nothing yields the extent it
		// matched, and `string` is what an extent is. Declaring that type says out loud
		// what a rule with no type says by default, and used to be refused for saying it.
		else if (declared && building == 0 && !HasCapture(body) &&
			IsKeyword(_types[rule], KnownType.Text))
		{
		}

		// Some alternatives say and some do not. The constructor of §7.3 is matched against
		// the rule rather than against one alternative — the captures it is filled from are
		// the rule's — so a rule that has begun answering the question has to finish.
		else if (declared && building > 0 && building < offered.Count)
			Report(
				UnbuiltConstruction,
				$"'{Shown(rule)}' says how to build its value on {building} of its {offered.Count} " +
				"alternatives and not on the rest. Give every alternative a '=>', or none of " +
				$"them and let the captures fill a constructor of '{_types[rule]}' (§7.3).",
				rule.Declaration!.At);

		else if (declared && building < offered.Count)
			Report(
				UnbuiltConstruction,
				$"'{Shown(rule)}' declares a type and does not say how to build it. Without a '=>' the type says the value " +
				"(§4.1): a string is its pieces joined, a span its bounds, an array the calls of its element type, and any other " +
				"type the one call of it on each route or the constructor its names fill. " +
				(_tiedConstructors.Contains(rule)
					? $"Two constructors of '{_types[rule]}' of as many parameters are covered by the captures of " +
						"this rule, and §7.3 cannot choose between them: build the value with '=>' on every " +
						"alternative."
				: HasCapture(body)
					? $"No constructor of '{_types[rule]}' has every parameter covered by a capture " +
						"of this rule, which is what §7.3 matches against, so give every alternative " +
						"a '=>'."
					: $"Give every alternative a '=>', or declare '{Shown(rule)}' as ': @string'."),
				rule.Declaration!.At);
	}

	/// <summary>
	/// As many <c>recover</c>s per rule as it marks repetitions — except in a stream.
	/// </summary>
	/// <remarks>
	/// Each marked repetition is its own: its own sync, its own <c>=&gt;</c>, its own
	/// sequence for a rejection to arrive in, and its own plan in the arena, which has
	/// dispatched a recovery by plan since there was one plan. A streamed parse is the
	/// exception, and not for want of machinery: the driver steps over a bad element as
	/// it hands the good ones back, reading one repetition at a time, so a second
	/// <c>recover</c> in the rule it streams would be one that quietly does not happen —
	/// exactly the failure recovery exists to prevent.
	/// </remarks>
	/// <summary>The operand an alternative begins with, past whatever builds its value.</summary>
	static Node? Leading(Node alternative)
	{
		var body = alternative is Node.Construct(var built, _) ? built : alternative;

		return body is Node.Sequence(var parts) ? parts.Count > 0 ? parts[0] : null : body;
	}

	/// <summary>The same operand written twice, whatever the two captures of it are called.</summary>
	/// <remarks>
	/// The names may differ and usually do — the alternatives mean different things by it —
	/// and what is read twice is the same either way.
	/// </remarks>
	static bool SameShape(Node one, Node other)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => SameShape(one, other));

		return (one, other) switch
		{
			(Node.Capture(_, var a), Node.Capture(_, var b)) => SameShape(a, b),
			(Node.Call(var a, { Count: 0 }), Node.Call(var b, { Count: 0 })) => a == b,
			(Node.Literal a, Node.Literal b) => a == b,
			(Node.Element a, Node.Element b) => SameSet(a, b),
			(Node.Behind(var a), Node.Behind(var b)) => SameSet(a, b),
			(Node.Reading(var a), Node.Reading(var b)) => a == b,
			(Node.Empty, Node.Empty) => true,
			(Node.Glue, Node.Glue) => true,

			// A lookahead reads nothing, so two of the same shape are the same
			// condition on what follows and may be shared like anything else.
			(Node.Lookahead(var ap, var a), Node.Lookahead(var bp, var b))
				=> ap == bp && SameShape(a, b),
			(Node.Atomic(var a), Node.Atomic(var b)) => SameShape(a, b),

			// The marks themselves are not compared: a mark changes nothing about what is
			// read, so two alternatives that differ only in one really do share a prefix.
			(Node.Marked(var a, _), Node.Marked(var b, _)) => SameShape(a, b),

			_ => false,
		};
	}

	/// <summary>The same set of characters, compared by what is in it.</summary>
	/// <remarks>
	/// <see cref="Node.Element"/> is a record whose ranges are a list, so its own equality
	/// compares that list by reference — two identical sets written twice are never equal
	/// by it, which is exactly the case this asks about.
	/// </remarks>
	static bool SameSet(Node.Element one, Node.Element other)
	{
		return one.IsNegated == other.IsNegated &&
		one.Ranges.SequenceEqual(other.Ranges) &&
		one.Categories.SequenceEqual(other.Categories) &&
		one.References.SequenceEqual(other.References);
	}

	/// <summary>Whether reading this can reach that rule again, so the cost compounds.</summary>
	bool Reaches(Node from, RuleSymbol rule)
	{
		var pending = new Stack<RuleSymbol>();
		var walked  = new HashSet<RuleSymbol>();

		foreach (var node in NodeWalk.Descendants(from))
			if (node is Node.Call(var called, _))
				pending.Push(called);

		while (pending.Count > 0)
		{
			var at = pending.Pop();

			if (at == rule)
				return true;

			if (!walked.Add(at) || !_bodies.TryGetValue(at, out var body))
				continue;

			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Call(var called, _))
					pending.Push(called);
		}

		return false;
	}

	void CheckRecovery(RuleSymbol rule)
	{
		var found = 0;

		foreach (var node in NodeWalk.Descendants(_bodies[rule]))
			if (_recoveries.ContainsKey(node))
				found++;

		Look(_bodies[rule]);

		// One marked in another's synchronization recovers there as one in its element does, and is
		// checked as one: the synchronization hangs off the repetition, so the walk goes into it.
		void Look(Node from)
		{
			foreach (var node in NodeWalk.Descendants(from))
				if (_recoveries.TryGetValue(node, out var recovery))
				{
					if (recovery.Factory is not null)
						CheckRecoveredElement(rule, node);

					Look(recovery.Sync);
				}
		}
	}

	/// <summary>
	/// A <c>recover</c> inside a lookahead is refused.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A recovery is planned per rule, from the repetitions its body reads, and a lookahead is a
	/// reading of its own that answers yes or no: a recovering repetition inside one was never
	/// given a plan and ran as a plain repetition, so the parser silently read differently from
	/// what the grammar said. A rule called from the lookahead plans its own recoveries, so the
	/// same repetition moved into one recovers as written.
	/// </para>
	/// <para>
	/// Run straight after lowering, on the grammar as written — before a pass rebuilds a rule
	/// and leaves a repetition it rebuilt without the recovery it had, as unweaving trivia
	/// does — and again with the other checks, for an instance made later. A specialization is
	/// a rule like any other, which is where a parameter read inside a lookahead puts a
	/// recovering argument, and what a recovery synchronizes on is read through as well. Every
	/// copy reports at the one place the author wrote it, once.
	/// </para>
	/// </remarks>
	void CheckLookaheadRecoveries()
	{
		if (_recoveries.Count == 0)
			return;

		foreach (var rule in _rules)
			if (_bodies.TryGetValue(rule, out var body))
				Look(body, inLookahead: false);

		void Look(Node node, bool inLookahead)
		{
			if (_recoveries.TryGetValue(node, out var recovery))
			{
				if (inLookahead)
					Report(
						RecoveryInLookahead,
						"'recover' inside a lookahead would be read as a plain repetition: a lookahead is a " +
						"reading of its own, and its rule plans no recovery for it. Move the recovering " +
						"repetition into a rule of its own and call that rule from the lookahead, or take the " +
						"'recover' off (docs/syntax.md §8.2).",
						recovery.At);

				Look(recovery.Sync, inLookahead);
			}

			var looking = inLookahead || node is Node.Lookahead;

			foreach (var child in node.Children)
				Look(child, looking);
		}
	}

	/// <summary>
	/// A <c>recover</c> with a <c>=&gt;</c> needs a sequence to put the result in.
	/// </summary>
	/// <remarks>
	/// §8.2's whole design is that a rejection arrives in the same sequence as the records,
	/// in its place — which presumes there is one. A repetition of something that builds no
	/// value collects text rather than values: <c>rows: Row*</c> where <c>Row</c> has no
	/// captures is one string, the run joined (§7.3), and there is nowhere for a rejection
	/// to go. Left alone it emitted a factory call against a list that does not exist,
	/// which the consumer's compiler reported as an undefined name in a file they never
	/// wrote.
	/// </remarks>
	void CheckRecoveredElement(RuleSymbol rule, Node repetition)
	{
		if (repetition is not Node.Repeat(var repeated, _, _))
			return;

		// Under a trivia that reads something, each turn is the element with the trivia woven before it
		// (§4.5): the element is still the one part of the turn that holds a value, and was taken for a
		// group of text and refused.
		repeated = Woven(rule, repeated);

		var element = repeated is Node.Capture(_, var captured) ? captured : repeated;

		// Captured whole, `rows: (Row* recover ';' => …)`, the repetition is its text (§7.3), and
		// the values its elements build go nowhere: no more a sequence than a run of text is.
		if (element is Node.Call(var called, _) && BuildsValue(called) && !CapturedWhole(rule, repetition))
		{
			// Each element is kept where it is captured: by the author's name, or by the capture a
			// sequence result gives every operand that joins it (§4.1 case 2), inside a group too.
			// An alternative with a `=>` the author wrote has said what it builds, and may leave
			// this value out as it may any other. Anything else — the rule's text, its extent, a
			// sequence the elements do not join — keeps nothing of them, and the rejection was
			// built for nobody and dropped with them.
			if (repeated is Node.Capture || WrittenConstruction(rule, repetition))
				return;

			Report(
				UnbuiltRecovery,
				$"'{rule.Name}' recovers with a '=>', which puts the rejected element in the same " +
				"sequence as the ones that were read — but nothing keeps the elements of this " +
				$"repetition: '{rule.Name}' is its text, not a sequence of them, and no capture holds " +
				"them, so the rejected element would be dropped with them. Declare the rule as a " +
				"sequence (': T[]'), capture each element, or drop the '=>' and report out of band " +
				"(docs/syntax.md §8.3).",
				rule.Declaration!.At);

			return;
		}

		Report(
			UnbuiltRecovery,
			$"'{rule.Name}' recovers with a '=>', which puts the rejected element in the same " +
			"sequence as the ones that were read — but this repetition collects text rather " +
			"than values, so there is no sequence to put it in. Give the repeated rule a " +
			"capture of its own, or drop the '=>' and report out of band (docs/syntax.md §8.3).",
			rule.Declaration!.At);
	}

	/// <summary>
	/// The element of a turn under a trivia that reads something: the one part of the turn that is not
	/// the seam trivia wove before it (§4.5). The turn itself where it is anything else — a sequence the
	/// author wrote, <c>(Word &amp; ';')*</c>, is a group whatever it holds.
	/// </summary>
	Node Woven(RuleSymbol rule, Node turn)
	{
		if (turn is not Node.Sequence(var parts) || !_trivia.TryGetValue(rule, out var seam))
			return turn;

		var element = parts.Where(part => !IsSeam(part, seam)).ToList();

		return element.Count == 1 && parts.Count > 1 ? element[0] : turn;
	}

	/// <summary>
	/// Whether the alternative a repetition stands in builds its value with a <c>=&gt;</c> the author
	/// wrote, rather than one the compiler made for it (a sequence, an operand, a constructor, an
	/// extent).
	/// </summary>
	/// <remarks>
	/// The alternatives as the rule offers them, a fold's steps and bases included, where its
	/// constructions stand once left recursion is rewritten. A repetition in no alternative — one
	/// in a synchronization — is asked of the rule's alternatives together.
	/// </remarks>
	bool WrittenConstruction(RuleSymbol rule, Node repetition)
	{
		var offered = Fold.Of(_bodies[rule], _folds.TryGetValue(rule, out var fold) ? fold : null);
		var holding = offered.Where(one => NodeWalk.Descendants(one).Any(node => ReferenceEquals(node, repetition))).ToList();

		return (holding.Count > 0 ? holding : offered).Any(static one => one is Node.Construct(_, Construction.Expression { At: >= 0 }));
	}

	/// <summary>Whether the rule captures this repetition itself, rather than each of its elements.</summary>
	/// <remarks>
	/// A synchronization hangs off its repetition rather than being one of its children, so it is
	/// walked as well: a capture written there holds a repetition there as one in the body does.
	/// </remarks>
	bool CapturedWhole(RuleSymbol rule, Node repetition)
	{
		return _bodies.TryGetValue(rule, out var body) &&
			WithSyncs(body).Any(node => node is Node.Capture(_, var held) && ReferenceEquals(held, repetition));
	}

	/// <summary>Every node under <paramref name="from"/>, and under each recovery's synchronization in it.</summary>
	IEnumerable<Node> WithSyncs(Node from)
	{
		foreach (var node in NodeWalk.Descendants(from))
		{
			yield return node;

			if (_recoveries.TryGetValue(node, out var recovery))
				foreach (var inner in WithSyncs(recovery.Sync))
					yield return inner;
		}
	}

	/// <summary>What the rule offers: its alternatives, or the body when it offers one.</summary>
	static IReadOnlyList<Node> Alternatives(Node body)
	{
		return body is Node.Choice(var alternatives) { Selection: null } ? alternatives : [body];
	}

	/// <summary>Every construction in the tree, in the order it is written.</summary>
	/// <remarks>Over <see cref="NodeWalk.Descendants(Node)"/>, which neither recurses nor misses the compile's token.</remarks>
	static IEnumerable<Node> Constructs(Node node)
	{
		foreach (var each in NodeWalk.Descendants(node))
			if (each is Node.Construct)
				yield return each;
	}

	/// <summary>
	/// A mark whose value names a capture of the alternative it stands in (§7.8).
	/// </summary>
	/// <remarks>
	/// A mark's value is what the grammar wrote at the site, the same every time the site is
	/// reached; it says what stands over a construction, never which. A capture is a value of
	/// one reading, so a mark built from one would differ between readings of the site — and
	/// the mark is placed by code that has no captures in scope, so left to the C# compiler it
	/// is a CS0103 in a file the author did not write.
	/// </remarks>
	void CheckMarks(Node body, RuleSymbol rule)
	{
		if (rule.Declaration is null)
			return;

		foreach (var alternative in body is Node.Choice choice ? choice.Nodes : [body])
		{
			List<string>? captures = null;

			foreach (var node in NodeWalk.Descendants(alternative))
				if (node is Node.Capture(var name, _))
					(captures ??= []).Add(name);

			if (captures is null)
				continue;

			foreach (var node in NodeWalk.Descendants(alternative))
			{
				if (node is not Node.Marked(_, var text))
					continue;

				var free = _language.NamesUsed(text);

				foreach (var name in captures)
				{
					// Where the expression would not parse: the name as a word of its own, and not a
					// member of something else.
					if (free is not null ? !free.Contains(name) : !_language.Spells(text, name, NameSearch.WordNotMember))
						continue;

					Report(
						MarkNamesCapture,
						$"A mark in '{rule.Name}' names the capture '{name}'. A mark's value is what the " +
						"grammar wrote at the site, the same every time the site is reached, and a capture " +
						"is a value of one reading. Place a mark per value, one alternative each (§7.8).",
						rule.Declaration.At);

					break;
				}
			}
		}
	}

	/// <summary>
	/// A guard inside a fold's loop names another step's name for the value so far, and not
	/// its own (§4.3).
	/// </summary>
	/// <remarks>
	/// <para>
	/// Several steps of one fold may capture the leading, self-recursive call under
	/// different names. Where they all agree on one name, the emitter hands a guard that
	/// names it the value so far (§3.6); where a step has none of its own, its guard cannot
	/// ask for one either way. Both are sound, and neither is this.
	/// </para>
	/// <para>
	/// What is left is a step that has its own name and a guard that spells a
	/// <em>different</em> step's name instead. That name is not this step's value so far,
	/// is not one of its own captures, and — unless it happens to be a host member, which
	/// is a question for C# and not for this — the generator would otherwise hand the
	/// emitter nothing for it: a CS0103 in a file the author did not write. Reported here
	/// instead, before the emitter tries.
	/// </para>
	/// </remarks>
	void CheckFoldGuards(RuleSymbol rule)
	{
		if (rule.Declaration is null || !_folds.TryGetValue(rule, out var fold))
			return;

		var names = new HashSet<string>(StringComparer.Ordinal);

		foreach (var accumulator in fold.Accumulators.Values)
			if (accumulator.Length > 0)
				names.Add(accumulator);

		// One name, or none: every step that names one agrees, so there is nothing for a
		// guard to tell apart.
		if (names.Count < 2)
			return;

		foreach (var step in fold.Accumulators)
		{
			var own = step.Value;

			// A step with no name of its own is not one of the steps that differ — its
			// leading call was never captured, so a guard here naming a sibling's name is
			// reading something else with the same spelling (docs/syntax.md §4.3).
			if (own.Length == 0)
				continue;

			foreach (var node in NodeWalk.Descendants(step.Key))
			{
				if (node is not Node.Guard(var text))
					continue;

				var free = _language.NamesUsed(text);

				// Null where the language could not read the guard. Falling back to a word
				// match, as CheckMarks does, would answer a question the emitter itself
				// cannot ask (Machine.GuardAccumulator asks the same scanner and falls back
				// the same way, to never being handed the value so far) — so nothing is
				// said rather than guessed.
				if (free is null)
					continue;

				foreach (var other in names)
				{
					if (other == own || !free.Contains(other))
						continue;

					if (Parameter(rule, other) || other == "context" ||
						other.StartsWith("parser", StringComparison.Ordinal) ||
						WritesBefore(step.Key, node, other))
						continue;

					Report(
						GuardNamesOtherAccumulator,
						$"A guard in '{rule.Name}' names '{other}', which is another step's name for the " +
						$"value so far (§4.3) — this step calls it '{own}', so '{other}' is not bound here. " +
						"Give every step of this fold that shares a head the same name, or capture the " +
						$"leading call of this step under '{other}'.",
						rule.Declaration.At);

					break;
				}
			}
		}
	}

	/// <summary>Whether a name is one of a parameterized rule's own parameters (§4.2).</summary>
	static bool Parameter(RuleSymbol rule, string name)
	{
		foreach (var param in rule.Declaration!.Params)
			if (param.Name == name)
				return true;

		return false;
	}

	/// <summary>Why a capture or a parameter may not be called <paramref name="name"/> (GRAM4012).</summary>
	static string ReservedNameMessage(string name, string what)
	{
		return SuppliedNames.All.Contains(name)
			? $"'{name}' is one of the names the parser supplies to a '=>' and a 'when' (docs/syntax.md §8.2), " +
				$"so {what} may not take it. Every one of them begins with 'parser', which is what that prefix is for."
			: $"'{name}' is a name the generated parser gives a parameter of its own beside the ones it supplies " +
				$"(docs/syntax.md §8.2), so {what} may not take it. Every one of them begins with 'parser', which is " +
				"what that prefix is for.";
	}

	/// <summary>Whether the C# a rule writes, a `=>` or a guard, names <c>context</c>: the methods built from it are handed the grammar's context.</summary>
	bool WritesContext(RuleSymbol rule)
	{
		return NodeWalk.Descendants(_bodies[rule]).Any(NamesContext);
	}

	/// <summary>
	/// Whether a node is C# the author wrote that names <c>context</c>: a `=>`, a guard, a condition's or a selector.
	/// </summary>
	bool NamesContext(Node node)
	{
		return node switch
		{
			Node.Construct(_, Construction.Expression { Text: var text }) => CodeReads(text, "context"),
			Node.Guard(var text, _)                                         => CodeReads(text, "context"),
			Node.Condition(var test, _)                                     => Runs(test).Any(text => CodeReads(text, "context")),
			Node.Choice { Selection: { } selection }                        => CodeReads(selection.Selector.Text, "context"),
			_                                                               => false,
		};
	}

	/// <summary>
	/// Whether anything the grammar runs while it reads is handed its context (docs/syntax.md §7.7): a `=>`, a guard or a
	/// selector that names it, where a grammar of the composition declares one, or a recognizer of the host that takes it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The context is the one thing a reading writes that a reading given up does not put back, and the one thing a hook
	/// may answer from besides its arguments and the text (§7.2). Where nothing is handed it, what is read from one place
	/// under the same captures and marks is read the same however often it is asked; where a hook is, a second reading may
	/// find what the first one wrote.
	/// </para>
	/// <para>
	/// Asked of every rule, whether a publication reaches it or not, and of what a recovery reads to find its place again:
	/// a yes for a rule nothing reads costs a source read twice where once would do, and a no would cost an answer. A name
	/// spelled <c>context</c> where no grammar declares one is a capture of the author's, and is handed nothing.
	/// </para>
	/// </remarks>
	bool HandsContext()
	{
		// Found once, such a hook is not looked for again: the passes copy and move what the author wrote, and a rule
		// nothing reaches is dropped only after the last of these questions. A no is asked again, of the bodies as they
		// then stand.
		if (_handsContext)
			return true;

		var declared = DeclaresContext();

		foreach (var rule in _rules)
		{
			if (!_bodies.TryGetValue(rule, out var body))
				continue;

			foreach (var node in NodeWalk.Reading(body, _recoveries))
				if (node is Node.External { UsesContext: true } || declared && NamesContext(node))
					return _handsContext = true;
		}

		return false;
	}

	/// <summary>Whether a hook that is handed the context has been found (<see cref="HandsContext"/>).</summary>
	bool _handsContext;

	/// <summary>
	/// Whether a grammar of the composition declares a context: the one being compiled, or one it is built on.
	/// </summary>
	/// <remarks>
	/// Asked of what binding recorded, a declaration a namespace, and not of the type handed to the parse, which is worked
	/// out last (<see cref="ReconcileContexts"/>): a pass that runs before that would read no context where only an
	/// included grammar declares one.
	/// </remarks>
	bool DeclaresContext()
	{
		return Declares(_model.Root);

		static bool Declares(GrammarNamespace ns)
		{
			return ns.Context is not null || ns.Nested.Any(Declares);
		}
	}

	/// <summary>Why a capture or a parameter may not be called <c>context</c> where the grammar declares one (GRAM4012).</summary>
	static string ContextNameMessage(string what)
	{
		return $"'context' is the name the generated parser gives the grammar's context (docs/syntax.md §7.7), which this grammar " +
			$"declares, and the code of this rule writes it, so {what} may not take it.";
	}

	/// <summary>
	/// A parameter of a rule called by a reserved name, said once for the rule as it was written: its
	/// specializations are clones of one declaration.
	/// </summary>
	/// <remarks>
	/// A value parameter is a parameter of every method the rule's <c>=&gt;</c> and <c>when</c> are written
	/// into, beside the parser's own; a recognizer parameter is not, and is refused the same, so that
	/// a name means one thing whatever the parameter holds.
	/// </remarks>
	void CheckParameterNames(RuleSymbol rule)
	{
		if (rule.Declaration is null)
			return;

		// A parameter is a record of its name, its type and where it was written, which the clones
		// share and two parameters written apart do not.
		foreach (var parameter in rule.Declaration.Params)
			if (SuppliedNames.Reserved.Contains(parameter.Name) && _parametersTold.Add(parameter))
				Report(ReservedCaptureName, ReservedNameMessage(parameter.Name, "a parameter"), parameter.At);
	}

	readonly HashSet<Param> _parametersTold = [];

	/// <summary>What a capture is not allowed to be, which is now one thing.</summary>
	/// <remarks>
	/// <para>
	/// A capture under a repetition used to be the other: text captured somewhere that was
	/// not the whole of what repeats was refused, because the value was the span from the
	/// first turn to the last and anything else in the loop lay inside it. The turns are
	/// joined now, so the shape is ordinary — and it was never refused as widely as it
	/// read, since the check looked only at the innermost repetition.
	/// </para>
	/// <para>
	/// Inside a lookahead a capture belongs to a machine of its own that answers yes or no
	/// and hands nothing back, and that is still not built.
	/// </para>
	/// </remarks>
	void CheckCaptures(Node node, RuleSymbol rule, bool inLookahead = false)
	{
		if (node is Node.Capture(var name, _))
		{
			// The supplied names of §7.3 and §8.2 become parameters of the method a `=>`
			// turns into, so a capture of the same name wants a parameter that is already
			// taken. The prefix makes that unlikely; this is what happens when an author
			// writes one anyway. Refused rather than resolved either way round:
			// `parserText` would otherwise mean the matched extent in one rule and
			// something else in the next, and the alternative — generated code that does
			// not compile — points at a file the author did not write.
			if (SuppliedNames.Reserved.Contains(name))
				Report(ReservedCaptureName, ReservedNameMessage(name, "a capture"), rule.Declaration!.At);

			// The grammar's own context is a parameter of a method that writes its name (§7.7), and a capture of that name
			// is a second. Where nothing the rule writes names it, it is no parameter and the capture is the author's.
			else if (name == "context" && (_context ?? _model.Context) is not null && WritesContext(rule))
				Report(ReservedCaptureName, ContextNameMessage("a capture"), rule.Declaration!.At);

			// A capture inside a repetition that is not the whole of what repeats used to be
			// refused here, on the grounds that the text of the turns could not be told from
			// the text between them. It can: each turn records an entry of its own, and §10's
			// value is those joined rather than the span they lie in. The refusal was also
			// never quite the rule it read as — it looked only at the innermost repetition,
			// so `(t: A+ & '-'){2}` passed it and answered with the dashes in.
			if (inLookahead)
				ReportCapturedInLookahead(name, rule);
		}

		var lookings = inLookahead || node is Node.Lookahead;

		foreach (var child in node.Children)
			CheckCaptures(child, rule, lookings);
	}

	/// <summary>
	/// Every name inside a lookahead of every rule, told (GRAM4006) before the rules' values are decided: one error is said at
	/// one place, and where a rule has this fault and another at its declaration (GRAM4007, GRAM4008, GRAM4039) this is the one
	/// told, whether or not the rule has a value of its own; the other follows once the name is out of the lookahead.
	/// <see cref="CheckCaptures"/> tells the same of a rule as the passes left it, which says nothing twice.
	/// </summary>
	void CheckLookaheadCaptures()
	{
		foreach (var rule in _rules)
			if (rule.Declaration is not null && !_refusedPairs.Contains(rule) && _bodies.TryGetValue(rule, out var body))
				foreach (var look in NodeWalk.Descendants(body).OfType<Node.Lookahead>())
					foreach (var capture in NodeWalk.Descendants(look.Body).OfType<Node.Capture>())
						ReportCapturedInLookahead(capture.Name, rule);
	}

	void ReportCapturedInLookahead(string name, RuleSymbol rule)
	{
		Report(
			UnbuiltCapture,
			$"'{name}' is captured inside a lookahead in '{rule.Name}', which is not built: " +
			"what a lookahead records on the way is dropped whether it matched or not, so " +
			$"the capture would never reach '{rule.Name}'. Capture the lookahead itself — " +
			"'?=X' produces X's value (docs/syntax.md §3.4) — or read the same thing again " +
			"after it.",
			rule.Declaration!.At);
	}

	/// <summary>
	/// <paramref name="node"/> with every refused call in it standing as something that reads,
	/// for asking whether the node matches nothing on its own account.
	/// </summary>
	Node WithoutRefused(Node node)
	{
		return node switch
		{
			_ when _refused.Contains(node)          => new Node.Element(false, [], [], []),
			Node.Sequence(var parts)                => new Node.Sequence([.. parts.Select(WithoutRefused)]),
			Node.Choice(var alternatives)           => new Node.Choice([.. alternatives.Select(WithoutRefused)]),
			Node.Repeat(var body, var min, var max) => new Node.Repeat(WithoutRefused(body), min, max),
			Node.Capture(var name, var body)        => new Node.Capture(name, WithoutRefused(body)),
			Node.Construct(var body, var how)       => new Node.Construct(WithoutRefused(body), how),
			Node.Atomic(var body)                   => new Node.Atomic(WithoutRefused(body)),
			Node.Marked(var body, var text)         => new Node.Marked(WithoutRefused(body), text),
			Node.Bind bind                          => bind with { Body = WithoutRefused(bind.Body) },
			Node.Counted counted                    => counted with { Body = WithoutRefused(counted.Body) },
			Node.Block block                        => block with { Opener = WithoutRefused(block.Opener), Body = WithoutRefused(block.Body) },
			_                                       => node,
		};
	}

	void CheckRepetitions(Node node, RuleSymbol rule)
	{
		// A count by a length is refused over an empty body as a count by numbers is, bounded
		// or not: a turn that reads nothing is one the reader and the engine would count apart.
		var looped = node switch
		{
			Node.Repeat(var body, _, var max) when max != 1 => body,
			Node.Counted(var body, _, _)                     => body,
			_                                                => null,
		};

		// Not where only a refused call makes the body match nothing: its refusal is the mistake
		// told (Refused). Where the body matches nothing without it, it is told as ever.
		if (looped is not null && IsNullable(looped) &&
			(_refused.Count == 0 || IsNullable(WithoutRefused(looped))))
		{
			Report(
				NullableRepetition,
				rule.IsBuiltIn && rule.Name == "word"
					? "'wordboundary' can match without consuming input, and 'word' is a run of it, so the run would " +
						"not terminate: a boundary names the characters that continue a word (docs/syntax.md §4.6)."
					: $"The body of a repetition in '{rule.Name}' can match without consuming input, so the repetition would not terminate.",
				_repetitionsAt.TryGetValue(node, out var at) ? at : rule.Declaration?.At ?? default);
		}
		else if (looped is not null && TurnMayStand(looped) && (_refused.Count == 0 || TurnMayStand(WithoutRefused(looped))))
		{
			// A recognizer of the host may succeed without moving (§7.2) unless its site is marked to read something, so a
			// body that reads nothing where one stands is a body that may read nothing, as one the grammar spells is: in a
			// repetition as written, as trivia spaces it, or as a left recursion is folded into it, the same as the pure
			// branch above asks them all.
			ReportStandingTurn(node, looped, rule);
		}

		foreach (var child in node.Children)
			CheckRepetitions(child, rule);
	}

	/// <summary>
	/// Tells a repetition whose turn may read nothing only where a recognizer of the host stands: which recognizer, in
	/// which rule, and the two ways out.
	/// </summary>
	void ReportStandingTurn(Node repetition, Node turn, RuleSymbol rule)
	{
		var authored = Authored(rule);
		var at       = _repetitionsAt.TryGetValue(repetition, out var written) ? written : authored.Declaration?.At ?? rule.Declaration?.At ?? default;
		var what     = _folds.TryGetValue(rule, out var fold) && ReferenceEquals(fold.Loop, repetition)
			? $"The steps of the left recursion in '{authored.Name}' can match without consuming input"
			: $"The body of a repetition in '{authored.Name}' can match without consuming input";

		if (StandingHook(turn, rule, []) is not var (hook, site))
		{
			Report(NullableRepetition, what + " where a recognizer of the host succeeds without moving, so the repetition would not terminate.", at);

			return;
		}

		var held = ReferenceEquals(site, rule) || ReferenceEquals(Authored(site), authored) ? "" : $" (its site is in '{Authored(site).Name}')";

		Report(
			NullableRepetition,
			$"{what} where the recognizer '@{hook}' succeeds without moving{held}, so the repetition would not terminate. " +
			$"Where '@{hook}' reads something whenever it succeeds, mark its site so, '@{{{hook}:+}}' (docs/syntax.md §3.3); " +
			"where it may read nothing, read it outside the repetition, before it and after each turn: for example " +
			"'@Ws & ('a' & @Ws)*' for '(@Ws | 'a')*'.",
			at);
	}

	/// <summary>
	/// The rules that may read nothing where a recognizer of the host may stand, for the bodies as the checks find them:
	/// worked out once, when a repetition first asks.
	/// </summary>
	HashSet<RuleSymbol>? _repetitionStanding;

	/// <summary>
	/// Whether <paramref name="node"/> may read nothing, a recognizer of the host whose site is not marked to read
	/// counted as reading nothing.
	/// </summary>
	bool TurnMayStand(Node node)
	{
		_repetitionStanding ??= StandingForBothSides();

		return FirstSets.Nullable(node, _repetitionStanding.Contains, _boundBodies, hosts: true);
	}

	/// <summary>Whether <paramref name="node"/> may read nothing only where a recognizer of the host stands.</summary>
	bool StandsThroughHook(Node node)
	{
		return TurnMayStand(node) && !IsNullable(node);
	}

	/// <summary>
	/// A recognizer of the host that <paramref name="node"/> may read nothing through, and the rule its site is in, found
	/// along the parts that may stand and only where they read nothing through a recognizer: the one to mark, or to move
	/// out of the repetition. Null where there is none.
	/// </summary>
	(string Name, RuleSymbol Site)? StandingHook(Node node, RuleSymbol rule, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => StandingHook(node, rule, seen));

		switch (node)
		{
			case Node.External { MayStand: true } external:
				return (external.Name, rule);

			case Node.Call(var called, _):
				return seen.Add(called) && _bodies.TryGetValue(called, out var callee) && StandsThroughHook(callee)
					? StandingHook(callee, called, seen)
					: null;

			case Node.Same(var binding, _):
				foreach (var body in _boundBodies(binding))
					if (StandsThroughHook(body) && StandingHook(body, rule, seen) is { } bound)
						return bound;

				return null;

			case Node.Counted(var body, CountBound.Length(var binding, _), _):
				foreach (var measured in _boundBodies(binding))
					if (StandsThroughHook(measured) && StandingHook(measured, rule, seen) is { } length)
						return length;

				return StandsThroughHook(body) ? StandingHook(body, rule, seen) : null;

			// Lookaheads and the like read nothing whatever stands in them: no path through them.
			case Node.Lookahead or Node.Behind:
				return null;

			default:
				foreach (var child in node.Children)
					if (StandsThroughHook(child) && StandingHook(child, rule, seen) is { } found)
						return found;

				return null;
		}
	}

	/// <summary>
	/// A rule that can reach itself without consuming anything first. Nullability is
	/// what makes this more than a syntactic check: `A = B &amp; A` is left-recursive
	/// exactly when `B` is nullable.
	/// </summary>
	void CheckLeftRecursion(RuleSymbol start)
	{
		// Direct left recursion is rewritten (§4.3), so what is left to refuse is what the
		// rewrite cannot take: a rule reaching itself through another one. A rule whose leading
		// self-call is bound was refused for that already, and is not one that reaches itself
		// through another rule.
		if (!_boundHeads.Contains(start) && (_leftCalls ??= new CallGraph(_bodies.Keys, LeftCalls)).Recurses(start))
			Report(
				LeftRecursion,
				$"'{start.Name}' reaches itself on the left through another rule, which is not " +
				"built (docs/syntax.md §4.3). A rule that calls itself leftmost is rewritten, and " +
				"so is one reaching itself through rules that only forward; an intermediary that " +
				"contributes operands or a '=>' of its own is not. Written as one rule whose tail " +
				"is a choice of the steps, the same language folds.",
				start.Declaration!.At);
	}

	/// <summary>Which rule calls which before consuming anything, for <see cref="CheckLeftRecursion"/>.</summary>
	/// <remarks>
	/// A rule reaches itself on the left exactly when it stands in a cycle of this graph, which
	/// its components say for every rule at once. Asked by walking down from each rule instead,
	/// as it was, a chain of rules each calling the next on the left was walked again from every
	/// rule in it, and by recursion a frame per rule.
	/// </remarks>
	CallGraph? _leftCalls;

	/// <summary>The rules a rule's body calls before it has to consume: what leads it.</summary>
	IEnumerable<RuleSymbol> LeftCalls(RuleSymbol rule)
	{
		var called  = new List<RuleSymbol>();
		var pending = new Stack<Node>();

		pending.Push(_bodies[rule]);

		while (pending.Count > 0)
		{
			switch (pending.Pop())
			{
				case Node.Call(var callee, _):
					called.Add(callee);

					break;

				// What leads the sequence: each part up to the first that has to consume.
				case Node.Sequence(var nodes):
					foreach (var child in nodes)
					{
						pending.Push(child);

						if (!IsNullable(child))
							break;
					}

					break;

				case Node.Choice(var nodes):
					foreach (var child in nodes)
						pending.Push(child);

					break;

				case Node.Capture  (_, var captured):    pending.Push(captured); break;
				case Node.Bind     (_, var bound, _):    pending.Push(bound);    break;
				case Node.Counted  (var counted, _, _):  pending.Push(counted);  break;
				case Node.Construct(var built, _):       pending.Push(built);    break;
				case Node.Atomic   (var atomic):         pending.Push(atomic);   break;
				case Node.Marked   (var marked, _):      pending.Push(marked);   break;
				case Node.Repeat   (var repeated, _, _): pending.Push(repeated); break;
				case Node.Lookahead(_, var ahead):       pending.Push(ahead);    break;

				// The opener, then the body where the opener may match nothing: a sequence of the two. The role
				// pattern is read only after a line break, which consumes.
				case Node.Block block:
					pending.Push(block.Opener);

					if (IsNullable(block.Opener))
						pending.Push(block.Body);

					break;
			}
		}

		return called;
	}

	/// <summary>Whether a node reads a Std.Nested refused for its arguments, itself or through what it calls.</summary>
	/// <remarks>With a stack of its own: a chain of calls is as long as the grammar makes it, and a frame per rule of it put the limit on the thread.</remarks>
	bool ReachesRefusedPair(Node node, HashSet<RuleSymbol> seen)
	{
		var pending = new Stack<Node>();

		pending.Push(node);

		while (pending.Count > 0)
		{
			var at = pending.Pop();

			if (at is Node.Call(var called, _))
			{
				if (_refusedPairs.Contains(called))
					return true;

				if (seen.Add(called) && _bodies.TryGetValue(called, out var body))
					pending.Push(body);

				continue;
			}

			foreach (var child in at.Children)
				pending.Push(child);
		}

		return false;
	}

	/// <summary>
	/// `trivia` has to accept empty input. That single condition is what lets it be
	/// inserted everywhere without doubling (§4.5), so it is worth a message of its own.
	/// </summary>
	void CheckTrivia()
	{
		foreach (var trivia in _model.Trivia.Values.Distinct())
		{
			// Not where a refused Std.Nested is read: what it would read is not known, and the
			// refusal (GRAM4037) is what there is to say.
			if (trivia.Declaration is null || IsNullable(_bodies[trivia]) || ReachesRefusedPair(_bodies[trivia], []))
				continue;

			Report(
				TriviaNotNullable,
				"'trivia' must accept empty input: it is inserted between every pair of operands, and a required match would demand whitespace everywhere.",
				trivia.Declaration.At);
		}
	}
}
