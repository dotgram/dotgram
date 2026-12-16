using System;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>
/// Line blocks in the graph: a block binding lowered to a <see cref="Node.Block"/>, and the questions every pass
/// that reads one asks in one place (docs/internal/design/line-blocks.md).
/// </summary>
sealed partial class GrammarNormalizer
{
	/// <summary>The number the next block binding lowered or copied is given (<see cref="Node.Block.Site"/>).</summary>
	int _blockSites;

	/// <summary>
	/// The references in role patterns that are the block width (<see cref="GrammarBinder.Widths"/>): by identity,
	/// so that a rule lowered while a role pattern is, a specialization's body among them, reads its own words as
	/// names.
	/// </summary>
	readonly HashSet<Expr> _widths = new(NodeIdentityComparer.Instance);

	/// <summary>
	/// A fresh number for a block binding. Lowering asks it for every binding it lowers — a specialization is
	/// lowered anew, so two specializations of one rule are two sites — and a copy of a body into another rule
	/// asks it for every binding the copy holds.
	/// </summary>
	/// <remarks>
	/// A site is the identity of one <see cref="Node.Block"/> and nothing more: two copies of one binding read
	/// the same prefix, so what a reader keeps per prefix is keyed by the prefix's shape, not by the site. The
	/// numbers follow the order the grammar is lowered in, so the same grammar numbers its blocks the same way
	/// every time it is compiled.
	/// </remarks>
	int NextBlockSite()
	{
		return _blockSites++;
	}

	/// <summary>
	/// <c>use X as R in Body</c>, or the short form with what follows it in its sequence as
	/// <paramref name="rest"/>, lowered to a block.
	/// </summary>
	/// <param name="rest">
	/// The short form's scope, already lowered; null for the long form, whose scope is its <c>in</c> operand. A
	/// short form with nothing to govern has been told so by the binder and is lowered over nothing.
	/// </param>
	Node LowerUse(Expr.Use use, Node? rest, GrammarNamespace ns)
	{
		var opener = Lower(use.Opener, ns);

		Node? pattern = null;

		if (use.RoleOperand is { } written)
		{
			foreach (var width in GrammarBinder.Widths(written))
				_widths.Add(width);

			pattern = Lower(written, ns);
		}

		var body = use.Body is { } scope ? Lower(scope, ns) : rest ?? Node.Empty.Instance;

		return new Node.Block(opener, RoleOf(use.Role), pattern, Seamed(body, ns), NextBlockSite());
	}

	static BlockRole RoleOf(UseRole role)
	{
		return role switch
		{
			UseRole.Prefix  => BlockRole.Prefix,
			UseRole.Indent  => BlockRole.Indent,
			UseRole.General => BlockRole.General,
			_               => throw new ArgumentOutOfRangeException(nameof(role), role, null),
		};
	}

	/// <summary>
	/// A block's body with the seam between the opener and it: an ordinary <c>&amp;</c> seam, woven as
	/// <see cref="LowerSequence"/> weaves one — not next to trivia the author wrote, not before a guard, and not
	/// where the namespace has no trivia.
	/// </summary>
	Node Seamed(Node body, GrammarNamespace ns)
	{
		if (TriviaFor(ns) is not { } trivia || body is Node.Empty)
			return body;

		var first = body is Node.Sequence(var parts) && parts.Count > 0 ? parts[0] : body;

		if (first is Node.Guard || IsSeam(first, trivia))
			return body;

		return Flatten([trivia, body], _withRoots);
	}

	/// <summary>
	/// Whether a block commits its body as it commits its opener. It does not: the opener is read whole, the body
	/// keeps its ways back (docs/internal/design/line-blocks.md §4.1).
	/// </summary>
	/// <remarks>
	/// The one place every pass asks, so that the other answer — the whole construct committed — is a change
	/// here and in the tests that hold it: <see cref="Doors.LeavesOne"/>, what follows a block's opener in
	/// <see cref="FollowSets"/>, <see cref="Retention"/>'s two ends of a block, and the readers' kept answers.
	/// </remarks>
	internal static bool CommitsBody(Node.Block block)
	{
		return false;
	}

	/// <summary>
	/// Whether what a node reads, at a given position, depends on the block frames in force there: a line step,
	/// which reads the prefixes of the frames it finds, and a block, whose frame is made over the one it finds.
	/// </summary>
	/// <remarks>
	/// The one answer to "may two askings at one place read differently because of line blocks": the analyses
	/// that model an answer kept by position ask it (<see cref="ExponentialRepetition"/>'s settled braces), and so
	/// must every answer the readers keep by position. A rule answers it through what it reaches.
	/// </remarks>
	internal static bool ReadsFrames(Node node)
	{
		return node is Node.LineStep or Node.Block;
	}

	/// <summary>Whether a graph holds a line block anywhere: a block binding or a line step.</summary>
	internal static bool HoldsLineBlocks(RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		foreach (var body in graph.Bodies.Values)
			foreach (var node in NodeWalk.Reading(body, graph))
				if (ReadsFrames(node))
					return true;

		return false;
	}
}
