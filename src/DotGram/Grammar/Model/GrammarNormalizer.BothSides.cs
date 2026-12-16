using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// A step of a left-recursive rule that may end with the rule itself, written in the step or reached through the rules
/// it calls at its end: recursive on both sides, which §4.3 refuses.
/// </summary>
/// <remarks>
/// <para>
/// <c>E = E &amp; '+' &amp; E</c> says it in one alternative. <c>E = E &amp; '+' &amp; O</c> over <c>O = E | 'x'</c>
/// says the same through <c>O</c>, which may be read as nothing but a call of <c>E</c>: the alternative then reads as
/// <c>E &amp; '+' &amp; E</c>, and the trailing <c>E</c> takes everything to its right, so what is written
/// left-associative parses right-associative. And a refused input is read in every grouping, each step the inner
/// rule gives back taken again by the loop around it: Catalan many readings, more than any power of the input.
/// </para>
/// <para>
/// What counts is the rule read with nothing around it, the same shape the one-alternative check sees after its
/// substitutions: <c>O = 'm'? &amp; E</c>, <c>O = E &amp; 'x'?</c> and <c>O = O &amp; '*' &amp; E | E</c> all may be
/// read so. A call that always reads something of its own before the rule — a prefix, <c>P = 'let' &amp; E</c> —
/// is not this: it is how a construct that runs to the right is written, and is no grouping the author left open.
/// Braces keep one reading of what they hold, and are not looked into, as the one-alternative check does not.
/// </para>
/// </remarks>
sealed partial class GrammarNormalizer
{
	/// <summary>
	/// The rules that may read nothing where a recognizer of the host may stand: worked out once, when first asked, from
	/// <see cref="_nullable"/>.
	/// </summary>
	HashSet<RuleSymbol>? _bothSidesStanding;

	/// <summary>
	/// The calls by which <paramref name="step"/> may end with <paramref name="rule"/> itself, from the call the step ends
	/// with down to the rule; null where it cannot. A call of the rule itself at the end is the one call.
	/// </summary>
	/// <remarks>
	/// The step may end with what follows a part only where all that follows may read nothing; the call it ends with
	/// counts where it may be read as nothing but a call of the rule (<see cref="ReadsAs"/>).
	/// </remarks>
	List<RuleSymbol>? EndsThrough(Node step, RuleSymbol rule)
	{
		if (_bothSidesStanding is null)
		{
			ComputeNullability();

			_bothSidesStanding = StandingForBothSides();
		}

		return Ends(step);

		List<RuleSymbol>? Ends(Node node)
		{
			if (DeepStack.Low)
				return DeepStack.Run(() => Ends(node));

			switch (node)
			{
				case Node.Construct(var built, _):
					return Ends(built);

				// What a block reads last is its body's last.
				case Node.Block block:
					return Ends(block.Body);

				case Node.Capture(_, var captured):
					return Ends(captured);

				case Node.Bind(_, var bound, _):
					return Ends(bound);

				case Node.Marked(var marked, _):
					return Ends(marked);

				case Node.Repeat(var repeated, _, var max) when max != 0:
					return Ends(repeated);

				case Node.Counted(var counted, _, _):
					return Ends(counted);

				case Node.Choice(var alternatives):
					foreach (var alternative in alternatives)
						if (Ends(alternative) is { } found)
							return found;

					return null;

				case Node.Sequence(var operands):
					for (var i = operands.Count - 1; i >= 0; i--)
					{
						if (Ends(operands[i]) is { } found)
							return found;

						if (!MayReadNothing(operands[i]))
							return null;
					}

					return null;


				case Node.Call(var called, _):
					return ReadsAs(called, rule, []);

				default:
					return null;
			}
		}
	}

	/// <summary>
	/// The calls from <paramref name="called"/> down to <paramref name="rule"/> where <paramref name="called"/> may be
	/// read as nothing but a call of it — everything else in the body that reads it read empty; null where it cannot.
	/// </summary>
	List<RuleSymbol>? ReadsAs(RuleSymbol called, RuleSymbol rule, HashSet<RuleSymbol> entered)
	{
		if (ReferenceEquals(called, rule))
			return [rule];

		// A rule entered again on the way reads as nothing a first entry did not.
		if (!entered.Add(called) || !_bodies.TryGetValue(called, out var body))
			return null;

		if (Only(body) is not { } below)
			return null;

		below.Insert(0, called);

		return below;

		List<RuleSymbol>? Only(Node node)
		{
			if (DeepStack.Low)
				return DeepStack.Run(() => Only(node));

			switch (node)
			{
				case Node.Construct(var built, _):
					return Only(built);

				// The opener and then the body, read as the call only where the opener may read nothing.
				case Node.Block block:
					return MayReadNothing(block.Opener) ? Only(block.Body) : null;

				case Node.Capture(_, var captured):
					return Only(captured);

				case Node.Bind(_, var bound, _):
					return Only(bound);

				case Node.Marked(var marked, _):
					return Only(marked);

				// One turn of the body read as the call, the others, where there must be more, read empty.
				case Node.Repeat(var repeated, var min, var max) when max != 0 && (min <= 1 || MayReadNothing(repeated)):
					return Only(repeated);

				case Node.Counted(var counted, _, _):
					return Only(counted);

				case Node.Choice(var alternatives):
					foreach (var alternative in alternatives)
						if (Only(alternative) is { } found)
							return found;

					return null;

				case Node.Sequence(var operands):
					for (var i = 0; i < operands.Count; i++)
					{
						if (!Around(operands, i))
							continue;

						if (Only(operands[i]) is { } found)
							return found;
					}

					return null;

				case Node.Call(var next, _):
					return ReadsAs(next, rule, entered);

				default:
					return null;
			}
		}

		bool Around(IReadOnlyList<Node> operands, int at)
		{
			for (var i = 0; i < operands.Count; i++)
				if (i != at && !MayReadNothing(operands[i]))
					return false;

			return true;
		}
	}

	/// <summary>
	/// Whether a part may read nothing, a recognizer of the host that may stand counted as reading nothing: the check for
	/// left recursion takes one at its word that it consumes, but where <c>@Ws</c> stands, <c>O = @Ws &amp; E</c> is read
	/// as <c>E</c> as surely as <c>O = 'm'? &amp; E</c> is. One that always moves reads (<see cref="FirstSets"/>, hosts).
	/// </summary>
	bool MayReadNothing(Node node)
	{
		return FirstSets.Nullable(node, _bothSidesStanding!.Contains, _boundBodies, hosts: true);
	}

	/// <summary>The rules that may read nothing, a recognizer of the host that may stand counted as reading nothing.</summary>
	HashSet<RuleSymbol> StandingForBothSides()
	{
		var standing = new HashSet<RuleSymbol>(_nullable.Where(static one => one.Value).Select(static one => one.Key));

		for (var changed = true; changed; )
		{
			changed = false;

			// A Std.Nested refused for its arguments (GRAM4037) is taken to read something, as ComputeNullability takes it.
			foreach (var rule in _rules)
				if (!standing.Contains(rule) && !_refusedPairs.Contains(rule) && _bodies.TryGetValue(rule, out var body) &&
					FirstSets.Nullable(body, standing.Contains, _boundBodies, hosts: true))
					changed |= standing.Add(rule);
		}

		return standing;
	}

	/// <summary>
	/// Whether a step of a left-recursive rule is recursive on both sides, said where it is: one that ends with a call of
	/// the rule itself, or may end with one written in it or reached through the rules it ends with.
	/// </summary>
	bool RefusedBothSides(RuleSymbol rule, Node step)
	{
		if (EndsWith(step, rule))
		{
			Report(
				LeftRecursion,
				$"An alternative of '{rule.Name}' is recursive on both sides. Ordered choice cannot " +
				"settle which way it groups: the trailing call would take everything to the right. " +
				"Write the operands at the next level of precedence down (docs/syntax.md §4.3).",
				rule.Declaration!.At);

			return true;
		}

		if (EndsThrough(step, rule) is not { } path)
			return false;

		Report(LeftRecursion, BothSides(rule, path), rule.Declaration!.At);

		return true;
	}

	/// <summary>The message for a step that may end with its own rule through the calls <paramref name="path"/>.</summary>
	static string BothSides(RuleSymbol rule, List<RuleSymbol> path)
	{
		var through = path.Count == 1
			? $"its trailing call of '{rule.Name}' may be the last thing it reads"
			: $"'{path[0].Name}' at its end may be read as nothing but '{rule.Name}'" +
				(path.Count > 2 ? $" (through {string.Join(", ", path.GetRange(1, path.Count - 2).ConvertAll(static one => $"'{one.Name}'"))})" : "");

		return
			$"An alternative of '{rule.Name}' is recursive on both sides: {through}. Ordered choice cannot settle which way " +
			"it groups: the trailing call would take everything to the right, and a refused input would be read in every " +
			"grouping. Write the operands at the next level of precedence down (docs/syntax.md §4.3).";
	}
}
