using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

sealed partial class Machine
{
	/// <summary>Each rule asked of, and whether it reads one lexeme (<see cref="ReadsOneLexeme"/>).</summary>
	readonly Dictionary<RuleSymbol, bool> _lexemes = [];

	/// <summary>
	/// Whether a refusal names a call of this rule by the rule's name: a rule that reads one lexeme
	/// (docs/syntax.md §7.5, "What a refusal names").
	/// </summary>
	/// <remarks>
	/// <para>
	/// A lexeme is read with no seam inside it, so a rule reads one only where no seam is woven into
	/// anything it reads — neither its own body nor any rule it reaches. It reaches no rule that
	/// reaches itself, itself included; it cannot match nothing; it is called with no arguments (a
	/// specialization, called once its arguments are written into a copy of it, is named as the rule
	/// it was made from); and it is not a rule <c>trivia</c> is made of, nor reaches one, nor
	/// <c>wordboundary</c>: the seam says nothing of its own, and the boundary is a look. Whether it builds a value does not matter: <c>Name</c>,
	/// <c>Identifier</c> and <c>Digits</c> read one lexeme whether or not they are typed.
	/// </para>
	/// <para>
	/// And it is one of two things. A rule a rule with a seam woven into its body calls: what stands
	/// between two seams. Or a rule spelled out of characters alone (<see cref="Spelled"/>) — literals,
	/// classes, <c>any</c> and rules that read one character, however repeated, grouped or chosen
	/// between — which is how a grammar that weaves no seam anywhere still writes its tokens:
	/// <c>Atext</c>, <c>Digit</c>, <c>Eol</c>. A rule made of other rules, such a grammar's
	/// <c>Header</c> or <c>Section</c>, is said by what can begin it; so is a rule made of lexemes
	/// inside a lexeme, which is a part of it and not one of its own.
	/// </para>
	/// <para>
	/// The question is the grammar's and not the reading's: every way of reading a grammar asks it of
	/// the same rules, so that a refusal says the same thing however the parser was written.
	/// </para>
	/// </remarks>
	internal bool ReadsOneLexeme(RuleSymbol rule)
	{
		if (_lexemes.TryGetValue(rule, out var known))
			return known;

		var reads = !rule.IsBuiltIn &&
			!SeamReached.Contains(rule) &&
			rule.Name != "wordboundary" &&
			_graph.Bodies.TryGetValue(rule, out var body) &&
			!FirstSets.Nullable(body, _graph) &&
			Unseamed(rule) &&
			(CalledAcrossSeams.Contains(rule) || Spelled(body));

		_lexemes[rule] = reads;

		return reads;
	}

	/// <summary>The rules a rule with a seam woven into its body calls with no arguments.</summary>
	HashSet<RuleSymbol> CalledAcrossSeams => _calledAcrossSeams ??= AcrossSeams();

	HashSet<RuleSymbol>? _calledAcrossSeams;

	HashSet<RuleSymbol> AcrossSeams()
	{
		var called = new HashSet<RuleSymbol>();

		foreach (var body in _graph.Bodies.Values)
		{
			var seamed = false;
			var calls  = new List<RuleSymbol>();

			foreach (var node in NodeWalk.Descendants(body))
			{
				if (Seam(node))
					seamed = true;
				else if (node is Node.Call(var rule, { Count: 0 }))
					calls.Add(rule);
			}

			if (seamed)
				called.UnionWith(calls);
		}

		return called;
	}

	/// <summary>
	/// Whether a body is spelled out of characters alone: literals, classes, the built-ins (<c>any</c>,
	/// <c>eol</c>) and calls of rules that read one character, under sequences, choices, repetitions, groups, braces, captures
	/// and looks — no other rule, guard, condition, recognizer of the host or text read again.
	/// </summary>
	bool Spelled(Node body)
	{
		foreach (var node in NodeWalk.Descendants(body))
			switch (node)
			{
				case Node.Literal or Node.Element or Node.Empty or Node.Glue or Node.Behind:
				case Node.Sequence or Node.Choice { Selection: null } or Node.Repeat or Node.Atomic:
				case Node.Capture or Node.Construct or Node.Marked or Node.Lookahead:
					break;

				case Node.Call(var called, { Count: 0 }) when called.IsBuiltIn || OneCharacterRule(called, []):
					break;

				default:
					return false;
			}

		return true;
	}

	/// <summary>Whether a rule reads exactly one character: a class, a literal of one, <c>any</c>, or a choice of such.</summary>
	bool OneCharacterRule(RuleSymbol rule, HashSet<RuleSymbol> seen)
	{
		return seen.Add(rule) && _graph.Bodies.TryGetValue(rule, out var body) && One(body);

		bool One(Node node)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => One(node));

			return node switch
			{
				Node.Element                                    => true,
				Node.Literal({ Length: 1 })                     => true,
				Node.Sequence([var only])                       => One(only),
				Node.Atomic(var inside)                         => One(inside),
				Node.Choice(var alternatives) { Selection: null } => alternatives.All(One),
				Node.Call(var called, { Count: 0 })             => IsAny(node) || OneCharacterRule(called, seen),
				_                                               => false,
			};
		}
	}

	/// <summary>Whether no seam is woven into what a rule reads, and no rule it reaches reaches itself.</summary>
	bool Unseamed(RuleSymbol rule)
	{
		var seen    = new HashSet<RuleSymbol> { rule };
		var pending = new Stack<RuleSymbol>();

		pending.Push(rule);

		while (pending.Count > 0)
		{
			var one = pending.Pop();

			if (!_graph.Bodies.TryGetValue(one, out var body))
				continue;

			foreach (var node in NodeWalk.Descendants(body))
			{
				if (Seam(node))
					return false;

				// What the trivia reads is read where it is, and refuses only where the input ran out.
				if (node is Node.Call(var reached, _) && SeamReached.Contains(reached))
					return false;

				if (node is not Node.Call(var called, var arguments) || called.IsBuiltIn)
					continue;

				// Arguments are read where the rule is called, and what they read is not known here.
				if (arguments.Count > 0 || called.Equals(rule) || Reaches(called, called))
					return false;

				if (seen.Add(called))
					pending.Push(called);
			}
		}

		return true;
	}

	/// <summary>Whether reading <paramref name="from"/> may call <paramref name="rule"/>.</summary>
	bool Reaches(RuleSymbol from, RuleSymbol rule)
	{
		var seen    = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		pending.Push(from);

		while (pending.Count > 0)
		{
			var one = pending.Pop();

			if (!seen.Add(one) || !_graph.Bodies.TryGetValue(one, out var body))
				continue;

			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Call(var called, _))
				{
					if (called.Equals(rule))
						return true;

					pending.Push(called);
				}
		}

		return false;
	}
}
