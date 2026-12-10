using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// Spacing the turns of a list.
/// </summary>
/// <remarks>
/// <para>
/// §4.5 seams the turns of a repetition whose body is a sequence, and leaves a
/// repetition of a single operand alone — that is how a lexeme is written, and spacing
/// <c>['0'..'9']+</c> would make <c>1 2</c> one number. But a repetition of a rule that
/// builds a value is not the inside of a lexeme: it is a collection, the very shape
/// §4.1 case 2 gathers, and a grammar that separates its operands with trivia expects
/// its collections separated the same way. <c>entries: Entry*</c> must read
/// <c>a; b;</c>, not only <c>a;b;</c>.
/// </para>
/// <para>
/// Valuedness was written here as *the* line, and it is one of two. A valueless rule is
/// a fragment of text — <c>Name = Letter+</c> stays one word — while a valued one is a
/// thing an author collects, and things are spaced. That line needs the types, so this
/// runs after <c>ComputeTypes</c> rather than inside lowering, and after
/// <c>CollectSequences</c>, whose implicit capture it must see already written.
/// </para>
/// <para>
/// The second line is §4.5's own, reaching one step further than <c>Repeated</c> could.
/// <c>Repeated</c> spaces a repetition whose body is a sequence, on the grounds that an
/// author who wrote a seam inside a turn has already allowed one at the join; but it sees
/// only the node in front of it, and <c>Item+</c> is a call. So a turn that is a call to a
/// rule whose own body carries the seam is spaced here for exactly the reason
/// <c>Repeated</c> gives — the seam inside the turn and the seam between turns are the
/// same question, and answering them differently is what made <c>Item = "when" &amp;
/// ['a'..'z']</c> under <c>Item+</c> read one turn and refuse the second. A callee with no
/// seam of its own — anything declared where <c>trivia</c> is empty — is untouched, which
/// is what keeps a lexeme a lexeme.
/// </para>
/// </remarks>
sealed partial class GrammarNormalizer
{
	/// <summary>
	/// Seam the turns of every repetition of a valued rule, captured or bare.
	/// </summary>
	void SpaceLists()
	{
		var replaced = new List<Node>();

		Node? loop = null;

		foreach (var rule in _rules)
		{
			// A rule with no seam has nothing to insert.
			if (!_trivia.TryGetValue(rule, out var seam))
				continue;

			// A rule that climbs or folds is spaced as any other: §4.5 says a list's turns are
			// spaced, and the strengths say nothing about it. Only the fold's own loop is left as
			// it is, since it is the fold's and not a run the author wrote; its steps are spaced
			// already, from the operand they follow.
			loop = _folds.TryGetValue(rule, out var fold) ? fold.Loop : null;

			_bodies[rule] = Space(_bodies[rule], seam);
		}

		Forget(replaced);

		// A node rebuilt hands on what was recorded against the one it replaces (Carry): a
		// recovery, a climb's level, a binding power, a fold's loop and accumulators. The old one
		// keeps them until every body is spaced, since one node may stand in several places.
		Node Space(Node node, Node seam)
		{
			var spaced = Spaced(node, seam);

			if (!ReferenceEquals(spaced, node))
			{
				Carry(node, spaced);

				replaced.Add(node);
			}

			return spaced;
		}

		Node Spaced(Node node, Node seam)
		{
			switch (node)
			{
				case Node.Repeat(var steps, var min, var max) when ReferenceEquals(node, loop):
					return Space(steps, seam) is var stepped && ReferenceEquals(stepped, steps)
						? node
						: new Node.Repeat(stepped, min, max);

				case Node.Repeat(var turn, var min, var max)
					when max is not (0 or 1) && Listed(turn):
					return new Node.Repeat(new Node.Sequence([seam, Space(turn, seam)]), min, max);

				case Node.Sequence(var parts):
				{
					var rebuilt = Rebuilt(parts, seam);

					return rebuilt is null ? node : new Node.Sequence(rebuilt);
				}

				case Node.Choice(var alternatives):
				{
					var rebuilt = Rebuilt(alternatives, seam);

					return rebuilt is null ? node : ((Node.Choice)node).Rebuild(rebuilt);
				}

				case Node.Repeat(var body, var min, var max):
					return Space(body, seam) is var inner && ReferenceEquals(inner, body)
						? node
						: new Node.Repeat(inner, min, max);

				case Node.Atomic(var kept):
					return Space(kept, seam) is var atomic && ReferenceEquals(atomic, kept)
						? node
						: new Node.Atomic(atomic);

				case Node.Marked(var kept, var text):
					return Space(kept, seam) is var marked && ReferenceEquals(marked, kept)
						? node
						: new Node.Marked(marked, text);

				case Node.Capture(var name, var captured):
					return Space(captured, seam) is var held && ReferenceEquals(held, captured)
						? node
						: new Node.Capture(name, held);

				case Node.Construct(var built, var how):
					return Space(built, seam) is var made && ReferenceEquals(made, built)
						? node
						: new Node.Construct(made, how);

				// A binding's text is what its body read, seams between turns included, as a
				// capture's is.
				case Node.Bind bind:
					return Space(bind.Body, seam) is var bound && ReferenceEquals(bound, bind.Body)
						? node
						: bind with { Body = bound };

				// A count by a length is spaced between its turns as any repetition is, unless a
				// number rules out a second turn: a length is not known to be 0 or 1 here.
				case Node.Counted(var turn, var min, var max)
					when max is not CountBound.Items { Count: 0 or 1 } && Listed(turn):
					return new Node.Counted(new Node.Sequence([seam, Space(turn, seam)]), min, max);

				case Node.Counted(var body, var min, var max):
					return Space(body, seam) is var counted && ReferenceEquals(counted, body)
						? node
						: new Node.Counted(counted, min, max);

				default:
					return node;
			}
		}

		IReadOnlyList<Node>? Rebuilt(IReadOnlyList<Node> nodes, Node seam)
		{
			List<Node>? rebuilt = null;

			for (var i = 0; i < nodes.Count; i++)
			{
				var spaced = Space(nodes[i], seam);

				if (rebuilt is null && !ReferenceEquals(spaced, nodes[i]))
					rebuilt = [.. nodes.Take(i)];

				rebuilt?.Add(spaced);
			}

			return rebuilt;
		}
	}

	/// <summary>A turn whose join with the next one is a seam.</summary>
	/// <remarks>
	/// Two reasons, and either is enough. A valued rule is a list's element, and elements are
	/// spaced. A rule whose body carries its own seam has a seam inside a turn, and §4.5 says
	/// the join between turns is the same seam.
	/// </remarks>
	bool Listed(Node turn)
	{
		return turn switch
		{
			Node.Call(var called, { Count: 0 }) => Spaceable(called),
			Node.Capture(_, Node.Call(var called, { Count: 0 })) => Spaceable(called),
			Node.Bind(_, Node.Call(var called, { Count: 0 }), _) => Spaceable(called),
			_ => false,
		};
	}

	/// <summary>Whether a called rule is a list's element or carries a seam of its own.</summary>
	/// <remarks>
	/// The seam is looked for in the callee's own body and against the callee's own trivia,
	/// not the caller's: a rule declared where <c>trivia</c> is empty has none to find, and
	/// that is precisely the rule that must not be spaced between turns. Reading the body
	/// mid-pass is safe because spacing only ever inserts seams, so a body examined before
	/// its own turn comes round cannot lose one.
	/// </remarks>
	bool Spaceable(RuleSymbol called)
	{
		// A rule made for a turn of a joined string is spaced as the turn it was made from: the seam such a turn begins with is
		// its owner's to read (GrammarNormalizer.RuleValues.cs). One made to read an untyped rule in place is spaced as that
		// rule is.
		if (_joinParts.Contains(called))
			return false;

		foreach (var through in _readThrough.Concat(_pairedThrough))
			if (through.Value == called)
			{
				called = through.Key;

				break;
			}

		return _types.ContainsKey(called) ||
		_trivia.TryGetValue(called, out var inner) &&
		_bodies.TryGetValue(called, out var body) &&
		body is Node.Sequence(var parts) &&
		parts.Any(part => IsSeam(part, inner));
	}
}
