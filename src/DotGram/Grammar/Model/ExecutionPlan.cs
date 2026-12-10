using System;
using System.Collections.Generic;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// How a grammar is to be executed, as against what it means.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="RecognitionGraph"/> says what a grammar recognizes. This says what the
/// generated code should do about it — which so far amounts to one decision, and is
/// written down here so that the rest has somewhere to arrive.
/// </para>
/// <para>
/// The decisions divide sharply, and the division is the shape of the work ahead. Some are
/// about a rule and nothing else: whether it can be compiled where it is called depends on
/// what it keeps, whether it can reach itself, whether it carries a strength — and not at
/// all on who calls it. Those can be settled here, once. The rest — whether a repetition
/// can be run to its end and never asked to give any of it back, whether a choice needs an
/// entry written for the alternatives after it — depend on what follows, and what follows
/// depends on the caller. They are settled during compilation today, from a context
/// threaded down the tree, and they will move here when a region can carry a context of its
/// own.
/// </para>
/// <para>
/// Over every rule, not outward from the publications. Reaching outward was tried first, on
/// the principle that a rule nothing publishes should decide nothing — and it is the right
/// principle for a decision that depends on a caller, which this one does not. All it did
/// here was leave unpublished rules out of the set, so that their callers stopped compiling
/// them in place and the states shifted underneath everything. The reachable walk belongs
/// with the decisions that need a context, and arrives with them.
/// </para>
/// </remarks>
sealed class ExecutionPlan
{
	ExecutionPlan(IReadOnlyCollection<RuleSymbol> compiledInPlace, IReadOnlyCollection<RuleSymbol> writtenInPlace)
	{
		CompiledInPlace = compiledInPlace;
		WrittenInPlace  = writtenInPlace;
	}

	/// <summary>
	/// The rules of <see cref="CompiledInPlace"/> the machine writes where they are called: those whose
	/// expansion stays within <see cref="Expanded"/> nodes and within <see cref="Copies"/> times the
	/// bodies it is made of, and that no rule receives past <see cref="Received"/> times what it is made of.
	/// </summary>
	/// <remarks>
	/// Apart from <see cref="CompiledInPlace"/>, which the analyses read as what the grammar means to
	/// write in place, because the ceiling is the machine's: what it cannot write it calls, and the
	/// questions asked of a rule written in place are the same either way.
	/// </remarks>
	public IReadOnlyCollection<RuleSymbol> WrittenInPlace { get; }

	/// <summary>
	/// The rules whose bodies are written where they are called, rather than once in a block
	/// of their own.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A rule that keeps no value buys nothing by having a boundary: the call costs a frame
	/// in the arena, a jump away and a dispatch back, and none of it is doing anything. The
	/// expansion terminates because the call graph beneath a rule outside every cycle is a
	/// DAG, and what the duplication costs is generated text.
	/// </para>
	/// <para>
	/// <b>Up to a size.</b> "What the duplication costs is generated text" was written as
	/// though text were free, and for the helper rules this was aimed at — a digit run, an
	/// octet, a set of comparison operators, four or six nodes each — it is. It is not free
	/// for a large one, and the expansion is compositional: a rule inlined into a rule that
	/// is itself inlined at a dozen sites is written a dozen times. The reserved-word list
	/// of standard SQL is 285 nodes and reaches a dozen places through the identifier that
	/// names it, and it came to <b>59% of the generated file</b> — 60,317 lines against
	/// 22,228 with the list removed altogether.
	/// </para>
	/// <para>
	/// So a boundary is kept where the body is large, and the trade is measured on both
	/// sides: a valueless call is 4.8 ns (<c>benchmarks/CallCost.cs</c>) and a copy is its
	/// size in emitted code, times however many places reach it.
	/// </para>
	/// <para>
	/// Never a rule lifted out of a marked repetition (§8.2): the boundary is what it was made for,
	/// and a guard in it reads from where it was called.
	/// </para>
	/// </remarks>
	public IReadOnlyCollection<RuleSymbol> CompiledInPlace { get; }

	/// <summary>
	/// Whether a repetition's body consumes exactly one character, as one test of it, and keeps
	/// nothing: an element that admits some character, a literal of one character, a rule
	/// written where it is called that is one, or a choice of them.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A choice of such alternatives is a disjunction and not a choice: whichever one matched,
	/// the position afterwards is the same and so is the continuation, so there is nothing to
	/// come back to. The emitter writes such a body as one test of the character, and the
	/// analysis of repetitions that read a run two ways (<see cref="ExponentialRepetition"/>)
	/// reads it as one letter, from this same answer: a second reading of the body there would
	/// drift from what the emitter writes.
	/// </para>
	/// <para>
	/// An element that admits nothing, written as no test at all, is not one: no turn of it is
	/// ever read.
	/// </para>
	/// <para>
	/// Walked with a stack of its own and each rule's body once, so a chain or a diamond of calls
	/// written in place costs its size and never the depth of the thread's stack: the answer is
	/// whether every character test reached is one, which asking a rule twice does not change.
	/// </para>
	/// </remarks>
	/// <param name="inPlace">Whether a call to the rule is written where it is called, as the caller renders it.</param>
	/// <param name="step">
	/// Told of every node visited, for a caller that holds the walk to a budget; where it answers
	/// false the walk stops and the body is not one. Null for no budget.
	/// </param>
	public static bool OneCharacter(Node body, RecognitionGraph graph, Func<RuleSymbol, bool> inPlace, Func<bool>? step = null)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		if (inPlace is null)
			throw new ArgumentNullException(nameof(inPlace));

		var pending = new Stack<Node>();
		var entered = new HashSet<RuleSymbol>();

		pending.Push(body);

		while (pending.Count > 0)
		{
			if (step is not null && !step())
				return false;

			switch (pending.Pop())
			{
				case Node.Element element:
					if (!(element.IsNegated || element.Ranges.Count > 0 || element.Categories.Count > 0 ||
						element.References.Any(static reference => reference.IsHost())))
						return false;

					break;

				case Node.Literal { IgnoreCase: false, Text.Length: 1 }:
					break;

				case Node.Call(var rule, _) when inPlace(rule):
					if (entered.Add(rule))
						pending.Push(graph.Bodies[rule]);

					break;

				case Node.Sequence(var nodes) when nodes.Count == 1:
					pending.Push(nodes[0]);

					break;

				// Over kinds, a token that has to touch the one before it is still one token: the
				// glue is a comparison of two positions, written into the test (Machine.WrittenTest).
				case Node.Sequence([Node.Glue, var touching]) when graph.OverKinds:
					pending.Push(touching);

					break;

				case Node.Choice(var alternatives) { Selection: null }:
					foreach (var alternative in alternatives)
						pending.Push(alternative);

					break;

				default:
					return false;
			}
		}

		return true;
	}

	/// <summary>
	/// How large a body may be, in nodes, and still be written where it is called.
	/// </summary>
	/// <remarks>
	/// Measured rather than chosen: across the three parsers in this repository the rules
	/// this admits have a median of four to six nodes, and the ones worth keeping a
	/// boundary for stand well clear — 42 for the keyword list of
	/// <c>ExpressionParser</c>, 92 for <c>Rfc3986</c>'s IPv6 address, 228 and 285 for
	/// standard SQL's data types and reserved words. There is no continuum here to cut in
	/// the middle of; there are small helpers and there are tables.
	/// </remarks>
	const int Copied = 64;

	/// <summary>Works out the plan for a graph.</summary>
	public static ExecutionPlan Of(RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		var inPlace = new HashSet<RuleSymbol>();

		foreach (var rule in graph.Rules)
			if (!graph.Types.ContainsKey(rule)                &&
				 graph.Results[rule].Count == 0               &&
				!graph.Recursive.Contains(rule)               &&
				!graph.Climbing.ContainsKey(rule)             &&
				!graph.Lifted.ContainsKey(rule)               &&
				 graph.Bodies.TryGetValue(rule, out var body) &&
				!NodeWalk.Descendants(body).Any(node => node is Node.Capture or Node.Construct or Node.Bind) &&
				 NodeWalk.Descendants(body).Take(Copied + 1).Count() <= Copied)
			{
				inPlace.Add(rule);
			}

		Bound(graph, inPlace);

		return new ExecutionPlan(inPlace, Small(graph, inPlace));
	}

	/// <summary>
	/// How deep, in nodes, a rule may nest once every rule it calls in place is written into it,
	/// and each of those in turn.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <see cref="Copied"/> bounds a body, and the expansion is compositional: each rule of a
	/// chain is small, and the chain written into its top is as long as the author made it. The
	/// walks that compile and judge an expansion are recursion over it, a frame of kilobytes per
	/// level, and a chain of a few hundred took the generator's stack.
	/// </para>
	/// <para>
	/// A depth and not a size: the size of what is written in place is the trade the remarks on
	/// <see cref="CompiledInPlace"/> make, and the grammars here expand to thousands of nodes, but
	/// never deeper than 36. Far above that, so nothing they generate moves; a rule past it keeps
	/// its boundary, and its callers count again from the call.
	/// </para>
	/// </remarks>
	const int Nested = 64;

	/// <summary>How many nodes a rule may come to once what it calls in place is written into it.</summary>
	/// <remarks>
	/// Not the trade <see cref="CompiledInPlace"/> makes, which this leaves to it, but a ceiling on what
	/// that trade can come to: a rule that calls in place a rule that calls the one below it twice —
	/// once inside a lookahead and once after it — doubles at every level, and sixty-four levels of
	/// that written out was a method no machine could hold. Far above the grammars here, the largest
	/// of which comes to a little over nine thousand.
	/// </remarks>
	const int Expanded = 1 << 16;

	/// <summary>
	/// How many times over a rule's expansion may write the bodies it is made of — its own and those of
	/// every rule written into it, each counted once.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <see cref="Expanded"/> is a ceiling on a rule, and a diamond of small rules reaches it: each a
	/// choice of two alternatives that call the one below, so that the copy doubles at every level while
	/// the grammar grows by one rule. Under the ceiling alone such a diamond was written out to sixty-five
	/// thousand nodes a rule, megabytes of C#, out of a few dozen lines of grammar. An expansion that large
	/// against what it is made of is the same bodies copied over and over, and a call to the rule is the
	/// one copy that is enough: the rule keeps its boundary, and its callers count again from the call.
	/// </para>
	/// <para>
	/// Measured over every grammar this repository builds: nineteen rules in twenty written in place come to
	/// at most four times what they are made of, and the most is 34 times, the T-SQL grammar's
	/// <c>PolicyPredicates</c> at 8,946 nodes from 262 — the helpers between keywords, written in at every
	/// one of them. So nothing they generate moves, and a diamond keeps a boundary every eight or nine
	/// levels.
	/// </para>
	/// </remarks>
	const int Copies = 64;

	/// <summary>
	/// How many times over a rule that keeps its boundary may be written what it is made of — its own body and that of
	/// every rule written into it, each counted once.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <see cref="Expanded"/> and <see cref="Copies"/> hold a rule that is written into its callers. A rule that keeps its
	/// boundary receives every such rule it calls, at every call, and nothing held the sum: forty calls of a rule that
	/// comes to three thousand nodes were a hundred and twenty thousand nodes in one method, fourteen megabytes of C# on
	/// which the C# compiler ran out of memory, where ten calls had taken it three gigabytes. Past this many times what
	/// it is made of, the rule written into it that comes to the most keeps a boundary of its own
	/// (<see cref="Relieve"/>): a call costs a frame, and costs least against the largest body.
	/// </para>
	/// <para>
	/// Twice <see cref="Copies"/>, since a rule may well receive two rules that each come to that, and asked only of a
	/// rule written out past <see cref="Unmeasured"/> nodes. Measured over every grammar of this repository: the one rule
	/// past that many is the T-SQL grammar's <c>KeyStatement</c>, 32,150 nodes from 1,495, which is 21 times, and the most
	/// of any rule is 51 times, <c>ExecuteBody</c> at 12,352 nodes. So nothing they generate moves.
	/// </para>
	/// </remarks>
	const int Received = 128;

	/// <summary>
	/// How many nodes a rule that keeps its boundary may be written out to without being held to <see cref="Received"/>.
	/// </summary>
	const int Unmeasured = 1 << 14;

	/// <summary>Takes out of <paramref name="inPlace"/> each rule whose expansion nests past <see cref="Nested"/>.</summary>
	/// <remarks>
	/// Callees first — the order the call graph's components come out in — so that a rule is
	/// measured with what it calls already settled; a rule in place is outside every cycle, so
	/// its component is itself. Each body is walked once, with a stack of its own.
	/// </remarks>
	static void Bound(RecognitionGraph graph, HashSet<RuleSymbol> inPlace)
	{
		if (inPlace.Count == 0)
			return;

		var measured = new Dictionary<RuleSymbol, int>();
		var pending  = new Stack<(Node Node, int Depth)>();

		foreach (var component in graph.Calls.Components)
			foreach (var rule in component)
			{
				if (!inPlace.Contains(rule))
					continue;

				var depth = 0;

				pending.Push((graph.Bodies[rule], 1));

				while (pending.Count > 0)
				{
					var (node, at) = pending.Pop();

					depth = Math.Max(depth, at);

					if (node is Node.Call(var called, _) && measured.TryGetValue(called, out var below))
						depth = Math.Max(depth, at + below);

					foreach (var child in node.Children)
						pending.Push((child, at + 1));
				}

				if (depth > Nested)
					inPlace.Remove(rule);
				else
					measured[rule] = depth;
			}
	}

	/// <summary>
	/// The rules of <paramref name="inPlace"/> whose expansion comes to at most <see cref="Expanded"/> nodes, and at most
	/// <see cref="Copies"/> times the bodies it is made of, as written by the machine — less those a rule that keeps its
	/// boundary would be written out past <see cref="Received"/> by.
	/// </summary>
	/// <remarks>Callees first, as <see cref="Bound"/> is, so that a rule is measured by what is written into it.</remarks>
	static HashSet<RuleSymbol> Small(RecognitionGraph graph, HashSet<RuleSymbol> inPlace)
	{
		var small    = new HashSet<RuleSymbol>();
		var measured = new Dictionary<RuleSymbol, int>();
		var pending  = new Stack<Node>();

		if (inPlace.Count == 0)
			return small;

		foreach (var component in graph.Calls.Components)
			foreach (var rule in component)
			{
				if (!inPlace.Contains(rule))
				{
					Relieve(graph, rule, small, measured, pending);

					continue;
				}

				var size = 0;
				var own  = 0;

				pending.Push(graph.Bodies[rule]);

				while (pending.Count > 0)
				{
					var node = pending.Pop();

					own++;

					// Saturating: what is past the ceiling is past it however far.
					size = Math.Min(size + 1, Expanded + 1);

					if (node is Node.Call(var called, _) && measured.TryGetValue(called, out var below))
						size = Math.Min(size + below, Expanded + 1);

					foreach (var child in node.Children)
						pending.Push(child);
				}

				// What it is made of counts its own body at least, so most rules are settled without walking the rest.
				if (size > Expanded || size > Copies * own && size > Copies * MadeOf(graph, rule, measured))
				{
					Relieve(graph, rule, small, measured, pending);

					continue;
				}

				small.Add(rule);
				measured[rule] = size;
			}

		return small;
	}

	/// <summary>
	/// Holds a rule that keeps its boundary to <see cref="Received"/>: while it is written out past that, the rule
	/// written into it that comes to the most is taken out of <paramref name="small"/>, and is called from then on
	/// wherever it stands.
	/// </summary>
	/// <remarks>
	/// In the rule's own turn, callees first, and once. A rule taken out makes every rule it was written into smaller,
	/// those measured before it among them: they were within their bounds with it, and are the more so without.
	/// </remarks>
	static void Relieve(
		RecognitionGraph graph, RuleSymbol rule, HashSet<RuleSymbol> small, Dictionary<RuleSymbol, int> measured, Stack<Node> pending)
	{
		if (!graph.Bodies.TryGetValue(rule, out var body))
			return;

		while (true)
		{
			var         written = 0L;
			RuleSymbol? largest = null;

			pending.Push(body);

			while (pending.Count > 0)
			{
				var node = pending.Pop();

				written++;

				if (node is Node.Call(var called, _) && measured.TryGetValue(called, out var below))
				{
					written += below;

					if (largest is null || below > measured[largest])
						largest = called;
				}

				foreach (var child in node.Children)
					pending.Push(child);
			}

			if (written <= Unmeasured || largest is null || written <= (long)Received * MadeOf(graph, rule, measured))
				return;

			small.Remove(largest);
			measured.Remove(largest);
		}
	}

	/// <summary>
	/// The nodes of a rule's body and of the body of every rule written into it, however deep, each body counted once.
	/// </summary>
	/// <remarks>
	/// Each body is written into the expansion at least once, so this walks no more nodes than the expansion comes to:
	/// <see cref="Expanded"/> at most for a rule written into its callers.
	/// </remarks>
	static int MadeOf(RecognitionGraph graph, RuleSymbol rule, Dictionary<RuleSymbol, int> written)
	{
		var reached = new HashSet<RuleSymbol> { rule };
		var pending = new Stack<Node>();
		var nodes   = 0;

		pending.Push(graph.Bodies[rule]);

		while (pending.Count > 0)
		{
			var node = pending.Pop();

			nodes++;

			if (node is Node.Call(var called, _) && written.ContainsKey(called) && reached.Add(called))
				pending.Push(graph.Bodies[called]);

			foreach (var child in node.Children)
				pending.Push(child);
		}

		return nodes;
	}
}
