using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The places of a machine: the rules whose way back a refusal can read the same continuation
/// through again and again, once for every reading of the nest below.
/// </summary>
/// <remarks>
/// <para>
/// <b>What a place is.</b> A rule that answers with ways still open inside it hands its caller one
/// reading of several. Where everything after that answer fails, the latest open way is inside the
/// rule, and the retry that takes it reads the whole nest down to it again, comes back up with the
/// next reading and fails above again: a nest d deep whose innermost reading splits k ways costs d
/// times k. Only a rule that can reach itself makes a nest, so a place is a rule that opens a way
/// (<see cref="_opens"/>) and is on a cycle of calls.
/// </para>
/// <para>
/// <b>What is not.</b> A machine over kinds has none and is not looked at: a rule's answer stands
/// there, and what it opened is sealed the moment it answers (<see cref="Opens(IReadOnlyList{RuleSymbol}, HashSet{RuleSymbol})"/>).
/// That is asked first, before any walk, so a grammar read over a lexer pays one test for each
/// machine over kinds; the lexer's own machine reads characters and is looked at like any other.
/// A grammar that a later look can see more of a frame in than its answer has none either: a
/// <c>context</c> or a state the frame may have changed, a back-reference, the memo of failures, a
/// trace, a carrier that holds what a construction throws. And within a grammar, a rule is not a
/// place where a guard, a selector or a condition can read a capture whose reading reaches it, or
/// where a recovering repetition's element reaches it, since what that element fails with is what
/// a refusal says was expected.
/// </para>
/// <para>
/// Found once the readers know which rules open a way (<see cref="Settle"/>), and only said: the
/// carriers report names them (sites). Nothing written depends on them.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>
	/// For a test that a machine over kinds is never looked at: a count of the machines that went past
	/// that first test into the search for places, told while the work set it flows to. Async-local and
	/// not thread-static, since a generator's work may move to another thread (a driver, DeepStack). Not
	/// a setting; null counts nothing, and nothing printed depends on it.
	/// </summary>
	internal static StrongBox<int>? DoomAnalysesTold
	{
		get { return _doomAnalysesTold.Value; }
		set { _doomAnalysesTold.Value = value; }
	}

	static readonly AsyncLocal<StrongBox<int>?> _doomAnalysesTold = new();

	/// <summary>
	/// The places of this machine, or null where it has none.
	/// </summary>
	HashSet<RuleSymbol>? _doomPlaces;

	/// <summary>
	/// The places of this machine: rules it reads that open a way and can reach themselves.
	/// </summary>
	internal IReadOnlyCollection<RuleSymbol> DoomPlaces => _doomPlaces ?? (IReadOnlyCollection<RuleSymbol>)Array.Empty<RuleSymbol>();

	/// <summary>
	/// Whether a rule of this machine is a place.
	/// </summary>
	internal bool IsDoomPlace(RuleSymbol rule)
	{
		return _doomPlaces is not null && _doomPlaces.Contains(rule);
	}

	/// <summary>
	/// Whether this machine has a place at all.
	/// </summary>
	internal bool Dooms => _doomPlaces is not null;

	/// <summary>
	/// The places among the rules that open a way, cheapest test first; null where there are none.
	/// </summary>
	HashSet<RuleSymbol>? DoomPlacesOf(HashSet<RuleSymbol> opens)
	{
		// First, and before anything is walked: a machine over kinds has no place (the remarks above).
		if (OverKinds)
			return null;

		if (_doomAnalysesTold.Value is { } told)
			Interlocked.Increment(ref told.Value);

		if (opens.Count == 0 || !DoomGrammar())
			return null;

		var calls  = new Dictionary<RuleSymbol, List<RuleSymbol>>();
		var places = Recursive(opens, calls);

		if (places.Count == 0)
			return null;

		places.ExceptWith(DoomBarred(calls));

		return places.Count == 0 ? null : places;
	}

	/// <summary>
	/// Whether nothing in the grammar can see more of a frame than its answer.
	/// </summary>
	bool DoomGrammar()
	{
		if (Tracing is not null || _graph.Context is not null || _graph.State is not null || Memoises ||
			Carrier is ImmediateCarrier { Holds: true })
			return false;

		foreach (var body in _graph.Bodies.Values)
			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Bind or Node.Same or Node.External { UsesContext: true })
					return false;

		return true;
	}

	/// <summary>
	/// The rules a reading of a rule's body calls, found once a rule.
	/// </summary>
	List<RuleSymbol> CallsOf(RuleSymbol rule, Dictionary<RuleSymbol, List<RuleSymbol>> calls)
	{
		if (calls.TryGetValue(rule, out var known))
			return known;

		var called = new List<RuleSymbol>();

		if (_graph.Bodies.TryGetValue(rule, out var body))
			called.AddRange(CalledUnder(body));

		calls[rule] = called;

		return called;
	}

	/// <summary>
	/// The rules a reading of a node calls, directly.
	/// </summary>
	IEnumerable<RuleSymbol> CalledUnder(Node node)
	{
		foreach (var each in NodeWalk.Reading(node, _graph))
			if (each is Node.Call(var called, _))
				yield return called;
	}

	/// <summary>
	/// The rules of <paramref name="opens"/> that can reach themselves: in a cycle of calls of more
	/// than one rule, or calling themselves. One pass of Tarjan's components over the calls reachable
	/// from them, written with a stack of its own, since a grammar's chain of calls is as deep as the
	/// grammar makes it.
	/// </summary>
	HashSet<RuleSymbol> Recursive(HashSet<RuleSymbol> opens, Dictionary<RuleSymbol, List<RuleSymbol>> calls)
	{
		var found   = new HashSet<RuleSymbol>();
		var index   = new Dictionary<RuleSymbol, int>();
		var low     = new Dictionary<RuleSymbol, int>();
		var stack   = new Stack<RuleSymbol>();
		var held    = new HashSet<RuleSymbol>();
		var frames  = new Stack<(RuleSymbol Rule, int Next)>();

		foreach (var root in opens)
		{
			if (index.ContainsKey(root))
				continue;

			Enter(root);

			while (frames.Count > 0)
			{
				var (rule, next) = frames.Pop();
				var called       = CallsOf(rule, calls);

				if (next < called.Count)
				{
					var callee = called[next];

					frames.Push((rule, next + 1));

					if (!index.ContainsKey(callee))
						Enter(callee);
					else if (held.Contains(callee))
						low[rule] = Math.Min(low[rule], index[callee]);

					continue;
				}

				if (frames.Count > 0)
				{
					var caller = frames.Peek().Rule;

					low[caller] = Math.Min(low[caller], low[rule]);
				}

				if (low[rule] != index[rule])
					continue;

				// The root of a component: everything above it on the stack is the component.
				var component = new List<RuleSymbol>();
				RuleSymbol member;

				do
				{
					member = stack.Pop();
					held.Remove(member);
					component.Add(member);
				}
				while (!ReferenceEquals(member, rule));

				if (component.Count > 1 || called.Contains(rule))
					foreach (var one in component)
						if (opens.Contains(one))
							found.Add(one);
			}
		}

		return found;

		void Enter(RuleSymbol rule)
		{
			index[rule] = low[rule] = index.Count;
			stack.Push(rule);
			held.Add(rule);
			frames.Push((rule, 0));
		}
	}

	/// <summary>
	/// The rules some later look can see a value of, or that a recovering element reads: each rule
	/// called under such a capture or element, and everything it can call in turn.
	/// </summary>
	HashSet<RuleSymbol> DoomBarred(Dictionary<RuleSymbol, List<RuleSymbol>> calls)
	{
		var barred  = new HashSet<RuleSymbol>();
		var pending = new Queue<RuleSymbol>();

		foreach (var body in _graph.Bodies.Values)
		{
			var captures = new List<Node.Capture>();
			var texts    = new List<string>();
			var opaque   = false;

			foreach (var node in NodeWalk.Reading(body, _graph))
			{
				switch (node)
				{
					case Node.Capture capture:
						captures.Add(capture);
						break;
					case Node.Guard guard:
						texts.Add(guard.Text);
						break;
					case Node.Choice { Selection: { } selection }:
						texts.Add(selection.Selector.Text);
						break;
					case Node.Condition:
						opaque = true;
						break;
				}
			}

			if (texts.Count == 0 && !opaque)
				continue;

			// The names a guard's or a selector's text says, read as words: a capture it may name is
			// one it may look at. A condition says nothing that can be read, so it may look at any.
			var named = new HashSet<string>(StringComparer.Ordinal);

			foreach (var text in texts)
				foreach (Match word in Regex.Matches(text, @"[\p{L}_][\p{L}\p{Nd}_]*"))
					named.Add(word.Value);

			foreach (var capture in captures)
				if (opaque || named.Contains(capture.Name))
					foreach (var called in CalledUnder(capture.Body))
						if (barred.Add(called))
							pending.Enqueue(called);
		}

		// A recovering repetition's element: what it fails with is what it says was expected.
		foreach (var node in _graph.Recoveries.Keys)
			foreach (var called in CalledUnder(node))
				if (barred.Add(called))
					pending.Enqueue(called);

		// And everything below the rules found, in one walk from all of them.
		while (pending.Count > 0)
			foreach (var called in CallsOf(pending.Dequeue(), calls))
				if (barred.Add(called))
					pending.Enqueue(called);

		return barred;
	}
}
