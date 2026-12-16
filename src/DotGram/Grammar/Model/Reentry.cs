using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// The rules a reading may enter again where it already stands in them: a rule that reaches
/// itself on the left once a recognizer of the host may succeed without moving (docs/syntax.md
/// §7.2).
/// </summary>
/// <remarks>
/// <para>
/// The check for left recursion (§4.3) takes a recognizer at its word, that it consumes: that is
/// what its <c>ref</c> says, and a rule that reaches itself only past one is not left-recursive to
/// it. Nothing in §7.2 asks a recognizer to move when it succeeds, though, and one that does not
/// will not move on the next entry either, since its answer depends only on its arguments and the
/// text — so such a rule, entered again at the position it is already being read at, would go
/// round for ever. These are the rules <see cref="FirstSets.StandsStill"/> finds for a repetition,
/// found for a recursion.
/// </para>
/// <para>
/// Every such rule is still compiled, and the grammar still built, and told (GRAM5021). Where nothing
/// is read after the call back (<see cref="Blocking"/>), the rule is marked: it gets a check at its
/// entry, which cuts an entry at a position the rule already stands at, at once (the reader and the
/// engine print it from this fact). Where something is, a parse may need the rule entered there more
/// than once, and no check on the rule and the position is exact: such a rule is not marked but
/// bounded (<see cref="Bounded"/>): its entries at one position are counted, and one deeper than the
/// input left could need fails, so that every parse ends. Nothing of a bounded rule is remembered, so it compiles only
/// where its cycle is a chain (<see cref="Chained"/>), whose count adds at most the square of the input left to what a
/// refusal costs without it; any other bounded cycle is an error (GRAM5021). Every other rule is written as it always was.
/// </para>
/// <para>
/// Worked out once a graph, on the graph as it is emitted: after every pass that makes or rewrites
/// a rule, so that a cycle that appears only in a rule a lift made is found too. Not at all for a
/// grammar that calls no recognizer.
/// </para>
/// </remarks>
static class Reentry
{
	/// <summary>A rule can come back to itself without reading anything, through a recognizer of the host.</summary>
	public const string Reenters = "GRAM5021";

	/// <summary>
	/// How a rule comes back to itself: the other rules on the way, and the recognizers whose standing still lets it —
	/// each under the name the author wrote.
	/// </summary>
	public sealed record Cycle(string Rule, IReadOnlyList<string> Through, IReadOnlyList<string> Recognizers);

	sealed class Facts
	{
		/// <summary>Every rule that can come back to itself where it stands, cut at once or not.</summary>
		public readonly HashSet<RuleSymbol> Found = [];

		/// <summary>The rules cut at once: those of a cycle that passes on what follows it unchanged.</summary>
		public readonly HashSet<RuleSymbol> Marked = [];

		/// <summary>The rules that come back to themselves where they stand and are not cut at once: their entries at one position are counted.</summary>
		public readonly HashSet<RuleSymbol> Bounded = [];

		public readonly List<(RuleSymbol Closing, Cycle Cycle, bool Cut, bool Refused, string? Kept, Blocks Why, Break? Unchained)> Told = [];
	}

	static readonly Facts None = new();

	static readonly ConditionalWeakTable<RecognitionGraph, Facts> _facts = new();

	/// <summary>
	/// Whether a rule may be entered again where it already stands, and comes back to itself only where nothing is left
	/// to read after the call back: an entry of it at the position of a live entry of it is then read exactly as that one
	/// was, and fails at once (see the remarks).
	/// </summary>
	/// <remarks>
	/// <para>
	/// Such a rule's cycle passes on what follows it unchanged: every call around it, in the rules as they are emitted,
	/// is the last thing its alternative reads — not inside a lookahead, a repetition that may turn again, a <c>{ }</c>, a
	/// binding of the text, or a rule read at a strength, whose operators are read after the call. So an entry at the
	/// position of a live entry of the same rule has the same rule, position and continuation as that one, and reads what
	/// it read, step for step, to the same entry again: without the check it never comes back, and failing it as an
	/// alternative changes no answer a parse without the check gives.
	/// </para>
	/// <para>
	/// Not so where what is read depends on more than the text and the position: a <c>when</c> or a <c>switch</c> that
	/// reads a value the cycle builds, which grows with the depth, or a hook on the cycle that reads or writes the
	/// <c>context</c>. Such a rule, like one with something left to read after the call back, is not marked: it is read as
	/// it is written, and its entries at one position are counted instead (<see cref="Bounded"/>).
	/// </para>
	/// </remarks>
	public static bool Marked(RecognitionGraph graph, RuleSymbol rule)
	{
		return Of(graph).Marked.Contains(rule);
	}

	/// <summary>
	/// Whether a rule can come back to itself where it stands and is not marked: its live entries at one position are
	/// counted, and an entry deeper than the input left from there, plus one, fails as an alternative does, so that every
	/// parse ends.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Reading is a search in depth over every way the rule can be read. Where each way round reads at least one
	/// character after the call back, a reading that ends with <c>k</c> entries of the rule live at one position has read
	/// at least <c>k - 1</c> characters from there, so an entry deeper than the input left plus one is on no way to a
	/// reading that ends: cutting it takes away only ways that fail, or that the search would never have come back from,
	/// and leaves every other in its order. There the count changes no answer a parse without it gives, whatever a guard on
	/// the way reads of the values the levels build, and ends every parse that went round in this rule.
	/// </para>
	/// <para>
	/// Elsewhere the levels at one position may differ by more than the text, and a reading may need the rule entered there
	/// more often: where a way round may read nothing after the call back and a guard reads a value that grows with each
	/// level, where a hook on the way reads or writes the <c>context</c> (what a cut entry would have written is gone for
	/// the readings after it), or where a lookahead, braces or a repetition sees what an entry answers. Such a rule is
	/// counted all the same: a reading that needed it deeper than the input left plus one at one position is refused, and
	/// in return no parse goes round for ever.
	/// </para>
	/// <para>
	/// What a refusal costs is another matter: nothing of a bounded rule is remembered, and each entry at a position reads
	/// again every reading the entry below it offers. Only a chain (<see cref="Chained"/>) keeps what the count adds to a
	/// factor of the square of the input left; a bounded rule whose cycle is not one is refused at compile time, and stays in
	/// this set so that a test that takes the chain test away (<see cref="ChainTestDisabledForTesting"/>) compiles it as
	/// before.
	/// </para>
	/// </remarks>
	public static bool Bounded(RecognitionGraph graph, RuleSymbol rule)
	{
		return Of(graph).Bounded.Contains(rule);
	}

	/// <summary>The rules of a graph with a check at their entry, marked or bounded, in the order of its rules.</summary>
	public static IReadOnlyList<RuleSymbol> CheckedRules(RecognitionGraph graph)
	{
		var facts = Of(graph);

		return [.. graph.Rules.Where(rule => facts.Marked.Contains(rule) || facts.Bounded.Contains(rule))];
	}

	/// <summary>Whether a rule can come back to itself where it stands, through a recognizer that does not move: marked or not.</summary>
	public static bool Found(RecognitionGraph graph, RuleSymbol rule)
	{
		return Of(graph).Found.Contains(rule);
	}

	/// <summary>Whether any rule of the graph is marked or bounded: where none is, nothing of the check is written.</summary>
	public static bool Any(RecognitionGraph graph)
	{
		var facts = Of(graph);

		return facts.Marked.Count > 0 || facts.Bounded.Count > 0;
	}

	/// <summary>The marked rules of a graph, in the order of its rules.</summary>
	public static IReadOnlyList<RuleSymbol> MarkedRules(RecognitionGraph graph)
	{
		var facts = Of(graph);

		return [.. graph.Rules.Where(facts.Marked.Contains)];
	}

	/// <summary>The rules of a graph that can come back to themselves where they stand, marked or not, in the order of its rules.</summary>
	public static IReadOnlyList<RuleSymbol> FoundRules(RecognitionGraph graph)
	{
		var facts = Of(graph);

		return [.. graph.Rules.Where(facts.Found.Contains)];
	}

	/// <summary>
	/// What the build says of the rules that can come back to themselves: once a cycle, on the rule that closes it, as
	/// Information — the grammar is sound, and a recognizer that always moves never meets the cycle.
	/// </summary>
	/// <param name="tried">
	/// What a rewrite the message would suggest leaves of the alternative it rewrites, where the grammar so rewritten
	/// compiles, and null where it does not: a rewrite is suggested only where it does. Null where the caller has no
	/// text to try one on, and none is suggested.
	/// </param>
	public static IReadOnlyList<GramDiagnostic> Check(RecognitionGraph graph, Func<Rewrite, string?>? tried = null)
	{
		var told = new List<GramDiagnostic>();

		var facts = Of(graph);

		foreach (var (closing, cycle, cut, refused, kept, why, unchained) in facts.Told)
		{
			var at       = (closing.Declaration ?? graph.Origin(closing).Declaration)?.At;
			var through  = cycle.Through.Count == 0 ? "" : $" through {Joined([.. cycle.Through.Select(static name => $"'{name}'")])}";
			var standing = cycle.Recognizers.Count == 0 ? "a recognizer of the host" : Joined([.. cycle.Recognizers.Select(static name => "@" + name)]);
			var succeed  = cycle.Recognizers.Count > 1 ? "succeed" : "succeeds";
			var marked   = Marked(cycle.Recognizers, graph);

			// A counted cycle that is not a chain is refused, whatever else was said of it.
			if (unchained is not null)
			{
				var unbounded = (why & Blocks.Context) != 0
					? " A hook on the cycle names the 'context', so no reading of it may be skipped either: a cycle like this one " +
						"cannot be read in time bounded by a power of the input."
					: graph.Recoveries.Count > 0
						? " The grammar recovers, and a recovery records what it rejected on every reading, so no reading of the cycle " +
							"may be skipped either: a cycle like this one cannot be read in time bounded by a power of the input."
						: "";

				var fixes = Fixes(unchained, tried, marked, out var named);

				told.Add(new GramDiagnostic(
					Reenters,
					$"'{cycle.Rule}' can come back to itself{through} without reading anything where {standing} {succeed} without " +
					"moving (docs/syntax.md §7.2), and its cycle is not a chain, the one shape whose count alone adds no more than a " +
					$"power of the input to a refusal: {unchained.Reason}. Read as it is written, a refused input could " +
					$"take time that grows faster than any power of its length, so the rule is refused.{unbounded}" +
					$"{fixes}{MarkedElsewhere(marked, named)}",
					at?.Position ?? 0,
					at?.Length ?? 0,
					GramSeverity.Error));

				continue;
			}

			// The message of a rule the rewrite cannot take said of it why it is read as written, and that is the reason; the one below,
			// which names a guard or a hook, is not.
			if (refused && !cut)
				continue;

			// Where nothing is read after the call back and nothing but the text is read on the way, an entry where one already
			// stands is cut at once; elsewhere a parse may need several there, and the rule's entries at a position are counted.
			// Where something has to be read after every call back and nothing else keeps the cut away, the count changes no
			// answer; elsewhere it may.
			var exact = why == Blocks.Reads || why == (Blocks.Reads | Blocks.Value) || why == (Blocks.Reads | Blocks.Strength);
			var said  = cut
				? "An entry of it where one already stands, with nothing read after the call back, would only repeat that " +
					"one, and fails as an alternative does instead of going round for ever."
				: $"No entry of it is cut at once: {Said(why)}" +
					((why & Blocks.Reads) == 0 || (why & Blocks.Inside) != 0 ? "" :
						kept is not null ? $", and it is not read as its left recursion without the recognizer either: {kept}" :
						cycle.Through.Count > 0 ? ", and it is not read as its left recursion without the recognizer either: the " +
							"recognizer and the call back are not in one alternative of a rule that calls itself, which is the one shape " +
							"read so (write the recognizer before the call back in the rule that comes back)" : "") +
					". The rule is read as it is written, and where the recognizer does not move, its entries at one position " +
					"are counted: one deeper than the input left from there, plus one, fails as an alternative does, so every parse " +
					"ends. " +
					(exact
						? "Every way back reads something after the call back, so a reading that ends never needs it deeper, and the " +
							"count changes no answer."
						: "What an entry reads may depend on more than the text and the position, so a reading that needed the rule " +
							"entered more often than that at one position is not found: the input is refused, or read another way.") +
					" The cycle is a chain — one call back for each of its rules, read past one way, and followed round the " +
					"cycle by nothing or by something that always reads, nothing else it calls coming back to a rule that " +
					"counts — so the count adds at most the square of the input left to what a refusal costs without it, the " +
					"cube for a search over refused starts.";

			told.Add(new GramDiagnostic(
				Reenters,
				$"'{cycle.Rule}' can come back to itself{through} without reading anything where {standing} " +
				$"{succeed} without moving, which a recognizer may do (docs/syntax.md §7.2). {said} Where the recognizer " +
				"reads something whenever it succeeds, its site marked so and the rule written as a repetition — " +
				"'Frames = @{ReadFrame:+}* & eof' for 'Frames = @ReadFrame & Frames | eof' — needs no such check; an " +
				$"unmarked recognizer in a repetition is GRAM4001.{MarkedElsewhere(marked, null)}",
				at?.Position ?? 0,
				at?.Length ?? 0,
				GramSeverity.Info));
		}

		return told;
	}

	/// <summary>
	/// The recognizers a cycle stands through that another site of the grammar marks to read something (<c>@Op:+</c>):
	/// the site on the cycle is not marked, and may be meant to be.
	/// </summary>
	static SortedSet<string> Marked(IReadOnlyCollection<string> standing, RecognitionGraph graph)
	{
		var marked = new SortedSet<string>(StringComparer.Ordinal);

		foreach (var body in graph.Bodies.Values)
			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.External { Least: > 0, Name: var name } && standing.Contains(name))
					marked.Add(name);

		return marked;
	}

	/// <summary>
	/// What is said of the recognizers another site marks to read something (<see cref="Marked"/>), but the hook the fixes
	/// already named so (<paramref name="named"/>), which they told to mark this site. Empty where none is left.
	/// </summary>
	static string MarkedElsewhere(SortedSet<string> all, string? named)
	{
		var marked = all.Where(name => "@" + name != named).ToList();

		if (marked.Count == 0)
			return "";

		var names = Joined([.. marked.Select(static name => "@" + name)]);
		var marks = Joined([.. marked.Select(static name => $"'@{name}:+'")]);

		return marked.Count == 1
			? $" {names} is marked to read something at another site: where it reads something here too, mark this site, {marks}."
			: $" {names} are marked to read something at other sites: where they read something here too, mark these sites, {marks}.";
	}

	static Facts Of(RecognitionGraph graph)
	{
		return _facts.GetValue(graph, static graph => Unchecked ? None : Work(graph));
	}

	/// <summary>
	/// For a test that weighs the check against its absence: marks nothing in the graphs worked out on this
	/// thread while it is set. Not a setting: a parser compiled with it may go round for ever.
	/// </summary>
	internal static bool Unchecked
	{
		get { return _unchecked; }
		set { _unchecked = value; }
	}

	[ThreadStatic]
	static bool _unchecked;

	/// <summary>
	/// For a test that weighs what a counted cycle costs: takes every counted cycle worked out on this thread while it
	/// is set for a chain, so that one the build refuses compiles and is counted as it would be without the chain test.
	/// Not a setting: a refusal of such a parser can take time that grows faster than any power of the input.
	/// </summary>
	internal static bool ChainTestDisabledForTesting
	{
		get { return _chainTestDisabled; }
		set { _chainTestDisabled = value; }
	}

	[ThreadStatic]
	static bool _chainTestDisabled;

	static Facts Work(RecognitionGraph graph)
	{
		if (!FirstSets.HostsMayStand(graph))
			return None;

		// What each rule calls on the left, once a recognizer may stand still, and through which
		// recognizers each such call was reached; and what it calls on the left as the check for
		// left recursion counts it, where a cycle is ordinary left recursion, refused or rewritten.
		var standing = new Dictionary<RuleSymbol, Dictionary<RuleSymbol, SortedSet<string>>>();

		foreach (var pair in graph.Bodies)
			standing[pair.Key] = LeftCalls(pair.Value, graph, hosts: true);

		var loose = new CallGraph(graph.Rules, rule => standing.TryGetValue(rule, out var calls) ? calls.Keys : []);

		if (!graph.Rules.Any(loose.Recurses))
			return None;

		var plain = new CallGraph(
			graph.Rules,
			rule => graph.Bodies.TryGetValue(rule, out var body) ? LeftCalls(body, graph, hosts: false).Keys : []);

		var facts   = new Facts();
		var order   = new Dictionary<RuleSymbol, int>();
		var arounds = new List<HashSet<RuleSymbol>>();

		foreach (var rule in graph.Rules)
			order[rule] = order.Count;

		foreach (var component in loose.Components)
		{
			var members = new HashSet<RuleSymbol>(component.Where(rule => loose.Recurses(rule) && !plain.Recurses(rule)));

			if (members.Count == 0)
				continue;

			// The way back is looked for through the whole component, which reaches itself through every rule of it.
			var around = new HashSet<RuleSymbol>(component);

			facts.Found.UnionWith(members);

			var why = Blocking(around, graph);
			var cut = why == Blocks.None;

			if (cut)
				facts.Marked.UnionWith(members);
			else
				facts.Bounded.UnionWith(members);

			// Told once, from the rule written first, on the rule whose call closes the cycle.
			var first = members.OrderBy(rule => order[rule]).First();

			var (cycle, closing) = Around(first, around, standing, graph);

			// Why the rewrite left the cycle as written, said of the rule that closes it or else of the first that says it.
			var kept = graph.StandingKept.TryGetValue(closing, out var because)
				? because
				: component.OrderBy(rule => order[rule]).Select(rule => graph.StandingKept.TryGetValue(rule, out var one) ? one : null).FirstOrDefault(static one => one is not null);

			facts.Told.Add((closing, cycle, cut, component.Any(graph.StandingRefused.Contains), kept, why, null));
			arounds.Add(around);
		}

		// A counted cycle is read without a memo, so only a chain keeps what the count adds to a refusal a power of the
		// input; whether it is one depends on every counted rule of the grammar, known only now.
		if (!ChainTestDisabledForTesting && facts.Bounded.Count > 0)
		{
			var counting = Reaching(facts.Bounded, graph, inward: true);

			for (var i = 0; i < facts.Told.Count; i++)
				if (!facts.Told[i].Cut)
					facts.Told[i] = facts.Told[i] with { Unchained = Chained(arounds[i], counting, facts.Bounded, graph) };
		}

		facts.Told.Sort((one, other) => order[one.Closing].CompareTo(order[other.Closing]));

		return facts;
	}

	/// <summary>What keeps a cycle from being cut at once (<see cref="Marked"/>): none, or every reason that holds.</summary>
	[Flags]
	internal enum Blocks
	{
		None      = 0,

		/// <summary>Something that has to read is read after a call back.</summary>
		Reads     = 1,

		/// <summary>What is read after a call back may read nothing, or may read something.</summary>
		MayRead   = 2,

		/// <summary>A call back stands inside a lookahead, braces, a repetition that may turn again, a count, a binding or a recovery.</summary>
		Inside    = 4,

		/// <summary>A rule of the cycle is read at a strength, its operators read after the call it climbs from.</summary>
		Strength  = 8,

		/// <summary>A hook the cycle reaches names the context.</summary>
		Context   = 16,

		/// <summary>A guard or a selector reads a value built by something that reads the cycle.</summary>
		Value     = 32,
	}

	/// <summary>
	/// Why a cycle does not pass on what follows it unchanged and read nothing but the text and the position on the way
	/// (<see cref="Marked"/>): the rules of a component, each call among them that may be reached without moving the last
	/// thing read, none of them read at a strength, no value built around it read by a guard, and no context.
	/// </summary>
	static Blocks Blocking(HashSet<RuleSymbol> around, RecognitionGraph graph)
	{
		var why = Blocks.None;

		// A rule read at a strength reads its operators after the call it climbs from.
		if (around.Any(graph.Climbing.ContainsKey))
			why |= Blocks.Strength;

		foreach (var rule in around)
			if (graph.Bodies.TryGetValue(rule, out var body))
				why |= After(body, around, graph);

		// What the cycle reads and what reads its values: every rule that reaches it, and every rule it reaches.
		var reaching = Reaching(around, graph, inward: true);
		var reached  = Reaching(around, graph, inward: false);

		foreach (var rule in reached)
			if (graph.Bodies.TryGetValue(rule, out var body) && NodeWalk.Reading(body, graph).Any(node => NamesContext(node, graph)))
				why |= Blocks.Context;

		foreach (var rule in reaching)
			if (graph.Bodies.TryGetValue(rule, out var body) && GuardsRead(body, reaching, graph))
				why |= Blocks.Value;

		return why;
	}

	/// <summary>
	/// What follows the calls of a body into the component that may be reached without moving: nothing, something that
	/// has to read, something that may read nothing, or a part that reads the call's answer besides its alternative.
	/// </summary>
	static Blocks After(Node body, HashSet<RuleSymbol> around, RecognitionGraph graph)
	{
		var why     = Blocks.None;
		var pending = new Stack<(Node Node, bool Last, bool Reads, bool Inside)>();

		pending.Push((body, true, false, false));

		while (pending.Count > 0)
		{
			var (node, last, reads, inside) = pending.Pop();

			switch (node)
			{
				case Node.Call(var callee, _):
					if (!around.Contains(callee))
						break;

					if (inside)
						why |= Blocks.Inside;
					else if (reads)
						why |= Blocks.Reads;
					else if (!last)
						why |= Blocks.MayRead;

					break;

				case Node.Sequence(var nodes):
				{
					// Whether something after each part has to read: the parts after it, or what follows the sequence.
					var after = new bool[nodes.Count];
					var then  = reads;

					for (var i = nodes.Count - 1; i >= 0; i--)
					{
						after[i] = then;
						then   |= !FirstSets.MayStandStill(nodes[i], graph);
					}

					for (var i = 0; i < nodes.Count; i++)
					{
						pending.Push((nodes[i], last && i == nodes.Count - 1, after[i], inside));

						if (!FirstSets.MayStandStill(nodes[i], graph))
							break;
					}

					break;
				}

				case Node.Choice(var nodes):
					foreach (var child in nodes)
						pending.Push((child, last, reads, inside));

					break;

				// An option reads nothing after its one turn; a repetition that may turn again reads its next turn.
				case Node.Repeat(var repeated, _, var most):
				{
					var recovers = graph.Recoveries.TryGetValue(node, out var recovery);

					pending.Push((repeated, last && most == 1 && !recovers, reads, inside || most != 1 || recovers));

					if (recovers)
						pending.Push((recovery!.Sync, false, reads, true));

					break;
				}

				// What builds a value or marks the extent reads nothing; a guard on a value is asked of the whole grammar.
				case Node.Capture  (_, var captured):    pending.Push((captured, last, reads, inside)); break;
				case Node.Construct(var built, _):       pending.Push((built, last, reads, inside));    break;
				case Node.Marked   (var marked, _):      pending.Push((marked, last, reads, inside));   break;

				// A lookahead goes back to where it began, a { } commits to what it read, a binding is read again later.
				case Node.Bind     (_, var bound, _):    pending.Push((bound, false, reads, true));    break;
				case Node.Counted  (var counted, _, _):  pending.Push((counted, false, reads, true));  break;
				case Node.Atomic   (var atomic):         pending.Push((atomic, false, reads, true));   break;
				case Node.Lookahead(_, var ahead):       pending.Push((ahead, false, reads, true));    break;

				// A block's body is read under a frame its opener made, which the level above does not read under: a
				// call into the cycle inside it does not pass what follows on unchanged.
				case Node.Block block:
					pending.Push((block.Opener, false, reads, true));
					pending.Push((block.Body, false, reads, true));

					if (block.RolePattern is { } pattern)
						pending.Push((pattern, false, reads, true));

					break;
			}
		}

		return why;
	}

	/// <summary>The condition of a chain a counted cycle fails (<see cref="Chained"/>).</summary>
	internal enum Unchained
	{
		/// <summary>The cycle's calls into itself are not one call for each of its rules.</summary>
		Calls,

		/// <summary>Something a rule of the cycle calls besides its call back reaches a counted rule, of this cycle or another.</summary>
		Nested,

		/// <summary>A call back stands inside an option, a repetition, a count, braces, a lookahead or a recovery.</summary>
		Inside,

		/// <summary>What is read before a call back may be read in more than one way.</summary>
		Prefix,

		/// <summary>What is read after the call backs, round the whole cycle, may read nothing or something.</summary>
		Remainder,

		/// <summary>The cycle, read where the recognizers before its call backs stand, reads some text in two ways.</summary>
		TwoWays,

		/// <summary>
		/// A recognizer among what the cycle reads, or braces, may be read where another reading reads something else, so
		/// that what it reads there may be what the other reads.
		/// </summary>
		Recognizer,

		/// <summary>Something the cycle reads cannot be followed to the characters it reads.</summary>
		Unfollowed,

		/// <summary>The search for such a text was past its budget.</summary>
		Budget,
	}

	/// <summary>Why a counted cycle is not a chain: the condition, what the message says of it, and the fix that fits.</summary>
	/// <param name="Hook">The hook a call back is read past, as the grammar writes it, or null where none is written there.</param>
	/// <param name="Moving">
	/// The rewrite that moves that hook after its call back, or null where the build would not offer it whatever came of
	/// trying it (<see cref="Chained"/>).
	/// </param>
	internal sealed record Break(Unchained Condition, string Reason, string Fix, string? Hook = null, Rewrite? Moving = null);

	/// <summary>
	/// A rewrite the build would suggest for a cycle it refuses, for the caller to try on the grammar's text: in each
	/// alternative of the cycle's rules where a hook stands before the call back, the hook moved after the call, or
	/// dropped.
	/// </summary>
	/// <param name="Rules">The rules of the cycle.</param>
	/// <param name="Cycle">Their names as the author wrote them: a call of one of them is a call back.</param>
	/// <param name="Hook">The hook the first such call back is read past, as the grammar writes it.</param>
	/// <param name="Drop">Whether the hook is dropped, for braced trivia to read what it read; moved after the call back otherwise.</param>
	internal sealed record Rewrite(IReadOnlyList<RuleSymbol> Rules, IReadOnlyList<string> Cycle, string Hook, bool Drop);

	/// <summary>A call into a cycle: every node from its rule's body down to it, and whether a recovery's synchronization holds it.</summary>
	sealed record Site(RuleSymbol Rule, IReadOnlyList<Node> Path, bool Recovered);

	/// <summary>
	/// Why a counted cycle is not a chain, or null where it is one: the one shape whose count alone adds no more than a
	/// power of the input to a refusal, although nothing of it is remembered.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A counted rule is read as it is written, with no memo, and each of its entries at a position re-reads every reading
	/// the entry below it offers. Where the entries at a position form one path — each rule of the cycle entered from one
	/// place, read past one way, each level offering one reading for each end — the count costs a refusal time quadratic in
	/// the input left from the start, since it holds the path to the input left. Every other counted cycle multiplies its
	/// readings with each level, and is refused. What a level reads outside the cycle is read again at each level, so it must
	/// hold no count of its own (condition 6): then it costs what the grammar costs without the count, and the count adds at
	/// most the square of the input left to it. This assumes, as §7.2 does, that a hook never calls back into the parser;
	/// it bounds calls, not the depth of the stack; and what the grammar costs without the count — a repetition read two
	/// ways, a choice that reads a shared recursive prefix again — stays what it is. A chain is a cycle where all of these
	/// hold:
	/// </para>
	/// <list type="number">
	/// <item><description>each rule of the cycle calls into it in one place, and those calls go once round through all of
	/// them: <c>'b' &amp; A</c> beside <c>@Still &amp; A</c>, or <c>G &amp; '+' &amp; G</c>, is a second;</description></item>
	/// <item><description>besides its call back, nothing a rule of the cycle calls, anywhere in its body, comes back to a
	/// rule that counts, of this cycle or another: an operand <c>D = N | '(' &amp; G &amp; ')'</c> under
	/// <c>G = @Ws &amp; G &amp; '+' &amp; D | …</c>, or an alias <c>O = E</c> after the operator, would be read again at each
	/// level and enter the count afresh further on;</description></item>
	/// <item><description>no call back stands inside an option, a repetition, a count, braces, a lookahead or a
	/// recovery, which could read it more than once, or not at all, at one position;</description></item>
	/// <item><description>what is read before each call back reads at most one way: recognizers of the host, guards,
	/// literals, classes, and lookaheads, braces and calls of rules that do not reach the cycle (braces keep their first
	/// reading; a called rule reads one way where its body does), but no choice or repetition;</description></item>
	/// <item><description>what is read after the call backs all the way round the cycle — after the call back in each rule,
	/// joined in the order the returns read them — is nothing at all, or reads at least one character on every way: a
	/// part that may read nothing or something (<c>'b'?</c>) doubles each level's readings. Judged round the whole cycle,
	/// so that <c>H = G &amp; '!'?</c> under <c>G = @Ws &amp; H &amp; '+' &amp; D</c> passes, the <c>'+'</c> reading
	/// something after the <c>'!'?</c>;</description></item>
	/// <item><description>the cycle, read where the recognizers before its call backs stand, reads no text in two ways,
	/// and the build can show it: the bases each rule offers followed by the way back, and then the whole way round
	/// repeated, are read with every part followed down to the characters it reads
	/// (<see cref="ExponentialRepetition.TwoReadings"/>), which finds every text read twice. A recognizer among them
	/// reads whatever it reads, so it has to stand where every reading comes to it — not beside an alternative, in an
	/// option or after a run that gives back — or what it reads may be what another way reads; one the call backs are read
	/// past reads nothing where a base begins, as it read nothing before the call back. Braces keep one reading and are
	/// held to the same, but what they begin with is known, and only a way that begins so can be mixed up with them. A
	/// part that cannot be followed — a rule that calls itself (unless braces keep one reading of it), a back-reference,
	/// a recognizer that is handed the context, a repetition that recovers — or a search past its budget makes the cycle
	/// no chain: what is not shown is not taken for safe.</description></item>
	/// </list>
	/// </remarks>
	/// <param name="counting">Every rule that reaches a counted rule of the grammar, at any position, the counted ones included.</param>
	/// <param name="counted">Every counted rule of the grammar.</param>
	static Break? Chained(HashSet<RuleSymbol> around, HashSet<RuleSymbol> counting, HashSet<RuleSymbol> counted, RecognitionGraph graph)
	{
		var rules = graph.Rules.Where(around.Contains).ToList();
		var sites = new Dictionary<RuleSymbol, List<Site>>();

		foreach (var rule in rules)
			sites[rule] = graph.Bodies.TryGetValue(rule, out var body) ? Sites(rule, body, around, graph) : [];

		if (Unchain(rules, sites, around, counting, counted, graph) is not { } broken)
			return null;

		// The fix that keeps the hook: a call back read past a hook, moved in front of it, is ordinary left recursion.
		// Not where a rule of the cycle may also end with a call that comes back into it — 'O' after the operator, over
		// 'O = E' — since the rule would then be recursive on both sides, which reads every run of operands in every
		// grouping; §4.3 refuses that where it is written in one alternative, and compiles it through another rule.
		var left = sites.Values.SelectMany(static one => one).FirstOrDefault(site => Hook(site, graph) is not null);

		if (left is null)
			return broken;

		var hook = Hook(left, graph)!;

		return rules.Any(rule => graph.Bodies.TryGetValue(rule, out var body) && Ending(body, graph).Overlaps(around))
			? broken with { Hook = hook }
			: broken with { Hook = hook, Moving = new Rewrite(rules, [.. rules.Select(rule => NameOf(rule, graph)).Distinct()], hook, Drop: false) };
	}

	/// <summary>
	/// The rules a body may end with a call of, and those such a rule may end with in turn: whatever may be the last
	/// thing read, past the parts after it that may read nothing.
	/// </summary>
	static HashSet<RuleSymbol> Ending(Node body, RecognitionGraph graph)
	{
		var found   = new HashSet<RuleSymbol>();
		var pending = new Stack<Node>();

		pending.Push(body);

		while (pending.Count > 0)
		{
			switch (pending.Pop())
			{
				case Node.Call(var callee, _):
					if (found.Add(callee) && graph.Bodies.TryGetValue(callee, out var called))
						pending.Push(called);

					break;

				// Each part from the last back to the first that has to read.
				case Node.Sequence(var nodes):
					for (var i = nodes.Count - 1; i >= 0; i--)
					{
						pending.Push(nodes[i]);

						if (!FirstSets.MayStandStill(nodes[i], graph))
							break;
					}

					break;

				case Node.Choice(var nodes):
					foreach (var node in nodes)
						pending.Push(node);

					break;

				case Node.Repeat   (var repeated, _, _):  pending.Push(repeated);  break;
				case Node.Counted  (var counted, _, _):   pending.Push(counted);   break;
				case Node.Capture  (_, var captured):     pending.Push(captured);  break;
				case Node.Construct(var built, _):        pending.Push(built);     break;
				case Node.Marked   (var marked, _):       pending.Push(marked);    break;
				case Node.Bind     (_, var bound, _):     pending.Push(bound);     break;
				case Node.Atomic   (var atomic):          pending.Push(atomic);    break;

				// Its opener and then its body, as a sequence of the two.
				case Node.Block block:                    pending.Push(new Node.Sequence([block.Opener, block.Body])); break;
			}
		}

		return found;
	}

	/// <summary><see cref="Chained"/> past the rules and their calls into the cycle.</summary>
	static Break? Unchain(
		List<RuleSymbol> rules, Dictionary<RuleSymbol, List<Site>> sites, HashSet<RuleSymbol> around,
		HashSet<RuleSymbol> counting, HashSet<RuleSymbol> counted, RecognitionGraph graph)
	{
		// One call into the cycle for each rule, and the calls one cycle through all of them.
		if (rules.FirstOrDefault(rule => sites[rule].Count != 1) is { } many)
			return Calls(many, sites[many], around, graph);

		var next    = rules.ToDictionary(rule => rule, rule => ((Node.Call)sites[rule][0].Path[^1]).Rule);
		var ordered = new List<RuleSymbol> { rules[0] };

		while (!ReferenceEquals(next[ordered[^1]], rules[0]) && ordered.Count <= rules.Count)
			ordered.Add(next[ordered[^1]]);

		if (ordered.Count != rules.Count)
			return Calls(rules[0], sites[rules[0]], around, graph);

		// Nothing else the cycle calls may come back to a counted rule: each level at a position would read it again, and it
		// would enter a count afresh further on.
		foreach (var rule in ordered)
		{
			var back = sites[rule][0].Path[^1];

			foreach (var other in Sites(rule, graph.Bodies[rule], counting, graph))
				if (!ReferenceEquals(other.Path[^1], back))
					return Nested(other, counting, counted, graph);
		}

		var reaching = Reaching(around, graph, inward: true);
		var after    = new Dictionary<RuleSymbol, List<Node>>();

		foreach (var rule in ordered)
		{
			var site = sites[rule][0];

			var (before, rest) = Parts(site.Path);

			if (Enclosing(site) is { } inside)
				return new Break(
					Unchained.Inside,
					$"the call back {Shown(site)} stands inside {inside}, which may read it more than once, or not at all, at one position",
					inside == "an option"
						? "Write the part with the call back as an alternative of its own, beside one without it, instead of an option."
						: $"Read the call back outside {inside}: a chain enters each of its rules straight from one alternative.");

			if (before.FirstOrDefault(part => !OneWay(part, reaching, graph, [])) is { } several)
				return new Break(
					Unchained.Prefix,
					$"what is read before the call back {Shown(site)}, '{Cut(several.ToString())}', may be read in more than one way",
					"Read only the hook, guards, single characters and braced parts before the call back, and a choice or a " +
					"repetition after it; trivia woven there reads one way where it is braced: 'trivia = { [' ']* }'.");

			after[rule] = rest;
		}

		// What the returns read on the whole way round, from the innermost rule out.
		var round = new List<Node>();

		for (var i = ordered.Count - 1; i >= 0; i--)
			round.AddRange(after[ordered[i]]);

		var nothing = round.All(ReadsNothing);

		if (!nothing && FirstSets.MayStandStill(new Node.Sequence(round), graph))
			return new Break(
				Unchained.Remainder,
				$"what is read after the call back{(ordered.Count > 1 ? "s on the way round" : "")}, " +
				$"'{Cut(new Node.Sequence(round).ToString())}', may read nothing or something, so each level doubles the " +
				"readings of the one below",
				"Make the step read something, or write it as a repetition: 'X & (sep? & X)*'.");

		// The recognizers the call backs are read past: where the cycle's rules stand one in another, each of them read
		// nothing there, and asked there again it reads nothing again.
		var standing = new HashSet<string>(StringComparer.Ordinal);

		foreach (var rule in ordered)
			foreach (var part in Parts(sites[rule][0].Path).Before)
				Passed(part, graph, standing);

		// The cycle entered at each of its rules: the bases it offers, each followed by the returns back to that rule, and
		// then the way round as often as it is read.
		for (var start = 0; start < ordered.Count; start++)
		{
			var bases = new List<Node>();

			for (var step = 0; step < ordered.Count; step++)
			{
				var rule = ordered[(start + step) % ordered.Count];

				if (Without(sites[rule][0].Path, 0) is not { } based)
					continue;

				var parts = new List<Node> { Entering(based, standing, graph, out _) };

				for (var back = step - 1; back >= 0; back--)
					parts.AddRange(after[ordered[(start + back) % ordered.Count]]);

				bases.Add(new Node.Sequence(parts));
			}

			if (bases.Count == 0)
				continue;

			var turn    = new List<Node>();

			for (var back = ordered.Count - 1; back >= 0; back--)
				turn.AddRange(after[ordered[(start + back) % ordered.Count]]);

			Node reading = new Node.Choice(bases);

			if (!nothing)
				reading = new Node.Sequence([reading, new Node.Repeat(new Node.Sequence(turn), 0, null)]);

			var name  = NameOf(ordered[start], graph);
			var shown = ExponentialRepetition.TwoReadings(graph, ordered[start], reading);

			switch (shown.Shown)
			{
				case ExponentialRepetition.Shown.Past:
					return new Break(
						Unchained.Budget,
						$"the search for a text '{name}' reads in two ways where the recognizers before its call back stand was " +
						"past its budget, so the build cannot show that it reads each text one way",
						"Write the rules of the cycle smaller, or the recursion as a repetition.");

				case ExponentialRepetition.Shown.TwoWays:
					return new Break(
						Unchained.TwoWays,
						$"where the recognizers before its call back stand, '{name}' reads {shown.Witness} in two ways, so each " +
						"level multiplies the readings of the one below",
						"Make the rule read each text one way: write the operands at the next level down.");

				case ExponentialRepetition.Shown.Crossed:
					return new Break(
						Unchained.Recognizer,
						(shown.Witness is { Length: > 0 } read ? $"having read {read}" : "where it begins") +
						$", '{name}' may go on with {shown.Recognizer} or " +
						(shown.Beside is { } beside ? $"with {beside}" : "end there") +
						(shown.Hosted
							? ", and what a recognizer of the host reads there the build cannot know: it may be just what the " +
								"other way reads"
							: $", and {shown.Recognizer}, braces that keep one reading whatever follows them, may read just what " +
								"the other way reads") +
						", so the build cannot show that the rule reads each text one way",
						shown.Hosted
							? $"Read {shown.Recognizer} where nothing else can be read in its place — after a literal, not beside " +
								"another alternative, in an option, or after a run that gives back what it read (braces around " +
								"the run keep it) — or write what it reads in the grammar."
							: $"Let nothing else that begins as {shown.Recognizer} does be read in its place: write the other way " +
								"so that it begins with another character, or read the braces on both ways.");

				case ExponentialRepetition.Shown.Unfollowed:
					return new Break(
						Unchained.Unfollowed,
						$"'{name}' reads {shown.Part}, which the build cannot follow to the characters it reads, so it cannot " +
						"show that the rule reads each text one way",
						shown.Instead!);
			}
		}

		return null;
	}

	/// <summary>Why the calls into a cycle are not one for each rule, said of a rule with other than one, and the fix that fits its shape.</summary>
	static Break Calls(RuleSymbol rule, List<Site> sites, HashSet<RuleSymbol> around, RecognitionGraph graph)
	{
		var name   = NameOf(rule, graph);
		var shown  = sites.Count == 0
			? $"'{name}' calls into its cycle nowhere but through rules outside it"
			: $"'{name}' calls into its cycle {(sites.Count == 1 ? "once, and the calls are not one cycle through its rules" : $"in {sites.Count} places: {Joined([.. sites.Take(3).Select(Shown)])}{(sites.Count > 3 ? " and more" : "")}")}";

		// Two calls in one alternative, one where it stands and one past something read, read an operand on each side;
		// several alternatives each past a prefix of their own come back once each.
		var stands = sites.Select(site => Parts(site.Path).Before.All(part => FirstSets.MayStandStill(part, graph))).ToList();
		var sides  = false;

		for (var one = 0; one < sites.Count && !sides; one++)
			for (var other = one + 1; other < sites.Count && !sides; other++)
				sides = stands[one] != stands[other] && Shared(sites[one].Path, sites[other].Path) is Node.Sequence;

		var fix = around.Any(graph.Climbing.ContainsKey) || sides
			? "Write the operands at the next level down, or use binding powers without the hook."
			: sites.Count > 1 && stands.All(static one => one)
				? $"Give the alternatives one common prefix and choose after the call: '{Hook(sites[0], graph) ?? "@Ws"} & g: {name} & " +
					$"({string.Join(" | ", sites.Select(site => Parts(site.Path).After.FirstOrDefault(static part => !ReadsNothing(part))?.ToString() ?? "…").Distinct())}) & …'."
				: $"Call back into the cycle from one place only, and read what the other calls read in alternatives that do not come back to '{name}'.";

		return new Break(Unchained.Calls, shown, fix);
	}

	/// <summary>Why a call besides the call back makes a cycle no chain: the call, and the way from it to a counted rule.</summary>
	static Break Nested(Site site, HashSet<RuleSymbol> counting, HashSet<RuleSymbol> counted, RecognitionGraph graph)
	{
		var callee = ((Node.Call)site.Path[^1]).Rule;
		var from   = new Dictionary<RuleSymbol, RuleSymbol>();
		var queue  = new Queue<RuleSymbol>();
		var found  = counted.Contains(callee) ? callee : null;

		queue.Enqueue(callee);

		// The shortest way from the call to a counted rule, through the rules that reach one.
		while (found is null && queue.Count > 0)
		{
			var rule = queue.Dequeue();

			if (!graph.Bodies.TryGetValue(rule, out var body))
				continue;

			foreach (var node in NodeWalk.Reading(body, graph))
				if (node is Node.Call(var next, _) && counting.Contains(next) && next != callee && !from.ContainsKey(next))
				{
					from[next] = rule;

					if (counted.Contains(next))
					{
						found = next;

						break;
					}

					queue.Enqueue(next);
				}
		}

		var way = new List<string>();

		for (var at = found; at is not null && at != callee; at = from.TryGetValue(at, out var before) ? before : null)
			way.Add(NameOf(at, graph));

		way.Reverse();

		var through = way.Count <= 1 ? "" : $" through {Joined([.. way.Take(way.Count - 1).Select(static one => $"'{one}'")])}";
		var target  = found is null || found == callee ? "which is a rule that counts" : $"which comes back to '{way[^1]}', a rule that counts,{through}";

		return new Break(
			Unchained.Nested,
			$"besides its call back, '{NameOf(site.Rule, graph)}' calls {Shown(site)}, {target}: each level " +
			"of the cycle at a position would read it again, and each time it would enter the count afresh further on",
			"Write the operand at the next level down, so that nothing it reads comes back to the rule.");
	}

	/// <summary>The recognizer a call back is read past, as the grammar writes it: the first one before it.</summary>
	static string? Hook(Site site, RecognitionGraph graph)
	{
		foreach (var part in Parts(site.Path).Before)
			foreach (var node in NodeWalk.Descendants(part))
			{
				// A site marked to read something cannot stand, so it is not the hook the rule comes back past.
				if (node is Node.External { Least: 0 } external)
					return external.ToString();

				if (node is Node.Call(var callee, _) && graph.Externals.TryGetValue(callee, out var name) &&
					graph.Bodies[callee] is Node.External { Least: 0 })
					return "@" + name;
			}

		return null;
	}

	/// <summary>Every call of a body into a cycle, its synchronizations included, each with its path from the body.</summary>
	static List<Site> Sites(RuleSymbol rule, Node body, HashSet<RuleSymbol> around, RecognitionGraph graph)
	{
		var found   = new List<Site>();
		var path    = new List<Node>();
		var pending = new Stack<(Node Node, int Depth, bool Recovered)>();

		pending.Push((body, 0, false));

		while (pending.Count > 0)
		{
			var (node, depth, recovered) = pending.Pop();

			path.RemoveRange(depth, path.Count - depth);
			path.Add(node);

			if (node is Node.Call(var callee, _) && around.Contains(callee))
				found.Add(new Site(rule, [.. path], recovered));

			if (graph.Recoveries.TryGetValue(node, out var recovery))
				pending.Push((recovery.Sync, depth + 1, true));

			var children = node.Children as IReadOnlyList<Node> ?? [.. node.Children];

			for (var i = children.Count - 1; i >= 0; i--)
				pending.Push((children[i], depth + 1, recovered));
		}

		return found;
	}

	/// <summary>What a call's alternative reads before it and after it, through every sequence on its path, the innermost after first.</summary>
	static (List<Node> Before, List<Node> After) Parts(IReadOnlyList<Node> path)
	{
		var before = new List<Node>();
		var levels = new List<IEnumerable<Node>>();

		for (var i = 0; i < path.Count - 1; i++)
			if (path[i] is Node.Sequence(var nodes))
			{
				var at = 0;

				while (at < nodes.Count && !ReferenceEquals(nodes[at], path[i + 1]))
					at++;

				before.AddRange(nodes.Take(at));
				levels.Add(nodes.Skip(at + 1));
			}

		var after = new List<Node>();

		for (var i = levels.Count - 1; i >= 0; i--)
			after.AddRange(levels[i]);

		return (before, after);
	}

	/// <summary>What around a call back may read it more than once or not at all at one position, or null.</summary>
	static string? Enclosing(Site site)
	{
		if (site.Recovered)
			return "a 'recover'";

		for (var i = site.Path.Count - 2; i >= 0; i--)
			switch (site.Path[i])
			{
				case Node.Repeat { Min: 0, Max: 1 }: return "an option";
				case Node.Repeat:                    return "a repetition";
				case Node.Counted:                   return "a count";
				case Node.Atomic:                    return "braces";
				case Node.Lookahead:                 return "a lookahead";
				case Node.Block:                     return "a block binding";
			}

		return null;
	}

	/// <summary>
	/// Whether a part before a call back reads at most one way: no choice, repetition or call of the cycle, and no
	/// lookahead or braces that reach the cycle.
	/// </summary>
	/// <remarks>
	/// Braces read one way whatever they hold, since they keep their first reading; a call to a rule that does not reach
	/// the cycle reads one way where its body does. So trivia written braced, <c>trivia = { [' ']* }</c>, woven before the
	/// call back passes, and <c>[' ']*</c> beside a recognizer that may read the same space does not.
	/// </remarks>
	/// <param name="entered">The rules followed so far, each once.</param>
	static bool OneWay(Node node, HashSet<RuleSymbol> reaching, RecognitionGraph graph, HashSet<RuleSymbol> entered)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => OneWay(node, reaching, graph, entered));

		return node switch
		{
			Node.External or Node.Guard or Node.Literal or Node.Element or Node.Empty or Node.Glue or Node.Behind or
				Node.Reading or Node.Same or Node.Condition                => true,
			Node.Lookahead(_, var ahead)                                   => !Reaches(ahead, reaching, graph),
			Node.Atomic(var body)                                          => !Reaches(body, reaching, graph),
			Node.Capture(_, var body)                                      => OneWay(body, reaching, graph, entered),
			Node.Construct(var body, _)                                    => OneWay(body, reaching, graph, entered),
			Node.Marked(var body, _)                                       => OneWay(body, reaching, graph, entered),
			Node.Bind(_, var body, _)                                      => OneWay(body, reaching, graph, entered),
			Node.Sequence(var nodes)                                       => nodes.All(part => OneWay(part, reaching, graph, entered)),
			Node.Call(var callee, { Count: 0 }) when graph.Externals.ContainsKey(callee) => true,
			Node.Call(var callee, { Count: 0 })                            => !reaching.Contains(callee) && (!entered.Add(callee) ||
				graph.Bodies.TryGetValue(callee, out var called) && OneWay(called, reaching, graph, entered)),
			_                                                              => false,
		};
	}

	/// <summary>Whether a part calls a rule that reaches the cycle.</summary>
	static bool Reaches(Node part, HashSet<RuleSymbol> reaching, RecognitionGraph graph)
	{
		return NodeWalk.Reading(part, graph).Any(inner => inner is Node.Call(var callee, _) && reaching.Contains(callee));
	}

	/// <summary>Whether a part reads nothing, one way, on every way: guards, lookaheads, constructions.</summary>
	static bool ReadsNothing(Node node)
	{
		return node switch
		{
			Node.Guard or Node.Empty or Node.Glue or Node.Behind or Node.Reading or Node.Lookahead or Node.Condition => true,
			Node.Capture(_, var body)    => ReadsNothing(body),
			Node.Construct(var body, _)  => ReadsNothing(body),
			Node.Marked(var body, _)     => ReadsNothing(body),
			Node.Bind(_, var body, _)    => ReadsNothing(body),
			Node.Atomic(var body)        => ReadsNothing(body),
			Node.Sequence(var nodes)     => nodes.All(ReadsNothing),
			_                            => false,
		};
	}

	/// <summary>
	/// A body with the alternative that holds the call at the end of <paramref name="path"/> taken out: what the rule reads
	/// without coming back. Null where nothing is left.
	/// </summary>
	static Node? Without(IReadOnlyList<Node> path, int at)
	{
		if (at == path.Count - 1)
			return null;

		var node  = path[at];
		var child = path[at + 1];
		var kept  = Without(path, at + 1);

		if (node is Node.Choice choice)
		{
			var nodes  = new List<Node>();
			var labels = new List<string?>();

			for (var i = 0; i < choice.Nodes.Count; i++)
			{
				var one = ReferenceEquals(choice.Nodes[i], child) ? kept : choice.Nodes[i];

				if (one is null)
					continue;

				nodes.Add(one);

				if (choice.Selection is { } selection)
					labels.Add(selection.Labels[i]);
			}

			if (nodes.Count == 0)
				return null;

			return choice.Selection is { } chosen
				? choice.Rebuild(nodes) with { Selection = chosen with { Labels = labels } }
				: choice.Rebuild(nodes);
		}

		if (kept is null)
			return null;

		return node switch
		{
			Node.Sequence(var nodes) => new Node.Sequence([.. nodes.Select(part => ReferenceEquals(part, child) ? kept : part)]),
			Node.Capture capture     => capture with { Body = kept },
			Node.Construct construct => construct with { Body = kept },
			Node.Marked marked       => marked with { Body = kept },
			Node.Bind bind           => bind with { Body = kept },
			_                        => null,
		};
	}

	/// <summary>
	/// The recognizer a part is, where it answers the same whenever it is asked at one place: written bare or through the
	/// rule made for one that gives a value; not one that is handed the context, one asked only whether it stands, or one
	/// that cannot stand (<see cref="Node.External.MayStand"/>: taken only where it moves, or marked to read something).
	/// </summary>
	static string? Recognizer(Node part, RecognitionGraph graph)
	{
		if (part is Node.Call(var callee, { Count: 0 }) && graph.Externals.ContainsKey(callee) && graph.Bodies.TryGetValue(callee, out var wrapped))
			part = wrapped;

		return part is Node.External { UsesContext: false, Stands: null, MayStand: true } external ? external.Name : null;
	}

	/// <summary>
	/// The recognizers a part before a call back is read past: those that read nothing wherever the part does. Not one
	/// inside a lookahead, which goes back to where it began whatever was read in it, or under a call.
	/// </summary>
	static void Passed(Node part, RecognitionGraph graph, HashSet<string> found)
	{
		if (Recognizer(part, graph) is { } name)
		{
			found.Add(name);

			return;
		}

		switch (part)
		{
			case Node.Sequence(var nodes):
				foreach (var node in nodes)
					Passed(node, graph, found);

				break;

			case Node.Capture  (_, var body):    Passed(body, graph, found); break;
			case Node.Construct(var body, _):    Passed(body, graph, found); break;
			case Node.Marked   (var body, _):    Passed(body, graph, found); break;
			case Node.Bind     (_, var body, _): Passed(body, graph, found); break;
			case Node.Atomic   (var body):       Passed(body, graph, found); break;
		}
	}

	/// <summary>
	/// What a rule of the cycle reads without coming back, as it is read where the rule was entered with the cycle's
	/// recognizers standing: a recognizer the call backs are read past (<paramref name="standing"/>), asked again at the
	/// rule's entry, reads nothing there as it did before the call back. Only at the entry — up to the first part that may
	/// read; anywhere else a recognizer reads whatever it reads, and stays.
	/// </summary>
	/// <param name="still">Whether the part reads nothing on every way, so that what follows it is read at the entry too.</param>
	static Node Entering(Node node, HashSet<string> standing, RecognitionGraph graph, out bool still)
	{
		if (Recognizer(node, graph) is { } name && standing.Contains(name))
		{
			still = true;

			return Node.Empty.Instance;
		}

		switch (node)
		{
			case Node.Guard or Node.Empty or Node.Glue or Node.Behind or Node.Reading or Node.Lookahead or Node.Condition:
				still = true;

				return node;

			case Node.Sequence(var nodes):
			{
				var parts = new List<Node>(nodes.Count);

				still = true;

				foreach (var part in nodes)
					parts.Add(still ? Entering(part, standing, graph, out still) : part);

				return new Node.Sequence(parts);
			}

			case Node.Choice choice:
			{
				var alternatives = new List<Node>(choice.Nodes.Count);

				still = true;

				foreach (var alternative in choice.Nodes)
				{
					alternatives.Add(Entering(alternative, standing, graph, out var one));

					still &= one;
				}

				return choice.Rebuild(alternatives);
			}

			case Node.Capture capture:      return capture with { Body = Entering(capture.Body, standing, graph, out still) };
			case Node.Construct construct:  return construct with { Body = Entering(construct.Body, standing, graph, out still) };
			case Node.Marked marked:        return marked with { Body = Entering(marked.Body, standing, graph, out still) };
			case Node.Bind bind:            return bind with { Body = Entering(bind.Body, standing, graph, out still) };

			default:
				still = false;

				return node;
		}
	}

	/// <summary>The deepest node two paths from one body share.</summary>
	static Node? Shared(IReadOnlyList<Node> one, IReadOnlyList<Node> other)
	{
		Node? shared = null;

		for (var i = 0; i < one.Count && i < other.Count && ReferenceEquals(one[i], other[i]); i++)
			shared = one[i];

		return shared;
	}

	/// <summary>A call back as the message names it: the call, in the alternative it stands in.</summary>
	static string Shown(Site site)
	{
		var path = site.Path;
		var call = path.Count > 1 && path[^2] is Node.Capture or Node.Bind ? path[^2] : path[^1];
		var outer = path.Take(path.Count - 1).LastOrDefault(static node => node is Node.Sequence);

		return outer is null ? $"'{call}'" : $"'{call}' in '{Cut(outer.ToString())}'";
	}

	/// <summary>Grammar text cut where it is long.</summary>
	static string Cut(string written)
	{
		const int most = 60;

		return written.Length <= most ? written : written.Substring(0, most) + " …";
	}

	/// <summary>
	/// The fixes a refused cycle is offered, the one that keeps the hook first: moved after the call back, which leaves
	/// ordinary left recursion; then, for a hook that reads white space, braced trivia instead of it, and for any other, what
	/// it reads written in the grammar; then the fix that keeps the hook where it stands.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A rewrite is offered only where the grammar so rewritten compiles (<paramref name="tried"/>): moved after the
	/// call back, <c>E = 'a' | @Still &amp; E &amp; '+' &amp; E</c> is recursive on both sides, which §4.3 refuses, and
	/// a message that promised left recursion there would promise an error.
	/// </para>
	/// <para>
	/// And only for a cycle refused for its shape. One refused for what it reads — a text read in two ways, a part the
	/// build could not follow or place — reads the same texts the same ways as the repetition either rewrite leaves, so
	/// neither mends it: the rule would compile, and a refusal of it could still take longer than any power of the
	/// input, with at most a warning (GRAM4052) to say so.
	/// </para>
	/// </remarks>
	/// <param name="marked">The recognizers another site of the grammar marks to read something (<see cref="Marked"/>).</param>
	/// <param name="named">The hook told to mark this site, where it is one of <paramref name="marked"/>; null otherwise.</param>
	static string Fixes(Break broken, Func<Rewrite, string?>? tried, SortedSet<string> marked, out string? named)
	{
		var shaped = broken.Condition is Unchained.Calls or Unchained.Nested or Unchained.Inside or Unchained.Prefix or Unchained.Remainder;

		named = null;

		if (!shaped || broken.Hook is not { } hook)
			return " " + broken.Fix;

		var moved = broken.Moving is { } moving && tried is not null ? tried(moving) : null;
		var fixes = moved is null
			? ""
			: $" Move {hook} after the call back, in front of what follows it — '{moved}' — and the rule reads as ordinary left " +
				"recursion (§4.3).";

		// What a hook that always reads something reads can be written in the grammar whatever the rule's shape: that
		// is advice, and no rewrite the build could try.
		if (!Spaces(hook))
		{
			// Where another site marks it already, that is said here once, with the advice to mark this one.
			var elsewhere = marked.Contains(hook.TrimStart('@'));

			if (elsewhere)
				named = hook;

			fixes += $" {(fixes.Length == 0 ? "Where" : "Or, where")} {hook} always reads something" +
				$"{(elsewhere ? ", as another site of the grammar marks it to, say so at this site too" : ", say so at this site")}, " +
				$"'{hook}:+', or read that in the grammar instead.";
		}
		else if (broken.Moving is { } dropping && tried is not null && tried(dropping with { Drop = true }) is not null)
			fixes += $" {(fixes.Length == 0 ? "Read" : "Or read")} the white space as a braced 'trivia' ('trivia = {{ [' ']* }}') and drop " +
				$"{hook}{(moved is not null && moved.Contains("', and so in the other alternatives", StringComparison.Ordinal) ? " and the hooks of the other alternatives" : "")}.";

		return fixes.Length == 0
			? " " + broken.Fix
			: $"{fixes} Or, keeping {hook} where it stands: {char.ToLowerInvariant(broken.Fix[0]) + broken.Fix.Substring(1)}";
	}

	/// <summary>Whether a hook's name says it reads white space, the one kind braced trivia can stand for.</summary>
	static bool Spaces(string hook)
	{
		var name = hook.TrimStart('@');

		return name.Equals("Ws", StringComparison.OrdinalIgnoreCase) ||
			name.StartsWith("Ws", StringComparison.Ordinal) ||
			new[] { "Space", "White", "Blank", "Trivia", "Skip" }.Any(word => name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
	}

	/// <summary>The reasons of <see cref="Blocks"/>, as the build says them.</summary>
	static string Said(Blocks why)
	{
		var said = new List<string>();

		if ((why & Blocks.Reads) != 0)
			said.Add("something is read after the call back");

		if ((why & Blocks.MayRead) != 0)
			said.Add("what is read after the call back may read nothing or something");

		if ((why & Blocks.Inside) != 0)
			said.Add("the call back stands inside a lookahead, braces, a repetition, a count, a binding or a 'recover', which read its answer besides the rest of its alternative");

		if ((why & Blocks.Strength) != 0)
			said.Add("it is read at a strength");

		if ((why & Blocks.Context) != 0)
			said.Add("a hook on the way reads or writes the 'context'");

		if ((why & Blocks.Value) != 0)
			said.Add("a 'when' or a 'switch' reads a value the cycle builds, which grows with each entry");

		return Joined(said);
	}

	/// <summary>The rules of a component and every rule that calls into it (<paramref name="inward"/>), or that it calls.</summary>
	static HashSet<RuleSymbol> Reaching(HashSet<RuleSymbol> around, RecognitionGraph graph, bool inward)
	{
		var calls = new Dictionary<RuleSymbol, List<RuleSymbol>>();

		foreach (var pair in graph.Bodies)
			foreach (var node in NodeWalk.Reading(pair.Value, graph))
				if (node is Node.Call(var callee, _))
				{
					var (from, to) = inward ? (callee, pair.Key) : (pair.Key, callee);

					if (!calls.TryGetValue(from, out var next))
						calls[from] = next = [];

					next.Add(to);
				}

		var found   = new HashSet<RuleSymbol>(around);
		var pending = new Stack<RuleSymbol>(around);

		while (pending.Count > 0)
			if (calls.TryGetValue(pending.Pop(), out var next))
				foreach (var one in next)
					if (found.Add(one))
						pending.Push(one);

		return found;
	}

	/// <summary>
	/// Whether a <c>when</c> or a <c>switch</c> of a body reads a capture of something that reads the cycle, or names
	/// such a rule: a value that grows with how deep the cycle went.
	/// </summary>
	static bool GuardsRead(Node body, HashSet<RuleSymbol> reaching, RecognitionGraph graph)
	{
		var all    = NodeWalk.Reading(body, graph).ToList();
		var guards = new List<string>();

		// A switch's selector is a guard among the choice's children.
		foreach (var node in all)
			if (node is Node.Guard(var text))
				guards.Add(text);

		if (guards.Count == 0)
			return false;

		var names = new HashSet<string>(StringComparer.Ordinal);

		foreach (var node in all)
			if (node is Node.Capture(var name, var captured) &&
				NodeWalk.Reading(captured, graph).Any(inner => inner is Node.Call(var callee, _) && reaching.Contains(callee)))
			{
				names.Add(name);
			}

		foreach (var rule in reaching)
			names.Add(NameOf(rule, graph));

		return guards.Any(text => names.Any(name => Names(text, name, graph)));
	}

	/// <summary>Whether a node names the grammar's context: a <c>when</c>, a <c>=&gt;</c> or a recognizer that is handed it.</summary>
	internal static bool NamesContext(Node node, RecognitionGraph graph)
	{
		return graph.Context is not null && node switch
		{
			Node.External { UsesContext: true }                                  => true,
			Node.Guard { Text: var text }                                        => Names(text, "context", graph),
			Node.Construct { How: Construction.Expression { Text: var text } }   => Names(text, "context", graph),
			_                                                                    => false,
		};
	}

	/// <summary>
	/// Whether C# names an identifier: what the scanner found free in it where the graph has a scanner's answer, and the
	/// spelling as a whole word where it has none.
	/// </summary>
	static bool Names(string text, string name, RecognitionGraph graph)
	{
		return graph.FreeNames.TryGetValue(text, out var free)
			? free.Contains(name)
			: graph.Language.Spells(text, name, NameSearch.Word);
	}

	/// <summary>The shortest way from a rule back to itself among the members of its cycle, and the rule that closes it.</summary>
	static (Cycle Cycle, RuleSymbol Closing) Around(
		RuleSymbol start, HashSet<RuleSymbol> members,
		Dictionary<RuleSymbol, Dictionary<RuleSymbol, SortedSet<string>>> calls, RecognitionGraph graph)
	{
		var from    = new Dictionary<RuleSymbol, RuleSymbol>();
		var pending = new Queue<RuleSymbol>();

		pending.Enqueue(start);

		RuleSymbol? closing = null;

		while (pending.Count > 0 && closing is null)
		{
			var rule = pending.Dequeue();

			foreach (var called in calls[rule].Keys.OrderBy(static one => one.Name, StringComparer.Ordinal))
			{
				if (ReferenceEquals(called, start))
				{
					closing = rule;

					break;
				}

				if (members.Contains(called) && !from.ContainsKey(called))
				{
					from[called] = rule;
					pending.Enqueue(called);
				}
			}
		}

		// A member of a cycle is on a way back to itself by construction.
		var path = new List<RuleSymbol> { closing! };

		while (!ReferenceEquals(path[^1], start))
			path.Add(from[path[^1]]);

		path.Reverse();

		var recognizers = new SortedSet<string>(StringComparer.Ordinal);

		for (var i = 0; i < path.Count; i++)
			recognizers.UnionWith(calls[path[i]][i + 1 < path.Count ? path[i + 1] : start]);

		var name    = NameOf(start, graph);
		var through = path.Skip(1).Select(rule => NameOf(rule, graph)).Where(other => other != name).Distinct().ToList();

		return (new Cycle(name, through, [.. recognizers]), closing!);
	}

	/// <summary>A rule as the author wrote it: a rule a lift made is the one it was lifted from, a clone the one it was made from.</summary>
	static string NameOf(RuleSymbol rule, RecognitionGraph graph)
	{
		var origin = graph.Origin(rule);

		return origin.Declaration?.Name ?? origin.Name;
	}

	/// <summary>
	/// What a body calls before it has to consume, each with the recognizers that may have stood
	/// still before the call; with <paramref name="hosts"/> false, as the check for left recursion
	/// counts it.
	/// </summary>
	/// <remarks>
	/// The walk of that check (<c>GrammarNormalizer.LeftCalls</c>), with a part of a sequence let match
	/// nothing where a recognizer may — at any operand, not only the first — and the synchronization of
	/// a recovering repetition, which is read where the turn it recovers began.
	/// </remarks>
	static Dictionary<RuleSymbol, SortedSet<string>> LeftCalls(Node body, RecognitionGraph graph, bool hosts)
	{
		var called  = new Dictionary<RuleSymbol, SortedSet<string>>();
		var pending = new Stack<(Node Node, SortedSet<string> Past)>();
		var none    = new SortedSet<string>(StringComparer.Ordinal);

		pending.Push((body, none));

		while (pending.Count > 0)
		{
			var (node, past) = pending.Pop();

			switch (node)
			{
				case Node.Call(var callee, _):
					if (!called.TryGetValue(callee, out var through))
						called[callee] = through = new SortedSet<string>(StringComparer.Ordinal);

					through.UnionWith(past);

					break;

				// What leads the sequence: each part up to the first that has to consume, and past
				// each part that matches nothing only where a recognizer does, the recognizers in it.
				case Node.Sequence(var nodes):
				{
					var before = past;

					foreach (var child in nodes)
					{
						pending.Push((child, before));

						if (hosts ? !FirstSets.MayStandStill(child, graph) : !FirstSets.Nullable(child, graph))
							break;

						if (hosts && !FirstSets.Nullable(child, graph))
							before = new SortedSet<string>(before.Concat(Recognizers(child, graph)), StringComparer.Ordinal);
					}

					break;
				}

				case Node.Choice(var nodes):
					foreach (var child in nodes)
						pending.Push((child, past));

					break;

				case Node.Repeat(var repeated, _, _):
					pending.Push((repeated, past));

					if (hosts && graph.Recoveries.TryGetValue(node, out var recovery))
						pending.Push((recovery.Sync, past));

					break;

				case Node.Capture  (_, var captured):    pending.Push((captured, past)); break;
				case Node.Bind     (_, var bound, _):    pending.Push((bound, past));    break;
				case Node.Counted  (var counted, _, _):  pending.Push((counted, past));  break;
				case Node.Construct(var built, _):       pending.Push((built, past));    break;
				case Node.Atomic   (var atomic):         pending.Push((atomic, past));   break;
				case Node.Marked   (var marked, _):      pending.Push((marked, past));   break;
				case Node.Lookahead(_, var ahead):       pending.Push((ahead, past));    break;

				// Its opener and then its body, as a sequence of the two; the role pattern is read only after a
				// line break, which moves.
				case Node.Block block:                   pending.Push((new Node.Sequence([block.Opener, block.Body]), past)); break;
			}
		}

		return called;
	}

	/// <summary>The recognizers a part reads, itself or through the rules it calls that may stand still.</summary>
	static IEnumerable<string> Recognizers(Node part, RecognitionGraph graph)
	{
		var found   = new SortedSet<string>(StringComparer.Ordinal);
		var seen    = new HashSet<RuleSymbol>();
		var pending = new Stack<Node>();

		pending.Push(part);

		while (pending.Count > 0)
		{
			var node = pending.Pop();

			if (node is Node.External(var name) site)
			{
				if (site.Least == 0)
					found.Add(name);

				continue;
			}

			if (node is Node.Call(var callee, _))
			{
				if (graph.Externals.TryGetValue(callee, out var external))
				{
					if (graph.Bodies.TryGetValue(callee, out var only) && only is Node.External { Least: 0 })
						found.Add(external);
				}
				else if (seen.Add(callee) && graph.Bodies.TryGetValue(callee, out var body) && FirstSets.MayStandStill(body, graph))
					pending.Push(body);

				continue;
			}

			foreach (var child in node.Children)
				pending.Push(child);
		}

		return found;
	}

	/// <summary>"a", "a and b", "a, b and c".</summary>
	static string Joined(IReadOnlyList<string> names)
	{
		return names.Count switch
		{
			0 => "",
			1 => names[0],
			_ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
		};
	}
}
