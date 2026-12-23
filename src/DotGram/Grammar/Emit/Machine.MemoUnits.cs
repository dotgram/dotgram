using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The units of the memo of failures: every place of a reader over tokens that can still refuse
/// after a call that reaches the grammar's recursion has returned, what its verdict there depends
/// on beside the token it began at, and the bit it asks and sets where the reader writes it as a
/// method.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why units.</b> <c>Machine.Memo.cs</c> remembers the entries of the recursion, on the reasoning
/// that a rule anywhere else is read a bounded number of times at a position. That holds while the
/// entries' successes are remembered. Where they are not, an entry that succeeded is entered again
/// by the next alternative above it, and whatever failed under it after a long successful reading
/// fails again at full cost. A unit is such a place: a rule's method, an alternative of a choice, an
/// option's body, a turn of a repetition, or a rule read in place of its call, which is a unit of
/// every rule it is written into.
/// </para>
/// <para>
/// <b>The analysis</b> (<see cref="MemoUnits.Analyse"/>) is a function of the graph and of a few
/// facts the machine hands it, and says of every unit one of three things. <i>Keyed plainly</i>:
/// its verdict is a function of the token it begins at. <i>Keyed with the rule's start</i>: a
/// <c>when</c> guard, a <c>switch</c> selector or a back-reference inside it reads something the
/// rule handed it — a capture made before the unit, the text of the rule so far, the value a fold
/// has so far — which over tokens is a function of where the rule began, so the key takes that
/// token as well. <i>Not remembered</i>, with the reason: what <c>Machine.Memo.cs</c> refuses of a
/// rule, asked of the unit, and a unit read only inside a look, where nothing is recorded. Beside
/// that, whether a strength is in the key: a unit of a rule written with binding powers that reads
/// the strength past its own entry.
/// </para>
/// <para>
/// <b>What is written,</b> and only where <see cref="GramCompilerOptions.MemoUnitBudget"/> says:
/// the test where a unit's method begins and the set where it fails, in a store of its own on the
/// tape (<c>Support.MemoUnits.cs</c>) that nothing is written to until the reading is armed. A
/// reading is armed by its own work: the entries of the rules that probe the stack are counted
/// where they probe it, and past the budget times the tokens of the input the units begin to
/// remember. The method's strength and the ceiling it is handed go into the key as they are, since
/// the test stands before the method's own; a unit written in place has no method, and is left to
/// the method around it.
/// </para>
/// <para>
/// A failure remembered outside a look answers inside one as well, as an entry's does; one read
/// inside a look is not remembered here.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>What a unit is in the grammar.</summary>
	internal enum UnitKind
	{
		/// <summary>An entry of the recursion, which <c>Machine.Memo.cs</c> remembers already.</summary>
		Entry,

		/// <summary>A rule's method.</summary>
		Rule,

		/// <summary>An alternative of a choice.</summary>
		Alternative,

		/// <summary>An option's body.</summary>
		Option,

		/// <summary>A turn of a repetition.</summary>
		Turn,

		/// <summary>A rule read in place of a call of it.</summary>
		InPlace,
	}

	/// <summary>What a unit's verdict is a function of.</summary>
	internal enum UnitKey
	{
		/// <summary>The token it begins at.</summary>
		Plain,

		/// <summary>That, and the token its rule began at.</summary>
		Start,

		/// <summary>Neither: it is not remembered.</summary>
		None,
	}

	/// <summary>One unit, as the analysis found it and as the reader then wrote it.</summary>
	internal sealed class MemoUnit(int id, UnitKind kind, RuleSymbol rule, Node? node, string place)
	{
		/// <summary>Its number in the store's keys.</summary>
		public int Id { get; } = id;

		public UnitKind Kind { get; } = kind;

		/// <summary>The rule it is a unit of.</summary>
		public RuleSymbol Rule { get; } = rule;

		/// <summary>The node it is, or null for a rule's method.</summary>
		public Node? Node { get; } = node;

		/// <summary>Where it stands, for the table: the rule, and which of its choices or repetitions.</summary>
		public string Place { get; } = place;

		public UnitKey Key { get; set; }

		/// <summary>Whether a strength is in the key.</summary>
		public bool Strength { get; set; }

		/// <summary>Why it is not remembered, where it is not.</summary>
		public string? Why { get; set; }

		/// <summary>What the rule hands it that a guard, a selector or a back-reference inside it reads.</summary>
		public List<string> Handed { get; } = [];

		/// <summary>How the reader wrote it: <c>method</c> where it asks and sets a bit, otherwise why it does not.</summary>
		public string? Written { get; set; }

		/// <summary>How many characters the test and the set added to its method.</summary>
		public int Added { get; set; }
	}

	/// <summary>The analysis of units, apart from any machine.</summary>
	internal static class MemoUnits
	{
		/// <summary>What the analysis is told of the rules beside their bodies.</summary>
		internal sealed class Facts
		{
			/// <summary>Whether a rule is an entry of the recursion.</summary>
			public required Func<RuleSymbol, bool> Entry { get; init; }

			/// <summary>Why an entry is not remembered, or null where it is.</summary>
			public required Func<RuleSymbol, string?> EntryWhy { get; init; }

			/// <summary>Whether a call of a rule is read as the rule's body, where the call stands.</summary>
			public required Func<RuleSymbol, bool> InPlace { get; init; }

			/// <summary>Why nothing of a rule is remembered — it gives back, it counts its entries — or null.</summary>
			public required Func<RuleSymbol, string?> RuleWhy { get; init; }

			/// <summary>Why one node of a rule makes a reading depend on more than where it begins, or null.</summary>
			public required Func<RuleSymbol, Node, string?> NodeWhy { get; init; }

			/// <summary>Why a rule called makes its caller's reading depend on more than where it begins, or null.</summary>
			public required Func<RuleSymbol, string?> CalledWhy { get; init; }

			/// <summary>Whether a guard reads the value a fold has so far.</summary>
			public required Func<RuleSymbol, Node.Guard, bool> ReadsFold { get; init; }
		}

		/// <summary>
		/// Every unit of the rules given, in the order a walk of them meets it: the rule's own method
		/// first, then what stands inside it.
		/// </summary>
		public static List<MemoUnit> Analyse(RecognitionGraph graph, IReadOnlyList<RuleSymbol> rules, Facts facts)
		{
			var reaching = Reaching(graph, rules, facts);
			var units    = new List<MemoUnit>();

			foreach (var rule in rules)
			{
				if (facts.InPlace(rule) || !graph.Bodies.TryGetValue(rule, out var body))
					continue;

				if (facts.Entry(rule))
				{
					var entry = new MemoUnit(units.Count, UnitKind.Entry, rule, null, rule.Name);

					entry.Why = facts.EntryWhy(rule);
					entry.Key = entry.Why is null ? UnitKey.Plain : UnitKey.None;

					units.Add(entry);
				}
				else if (reaching.Contains(rule) && RefusesAfter(graph, facts, reaching, body, false).Refuses)
				{
					units.Add(Classify(graph, facts, new MemoUnit(units.Count, UnitKind.Rule, rule, null, rule.Name), body, body, looked: false));
				}

				Inside(graph, facts, reaching, units, rule, body);
			}

			return units;
		}

		/// <summary>The units inside one rule's body.</summary>
		static void Inside(RecognitionGraph graph, Facts facts, HashSet<RuleSymbol> reaching, List<MemoUnit> units, RuleSymbol rule, Node body)
		{
			var ordinal = 0;
			var pending = new Stack<(Node Node, bool Looked)>();

			pending.Push((body, false));

			while (pending.Count > 0)
			{
				var (node, looked) = pending.Pop();

				switch (node)
				{
					case Node.Choice { Nodes.Count: > 1 } choice:
						ordinal++;

						for (var i = 0; i < choice.Nodes.Count; i++)
							if (RefusesAfter(graph, facts, reaching, choice.Nodes[i], false).Refuses)
								units.Add(Classify(
									graph, facts,
									new MemoUnit(units.Count, UnitKind.Alternative, rule, choice.Nodes[i], $"{rule.Name} #{ordinal} alternative {i + 1}/{choice.Nodes.Count}"),
									body, choice.Nodes[i], looked));

						break;

					case Node.Repeat repeat:
						ordinal++;

						if (RefusesAfter(graph, facts, reaching, repeat.Body, false).Refuses)
						{
							var option = repeat is { Min: 0, Max: 1 };

							units.Add(Classify(
								graph, facts,
								new MemoUnit(units.Count, option ? UnitKind.Option : UnitKind.Turn, rule, repeat.Body, $"{rule.Name} #{ordinal} {(option ? "option" : "turn")}"),
								body, repeat.Body, looked));
						}

						break;

					case Node.Call(var called, _) when facts.InPlace(called) && graph.Bodies.TryGetValue(called, out var copied):
						if (RefusesAfter(graph, facts, reaching, copied, false).Refuses)
						{
							ordinal++;
							units.Add(Classify(
								graph, facts,
								new MemoUnit(units.Count, UnitKind.InPlace, rule, node, $"{rule.Name} #{ordinal} in place {called.Name}"),
								body, node, looked));
						}

						break;
				}

				// In the order written: the stack gives back the last pushed first.
				foreach (var child in node.Children.Reverse())
					pending.Push((child, looked || node is Node.Lookahead));
			}
		}

		/// <summary>The rules from which an entry of the recursion is reached, through any chain of calls: the entries, and whatever calls one of these.</summary>
		static HashSet<RuleSymbol> Reaching(RecognitionGraph graph, IReadOnlyList<RuleSymbol> rules, Facts facts)
		{
			var reaching = new HashSet<RuleSymbol>(rules.Where(facts.Entry));

			for (var changed = true; changed; )
			{
				changed = false;

				foreach (var rule in rules)
				{
					if (reaching.Contains(rule) || !graph.Bodies.TryGetValue(rule, out var body))
						continue;

					foreach (var node in NodeWalk.Descendants(body))
					{
						if (node is Node.Call(var called, _) && reaching.Contains(called))
						{
							reaching.Add(rule);
							changed = true;

							break;
						}
					}
				}
			}

			return reaching;
		}

		/// <summary>Whether reading a node can pass a call that reaches the recursion.</summary>
		static bool Reaches(HashSet<RuleSymbol> reaching, Node node)
		{
			foreach (var one in NodeWalk.Descendants(node))
				if (one is Node.Call(var called, _) && reaching.Contains(called))
					return true;

			return false;
		}

		/// <summary>
		/// Whether a node can refuse after a call that reaches the recursion has returned, where
		/// <paramref name="returned"/> says one may have before the node is read; and whether one
		/// may have once the node is.
		/// </summary>
		/// <remarks>
		/// Syntactic, and on the side of more units: a choice is taken to refuse wherever one of its
		/// alternatives does, since which of them the reader writes in place, with no method of its
		/// own to carry a bit, is not the graph's to say.
		/// </remarks>
		static (bool Refuses, bool After) RefusesAfter(RecognitionGraph graph, Facts facts, HashSet<RuleSymbol> reaching, Node node, bool returned)
		{
			// As deep as a body is nested, and through a call read in place into the body it stands for (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => RefusesAfter(graph, facts, reaching, node, returned));

			switch (node)
			{
				case Node.Empty or Node.Reading or Node.Condition:
					return (false, returned);

				case Node.Call(var called, _):
					if (facts.InPlace(called) && graph.Bodies.TryGetValue(called, out var copied))
						return RefusesAfter(graph, facts, reaching, copied, returned);

					return (returned, returned || reaching.Contains(called));

				case Node.Sequence(var nodes):
				{
					var refuses = false;
					var after   = returned;

					foreach (var one in nodes)
					{
						var (refused, next) = RefusesAfter(graph, facts, reaching, one, after);

						refuses |= refused;
						after    = next;
					}

					return (refuses, after);
				}

				case Node.Choice choice:
				{
					var refuses = choice.Selection is not null && returned;
					var after   = returned;

					foreach (var one in choice.Nodes)
					{
						var (refused, next) = RefusesAfter(graph, facts, reaching, one, returned);

						refuses |= refused;
						after   |= next;
					}

					return (refuses, after);
				}

				case Node.Repeat(var turn, var min, _):
				{
					var reaches = Reaches(reaching, turn);

					return (min > 0 && RefusesAfter(graph, facts, reaching, turn, returned || min > 1 && reaches).Refuses, returned || reaches);
				}

				case Node.Counted(var turn, _, _):
				{
					var reaches = Reaches(reaching, turn);

					return (RefusesAfter(graph, facts, reaching, turn, returned || reaches).Refuses, returned || reaches);
				}

				// A negative look refuses where its body was read through.
				case Node.Lookahead(var positive, var looked):
				{
					var reaches = Reaches(reaching, looked);

					return (positive ? RefusesAfter(graph, facts, reaching, looked, returned).Refuses : returned || reaches, returned || reaches);
				}

				case Node.Atomic(var kept):
					return RefusesAfter(graph, facts, reaching, kept, returned);

				case Node.Marked(var marked, _):
					return RefusesAfter(graph, facts, reaching, marked, returned);

				case Node.Capture(_, var captured):
					return RefusesAfter(graph, facts, reaching, captured, returned);

				case Node.Bind(_, var bound, _):
					return RefusesAfter(graph, facts, reaching, bound, returned);

				case Node.Construct(var built, _):
					return RefusesAfter(graph, facts, reaching, built, returned);

				// A terminal, a guard, a back-reference, a recognizer of the host: it refuses where it stands.
				default:
					return (returned, returned);
			}
		}

		/// <summary>What a unit's verdict depends on beside the token it begins at.</summary>
		/// <param name="body">The body of the rule the unit is in.</param>
		/// <param name="read">What the unit reads: the rule's body, the alternative, the turn, the call read in place.</param>
		/// <param name="looked">Whether the unit stands inside a look.</param>
		static MemoUnit Classify(RecognitionGraph graph, Facts facts, MemoUnit unit, Node body, Node read, bool looked)
		{
			var rule   = unit.Rule;
			var inside = NodeWalk.ByIdentity(Within(graph, facts, read));

			unit.Why = facts.RuleWhy(rule) ?? (looked ? "inside a look" : null);

			foreach (var node in inside)
			{
				if (unit.Why is not null)
					break;

				unit.Why = facts.NodeWhy(rule, node) ?? (node is Node.Call(var called, _) ? facts.CalledWhy(called) : null);
			}

			// What the rule made before the unit, which a guard inside it may name; a rule's own method is handed nothing.
			var captures = new HashSet<string>(StringComparer.Ordinal);
			var bindings = new HashSet<TextBinding>();

			if (unit.Kind != UnitKind.Rule)
				foreach (var node in NodeWalk.Descendants(body))
				{
					if (inside.Contains(node))
						continue;

					if (node is Node.Capture(var name, _))
						captures.Add(name);

					if (node is Node.Bind(var binding, _, _))
						bindings.Add(binding);
				}

			foreach (var node in inside)
			{
				switch (node)
				{
					case Node.Guard guard when unit.Kind != UnitKind.Rule:
						if (CSharpEmitter.Uses(graph, guard.Text, "parserText") || CSharpEmitter.Uses(graph, guard.Text, "parserSpan"))
							Hand(unit, "the rule's text so far");

						if (facts.ReadsFold(rule, guard))
							Hand(unit, "the value so far");

						foreach (var name in captures)
							if (CSharpEmitter.Uses(graph, guard.Text, name))
								Hand(unit, name);

						break;

					case Node.Same(var binding, _) when bindings.Contains(binding):
						Hand(unit, "$" + binding.Name);
						break;

					case Node.Counted(_, var min, var max):
						foreach (var bound in new[] { min, max })
							if (bound is CountBound.Length(var counted, _) && bindings.Contains(counted))
								Hand(unit, "#" + counted.Name);

						break;
				}
			}

			unit.Handed.Sort(StringComparer.Ordinal);

			unit.Key = unit.Why is not null ? UnitKey.None : unit.Handed.Count > 0 ? UnitKey.Start : UnitKey.Plain;

			// A strength is read past the unit's entry where an alternative written at one stands below it.
			unit.Strength = graph.Climbing.TryGetValue(rule, out var levels) &&
				inside.Any(node => !ReferenceEquals(node, unit.Node) && levels.ContainsKey(node));

			return unit;
		}

		static void Hand(MemoUnit unit, string what)
		{
			if (!unit.Handed.Contains(what))
				unit.Handed.Add(what);
		}

		/// <summary>The nodes a unit reads without a call: its own, and those of the rules read in place of a call inside it.</summary>
		static IEnumerable<Node> Within(RecognitionGraph graph, Facts facts, Node read)
		{
			var pending = new Stack<Node>();
			var copied  = new HashSet<RuleSymbol>();

			pending.Push(read);

			while (pending.Count > 0)
			{
				foreach (var node in NodeWalk.Descendants(pending.Pop()))
				{
					yield return node;

					if (node is Node.Call(var called, _) && facts.InPlace(called) && copied.Add(called) && graph.Bodies.TryGetValue(called, out var body))
						pending.Push(body);
				}
			}
		}
	}

	/// <summary>The units of this machine's rules, where it was asked for them (<see cref="ChooseUnits"/>).</summary>
	internal IReadOnlyList<MemoUnit> Units => _units;

	readonly List<MemoUnit> _units = [];

	/// <summary>The units that are a node of the graph, by the node: what the reader asks where it writes a part.</summary>
	readonly Dictionary<Node, MemoUnit> _unitNodes = new(NodeIdentity.Instance);

	/// <summary>The units that are a rule's method, by the rule.</summary>
	readonly Dictionary<RuleSymbol, MemoUnit> _unitRules = [];

	/// <summary>Whether the strengths of this machine's rules fit the bits a key gives them.</summary>
	bool _unitStrengths;

	/// <summary>Whether the reader wrote anything that names the store: set as it is written, and read by what is written after the methods.</summary>
	bool _unitsWritten;

	/// <summary>Whether this machine's reader may remember where its units failed: asked for, over tokens, and not traced.</summary>
	/// <remarks>A trace build says what it entered and left, and a unit answered from the store is a frame it never opened.</remarks>
	bool RemembersUnits => _settings.UnitBudget is not null && OverKinds && Tracing is null;

	/// <summary>Whether this machine's reader counts the entries of its recursion: to arm the units, or for a hook.</summary>
	bool CountsUnitWork => OverKinds && (_settings.MeasuresUnitWork || RemembersUnits && _units.Exists(static unit => unit is { Kind: not UnitKind.Entry, Key: not UnitKey.None }));

	/// <summary>The units of the rules the readers read, found once the rules that give back and the entries remembered are known.</summary>
	void ChooseUnits(IReadOnlyList<RuleSymbol> rules)
	{
		_units.Clear();
		_unitNodes.Clear();
		_unitRules.Clear();

		if (_settings.UnitBudget is null || !OverKinds)
			return;

		var whole =
			BufferedInput || BufferedBytes ? "buffered" :
			ReadsRecovery ? "recover" :
			null;

		// Under a version a hook that names the context refuses nothing, of a unit as of an entry: the stamp in the key answers for it.
		_underVersion = Versioned;

		var reach   = MemoReach(rules);
		var refused = _memoRefused.ToDictionary(static one => one.Rule, static one => one.Why);

		_units.AddRange(MemoUnits.Analyse(_graph, rules, new MemoUnits.Facts
		{
			Entry     = Deepens,
			EntryWhy  = rule => whole ?? (refused.TryGetValue(rule, out var why) ? why : _memo.ContainsKey(rule) ? null : "the memo of failures is off"),
			InPlace   = MeantInPlace,
			RuleWhy   = rule => whole ?? (_opens is not null && _opens.Contains(rule) ? "gives back" : Reentry.Bounded(_graph, rule) ? "counted" : null),
			NodeWhy   = MemoRefusal,
			CalledWhy = rule => reach.TryGetValue(rule, out var why) ? why : null,
			ReadsFold = (rule, guard) => GuardAccumulator(rule, guard) is not null,
		}));

		_underVersion = false;

		foreach (var unit in _units)
		{
			if (unit.Kind == UnitKind.Rule)
				_unitRules[unit.Rule] = unit;
			else if (unit.Node is { } node && unit.Kind != UnitKind.Entry)
				_unitNodes[node] = unit;
		}

		// A strength and a ceiling share the low word of a key's second half, fifteen bits and sixteen.
		_unitStrengths = _graph.Powers.Values.All(static power => power is >= 0 and < UnitStrengths) &&
			_graph.Climbing.Values.All(static levels => levels.Values.All(static level => level is >= 0 and < UnitStrengths));
	}

	/// <summary>
	/// The budget a build would be given were the units written by default, in entries of the recursion a token:
	/// provisional. The honest texts of the shipped grammars' tests make at most 3.5, and a nest of brackets left
	/// open, which the entries' own bits already read in time linear in its depth, 5; so 4 would arm what needs no
	/// arming, and 16 leaves a factor of three. To be set again once the grammars' shared prefixes are folded.
	/// </summary>
	internal const int ProvisionalUnitBudget = 16;

	/// <summary>One past the greatest strength a key can hold.</summary>
	const int UnitStrengths = 0x7FFF;

	/// <summary>The unit a rule's method is, where the reader may write its bit; null otherwise.</summary>
	MemoUnit? UnitOf(RuleSymbol rule)
	{
		return RemembersUnits && _unitRules.TryGetValue(rule, out var unit) ? unit : null;
	}

	/// <summary>
	/// A part of a rule as the reader wrote it, with the unit's test before it and its set where it
	/// fails, where the part is a unit that is remembered; as it was otherwise.
	/// </summary>
	/// <remarks>
	/// A part handed locals of its rule by reference may write them before it refuses, and an answer from the store
	/// writes none of them. That is the same to the rule only because every caller of a part puts those locals back
	/// where the part failed (ReaderWriter.Called, what it hands back as <c>Undo</c>) and reads none of them after a
	/// failure: a change to how a part hands its outputs back has to keep that, or leave such a part out here.
	/// </remarks>
	/// <param name="power">Whether the part is handed the strength its rule was entered at.</param>
	/// <param name="ceiling">Whether it is handed the ceiling the turn before left.</param>
	/// <param name="starts">Whether its rule has a start to hand it: the word <c>start</c>, which the part is handed where it names it.</param>
	string UnitPart(Node part, string written, bool power, bool ceiling, bool starts)
	{
		if (!RemembersUnits || !_unitNodes.TryGetValue(part, out var unit))
			return written;

		if (Unwritten(unit, written, power || ceiling, starts) is { } why)
		{
			unit.Written = why;

			return written;
		}

		var extra = UnitExtra(unit, power, ceiling);
		var text  = new System.Text.StringBuilder();

		text.Append(UnitAsked(unit, extra));
		text.Append(written.Replace(UnitRefused, "goto UnitFailed;"));

		if (!written.EndsWith(Lines.Ending, StringComparison.Ordinal))
			text.Append(Lines.Ending);

		text.Append(Lines.Ending);
		text.Append(UnitLeft(unit, extra));

		unit.Written  = "method";
		unit.Added    = text.Length - written.Length;
		_unitsWritten = true;

		return text.ToString();
	}

	/// <summary>
	/// A rule's method that is a unit: its body as rendered, with the test before it and the set
	/// where it fails. False where nothing was written, and the body is the caller's to write.
	/// </summary>
	bool UnitRule(Writer file, MemoUnit unit, string body)
	{
		var power = _graph.Climbing.ContainsKey(unit.Rule);

		if (Unwritten(unit, body, power, starts: false) is { } why)
		{
			unit.Written = why;

			return false;
		}

		var extra = UnitExtra(unit, power, ceiling: false);
		var asked = UnitAsked(unit, extra);
		var moved = body.Replace(UnitRefused, "goto UnitFailed;");
		var left  = UnitLeft(unit, extra);

		file.Write(asked);
		file.Write(moved);
		file.Line();
		file.Write(left);

		unit.Written  = "method";
		unit.Added    = asked.Length + moved.Length - body.Length + Lines.Ending.Length + left.Length;
		_unitsWritten = true;

		return true;
	}

	/// <summary>How a method refuses, as every reader writes it.</summary>
	const string UnitRefused = "return -1;";

	/// <summary>Why a unit's method is written without a bit, or null where it takes one.</summary>
	string? Unwritten(MemoUnit unit, string written, bool strengths, bool starts)
	{
		if (unit.Key == UnitKey.None)
			return "not remembered";

		if (!written.Contains(UnitRefused, StringComparison.Ordinal))
			return "never refuses as written";

		if (unit.Key == UnitKey.Start && !starts)
			return "its rule keeps no start to hand it";

		if (strengths && !_unitStrengths)
			return "a strength of the grammar is too great for a key";

		// The key is the position the method was entered at, read again where it fails.
		if (System.Text.RegularExpressions.Regex.IsMatch(written, @"(?<![\w.])pos\s*(=[^=]|\+\+|--|[-+]=)"))
			return "moves the position it was entered at";

		return null;
	}

	/// <summary>
	/// The second half of a unit's key, as C#: the token the rule began at above, where the unit is
	/// keyed with it, and the strength and the ceiling the method is handed below.
	/// </summary>
	static string UnitExtra(MemoUnit unit, bool power, bool ceiling)
	{
		var low = (power, ceiling) switch
		{
			(true, true)  => "(uint)(power << 16 | (ceiling & 0xFFFF))",
			(true, false) => "(uint)(power << 16)",
			(false, true) => "(uint)(ceiling & 0xFFFF)",
			_             => "",
		};

		if (unit.Key == UnitKey.Start)
			return low.Length > 0 ? $"(long)start << 32 | {low}" : "(long)start << 32";

		return low.Length > 0 ? "(long)" + low : "0L";
	}

	/// <summary>The store asked where a unit's method begins: failed here already, fail again.</summary>
	/// <remarks>
	/// After the count of a rule's entries, where a build counts them: an answer is one entry, as a reading would have been.
	/// Under a version (Machine.Memo.cs) what the unit is entered under is one more part of its key, taken where the
	/// method begins.
	/// </remarks>
	string UnitAsked(MemoUnit unit, string extra)
	{
		var id   = unit.Id.ToString(CultureInfo.InvariantCulture);
		var text = new System.Text.StringBuilder();
		var held = extra == "0L" ? extra : "unitKey";

		// Taken where the method begins: the ceiling is a local the loop of a climbing rule moves.
		if (held != extra)
			text.Append("var unitKey = ").Append(extra).Append(';').Append(Lines.Ending).Append(Lines.Ending);

		if (Versioned)
		{
			text.Append("var unitEntered = ").Append(StampNow).Append(';').Append(Lines.Ending).Append(Lines.Ending);
			text.Append("if (unitCredit < 0 && ways.UnitFailed(").Append(id).Append(", pos, ").Append(held).Append(", unitEntered))").Append(Lines.Ending);
			text.Append("\treturn -1;").Append(Lines.Ending).Append(Lines.Ending);

			return text.ToString();
		}

		text.Append("if (unitCredit < 0 && ways.UnitFailed(").Append(id).Append(", pos, ").Append(held).Append("))").Append(Lines.Ending);

		text.Append("\treturn -1;").Append(Lines.Ending).Append(Lines.Ending);

		return text.ToString();
	}

	/// <summary>The one place a unit's method fails through, which remembers it.</summary>
	string UnitLeft(MemoUnit unit, string extra)
	{
		var id   = unit.Id.ToString(CultureInfo.InvariantCulture);
		var held = extra == "0L" ? extra : "unitKey";

		if (Versioned)
			return
				"UnitFailed:" + Lines.Ending +
				$"if (unitCredit < 0 && {StampStands("unitEntered")}) UnitFail({id}, pos, {held}, unitEntered);" + Lines.Ending +
				"return -1;" + Lines.Ending;

		return
			"UnitFailed:" + Lines.Ending +
			$"if (unitCredit < 0) UnitFail({id}, pos, {held});" + Lines.Ending +
			"return -1;" + Lines.Ending;
	}

	/// <summary>The count of the recursion's entries, written where a rule probes the stack: past the budget the units remember.</summary>
	/// <remarks>
	/// The entries left before the reading is armed, kept in the reader itself rather than on the tape: one decrement of a
	/// field the reader already holds where it probes, and one sign test where a unit begins. The reading is armed once the
	/// count is below nought, and a reading carried onto another stack takes it there and back as a register.
	/// </remarks>
	void UnitWorked(Writer file)
	{
		if (!CountsUnitWork)
			return;

		file.Line("unitCredit--;");
		file.Line();

		_unitsWritten = true;
	}

	/// <summary>The register that counts down to arming, where the reader wrote anything of the units.</summary>
	IEnumerable<(string Type, string Name)> UnitRegisters()
	{
		if (_unitsWritten)
			yield return ("long", "unitCredit");
	}

	/// <summary>The reader's half of the set: nothing a look refuses is recorded, so nothing read inside one is remembered here.</summary>
	/// <param name="looks">Whether anything this reader reads is read inside a look.</param>
	void UnitMethods(Writer header, bool looks)
	{
		if (!_unitsWritten || !RemembersUnits)
			return;

		header.Line();
		header.Line("/// <summary>Remembers that a unit entered at <paramref name=\"pos\"/> failed there (Machine.MemoUnits.cs).</summary>");

		using (header.Block(Versioned ? "void UnitFail(int unit, int pos, long key, int stamp)" : "void UnitFail(int unit, int pos, long key)"))
		{
			if (looks)
			{
				header.Line("// A reading outside the look that met the bit would record nothing, and what was expected there would go unsaid.");
				header.Line("if (failure.Looking > 0)");
				header.Then("return;");
				header.Line();
			}

			header.Line(Versioned ? "ways.UnitFail(unit, pos, key, stamp);" : "ways.UnitFail(unit, pos, key);");
		}
	}

	/// <summary>The entry's half, once the reader is made: nothing remembered, and the entries this input may make before it is armed.</summary>
	void UnitsBegun(Writer file)
	{
		if (!_unitsWritten)
			return;

		var scale = RemembersUnits ? _settings.UnitBudget!.Value : -1;

		file.Line("// The units remember nothing until the reading has done the work of its budget (Machine.MemoUnits.cs).");
		file.Line($"reader.unitCredit = ways.UnitsBegin(text.Length - pos + 1, {scale.ToString(CultureInfo.InvariantCulture)});");
	}

	/// <summary>
	/// The entry's reading, <paramref name="read"/>, into <c>end</c>, and where the store is written its half after the
	/// reading: what it remembered is let go, and its work told where a hook asks. In a <c>finally</c>, so that a
	/// construction which throws does not hand the pool a tape still holding the keys of its reading.
	/// </summary>
	void ReadUnits(Writer file, string read)
	{
		if (!_unitsWritten)
		{
			file.Line($"var end = {read};");
			file.Line();

			return;
		}

		file.Line("int end;");
		file.Line();

		using (file.Block("try"))
			file.Line($"end = {read};");

		file.Line("finally");

		using (file.Block(""))
			file.Line("ways.UnitsEnd(text.Length - pos + 1, reader.unitCredit);");

		file.Line();
	}

	/// <summary>Whether the tape of this machine's file carries the store.</summary>
	internal bool WritesUnits => _unitsWritten;

	/// <summary>Whether it tells a hook how much work a reading made.</summary>
	internal bool MeasuresUnitWork => _unitsWritten && _settings.MeasuresUnitWork;

	/// <summary>
	/// The units as lines of the carriers report, where the machine was asked for them: a line of
	/// counts, then a line a unit.
	/// </summary>
	internal IEnumerable<string> UnitLines(string machine)
	{
		if (_units.Count == 0)
			yield break;

		var others = _units.Where(static unit => unit.Kind != UnitKind.Entry).ToList();

		yield return
			$"units {machine}: entries {_units.Count - others.Count}" +
			$"; rules {others.Count(static unit => unit.Kind == UnitKind.Rule)}" +
			$"; alternatives {others.Count(static unit => unit.Kind == UnitKind.Alternative)}" +
			$"; options {others.Count(static unit => unit.Kind == UnitKind.Option)}" +
			$"; turns {others.Count(static unit => unit.Kind == UnitKind.Turn)}" +
			$"; in place {others.Count(static unit => unit.Kind == UnitKind.InPlace)}" +
			$"; plain {others.Count(static unit => unit.Key == UnitKey.Plain)}" +
			$"; with start {others.Count(static unit => unit.Key == UnitKey.Start)}" +
			$"; not {others.Count(static unit => unit.Key == UnitKey.None)}" +
			$"; strength {others.Count(static unit => unit.Strength)}" +
			$"; written {others.Count(static unit => unit.Written == "method")}" +
			$"; added {others.Sum(static unit => unit.Added)}";

		// A unit a line, its facts between bars: number, kind, place, key, strength, why not, what it reads, how written, characters added.
		foreach (var unit in _units)
			yield return string.Join(
				" | ",
				$"unit {machine}",
				unit.Id.ToString(CultureInfo.InvariantCulture),
				unit.Kind.ToString(),
				unit.Place,
				unit.Key switch { UnitKey.Plain => "plain", UnitKey.Start => "with start", _ => "not" },
				unit.Strength ? "strength" : "",
				unit.Why ?? "",
				string.Join(", ", unit.Handed),
				unit.Kind == UnitKind.Entry ? "" : unit.Written ?? "in place",
				unit.Added.ToString(CultureInfo.InvariantCulture));
	}
}
