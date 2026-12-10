using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;

namespace DotGram.Grammar.Model;

/// <summary>
/// Repetitions that can read one run of text in two ways, so that a refused input is read
/// again for every way the run can be cut: exponentially many in its length.
/// </summary>
/// <remarks>
/// <para>
/// Over characters a choice and a repetition are given back to a later failure, and a rule
/// call is transparent to that. So a refused input is refused only after every reading of
/// what came before has been tried, and where a repetition can read some text <c>w</c> in two
/// ways, <c>w</c> repeated <c>n</c> times has two to the <c>n</c> readings. <c>(x+)*</c>,
/// <c>(x | x)*</c> and <c>('a' | 'a' &amp; 'a')+</c> are the shape; a URI template's run of
/// literal characters and an address's words with folding white space on both sides were met.
/// </para>
/// <para>
/// Decided on each repetition's own letter automaton: the Glushkov automaton of its body with
/// the edge back from the end of a turn to the start of the next, every edge counted as often
/// as the body offers it, since two routes to the same letter are two readings for the
/// backtracking even where the automaton has one edge. A letter is a character, a class or
/// <c>any</c>, which overlap where their characters do. Braces that read one way inside and end
/// in at most one run of one class are read as what they hold, exactly: the run is read to its
/// end, and a step out of the group reads nothing of the run's class (<see cref="Automaton.Exact"/>).
/// Other braces, a back-reference, an external recognizer, a <c>switch</c>, a call back to a
/// rule being written out, or a call past the inlining budget is opaque, and overlaps only itself.
/// Other calls are inlined, a rule that calls itself one level deep, with every call in it to
/// such a rule an opaque letter, and a level further where that letter stood beside a step it
/// might read alike and the letters the first level left hold it (<see cref="Context.Judge"/>);
/// captures, bindings and marks are transparent; looks, guards and
/// the trivia woven at a seam, or the rule a joined string reads it through, read nothing. A
/// repetition is exponentially ambiguous exactly where two
/// different paths lead from some state back to it over one word (Weber and Seidl): where the
/// product of the trimmed automaton with itself has a strongly connected component holding a
/// pair of one state and a pair of two, or holding an edge the automaton offers twice.
/// </para>
/// <para>
/// Exact for what it models, and that is not the grammar: a look or a <c>when</c> that removes
/// one of the two readings is taken as reading nothing, which tells too much; an opaque letter
/// that reads what another letter reads is not seen to overlap it, which tells too little. So
/// not told is not proved safe. A repetition where nothing after it, up to the braces or the
/// look around it, can fail keeps its first reading and is not asked, unless it must take more
/// turns than one; in a grammar cut in two only the rules marked <c>?</c> are asked, since every
/// other rule over kinds answers once, and the lexer reads its terminals without giving
/// anything back. Building an automaton is held to a budget as the product is, and a
/// repetition past either is counted and not told.
/// </para>
/// </remarks>
static partial class ExponentialRepetition
{
	/// <summary>How many letters a repetition's automaton is given before a call is taken as opaque.</summary>
	const int Positions = 256;

	/// <summary>How many letters at most, where what is written in the repetition itself is longer than that.</summary>
	const int Longest = 4 * Positions;

	/// <summary>How many pairs one repetition's product may ask about before it is left untold.</summary>
	const int Budget = 1 << 20;

	/// <summary>
	/// How much work building one repetition's automaton may take before it is left untold: every
	/// letter, every edge and every entry of a fragment made or copied counts, so that a nest of
	/// written-out counts or a run of looks that multiply the ways to read nothing stops early
	/// rather than after the memory is spent.
	/// </summary>
	const int Building = 1 << 16;

	/// <summary>How long a witness is written before it is cut.</summary>
	const int Widest = 40;

	/// <summary>The widest bounded repetition written out turn by turn; a wider one is an opaque letter.</summary>
	const int Unrolled = 8;

	/// <summary>The widest written out turn by turn where every part is followed (<see cref="Context.Followed"/>); a wider one is its turns as often as they come.</summary>
	const int WrittenOut = 64;

	/// <summary>A repetition that can read <paramref name="Witness"/> in two ways.</summary>
	/// <param name="Rule">The rule the repetition is written in, as the author wrote it.</param>
	/// <param name="Loop">The repetition.</param>
	/// <param name="Witness">The shortest text it reads in two ways, in the grammar's notation.</param>
	/// <param name="Walked">Every rule the repetition was found in: the rule itself and each clone a `with` made of it, so that a versioned grammar can say which of its publications read it.</param>
	/// <param name="Text">
	/// The witness as characters, one for each letter, read there by both readings; null where a letter of it is no
	/// character (an opaque one, or a kind).
	/// </param>
	public sealed record Told(RuleSymbol Rule, Node Loop, string Witness, List<RuleSymbol> Walked, string? Text = null);

	/// <summary>What the analysis found, and how much of the grammar it could not see.</summary>
	/// <param name="Found">The repetitions told, the innermost of each nest, each once.</param>
	/// <param name="Loops">How many repetitions were asked.</param>
	/// <param name="Skipped">How many of them were past the step budget, and so not told.</param>
	/// <param name="Opaque">How many opaque letters their automata held.</param>
	/// <param name="Starved">
	/// How many readings a level further changed what the first level read, and were dropped for it: none, by
	/// construction (<see cref="Context.Judge"/>); counted so that a test can hold it there.
	/// </param>
	public sealed record Result(IReadOnlyList<Told> Found, int Loops, int Skipped, int Opaque, int Starved = 0);

	public static Result Check(RecognitionGraph graph, LexicalSplit? lexical)
	{
		return Check(graph, lexical, out _);
	}

	/// <summary>
	/// A warning for every repetition told, at the rule it is written in: the graph's nodes carry
	/// no place of their own, so the loop is spelled in the message for the author to find.
	/// </summary>
	public static IReadOnlyList<GramDiagnostic> Report(RecognitionGraph graph, LexicalSplit? lexical)
	{
		var reported = new List<GramDiagnostic>();

		// A grammar that publishes parsers under different substitutions checks each of them, and
		// a finding is only useful with the parsers it is in.
		var versioned = graph.Publications.Any(static one => one.Rebindings.Count > 0);

		foreach (var told in Check(graph, lexical).Found)
			reported.Add(new GramDiagnostic(
				GramCompiler.ExponentialRepetitions,
				$"The repetition '{Spelled(told.Loop)}' in '{told.Rule.Name}' can read {told.Witness} in two ways, so a " +
				"refused input is read again for every way of cutting it: exponentially many times (docs/syntax.md §3.3)." +
				(versioned ? InPublications(graph, told) : ""),
				told.Rule.Declaration?.At.Position ?? 0,
				told.Rule.Declaration?.At.Length ?? 0,
				GramSeverity.Warning));

		return reported;
	}

	/// <summary>
	/// The publications whose parsers read a repetition, each with the values its `with` gives, so
	/// that an ambiguity only some versions have is not left for the author to hunt for.
	/// </summary>
	static string InPublications(RecognitionGraph graph, Told told)
	{
		var names = new List<string>();

		foreach (var publication in graph.Publications)
		{
			var reached = Reached(graph, publication);

			if (!told.Walked.Any(reached.Contains))
				continue;

			var values = string.Join(", ", publication.OwnRebindings.Select(one => $"{one.Left.Name} = {Value(graph, one.Right)}"));

			names.Add(values.Length == 0 ? $"'{publication.MethodName}'" : $"'{publication.MethodName}' (with {values})");
		}

		if (names.Count == 0)
			return "";

		return (names.Count == graph.Publications.Count ? " It is in every publication: " : " It is in the publication" + (names.Count == 1 ? " " : "s ")) +
			string.Join(", ", names) + ".";
	}

	/// <summary>
	/// What a `with` gives a name, as the author wrote it: a rule the author named by its name, and
	/// one the compiler made for a written-out value, `with (Version = 'A')`, by that value.
	/// </summary>
	static string Value(RecognitionGraph graph, RuleSymbol given)
	{
		if (given.Name.Contains("_With", StringComparison.Ordinal) && given.Declaration?.Body is Parsing.Expr.Literal(var isChar, var text))
			return isChar ? $"'{text}'" : $"\"{text}\"";

		return given.Name;
	}

	/// <summary>
	/// The rules one publication's parser reads. Parsers that differ only in what their `with`
	/// substitutes for the rules a `when` asks about share one machine, and an alternative some
	/// of them keep stands behind a test of their number: what comes after that test is not
	/// read by a parser the test refuses.
	/// </summary>
	static HashSet<RuleSymbol> Reached(RecognitionGraph graph, Publication publication)
	{
		var seen    = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		pending.Push(publication.Rule);

		while (pending.Count > 0)
		{
			var rule = pending.Pop();

			if (!seen.Add(rule) || !graph.Bodies.TryGetValue(rule, out var body))
				continue;

			var nodes = new Stack<Node>();

			nodes.Push(body);

			while (nodes.Count > 0)
			{
				var node = nodes.Pop();

				if (node is Node.Call(var called, _))
					pending.Push(called);

				foreach (var child in node.Children)
				{
					nodes.Push(child);

					if (node is Node.Sequence && child is Node.Reading(var readings) && publication.Reading < 64 && (readings & (1UL << publication.Reading)) == 0)
						break;
				}
			}
		}

		return seen;
	}

	/// <summary>A repetition as the grammar writes it, cut where it is long.</summary>
	static string Spelled(Node loop)
	{
		const int most = 60;

		var written = loop.ToString();

		return written.Length <= most ? written : written.Substring(0, most) + " …";
	}

	/// <param name="graph">The grammar over characters.</param>
	/// <param name="lexical">The grammar cut in two, where it is: then its syntax over kinds is asked instead.</param>
	/// <param name="steps">The letters built and the pairs asked: the work done, for a test to hold to the grammar's size.</param>
	public static Result Check(RecognitionGraph graph, LexicalSplit? lexical, out int steps)
	{
		return Check(graph, lexical, out steps, further: true);
	}

	/// <inheritdoc cref="Check(RecognitionGraph, LexicalSplit?, out int)"/>
	/// <param name="further">
	/// Whether a repetition is read again with a call to a rule that calls itself written out a level further, where
	/// the first reading is clean and may have hidden a second one there (<see cref="Context.Judge"/>).
	/// </param>
	internal static Result Check(RecognitionGraph graph, LexicalSplit? lexical, out int steps, bool further)
	{
		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		var over  = lexical?.Syntax ?? graph;
		var kinds = lexical is not null;

		// Every rule some namespace weaves in as its trivia: a call to one is a seam, which
		// GRAM4051 is about, and reads nothing here.
		var seams = new HashSet<RuleSymbol>();

		foreach (var woven in over.Trivia.Values)
			if (woven is Node.Call(var called, _))
				seams.Add(called);

		// A rule made to hand on the text a seam read, which a joined string, or a rule that builds its value from the
		// pieces of one, calls in the seam's place: it reads the trivia and nothing else, and is the seam all the same.
		foreach (var pair in over.Bodies)
			if (pair.Value is Node.Construct(Node.Capture(_, Node.Call(var read, _)), Construction.Expression) && seams.Contains(read))
				seams.Add(pair.Key);

		var context   = new Context(over, kinds ? lexical!.Inventory : null, seams, further: further);
		var unfailing = new Unfailing(over, context);
		var lifts     = new Lifts(over);
		var found   = new List<Told>();
		var said    = new Dictionary<(object, string, int), Told>();
		var loops   = 0;
		var skipped = 0;

		foreach (var rule in over.Rules)
		{
			if (rule.IsBuiltIn || !over.Bodies.TryGetValue(rule, out var body))
				continue;

			// Over kinds a rule not marked `?` answers once: its repetitions are as if braced.
			if (kinds && !rule.GivesBack)
				continue;

			// A rule of a grammar spliced on, an included one or the standard library, is that
			// grammar's to be told about, in its own build: here nobody could mend it.
			if (Spliced(over.Origin(rule)))
				continue;

			var places = new List<Place>();
			var walked = new Dictionary<Node, bool>(NodeIdentity.Instance);

			// Every unbounded repetition numbered as it is written, before any is passed over: a
			// rebinding can make one repetition free in a clone and not in its rule, and the others
			// keep their numbers.
			var occurrences = Occurrences(body, over.Folds.TryGetValue(rule, out var folded) ? folded.Loop : null);

			Collect(body, -1, free: false, unfailing, places, walked);

			if (over.Folds.TryGetValue(rule, out var fold))
				Collect(fold.Loop, -1, free: false, unfailing, places, walked);

			foreach (var place in places)
			{
				loops++;

				var witness = context.Judge(place.Loop, rule, out var past, out var text);

				if (past)
					skipped++;

				place.Witness = witness;
				place.Text    = text;
			}

			// The innermost of a nest is told: a repetition around one that is told is
			// ambiguous because of it, and is said again once that one is mended.
			for (var i = 0; i < places.Count; i++)
				if (places[i].Witness is not null && places[i].Parent >= 0)
					for (var parent = places[i].Parent; parent >= 0; parent = places[parent].Parent)
						places[parent].Covered = true;

			var origin = over.Origin(rule);

			foreach (var place in places)
			{
				if (place.Witness is not { } witness || place.Covered)
					continue;

				// One repetition written once is one finding, however many clones see it: a clone of a
				// rule is walked in the same order, so the place a repetition has among its rule's is
				// the occurrence, and two written alike in one rule are two. A rule lifted out of a
				// marked repetition is a part of its origin of its own, known by where it was lifted
				// among the parts its parent gave, which a clone gives in the same order.
				// A clone made by a rebinding carries the declaration it was made from.
				var key = ((object?)origin.Declaration ?? origin, lifts.Path(rule), occurrences[place.Loop]);

				if (said.TryGetValue(key, out var again))
				{
					again.Walked.Add(rule);
				}
				else
				{
					var one = new Told(origin, place.Loop, witness, [rule], place.Text);

					said[key] = one;
					found.Add(one);
				}
			}
		}

		steps = context.Steps;

		return new Result(found, loops, skipped, context.Opaque, context.Starved);
	}

	/// <summary>Where each rule lifted out of a marked repetition stands among the parts its parent gave, and its parent among its own.</summary>
	sealed class Lifts
	{
		readonly RecognitionGraph                          _graph;
		readonly Dictionary<RuleSymbol, int>               _index = [];
		readonly Dictionary<RuleSymbol, string>            _paths = [];

		public Lifts(RecognitionGraph graph)
		{
			_graph = graph;

			var given = new Dictionary<RuleSymbol, int>();

			foreach (var rule in graph.Rules)
				if (graph.Lifted.TryGetValue(rule, out var lift))
				{
					given.TryGetValue(lift.Parent, out var count);
					given[lift.Parent] = count + 1;
					_index[rule]       = count;
				}
		}

		/// <summary>The indices from the rule the author wrote down to this one, empty for that rule.</summary>
		public string Path(RuleSymbol rule)
		{
			if (_paths.TryGetValue(rule, out var known))
				return known;

			var steps = new List<int>();

			for (var at = rule; _graph.Lifted.TryGetValue(at, out var lift) && steps.Count <= _graph.Rules.Count; at = lift.Parent)
				steps.Add(_index[at]);

			steps.Reverse();

			return _paths[rule] = string.Join("/", steps);
		}
	}

	/// <summary>Whether a rule came in with a grammar spliced onto the author's, rather than being written by the author.</summary>
	static bool Spliced(RuleSymbol rule)
	{
		for (var ns = rule.Namespace; ns is not null; ns = ns.Parent)
			if (ns.IsRoot)
				return true;

		return false;
	}

	/// <summary>Every unbounded repetition of a body and its fold, not entering calls, numbered in the order it is written.</summary>
	static Dictionary<Node, int> Occurrences(Node body, Node? fold)
	{
		var numbers = new Dictionary<Node, int>(NodeIdentity.Instance);
		var pending = new Stack<Node>();

		if (fold is not null)
			pending.Push(fold);

		pending.Push(body);

		while (pending.Count > 0)
		{
			var node = pending.Pop();

			if (node is Node.Repeat { Max: null } or Node.Counted { Max: null } && !numbers.ContainsKey(node))
				numbers[node] = numbers.Count;

			if (node is Node.Call or Node.Condition)
				continue;

			foreach (var child in node.Children.Reverse())
				pending.Push(child);
		}

		return numbers;
	}

	/// <summary>A repetition found in a rule, and the repetition it is nested in.</summary>
	sealed class Place(Node loop, int parent)
	{
		public Node Loop { get; } = loop;

		public int Parent { get; } = parent;

		public string? Witness;

		public string? Text;

		public bool Covered;
	}

	/// <summary>Every unbounded repetition in a body, not entering calls, each with the one around it.</summary>
	/// <param name="free">
	/// Whether nothing after the node, up to what commits it, can fail: then no failure ever comes
	/// back to ask it for another reading. Braces and looks commit their first reading, so what
	/// stands last in them is free; <c>{ (('a' | 'a' &amp; 'a')+)* }</c> reads its run once.
	/// </param>
	/// <param name="walked">Every node asked, and whether it was free there: one asked free is asked again where it is not.</param>
	static void Collect(Node node, int parent, bool free, Unfailing facts, List<Place> places, Dictionary<Node, bool> walked)
	{
		if (walked.TryGetValue(node, out var was) && (!was || free))
			return;

		walked[node] = free;

		switch (node)
		{
			// A count by a length is as unbounded as `*` where it has no upper bound.
			case Node.Repeat { Max: null } or Node.Counted { Max: null }:
			{
				var at        = parent;
				var committed = free && Fewest(node) is <= 1;

				// Free, what it reads first is what it keeps; but a repetition that must take more
				// than one turn, or as many as the input says, can fail after any reading of the turns
				// before, and is asked: `{ ('a' | 'a' & 'a'){#q,} }` never succeeds and so never
				// commits. A repetition marked `recover` commits each turn it finishes (§8.2).
				if (!committed && !facts.Graph.Recoveries.ContainsKey(node))
				{
					places.Add(new Place(node, parent));
					at = places.Count - 1;
				}

				foreach (var child in node.Children)
					Collect(child, at, committed, facts, places, walked);

				return;
			}

			// A turn of a bounded repetition is free where the repetition is and one turn is enough.
			case Node.Repeat or Node.Counted:
				foreach (var child in node.Children)
					Collect(child, parent, free && Fewest(node) is <= 1, facts, places, walked);

				return;

			case Node.Atomic(var body):
				Collect(body, parent, free: true, facts, places, walked);

				return;

			// A look holds or refuses on the first reading of what it looks at.
			case Node.Lookahead(_, var body):
				Collect(body, parent, free: true, facts, places, walked);

				return;

			case Node.Sequence(var parts):
			{
				// A part is free where the sequence is and nothing after it in the sequence can fail.
				var rest = free;

				var frees = new bool[parts.Count];

				for (var i = parts.Count - 1; i >= 0; i--)
				{
					frees[i] = rest;
					rest     = rest && facts.Holds(parts[i]);
				}

				for (var i = 0; i < parts.Count; i++)
					Collect(parts[i], parent, frees[i], facts, places, walked);

				return;
			}

			case Node.Choice or Node.Capture or Node.Marked or Node.Construct or Node.Bind:
				foreach (var child in node.Children)
					Collect(child, parent, free, facts, places, walked);

				return;

			// A call is a boundary: what is behind it is its own rule's. What a `when A is B`
			// asks is answered while the parser is generated.
			case Node.Call or Node.Condition:
				return;
		}

		foreach (var child in node.Children)
			Collect(child, parent, free: false, facts, places, walked);
	}

	/// <summary>The fewest turns a repetition takes, or null where the input says.</summary>
	static int? Fewest(Node repetition)
	{
		return repetition switch
		{
			Node.Repeat repeat                                 => repeat.Min,
			Node.Counted { Min: CountBound.Items(var fewest) } => fewest,
			_                                                  => null,
		};
	}

	/// <summary>How deep a walk of the analysis follows calls before it answers as if it knew nothing more.</summary>
	const int Deepest = 64;

	/// <summary>
	/// Whether a node succeeds wherever it is asked, reading nothing if it must: what follows it
	/// cannot fail there.
	/// </summary>
	/// <remarks>
	/// What every rule is, worked out once for the grammar and without following a call: the
	/// rules that cannot fail are the least set closed under their bodies, found from a work list
	/// that asks a rule again only when a rule it calls was found to be one. So a chain or a
	/// diamond of calls of any depth costs its size, once, and every body asked is counted.
	/// </remarks>
	sealed class Unfailing(RecognitionGraph graph, Context context)
	{
		HashSet<RuleSymbol>? _holding;

		public RecognitionGraph Graph => graph;

		public bool Holds(Node node)
		{
			_holding ??= Settled();

			return Local(node, _holding);
		}

		HashSet<RuleSymbol> Settled()
		{
			var holding = new HashSet<RuleSymbol>();
			var callers = new Dictionary<RuleSymbol, List<RuleSymbol>>();
			var pending = new Queue<RuleSymbol>();

			foreach (var rule in graph.Rules)
			{
				if (!graph.Bodies.TryGetValue(rule, out var body))
					continue;

				pending.Enqueue(rule);

				var nodes = new Stack<Node>();

				nodes.Push(body);

				while (nodes.Count > 0)
				{
					var node = nodes.Pop();

					context.Count(1);

					if (node is Node.Call(var called, _))
					{
						if (!callers.TryGetValue(called, out var calling))
							callers[called] = calling = [];

						calling.Add(rule);
					}

					foreach (var child in node.Children)
						nodes.Push(child);
				}
			}

			while (pending.Count > 0)
			{
				var rule = pending.Dequeue();

				if (holding.Contains(rule) || !Local(graph.Bodies[rule], holding))
					continue;

				holding.Add(rule);

				if (callers.TryGetValue(rule, out var calling))
					foreach (var caller in calling)
						pending.Enqueue(caller);
			}

			return holding;
		}

		/// <summary>Whether a body cannot fail, given the rules known so far that cannot; a call is not followed.</summary>
		bool Local(Node node, HashSet<RuleSymbol> holding)
		{
			context.Count(1);

			switch (node)
			{
				case Node.Empty:
				case Node.Literal { Text.Length: 0 }:
				case Node.Repeat { Min: 0 }:
				case Node.Counted { Min: CountBound.Items(0) }:
					return true;

				case Node.Sequence(var parts):
					return parts.All(part => Local(part, holding));

				case Node.Choice { Selection: null } choice:
					return choice.Nodes.Any(alternative => Local(alternative, holding));

				case Node.Atomic(var body):
					return Local(body, holding);

				case Node.Capture or Node.Marked or Node.Construct or Node.Bind:
					return node.Children.All(child => Local(child, holding));

				case Node.Call(var called, _):
					return holding.Contains(called);

				default:
					return false;
			}
		}
	}

	/// <summary>What a letter reads: characters (or kinds), or one opaque thing.</summary>
	/// <param name="Reads">The characters, or null for an opaque letter.</param>
	/// <param name="Opaque">The opaque thing's number, -1 for characters.</param>
	/// <param name="Name">How the witness writes it, for an opaque letter.</param>
	/// <param name="NotAfter">What the character before it may not be, where a look behind it says (§4.6).</param>
	/// <param name="Begins">What an opaque letter that reads something begins with, where that is known.</param>
	/// <param name="Starts">
	/// Of a letter that answers once for a place (<see cref="Automaton.Recognized"/>): what it begins with wherever it
	/// reads something, every character where that is not known. Unlike <paramref name="Begins"/>, said of one that may
	/// read nothing too.
	/// </param>
	/// <param name="Stands">Whether such a letter may read nothing.</param>
	/// <param name="Cut">
	/// Of a call to a rule that calls itself, inside another such rule written out at the first level: which such call
	/// it is, counted in the order the first level meets them, so that a later build may write it out
	/// (<see cref="Context.Judge"/>); -1 for any other letter.
	/// </param>
	/// <param name="Further">Whether it was written out a level further, inside such a call.</param>
	readonly record struct Letter(
		FirstSets.First? Reads, int Opaque, string Name, FirstSets.First? NotAfter = null, FirstSets.First? Begins = null,
		FirstSets.First? Starts = null, bool Stands = false, int Cut = -1, bool Further = false);

	/// <summary>The edges and letters of one fragment of a body, Glushkov's way.</summary>
	/// <param name="First">The letters it can begin with, each with how many ways.</param>
	/// <param name="Last">
	/// The letters it can end with, each with how many ways, and what a look after the letter
	/// refuses to let follow it on that way: <c>'a' &amp; eof</c> ends with an <c>'a'</c> nothing follows.
	/// </param>
	/// <param name="Empty">The ways it can read nothing, each with what a look on that way refuses to let follow.</param>
	readonly record struct Fragment(
		IReadOnlyList<(int Letter, int Ways)>                            First,
		IReadOnlyList<(int Letter, int Ways, FirstSets.First? Refused)> Last,
		IReadOnlyList<(int Ways, FirstSets.First? Refused)>             Empty)
	{
		public static readonly Fragment Nothing = new([], [], [(1, null)]);

		public static readonly Fragment Never = new([], [], []);

		/// <summary>Nothing read, and what follows is held to a look.</summary>
		public static Fragment Look(FirstSets.First? refused)
		{
			return new Fragment([], [], [(1, refused)]);
		}
	}

	/// <summary>What is shared by every repetition of a grammar: the graph, and the counts.</summary>
	/// <param name="followed">Whether every part read is followed to its characters (<see cref="Followed"/>).</param>
	/// <param name="kept">Whether braces are then letters of their own (<see cref="Kept"/>).</param>
	/// <param name="further">Whether a repetition is read again a level further (<see cref="Judge"/>).</param>
	sealed class Context(
		RecognitionGraph graph, TerminalInventory? inventory, HashSet<RuleSymbol> seams, bool followed = false, bool kept = false,
		bool further = false)
	{
		readonly Dictionary<object, int> _opaque = [];
		readonly Dictionary<Node, int>   _nodes  = new(NodeIdentity.Instance);

		ExecutionPlan? _plan;

		/// <summary>What each rule is as one class, or null where it is not one (<see cref="Automaton.OneClass"/>).</summary>
		public Dictionary<RuleSymbol, FirstSets.First?> Classes { get; } = [];

		public int Steps { get; private set; }

		/// <summary>How many readings a level further were dropped for changing the first level (<see cref="Result.Starved"/>).</summary>
		public int Starved { get; private set; }

		public int Opaque { get; private set; }

		/// <summary>The shortest text a repetition reads in two ways, or null where it reads each one way.</summary>
		/// <param name="past">Whether it was past the budget, and so not told.</param>
		/// <param name="text">The witness as characters, where each of its letters is characters (<see cref="Told.Text"/>).</param>
		/// <remarks>
		/// <para>
		/// The first build writes a rule that calls itself out one level deep, and every call in it to such a rule is a
		/// letter (<see cref="Letter.Cut"/>). Where that build is clean, but two of its readings stood at once on such a
		/// letter and on one it might read alike — the same rule at two places, or a letter whose characters the rule may
		/// begin with — those calls, and only those, are written out in a further build, in the letters the first level
		/// left of <see cref="Positions"/>: a call that does not fit there is taken back to its letter, never anything
		/// of the first level. Each build is the one before with some letters written out, so that what it reads is still
		/// some of what the rule reads, each way the parser reads it; and it is built again while it is clean and stands
		/// a letter not yet written out beside such a step. Where a build is past the budget, the first answer stands.
		/// </para>
		/// <para>
		/// The first level is held the same in every build: what it read is compared, and a build that changed it is
		/// dropped and counted (<see cref="Starved"/>), which the way letters are given makes never happen.
		/// </para>
		/// </remarks>
		public string? Judge(Node loop, RuleSymbol rule, out bool past, out string? text)
		{
			var witness = Judge(loop, rule, [], 0, out past, out text, out var implicated, out var letters, out var level);
			var room    = Positions - letters;

			if (witness is not null || past || !further)
				return witness;

			var expanded = new HashSet<int>();

			while (room > 0 && implicated.Any(at => !expanded.Contains(at)))
			{
				expanded.UnionWith(implicated);

				var found = Judge(loop, rule, expanded, room, out var over, out var shown, out implicated, out _, out var again);

				if (over)
					return null;

				if (!again.SequenceEqual(level))
				{
					Starved++;

					return null;
				}

				if (found is not null)
				{
					text = shown;

					return found;
				}
			}

			return null;
		}

		/// <param name="expanded">The calls cut at the first level that this build writes out (<see cref="Letter.Cut"/>).</param>
		/// <param name="room">How many letters they may take.</param>
		/// <param name="implicated">The calls cut and not written out that stood beside a step they might read alike.</param>
		/// <param name="letters">How many letters the automaton has.</param>
		/// <param name="level">What the first level read: its letters, but those cut.</param>
		string? Judge(
			Node loop, RuleSymbol rule, HashSet<int> expanded, int room, out bool past, out string? text,
			out HashSet<int> implicated, out int letters, out List<(int Opaque, string Name)> level)
		{
			past       = false;
			text       = null;
			implicated = [];
			letters    = 0;
			level      = [];

			var automaton = new Automaton(this, rule, expanded, room);
			var whole     = Whole(loop);

			Fragment fragment;

			try
			{
				fragment = automaton.Of(whole);
			}
			catch (Exhausted)
			{
				past = true;

				return null;
			}
			finally
			{
				Count(automaton.Work);

				Opaque += automaton.Opaque;
			}

			if (automaton.Letters.Count > Longest)
			{
				past = true;

				return null;
			}

			var product = new Product(automaton, fragment, this);

			if (!product.Explore())
			{
				past = true;

				return null;
			}

			implicated = product.Implicated;
			letters    = automaton.Letters.Count;
			level      = [.. automaton.Letters.Where(static one => !one.Further && one.Cut < 0).Select(static one => (one.Opaque, one.Name))];

			return product.Witness(out text);
		}

		/// <summary>
		/// The repetition as its automaton is built: the turns it must take written out ahead of
		/// the run, so that a witness is a text it can read — <c>X{2,}</c> is <c>X &amp; X+</c>. A count
		/// the input sets, or a minimum too wide to write out, is asked from no turns at all, and its
		/// witness is a text a run of it holds.
		/// </summary>
		static Node Whole(Node loop)
		{
			var (body, fewest) = loop switch
			{
				Node.Repeat repeat                                           => (repeat.Body, repeat.Min),
				Node.Counted { Body: var counted, Min: CountBound.Items(var n) } => (counted, n),
				Node.Counted counted                                         => (counted.Body, 0),
				_                                                            => (loop, 1),
			};

			if (fewest is <= 1 or > Unrolled)
				return loop is Node.Repeat { Min: <= 1 } ? loop : new Node.Repeat(body, fewest == 1 ? 1 : 0, null);

			var parts = new List<Node>();

			for (var turn = 1; turn < fewest; turn++)
				parts.Add(body);

			parts.Add(new Node.Repeat(body, 1, null));

			return new Node.Sequence(parts);
		}

		public int Count(int steps)
		{
			Steps += steps;

			return Steps;
		}

		public RecognitionGraph Graph => graph;

		public HashSet<RuleSymbol> Seams => seams;

		public bool OverKinds => inventory is not null;

		/// <summary>
		/// Whether every part read is followed down to the characters it reads, so that the answer is a proof and not a
		/// search that may miss: no part is one opaque letter that overlaps only itself. A <c>switch</c>, a count by a
		/// length, a wide count and the trivia woven at a seam are read as what they hold, which is no less than they
		/// read; a class that asks the host reads any character; a recognizer of the host, and braces, which keep one
		/// reading, are letters of their own that have to stand where every reading comes to them
		/// (<see cref="Product.Crossed"/>); and what cannot be read so — a rule that calls itself, a back-reference, a
		/// recognizer handed the <c>context</c>, a repetition that recovers — is said (<see cref="Unfollowed"/>) rather
		/// than passed over. What
		/// <see cref="TwoReadings(RecognitionGraph, RuleSymbol, Node)"/> asks; a repetition's warning does not.
		/// </summary>
		public bool Followed => followed;

		/// <summary>
		/// Whether braces are letters of their own where every part is followed (<see cref="Automaton.Kept"/>), or read as
		/// what they hold. Both read no less than the parser does, so either may show that every text is read one way, and
		/// each shows it where the other cannot: a letter keeps one reading however the braces read inside, and what they
		/// hold says more of what they read than how they begin.
		/// </summary>
		public bool Kept => kept;

		HashSet<RuleSymbol>? _unsettled;

		/// <summary>
		/// Whether what a node reads may differ between two times it is asked at one place: it names the grammar's
		/// context, which a hook may have written in between; it is a repetition that recovers, which ends where what
		/// follows it can be read; or it calls a rule that comes to such a node.
		/// </summary>
		public bool Unsettled(Node node)
		{
			if (graph.Context is null && graph.Recoveries.Count == 0)
				return false;

			if (Unsettles(node))
				return true;

			if (node is not Node.Call(var called, _))
				return false;

			if (_unsettled is null)
			{
				_unsettled = [];

				foreach (var pair in graph.Bodies)
					if (NodeWalk.Reading(pair.Value, graph).Any(Unsettles))
						_unsettled.Add(pair.Key);

				for (var grew = _unsettled.Count > 0; grew; )
				{
					grew = false;

					foreach (var pair in graph.Bodies)
						if (!_unsettled.Contains(pair.Key) &&
							NodeWalk.Reading(pair.Value, graph).Any(inner => inner is Node.Call(var callee, _) && _unsettled.Contains(callee)))
						{
							_unsettled.Add(pair.Key);
							grew = true;
						}
				}
			}

			return _unsettled.Contains(called);
		}

		bool Unsettles(Node node)
		{
			return graph.Recoveries.ContainsKey(node) || graph.Context is not null && Reentry.NamesContext(node, graph);
		}

		/// <summary>
		/// Whether a repetition's body is one test of one character, as the emitter writes it: a
		/// choice of such alternatives is then one letter, since whichever matched, nothing is
		/// left to come back to (<see cref="ExecutionPlan.OneCharacter"/>).
		/// </summary>
		/// <remarks>
		/// A rule counts as written in place as the emitter writes it where it is most careful,
		/// so that no rendering keeps a way back this takes for gone.
		/// </remarks>
		/// <param name="step">Told of every node the walk visits: the repetition's budget.</param>
		public bool OneCharacter(Node body, Func<bool> step)
		{
			return ExecutionPlan.OneCharacter(body, graph, InPlace, step);
		}

		bool InPlace(RuleSymbol rule)
		{
			_plan ??= ExecutionPlan.Of(graph);

			return _plan.CompiledInPlace.Contains(rule) && rule.OnFail is null && !graph.Says.ContainsKey(rule);
		}

		/// <summary>The number of an opaque thing, the same for the same thing in every repetition.</summary>
		public int Numbered(object key)
		{
			if (key is Node node)
			{
				if (!_nodes.TryGetValue(node, out var known))
					_nodes[node] = known = _nodes.Count + _opaque.Count;

				return known;
			}

			if (!_opaque.TryGetValue(key, out var number))
				_opaque[key] = number = _nodes.Count + _opaque.Count;

			return number;
		}

		/// <summary>One letter of a witness: what both readings read there.</summary>
		public string Spelled(Letter one, Letter other)
		{
			if (one.Reads is null)
				return one.Name;

			var shared = other.Reads is null ? one.Reads : one.Reads.And(other.Reads);
			var ranges = shared.Ranges;

			if (inventory is not null)
				return ranges.Count == 1 && ranges[0].IsSingle && ranges[0].From - 1 < inventory.Kinds.Count && ranges[0].From > 0
					? Kind(inventory.Kinds[ranges[0].From - 1])
					: $"[{ranges.Sum(static range => range.To - range.From + 1)} kinds]";

			if (ranges.Count == 1 && ranges[0].IsSingle)
				return Quoted(ranges[0].From);

			if (ranges.Count == 1 && ranges[0] == CharRange.All)
				return "any";

			const int most = 3;

			var spelled = string.Join(" | ", ranges.Take(most).Select(static range => range.IsSingle ? Quoted(range.From) : $"{Quoted(range.From)}..{Quoted(range.To)}"));

			return ranges.Count > most ? $"[{spelled} | …]" : $"[{spelled}]";
		}

		/// <summary>
		/// One character both readings read there, the lowest that prints where there is one; null where a letter is not
		/// characters (an opaque one, or a kind).
		/// </summary>
		public char? Sample(Letter one, Letter other)
		{
			if (inventory is not null || one.Reads is null || other.Reads is null)
				return null;

			var ranges = one.Reads.And(other.Reads).Ranges;

			if (ranges.Count == 0)
				return null;

			foreach (var range in ranges)
				if (range.To >= ' ')
					return range.From > ' ' ? range.From : ' ';

			return ranges[0].From;
		}

		/// <summary>A character as a grammar writes it, with what does not print written by its number.</summary>
		static string Quoted(char value)
		{
			return value is < ' ' and not ('\n' or '\r' or '\t') || value is >= '\u007f' and < '\u00a0' || char.IsSurrogate(value) || value >= '\ufff0'
				? $"'\\u{(int)value:X4}'"
				: CharRange.Quote(value);
		}

		static string Kind(TerminalInventory.Kind kind)
		{
			return kind.Matched.Count > 0 ? kind.Matched[0].ToString() : kind.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
		}
	}

	/// <summary>The automaton of a repetition was past <see cref="Building"/>, or had more letters than <see cref="Longest"/>.</summary>
	sealed class Exhausted : Exception;

	/// <summary>A call being written out had more letters than <see cref="Positions"/>, and is one letter instead.</summary>
	sealed class Overlong : Exception;

	/// <summary>
	/// A part of a reading that is followed to its characters (<see cref="Context.Followed"/>) cannot be: what it is, as a
	/// message says it after "reads", and what the author can write in its place.
	/// </summary>
	sealed class Unfollowed(string part, string instead) : Exception
	{
		public string Part => part;

		public string Instead => instead;
	}

	/// <summary>The letters and counted edges of one repetition.</summary>
	/// <param name="expanded">
	/// The calls to a rule that calls itself, inside another such rule written out at the first level, that are written
	/// out a level further, by the order the first level meets them (<see cref="Letter.Cut"/>); every other is a letter.
	/// </param>
	/// <param name="room">How many letters what is written out a level further may take, all of it together.</param>
	sealed class Automaton(Context context, RuleSymbol rule, HashSet<int>? expanded = null, int room = 0)
	{
		readonly HashSet<RuleSymbol> _inlining = [rule];

		/// <summary>The letters; the first is the start, which reads nothing.</summary>
		public List<Letter> Letters { get; } = [new Letter(null, -1, "")];

		/// <summary>Every edge in the order it was found, an edge offered twice found twice.</summary>
		public List<(int From, int To, int Ways)> Edges { get; } = [];

		public int Opaque { get; private set; }

		/// <summary>How many braces were made letters of their own (<see cref="Kept"/>).</summary>
		public int Braces { get; private set; }

		/// <summary>
		/// The letters braces read as what they hold may end with (<see cref="Exact"/>): what a step out of one may read,
		/// which is not what their run took, unless the step is to the run's own letter, going on.
		/// </summary>
		public Dictionary<int, (FirstSets.First Left, int Run)> Exits { get; } = [];

		/// <summary>The work done building the automaton (<see cref="Building"/>).</summary>
		public int Work { get; private set; }

		/// <summary>How many calls are being written out, each to be taken back where it does not fit.</summary>
		int _attempts;

		/// <summary>How many rules that call themselves are being written out (<see cref="Called"/>).</summary>
		int _cycles;

		/// <summary>How many calls cut at the first level were met so far: the number the next one is given (<see cref="Letter.Cut"/>).</summary>
		int _met;

		/// <summary>How many calls a level further are being written out: inside one, every letter is of that level.</summary>
		int _further;

		/// <summary>How many letters of that level there are: none of them counts against the first level's.</summary>
		int _deep;

		/// <summary>The letters of the first level, which <see cref="Positions"/> bounds.</summary>
		int Level => Letters.Count - _deep;

		/// <summary>
		/// Whether no more letters fit where the next one would go: at the first level past <see cref="Positions"/>, a
		/// level further past the room it is given.
		/// </summary>
		bool Full => _further > 0 ? _deep >= room : Level >= Positions;

		/// <summary>How many answers of <see cref="OneClass"/> were cut short by the path or the depth, so far.</summary>
		int _cuts;

		public Context Context => context;

		void Charge(int work)
		{
			Work += work;

			if (Work > Building)
				throw new Exhausted();
		}

		public Fragment Of(Node node)
		{
			if (context.Followed && Followed(node) is { } followed)
				return followed;

			switch (node)
			{
				case Node.Literal literal:
				{
					var fragment = Fragment.Nothing;

					foreach (var item in literal.Text)
						fragment = Then(fragment, Leaf(new Letter(
							literal.IgnoreCase ? FirstSets.First.Chars(CaseFold.Ranges(item)) : FirstSets.First.Chars([new CharRange(item, item)]),
							-1, "")));

					return fragment;
				}

				case Node.Element { References.Count: 0 } element:
					return Leaf(new Letter(FirstSets.OfElement(element), -1, ""));

				// A class that asks the host: what it reads is the host's to know.
				case Node.Element element:
					return Opaqued(element.ToString(), element.ToString(), element);

				case Node.Sequence(var parts):
					return Sequence(parts);

				case Node.Choice { Selection: not null } chosen:
					return Opaqued(chosen, "switch", chosen);

				case Node.Choice(var alternatives):
				{
					var first = new List<(int, int)>();
					var last  = new List<(int, int, FirstSets.First?)>();
					var empty = new List<(int, FirstSets.First?)>();

					foreach (var alternative in alternatives)
					{
						var one = Of(alternative);

						Charge(one.First.Count + one.Last.Count + one.Empty.Count);

						first.AddRange(one.First);
						last.AddRange(one.Last);

						foreach (var (ways, refused) in one.Empty)
							Merge(empty, ways, refused);
					}

					return new Fragment(first, last, empty);
				}

				case Node.Repeat repeat:
					return Repeated(repeat);

				case Node.Atomic atomic:
					return Exact(atomic.Body) ?? Braced(Opaqued(atomic, "{…}", atomic), atomic.Body);

				case Node.Same same:
					return Opaqued(same.Binding, same.ToString(), same);

				case Node.External external:
					return Opaqued("@" + external.Name, external.ToString(), external);

				case Node.Counted counted:
					return Opaqued(counted, counted.ToString(), counted);

				case Node.Capture(_, var body):    return Of(body);
				case Node.Marked(var body, _):     return Of(body);
				case Node.Construct(var body, _):  return Of(body);
				case Node.Bind(_, var body, _):    return Of(body);

				case Node.Call call:
					return Called(call);

				// A look that is one class holds what may follow it; any other is taken as reading nothing.
				case Node.Lookahead(false, var body) when OneClass(body) is { } one:
					return Fragment.Look(one);

				// `?=eof`: what the look inside it refuses, the look outside refuses too.
				case Node.Lookahead(true, var body) when Unwrapped(body) is Node.Lookahead(false, var inner) && OneClass(inner) is { } one:
					return Fragment.Look(one);

				case Node.Lookahead(true, var body) when Begins(body) is { } one:
					return Fragment.Look(Outside(one));

				// Guards, readings, glue and `none` read nothing.
				default:
					return Fragment.Nothing;
			}
		}

		/// <summary>
		/// What a part reads where every part is followed to its characters (<see cref="Context.Followed"/>), for each
		/// kind that is one opaque letter otherwise; null for a kind read the same either way.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Each is read as no less than it reads: every reading the parser has of the part is a path here over the text it
		/// read, and two readings are two paths, so that a text read in two ways is a word with two paths and nothing is
		/// passed over.
		/// </para>
		/// <list type="bullet">
		/// <item><description>a class that asks the host reads one character, whichever;</description></item>
		/// <item><description>a <c>switch</c> reads one of its cases, and is the choice of them;</description></item>
		/// <item><description>a count by a length, and a count too wide to write out, are their turns as often as they
		/// come;</description></item>
		/// <item><description>a call is the rule it calls, the trivia woven at a seam like any other;</description></item>
		/// <item><description>a recognizer of the host is a letter of its own, which reads whatever it reads: asked
		/// again where it was asked it answers the same, so two readings that come to it at one place read it alike, and
		/// <see cref="Product.Crossed"/> holds every reading to coming to it so. Asked only whether it stands, it reads
		/// nothing;</description></item>
		/// <item><description>braces keep one reading of what they hold, and are such a letter too (<see cref="Kept"/>),
		/// whose beginning is known; where what they hold reads what was read before the braces, they are what they hold,
		/// which is no less. Where they end with a run of one class read to its end, nothing that follows begins with that
		/// class (<see cref="Braced"/>);</description></item>
		/// <item><description>a rule that calls itself, a rule called with arguments, a back-reference, a recognizer that is
		/// handed the <c>context</c>, a repetition that recovers and one whose turn may read nothing are not followed, and
		/// neither is a kind of node this does not name: <see cref="Unfollowed"/>, and the caller says so.</description></item>
		/// </list>
		/// </remarks>
		Fragment? Followed(Node node)
		{
			var graph = context.Graph;

			switch (node)
			{
				case Node.Element { References.Count: > 0 }:
					return Leaf(new Letter(FirstSets.First.Chars([CharRange.All]), -1, ""));

				case Node.Choice { Selection: not null } chosen:
					return Of(new Node.Choice(chosen.Nodes));

				case Node.Atomic atomic:
					return Kept(atomic, Bare(atomic.Body));

				case Node.Same same:
					throw new Unfollowed(
						$"the back-reference '{same}', whose text is whatever its binding read",
						"Write what it reads in the grammar where the cycle reads it.");

				// The test a rule split at its entry asks: it consumes nothing either way.
				case Node.External { Stands: not null }:
					return Fragment.Nothing;

				case Node.External { UsesContext: true } external:
					throw new Unfollowed(
						$"'{external}', a recognizer that is handed the 'context', so that what it reads may differ each time it is asked",
						$"Read '{external}' outside the cycle, or with a recognizer that is not handed the 'context'.");

				// Whatever it reads, and nothing where it stands; one taken only where it moves reads something.
				case Node.External external:
					return Recognized("@" + external.Name, external.ToString(), FirstSets.First.All, !external.Moves, null);

				case Node.Repeat or Node.Counted when graph.Recoveries.ContainsKey(node):
					throw new Unfollowed(
						$"'{node}', a repetition that recovers, which reads past what it rejects",
						"Read the repetition that recovers outside the cycle.");

				// A turn that reads nothing is refused wherever a repetition is written (GRAM4001); held to here, since
				// turns that read nothing could be told apart only by counting them.
				case Node.Repeat { Max: not 1 } or Node.Counted when FirstSets.Nullable(node.Children.First(), graph):
					throw new Unfollowed(
						$"'{node}', a repetition whose turn may read nothing",
						"Make each turn of the repetition read something.");

				case Node.Counted counted:
					return Repeated(new Node.Repeat(counted.Body, 0, null));

				// A count wider than is written out even here (Repeated): the turns it must take, as many as are written
				// out, and then any number.
				case Node.Repeat { Max: > WrittenOut } wide:
				{
					var fragment = Fragment.Nothing;

					for (var turn = 0; turn < Math.Min(wide.Min, Unrolled); turn++)
						fragment = Then(fragment, Turn(wide.Body));

					return Then(fragment, Repeated(new Node.Repeat(wide.Body, 0, null)));
				}

				case Node.Call call:
					return Entered(call);

				case Node.Literal or Node.Element or Node.Sequence or Node.Choice or Node.Repeat or Node.Capture or Node.Marked or
					Node.Construct or Node.Bind or Node.Lookahead or Node.Guard or Node.Condition or Node.Reading or Node.Glue or
					Node.Empty or Node.Behind:
					return null;

				default:
					throw new Unfollowed($"'{node}'", "Write it with what the grammar itself reads.");
			}
		}

		/// <summary>
		/// A call where every part is followed: the rule it calls, whatever its size, and never one letter. A rule that
		/// calls itself has no end to follow it to.
		/// </summary>
		Fragment Entered(Node.Call call)
		{
			var called = call.Rule;

			if (call.Arguments.Count > 0)
				throw new Unfollowed($"'{call}', a rule called with arguments", "Call a rule without arguments there.");

			if (!context.Graph.Bodies.TryGetValue(called, out var body))
				throw new Unfollowed($"'{Written(called)}', a rule with nothing to read here", "Write what it reads in the grammar.");

			// A rule that is braces whole is one answer for one place, however it reads inside them.
			if (context.Kept && body is Node.Atomic braced && Settled(braced.Body))
				return Kept(braced, called);

			if (context.Graph.Calls.Recurses(called) || _inlining.Contains(called))
				throw new Unfollowed(
					$"'{Written(called)}', a rule that calls itself",
					$"Write '{Written(called)}' without the recursion — a repetition for a rule that calls itself — or keep one " +
					$"reading of it with braces, '{{ {Written(called)} }}', where it is called.");

			if (_inlining.Count > Deepest)
				throw new Exhausted();

			_inlining.Add(called);

			try
			{
				return Of(body);
			}
			finally
			{
				_inlining.Remove(called);
			}
		}

		/// <summary>A rule as the author wrote it: a rule a pass made is the one it was made from.</summary>
		string Written(RuleSymbol rule)
		{
			var origin = context.Graph.Origin(rule);

			return origin.Declaration?.Name ?? origin.Name;
		}

		/// <summary>
		/// Braces where every part is followed: one letter of their own, with what the group's last run took kept from
		/// what follows (<see cref="Braced"/>).
		/// </summary>
		/// <remarks>
		/// <para>
		/// Braces keep one reading of what they hold, whatever is read after them, so a group is one answer for one place
		/// as a recognizer is, and is read as one is: a letter two readings read alike where both come to it at that
		/// place, and held to standing where every reading comes to it (<see cref="Product.Crossed"/>). Unlike a
		/// recognizer's, what it begins with is known, and only a way that begins so can be mixed up with it. How it reads
		/// inside — in how many ways, how far a run in it could have gone — is nothing to the readings outside, which get
		/// the one it kept: <c>trivia = { (Spacing | Comment)* }</c> woven at a seam is one letter, twice at two seams
		/// that meet.
		/// </para>
		/// <para>
		/// Only where the group is settled (<see cref="Settled"/>); another is read as what it holds, which is no less
		/// than it reads.
		/// </para>
		/// </remarks>
		/// <param name="rule">The rule the group is the whole of, or holds a bare call of: the same answer wherever that rule is so read.</param>
		Fragment Kept(Node.Atomic atomic, RuleSymbol? rule)
		{
			var graph = context.Graph;

			if (!context.Kept || !Settled(atomic.Body))
				return Braced(Of(atomic.Body), atomic.Body);

			Braces++;

			// A repetition that recovers steps over a bad first element whatever it begins with.
			var first  = FirstSets.LedByRecovery(atomic.Body, graph) ? FirstSets.First.All : FirstSets.Of(atomic.Body, graph);
			var starts = first.Anything ? FirstSets.First.All : FirstSets.First.Chars(first.Ranges);
			var name   = rule is null ? Spelled(atomic) : $"'{Written(rule)}'";

			return Braced(
				Recognized((object?)rule ?? atomic, name, starts, FirstSets.MayStandStill(atomic.Body, graph), Begins(atomic)),
				atomic.Body);
		}

		/// <summary>
		/// Whether what braces hold answers the same wherever it is asked again at one place: nothing in it reads what was
		/// read before it, or what follows it. A guard, a back-reference and a count by a length written in the group see
		/// the captures and bindings around it (a rule it calls sees only its own); a hook under it may be handed the
		/// context; and a repetition that recovers ends where what follows it can be read.
		/// </summary>
		bool Settled(Node body)
		{
			foreach (var node in NodeWalk.Reading(body, context.Graph))
			{
				Charge(1);

				if (node is Node.Guard or Node.Same or Node.Counted || context.Unsettled(node))
					return false;
			}

			return true;
		}

		/// <summary>The rule a part is a bare call of, through what only names or builds it; null for any other part.</summary>
		static RuleSymbol? Bare(Node part)
		{
			while (true)
			{
				switch (part)
				{
					case Node.Capture(_, var held):    part = held; continue;
					case Node.Marked(var held, _):     part = held; continue;
					case Node.Construct(var held, _):  part = held; continue;
					case Node.Bind(_, var held, _):    part = held; continue;
					case Node.Sequence([var only]):    part = only; continue;

					case Node.Call(var called, { Count: 0 }):
						return called;

					default:
						return null;
				}
			}
		}

		/// <summary>
		/// One letter for something that answers once for a place and reads whatever it reads there: a recognizer of the
		/// host, or braces. Two readings read it alike only where both come to it at that place
		/// (<see cref="Product.Crossed"/>).
		/// </summary>
		/// <param name="key">What it is: the same for the same answer, wherever it is asked.</param>
		/// <param name="starts">What it begins with where it reads something; every character where that is not known.</param>
		/// <param name="stands">Whether it may read nothing.</param>
		/// <param name="begins">What it begins with where it always reads and that is known: what a look before it may refuse.</param>
		Fragment Recognized(object key, string name, FirstSets.First starts, bool stands, FirstSets.First? begins)
		{
			Opaque++;

			return Leaf(new Letter(null, context.Numbered(key), name, Begins: begins, Starts: starts, Stands: stands));
		}

		/// <summary>
		/// A sequence, where a look in front of an operand that is one class takes its characters
		/// out of what the operand begins with: <c>?!'\'' &amp; any</c> reads no quote.
		/// </summary>
		Fragment Sequence(IReadOnlyList<Node> parts)
		{
			var fragment = Fragment.Nothing;

			FirstSets.First? refused  = null;
			FirstSets.First? wanted   = null;
			FirstSets.First? notAfter = null;

			for (var at = 0; at < parts.Count; at++)
			{
				var part = parts[at];

				// Every operand charged, those that read nothing and are passed over too.
				Charge(1);

				switch (part)
				{
					// The trivia woven between two operands is a seam, GRAM4051's, and reads nothing
					// here, captured for the text a joined string gives between two pieces too. One the
					// author joined with `~` is no seam, and is read as any call is: `(trivia ~ 'a')*`
					// over `trivia = 'a'*` is `('a'* & 'a')*`. Where every part is followed, a seam is
					// read as the call it is.
					case Node.Call or Node.Capture when !context.Followed && Woven(part) is { } called && context.Seams.Contains(called) &&
						!(at > 0 && parts[at - 1] is Node.Glue) && !(at + 1 < parts.Count && parts[at + 1] is Node.Glue):
						continue;

					case Node.Behind(var test):
						notAfter = Joined(notAfter, FirstSets.OfElement(test));
						continue;

					case Node.Lookahead(false, var body) when OneClass(body) is { } one:
						refused = refused is null ? one : refused.Or(one);
						continue;

					case Node.Lookahead(true, var body) when Unwrapped(body) is Node.Lookahead(false, var inner) && OneClass(inner) is { } one:
						refused = refused is null ? one : refused.Or(one);
						continue;

					case Node.Lookahead(true, var body) when Begins(body) is { } one:
						wanted = wanted is null ? one : wanted.And(one);
						continue;

					case Node.Lookahead or Node.Glue or Node.Guard or Node.Condition or Node.Empty or Node.Reading or Node.Behind:
						continue;
				}

				var letters = Letters.Count;
				var edges   = Edges.Count;
				var next    = Of(part);

				if (notAfter is not null)
					Behind(next, letters, edges, notAfter);

				notAfter = null;

				if (refused is not null || wanted is not null)
				{
					Narrowed(next, letters, edges, refused, wanted);

					// Where the operand can read nothing, the look holds what follows it too.
					var held = Joined(refused, wanted is null ? null : Outside(wanted));

					Charge(next.Empty.Count);

					next = next with { Empty = [.. next.Empty.Select(route => (route.Ways, Joined(route.Refused, held)))] };
				}

				refused = null;
				wanted  = null;

				fragment = Then(fragment, next);
			}

			if (refused is not null || wanted is not null)
				fragment = Then(fragment, Fragment.Look(Joined(refused, wanted is null ? null : Outside(wanted))));

			return fragment;
		}

		/// <summary>The rule a part calls, through a capture of the call; null for any other part.</summary>
		static RuleSymbol? Woven(Node part)
		{
			if (part is Node.Capture(_, var held))
				part = held;

			return part is Node.Call(var called, _) ? called : null;
		}

		/// <summary>What a call to a rule without arguments stands for, through every such call: <c>eof</c> is a look.</summary>
		Node Unwrapped(Node node)
		{
			var seen = new HashSet<RuleSymbol>();

			while (node is Node.Call(var called, { Count: 0 }) && seen.Add(called) && context.Graph.Bodies.TryGetValue(called, out var body))
			{
				Charge(1);

				node = body;
			}

			return node;
		}

		/// <summary>
		/// A braced group that ends with a run of one class read to its end: what follows it cannot
		/// begin with that class, since the run would have taken it. <c>{ [^ '\n']* }</c> is
		/// followed by a line end or by nothing.
		/// </summary>
		/// <remarks>
		/// The group keeps its first reading, and the first reading of a run that nothing inside the braces is read after
		/// is its longest. Where every part is followed (<see cref="Context.Followed"/>) the run is looked for through a
		/// call and through braces inside these, which end the group as they end themselves; and where the group is then
		/// read as what it holds, the same is said of a group that read nothing at all.
		/// </remarks>
		Fragment Braced(Fragment opaque, Node body)
		{
			if (Ending(body, context.Followed) is not Node.Repeat { Max: null } run || OneClass(run.Body) is not { } taken)
				return opaque;

			Charge(opaque.Last.Count + opaque.Empty.Count);

			return opaque with
			{
				Last  = [.. opaque.Last.Select(end => (end.Letter, end.Ways, Joined(end.Refused, taken)))],
				Empty = [.. opaque.Empty.Select(route => (route.Ways, Joined(route.Refused, taken)))],
			};
		}

		/// <summary>What a group's last reading part is, through what only names or builds it, and where <paramref name="deep"/> through calls and braces too.</summary>
		Node Ending(Node body, bool deep)
		{
			var last    = body;
			var entered = new HashSet<RuleSymbol>();

			while (true)
			{
				switch (last)
				{
					case Node.Sequence(var parts) when parts.Count > 0:
						last = parts[parts.Count - 1];
						continue;

					case Node.Capture(_, var held):
						last = held;
						continue;

					case Node.Marked(var held, _):
						last = held;
						continue;

					case Node.Construct(var held, _):
						last = held;
						continue;

					case Node.Bind(_, var held, _):
						last = held;
						continue;

					case Node.Atomic(var held) when deep:
						last = held;
						continue;

					case Node.Call(var called, { Count: 0 }) when deep && entered.Add(called) && context.Graph.Bodies.TryGetValue(called, out var rule):
						Charge(1);

						last = rule;
						continue;
				}

				return last;
			}
		}

		/// <summary>
		/// Braces read as what they hold where that is exactly what they read, for a repetition's warning; null for any
		/// other braces, which stay one opaque letter (<see cref="Braced"/>).
		/// </summary>
		/// <remarks>
		/// <para>
		/// Braces keep the first reading of what they hold. Where that reads one way but for a run of one class at its
		/// end (<see cref="OneWay"/>), and always reads something, the first reading is the one whose run is longest:
		/// the group reads its text, and what follows it does not begin with the run's class. That is held on every step
		/// out of the letters the group ends with, other than the run's own going on (<see cref="Exits"/>), and not on
		/// the letter after it, which may be entered from elsewhere unheld. So every reading these braces have is a
		/// reading here and nothing more is: <c>T+</c> over <c>T = { ['a'..'z']+ } | any</c> reads <c>ab</c> as the braced
		/// run, or as <c>any</c> twice, and is told; <c>({ ['a'..'z']+ } &amp; any)+</c> reads every text one way, and is not.
		/// </para>
		/// <para>
		/// Over characters only: over kinds a group stays one letter.
		/// </para>
		/// </remarks>
		Fragment? Exact(Node body)
		{
			if (context.OverKinds || Full || !OneWay(body, last: true, []))
				return null;

			var letters = Letters.Count;
			var edges   = Edges.Count;
			var opaque  = Opaque;

			try
			{
				var read = Of(body);
				var at   = Letters.Count - 1;
				var run  = Ending(body, deep: true) is Node.Repeat { Max: null } loop ? OneClass(loop.Body) : null;

				// Every part characters, something read, and the run, where there is one, the last letter, going round.
				if (read.Empty.Count == 0 && Opaque == opaque && (run is null || Edges.Skip(edges).Any(edge => edge.From == at && edge.To == at)))
				{
					if (run is null)
						return read;

					Charge(read.Last.Count);

					var left = Outside(run);

					foreach (var (letter, _, _) in read.Last)
						Exits[letter] = (left, at);

					return read with { Last = [.. read.Last.Select(end => (end.Letter, end.Ways, Joined(end.Refused, run)))] };
				}
			}
			catch (Overlong)
			{
				// Past the letters a call written out may add: one letter, as it was.
			}

			Truncate(letters);
			Edges.RemoveRange(edges, Edges.Count - edges);
			Opaque = opaque;

			return null;
		}

		/// <summary>
		/// Whether a part reads one text in one way wherever it is asked: literals, classes that do not ask the host,
		/// and calls of rules that are such, one after another, with one run of one character or class where it is the
		/// last thing read. A rule called twice is not looked into twice, and is no such part.
		/// </summary>
		bool OneWay(Node node, bool last, HashSet<RuleSymbol> entered)
		{
			switch (node)
			{
				case Node.Literal { Text.Length: > 0 }:
				case Node.Element { References.Count: 0 }:
				case Node.Glue:
					return true;

				case Node.Sequence(var parts):
				{
					for (var i = 0; i < parts.Count; i++)
						if (!OneWay(parts[i], last && i == parts.Count - 1, entered))
							return false;

					return parts.Count > 0;
				}

				case Node.Capture(_, var held):    return OneWay(held, last, entered);
				case Node.Marked(var held, _):     return OneWay(held, last, entered);
				case Node.Construct(var held, _):  return OneWay(held, last, entered);
				case Node.Bind(_, var held, _):    return OneWay(held, last, entered);

				// A turn that may take more than it must, read here as `+`, would read texts the run cannot.
				case Node.Repeat { Max: null, Min: <= 1 } run:
					return last && run.Body is Node.Element { References.Count: 0 } or Node.Literal { Text.Length: 1, IgnoreCase: false };

				case Node.Call(var called, { Count: 0 }):
					return
						!context.Graph.Calls.Recurses(called) && !context.Seams.Contains(called) && entered.Add(called) &&
						context.Graph.Bodies.TryGetValue(called, out var rule) && OneWay(rule, last, entered);

				default:
					return false;
			}
		}

		/// <summary>Every character a set does not hold.</summary>
		static FirstSets.First Outside(FirstSets.First set)
		{
			return FirstSets.First.Chars(FirstSets.Complement(set.Ranges));
		}

		/// <summary>What two looks at one place refuse together.</summary>
		static FirstSets.First? Joined(FirstSets.First? one, FirstSets.First? other)
		{
			return one is null ? other : other is null ? one : one.Or(other);
		}

		/// <summary>Whether a look refuses every character a letter reads, so that it cannot follow.</summary>
		bool Blocked(FirstSets.First? refused, int letter)
		{
			if (refused is null)
				return false;

			return (Letters[letter].Reads ?? Letters[letter].Begins) is { } reads
				? refused.Covers(reads)
				: refused.Covers(FirstSets.First.Chars([CharRange.All]));
		}

		/// <summary>One more way to read nothing, counted with the others held to the same look.</summary>
		void Merge(List<(int Ways, FirstSets.First? Refused)> routes, int ways, FirstSets.First? refused)
		{
			Charge(routes.Count + 1);

			for (var i = 0; i < routes.Count; i++)
				if (routes[i].Refused is null ? refused is null : refused is not null && FirstSets.Same(routes[i].Refused!, refused))
				{
					routes[i] = (Ways(routes[i].Ways + ways), refused);

					return;
				}

			routes.Add((ways, refused));
		}

		/// <summary>
		/// The letters an operand begins with, narrowed to what the looks in front of it let
		/// through; only those the operand itself never comes back to, where the look still holds.
		/// </summary>
		void Narrowed(Fragment next, int letters, int edges, FirstSets.First? refused, FirstSets.First? wanted)
		{
			Charge(Edges.Count - edges + next.First.Count);

			var returned = new HashSet<int>();

			for (var i = edges; i < Edges.Count; i++)
				returned.Add(Edges[i].To);

			foreach (var (at, _) in next.First)
			{
				if (at < letters || returned.Contains(at) || Letters[at].Reads is not { } reads)
					continue;

				if (refused is not null)
					reads = reads.And(Outside(refused));

				if (wanted is not null)
					reads = reads.And(wanted);

				Letters[at] = Letters[at] with { Reads = reads };
			}
		}

		/// <summary>
		/// The characters a positive look's body must begin with, where they are known and it
		/// cannot read nothing: what may stand next is one of them.
		/// </summary>
		FirstSets.First? Begins(Node body)
		{
			if (FirstSets.Nullable(body, context.Graph))
				return null;

			// A repetition that recovers steps over a bad first element whatever it begins with.
			if (context.Followed && FirstSets.LedByRecovery(body, context.Graph))
				return null;

			var first = FirstSets.Of(body, context.Graph);

			return first.IsKnown ? FirstSets.First.Chars(first.Ranges) : null;
		}

		/// <summary>The letters an operand begins with, held to what may not stand before them.</summary>
		void Behind(Fragment next, int letters, int edges, FirstSets.First notAfter)
		{
			Charge(Edges.Count - edges + next.First.Count);

			var returned = new HashSet<int>();

			for (var i = edges; i < Edges.Count; i++)
				returned.Add(Edges[i].To);

			foreach (var (at, _) in next.First)
				if (at >= letters && !returned.Contains(at))
					Letters[at] = Letters[at] with { NotAfter = notAfter };
		}

		/// <summary>The characters a look asks about, where it is one class: a class, a character, or a choice of them, at most <c>any</c> after it.</summary>
		FirstSets.First? OneClass(Node body)
		{
			Charge(1);

			switch (body)
			{
				case Node.Element { References.Count: 0 } element:
					return FirstSets.OfElement(element);

				case Node.Literal { Text.Length: 1 } literal:
					return literal.IgnoreCase
						? FirstSets.First.Chars(CaseFold.Ranges(literal.Text[0]))
						: FirstSets.First.Chars([new CharRange(literal.Text[0], literal.Text[0])]);

				case Node.Sequence(var parts):
				{
					var reading = parts.Where(static part => part is not Node.Glue).ToArray();

					// With `any` after it a look asks for two characters, and holds at the last one of the input whatever
					// that is: taken for the class alone unless every part is followed.
					return reading.Length == 1 ? OneClass(reading[0]) :
						reading.Length == 2 && !context.Followed && reading[1] is Node.Call({ IsBuiltIn: true, Name: "any" }, _) ? OneClass(reading[0]) :
						null;
				}

				case Node.Call({ IsBuiltIn: true, Name: "any" }, _):
					return FirstSets.First.Chars([CharRange.All]);

				// A rule that is one class, called: what it is, unless it is one of those being read.
				// Kept once known, for every repetition of the grammar: a rule reached by many paths
				// is asked once. An answer cut short by the path or the depth is not kept.
				case Node.Call(var called, { Count: 0 }) when context.Graph.Bodies.TryGetValue(called, out var rule):
				{
					if (context.Classes.TryGetValue(called, out var known))
						return known;

					if (_inlining.Contains(called) || _inlining.Count > Deepest)
					{
						_cuts++;

						return null;
					}

					var cuts = _cuts;

					_inlining.Add(called);

					var one = OneClass(rule);

					_inlining.Remove(called);

					if (one is not null || _cuts == cuts)
						context.Classes[called] = one;

					return one;
				}

				case Node.Choice { Selection: null } choice:
				{
					var all = FirstSets.First.None;

					foreach (var alternative in choice.Nodes)
					{
						if (OneClass(alternative) is not { } one)
							return null;

						all = all.Or(one);
					}

					return all;
				}

				default:
					return null;
			}
		}

		Fragment Called(Node.Call call)
		{
			var graph  = context.Graph;
			var called = call.Rule;

			// Past the calls a walk follows, one letter: a chain of thousands of calls that read
			// nothing would otherwise be followed one frame each. A rule that calls itself is written
			// out once, and a call in it to a rule that calls itself is the letter, unless the build
			// writes that call out a level further (Judge), in the room the first level left; inside
			// it, a call that does not fit is the letter. What the automaton reads is then some of
			// what the rule reads, each way the parser reads it, so that two ways found are two the
			// parser has. `'{' & (Braces | any)* & '}'` read once holds `'{' '}'`, which `any` reads
			// too; a declaration repeated holds its type, and the names in it. Not the whole cycle:
			// a tower of expressions written out rule by rule is past every budget, and a call back
			// into a rule being written out is the letter.
			var recursive = graph.Calls.Recurses(called);
			var deeper    = recursive && _cycles > 0;

			if (call.Arguments.Count > 0 || !graph.Bodies.TryGetValue(called, out var body) ||
				_inlining.Contains(called) || _inlining.Count > Deepest ||
				context.OverKinds && !called.IsBuiltIn && !called.GivesBack)
				return Opaqued(called, called.Name, call);

			// Numbered in the order the first level meets them, which every build of it shares.
			var cut = deeper && _further == 0 ? _met++ : -1;

			// Braces a level further are the letter, as they were: what they hold is not written out there.
			if (deeper && (body is Node.Atomic || cut >= 0 && expanded?.Contains(cut) != true))
				return Opaqued(called, called.Name, call, cut);

			if (body is Node.Atomic(var braced))
				return Exact(braced) ?? Braced(Opaqued(called, called.Name, call), braced);

			if (cut < 0 && Full)
				return Opaqued(called, called.Name, call);

			// Inlined, and taken back if it does not fit: a call a level further only to its letter,
			// in the room it was given, so that the first level reads what it read without it.
			var letters = Letters.Count;
			var edges   = Edges.Count;
			var opaque  = Opaque;

			_inlining.Add(called);
			_attempts++;
			_cycles  += recursive ? 1 : 0;
			_further += cut >= 0 ? 1 : 0;

			try
			{
				return Of(body);
			}
			catch (Overlong)
			{
				// Taken back below: the innermost call being written out is the one that does not
				// fit, and every call begins below the letters a call may reach.
			}
			finally
			{
				_inlining.Remove(called);
				_attempts--;
				_cycles  -= recursive ? 1 : 0;
				_further -= cut >= 0 ? 1 : 0;
			}

			Truncate(letters);
			Edges.RemoveRange(edges, Edges.Count - edges);
			Opaque = opaque;

			return Opaqued(called, called.Name, call, cut);
		}

		Fragment Repeated(Node.Repeat repeat)
		{
			var (body, min, max) = (repeat.Body, repeat.Min, repeat.Max);

			if (max == 0)
				return Fragment.Nothing;

			// Too wide to write out, and not a run that may go on: one opaque letter, which is the
			// side that tells too little. `any{4096}` repeated cuts one way. Where every part is
			// followed a wider count is written out, since turn by turn it reads exactly what it reads.
			if (max is > Unrolled && !(context.Followed && max <= WrittenOut))
				return Opaqued(repeat, repeat.ToString(), repeat);

			// Written out turn by turn, where it is narrow: `X{2,3}` is `X & X & X?`.
			if (max is { } most)
			{
				var fragment = Fragment.Nothing;

				for (var turn = 0; turn < min; turn++)
					fragment = Then(fragment, Turn(body));

				// The optional turns nest, each one only after the one before: `(X & X?)?`.
				var optional = Fragment.Nothing;

				for (var turn = min; turn < most; turn++)
				{
					var one = Turn(body);

					optional = Then(one, optional);

					Charge(optional.Empty.Count);

					var empty = new List<(int, FirstSets.First?)>(optional.Empty);

					Merge(empty, 1, null);

					optional = optional with { Empty = empty };
				}

				return Then(fragment, optional);
			}

			// An unbounded repetition: the end of a turn leads back to its beginning. A turn that
			// reads nothing ends it, so an empty turn is not another way round.
			var turns = Turn(body);

			Link(turns.Last, turns.First);

			if (min > 0)
				return turns;

			var none = new List<(int, FirstSets.First?)>(turns.Empty);

			Merge(none, 1, null);

			return turns with { Empty = none };
		}

		/// <summary>
		/// One turn of a repetition: a body the emitter writes as one test of a character is one
		/// letter, however many alternatives it has.
		/// </summary>
		Fragment Turn(Node body)
		{
			return context.OneCharacter(body, Step) && Union(body) is { } reads
				? Leaf(new Letter(reads, -1, ""))
				: Of(body);
		}

		/// <summary>One node of a walk visited, charged to the budget.</summary>
		bool Step()
		{
			Charge(1);

			return true;
		}

		/// <summary>
		/// The characters a body that is one test reads, or null where some of them are the host's
		/// to know: walked with a stack of its own, each rule's body once, every node charged.
		/// </summary>
		FirstSets.First? Union(Node body)
		{
			var all     = FirstSets.First.None;
			var pending = new Stack<Node>();
			var entered = new HashSet<RuleSymbol>();

			pending.Push(body);

			while (pending.Count > 0)
			{
				Charge(1);

				switch (pending.Pop())
				{
					case Node.Element { References.Count: 0 } element:
						all = all.Or(FirstSets.OfElement(element));
						break;

					case Node.Literal { Text.Length: 1 } literal:
						all = all.Or(FirstSets.First.Chars([new CharRange(literal.Text[0], literal.Text[0])]));
						break;

					case Node.Call(var called, _) when context.Graph.Bodies.TryGetValue(called, out var inlined):
						if (entered.Add(called))
							pending.Push(inlined);

						break;

					case Node.Sequence([var only]):
						pending.Push(only);
						break;

					case Node.Choice(var alternatives):
						foreach (var alternative in alternatives)
							pending.Push(alternative);

						break;

					default:
						return null;
				}
			}

			return all;
		}

		Fragment Then(Fragment before, Fragment after)
		{
			Charge(
				before.First.Count + after.Last.Count +
				before.Empty.Count * (after.First.Count + after.Empty.Count) + after.Empty.Count * before.Last.Count);

			Link(before.Last, after.First);

			var first = new List<(int, int)>(before.First);
			var last  = new List<(int, int, FirstSets.First?)>(after.Last);
			var empty = new List<(int, FirstSets.First?)>();

			foreach (var (ways, refused) in before.Empty)
				foreach (var (letter, more) in after.First)
					if (!Blocked(refused, letter))
						first.Add((letter, Ways(ways * more)));

			foreach (var (ways, refused) in after.Empty)
				foreach (var (letter, more, held) in before.Last)
					last.Add((letter, Ways(ways * more), Joined(held, refused)));

			foreach (var (ways, refused) in before.Empty)
				foreach (var (more, held) in after.Empty)
					Merge(empty, Ways(ways * more), Joined(refused, held));

			return new Fragment(first, last, empty);
		}

		void Link(IReadOnlyList<(int Letter, int Ways, FirstSets.First? Refused)> from, IReadOnlyList<(int Letter, int Ways)> to)
		{
			Charge(from.Count * to.Count);

			foreach (var (one, ways, refused) in from)
				foreach (var (other, more) in to)
					if (!Blocked(refused, other) && !(Letters[other].NotAfter is { } notAfter && Letters[one].Reads is { } reads && notAfter.Covers(reads)))
						Edges.Add((one, other, Ways(ways * more)));
		}

		Fragment Leaf(Letter letter)
		{
			Charge(1);

			// Past the letters a repetition may have, it is not told; past those a call written out
			// may add, the call is one letter instead (Called).
			if (Letters.Count >= Longest)
				throw new Exhausted();

			if (_attempts > 0 && Full)
				throw new Overlong();

			// A letter that reads nothing at all can never be read: trimmed here, before the product.
			if (letter.Reads is { Nothing: true })
				return Fragment.Never;

			Letters.Add(letter with { Further = _further > 0 });

			_deep += _further > 0 ? 1 : 0;

			var at = Letters.Count - 1;

			return new Fragment([(at, 1)], [(at, 1, null)], []);
		}

		/// <summary>
		/// One letter for something read whole: it overlaps only itself, and what it begins with,
		/// where that is known, holds what a look or a braced run before it lets stand there.
		/// </summary>
		Fragment Opaqued(object key, string name, Node node, int cut = -1)
		{
			Opaque++;

			return Leaf(new Letter(null, context.Numbered(key), name, Begins: Begins(node), Cut: cut));
		}

		/// <summary>The letters from <paramref name="letters"/> on taken back, those of a level further counted out.</summary>
		void Truncate(int letters)
		{
			for (var at = letters; at < Letters.Count; at++)
				_deep -= Letters[at].Further ? 1 : 0;

			Letters.RemoveRange(letters, Letters.Count - letters);
		}

		/// <summary>Two ways is all the question needs: one, or more than one.</summary>
		static int Ways(int ways)
		{
			return ways > 2 ? 2 : ways;
		}
	}

	/// <summary>The product of a repetition's trimmed automaton with itself, and what it shows.</summary>
	sealed partial class Product
	{
		readonly Automaton                 _automaton;
		readonly Context                   _context;
		readonly int                       _count;
		readonly bool[]                    _final;
		readonly List<(int To, int Ways)>[] _next;

		readonly Dictionary<long, int> _index  = [];
		readonly List<(int One, int Other)> _pairs = [];
		readonly List<List<(int To, bool Twice)>> _edges = [];

		sbyte[]? _overlap;

		/// <summary>
		/// The calls cut at the first level (<see cref="Letter.Cut"/>) whose letter two readings stood on at once beside
		/// another that reads what it may begin with: written out, the two might go on alike where they did not, or part
		/// where they went on as one letter.
		/// </summary>
		public HashSet<int> Implicated { get; } = [];

		int[]? _component;
		bool[]? _exponential;

		public Product(Automaton automaton, Fragment loop, Context context)
		{
			_automaton = automaton;
			_context   = context;
			_count     = automaton.Letters.Count;
			_final     = new bool[_count];
			_next      = new List<(int, int)>[_count];

			for (var i = 0; i < _count; i++)
				_next[i] = [];

			var ways = new Dictionary<long, int>();

			foreach (var (from, to, count) in automaton.Edges)
				Add(ways, from, to, count);

			foreach (var (letter, count) in loop.First)
				Add(ways, 0, letter, count);

			foreach (var (letter, _, _) in loop.Last)
				_final[letter] = true;

			if (loop.Empty.Count > 0)
				_final[0] = true;

			var useful = Useful(ways);

			foreach (var pair in ways)
			{
				var from = (int)(pair.Key / _count);
				var to   = (int)(pair.Key % _count);

				if (useful[from] && useful[to])
					_next[from].Add((to, pair.Value));
			}
		}

		void Add(Dictionary<long, int> ways, int from, int to, int count)
		{
			var key = (long)from * _count + to;

			ways[key] = Math.Min(2, (ways.TryGetValue(key, out var already) ? already : 0) + count);
		}

		/// <summary>The letters reached from the start that reach an end: the trimmed automaton.</summary>
		bool[] Useful(Dictionary<long, int> ways)
		{
			var forward  = new List<int>[_count];
			var backward = new List<int>[_count];

			for (var i = 0; i < _count; i++)
			{
				forward[i]  = [];
				backward[i] = [];
			}

			foreach (var key in ways.Keys)
			{
				var from = (int)(key / _count);
				var to   = (int)(key % _count);

				// A letter a look narrowed to nothing is never read, and nothing is reached past it.
				if (_automaton.Letters[from].Reads is { Nothing: true } || _automaton.Letters[to].Reads is { Nothing: true })
					continue;

				forward[from].Add(to);
				backward[to].Add(from);
			}

			var reached = Reach(forward, [0]);
			var ending  = Reach(backward, Enumerable.Range(0, _count).Where(i => _final[i]));
			var useful  = new bool[_count];

			for (var i = 0; i < _count; i++)
				useful[i] = reached[i] && ending[i];

			return useful;
		}

		bool[] Reach(List<int>[] edges, IEnumerable<int> from)
		{
			var seen    = new bool[_count];
			var pending = new Stack<int>();

			foreach (var start in from)
				if (!seen[start])
				{
					seen[start] = true;
					pending.Push(start);
				}

			while (pending.Count > 0)
				foreach (var next in edges[pending.Pop()])
					if (!seen[next])
					{
						seen[next] = true;
						pending.Push(next);
					}

			return seen;
		}

		bool Overlap(int one, int other)
		{
			_overlap ??= new sbyte[_count * _count];

			var at = one * _count + other;

			if (_overlap[at] != 0)
				return _overlap[at] > 0;

			var a = _automaton.Letters[one];
			var b = _automaton.Letters[other];

			var overlaps = a.Reads is null || b.Reads is null
				? a.Opaque == b.Opaque
				: a.Reads.Overlaps(b.Reads);

			_overlap[at] = overlaps ? (sbyte)1 : (sbyte)-1;

			return overlaps;
		}

		/// <summary>
		/// Whether two letters, one of them a rule cut short, might read alike were it written out: they are one rule, or
		/// what the other reads, or begins with, may be what it begins with.
		/// </summary>
		void Implicate(int one, int other)
		{
			foreach (var at in new[] { one, other })
				if (_automaton.Letters[at].Cut is var cut and >= 0)
					Implicated.Add(cut);
		}

		bool Hidden(int one, int other)
		{
			var a = _automaton.Letters[one];
			var b = _automaton.Letters[other];

			return (a.Cut >= 0 || b.Cut >= 0) &&
				(a.Opaque == b.Opaque || (a.Reads ?? a.Begins) is not { } reads || (b.Reads ?? b.Begins) is not { } more || reads.Overlaps(more));
		}

		/// <summary>
		/// Whether two steps that read a character in common still do where one leaves braces read as what they hold:
		/// it reads only what their run left (<see cref="Automaton.Exits"/>).
		/// </summary>
		bool Leaves(int one, int next, int other, int more)
		{
			if (_automaton.Exits.Count == 0 || !_automaton.Exits.ContainsKey(one) && !_automaton.Exits.ContainsKey(other))
				return true;

			return Entered(one, next).Reads is not { } a || Entered(other, more).Reads is not { } b || a.Overlaps(b);
		}

		/// <summary>A letter as a step from another reads it: what braces read exactly left, where the step leaves them.</summary>
		Letter Entered(int from, int to)
		{
			var letter = _automaton.Letters[to];

			return _automaton.Exits.TryGetValue(from, out var exit) && to != exit.Run && letter.Reads is { } reads
				? letter with { Reads = reads.And(exit.Left) }
				: letter;
		}

		int Pair(int one, int other, Queue<int> pending)
		{
			var key = (long)one * _count + other;

			if (_index.TryGetValue(key, out var at))
				return at;

			at = _pairs.Count;

			_index[key] = at;
			_pairs.Add((one, other));
			_edges.Add([]);
			pending.Enqueue(at);

			return at;
		}

		/// <summary>Every pair reached from the start; false where that was past the budget.</summary>
		public bool Explore()
		{
			var pending = new Queue<int>();
			var asked   = 0;

			Pair(0, 0, pending);

			while (pending.Count > 0)
			{
				var at           = pending.Dequeue();
				var (one, other) = _pairs[at];

				foreach (var (next, ways) in _next[one])
					foreach (var (more, moreWays) in _next[other])
					{
						if (++asked > Budget)
						{
							_context.Count(asked);

							return false;
						}

						if (next != more && Hidden(next, more))
							Implicate(next, more);

						if (!Overlap(next, more) || !Leaves(one, next, other, more))
							continue;

						// The same edge taken by both is one path, unless the automaton offers it twice.
						var twice = one == other && next == more && ways > 1;

						_edges[at].Add((Pair(next, more, pending), twice));
					}
			}

			_context.Count(asked);

			Components();

			return true;
		}

		/// <summary>Tarjan's components, without recursion, and which of them prove two paths round.</summary>
		void Components()
		{
			var count     = _pairs.Count;
			var index     = new int[count];
			var low       = new int[count];
			var onStack   = new bool[count];
			var stack     = new Stack<int>();
			var component = new int[count];
			var next      = 1;
			var found     = 0;

			for (var start = 0; start < count; start++)
			{
				if (index[start] != 0)
					continue;

				var work = new Stack<(int Node, int At)>();

				index[start] = low[start] = next++;
				stack.Push(start);
				onStack[start] = true;
				work.Push((start, 0));

				while (work.Count > 0)
				{
					var (node, at) = work.Pop();

					if (at < _edges[node].Count)
					{
						work.Push((node, at + 1));

						var to = _edges[node][at].To;

						if (index[to] == 0)
						{
							index[to] = low[to] = next++;
							stack.Push(to);
							onStack[to] = true;
							work.Push((to, 0));
						}
						else if (onStack[to])
							low[node] = Math.Min(low[node], index[to]);

						continue;
					}

					if (low[node] == index[node])
					{
						int member;

						do
						{
							member = stack.Pop();
							onStack[member] = false;
							component[member] = found;
						}
						while (member != node);

						found++;
					}

					if (work.Count > 0)
					{
						var parent = work.Peek().Node;

						low[parent] = Math.Min(low[parent], low[node]);
					}
				}
			}

			var same      = new bool[found];
			var different = new bool[found];
			var twice     = new bool[found];

			for (var at = 0; at < count; at++)
			{
				var (one, other) = _pairs[at];

				if (one == other)
					same[component[at]] = true;
				else
					different[component[at]] = true;

				foreach (var (to, both) in _edges[at])
					if (both && component[to] == component[at])
						twice[component[at]] = true;
			}

			_component   = component;
			_exponential = new bool[found];

			for (var i = 0; i < found; i++)
				_exponential[i] = same[i] && different[i] || twice[i];
		}

		/// <summary>
		/// The shortest text read from the start to the end of a turn on two paths, one of them
		/// round the cycle that makes it exponential; null where there is no such cycle.
		/// </summary>
		/// <param name="text">The same as characters, where each of its letters is characters.</param>
		public string? Witness(out string? text)
		{
			text = null;

			if (_component is null || _exponential is null || !_exponential.Any(static one => one))
				return null;

			// A path through the pairs, with whether it has yet gone round the exponential part.
			var count   = _pairs.Count;
			var parent  = new int[2 * count];
			var seen    = new bool[2 * count];
			var pending = new Queue<int>();

			seen[0] = true;
			parent[0] = -1;
			pending.Enqueue(0);

			while (pending.Count > 0)
			{
				var state       = pending.Dequeue();
				var at          = state % count;
				var apart       = state >= count;
				var (one, other) = _pairs[at];

				if (apart && _final[one] && _final[other])
					return Spelled(state, parent, out text);

				foreach (var (to, both) in _edges[at])
				{
					// Two readings part on the way into the exponential part as well as inside it:
					// `((X | Y) & 'z')*` reads `'x' 'z'` two ways on its first turn.
					var inside = _exponential[_component[to]];
					var parted = apart || inside && (both || _pairs[to].One != _pairs[to].Other);
					var next   = to + (parted ? count : 0);

					if (seen[next])
						continue;

					seen[next] = true;
					parent[next] = state;
					pending.Enqueue(next);
				}
			}

			return "…";
		}

		/// <summary>The letters of a path through the pairs, each as the step into it reads it; and as characters, where each is.</summary>
		string Spelled(int state, int[] parent, out string? text)
		{
			var count   = _pairs.Count;
			var letters = new List<string>();
			var sample  = new List<char>();
			var known   = true;

			for (var at = state; parent[at] >= 0; at = parent[at])
			{
				var (one, other)  = _pairs[at % count];
				var (from, along) = _pairs[parent[at] % count];
				var (read, again) = (Entered(from, one), Entered(along, other));

				letters.Add(_context.Spelled(read, again));

				if (_context.Sample(read, again) is { } item)
					sample.Add(item);
				else
					known = false;
			}

			letters.Reverse();
			sample.Reverse();

			text = known ? string.Concat(sample) : null;

			var written = string.Join(" ", letters);

			if (written.Length <= Widest)
				return written;

			var cut = written.LastIndexOf(' ', Widest);

			return (cut > 0 ? written.Substring(0, cut) : written.Substring(0, Widest)) + " …";
		}
	}
}
