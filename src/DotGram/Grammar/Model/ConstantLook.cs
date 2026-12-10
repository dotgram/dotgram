using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// A look past the trivia whose operand can only begin with what the trivia reads up: it answers the same everywhere.
/// </summary>
/// <remarks>
/// <para>
/// In a spaced namespace a look tests the next token (§3.4, §4.5): it reads the trivia first, kept, and tests its
/// operand after it. After a run the trivia reads to its end, the next character is never one the run reads, so
/// <c>Name &amp; ?='\n'</c> under <c>trivia = Std.Spacing?</c> never passes and <c>?!' '</c> always does. The author
/// meant the place the look stands, which is what <c>~</c> says: <c>Name ~ ?='\n'</c>.
/// </para>
/// <para>
/// Only what is proven is told, because a grammar is built with warnings as errors: the characters a repetition in the
/// trivia reads one at a time, each a whole turn of it, against what the operand can begin with. A character the
/// trivia reads only as part of something longer — the <c>/</c> of a comment — is not one the next token cannot begin
/// with, and is not told.
/// </para>
/// </remarks>
static class ConstantLook
{
	/// <summary>A look past the trivia that answers the same wherever it stands.</summary>
	public const string Constant = "GRAM4069";

	public static IReadOnlyList<GramDiagnostic> Check(RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		var reported  = new List<GramDiagnostic>();
		var swallowed = new Dictionary<Node, FirstSets.First>();

		foreach (var rule in graph.Rules)
		{
			if (rule.Declaration is not { } declaration || !graph.Bodies.TryGetValue(rule, out var body))
				continue;

			foreach (var (look, skipped) in Looks(body, graph))
			{
				if (FirstSets.Nullable(look.Tested, graph))
					continue;

				if (!swallowed.TryGetValue(skipped, out var gone))
					swallowed[skipped] = gone = Swallowed(skipped, graph, []);

				var tested = FirstSets.Of(look.Tested, graph);

				if (!tested.IsKnown || tested.Ranges.Count == 0 || Size(tested.And(gone)) != Size(tested))
					continue;

				reported.Add(new GramDiagnostic(
					Constant,
					$"The look {look} in '{rule.Name}' tests the next token, past the trivia, and the trivia reads up every " +
					$"character {look.Tested} can begin with: the look {(look.IsPositive ? "never passes" : "always passes")}. " +
					"Write '~' before it to test the place it stands (docs/syntax.md §3.4).",
					declaration.At.Position,
					declaration.At.Length,
					GramSeverity.Warning));

				break;
			}
		}

		return reported;
	}

	/// <summary>
	/// Every look that tests past the trivia, with the trivia it reads first: a look that reads it itself, and a look that
	/// stands right after a seam that keeps what it read, which tests the same place without reading it again.
	/// </summary>
	static IEnumerable<(Node.Lookahead Look, Node Skipped)> Looks(Node body, RecognitionGraph graph)
	{
		var seams = new HashSet<RuleSymbol>(graph.Trivia.Values.OfType<Node.Call>().Select(static call => call.Rule));

		foreach (var node in NodeWalk.Descendants(body))
		{
			if (node is Node.Lookahead { Skipped: { } skipped } past)
				yield return (past, skipped);

			if (node is not Node.Sequence(var parts))
				continue;

			for (var i = 0; i < parts.Count; i++)
			{
				if (parts[i] is not Node.Lookahead { PastTrivia: false } here)
					continue;

				var before = i - 1;

				while (before >= 0 && parts[before] is Node.Lookahead or Node.Guard or Node.Capture(_, Node.Lookahead))
					before--;

				if (before >= 0 && parts[before] is Node.Call(var seam, _) call && seams.Contains(seam) &&
					graph.Bodies.TryGetValue(seam, out var kept) && Keeps(kept, graph, []))
					yield return (here, call);
			}
		}
	}

	static bool Keeps(Node body, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		return body switch
		{
			Node.Atomic => true,
			Node.Call(var called, _) when seen.Add(called) && graph.Bodies.TryGetValue(called, out var next) => Keeps(next, graph, seen),
			_ => false,
		};
	}

	static int Size(FirstSets.First first)
	{
		return first.Ranges.Sum(static range => range.To - range.From + 1);
	}

	/// <summary>The characters the trivia reads up: after it, the next character is none of them.</summary>
	/// <remarks>
	/// Over a choice, the characters every alternative reads up: the trivia is kept as one alternative read it, and
	/// after <c>' '+ | '\t'*</c> has read spaces a tab may come next. Inside one turn of a repetition the alternatives
	/// add up instead (<see cref="Single"/>): the repetition takes another turn while any of them matches.
	/// </remarks>
	static FirstSets.First Swallowed(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		return node switch
		{
			Node.Repeat(var turn, _, null)     => Single(turn, graph, []),
			Node.Repeat(var once, 0, 1)        => Swallowed(once, graph, seen),
			Node.Atomic(var kept)              => Swallowed(kept, graph, seen),
			Node.Choice(var alternatives)      => alternatives.Skip(1).Aggregate(Swallowed(alternatives[0], graph, seen), (all, one) => all.And(Swallowed(one, graph, seen))),
			Node.Call(var called, { Count: 0 }) when seen.Add(called) && graph.Bodies.TryGetValue(called, out var body)
			                                   => Swallowed(body, graph, seen),
			_                                  => FirstSets.First.None,
		};
	}

	/// <summary>The characters a node reads as the whole of one reading of one character.</summary>
	static FirstSets.First Single(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		return node switch
		{
			Node.Element                       => Known(FirstSets.Of(node, graph)),
			Node.Literal(var text) when text.Length == 1 => Known(FirstSets.Of(node, graph)),
			Node.Repeat(var turn, 0 or 1, _)   => Single(turn, graph, seen),
			Node.Atomic(var kept)              => Single(kept, graph, seen),
			Node.Choice(var alternatives)      => alternatives.Aggregate(FirstSets.First.None, (all, one) => all.Or(Single(one, graph, seen))),
			Node.Call(var called, { Count: 0 }) when seen.Add(called) && graph.Bodies.TryGetValue(called, out var body)
			                                   => Single(body, graph, seen),
			_                                  => FirstSets.First.None,
		};
	}

	static FirstSets.First Known(FirstSets.First first)
	{
		return first.IsKnown ? first : FirstSets.First.None;
	}
}
