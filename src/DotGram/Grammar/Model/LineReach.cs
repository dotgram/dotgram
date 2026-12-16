using System;
using System.Runtime.CompilerServices;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// What each rule of a grammar does with line blocks, through everything it calls: whether it reaches a line step,
/// a block binding, either; whether it can end with a line step; whether it takes line steps again and again
/// (docs/internal/design/line-blocks.md).
/// </summary>
/// <remarks>
/// <para>
/// One analysis, asked by everything that has to know: the limits of this version (a <c>recover</c> under a block,
/// what a prefix may hold, a line step in <c>trivia</c>, the forms that do not read line blocks), the warnings, and
/// every answer a parser keeps by position. A rule that reaches a line step or a block binding answers at a position
/// by the block frames in force there as well (<see cref="GrammarNormalizer.ReadsFrames"/>): an answer kept under the
/// position alone would be another frame's, and is not kept for it.
/// </para>
/// <para>
/// What a rule reaches is what its body holds, the role patterns and the synchronizations of its recoveries
/// included, and everything the rules it calls reach. A grammar without line blocks has empty sets and pays one walk.
/// </para>
/// </remarks>
sealed class LineReach
{
	static readonly ConditionalWeakTable<RecognitionGraph, LineReach> _ofGraph = new();

	readonly HashSet<RuleSymbol> _steps   = [];
	readonly HashSet<RuleSymbol> _blocks  = [];
	readonly HashSet<RuleSymbol> _ends    = [];
	readonly HashSet<RuleSymbol> _repeats = [];

	readonly IReadOnlyDictionary<RuleSymbol, Node>  _bodies;
	readonly IReadOnlyDictionary<Node, Recovery>    _recoveries;
	readonly Func<Node, bool>                       _nullable;

	LineReach(
		IEnumerable<RuleSymbol> rules, IReadOnlyDictionary<RuleSymbol, Node> bodies,
		IReadOnlyDictionary<Node, Recovery> recoveries, Func<Node, bool> nullable)
	{
		_bodies     = bodies;
		_recoveries = recoveries;
		_nullable   = nullable;

		var known = rules.Where(bodies.ContainsKey).ToList();

		Settle(known, _steps, static node => node is Node.LineStep);
		Settle(known, _blocks, static node => node is Node.Block);

		if (_steps.Count == 0)
			return;

		for (var changed = true; changed; )
		{
			changed = false;

			foreach (var rule in known)
			{
				if (!_ends.Contains(rule) && EndsWithStep(bodies[rule]))
					changed |= _ends.Add(rule);

				if (!_repeats.Contains(rule) && RepeatsSteps(bodies[rule]))
					changed |= _repeats.Add(rule);
			}
		}
	}

	/// <summary>The facts of a graph, worked out once for it.</summary>
	public static LineReach Of(RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		return _ofGraph.GetValue(
			graph,
			static one => new LineReach(one.Rules, one.Bodies, one.Recoveries, node => FirstSets.Nullable(node, one)));
	}

	/// <summary>The facts of rules still being normalized, for the checks the normalizer makes.</summary>
	public static LineReach Of(
		IEnumerable<RuleSymbol> rules, IReadOnlyDictionary<RuleSymbol, Node> bodies,
		IReadOnlyDictionary<Node, Recovery> recoveries, Func<Node, bool> nullable)
	{
		return new LineReach(rules, bodies, recoveries, nullable);
	}

	/// <summary>Whether a rule of the graph reaches a line step or a block binding: the one question of line blocks.</summary>
	public static bool Reaches(RecognitionGraph graph, RuleSymbol rule)
	{
		return Of(graph).Reaches(rule);
	}

	/// <summary>Whether the graph holds no line block at all.</summary>
	public bool None => _steps.Count == 0 && _blocks.Count == 0;

	/// <summary>
	/// Whether what a rule reads, at a position, depends on the block frames in force there: it reaches a line step
	/// or a block binding (<see cref="GrammarNormalizer.ReadsFrames"/>, closed through calls).
	/// </summary>
	public bool Reaches(RuleSymbol rule)
	{
		return _steps.Contains(rule) || _blocks.Contains(rule);
	}

	/// <summary>Whether a node reaches a line step or a block binding, in itself or through a call.</summary>
	public bool Reaches(Node node)
	{
		foreach (var one in NodeWalk.Reading(node, _recoveries))
			if (GrammarNormalizer.ReadsFrames(one) || one is Node.Call(var called, _) && Reaches(called))
				return true;

		return false;
	}

	/// <summary>Whether a rule reaches a line step.</summary>
	public bool ReachesStep(RuleSymbol rule)
	{
		return _steps.Contains(rule);
	}

	/// <summary>Whether a node reaches a line step, in itself or through a call.</summary>
	public bool ReachesStep(Node node)
	{
		foreach (var one in NodeWalk.Reading(node, _recoveries))
			if (one is Node.LineStep || one is Node.Call(var called, _) && _steps.Contains(called))
				return true;

		return false;
	}

	/// <summary>Whether a rule reaches a block binding.</summary>
	public bool ReachesBlock(RuleSymbol rule)
	{
		return _blocks.Contains(rule);
	}

	/// <summary>Whether the last thing a rule reads can be a line step.</summary>
	public bool EndsWithLineStep(RuleSymbol rule)
	{
		return _ends.Contains(rule);
	}

	/// <summary>Whether a rule takes line steps again and again: a repetition that reaches one, in it or below it.</summary>
	public bool TakesLineStepsRepeatedly(RuleSymbol rule)
	{
		return _repeats.Contains(rule);
	}

	/// <summary>The rules that reach a node <paramref name="holds"/> picks, to a fixed point over the calls.</summary>
	void Settle(List<RuleSymbol> rules, HashSet<RuleSymbol> into, Func<Node, bool> holds)
	{
		var calls = new Dictionary<RuleSymbol, List<RuleSymbol>>();

		foreach (var rule in rules)
		{
			calls[rule] = [];

			foreach (var node in NodeWalk.Reading(_bodies[rule], _recoveries))
			{
				if (holds(node))
					into.Add(rule);

				if (node is Node.Call(var called, _))
					calls[rule].Add(called);
			}
		}

		for (var changed = into.Count > 0; changed; )
		{
			changed = false;

			foreach (var rule in rules)
				if (!into.Contains(rule) && calls[rule].Exists(into.Contains))
					changed |= into.Add(rule);
		}
	}

	/// <summary>Whether the last thing a node reads can be a line step, given what is known of the rules so far.</summary>
	bool EndsWithStep(Node node)
	{
		// As deep as the rule is written (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => EndsWithStep(node));

		switch (node)
		{
			case Node.LineStep:
				return true;

			case Node.Call(var called, _):
				return _ends.Contains(called);

			// The last part, and the one before it where the last may read nothing, and so on.
			case Node.Sequence(var parts):
				for (var i = parts.Count - 1; i >= 0; i--)
				{
					if (EndsWithStep(parts[i]))
						return true;

					if (!_nullable(parts[i]))
						return false;
				}

				return false;

			case Node.Choice(var alternatives):
				return alternatives.Any(EndsWithStep);

			case Node.Block block:
				return EndsWithStep(block.Body) || _nullable(block.Body) && EndsWithStep(block.Opener);

			case Node.Repeat(var body, _, var max) when max != 0:
				return EndsWithStep(body);

			case Node.Counted(var body, _, _):
				return EndsWithStep(body);

			case Node.Capture(_, var body):
				return EndsWithStep(body);

			case Node.Construct(var body, _):
				return EndsWithStep(body);

			case Node.Atomic(var body):
				return EndsWithStep(body);

			case Node.Marked(var body, _):
				return EndsWithStep(body);

			case Node.Bind(_, var body, _):
				return EndsWithStep(body);

			default:
				return false;
		}
	}

	/// <summary>Whether a node holds a repetition that can take more than one turn and reaches a line step, or calls a rule that does.</summary>
	bool RepeatsSteps(Node node)
	{
		foreach (var one in NodeWalk.Reading(node, _recoveries))
		{
			if (one is Node.Repeat { Max: not (0 or 1) } repeat && ReachesStep(repeat.Body))
				return true;

			if (one is Node.Counted counted && ReachesStep(counted.Body))
				return true;

			if (one is Node.Call(var called, _) && _repeats.Contains(called))
				return true;
		}

		return false;
	}
}
