using System;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>How much of a line a construct can take.</summary>
enum LineExtent
{
	/// <summary>No path through it consumes a line terminator.</summary>
	None,

	/// <summary>It may consume one, and nothing follows. A line, terminator included.</summary>
	AtEnd,

	/// <summary>It may consume one and go on, so what it takes is not one line but many.</summary>
	Beyond,
}

/// <summary>
/// How much input a grammar can be made to hold, and therefore whether it can stream.
/// </summary>
/// <remarks>
/// <para>
/// docs/syntax.md §6.3 emits the streaming overloads only where the grammar provably works
/// with a reused buffer. Ordinary rule calls are transparent to backtracking, so naming
/// a subexpression does not shorten its retention. What must be held is determined by
/// the active streamed stage and its explicit recovery/continuation boundary.
/// </para>
/// <para>
/// A line-oriented reader gives that a unit, and the question becomes what a rule can take
/// measured in lines. Three answers are enough, and the difference that matters is not
/// whether a terminator is consumed but whether anything follows it: <c>None</c> is a
/// field, <c>AtEnd</c> is a whole record, and both fit a buffer of one line. Only
/// <c>Beyond</c> does not.
/// </para>
/// <para>
/// A grammar that names <c>eos</c> has the same three answers in segments: the joiner is its
/// one terminator, and a line ending is a character of a segment (<see cref="Extent"/>).
/// </para>
/// </remarks>
static class Retention
{
	/// <summary>
	/// What each rule can take, in lines.
	/// </summary>
	/// <remarks>
	/// A fixpoint, like nullability, and for the same reason: a rule's answer depends on
	/// the rules it calls, and recursion means the dependency is not a tree. Starting at
	/// the smallest answer and growing is what makes a cycle settle — a rule that reaches a
	/// terminator only through itself reaches one never.
	/// </remarks>
	public static Dictionary<RuleSymbol, LineExtent> ExtentOf(RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		var consuming = Consuming(graph);
		var extents   = new Dictionary<RuleSymbol, LineExtent>();

		foreach (var rule in graph.Rules)
			extents[rule] = LineExtent.None;

		for (var changed = true; changed; )
		{
			changed = false;

			foreach (var rule in graph.Rules)
			{
				var extent = Extent(graph.Bodies[rule], extents, consuming, graph);

				if (extent > extents[rule])
				{
					extents[rule] = extent;
					changed       = true;
				}
			}
		}

		return extents;
	}

	/// <summary>One part of a published rule, and what it costs to hold.</summary>
	/// <param name="Committed">
	/// A repetition marked <c>recover</c>: the window may move at each element, because
	/// the synchronization point is one the parse cannot return past (§8.2).
	/// </param>
	public sealed record Stage(Node Body, LineExtent Extent, bool Committed);

	/// <summary>
	/// How a published rule breaks into stages, and whether every one of them fits.
	/// </summary>
	/// <param name="Reason">Why it cannot stream, or null when it can.</param>
	public sealed record Plan(IReadOnlyList<Stage> Stages, string? Reason)
	{
		public bool CanStream => Reason is null;
	}

	/// <summary>
	/// Whether a published rule can be read from a window, and where the window moves.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The shape a streamable grammar has is a sequence of stages, each of which either
	/// fits the window or is a committed repetition of things that do. A feed is the
	/// ordinary case — a header, a run of records, a trailer — and what makes it streamable
	/// is not its length but that the run in the middle commits, so what came before it can
	/// be let go.
	/// </para>
	/// <para>
	/// Written as a decomposition rather than as "find the recovering repetition" because
	/// that generalizes: two committed runs in one rule are a perfectly ordinary feed, and
	/// a stage may itself be a rule with stages of its own. Neither is built — one
	/// <c>recover</c> per rule is still refused — but the shape does not have to change
	/// when they are.
	/// </para>
	/// </remarks>
	public static Plan PlanFor(RecognitionGraph graph, RuleSymbol rule)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		if (rule is null)
			throw new ArgumentNullException(nameof(rule));

		var extents   = ExtentOf(graph);
		var consuming = Consuming(graph);
		var parts     = graph.PartsOf(rule);
		var stages    = new List<Stage>(parts.Count);

		foreach (var part in parts)
		{
			var committed = part is Node.Repeat && graph.Recoveries.ContainsKey(part);

			// A committed run is measured by one element, not by the run: the window moves
			// between elements, so the run's own length is what streaming is *for*.
			var measured = committed && part is Node.Repeat(var element, _, _)
				? Stepped(part, Extent(element, extents, consuming, graph), graph)
				: Extent(part, extents, consuming, graph);

			stages.Add(new Stage(part, measured, committed));
		}

		foreach (var stage in stages)
			if (stage.Extent == LineExtent.Beyond)
				return new Plan(
					stages,
					$"'{rule.Name}' has no streaming overload — {Describe(stage)} may take more " +
					$"than one {Unit(graph)}, so retention would grow with the input.");

		// Every stage fits, and still nothing may be let go unless one of them says so.
		foreach (var stage in stages)
			if (stage.Committed)
				return new Plan(stages, null);

		return new Plan(
			stages,
			$"'{rule.Name}' has no streaming overload — every part of it fits a line, but " +
			"none of them commits, so the window could never move. Mark the repetition that " +
			"reads the body of the input with 'recover' (docs/syntax.md §8.2).");
	}

	/// <summary>
	/// A publication that would have got a reader overload if the grammar let it.
	/// </summary>
	public const string NotStreamable = "GRAM5001";

	/// <summary>
	/// Why nothing in this grammar may be read through a window, or null.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A C# recognizer is handed a span and told nothing about where it came from, so it
	/// cannot tell the end of a window from the end of the input — and cannot say which it
	/// hit, the way a literal does. Over a window it would read a record cut in half as a
	/// record that ended, which is the one failure streaming must not have.
	/// </para>
	/// <para>
	/// Said of the grammar rather than of the rule, because a recognizer anywhere in it is
	/// reachable from anything published.
	/// </para>
	/// </remarks>
	public static string? Reads(RecognitionGraph graph, RuleSymbol root)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		if (root is null)
			throw new ArgumentNullException(nameof(root));

		// A span says where, and where is into the text it was measured against. A streamed
		// parse holds a window that moves, so an offset handed out of one is a reference to
		// something that will not be there — and it would look like an offset either way,
		// which is the failure this refuses rather than risks.
		foreach (var owner in Reachable(graph, root))
			if (graph.Types.TryGetValue(owner, out var type) && graph.Language.Classify(type, out _) == KnownType.SourceSpan)
				return $"'{owner.Name}' has a 'SourceSpan' for its value (docs/syntax.md §4.1), " +
					"which says where in the input it matched. A streamed parse reads through a " +
					"window that moves on, so the place a span points at is gone by the time " +
					"anyone could look at it.";

		// The same fact reached by another road. A rule need not have a span for its value to
		// hand one out: a construction can ask for `parserSpan` and put it inside a type of
		// its own, and what comes out is still an offset into a window that will have moved.
		foreach (var owner in Reachable(graph, root))
			foreach (var node in NodeWalk.Reading(graph.Bodies[owner], graph))
				if (node is Node.Construct { How: Construction.Expression { Text: var built } } &&
					built.Contains("parserSpan"))
				{
					return $"'{owner.Name}' builds its value with 'parserSpan' (docs/syntax.md §8.2), " +
						"which says where in the input it matched. A streamed parse reads through a " +
						"window that moves on, so the place a span points at is gone by the time " +
						"anyone could look at it.";
				}

		if (WholeInput(graph, root) is { } wanted)
			return wanted;

		foreach (var owner in Reachable(graph, root))
			foreach (var node in NodeWalk.Reading(graph.Bodies[owner], graph))
				if (node is Node.External(var method))
					return $"'{owner.Name}' reads through '@{method}', {graph.Language.Wording.RecognizerOverHeldText} " +
						"(docs/syntax.md §7.1). It is handed whatever is held and cannot be told that " +
						"more is coming, so it would read the edge of the window as the end of the " +
						"input.";

		return null;
	}

	/// <summary>
	/// The rules a publication can reach, and only those.
	/// </summary>
	/// <remarks>
	/// What stops a stream is what the stream would run into. A grammar may hold a rule that
	/// reads through C# or hands back a span and never publish it anywhere a window is used —
	/// and asking about every rule in the file refused such a grammar for something it does
	/// not do.
	/// </remarks>
	static IEnumerable<RuleSymbol> Reachable(RecognitionGraph graph, RuleSymbol root)
	{
		var seen    = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		pending.Push(root);

		while (pending.Count > 0)
		{
			var rule = pending.Pop();

			if (!seen.Add(rule) || !graph.Bodies.TryGetValue(rule, out var body))
				continue;

			yield return rule;

			foreach (var node in NodeWalk.Reading(body, graph))
				if (node is Node.Call(var called, _))
					pending.Push(called);
		}
	}

	/// <summary>
	/// Whether this rule is asking to be streamed at all.
	/// </summary>
	/// <remarks>
	/// Most grammars are not feeds and want nothing to do with a reader, and telling every
	/// one of them what it did not get would be noise on every build. A result that comes
	/// in parts is what says the author had a stream in mind — it is the only shape that
	/// can be handed over one element at a time, so declaring it is asking for the
	/// possibility. <c>recover</c> alone is not: plenty of grammars recover over a string
	/// and never want a reader.
	/// </remarks>
	static bool Streamable(RecognitionGraph graph, RuleSymbol rule)
	{
		return graph.Types.TryGetValue(rule, out var type) && graph.Language.IsSequence(type);
	}

	/// <summary>
	/// Why a rule that asks for the whole input cannot be read from a reader, or null.
	/// </summary>
	/// <remarks>
	/// The plainest of these refusals: <c>parserInput</c> is the input, and a stream is what
	/// having no input to hand over is called. A window holds the part being read, and the
	/// part it holds is not what a construction asking for this means. Refused rather than
	/// handed the window's own text, which would be one name meaning two different things
	/// and the wrong one silently.
	/// </remarks>
	static string? WholeInput(RecognitionGraph graph, RuleSymbol root)
	{
		foreach (var owner in Reachable(graph, root))
			foreach (var node in NodeWalk.Reading(graph.Bodies[owner], graph))
				if (node is Node.Construct { How: Construction.Expression { Text: var built } } &&
					NamesInput(graph, built) ||
					node is Node.Repeat && graph.Recoveries.TryGetValue(node, out var recovery) &&
					recovery.Factory is { } rejected && NamesInput(graph, rejected))
				{
					return $"'{owner.Name}' builds its value with 'parserInput' (docs/syntax.md §8.2), " +
						"which is the whole of what was read. A streamed parse reads through a window " +
						"that holds one part at a time, so there is no whole input for it to be handed.";
				}

		return null;
	}

	/// <summary>
	/// Whether the C# names <c>parserInput</c>: what the scanner found free in it where the graph has
	/// its answer, and the spelling where it has none.
	/// </summary>
	static bool NamesInput(RecognitionGraph graph, string text)
	{
		return graph.FreeNames.TryGetValue(text, out var free)
			? free.Contains("parserInput")
			: graph.Language.Spells(text, "parserInput", NameSearch.Substring);
	}

	/// <summary>
	/// Why a <c>parse</c> cannot be read from a reader, or null when it can.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Three things have to hold, and the second is the one worth explaining. A streamed
	/// parse hands each element over as it is read, and handing it over is a commitment:
	/// the caller has it, and no later failure can take it back. Over a string the parse
	/// may still change its mind, because a repetition that took too much gives it back.
	/// </para>
	/// <para>
	/// <c>recover</c> is what removes the difference, and by construction rather than by
	/// promise: §8.2 makes a marked repetition possessive, so an element it took was
	/// either read or explicitly rejected and there is no shorter reading to come back
	/// for. That is the same property, said about the repetition instead of about the
	/// stream.
	/// </para>
	/// <para>
	/// <b>It is a conservative test, not the real one.</b> What actually has to hold is
	/// that no element handed over would ever have been given back — which for an
	/// unambiguous grammar is true whether or not anything is marked. A grammar where the
	/// question even arises, one whose trailer also reads as a record, is ambiguous and
	/// wants a diagnostic of its own rather than a stricter rule here. Until there is one,
	/// the mark is the thing this can check.
	/// </para>
	/// </remarks>
	/// <summary>Whether this part is a repetition the driver could hand elements over from.</summary>
	/// <remarks>
	/// The seamed turn of a spaced collection yields too: the driver reads the seam and
	/// the element in turn, the same two reads the in-memory engine makes.
	/// </remarks>
	static bool Yields(Node part, RuleSymbol? seam)
	{
		// What never runs is no repetition to hand elements over from, and a built-in, `any{2}`, is no rule with a value of
		// its own.
		if (part is
			Node.Repeat(Node.Capture(_, Node.Call), _, not 0) or
			Node.Repeat(Node.Call { Rule.IsBuiltIn: false }, _, not 0))
			return true;

		return seam is not null &&
			part is Node.Repeat(
				Node.Sequence([Node.Call(var lead, _), Node.Capture(_, Node.Call)]), _, _) &&
			ReferenceEquals(lead, seam);
	}

	/// <summary>Whether a part is one whose values a streamed parse hands over: a call, or a repetition of one.</summary>
	static bool Handed(Node part, RuleSymbol? seam)
	{
		if (part is
			Node.Capture(_, Node.Call) or
			Node.Repeat(Node.Capture(_, Node.Call), _, _))
			return true;

		return seam is not null &&
			part is Node.Repeat(
				Node.Sequence([Node.Call(var lead, _), Node.Capture(_, Node.Call)]), _, _) &&
			ReferenceEquals(lead, seam);
	}

	/// <summary>
	/// Whether a part may end in two places because of a choice one of whose literals begins
	/// another, where what follows the shorter can go on as the longer does.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Over a string such a choice is tried again with the longer literal when what follows
	/// fails; a stream that read the part and went on cannot: <c>("a" | "ab") &amp; "b"</c> over
	/// <c>abb</c> takes the <c>a</c> and is refused where the string reads <c>ab</c>. Found
	/// wherever it stands in the part — in a rule it calls, in a turn, before what the part reads
	/// next — and only where what follows the shorter literal can begin with the character the
	/// longer one reads next: <c>eol</c>'s <c>"\r\n" | "\r"</c> ends once before a line that
	/// cannot begin with a line feed.
	/// </para>
	/// <para>
	/// This is that shape and not every way a part can end twice: <see cref="Determinism.Of"/>
	/// clears what it can prove has one match, and other ambiguities — a run the next operand
	/// can also read, absorbed again further on — are left to the analysis above as before.
	/// </para>
	/// </remarks>
	static bool EndsTwice(
		Node node, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol? seam, Ends entered)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => EndsTwice(node, following, graph, seam, entered));

		if (Determinism.Of(node, following, graph, seam))
			return false;

		switch (node)
		{
			case Node.Capture(_, var body):
				return EndsTwice(body, following, graph, seam, entered);

			case Node.Construct(var body, _):
				return EndsTwice(body, following, graph, seam, entered);

			case Node.Marked(var body, _):
				return EndsTwice(body, following, graph, seam, entered);

			case Node.Call(var rule, _) when graph.Bodies.TryGetValue(rule, out var called) && entered.Exact:
			{
				// Prototype: reachability over (rule, continuation), one memory for the walk. A question met
				// again is either open on the path (the same question: a cycle adds nothing) or answered no
				// (a yes ends the walk), so no is right both ways and nothing depends on the path.
				if (entered.Answered(rule, following))
					return false;

				entered.No(rule, following);
				entered.Walked++;

				return EndsTwice(called, following, graph, seam, entered);
			}

			case Node.Call(var rule, _) when graph.Bodies.TryGetValue(rule, out var called):
			{
				if (entered.Path.TryGetValue(rule, out var open))
				{
					entered.Lowest = Math.Min(entered.Lowest, open);

					return false;
				}

				if (entered.Remembers && entered.Answered(rule, following))
					return false;

				var depth = entered.Path.Count;
				var above = entered.Lowest;

				entered.Path[rule] = depth;
				entered.Lowest     = int.MaxValue;
				entered.Walked++;

				var twice = EndsTwice(called, following, graph, seam, entered);

				entered.Path.Remove(rule);

				if (!twice && entered.Lowest >= depth)
					entered.No(rule, following);

				entered.Lowest = Math.Min(above, entered.Lowest);

				return twice;
			}

			case Node.Sequence(var nodes):
				for (var at = 0; at < nodes.Count; at++)
				{
					var rest = at + 1 == nodes.Count
						? following
						: FollowSets.Precedes(
							at + 2 == nodes.Count ? nodes[at + 1] : new Node.Sequence([.. nodes.Skip(at + 1)]),
							following, graph, seam);

					if (EndsTwice(nodes[at], rest, graph, seam, entered))
						return true;
				}

				return false;

			// A turn is followed by another turn or by what follows the repetition. Where the
			// repetition itself stops is not this question: first sets overlap there wherever
			// a character after them decides, as on the spaces before `;` or `,`.
			case Node.Repeat(var body, _, _):
				return EndsTwice(
					body,
					following.Or(new FollowSets.Continuation(FirstSets.Of(body, graph), FirstSets.Of(body, graph))),
					graph, seam, entered);

			case Node.Choice(var options) { Selection: null }:
				foreach (var option in options)
					if (EndsTwice(option, following, graph, seam, entered))
						return true;

				// In the order they are tried. A shorter literal first is taken where the longer
				// stands, and the string goes back for the longer whenever what follows fails. A
				// longer one first is given up for the shorter only where what follows can begin
				// with the character the longer read next.
				for (var first = 0; first < options.Count; first++)
					for (var then = first + 1; then < options.Count; then++)
					{
						// An alternative whose text this cannot say may begin the other wherever the
						// two can begin alike, unless the literals they open with part ways first.
						if (Text(options[first]) is not { } earlier || Text(options[then]) is not { } later)
						{
							if (!Diverge(Lead(options[first]), Lead(options[then])) &&
								FirstSets.Of(options[first], graph).Overlaps(FirstSets.Of(options[then], graph)))
								return true;

							continue;
						}

						if (later.Count > earlier.Count && Begins(later, earlier))
							return true;

						if (earlier.Count > later.Count && Begins(earlier, later) &&
							earlier[later.Count].Overlaps(following.Plain))
							return true;
					}

				return false;

			default:
				return false;
		}
	}

	/// <summary>
	/// The same, for a test: from nothing kept, or with nothing kept at all where
	/// <paramref name="remembers"/> is false, as the walk once was; and how many rules' bodies the
	/// walk read.
	/// </summary>
	/// <summary>Prototype switch: the exact walk, for a census and a differential.</summary>
	internal static readonly System.Threading.AsyncLocal<bool> ExactWalk = new();

	/// <summary>Prototype: the most continuations one rule was asked under in the last exact walk on this flow.</summary>
	internal static readonly System.Threading.AsyncLocal<int> LastWidest = new();

	internal static bool EndsTwice(
		Node node, FollowSets.Continuation following, RecognitionGraph graph, RuleSymbol? seam, bool remembers,
		out int walked, bool exact = false)
	{
		var ends  = new Ends { Remembers = remembers, Exact = exact };
		var twice = EndsTwice(node, following, graph, seam, ends);

		walked = ends.Walked;
		LastWidest.Value = ends.Widest;

		return twice;
	}

	/// <summary>
	/// The rules a walk of <see cref="EndsTwice(Node, FollowSets.Continuation, RecognitionGraph, RuleSymbol?, Ends)"/>
	/// is inside, and the questions about a rule it has found answered no wherever they are asked.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The walk is a disjunction: a yes anywhere is its yes, and a rule met again on the path down,
	/// under any continuation, answers no. So the path changes an answer only where the walk below
	/// a rule meets a rule open above it: that no stands for a walk not taken, and taken from
	/// another place it might have answered yes. A walk below a rule that met no rule open above
	/// it read the same whatever the path above was, and on any other path it meets those rules
	/// again or stops sooner, and stopping only turns a yes into a no, never a no into a yes. So a
	/// no it answered is the answer wherever the same question is asked, and it is kept
	/// (<see cref="Lowest"/> says which: the shallowest rule open above that the walk below met).
	/// A yes is never kept: it ends the walk.
	/// </para>
	/// <para>
	/// The question is the rule and the plain and after-seam halves of what follows it. Nothing
	/// else of the continuation is read: the proof of one reading reads those two, what precedes a
	/// part makes its halves from those of what follows it, a choice reads the plain half, and a
	/// repetition's turn joins halves to halves.
	/// </para>
	/// <para>
	/// With only the path for its memory, a rule called from two places was walked again from each:
	/// rules each calling the next in two alternatives (<c>R0 = 'a' &amp; R1 | 'b' &amp; R1</c> and so on
	/// down, over a run that has more than one reading) were walked twice the depth's power times
	/// for every streamed part that reached them.
	/// </para>
	/// </remarks>
	sealed class Ends
	{
		/// <summary>The rules the walk is inside, each with how deep on the path it was entered.</summary>
		public readonly Dictionary<RuleSymbol, int> Path = [];

		/// <summary>The shallowest depth of a rule open above that the walk met since this was last reset.</summary>
		public int Lowest = int.MaxValue;

		/// <summary>Whether answers are kept; a test turns it off.</summary>
		public bool Remembers = true;

		/// <summary>Prototype: the walk over (rule, continuation) with one memory, nothing kept by path.</summary>
		public bool Exact = ExactWalk.Value;

		/// <summary>The most continuations one rule was asked under, for a census to read.</summary>
		public int Widest;

		/// <summary>How many rules' bodies the walk read, for a test to count its work by.</summary>
		public int Walked;

		readonly Dictionary<RuleSymbol, List<FollowSets.Continuation>> _no = [];

		/// <summary>Whether this question about the rule is known to be answered no.</summary>
		public bool Answered(RuleSymbol rule, FollowSets.Continuation following)
		{
			if (!_no.TryGetValue(rule, out var known))
				return false;

			foreach (var one in known)
				if (FirstSets.Same(one.Plain, following.Plain) && FirstSets.Same(one.AfterSeam, following.AfterSeam))
					return true;

			return false;
		}

		/// <summary>Keeps a no that met nothing open above it.</summary>
		public void No(RuleSymbol rule, FollowSets.Continuation following)
		{
			if (!_no.TryGetValue(rule, out var known))
				_no[rule] = known = [];

			known.Add(following);
			Widest = Math.Max(Widest, known.Count);
		}
	}

	/// <summary>Whether every reading of a node ends with <c>eol</c>.</summary>
	static bool EndsWithEol(Node node, RecognitionGraph graph, int depth)
	{
		if (depth > 16)
			return false;

		return node switch
		{
			Node.Choice { Selection: null } choice when IsEol(choice) => true,
			Node.Choice(var options) { Selection: null } => options.All(option => EndsWithEol(option, graph, depth + 1)),
			Node.Sequence(var nodes) => nodes.Count > 0 && EndsWithEol(nodes[nodes.Count - 1], graph, depth + 1),
			Node.Capture(_, var body) => EndsWithEol(body, graph, depth + 1),
			Node.Construct(var body, _) => EndsWithEol(body, graph, depth + 1),
			Node.Marked(var body, _) => EndsWithEol(body, graph, depth + 1),
			Node.Call(var rule, { Count: 0 }) => graph.Bodies.TryGetValue(rule, out var called) && EndsWithEol(called, graph, depth + 1),
			_ => false,
		};
	}

	/// <summary>
	/// What a literal alternative reads, a set of characters per position: each character of a
	/// literal, with its case partners where it ignores case (<see cref="CaseFold"/>, as the reader
	/// matches it), a class of plain ranges as one position, and an empty alternative as none —
	/// which is what factoring leaves of <c>"a" | "ab"</c> after the <c>a</c>.
	/// </summary>
	static IReadOnlyList<FirstSets.First>? Text(Node option)
	{
		// An alternative with its own `=>`, or captured, reads what is inside.
		for (var inside = Inside(option); inside is not null; inside = Inside(option))
			option = inside;

		switch (option)
		{
			case Node.Literal literal:
			{
				var positions = new List<FirstSets.First>(literal.Text.Length);

				foreach (var c in literal.Text)
					positions.Add(FirstSets.First.Chars(literal.IgnoreCase ? CaseFold.Ranges(c) : [new CharRange(c, c)]));

				return positions;
			}

			case Node.Element(false, var ranges, { Count: 0 }, { Count: 0 }) when ranges.Count > 0:
				return [FirstSets.First.Chars(ranges)];

			case Node.Empty:
				return [];

			default:
				return null;
		}
	}

	/// <summary>The characters an alternative opens with, a set per position, as far as its leading literals go.</summary>
	static List<FirstSets.First> Lead(Node option)
	{
		for (var inside = Inside(option); inside is not null; inside = Inside(option))
			option = inside;

		var lead = new List<FirstSets.First>();

		foreach (var node in option is Node.Sequence(var nodes) ? nodes : [option])
		{
			if (Text(node) is not { } text)
				break;

			lead.AddRange(text);
		}

		return lead;
	}

	/// <summary>Whether two leads cannot both match the same input: some position neither shares.</summary>
	static bool Diverge(IReadOnlyList<FirstSets.First> one, IReadOnlyList<FirstSets.First> other)
	{
		for (var at = 0; at < one.Count && at < other.Count; at++)
			if (!one[at].Overlaps(other[at]))
				return true;

		return false;
	}

	static Node? Inside(Node option)
	{
		return option switch
		{
			Node.Construct(var built, _) => built,
			Node.Capture(_, var held) => held,
			Node.Sequence([var only]) => only,
			_ => null,
		};
	}

	/// <summary>Whether some input read by <paramref name="shorter"/> also begins one read by <paramref name="longer"/>.</summary>
	static bool Begins(IReadOnlyList<FirstSets.First> longer, IReadOnlyList<FirstSets.First> shorter)
	{
		for (var at = 0; at < shorter.Count; at++)
			if (!shorter[at].Overlaps(longer[at]))
				return false;

		return true;
	}

	/// <summary>
	/// The parts with one repetition's most taken off, for the question of where it ends.
	/// </summary>
	/// <remarks>
	/// A most does not settle it: <c>A? &amp; A+</c> over <c>a</c> reads the <c>a</c> into the
	/// second only once the first has given it back, which a stream that handed it over cannot do.
	/// So a bounded repetition is asked the same question as one without a bound. An exact count
	/// is not bounded in that sense: it has no turn to give back, and is left as it is.
	/// </remarks>
	static IReadOnlyList<Node> Unbounded(IReadOnlyList<Node> parts, int at)
	{
		if (parts[at] is not Node.Repeat(var body, var min, { } max) || max == min)
			return parts;

		var asked = parts.ToList();

		asked[at] = new Node.Repeat(body, min, null);

		return asked;
	}

	/// <summary>
	/// Whether a rule's <c>=&gt;</c> is its one capture handed back as it stands, and that capture
	/// the elements of a repetition: <c>ranges: Range* =&gt; @(ranges)</c>, or the turn of a spaced
	/// collection that captures them.
	/// </summary>
	static bool HandsBack(ITargetLanguage language, Construction how, IReadOnlyList<Node> parts, RuleSymbol? seam)
	{
		if (how is not Construction.Expression(var text, _) || language.SoleName(text, SoleNameRule.EveryBracket) is not { } name)
			return false;

		var captured = parts
			.SelectMany(static part => NodeWalk.Descendants(part))
			.OfType<Node.Capture>()
			.Select(static capture => capture.Name)
			.Distinct(StringComparer.Ordinal)
			.ToList();

		return captured.Count == 1 && captured[0] == name &&
			parts.Any(part => Handed(part, seam) && part is Node.Repeat(var turn, _, _) &&
				(turn is Node.Sequence([_, var element]) ? element : turn) is Node.Capture(var repeated, _) &&
				repeated == name);
	}

	/// <summary>The seamed turn with the seam taken off — the element the window holds.</summary>
	/// <remarks>
	/// The seam is not part of what has to be held: the driver skips it before the
	/// element, moving the window as it goes, so only the element bounds retention.
	/// </remarks>
	static Node PastSeam(Node element, RuleSymbol? seam)
	{
		return seam is not null &&
		element is Node.Sequence([Node.Call(var lead, _), var inner]) &&
		ReferenceEquals(lead, seam)
			? inner
			: element;
	}

	/// <summary>
	/// The repetitions under a node that were marked <c>recover</c>, but for one inside another's
	/// element: that one recovers inside the element it stands in, which the outer one is
	/// already stepping over or handing back whole, so it is the outer one's and not one more
	/// for the driver to run (docs/syntax.md §8.2).
	/// </summary>
	static List<Node> Marked(Node node, RecognitionGraph graph)
	{
		var marked = new List<Node>();

		Walk(node);

		return marked;

		void Walk(Node at)
		{
			if (graph.Recoveries.ContainsKey(at))
			{
				marked.Add(at);

				return;
			}

			foreach (var child in at.Children)
				Walk(child);
		}
	}

	/// <summary>
	/// Whether a publication can be read a window at a time.
	/// </summary>
	/// <remarks>
	/// Not over kinds. A window is a stretch of characters, and a machine over tokens is
	/// handed the tokens a lexer already found — there is no window to grow and nothing to
	/// grow it from. Refused here rather than emitted and left not to compile, which is
	/// where it was found: three call sites in the streamed forms handed the recognizer
	/// characters where it now wants the text the tokens came from.
	/// <para>
	/// Nor where a reading reaches a binding (<c>$q: X</c>): a reference compares text bound
	/// earlier, and a window may have let it go. Left out rather than refused, because this form
	/// is offered beside every <c>find</c> unasked, and the string form reads the same grammar.
	/// </para>
	/// <para>
	/// Nor for a target without jumps: a window is read by the jump machine and by nothing else, so
	/// the form is not offered there, and the reader is asked about the publication instead.
	/// </para>
	/// </remarks>
	public static bool Streams(RecognitionGraph graph, Publication publication, bool overKinds = false)
	{
		return !overKinds && graph.Language.Can.UnstructuredJumps &&
		publication.Kind != PublishKind.Yield && !graph.ReachesBoundText(publication.Rule) &&
		(publication.Kind != PublishKind.Parse || publication.ResultType is null) &&
		(publication.Kind == PublishKind.Find
			? Reads(graph, publication.Rule) is null &&
				ExtentOf(graph).TryGetValue(publication.Rule, out var extent) &&
				extent != LineExtent.Beyond
			: StreamedParse(graph, publication.Rule) is null);
	}

	public static string? StreamedParse(RecognitionGraph graph, RuleSymbol rule)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		if (rule is null)
			throw new ArgumentNullException(nameof(rule));

		if (!graph.Types.TryGetValue(rule, out var type) || !graph.Language.IsSequence(type))
			return $"'{rule.Name}' does not build a sequence, and a stream can only hand over " +
				"what comes in parts. Declare its result as ': @T[]' (docs/syntax.md §4.1 case 2).";

		var body = graph.Bodies[rule];

		if (body is Node.Construct(var built, _))
			body = built;

		// A rule may mark more than one repetition `recover` (§8.2), and a whole parse
		// runs every one of them. A stream does not: the driver steps over a bad element
		// as it hands the good ones back, and it is reading one repetition at a time, so
		// the second `recover` would be one that quietly does not happen.
		var marked = Marked(body, graph);

		if (marked.Count > 1)
			return $"'{rule.Name}' marks more than one repetition with 'recover', and a stream " +
				"steps over a bad element one repetition at a time. Give the other its own rule.";

		if (body is Node.Choice)
			return $"'{rule.Name}' is a choice of alternatives, and which one is being read is " +
				"not settled until it has been. A streamed parse reads its parts in order.";

		if (Reads(graph, rule) is { } reader)
			return reader;

		var parts = graph.PartsOf(rule);
		var seam  = graph.Trivia.TryGetValue(rule, out var seamNode) &&
			seamNode is Node.Call(var seamRule, _)
				? seamRule
				: null;

		// What the driver hands over is the elements of a repetition of a rule, because a
		// rule is what has a recognizer of its own to call one element at a time. A
		// repetition of something else — a choice, a group — is read whole by one machine,
		// and there is nothing to yield between iterations. Said here rather than left to
		// the emitter, which would otherwise write an iterator with no `yield` in it and
		// leave the consumer's compiler to complain about a file they did not write.
		if (!parts.Any(part => Yields(part, seam)))
			return $"'{rule.Name}' has no repetition of a rule to hand over, so a streamed parse " +
				"would have nothing to give the caller between reads. Give the repeated part its " +
				"own rule (docs/syntax.md §6.3).";

		// A call of a rule of the collection's own type gives its elements in place (§4.1), and the driver hands over the
		// value of each call as one element.
		if (parts.SelectMany(static part => NodeWalk.Descendants(part)).OfType<Node.Call>().FirstOrDefault(call =>
			graph.Types.TryGetValue(call.Rule, out var held) && graph.Types.TryGetValue(rule, out var own) && held == own) is { } spread)
			return $"'{rule.Name}' calls '{spread.Rule.Name}', whose value is of its own type and gives its elements in place, " +
				"and a streamed parse hands over the value of each call it reads as one element. Read it over a string.";

		// An array hands over what it collects, and a name it writes beside them is no element (§4.1): the driver would hand
		// it over as one.
		if (graph.Bodies[rule] is Node.Construct(_, Construction.Sequence { Taken: { } taken }) &&
			parts.SelectMany(static part => NodeWalk.Descendants(part)).OfType<Node.Capture>().FirstOrDefault(capture => !taken.Contains(capture.Name)) is { } named)
			return $"'{rule.Name}' names '{named.Name}' beside what it collects, and a streamed parse hands over the value of " +
				"each call it reads as one element. Read it over a string.";

		// The driver steps over a bad element of the repetition it hands back, and of no other:
		// one marked inside a part it reads whole would recover there against the end of the
		// part rather than against what follows it, and hand back nothing it collected.
		if (marked.Count == 1 && !parts.Any(part => ReferenceEquals(part, marked[0]) && Yields(part, seam)))
			return $"'{rule.Name}' marks a repetition with 'recover' that is not a repetition of a rule, and " +
				"a stream steps over a bad element only in the repetition it hands back. Give the " +
				"repeated part its own rule (docs/syntax.md §6.3).";

		for (var i = 0; i < parts.Count; i++)
		{
			// Marked, so possessive: an element it took was either read or explicitly
			// rejected, and there is no shorter reading to come back for (§8.2).
			if (graph.Recoveries.ContainsKey(parts[i]))
				continue;

			if (!FirstSets.Undecided(Unbounded(parts, i), i, graph, seam))
				continue;

			return $"in '{rule.Name}', the repetition '{parts[i]}' can begin with the same input as " +
				"what follows it, so where it ends is settled by backtracking. A streamed parse " +
				"hands each element to the caller as it reads it and cannot take one back. Make the " +
				"two tellable apart, or mark the repetition 'recover', which commits it " +
				"(docs/syntax.md §8.2).";
		}

		// The elements are handed over as they are read, so nothing is left to build from
		// them afterwards: a `=>` on the rule would be skipped, and its value never seen. One
		// that hands back the repetition it captured, as it stands, is what the stream does.
		if (graph.Bodies[rule] is Node.Construct(_, var how) && how is not Construction.Sequence &&
			!HandsBack(graph.Language, how, parts, seam))
			return $"'{rule.Name}' builds its value with '=>', and a streamed parse hands each element " +
				"to the caller as it reads it, with nothing left to build from. Let the rule collect " +
				"its sequence itself (docs/syntax.md §4.1 case 2), or read it over a string.";

		// What a stage hands over is the value of the rule it calls. A part that is not one
		// is read whole by a recognizer of its own and hands over nothing, so a value collected
		// inside it — a call in a group, `('[' & Word & ']')*` — would be missing from what the
		// stream gives back, where the string form has it.
		foreach (var part in parts)
			if (!Handed(part, seam) && NodeWalk.Descendants(part).Any(static node => node is Node.Capture))
				return $"in '{rule.Name}', '{part}' collects values without being a call of a rule, " +
					"and a streamed parse hands over the values of the rules it calls, one at a time. " +
					"Give the part its own rule (docs/syntax.md §6.3).";

		// A guard among the parts that reads the rule as it stands is told, over a string, the rule
		// from where it began, past the trivia before it. A stream reads such a part on its own, from
		// where the part begins, and the guard would be told another extent: `Row* & when
		// @(parserSpan.Start == 0)` holds over a string and is refused through a window.
		foreach (var part in parts)
			if (!Handed(part, seam) && NodeWalk.Descendants(part).Any(static node =>
				node is Node.Guard { Text: var condition } &&
				(condition.Contains("parserSpan") || condition.Contains("parserText"))))
			{
				return $"in '{rule.Name}', '{part}' is a guard that reads the rule's extent, which over a string " +
					"runs from where the rule began, and a streamed parse reads the part on its own. Give the " +
					"guard to a rule it calls, or read it over a string (docs/syntax.md §6.3).";
			}

		// Each part is read once and what follows it begins where it ended. Over a string a
		// part that can end in two places is given back a turn when what follows fails, which
		// a stream that went on past it cannot do: `("a" | "ab") & "b"` over `abb` reads the
		// `a`, then `b`, and is refused where the string tries `ab`. So every part, but the
		// marked one, which commits, must not be able to end in two places that way.
		var woven = FollowSets.SeamOf(rule, graph);
		var lines = ExtentOf(graph);
		var reads = Consuming(graph);
		var ends  = new Ends();

		for (var i = 0; i < parts.Count; i++)
		{
			if (graph.Recoveries.ContainsKey(parts[i]))
				continue;

			var rest = new List<Node>(parts.Skip(i + 1));

			if (graph.Trivia.TryGetValue(rule, out var trailing))
				rest.Add(trailing);

			var following = FollowSets.Precedes(
				rest.Count switch { 0 => new Node.Empty(), 1 => rest[0], _ => new Node.Sequence(rest) },
				FollowSets.Continuation.End, graph, woven);

			// A line, ended by its terminator and taking none before it, ends where its line
			// does, however it read up to there; only the terminator itself can end two ways,
			// a carriage return taken alone where a line feed may follow. A repetition of lines
			// is a line at a time, each followed by the next or by what follows the run, and
			// where the run stops the first sets above have settled. Over segments a part is
			// ended by the joiner, which is one character and ends in one place: the general
			// question below is the one asked there.
			var line  = parts[i] is Node.Repeat(var turn, _, _) ? turn : parts[i];
			var after = ReferenceEquals(line, parts[i])
				? following
				: following.Or(new FollowSets.Continuation(FirstSets.Of(line, graph), FirstSets.Of(line, graph)));

			if (!graph.Segmented && Extent(line, lines, reads) == LineExtent.AtEnd && EndsWithEol(line, graph, 0)
				? FirstSets.First.Chars([new CharRange('\n', '\n')]).Overlaps(after.Plain)
				: EndsTwice(parts[i], following, graph, woven, ends))
				return $"in '{rule.Name}', '{parts[i]}' can end in more than one place: a choice in it has a " +
					"literal that begins another, and what follows the shorter can go on as the longer does, " +
					"which a string settles by trying the other. A streamed parse reads each part once and " +
					"cannot go back into it. Make the choice end in one place (docs/syntax.md §6.3).";
		}

		// The trivia read before the stages, at the seams between them and after them is read
		// once, and it takes all it can: over a string it gives back what the part after it
		// needed, as `trivia = 'a'*` before `A+` does with `a`. So it may not begin what it stands
		// before, nor what the last part reads.
		if (graph.Trivia.TryGetValue(rule, out var around) && Overlapped(around) is { } overlapped)
			return $"in '{rule.Name}', the trivia can read what '{overlapped}' begins with or ends with, and " +
				"over a string it gives that back where the part needs it. A streamed parse reads the trivia " +
				"once. Make the two tellable apart (docs/syntax.md §6.3).";

		var extents   = ExtentOf(graph);
		var consuming = Consuming(graph);

		// Measured a part at a time, and a repetition by one of its turns: the window moves
		// between them, so the run's own length is what streaming is *for*. What has to fit
		// is the largest thing the parse is ever in the middle of. The driver reads every
		// repetition a turn at a time but one: marked, and not a repetition it hands over,
		// it recovers inside the part as over a string, and the window holds the whole run.
		foreach (var part in parts)
		{
			var turned = part is Node.Repeat && (Handed(part, seam) || !graph.Recoveries.ContainsKey(part));
			// The seam is the driver's to skip only before an element it hands over; a turn read
			// by a machine of its own holds its seam too.
			var measured = turned && part is Node.Repeat(var element, _, _)
				? Extent(Handed(part, seam) ? PastSeam(element, seam) : element, extents, consuming, graph)
				: Extent(part, extents, consuming, graph);

			if (part is Node.Repeat && !turned && measured == LineExtent.Beyond)
				return $"in '{rule.Name}', '{part}' recovers inside the part, read whole, because it does not " +
					$"hand over a value, and it may take more than one {Unit(graph)}, so what would have to be " +
					"held grows with the input. Give what it repeats a type, and the run is read and recovered " +
					"a record at a time (docs/syntax.md §6.3).";

			if (measured != LineExtent.Beyond && Stepped(part, measured, graph) == LineExtent.Beyond)
				return $"in '{rule.Name}', '{part}' steps over a bad element to '{graph.Recoveries[part].Sync}', " +
					"and that skip may take more than one segment, so what would have to be held grows with the " +
					"input. Only 'recover eos' steps to the end of the segment the element began in.";

			if (measured == LineExtent.Beyond)
				return $"in '{rule.Name}', '{part}' may take more than one {Unit(graph)}, so what would have " +
					"to be held grows with the input.";
		}

		return null;

		// The first part the trivia stands before or after that it can read into: from the start,
		// after every seam, inside every seamed turn, and the last part.
		Node? Overlapped(Node trivia)
		{
			var spaces = FirstSets.Of(trivia, graph);

			for (var at = -1; at < parts.Count; at++)
			{
				if (at >= 0 && !IsSeam(parts[at]))
				{
					// A seamed turn reads its seam before its element, and the seam of the turn
					// that fails stands before what follows the run.
					if (parts[at] is not Node.Repeat(var turn, _, _) || ReferenceEquals(PastSeam(turn, seam), turn))
						continue;

					if (spaces.Overlaps(FirstSets.Of(PastSeam(turn, seam), graph)))
						return parts[at];
				}

				for (var next = at + 1; next < parts.Count; next++)
				{
					if (IsSeam(parts[next]))
						continue;

					if (spaces.Overlaps(FirstSets.Of(Begun(parts[next]), graph)))
						return parts[next];

					if (!FirstSets.Nullable(parts[next], graph))
						break;
				}
			}

			for (var last = parts.Count - 1; last >= 0; last--)
				if (!IsSeam(parts[last]))
					return spaces.Overlaps(FirstSets.Of(Begun(parts[last]), graph)) ? parts[last] : null;

			return null;
		}

		bool IsSeam(Node part)
		{
			return seam is not null && part is Node.Call(var called, _) && ReferenceEquals(called, seam);
		}

		Node Begun(Node part)
		{
			return part is Node.Repeat(var turn, _, _) ? PastSeam(turn, seam) : part;
		}
	}

	/// <summary>
	/// What each publication did not get, and why.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Said rather than left to be discovered, because the alternative is what the author
	/// actually meets: a call that does not bind, `cannot convert from TextReader to
	/// string`, naming neither the rule responsible nor anything they could do about it.
	/// The overload is missing on purpose and the purpose is worth a sentence.
	/// </para>
	/// <para>
	/// Only where the grammar is the reason — both <c>find</c> and <c>parse</c> get a
	/// reader overload wherever the retention analysis can prove it safe; this reports
	/// the cases it cannot, one <see cref="GramDiagnostic"/> per publication that missed
	/// it, naming the rule and the reason rather than leaving the author to meet
	/// <c>cannot convert from TextReader to string</c> with nothing to explain it.
	/// </para>
	/// </remarks>
	public static IReadOnlyList<GramDiagnostic> Check(RecognitionGraph graph)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		var reported  = new List<GramDiagnostic>();
		var extents   = ExtentOf(graph);
		var consuming = Consuming(graph);

		foreach (var publication in graph.Publications)
		{
			// Over segments a `yield` has forms over a sequence and over a reader that look like a
			// stream and are not one: there is no streamed reading behind them yet, so each reads
			// the input whole and only hands the elements over lazily. Said, because nothing else
			// would tell the author until a large input was held in memory.
			if (publication.Kind == PublishKind.Yield && graph.Segmented)
			{
				reported.Add(new GramDiagnostic(
					NotStreamable,
					$"'{publication.MethodName}' reads its segments whole, then hands the elements over one at a " +
					"time, its forms over a sequence and over a reader alike: a 'yield' over segments has no " +
					"streamed reading. A plain 'parse' of the sequence rule, without 'yield', is the reading that " +
					"takes the segments as they are asked for, where the rule can stream. docs/syntax.md §6.3 says " +
					"which rules stream, and why.",
					publication.At.Position,
					publication.At.Length,
					GramSeverity.Info));

				continue;
			}

			if (publication.Kind == PublishKind.Yield) continue;
			string? why;

			if (publication.Kind == PublishKind.Find)
			{
				if (WholeInput(graph, publication.Rule) is { } asked)
				{
					why = asked;
				}
				else if (!extents.TryGetValue(publication.Rule, out var extent) ||
					extent != LineExtent.Beyond)
				{
					continue;
				}
				else
				{
					why =
						$"{Culprit(graph.Bodies[publication.Rule], extents, consuming, graph)} may take more " +
						$"than one {Unit(graph)}, so reading '{publication.Rule.Name}' from one would have to " +
						"hold the input rather than one occurrence.";
				}
			}
			else if (Streamable(graph, publication.Rule) &&
				StreamedParse(graph, publication.Rule) is { } refused)
			{
				why = refused;
			}
			else
			{
				continue;
			}

			// Over segments every publication takes a reader and a sequence; what it misses is reading
			// them as they come.
			reported.Add(new GramDiagnostic(
				NotStreamable,
				graph.Segmented
					? $"'{publication.MethodName}' reads a sequence of segments whole rather than as they are " +
					  $"asked for, its forms over a sequence and over a reader alike: {why} " +
					  "docs/syntax.md §6.3 says which rules stream, and why."
					: $"'{publication.MethodName}' gets no overload taking a reader: {why} " +
					  "docs/syntax.md §6.3 says which rules get one, and why.",
				publication.At.Position,
				publication.At.Length,
				GramSeverity.Info));
		}

		return reported;
	}

	/// <summary>
	/// The smallest part of a rule that takes more than a line.
	/// </summary>
	/// <remarks>
	/// The innermost one, so that a message names <c>any*</c> rather than the whole body
	/// it is buried in. A node all of whose children fit is itself the answer, because
	/// then what does not fit is the composition and there is nothing smaller to point at.
	/// </remarks>
	static string Culprit(
		Node                                        node,
		IReadOnlyDictionary<RuleSymbol, LineExtent> rules,
		ICollection<RuleSymbol>                     consuming,
		RecognitionGraph                            graph)
	{
		foreach (var child in Children(node))
			if (Extent(child, rules, consuming, graph) == LineExtent.Beyond)
				return Culprit(child, rules, consuming, graph);

		return "'" + node + "'";
	}

	static IEnumerable<Node> Children(Node node)
	{
		return node switch
		{
			Node.Sequence (var parts)        => parts,
			Node.Choice   (var alternatives) => alternatives,
			Node.Repeat   (var body, _, _)   => [body],
			Node.Capture  (_, var captured)  => [captured],
			Node.Construct(var built, _)     => [built],
			Node.Atomic   (var body)         => [body],
			Node.Marked   (var body, _)      => [body],
			Node.Bind     (_, var bound, _)  => [bound],
			Node.Counted  (var body, _, _)   => [body],
			_                                => (IEnumerable<Node>)[]
		};
	}

	static string Describe(Stage stage)
	{
		return stage.Committed ? "an element of " + stage.Body : stage.Body.ToString();
	}

	/// <summary>
	/// Every rule that can take at least one input item.
	/// </summary>
	/// <remarks>
	/// Its own fixpoint, and needed before the extents because a call is what tells a
	/// terminator at the end of a rule from one in the middle of it. Guessing that a call
	/// consumes would make <c>eol &amp; eof</c> two lines, which it plainly is not.
	/// </remarks>
	static HashSet<RuleSymbol> Consuming(RecognitionGraph graph)
	{
		var consuming = new HashSet<RuleSymbol>();

		for (var changed = true; changed; )
		{
			changed = false;

			foreach (var rule in graph.Rules)
				if (!consuming.Contains(rule) && Consumes(graph.Bodies[rule], consuming))
				{
					consuming.Add(rule);
					changed = true;
				}
		}

		return consuming;
	}

	/// <summary>What one node can take, given what is known of the rules so far.</summary>
	/// <param name="graph">
	/// The grammar the node is in, or null for a node measured on its own in lines. It says whether
	/// the grammar names <c>eos</c>, and so is measured in segments rather than in lines — the one
	/// terminator is then the joiner, and a line ending is a character like any other — and which
	/// repetitions recover, whose skip to their synchronization is read as well as their element.
	/// </param>
	/// <remarks>
	/// <para>
	/// Over segments nothing but <c>eos</c> reads the joiner. Lowering narrows <c>any</c>, every
	/// negated class and every range to leave it out; a literal that holds U+0000, or a class item
	/// that is U+0000 alone, is refused (GRAM4047); a class that asks the host, or names a category
	/// that holds U+0000, is read only where the joiner is not — and a host predicate reads as
	/// anything to <see cref="FirstSets"/> all the same, which counts it as a terminator here, the
	/// safe answer. A recognizer of the host is refused a window (<see cref="Reads"/>), and a
	/// back-reference is <c>Beyond</c> whatever it holds. So "may consume a joiner" is "may pass an
	/// <c>eos</c>", and "fits one segment" is exactly what a window of one segment needs.
	/// </para>
	/// </remarks>
	public static LineExtent Extent(
		Node                                        node,
		IReadOnlyDictionary<RuleSymbol, LineExtent> rules,
		ICollection<RuleSymbol>                     consuming,
		RecognitionGraph?                           graph = null)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Extent(node, rules, consuming, graph));

		var segmented = graph is { Segmented: true };

		switch (node)
		{
			case Node.Literal(var text):
				return !HoldsTerminator(text, segmented)
					? LineExtent.None
					: EndsWithTerminator(text, segmented) ? LineExtent.AtEnd : LineExtent.Beyond;

			case Node.Element element:
				return Admits(element, segmented) ? LineExtent.AtEnd : LineExtent.None;

			// Consumes nothing, so it takes no part of a line. What a lookahead needs to
			// *see* is a window question rather than a retention one, and §6.3 does not
			// answer it.
			case Node.Lookahead                 :
			case Node.Guard                     :
			case Node.Empty                     : return LineExtent.None;
			case Node.Call     (var called, _)  : return rules.TryGetValue(called, out var known) ? known : LineExtent.None;
			case Node.Capture  (_, var captured): return Extent(captured, rules, consuming, graph);
			case Node.Construct(var built, _)   : return Extent(built, rules, consuming, graph);
			case Node.Atomic   (var body)       : return Extent(body, rules, consuming, graph);
			case Node.Marked   (var body, _)    : return Extent(body, rules, consuming, graph);
			case Node.Bind     (_, var bound, _): return Extent(bound, rules, consuming, graph);

			// Reads again what a binding read, which this walk does not see: as many lines as
			// anything could take.
			case Node.Same: return LineExtent.Beyond;

			// A repetition whose bounds are known only while reading.
			case Node.Counted(var body, _, _):
			{
				var once = Extent(body, rules, consuming, graph);

				return once == LineExtent.AtEnd ? LineExtent.Beyond : once;
			}

			case Node.Choice(var alternatives):
			{
				var worst = LineExtent.None;

				foreach (var alternative in alternatives)
				{
					var extent = Extent(alternative, rules, consuming, graph);

					if (extent > worst)
						worst = extent;
				}

				return worst;
			}

			// Once round is a line at most; twice round is that line and the next one.
			case Node.Repeat(var body, _, var max):
			{
				if (max == 0)
					return LineExtent.None;

				var once = Extent(body, rules, consuming, graph);

				// A repetition that recovers also skips to its synchronization, which reads
				// anything until the synchronization matches. A skip that ends with the terminator
				// is a line, and the turns after it are on the next one; any other skip may read a
				// terminator and go on.
				var turns = once == LineExtent.AtEnd && max != 1 ? LineExtent.Beyond : once;

				if (graph is null || !graph.Recoveries.TryGetValue(node, out var recovery))
					return turns;

				var skipped = max == 1 && Skip(recovery, graph) == LineExtent.AtEnd ? LineExtent.AtEnd : LineExtent.Beyond;

				return skipped > turns ? skipped : turns;
			}

			case Node.Sequence(var parts):
			{
				var soFar = LineExtent.None;

				foreach (var part in parts)
				{
					// A terminator with something after it is the whole of what `Beyond`
					// means: the parse is on the next line and still holding this one.
					if (soFar == LineExtent.AtEnd && Consumes(part, consuming))
						return LineExtent.Beyond;

					var extent = Extent(part, rules, consuming, graph);

					if (extent > soFar)
						soFar = extent;

					if (soFar == LineExtent.Beyond)
						return soFar;
				}

				return soFar;
			}

			default:
				return LineExtent.None;
		}
	}

	/// <summary>
	/// Whether a node can take at least one input item.
	/// </summary>
	/// <remarks>
	/// What tells a terminator at the end from one in the middle. Answered generously —
	/// anything that might consume counts — because the cost of saying yes is a grammar
	/// that loses an overload it could have had, and of saying no is one that loses data.
	/// </remarks>
	static bool Consumes(Node node, ICollection<RuleSymbol> consuming)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Consumes(node, consuming));

		return node switch
		{
			Node.Empty or Node.Guard or Node.Lookahead => false,
			Node.Literal(var text) => text.Length > 0,
			Node.Repeat(var body, _, var max) => max != 0 && Consumes(body, consuming),
			Node.Atomic(var body) => Consumes(body, consuming),
			Node.Marked(var body, _) => Consumes(body, consuming),
			Node.Capture(_, var captured) => Consumes(captured, consuming),
			Node.Construct(var built, _) => Consumes(built, consuming),
			Node.Bind(_, var bound, _) => Consumes(bound, consuming),
			Node.Counted(var body, _, _) => Consumes(body, consuming),
			Node.Sequence(var parts) => Any(parts, consuming),
			Node.Choice(var alternatives) => Any(alternatives, consuming),
			Node.Call(var called, _) => consuming.Contains(called),
			_ => true,
		};
	}

	static bool Any(IReadOnlyList<Node> nodes, ICollection<RuleSymbol> consuming)
	{
		foreach (var node in nodes)
			if (Consumes(node, consuming))
				return true;

		return false;
	}

	/// <summary>
	/// A committed run's element with the skip of its recovery: in a grammar that names <c>eos</c> the
	/// window holds what the skip reads too, so a skip that may cross segments is more than one.
	/// </summary>
	/// <remarks>
	/// Over lines the run's skip is not measured, as before: <c>Row* recover ';'</c> keeps its reader
	/// there, and the window holds what lies between a bad element and the next delimiter.
	/// </remarks>
	static LineExtent Stepped(Node part, LineExtent element, RecognitionGraph graph)
	{
		if (!graph.Segmented || !graph.Recoveries.TryGetValue(part, out var recovery))
			return element;

		var skip = Skip(recovery, graph);

		return skip > element ? skip : element;
	}

	/// <summary>
	/// What a recovery's skip to its synchronization can take: a line, terminator included, where the
	/// synchronization is exactly this grammar's terminator — <c>eos</c> where the grammar names it,
	/// <c>eol</c> otherwise — and more than a line wherever it is anything else.
	/// </summary>
	/// <remarks>
	/// The skip reads every character until the synchronization matches, the terminator among them,
	/// so only a synchronization that is the terminator stops it at the end of the line it began in.
	/// A composite one (<c>"END" &amp; eos</c>, <c>eos | ';'</c>) is taken for more, which may refuse a
	/// grammar that would have fitted; a terminator of the other kind (<c>eol</c> where the grammar
	/// names <c>eos</c>) is a character of a segment there, and its skip crosses segments.
	/// </remarks>
	static LineExtent Skip(Recovery recovery, RecognitionGraph graph)
	{
		return IsTerminator(recovery.Sync, graph, 0) ? LineExtent.AtEnd : LineExtent.Beyond;
	}

	/// <summary>Whether a node reads exactly the grammar's terminator, through rules that only name another.</summary>
	static bool IsTerminator(Node node, RecognitionGraph graph, int depth)
	{
		if (depth > 16)
			return false;

		return node switch
		{
			Node.Call(var rule, { Count: 0 }) => graph.Bodies.TryGetValue(rule, out var called) && IsTerminator(called, graph, depth + 1),
			Node.Literal { IgnoreCase: false, Text: var text } when graph.Segmented => text.Length == 1 && text[0] == GrammarNormalizer.Joiner,
			Node.Choice { Selection: null } choice when !graph.Segmented => IsEol(choice),
			_ => false,
		};
	}

	/// <summary>Whether a choice is <c>eol</c>'s: <c>"\r\n" | "\n" | "\r"</c>, in any order and spelling.</summary>
	static bool IsEol(Node.Choice choice)
	{
		return choice.Nodes.Count == 3 && choice.Nodes.Select(static option => option switch
		{
			Node.Literal { IgnoreCase: false } literal => literal.Text,
			Node.Element(false, [var range], { Count: 0 }, { Count: 0 }) when range.From == range.To => range.From.ToString(),
			_ => null,
		})
			.OrderBy(static one => one, StringComparer.Ordinal).SequenceEqual(["\n", "\r", "\r\n"]);
	}

	/// <summary>Whether a literal holds a terminator anywhere.</summary>
	static bool HoldsTerminator(string text, bool segmented)
	{
		return segmented
			? text.IndexOf(GrammarNormalizer.Joiner) >= 0
			: text.IndexOf('\n') >= 0 || text.IndexOf('\r') >= 0;
	}

	/// <summary>Whether the last item of a literal is a terminator.</summary>
	static bool EndsWithTerminator(string text, bool segmented)
	{
		return text.Length > 0 && (segmented ? text[^1] == GrammarNormalizer.Joiner : text[^1] is '\n' or '\r');
	}

	/// <summary>
	/// Whether an element set admits a terminator: a line ending, or the joiner over segments.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Asked of the one place that knows what characters an element admits. This used to
	/// work it out again and worse — a Unicode category was taken to admit a terminator
	/// whatever category it was, so <c>\p{L}</c> claimed to, which is safe and is wrong.
	/// <see cref="FirstSets"/> expands a category into the characters it actually holds, and
	/// was written that way for the same reason: saying "anything" about a category poisons
	/// everything downstream of it.
	/// </para>
	/// <para>
	/// The safe direction is kept where it belongs rather than restated here. An element
	/// holding a C# predicate is "anything" over there, and anything overlaps a terminator,
	/// so a host predicate still counts as admitting one — which is the answer it has to be.
	/// </para>
	/// </remarks>
	static bool Admits(Node.Element element, bool segmented)
	{
		return FirstSets.OfElement(element).Overlaps(segmented ? Joiners : Terminators);
	}

	/// <summary>
	/// A grammar's unit of retention as its messages name it: a segment where it names
	/// <c>eos</c>, a line otherwise.
	/// </summary>
	static string Unit(RecognitionGraph graph)
	{
		return graph.Segmented ? "segment" : "line";
	}

	static readonly FirstSets.First Terminators =
		FirstSets.First.Chars([new CharRange('\n', '\n'), new CharRange('\r', '\r')]);

	static readonly FirstSets.First Joiners =
		FirstSets.First.Chars([new CharRange(GrammarNormalizer.Joiner, GrammarNormalizer.Joiner)]);
}
