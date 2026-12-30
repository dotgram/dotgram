using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;

namespace DotGram.Grammar.Emit;

sealed partial class Machine
{
	RefusalPlaces? _refusalPlaces;

	/// <summary>
	/// The facts of each compiled graph, worked out by the first of its machines to ask and shared by the rest: they are
	/// the graph's, and every machine of a file asks them alike (<see cref="Plan.RefusalPlaces.CheckedAcrossMachines"/>).
	/// </summary>
	static readonly ConditionalWeakTable<RecognitionGraph, RefusalPlaces> SharedRefusalPlaces = new();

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
		if (_refusalPlaces is { } known)
			return known;

		var shared = SharedRefusalPlaces.GetValue(_graph, _ => new RefusalPlacesOf(this).Places());

		// Asked by a test, every machine works the facts out again through its own settings and holds them to the shared.
		if (DotGram.Grammar.Plan.RefusalPlaces.CheckedAcrossMachines && new RefusalPlacesOf(this).Places().Differs(shared) is { } differs)
			throw new InvalidOperationException($"The refusal facts of one graph differ between its machines: {differs}.");

		return _refusalPlaces = shared;
	}

	/// <summary>
	/// The places of the grammar that would name what a place of a reader names (<see cref="RecordSite.Places"/>), by
	/// identity; null where the reader's place stands at a node the facts know no place of.
	/// </summary>
	/// <param name="site">What the reader's place records.</param>
	/// <param name="owner">The rule whose reader the place is in, a settled copy as the rule it was copied from.</param>
	/// <param name="node">The node it stands at, as the rule's own body holds it (<see cref="RecognitionGraph.Original"/>).</param>
	/// <param name="named">The nodes whose beginnings a merged place names; null for any other place.</param>
	internal IReadOnlyList<int>? PlacesOf(RecordSite site, RuleSymbol owner, Node node, IReadOnlyList<Node>? named)
	{
		var facts = RefusalPlaces();

		// What a recovering repetition skips to is read on its own, outside every body the publications walk: it is no
		// place of the facts, and what it records stays as it is, with the rest of the recovering turn's message.
		if (InRecoverySync(node))
			return [];

		switch (site)
		{
			// What records nothing of its own names no place: a call the engine scans first gives back what the call
			// recorded, a look in the seam or one that begins a turn is not recorded at all, and a positive look refused
			// names nothing where it stands, what it looks for recording inside it.
			case GaveSite:
			case SilentSite { Records: false }:
			case SilentSite when node is Node.Lookahead { IsPositive: true }:
				return [];

			// A look at the character behind, and over kinds two tokens that do not meet, name nothing and stand for no
			// node of their own: they record at the one place that names nothing.
			case TerminalSite when node is Node.Behind or Node.Glue:
				return [facts.Nameless.ID];

			// The end of the input wanted after the published rule, where the reader stands at the rule's body.
			case EndSite when node is not (Node.Lookahead or Node.Call { Rule: { IsBuiltIn: true, Name: "eof" } }):
				return [0];

			// A repetition that stops, or is short of its fewest turns, names what its next turn would have begun with.
			case DoorSite or ShortSite or TailsSite:
				return Identities(facts.NextTurns.TryGetValue(node, out var turns)
					? turns
					: facts.Begun([node switch
					{
						Node.Repeat repeat   => repeat.Body,
						Node.Counted counted => counted.Body,
						_                    => node,
					}]));
		}

		if (named is not null)
			return Identities(facts.Begun(named));

		if (facts.Of(_graph, node) is { } place)
			return [place.ID];

		// The call of a published rule the entry makes, which no rule's body holds, where the rule has words of its own: the
		// one call read in the rule's own reader that is the rule itself and no node of a body. Any other call no body holds
		// is a node the facts were not told of, and stays none, so that a test finds it.
		if (site is MessageSite && node is Node.Call { Rule: var published } && published.Equals(owner) &&
			facts.Tops.TryGetValue(published, out var top))
			return [top.ID];

		// A choice of classes read as one test of a character names what its alternatives begin with.
		if (site is TerminalSite && node is Node.Choice or Node.Sequence && facts.Begun([node]) is { Count: > 0 } begun)
			return Identities(begun);

		return null;

		static IReadOnlyList<int> Identities(IReadOnlyList<RefusalPlace> places)
		{
			return [.. places.Select(static one => one.ID)];
		}
	}

	/// <summary>The most characters a test of the items a look refuses is written for.</summary>
	const int MostRefused = 512;

	readonly Dictionary<Node, IReadOnlyList<CharRange>?> _refusedByLook = new(NodeIdentity.Instance);

	/// <summary>
	/// The items on which a negative look is taken to refuse where a place records without entering what stands behind
	/// it: those its body begins with. For a look for one item that is the answer itself; for a longer one the item can
	/// only begin what it looks for, and what stands behind it is left to be named where it is tried. Null where the
	/// body begins with anything or with nothing, or the items are too many to test for.
	/// </summary>
	/// <remarks>
	/// A known limit of taking a longer look so: on an item its body begins with, where the input then does not go on as
	/// the body does, the look holds and the reading tries what stands behind it, which the place did not name:
	/// <c>?!('j' &amp; 'g') &amp; Name</c> before <c>j</c> and anything but <c>g</c> says what stands around the name and
	/// not the name. It names too little, never what the grammar would not want.
	/// </remarks>
	IReadOnlyList<CharRange>? RefusedByLook(Node look)
	{
		if (_refusedByLook.TryGetValue(look, out var known))
			return known;

		IReadOnlyList<CharRange>? refused = null;

		if (look is Node.Lookahead(false, var body) &&
			FirstSets.Of(body, _graph) is { Anything: false, Nothing: false, Ends: false, Stops: false } first &&
			first.Ranges.Sum(static range => range.To - range.From + 1) <= MostRefused)
			refused = first.Ranges;

		_refusedByLook[look] = refused;

		return refused;
	}

	/// <summary>
	/// The items on which a place that merges what <paramref name="named"/> begin with names something else than
	/// <paramref name="places"/>: those a negative look among those beginnings refuses, grouped by which looks do.
	/// </summary>
	IReadOnlyList<RefusedBegin> RefusedBegins(IReadOnlyList<Node> named, IReadOnlyList<int> places)
	{
		var facts = RefusalPlaces();
		var sets  = new SortedDictionary<string, IReadOnlyList<CharRange>>(StringComparer.Ordinal);

		foreach (var id in places)
			if (facts.Places[id] is { Trivia: false, Node: Node.Lookahead { IsPositive: false } look } && RefusedByLook(look) is { } ranges)
				sets[Keyed(ranges)] = ranges;

		if (sets.Count == 0)
			return [];

		// The items fall into runs on which the same looks refuse.
		var cuts = sets.Values.SelectMany(static ranges => ranges)
			.SelectMany(static range => new[] { (int)range.From, range.To + 1 })
			.Distinct().OrderBy(static cut => cut).ToList();

		var groups = new SortedDictionary<string, (List<string> Looks, List<CharRange> Ranges)>(StringComparer.Ordinal);

		for (var i = 0; i + 1 < cuts.Count; i++)
		{
			var at    = cuts[i];
			var looks = sets.Where(one => one.Value.Any(range => range.From <= at && at <= range.To)).Select(static one => one.Key).ToList();

			if (looks.Count == 0)
				continue;

			var key = string.Join(";", looks);

			if (!groups.TryGetValue(key, out var group))
				groups[key] = group = (looks, []);

			group.Ranges.Add(new CharRange((char)at, (char)(cuts[i + 1] - 1)));
		}

		var refused = new List<RefusedBegin>();

		foreach (var pair in groups)
		{
			var refusing = new HashSet<string>(pair.Value.Looks, StringComparer.Ordinal);

			var stopped = facts.Begun(named, look => RefusedByLook(look) is { } ranges && refusing.Contains(Keyed(ranges)), pair.Key)
				.Select(static one => one.ID).ToList();

			if (!stopped.SequenceEqual(places))
				refused.Add(new RefusedBegin(pair.Value.Ranges, stopped));
		}

		return refused;

		static string Keyed(IReadOnlyList<CharRange> ranges)
		{
			return string.Join(",", ranges.Select(static range => $"{(int)range.From}-{(int)range.To}"));
		}
	}

	HashSet<Node>? _recoverySyncs;

	/// <summary>Whether a node is part of what a recovering repetition skips to (<see cref="RecognitionGraph.Recoveries"/>).</summary>
	bool InRecoverySync(Node node)
	{
		if (_recoverySyncs is null)
		{
			var syncs = new HashSet<Node>(NodeIdentity.Instance);

			foreach (var recovery in _graph.Recoveries.Values)
				foreach (var inside in NodeWalk.Descendants(recovery.Sync))
					syncs.Add(_graph.Original(inside));

			_recoverySyncs = syncs;
		}

		return _recoverySyncs.Contains(node);
	}

	/// <summary>The walks that work <see cref="RefusalPlaces"/> out.</summary>
	/// <remarks>
	/// The machine is asked what a place names while the places are made, and let go of after: what the facts answer
	/// later — a publication's numbers, what a merged place begins with — is the graph's alone, and the facts outlive
	/// the machine that worked them out as long as the graph does.
	/// </remarks>
	sealed class RefusalPlacesOf(Machine machine)
	{
		readonly RecognitionGraph _graph = machine._graph;

		Machine? _machine = machine;

		readonly List<RefusalPlace> _places = [];

		readonly Dictionary<Node, RefusalPlace> _byNode = new(NodeIdentity.Instance);

		/// <summary>
		/// The place of each call a forwarding rule's collapse wrote, by the rule called and the forwarding rule whose body
		/// holds the call as written: the calls written at each call of the forwarding rule are that one call.
		/// </summary>
		readonly Dictionary<(RuleSymbol Called, RuleSymbol Forwarder), RefusalPlace> _forwarded = [];

		readonly RefusalSteps _steps = new();

		/// <summary>The rules the trivia is a call of: a call of one is the seam.</summary>
		readonly HashSet<RuleSymbol> _woven = [];

		/// <summary>Whether each lexeme can begin only with spacing, by rule.</summary>
		readonly Dictionary<RuleSymbol, bool> _spacing = [];

		/// <summary>The rules the walk of the publications reached, in the order it first reached them.</summary>
		readonly Dictionary<RuleSymbol, int> _reached = [];

		readonly List<RuleSymbol> _order = [];

		/// <summary>What the walk of where an attempt begins has worked out, for the looks it was told refuse.</summary>
		sealed class Beginnings(Func<Node, bool>? refuses)
		{
			/// <summary>Whether a negative look refuses, so that the walk goes no further; null where every look holds.</summary>
			public readonly Func<Node, bool>? Refuses = refuses;

			/// <summary>Whether an attempt of each reached rule can record nothing where it begins and go on (<see cref="Begin"/>).</summary>
			public readonly Dictionary<RuleSymbol, bool> Empty = [];

			/// <summary>What each reached rule's body records where it begins: its own places and the rules it begins by entering.</summary>
			public readonly Dictionary<RuleSymbol, List<Begun>> Begins = [];

			/// <summary>For each reached rule, the strongly connected part of the rules entered where a body begins it stands in.</summary>
			public readonly Dictionary<RuleSymbol, int> Part = [];

			/// <summary>The members of each part, in the order the walk reached them.</summary>
			public readonly List<List<RuleSymbol>> Members = [];

			/// <summary>What an attempt of each part records where it begins, the places of every part it enters included.</summary>
			public readonly Dictionary<int, IReadOnlyList<RefusalPlace>> Closed = [];
		}

		/// <summary>The walk in which every look holds.</summary>
		readonly Beginnings _holding = new(null);

		/// <summary>The walks in which some looks refuse, by the key they were asked with.</summary>
		readonly Dictionary<string, Beginnings> _refusing = new(StringComparer.Ordinal);

		/// <summary>The walk being worked out or read.</summary>
		Beginnings _walk = null!;

		readonly object _asking = new();

		HashSet<RuleSymbol> _beginNothing = [];

		/// <summary>Whether every place is made: a place asked for after that is a node the walk of the publications did not reach.</summary>
		bool _minted;

		/// <summary>One step of what <see cref="Begin"/> records: a place, or a rule entered where it begins.</summary>
		readonly record struct Begun(RefusalPlace? Place, RuleSymbol? Rule);

		public RefusalPlaces Places()
		{
			foreach (var seam in _graph.Trivia.Values)
			{
				_steps.Seam++;

				if (seam is Node.Call(var woven, _))
					_woven.Add(woven);
			}

			_beginNothing = BeginNothing();

			// The end of the input wanted after a published rule: every publication's, numbered last.
			_places.Add(new RefusalPlace(0, null, RefusalPlaceKind.End, ["eof"], false));

			// The publications in an order of their own names, so that the identities of the places do not follow the
			// order the compilation lists files or attributes in.
			var publications = _graph.Publications
				.OrderBy(static one => one.MethodName, StringComparer.Ordinal)
				.ThenBy(static one => one.Kind)
				.ToList();

			Mint(publications);

			_minted = true;

			// The place that names nothing, after every place a publication reaches, so that it moves none of their identities.
			var nameless = new RefusalPlace(_places.Count, null, RefusalPlaceKind.Nameless, [], false);

			_places.Add(nameless);

			// A publication reads its rule through a call of it the reader makes for the entry, which is no node of the
			// grammar: where the rule has words of its own, that call says them as any call of it would, at a place of
			// its own, one place per rule, shared by all its publications. After the places a walk reaches, so that it
			// moves none of theirs; no publication numbers it.
			var tops = new Dictionary<RuleSymbol, RefusalPlace>();

			foreach (var publication in publications)
				if (!tops.ContainsKey(publication.Rule) && _machine!.SaysOf(publication.Rule) is { } said)
				{
					var top = new RefusalPlace(_places.Count, null, RefusalPlaceKind.Words, [Spoken(said)], false);

					_places.Add(top);
					tops[publication.Rule] = top;
				}

			var scopes = Scopes(publications);

			_walk = _holding;

			Empties();

			var turns = new Dictionary<Node, IReadOnlyList<RefusalPlace>>(NodeIdentity.Instance);

			foreach (var rule in _order)
				foreach (var node in NodeWalk.Descendants(_graph.Bodies[rule]))
				{
					var turn = node switch
					{
						Node.Repeat repeat   => repeat.Body,
						Node.Counted counted => counted.Body,
						_                    => null,
					};

					if (turn is not null && !turns.ContainsKey(_graph.Original(node)))
						turns[_graph.Original(node)] = Closed([turn], counted: false);
				}

			_machine = null;

			return new RefusalPlaces(
				_places, _byNode, () => Numbers(publications, nameless, tops), turns, scopes, _beginNothing, Asked, AskedRefusing, nameless, tops,
				() => Walks(publications, tops))
			{
				BeginNothingSteps = _steps.BeginNothing,
				Steps             = _steps,
			};
		}

		/// <summary>
		/// Makes every place, in one walk of every publication in the order given, sharing what it has been through: each
		/// publication's trivia, then its rule's body as written; a called rule's body where the walk first reaches it,
		/// each body once, each call a place of its own. The order of first meeting is each publication's walk in turn
		/// with what an earlier one met left out, so that a place is given the identity it would have were each walked
		/// alone, in the same order.
		/// </summary>
		void Mint(IReadOnlyList<Publication> publications)
		{
			var pending = new Stack<Node>();

			foreach (var publication in publications)
			{
				// The published rule is reached before its trivia is walked, so that the trivia does not go into it.
				var reached = Reach(publication.Rule);

				if (_graph.Trivia.TryGetValue(publication.Rule, out var trivia))
					Visit(trivia);

				if (reached && _graph.Bodies.TryGetValue(publication.Rule, out var body))
				{
					Into(publication.Rule, body);
					Walk();
				}
			}

			void Visit(Node top)
			{
				pending.Push(top);
				Walk();
			}

			// A rule's body, and after it, with all it reaches, each settled copy of the rule: what a copy holds is the rule's,
			// so the rule's places come where they come without the copies, and the copy adds only what is its own.
			void Into(RuleSymbol rule, Node body)
			{
				foreach (var copy in _graph.Settled.Where(pair => pair.Value.Equals(rule)).Select(static pair => pair.Key).Reverse())
					if (_graph.Bodies.TryGetValue(copy, out var copied) && Reach(copy))
						pending.Push(copied);

				pending.Push(body);
			}

			// A walk as deep as the grammar nests, kept on a stack of its own (DeepStack would do as well; this is cheaper).
			void Walk()
			{
				while (pending.Count > 0)
				{
					DeepStack.Poll();

					_steps.Identities++;

					var node = pending.Pop();

					Place(node);

					var children = node.Children.ToList();

					for (var i = children.Count - 1; i >= 0; i--)
						pending.Push(children[i]);

					// The called body comes before the call's own arguments and before the rest of the calling body.
					if (node is Node.Call(var called, _) && Walked(called) is var rule && _graph.Bodies.TryGetValue(rule, out var body) && Reach(rule))
						Into(rule, body);
				}
			}
		}

		/// <summary>
		/// The rule a walk goes into at a call of <paramref name="called"/>: for a settled copy, the rule it was copied from
		/// where the graph still has it, so that the rule's places come where they come without the copies; the copy where
		/// every call of the rule went to it.
		/// </summary>
		RuleSymbol Walked(RuleSymbol called)
		{
			var rule = _graph.Counted(called);

			return _graph.Bodies.ContainsKey(rule) ? rule : called;
		}

		/// <summary>Notes a rule reached by the walk; false where it was reached before.</summary>
		bool Reach(RuleSymbol rule)
		{
			if (_reached.ContainsKey(rule))
				return false;

			_reached[rule] = _order.Count;
			_order.Add(rule);

			return true;
		}

		/// <summary>
		/// For each publication, the number of each place by its identity, in the publication's own walk: the order
		/// <see cref="Mint"/> walks in, with nothing shared between publications. The end of the input wanted after the
		/// rule comes after every walked place, the entry's call of the rule after that, and the place that names nothing
		/// last. Asked by tests, and worked out once where they ask.
		/// </summary>
		/// <remarks>
		/// The entry's call of a rule with words of its own is numbered after everything the walk meets: a call's own words
		/// replace what its insides recorded where it began, and the number only settles the words said there before the call.
		/// </remarks>
		IReadOnlyDictionary<Publication, IReadOnlyList<int>> Numbers(
			IReadOnlyList<Publication> publications, RefusalPlace nameless, IReadOnlyDictionary<RuleSymbol, RefusalPlace> tops)
		{
			var numbers = new Dictionary<Publication, IReadOnlyList<int>>();
			var pending = new Stack<Node>();

			foreach (var publication in publications)
			{
				var numbered = Enumerable.Repeat(-1, _places.Count).ToArray();
				var count    = 0;
				var visited  = new HashSet<RuleSymbol> { publication.Rule };

				if (_graph.Trivia.TryGetValue(publication.Rule, out var trivia))
					Visit(trivia);

				Into(publication.Rule, _graph.Bodies[publication.Rule]);
				Walk();

				numbered[0] = count++;

				if (tops.TryGetValue(publication.Rule, out var top))
					numbered[top.ID] = count++;

				numbered[nameless.ID] = count;
				numbers[publication]  = numbered;

				void Visit(Node top)
				{
					pending.Push(top);
					Walk();
				}

				// A rule's body, then each settled copy of it, as the walk that makes the places goes (Mint).
				void Into(RuleSymbol rule, Node body)
				{
					foreach (var copy in _graph.Settled.Where(pair => pair.Value.Equals(rule)).Select(static pair => pair.Key).Reverse())
						if (_graph.Bodies.TryGetValue(copy, out var copied) && visited.Add(copy))
							pending.Push(copied);

					pending.Push(body);
				}

				void Walk()
				{
					while (pending.Count > 0)
					{
						var node = pending.Pop();

						if (Place(node) is { } place && numbered[place.ID] < 0)
							numbered[place.ID] = count++;

						var children = node.Children.ToList();

						for (var i = children.Count - 1; i >= 0; i--)
							pending.Push(children[i]);

						if (node is Node.Call(var called, _) && Walked(called) is var rule && _graph.Bodies.TryGetValue(rule, out var body) && visited.Add(rule))
							Into(rule, body);
					}
				}
			}

			return numbers;
		}

		/// <summary>
		/// The walk <see cref="Numbers"/> takes, as a parser keeps it (<see cref="RefusalWalks"/>): each rule's body the
		/// publications reach, then each trivia, as the places it meets in order, a call with the body it goes into.
		/// </summary>
		RefusalWalks Walks(IReadOnlyList<Publication> publications, IReadOnlyDictionary<RuleSymbol, RefusalPlace> tops)
		{
			var bodies  = new List<IReadOnlyList<(int Place, int Called)>>();
			var indices = new Dictionary<RuleSymbol, int>();
			var trivias = new Dictionary<Node, int>(NodeIdentity.Instance);
			var pending = new Stack<Node>();

			foreach (var rule in _order)
				if (_graph.Bodies.ContainsKey(rule))
					indices[rule] = indices.Count;

			foreach (var rule in _order)
				if (_graph.Bodies.TryGetValue(rule, out var body))
				{
					var steps = Steps(body);

					// After a rule's body, with all it reaches, the walk goes into each settled copy of the rule (Mint): a step
					// at a place the body numbered already, the first. A body with no places has none to step at, and the
					// copy is left out: the walk at compile time enters it (Into), and the two agree only while a copy holds
					// no place its body does not. A place the walk at run time missed would have no number, and a build that
					// counts throws where one is said (Refusals_DotGram.Gather).
					foreach (var copy in _graph.Settled.Where(pair => pair.Value.Equals(rule)).Select(static pair => pair.Key))
						if (steps.Count > 0 && indices.TryGetValue(copy, out var index))
							steps.Add((steps[0].Place, index));

					bodies.Add(steps);
				}

			var made = new List<(int Trivia, int Rule, int Top)>();

			foreach (var publication in publications)
			{
				var trivia = -1;

				if (_graph.Trivia.TryGetValue(publication.Rule, out var seam) && !trivias.TryGetValue(seam, out trivia))
				{
					trivia = bodies.Count;
					trivias[seam] = trivia;
					bodies.Add(Steps(seam));
				}

				made.Add((trivia, indices[publication.Rule], tops.TryGetValue(publication.Rule, out var top) ? top.ID : -1));
			}

			return new RefusalWalks(bodies, made, publications);

			// One body's places in the order the walk meets them, a called rule's body left to its own steps.
			List<(int Place, int Called)> Steps(Node top)
			{
				var steps = new List<(int Place, int Called)>();

				pending.Push(top);

				while (pending.Count > 0)
				{
					var node = pending.Pop();

					if (Place(node) is { } place)
						steps.Add((place.ID, node is Node.Call(var called, _) && indices.TryGetValue(Walked(called), out var index) ? index : -1));

					var children = node.Children.ToList();

					for (var i = children.Count - 1; i >= 0; i--)
						pending.Push(children[i]);
				}

				return steps;
			}
		}

		/// <summary>
		/// The place a node is, made the first time it is asked for while <see cref="Mint"/> walks; null where it can
		/// record nothing, or where the walk did not reach it. Made by anything else, it would take an identity by the
		/// order it was asked in: asked by a test, that throws (<see cref="Plan.RefusalPlaces.CheckedMinting"/>).
		/// </summary>
		RefusalPlace? Place(Node node)
		{
			if (node is not (Node.Literal { Text.Length: > 0 } or Node.Element or Node.Guard or Node.Call or Node.Lookahead { IsPositive: false } or Node.Same))
				return null;

			var original = _graph.Original(node);

			if (_byNode.TryGetValue(original, out var known))
				return known;

			// One place, numbered where a walk first meets the call, as a walk of the grammar as written meets it.
			(RuleSymbol Called, RuleSymbol Forwarder)? forwarded = original is Node.Call collapsed && _graph.Forwarded.TryGetValue(collapsed, out var frames)
				? (collapsed.Rule, frames[^1])
				: null;

			if (forwarded is { } written && _forwarded.TryGetValue(written, out var same))
			{
				_byNode[original] = same;

				return same;
			}

			if (_minted)
			{
				if (DotGram.Grammar.Plan.RefusalPlaces.CheckedMinting)
					throw new InvalidOperationException($"The place {original} is asked for where no publication's walk reached it.");

				return null;
			}

			var machine = _machine!;

			var place = original switch
			{
				Node.Literal literal => new RefusalPlace(_places.Count, original, RefusalPlaceKind.Literal, machine.ReaderDisplays(literal), Spacing(literal)),
				Node.Element element => new RefusalPlace(_places.Count, original, RefusalPlaceKind.Class, machine.ReaderDisplays(element), Spacing(element)),
				Node.Guard guard     => new RefusalPlace(_places.Count, original, RefusalPlaceKind.Guard, [Guarded(guard)], false),

				// A text read again is named by its binding, as it is written: what it holds is the input's, not the grammar's.
				Node.Same => new RefusalPlace(_places.Count, original, RefusalPlaceKind.Same, machine.ReaderDisplays(original), false),

				// `?!any` is the end of the input written out; any other negative look names nothing where it refuses.
				Node.Lookahead(_, var looked) when IsAny(looked, _graph.Segmented) => new RefusalPlace(_places.Count, original, RefusalPlaceKind.End, ["eof"], false),
				Node.Lookahead                                                     => new RefusalPlace(_places.Count, original, RefusalPlaceKind.Silent, [], false),

				Node.Call call => Called(machine, call, _places.Count),
				_              => throw new InvalidOperationException($"{original.GetType().Name} is no place"),
			};

			if (machine.InSeam(original) && !machine.SharedNode(original))
				place = place with { Trivia = true };

			if (forwarded is { } first)
				_forwarded[first] = place;

			_places.Add(place);
			_byNode[original] = place;

			return place;
		}

		RefusalPlace Called(Machine machine, Node.Call call, int id)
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

		/// <summary>Whether a call is the seam the trivia weaves between operands (<see cref="Seam"/>, for a call).</summary>
		bool Woven(Node.Call call)
		{
			_steps.Seam++;

			return _woven.Contains(call.Rule);
		}

		/// <summary>The places an attempt of the nodes records where it begins: what <see cref="RefusalPlaces.Begun"/> answers.</summary>
		IReadOnlyList<RefusalPlace> Asked(IReadOnlyList<Node> nodes)
		{
			lock (_asking)
			{
				_walk = _holding;

				return Closed(nodes, counted: true);
			}
		}

		/// <summary>The same where some looks refuse: what <see cref="RefusalPlaces.Begun(IReadOnlyList{Node}, Func{Node, bool}, string)"/> answers.</summary>
		IReadOnlyList<RefusalPlace> AskedRefusing(IReadOnlyList<Node> nodes, Func<Node, bool> refuses, string key)
		{
			lock (_asking)
			{
				if (!_refusing.TryGetValue(key, out var walk))
				{
					walk = new Beginnings(refuses);

					_refusing.Add(key, walk);
					_walk = walk;

					Empties();
				}

				_walk = walk;

				return Closed(nodes, counted: true);
			}
		}

		/// <summary>
		/// The places an attempt of the nodes records where it begins, each once: their own, then those of the rules they
		/// begin by entering, each rule's as a whole and worked out once.
		/// </summary>
		/// <param name="counted">Whether the steps are a merged place's (<see cref="RefusalSteps.Sets"/>) or a repetition's.</param>
		IReadOnlyList<RefusalPlace> Closed(IReadOnlyList<Node> nodes, bool counted)
		{
			var begun = new List<Begun>();

			foreach (var node in nodes)
				Begin(node, begun, counted);

			var places = new List<RefusalPlace>();
			var seen   = new HashSet<RefusalPlace>();

			foreach (var one in begun)
			{
				if (one.Place is { } own)
					Add(own);
				else if (_walk.Part.TryGetValue(one.Rule!, out var part))
					foreach (var inside in Closure(part))
						if (Entered(one.Rule!, inside))
							Add(inside);
			}

			return places;

			void Add(RefusalPlace place)
			{
				if (counted)
					_steps.Sets++;
				else
					_steps.Turns++;

				if (seen.Add(place))
					places.Add(place);
			}
		}

		/// <summary>
		/// Whether a place of an entered rule is one of the entry's. Of the trivia, only a place that is the trivia's
		/// alone is: it is named only where the input ran out (§7.5). A place the grammar reaches outside its trivia too
		/// would be named with input present, so it is left to the trivia's own reading.
		/// </summary>
		bool Entered(RuleSymbol rule, RefusalPlace place)
		{
			return place.Trivia || !_woven.Contains(rule);
		}

		/// <summary>What an attempt of a part records where it begins: its members' own places and every part they enter.</summary>
		IReadOnlyList<RefusalPlace> Closure(int part)
		{
			if (_walk.Closed.TryGetValue(part, out var known))
				return known;

			// Follows the parts the members enter, so it is as deep as rules begin by calling others (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Closure(part));

			var places = new List<RefusalPlace>();
			var seen   = new HashSet<RefusalPlace>();

			foreach (var member in _walk.Members[part])
				foreach (var one in _walk.Begins[member])
				{
					if (one.Place is { } place)
						Add(place);
					else if (_walk.Part[one.Rule!] != part)
						foreach (var inside in Closure(_walk.Part[one.Rule!]))
							if (Entered(one.Rule!, inside))
								Add(inside);
				}

			_walk.Closed[part] = places;

			return places;

			void Add(RefusalPlace place)
			{
				_steps.Turns++;

				if (seen.Add(place))
					places.Add(place);
			}
		}

		/// <summary>
		/// Works out which reached rules can begin by recording nothing and going on (<see cref="Begin"/>'s answer for a
		/// body), what each body records where it begins, and the strongly connected parts of the rules entered there.
		/// </summary>
		/// <remarks>
		/// Whether a rule can begin empty depends on the rules it begins by entering, recursion among them included: worked
		/// out to a fixed point, from none and the callees first, again only for the callers of a rule that was found to —
		/// and not by entering each rule once and taking whatever a rule entered again says, which depends on where the walk
		/// came in.
		/// </remarks>
		void Empties()
		{
			var callers = new Dictionary<RuleSymbol, List<RuleSymbol>>();
			var callees = new Dictionary<RuleSymbol, List<RuleSymbol>>();

			foreach (var rule in _order)
			{
				_walk.Empty[rule] = false;
				callers[rule] = [];
				callees[rule] = [];
			}

			foreach (var rule in _order)
				foreach (var node in NodeWalk.Descendants(_graph.Bodies[rule]))
				{
					_steps.Turns++;

					if (node is Node.Call(var called, _) && callers.TryGetValue(called, out var calling))
					{
						calling.Add(rule);
						callees[rule].Add(called);
					}
				}

			// The callees first: a rule found empty late would otherwise send its callers round again, each a walk of
			// its body up to the rule — as many walks as a sequence has rules found empty one after another.
			var pending = new Queue<RuleSymbol>(CalleesFirst(callees, out var walked));
			var queued  = new HashSet<RuleSymbol>(pending);

			_steps.Turns += walked;

			var scratch = new List<Begun>();

			while (pending.Count > 0)
			{
				var rule = pending.Dequeue();

				queued.Remove(rule);
				scratch.Clear();

				if (_walk.Empty[rule] || !Begin(_graph.Bodies[rule], scratch, counted: false))
					continue;

				_walk.Empty[rule] = true;

				foreach (var caller in callers[rule])
					if (!_walk.Empty[caller] && queued.Add(caller))
						pending.Enqueue(caller);
			}

			foreach (var rule in _order)
			{
				var begun = new List<Begun>();

				Begin(_graph.Bodies[rule], begun, counted: false);

				_walk.Begins[rule] = begun;
			}

			Parts();
		}

		/// <summary>The strongly connected parts of the rules a body begins by entering (Tarjan's, on a stack of its own).</summary>
		void Parts()
		{
			var index   = new Dictionary<RuleSymbol, int>();
			var low     = new Dictionary<RuleSymbol, int>();
			var stack   = new Stack<RuleSymbol>();
			var onStack = new HashSet<RuleSymbol>();
			var walk    = new Stack<(RuleSymbol Rule, int Next)>();

			foreach (var root in _order)
			{
				if (index.ContainsKey(root))
					continue;

				Enter(root);

				while (walk.Count > 0)
				{
					DeepStack.Poll();

					var (rule, next) = walk.Pop();

					var begun = _walk.Begins[rule];

					// The next rule this one enters, gone into where it is new.
					while (next < begun.Count && begun[next].Rule is null)
						next++;

					if (next < begun.Count)
					{
						var entered = begun[next].Rule!;

						walk.Push((rule, next + 1));

						if (!index.ContainsKey(entered))
							Enter(entered);
						else if (onStack.Contains(entered))
							low[rule] = Math.Min(low[rule], index[entered]);

						continue;
					}

					// Every rule it enters is done: it closes a part where nothing it reached reaches above it.
					if (low[rule] == index[rule])
					{
						var members = new List<RuleSymbol>();

						RuleSymbol member;

						do
						{
							member = stack.Pop();
							onStack.Remove(member);
							_walk.Part[member] = _walk.Members.Count;
							members.Add(member);
						}
						while (!ReferenceEquals(member, rule));

						members.Sort((one, two) => _reached[one].CompareTo(_reached[two]));
						_walk.Members.Add(members);
					}

					if (walk.Count > 0)
					{
						var caller = walk.Peek().Rule;

						low[caller] = Math.Min(low[caller], low[rule]);
					}
				}
			}

			void Enter(RuleSymbol rule)
			{
				index[rule] = index.Count;
				low[rule]   = index[rule];
				stack.Push(rule);
				onStack.Add(rule);
				walk.Push((rule, 0));
			}
		}

		/// <summary>
		/// Adds to <paramref name="begun"/> what an attempt of <paramref name="node"/> records where it begins — its places,
		/// and the rules it enters, whose own places are theirs — and answers whether it can record nothing there and go on,
		/// so that what follows it records there too.
		/// </summary>
		bool Begin(Node node, List<Begun> begun, bool counted)
		{
			// Follows the body only, so it is as deep as the rule is written (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Begin(node, begun, counted));

			if (counted)
				_steps.Sets++;
			else
				_steps.Turns++;

			switch (node)
			{
				case Node.Literal { Text.Length: 0 }:
					return true;

				case Node.Literal or Node.Element:
					Record(node);

					return false;

				case Node.Guard guard:
				{
					var constant = guard.Text.Trim('(', ')', ' ');

					if (constant != "true")
						Record(node);

					return constant != "false";
				}

				// A negative look records its place where it refuses, naming nothing but the end of the input.
				case Node.Lookahead { IsPositive: false }:
					Record(node);

					// Where the look refuses, nothing after it is tried.
					return _walk.Refuses?.Invoke(node) != true;

				// A positive look records what it looks for where it began, and holds or not; one that only asks for a
				// negative look refuses where that does.
				case Node.Lookahead(_, var looked):
					return Begin(looked, begun, counted) || _walk.Refuses is null || looked is not Node.Lookahead { IsPositive: false };

				case Node.Sequence(var parts):
					foreach (var part in parts)
						if (!Begin(part, begun, counted))
							return false;

					return true;

				case Node.Choice choice:
				{
					var empty = false;

					if (choice.Selection is { } selection)
						Begin(selection.Selector, begun, counted);

					foreach (var alternative in choice.Nodes)
						empty |= Begin(alternative, begun, counted);

					return empty;
				}

				case Node.Repeat(var body, var min, _):
					return Begin(body, begun, counted) || min == 0;

				case Node.Counted(var body, var min, _):
					return Begin(body, begun, counted) || min is not CountBound.Items { Count: > 0 };

				case Node.Atomic(var body):       return Begin(body, begun, counted);
				case Node.Capture(_, var body):   return Begin(body, begun, counted);
				case Node.Construct(var body, _): return Begin(body, begun, counted);
				case Node.Marked(var body, _):    return Begin(body, begun, counted);
				case Node.Bind(_, var body, _):   return Begin(body, begun, counted);

				case Node.Call(var called, _) call:
				{
					if (called.IsBuiltIn && called.Name == "eof")
					{
						Record(node);

						return true;
					}

					// A rule that can begin nothing records only what places the refusal, and stops the turn.
					if (_beginNothing.Contains(called))
						return false;

					// The trivia is no lexeme's: what it reads records, where the input ran out, as the places inside it.
					if (!Woven(call) && Place(call) is { Kind: RefusalPlaceKind.Lexeme or RefusalPlaceKind.Words } place)
					{
						begun.Add(new Begun(place, null));

						return FirstSets.Nullable(call, _graph);
					}

					if (!_walk.Empty.TryGetValue(called, out var empty))
						return FirstSets.Nullable(call, _graph);

					begun.Add(new Begun(null, called));

					return empty;
				}

				default:
					return FirstSets.Nullable(node, _graph);
			}

			void Record(Node at)
			{
				if (Place(at) is { } place)
					begun.Add(new Begun(place, null));
			}
		}

		/// <summary>
		/// Which calls of a lexeme open its scope, over every publication: the outermost does, one inside a lexeme does
		/// not, the trivia's opens none, and a call met both ways is said so.
		/// </summary>
		/// <remarks>
		/// What a body is read inside depends only on the rule and on what it is read inside, and not on the publication
		/// that came to it: each is read once, from every publication's root and trivia at once.
		/// </remarks>
		Dictionary<Node, LexemeScope> Scopes(IReadOnlyList<Publication> publications)
		{
			var scopes  = new Dictionary<Node, LexemeScope>(NodeIdentity.Instance);
			var read    = new HashSet<(RuleSymbol Rule, Around Around)>();
			var pending = new Stack<(RuleSymbol Rule, Around Around)>();

			foreach (var publication in publications)
			{
				pending.Push((publication.Rule, Around.Nothing));

				if (_graph.Trivia.TryGetValue(publication.Rule, out var trivia))
					foreach (var node in NodeWalk.Descendants(trivia))
						if (node is Node.Call(var woven, _))
							pending.Push((woven, Around.Trivia));
			}

			while (pending.Count > 0)
			{
				var (rule, around) = pending.Pop();

				if (!read.Add((rule, around)) || !_graph.Bodies.TryGetValue(rule, out var body))
					continue;

				foreach (var node in NodeWalk.Descendants(body))
				{
					_steps.Scopes++;

					if (node is not Node.Call(var called, var arguments) call || called.IsBuiltIn && !_graph.Bodies.ContainsKey(called))
						continue;

					var inside = around;

					if (Woven(call))
						inside = Around.Trivia;
					else if (around != Around.Trivia && !_beginNothing.Contains(called) && arguments.Count == 0 && _machine!.ReadsOneLexeme(called))
					{
						var original = _graph.Original(call);
						var told     = around == Around.Nothing ? LexemeScope.Opens : LexemeScope.Nested;

						scopes[original] = scopes.TryGetValue(original, out var was) && was != told ? LexemeScope.Both : told;
						inside = Around.Lexeme;
					}

					pending.Push((called, inside));
				}
			}

			return scopes;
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
		/// <remarks>
		/// What a rule leaves depends on what the rules it calls leave, recursion among them included: worked out to a
		/// fixed point, the callees first, and a rule again only where something it calls grew — not a pass over every rule
		/// until none grows, which a chain written against the order of the rules would take a pass a rule.
		/// </remarks>
		HashSet<RuleSymbol> BeginNothing()
		{
			// For each rule, entered at the end (index 1) or at a character (index 2), the kinds of place it may leave the
			// reading at: bit 0 the end, bit 1 a character.
			var leaves  = _graph.Bodies.Keys.ToDictionary(static rule => rule, static _ => new int[3]);
			var callers = _graph.Bodies.Keys.ToDictionary(static rule => rule, static _ => new List<RuleSymbol>());
			var callees = _graph.Bodies.Keys.ToDictionary(static rule => rule, static _ => new List<RuleSymbol>());

			foreach (var pair in _graph.Bodies)
				foreach (var node in NodeWalk.Descendants(pair.Value))
				{
					_steps.BeginNothing++;

					if (node is Node.Call(var called, _) && callers.TryGetValue(called, out var calling))
					{
						calling.Add(pair.Key);
						callees[pair.Key].Add(called);
					}
				}

			var pending = new Queue<RuleSymbol>(CalleesFirst(callees, out var walked));
			var queued  = new HashSet<RuleSymbol>(pending);

			_steps.BeginNothing += walked;

			while (pending.Count > 0)
			{
				var rule = pending.Dequeue();

				queued.Remove(rule);

				// What a node leaves depends on what its calls leave, which may grow later: a node is worked out once an
				// attempt of its rule, for each kind it is entered at.
				var known = new Dictionary<Node, int>(NodeIdentity.Instance);
				var grown = false;

				for (var from = 1; from <= 2; from++)
				{
					var to = Leaves(_graph.Bodies[rule], from, leaves, known);

					if ((leaves[rule][from] | to) != leaves[rule][from])
					{
						leaves[rule][from] |= to;
						grown = true;
					}
				}

				if (grown)
					foreach (var caller in callers[rule])
						if (queued.Add(caller))
							pending.Enqueue(caller);
			}

			return [.. leaves.Where(static one => (one.Value[1] | one.Value[2]) == 0).Select(static one => one.Key)];
		}

		/// <summary>
		/// Every rule of <paramref name="callees"/>, each after the rules it calls but where they call it back: a depth-first
		/// walk's post-order, which takes <paramref name="steps"/>.
		/// </summary>
		static List<RuleSymbol> CalleesFirst(Dictionary<RuleSymbol, List<RuleSymbol>> callees, out long steps)
		{
			var order   = new List<RuleSymbol>();
			var visited = new HashSet<RuleSymbol>();
			var walk    = new Stack<(RuleSymbol Rule, int Next)>();

			steps = 0;

			foreach (var root in callees.Keys)
			{
				if (!visited.Add(root))
					continue;

				walk.Push((root, 0));

				while (walk.Count > 0)
				{
					DeepStack.Poll();

					steps++;

					var (rule, next) = walk.Pop();

					var called = callees[rule];

					if (next < called.Count)
					{
						walk.Push((rule, next + 1));

						if (visited.Add(called[next]))
							walk.Push((called[next], 0));

						continue;
					}

					order.Add(rule);
				}
			}

			return order;
		}

		/// <summary>
		/// The kinds of place a node may leave a reading at, entered at the kinds in <paramref name="from"/>: what it leaves
		/// entered at each kind, joined, since a reading entered at either goes on from there alone.
		/// </summary>
		/// <remarks>
		/// Each kind is worked out once an attempt and kept in <paramref name="known"/> (three bits a kind, the highest
		/// saying it is known): a repetition asks its body up to five times, so without it the work grew as five to the
		/// power of how deeply repetitions nest.
		/// </remarks>
		int Leaves(Node node, int from, Dictionary<RuleSymbol, int[]> leaves, Dictionary<Node, int> known)
		{
			const int End       = 1;
			const int Character = 2;

			_steps.BeginNothing++;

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

		/// <summary>Whether every character a rule can begin with is spacing: what it names is said after the rest. Once a rule.</summary>
		bool BeginsWithSpacing(RuleSymbol rule)
		{
			if (_spacing.TryGetValue(rule, out var known))
				return known;

			var first = new List<Node>();

			if (_graph.Bodies.TryGetValue(rule, out var body))
				Terminals(body, first, []);

			return _spacing[rule] = first.Count > 0 && first.All(static one => one switch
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

			_steps.Spacing++;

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
