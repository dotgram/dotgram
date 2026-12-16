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
		var site = NextBlockSite();

		_blockAt[site] = use.At;

		return new Node.Block(opener, RoleOf(use.Role), pattern, Seamed(body, ns), site);
	}

	/// <summary>A copy of a block binding into another rule: another site, written where the original was.</summary>
	Node.Block CopiedBlock(Node.Block block, Node opener, Node? pattern, Node body)
	{
		var site = NextBlockSite();

		if (_blockAt.TryGetValue(block.Site, out var at))
			_blockAt[site] = at;

		return new Node.Block(opener, block.Role, pattern, body, site);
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

	/// <summary>A recovering repetition under a block binding (v1): on the opener, or anywhere the scope reaches.</summary>
	public const string RecoverUnderBlock = "GRAM4072";

	/// <summary>A prefix — an <c>as prefix</c> opener, or the pattern of <c>as (P)</c> — holding what a prefix may not.</summary>
	public const string PrefixNotAllowed = "GRAM4073";

	/// <summary>A line step or a block binding reached from <c>trivia</c>.</summary>
	public const string LineBlockInTrivia = "GRAM4074";

	/// <summary>A grammar with line blocks asked for what this version does not read them in (GramCompiler).</summary>
	public const string LineBlocksNotRead = "GRAM4075";

	/// <summary>Where each block binding was written, by its site; a copy is where its original was.</summary>
	readonly Dictionary<int, Location> _blockAt = [];

	/// <summary>
	/// The limits of this version on line blocks, each where the grammar holds one: no <c>recover</c> under a block,
	/// a prefix only of what a prefix may hold, no line step or block binding in <c>trivia</c>
	/// (docs/internal/design/line-blocks.md §5, §7).
	/// </summary>
	void CheckLineBlocks()
	{
		var blocks = new List<(RuleSymbol Rule, Node.Block Block)>();

		foreach (var rule in _rules)
			if (_bodies.TryGetValue(rule, out var body))
				foreach (var node in NodeWalk.Reading(body, _recoveries))
					if (node is Node.Block block)
						blocks.Add((rule, block));

		var facts = LineReach.Of(_rules, _bodies, _recoveries, IsNullable);

		if (facts.None)
			return;

		foreach (var (_, block) in blocks)
		{
			foreach (var recovered in Recovered([block.Opener, block.Body]))
				Report(
					RecoverUnderBlock,
					"'recover' cannot be read under a block binding in this version: the binding's scope reaches this " +
						"repetition, on its opener or through what its body calls, and a recovery would skip over line " +
						"breaks the block's prefixes have to read. Read the lines without 'recover', or recover outside " +
						"the binding.",
					recovered.At);

			var at = _blockAt.TryGetValue(block.Site, out var written) ? written : new Location(0, 0);

			if (block.Role == BlockRole.Prefix && PrefixFault(block.Opener, pattern: false) is { } opener)
				Report(PrefixNotAllowed, PrefixText("The opener of 'as prefix', read again at every line step,", opener), at);

			if (block.RolePattern is { } read && PrefixFault(read, pattern: true) is { } fault)
				Report(PrefixNotAllowed, PrefixText("The pattern of 'as (…)', read at every line step,", fault), at);
		}

		foreach (var seam in _trivia.Values.OfType<Node.Call>().Select(static call => call.Rule).Distinct())
			if (facts.Reaches(seam))
				Report(
					LineBlockInTrivia,
					$"'{seam.Name}' is skipped between operands, and it reaches a line step or a block binding: a line " +
						"step is the grammar's, read where the grammar says it, and not trivia's. Take 'blockline' and " +
						"every 'use … as …' out of what trivia reads.",
					seam.Declaration?.At ?? new Location(0, 0));
	}

	static string PrefixText(string what, string fault)
	{
		return what + " is a prefix recognizer: it may hold no capture, guard, construction, recognizer of the host or " +
			"text binding, reach no line step, block binding or itself, read no line break (a look in a pattern may " +
			"look up to the line's end) and repeat nothing without bound but a run of one class. This one " + fault + ".";
	}

	/// <summary>Every recovering repetition these nodes read, through everything they call.</summary>
	List<Recovery> Recovered(IEnumerable<Node> roots)
	{
		var found   = new List<Recovery>();
		var seen    = new HashSet<RuleSymbol>();
		var pending = new Stack<Node>(roots);

		while (pending.Count > 0)
			foreach (var node in NodeWalk.Reading(pending.Pop(), _recoveries))
			{
				if (_recoveries.TryGetValue(node, out var recovery) && !found.Contains(recovery))
					found.Add(recovery);

				if (node is Node.Call(var called, _) && seen.Add(called) && _bodies.TryGetValue(called, out var body))
					pending.Push(body);
			}

		return found;
	}

	/// <summary>
	/// What a prefix holds that a prefix may not, said as the end of a sentence; null where it holds nothing of the
	/// kind. Through everything it calls.
	/// </summary>
	/// <param name="pattern">Whether this is P of <c>as (P)</c>, where a look may read up to the line's end.</param>
	string? PrefixFault(Node prefix, bool pattern)
	{
		var path = new List<RuleSymbol>();

		return Fault(prefix, inLook: false);

		string? Fault(Node node, bool inLook)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Fault(node, inLook));

			switch (node)
			{
				case Node.Capture:
					return "holds a capture";

				case Node.Guard or Node.Choice { Selection: not null }:
					return "holds a guard";

				case Node.Construct or Node.Marked:
					return "holds a construction";

				case Node.External:
					return "calls a recognizer of the host";

				case Node.Bind or Node.Same or Node.Counted:
					return "holds a text binding or reads one";

				case Node.Block:
					return "holds a block binding";

				case Node.LineStep:
					return "reaches a line step";

				case Node.Element { References.Count: > 0 }:
					return "reads a class the host decides";

				case Node.Literal or Node.Element when !inLook && BreakRead(node, []).Reads:
					return "reads a line break";

				case Node.Lookahead(_, var looked) when !inLook:
				{
					var (reads, passes) = BreakRead(looked, []);

					if (reads && (!pattern || passes))
						return pattern ? "looks past the end of a line" : "looks at a line break";

					return Fault(looked, inLook: true);
				}

				case Node.Repeat { Max: null } repeat when Unwrapped(repeat.Body) is not (Node.Element or Node.Literal { Text.Length: 1 }):
					return "repeats without bound something other than one class";

				case Node.Call(var called, var arguments):
				{
					foreach (var argument in arguments)
						if (Fault(argument, inLook) is { } inArgument)
							return inArgument;

					if (path.Contains(called))
						return "reaches itself";

					if (!_bodies.TryGetValue(called, out var body))
						return null;

					path.Add(called);

					var inCalled = Fault(body, inLook);

					path.RemoveAt(path.Count - 1);

					return inCalled is null ? null : inCalled + $" (in '{called.Name}')";
				}
			}

			foreach (var child in node.Children)
				if (Fault(child, inLook) is { } below)
					return below;

			return null;
		}

		static Node Unwrapped(Node node)
		{
			while (node is Node.Atomic(var body))
				node = body;

			return node;
		}
	}

	/// <summary>
	/// Whether a node can read a line break, and whether it can read on past one: a character after the break, in
	/// itself or in what follows it inside the node. Through calls; a rule met again on the way answers both.
	/// </summary>
	(bool Reads, bool Passes) BreakRead(Node node, HashSet<RuleSymbol> path)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => BreakRead(node, path));

		switch (node)
		{
			case Node.Literal(var text):
			{
				var at = text.IndexOfAny(['\r', '\n']);

				if (at < 0)
					return (false, false);

				var end = at;

				while (end < text.Length && text[end] is '\r' or '\n')
					end++;

				return (true, end < text.Length);
			}

			case Node.Element element:
			{
				var first = FirstSets.OfElement(element);

				return (
					first.Anything || first.Ranges.Any(static range =>
						range.From <= '\n' && '\n' <= range.To || range.From <= '\r' && '\r' <= range.To),
					false);
			}

			case Node.Sequence(var parts):
			{
				var reads = false;

				foreach (var part in parts)
				{
					var (partReads, partPasses) = BreakRead(part, path);

					if (partPasses || reads && Reads(part, path))
						return (true, true);

					reads |= partReads;
				}

				return (reads, false);
			}

			case Node.Choice(var alternatives):
			{
				var reads = false;

				foreach (var alternative in alternatives)
				{
					var (oneReads, onePasses) = BreakRead(alternative, path);

					if (onePasses)
						return (true, true);

					reads |= oneReads;
				}

				return (reads, false);
			}

			case Node.Repeat(var body, _, var max):
			{
				var (reads, passes) = BreakRead(body, path);

				return (reads, passes || reads && max is not (0 or 1) && Reads(body, path));
			}

			case Node.Call(var called, _):
			{
				if (!path.Add(called))
					return (true, true);

				var answer = _bodies.TryGetValue(called, out var body) ? BreakRead(body, path) : (false, false);

				path.Remove(called);

				return answer;
			}

			case Node.Atomic or Node.Capture or Node.Construct or Node.Marked or Node.Bind or Node.Counted or Node.Lookahead:
			{
				var reads  = false;
				var passes = false;

				foreach (var child in node.Children)
				{
					var (childReads, childPasses) = BreakRead(child, path);

					reads  |= childReads;
					passes |= childPasses;
				}

				return (reads, passes);
			}

			default:
				return (false, false);
		}
	}

	/// <summary>Whether a node can read a character at all.</summary>
	bool Reads(Node node, HashSet<RuleSymbol> path)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Reads(node, path));

		switch (node)
		{
			case Node.Literal(var text):
				return text.Length > 0;

			case Node.Element:
				return true;

			case Node.Lookahead or Node.Guard or Node.Empty or Node.Behind or Node.Glue or Node.Reading or Node.Condition:
				return false;

			case Node.Call(var called, _):
			{
				if (!path.Add(called))
					return true;

				var reads = !_bodies.TryGetValue(called, out var body) || Reads(body, path);

				path.Remove(called);

				return reads;
			}

			default:
				return node.Children.Any(child => Reads(child, path)) || !node.Children.Any();
		}
	}
}
