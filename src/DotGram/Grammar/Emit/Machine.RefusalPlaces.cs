using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;

namespace DotGram.Grammar.Emit;

sealed partial class Machine
{
	RefusalPlaces? _refusalPlaces;

	/// <summary>
	/// The places of the grammar a refusal can be recorded at and the facts every machine words a refusal by
	/// (<see cref="Plan.RefusalPlaces"/>), worked out of the graph once.
	/// </summary>
	/// <remarks>
	/// What a place names is what the reader's places name (<see cref="ReaderDisplays"/>, <see cref="LexemeSaid"/>,
	/// <see cref="Guarded"/>, <see cref="Spoken"/>), and which rules read one lexeme is <see cref="ReadsOneLexeme"/>: the
	/// facts are the grammar's, asked as every machine asks them, so that one rule words a refusal however the parser
	/// was written.
	/// </remarks>
	internal RefusalPlaces RefusalPlaces()
	{
		return _refusalPlaces ??= new RefusalPlacesOf(this).Places();
	}

	/// <summary>The walk that works <see cref="RefusalPlaces"/> out.</summary>
	sealed class RefusalPlacesOf(Machine machine)
	{
		readonly RecognitionGraph _graph = machine._graph;

		readonly List<RefusalPlace> _places = [];

		readonly Dictionary<Node, RefusalPlace> _byNode = new(NodeIdentity.Instance);

		HashSet<RuleSymbol> _beginNothing = [];

		long _steps;

		public RefusalPlaces Places()
		{
			_beginNothing = BeginNothing();

			// The end of the input wanted after a published rule: every publication's, numbered last.
			_places.Add(new RefusalPlace(0, null, RefusalPlaceKind.End, ["eof"], false));

			// The publications in an order of their own names, so that the identities of the places do not follow the
			// order the compilation lists files or attributes in; each numbers the places by its own walk.
			var publications = _graph.Publications
				.OrderBy(static one => one.MethodName, StringComparer.Ordinal)
				.ThenBy(static one => one.Kind)
				.ToList();
			var walks   = new Dictionary<Publication, List<RefusalPlace>>();
			var numbers = new Dictionary<Publication, IReadOnlyList<int>>();
			var scopes  = new Dictionary<Node, LexemeScope>(NodeIdentity.Instance);

			foreach (var publication in publications)
				walks[publication] = Walk(publication);

			foreach (var publication in publications)
			{
				var walked   = walks[publication];
				var numbered = Enumerable.Repeat(-1, _places.Count).ToArray();

				for (var i = 0; i < walked.Count; i++)
					numbered[walked[i].ID] = i;

				numbered[0] = walked.Count;
				numbers[publication] = numbered;

				Scopes(publication, scopes);
			}

			var turns = new Dictionary<Node, IReadOnlyList<RefusalPlace>>(NodeIdentity.Instance);

			foreach (var body in _graph.Bodies.Values)
				foreach (var node in NodeWalk.Descendants(body))
				{
					var turn = node switch
					{
						Node.Repeat repeat   => repeat.Body,
						Node.Counted counted => counted.Body,
						_                    => null,
					};

					if (turn is null || turns.ContainsKey(_graph.Original(node)))
						continue;

					var begun = new List<RefusalPlace>();

					Begin(turn, begun, []);

					turns[_graph.Original(node)] = [.. begun.Distinct()];
				}

			return new RefusalPlaces(_places, _byNode, numbers, turns, scopes, _beginNothing) { BeginNothingSteps = _steps };
		}

		/// <summary>
		/// One publication's places in the order of its walk: its trivia, then its rule's body as written; a called rule's
		/// body where the walk first reaches it, each body once, each call a place of its own.
		/// </summary>
		List<RefusalPlace> Walk(Publication publication)
		{
			var walked  = new List<RefusalPlace>();
			var seen    = new HashSet<RefusalPlace>();
			var visited = new HashSet<RuleSymbol> { publication.Rule };
			var pending = new Stack<Node>();

			if (_graph.Trivia.TryGetValue(publication.Rule, out var trivia))
				Visit(trivia);

			Visit(_graph.Bodies[publication.Rule]);

			return walked;

			// A walk as deep as the grammar nests, kept on a stack of its own (DeepStack would do as well; this is cheaper).
			void Visit(Node top)
			{
				pending.Push(top);

				while (pending.Count > 0)
				{
					var node = pending.Pop();

					if (Place(node) is { } place && seen.Add(place))
						walked.Add(place);

					var children = node.Children.ToList();

					for (var i = children.Count - 1; i >= 0; i--)
						pending.Push(children[i]);

					// The called body comes before the call's own arguments and before the rest of the calling body.
					if (node is Node.Call(var called, _) && visited.Add(called) && _graph.Bodies.TryGetValue(called, out var body))
						pending.Push(body);
				}
			}
		}

		/// <summary>The place a node is, made the first time it is asked for; null where it can record nothing.</summary>
		RefusalPlace? Place(Node node)
		{
			if (node is not (Node.Literal { Text.Length: > 0 } or Node.Element or Node.Guard or Node.Call or Node.Lookahead { IsPositive: false }))
				return null;

			var original = _graph.Original(node);

			if (_byNode.TryGetValue(original, out var known))
				return known;

			var place = original switch
			{
				Node.Literal literal => new RefusalPlace(_places.Count, original, RefusalPlaceKind.Literal, machine.ReaderDisplays(literal), Spacing(literal)),
				Node.Element element => new RefusalPlace(_places.Count, original, RefusalPlaceKind.Class, machine.ReaderDisplays(element), Spacing(element)),
				Node.Guard guard     => new RefusalPlace(_places.Count, original, RefusalPlaceKind.Guard, [Guarded(guard)], false),

				// `?!any` is the end of the input written out; any other negative look names nothing where it refuses.
				Node.Lookahead(_, var looked) when IsAny(looked, _graph.Segmented) => new RefusalPlace(_places.Count, original, RefusalPlaceKind.End, ["eof"], false),
				Node.Lookahead                                                     => new RefusalPlace(_places.Count, original, RefusalPlaceKind.Silent, [], false),

				Node.Call call => Called(call, _places.Count),
				_              => throw new InvalidOperationException($"{original.GetType().Name} is no place"),
			};

			_places.Add(place);
			_byNode[original] = place;

			return place;
		}

		RefusalPlace Called(Node.Call call, int id)
		{
			var rule = call.Rule;

			if (rule.IsBuiltIn && rule.Name == "eof")
				return new RefusalPlace(id, call, RefusalPlaceKind.End, ["eof"], false);

			// A rule that can begin nothing is never named, whatever it is.
			if (_beginNothing.Contains(rule) || call.Arguments.Count > 0)
				return new RefusalPlace(id, call, RefusalPlaceKind.Call, [], false);

			// A rule's own words are the whole answer, a lexeme's included.
			if (machine.SaysOf(rule) is { } said)
				return new RefusalPlace(id, call, RefusalPlaceKind.Words, [Spoken(said)], false);

			if (machine.ReadsOneLexeme(rule))
				return new RefusalPlace(id, call, RefusalPlaceKind.Lexeme, machine.LexemeSaid(call, rule), BeginsWithSpacing(rule));

			return new RefusalPlace(id, call, RefusalPlaceKind.Call, [], false);
		}

		/// <summary>
		/// Adds to <paramref name="begun"/> the places an attempt of <paramref name="node"/> records where it begins, and
		/// answers whether it can match nothing, so that what follows it records there too.
		/// </summary>
		/// <param name="entered">The rules already gone into, whose places are added, and which are not gone into again.</param>
		bool Begin(Node node, List<RefusalPlace> begun, HashSet<RuleSymbol> entered)
		{
			// Follows the body and the bodies it calls, so it is as deep as the grammar nests (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Begin(node, begun, entered));

			switch (node)
			{
				case Node.Literal { Text.Length: 0 }:
					return true;

				case Node.Literal or Node.Element:
					begun.Add(Place(node)!);

					return false;

				case Node.Guard guard:
				{
					var constant = guard.Text.Trim('(', ')', ' ');

					if (constant != "true")
						begun.Add(Place(node)!);

					return constant != "false";
				}

				// A negative look records its place where it refuses, naming nothing but the end of the input.
				case Node.Lookahead { IsPositive: false }:
					begun.Add(Place(node)!);

					return true;

				// A positive look records what it looks for where it began, and holds or not.
				case Node.Lookahead(_, var looked):
					Begin(looked, begun, entered);

					return true;

				case Node.Sequence(var parts):
					foreach (var part in parts)
						if (!Begin(part, begun, entered))
							return false;

					return true;

				case Node.Choice choice:
				{
					var empty = false;

					if (choice.Selection is { } selection)
						Begin(selection.Selector, begun, entered);

					foreach (var alternative in choice.Nodes)
						empty |= Begin(alternative, begun, entered);

					return empty;
				}

				case Node.Repeat(var body, var min, _):
					return Begin(body, begun, entered) || min == 0;

				case Node.Counted(var body, var min, _):
					return Begin(body, begun, entered) || min is not CountBound.Items { Count: > 0 };

				case Node.Atomic(var body):       return Begin(body, begun, entered);
				case Node.Capture(_, var body):   return Begin(body, begun, entered);
				case Node.Construct(var body, _): return Begin(body, begun, entered);
				case Node.Marked(var body, _):    return Begin(body, begun, entered);
				case Node.Bind(_, var body, _):   return Begin(body, begun, entered);

				case Node.Call(var called, _) call:
				{
					if (called.IsBuiltIn && called.Name == "eof")
					{
						begun.Add(Place(node)!);

						return true;
					}

					// A rule that can begin nothing records only what places the refusal, and stops the turn.
					if (_beginNothing.Contains(called))
						return false;

					var place = Place(call)!;

					// The trivia is no lexeme's: what it reads records, where the input ran out, as the places inside it.
					if (!machine.Seam(call) && place.Kind is RefusalPlaceKind.Lexeme or RefusalPlaceKind.Words)
					{
						begun.Add(place);

						return FirstSets.Nullable(call, _graph);
					}

					if (!_graph.Bodies.TryGetValue(called, out var body) || !entered.Add(called))
						return FirstSets.Nullable(call, _graph);

					return Begin(body, begun, entered);
				}

				default:
					return FirstSets.Nullable(node, _graph);
			}
		}

		/// <summary>
		/// For one publication, whether each call of a lexeme it reaches opens the lexeme's scope: the outermost does, one
		/// inside a lexeme does not, the trivia's opens none; added to what the other publications found.
		/// </summary>
		void Scopes(Publication publication, Dictionary<Node, LexemeScope> scopes)
		{
			// Each rule's body read with no lexeme around it, inside one, or as the trivia; a body is read once a kind.
			var read    = new HashSet<(RuleSymbol Rule, Around Around)>();
			var pending = new Stack<(RuleSymbol Rule, Around Around)>();

			pending.Push((publication.Rule, Around.Nothing));

			if (_graph.Trivia.TryGetValue(publication.Rule, out var trivia))
				foreach (var node in NodeWalk.Descendants(trivia))
					if (node is Node.Call(var woven, _))
						pending.Push((woven, Around.Trivia));

			while (pending.Count > 0)
			{
				var (rule, around) = pending.Pop();

				if (!read.Add((rule, around)) || !_graph.Bodies.TryGetValue(rule, out var body))
					continue;

				foreach (var node in NodeWalk.Descendants(body))
				{
					if (node is not Node.Call(var called, var arguments) call || called.IsBuiltIn && !_graph.Bodies.ContainsKey(called))
						continue;

					var inside = around;

					if (machine.Seam(call))
						inside = Around.Trivia;
					else if (around != Around.Trivia && !_beginNothing.Contains(called) && arguments.Count == 0 && machine.ReadsOneLexeme(called))
					{
						var original = _graph.Original(call);
						var told     = around == Around.Nothing ? LexemeScope.Opens : LexemeScope.Nested;

						scopes[original] = scopes.TryGetValue(original, out var was) && was != told ? LexemeScope.Both : told;
						inside = Around.Lexeme;
					}

					pending.Push((called, inside));
				}
			}
		}

		/// <summary>What a body is read inside.</summary>
		enum Around
		{
			Nothing,
			Lexeme,
			Trivia,
		}

		/// <summary>
		/// The rules no text reads as, worked out over two kinds of place a reading can be at: the end of the input, and
		/// a place with a character standing. A rule begins nothing where, entered at either kind, it leaves nowhere.
		/// </summary>
		HashSet<RuleSymbol> BeginNothing()
		{
			// For each rule, entered at the end (index 1) or at a character (index 2), the kinds of place it may leave the
			// reading at: bit 0 the end, bit 1 a character.
			var leaves = _graph.Bodies.Keys.ToDictionary(static rule => rule, static _ => new int[3]);

			for (var grown = true; grown;)
			{
				grown = false;

				// What a node leaves depends on what its calls leave, which a pass may grow: a node is worked out once a
				// pass, for each kind it is entered at.
				var known = new Dictionary<Node, int>(NodeIdentity.Instance);

				foreach (var pair in _graph.Bodies)
					for (var from = 1; from <= 2; from++)
					{
						var to = Leaves(pair.Value, from, leaves, known);

						if ((leaves[pair.Key][from] | to) != leaves[pair.Key][from])
						{
							leaves[pair.Key][from] |= to;
							grown = true;
						}
					}
			}

			return [.. leaves.Where(static one => (one.Value[1] | one.Value[2]) == 0).Select(static one => one.Key)];
		}

		/// <summary>
		/// The kinds of place a node may leave a reading at, entered at the kinds in <paramref name="from"/>: what it leaves
		/// entered at each kind, joined, since a reading entered at either goes on from there alone.
		/// </summary>
		/// <remarks>
		/// Each kind is worked out once a pass and kept in <paramref name="known"/> (three bits a kind, the highest saying
		/// it is known): a repetition asks its body up to five times, so without it the work grew as five to the power of
		/// how deeply repetitions nest.
		/// </remarks>
		int Leaves(Node node, int from, Dictionary<RuleSymbol, int[]> leaves, Dictionary<Node, int> known)
		{
			const int End       = 1;
			const int Character = 2;

			_steps++;

			if (from == 0)
				return 0;

			if (from == (End | Character))
				return Leaves(node, End, leaves, known) | Leaves(node, Character, leaves, known);

			var shift = from == End ? 0 : 3;

			if (known.TryGetValue(node, out var both) && (both >> shift & 4) != 0)
				return both >> shift & 3;

			var left = LeavesOnce(node, from, leaves, known);

			known.TryGetValue(node, out both);
			known[node] = both | (left | 4) << shift;

			return left;
		}

		/// <summary>What <see cref="Leaves"/> works out for one kind, from what the node's parts leave.</summary>
		int LeavesOnce(Node node, int from, Dictionary<RuleSymbol, int[]> leaves, Dictionary<Node, int> known)
		{
			const int End       = 1;
			const int Character = 2;

			// Follows the body only, so it is as deep as the rule is written (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => LeavesOnce(node, from, leaves, known));

			switch (node)
			{
				case Node.Literal { Text.Length: > 0 } or Node.Element:
					return (from & Character) != 0 ? End | Character : 0;

				case Node.Sequence(var parts):
				{
					var at = from;

					foreach (var part in parts)
						at = Leaves(part, at, leaves, known);

					return at;
				}

				case Node.Choice(var alternatives):
				{
					var all = 0;

					foreach (var alternative in alternatives)
						all |= Leaves(alternative, from, leaves, known);

					return all;
				}

				case Node.Repeat(var body, var min, _):
				{
					// The turns it must take, each from where the last left, then as many more as add a kind of place: over
					// two kinds, four turns more add nothing a fifth would not.
					var at = from;

					for (var i = 0; i < min && at != 0; i++)
						at = Leaves(body, at, leaves, known);

					var all = at;

					for (var i = 0; i < 4 && at != 0; i++)
					{
						at   = Leaves(body, at, leaves, known);
						all |= at;
					}

					return all;
				}

				case Node.Atomic(var body):       return Leaves(body, from, leaves, known);
				case Node.Capture(_, var body):   return Leaves(body, from, leaves, known);
				case Node.Construct(var body, _): return Leaves(body, from, leaves, known);
				case Node.Marked(var body, _):    return Leaves(body, from, leaves, known);
				case Node.Bind(_, var body, _):   return Leaves(body, from, leaves, known);

				// A look at one character: positive, it holds only where one stands; negative, only at the end.
				case Node.Lookahead(var positive, var looked) when IsAny(looked, _graph.Segmented):
					return from & (positive ? Character : End);

				case Node.Guard guard when guard.Text.Trim('(', ')', ' ') == "false":
					return 0;

				case Node.Call({ IsBuiltIn: true, Name: "eof" }, _):
					return from & End;

				case Node.Call(var called, _) when leaves.TryGetValue(called, out var ends):
					return ((from & End) != 0 ? ends[1] : 0) | ((from & Character) != 0 ? ends[2] : 0);

				// Anything else is taken to hold wherever it is entered and to leave the reading anywhere it can go.
				default:
					return FirstSets.Nullable(node, _graph) || (from & Character) != 0 ? End | Character : 0;
			}
		}

		/// <summary>Whether every character a rule can begin with is spacing: what it names is said after the rest.</summary>
		bool BeginsWithSpacing(RuleSymbol rule)
		{
			var first = new List<Node>();

			if (!_graph.Bodies.TryGetValue(rule, out var body))
				return false;

			Terminals(body, first, []);

			return first.Count > 0 && first.All(static one => one switch
			{
				Node.Literal literal => Spacing(literal),
				Node.Element element => Spacing(element),
				_                    => false,
			});
		}

		/// <summary>The literals and classes a node can begin with; true where it can match nothing and what follows begins too.</summary>
		bool Terminals(Node node, List<Node> first, HashSet<RuleSymbol> entered)
		{
			// Follows the body and the bodies it calls, so it is as deep as the grammar nests (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Terminals(node, first, entered));

			switch (node)
			{
				case Node.Literal { Text.Length: > 0 } or Node.Element:
					first.Add(node);

					return false;

				case Node.Sequence(var parts):
					foreach (var part in parts)
						if (!Terminals(part, first, entered))
							return false;

					return true;

				case Node.Choice(var alternatives):
				{
					var empty = false;

					foreach (var alternative in alternatives)
						empty |= Terminals(alternative, first, entered);

					return empty;
				}

				case Node.Repeat(var body, var min, _):
					return Terminals(body, first, entered) || min == 0;

				case Node.Atomic(var body):       return Terminals(body, first, entered);
				case Node.Capture(_, var body):   return Terminals(body, first, entered);
				case Node.Construct(var body, _): return Terminals(body, first, entered);
				case Node.Marked(var body, _):    return Terminals(body, first, entered);

				// Every character: not spacing alone.
				case Node.Call({ IsBuiltIn: true, Name: "any" }, _):
					first.Add(new Node.Element(true, [], [], []));

					return false;

				case Node.Call(var called, _) when _graph.Bodies.TryGetValue(called, out var body):
					return entered.Add(called) ? Terminals(body, first, entered) : FirstSets.Nullable(node, _graph);

				default:
					return FirstSets.Nullable(node, _graph);
			}
		}

		/// <summary>A literal of spacing alone: spaces, tabs and line breaks.</summary>
		static bool Spacing(Node.Literal literal)
		{
			return literal.Text.Length > 0 && literal.Text.All(static one => one is ' ' or '\t' or '\r' or '\n');
		}

		/// <summary>A class of spacing alone.</summary>
		static bool Spacing(Node.Element element)
		{
			if (element.IsNegated || element.Categories.Count > 0 || element.References.Count > 0 || element.Ranges.Count == 0)
				return false;

			foreach (var range in element.Ranges)
				for (var one = (int)range.From; one <= range.To; one++)
					if (one is not (' ' or '\t' or '\r' or '\n'))
						return false;

			return true;
		}
	}
}
