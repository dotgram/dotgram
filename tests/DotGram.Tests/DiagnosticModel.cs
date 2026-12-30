using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

using DotGram.Grammar;
using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;

namespace DotGram.Tests;

/// <summary>
/// What a refusal names, executed naively: a backtracking interpreter over the recognition graph that
/// records every refusal of a terminal and answers the outcome, the place and the ordered list of what
/// was expected there, as one rule says them for every machine and every form.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ReferenceInterpreter"/> answers whether a text reads; this answers what a refusal of it
/// says, and it shares no code with the emitter: the machines are held to it, not it to them. The rule
/// it executes:
/// </para>
/// <list type="number">
/// <item>A repetition stopped below its maximum records what an attempt of its next turn records. The
/// interpreter tries that turn, so it records it; a repetition at its maximum tries nothing.</item>
/// <item>Which rules read one lexeme is worked out here from the words of docs/syntax.md §7.5
/// (<see cref="Lexemes"/>). A call of one with no lexeme around it opens a scope; a call inside one
/// opens none.</item>
/// <item>Where a scope's call matches and ends at <c>e</c>, the records made in the scope at <c>e</c>
/// or before it are dropped; what it read past <c>e</c> and gave back stands, and so does everything
/// recorded outside it.</item>
/// <item>A call of a lexeme, at any depth, that has no reading and whose furthest record stands where
/// it began is named instead of its insides. A call of a rule with words of its own is said by them so, and the
/// publication's own call of its rule is such a call: of rules entered one inside the other, the outermost one's words
/// are said.</item>
/// <item>Records are only ever added, but for the drops above; the place and the outcome are counted
/// from every record, dropped or not, apart from a look that held. Each item is said once, placed by
/// the place that recorded it: every place that can record (<see cref="IsPlace"/>) is numbered in a
/// walk of the publication in the order the grammar writes it (<see cref="Places"/>), and an item
/// stands where the smallest number among the places that named it does. Items that can begin only
/// with spacing come after all others, and the end of the input last, whatever order the reading met
/// them in.</item>
/// <item>A rule that can begin nothing (<c>?!any &amp; any</c>) is never named.</item>
/// </list>
/// <para>
/// Beside it what §7.5 says of every refusal: inside the trivia a refusal is recorded only where the
/// input ran out; inside a positive look it is recorded where the look began, and a look that held
/// records nothing; inside a negative look nothing is recorded; a guard is the weakest thing named; a
/// rule's own <c>on fail</c> is the whole answer where the rule read nothing.
/// </para>
/// <para>
/// It reads what it can without a host: no guard but a constant one, no recognizer of the host, no
/// recovery, no grammar over tokens or segments. Anything else is <see cref="CannotInterpret"/>, which
/// the tests count apart rather than guess at.
/// </para>
/// </remarks>
static class DiagnosticModel
{
	/// <summary>How a reading ended.</summary>
	public enum Said
	{
		Success,
		NoMatch,
		Incomplete,
	}

	/// <summary>What became of a record.</summary>
	public enum Fate
	{
		/// <summary>It stands, and is said where it is the furthest.</summary>
		Alive,

		/// <summary>Dropped where its scope's lexeme matched and ended at or past it (rule 3).</summary>
		EndOfLexeme,

		/// <summary>Replaced by the name of a lexeme that read nothing (rule 4), or by a rule's own words.</summary>
		Named,

		/// <summary>Made inside a rule that can begin nothing (rule 6).</summary>
		Never,

		/// <summary>Made inside a positive look that held, which wants nothing of the input.</summary>
		LookHeld,

		/// <summary>The name of a rule that is only a look, refused, which a machine that names it says and the rule does not.</summary>
		Unnamed,
	}

	/// <summary>One refusal of a terminal, or a name standing for some.</summary>
	public sealed class Record
	{
		/// <summary>Where it is said: where it was made, or where the look around it began.</summary>
		public int Position { get; init; }

		public string Item { get; init; } = "";

		/// <summary>The scope of the lexeme it was made in; 0 outside every scope.</summary>
		public int Scope { get; init; }

		/// <summary>Made where the input ran out.</summary>
		public bool Starved { get; init; }

		/// <summary>A guard that said no: the weakest thing named.</summary>
		public bool Guard { get; init; }

		/// <summary>A rule's own words, which are the whole answer.</summary>
		public bool Spoken { get; init; }

		/// <summary>Made while an attempt of a repetition's next turn failed and the repetition stopped (rule 1).</summary>
		public bool Stop { get; set; }

		/// <summary>The innermost repetition that stopped while it was made, or null.</summary>
		public Node? Stopped { get; set; }

		/// <summary>Where the turn of <see cref="Stopped"/> that made it began.</summary>
		public int TurnAt { get; set; }

		/// <summary>The innermost lexeme it was made inside, or null.</summary>
		public RuleSymbol? Lexeme { get; init; }

		/// <summary>A place and nothing named: a negative look refused on input that was there.</summary>
		public bool Silent { get; init; }

		/// <summary>The name of a lexeme that read nothing, said for its insides (rule 4).</summary>
		public bool Naming { get; init; }

		/// <summary>What it names can only begin with spacing: a space, a tab or a line break.</summary>
		public bool Space { get; init; }

		/// <summary>
		/// The place that made it: the literal, the class, the guard, the negative look or the call; null for the end of
		/// the input wanted after the publication's rule.
		/// </summary>
		public Node? Place { get; init; }

		public Fate Fate { get; set; }

		public override string ToString()
		{
			return $"{Item}@{Position}{(Starved ? " starved" : "")}{(Stop ? " stop" : "")}{(Lexeme is null ? "" : " in " + Lexeme.Name)} {Fate}";
		}
	}

	/// <summary>What a reading answered.</summary>
	/// <param name="Expected">What is said at <paramref name="Position"/>, in order, each once.</param>
	/// <param name="Message">What <c>Error</c> says; null for a success.</param>
	/// <param name="Records">Every record made, in the order the reading made them.</param>
	/// <param name="Assumed">Whether a guard the reading cannot ask was taken to hold (<see cref="Read"/>).</param>
	/// <param name="Vocabulary">Every item the publication can say, in the order a walk of the grammar first meets it.</param>

	public sealed record Answer(
		Said Outcome, int Position, IReadOnlyList<string> Expected, string? Message, IReadOnlyList<Record> Records, bool Assumed,
		IReadOnlyList<string> Vocabulary)
	{
		public bool IsSuccess => Outcome == Said.Success;

		/// <summary>Where a guard was taken to hold.</summary>
		public IReadOnlyCollection<int> GuardsAssumedAt { get; init; } = [];

		/// <summary>Every call of a lexeme the reading made, and whether it opened a scope (rule 2).</summary>
		public IReadOnlyList<(Node Call, bool Opened)> Calls { get; init; } = [];

		/// <summary>The records that stand at the place the refusal is said.</summary>
		public IEnumerable<Record> Standing => Records.Where(one => one.Fate == Fate.Alive && one.Position == Position);

		/// <summary>The records the rule dropped or replaced at that place, which a machine that does not apply it names.</summary>
		public IEnumerable<Record> Dropped => Records.Where(one => one.Fate is Fate.EndOfLexeme or Fate.Named or Fate.Never or Fate.Unnamed && one.Position == Position);

		public override string ToString()
		{
			return IsSuccess ? "ok" : $"{(Outcome == Said.Incomplete ? "starved" : "no")}@{Position} {Message}";
		}
	}

	/// <summary>Thrown where the reading meets what it cannot read without a host, or runs past its budget.</summary>
	public sealed class CannotInterpret(string why) : Exception(why);

	/// <summary>
	/// What a reading tells a recorder of the rule as it goes, in the terms a machine will tell one: every refusal of a
	/// place, as made and before the rule says what becomes of it, and where the reading goes into and out of what the
	/// rule treats apart. A test replays it into the recorder the machines will share and holds what that says to what
	/// the model says.
	/// </summary>
	/// <remarks>
	/// The reading backtracks: a match of a lexeme or of the trivia is handed to what follows it, and the reading may
	/// come back into it for another. What follows is outside it, so the recorder is told it left on every match
	/// (<see cref="Matched"/>, <c>Trivia(-1)</c>) and that it came back on every return (<see cref="Reopen"/>,
	/// <c>Trivia(1)</c>).
	/// </remarks>
	public interface ITrace
	{
		/// <summary>A refusal at <paramref name="at"/> of <paramref name="place"/>; null for the end of the input after the rule.</summary>
		void Record(long at, Node? place, bool starved);

		/// <summary>A call of a lexeme: the scope it opened, or 0.</summary>
		int Open();

		void Matched(int scope, long end);

		void Reopen(int scope);

		void Refused(int scope);

		/// <summary>Where a call of a lexeme or of a rule with its own words begins.</summary>
		long Mark();

		/// <summary>The call of <paramref name="place"/> at <paramref name="at"/> read nothing.</summary>
		void Unread(long mark, long at, Node place);

		long Look(long at);

		void Looked(long mark, bool held);

		/// <summary>Into (1) or out of (-1) a rule that can begin nothing.</summary>
		void Quiet(int by);

		/// <summary>Into or out of a negative look.</summary>
		void Negative(int by);

		/// <summary>Into or out of the trivia.</summary>
		void Trivia(int by);
	}

	/// <summary>The whole input read as <paramref name="rule"/>'s publication: what it answers.</summary>
	/// <param name="guardsHold">
	/// Whether a guard whose C# is not a constant is taken to hold rather than given up on: an approximation the census
	/// makes and says it made (<see cref="Answer.Assumed"/>), never one a test holds a machine to.
	/// </param>
	/// <param name="budget">How many nodes may be read before the reading is given up as too costly to interpret.</param>
	/// <param name="trace">Told what a recorder of the rule is told, as the reading goes, where it is given.</param>
	public static Answer Read(
		RecognitionGraph graph, RuleSymbol rule, string text, bool guardsHold = false, int budget = 2_000_000, ITrace? trace = null)
	{
		if (graph is null) throw new ArgumentNullException(nameof(graph));
		if (rule is null)  throw new ArgumentNullException(nameof(rule));
		if (text is null)  throw new ArgumentNullException(nameof(text));

		return new Reading(graph, Lexemes.Of(graph), rule, text, guardsHold, budget, trace).Whole();
	}

	/// <summary>
	/// The number of every place that can record a refusal in <paramref name="rule"/>'s publication, by identity: the
	/// publication's trivia first, then the rule's body as the grammar writes it, a rule's body walked where a call first
	/// reaches it and before the rest of the calling body, each body once; every call a number of its own, but that the
	/// calls a forwarding rule's collapse wrote at each call of it are the one call its body holds, numbered where the walk
	/// first meets one.
	/// </summary>
	public static IReadOnlyDictionary<Node, int> Places(RecognitionGraph graph, RuleSymbol rule)
	{
		if (graph is null) throw new ArgumentNullException(nameof(graph));
		if (rule is null)  throw new ArgumentNullException(nameof(rule));

		var numbers   = new Dictionary<Node, int>(ReferenceEqualityComparer.Instance);
		var visited   = new HashSet<RuleSymbol> { rule };
		var forwarded = new Dictionary<(RuleSymbol, RuleSymbol), int>();

		if (graph.Trivia.TryGetValue(rule, out var trivia))
			Walk(trivia);

		Walk(graph.Bodies[rule]);

		return numbers;

		void Walk(Node node)
		{
			if (node is Node.Call(var forwarding, _) && graph.Forwarded.TryGetValue(node, out var frames))
			{
				if (!forwarded.TryGetValue((forwarding, frames[^1]), out var first))
					forwarded[(forwarding, frames[^1])] = first = numbers.Count;

				numbers.TryAdd(node, first);
			}
			else if (IsPlace(node))
				numbers.TryAdd(node, numbers.Count);

			if (node is Node.Call(var called, _) && visited.Add(called) && graph.Bodies.TryGetValue(called, out var body))
				Walk(body);

			foreach (var child in node.Children)
				Walk(child);
		}
	}

	/// <summary>
	/// Whether a node is a place that can record a refusal: a literal that reads something, a class, a guard, a negative
	/// look (the end of the input, or a place where nothing is named), a call, which is said where it names its rule, or a
	/// text read again, named by its binding.
	/// </summary>
	public static bool IsPlace(Node node)
	{
		return node is Node.Literal { Text.Length: > 0 } or Node.Element or Node.Guard or Node.Call or Node.Lookahead { IsPositive: false } or Node.Same;
	}

	/// <summary>One sentence for a refusal, as <c>Error</c> builds it: what was expected, or what is said where nothing is.</summary>
	public static string Sentence(IReadOnlyList<string> expected, Said outcome, string rule)
	{
		if (expected.Count == 0)
			return outcome == Said.Incomplete ? "Expected more input." : $"Input does not match '{rule}'.";

		if (expected.Count == 1)
			return "Expected " + expected[0] + ".";

		return "Expected " + string.Join(", ", expected.Take(expected.Count - 1)) + " or " + expected[^1] + ".";
	}

	/// <summary>One reading of one input.</summary>
	sealed class Reading(RecognitionGraph graph, Lexemes lexemes, RuleSymbol rule, string text, bool guardsHold, int budget, ITrace? trace)
	{
		bool _assumed;

		readonly HashSet<int> _assumedAt = [];

		readonly List<Record> _records = [];

		readonly List<(Node Call, bool Opened)> _calls = [];

		/// <summary>The records of each open scope, by scope, so that a match drops its own without a walk of all.</summary>
		readonly Dictionary<int, List<Record>> _scoped = [];

		readonly Dictionary<string, int> _keys = new(StringComparer.Ordinal);

		readonly IReadOnlyDictionary<Node, int> _places = Places(graph, rule);

		readonly int _reading = graph.Publications.FirstOrDefault(one => one.Rule.Equals(rule))?.Reading ?? 0;

		int _scopes;

		int _steps;

		/// <summary>Where a reading is: inside the trivia, inside a look, inside a lexeme's scope.</summary>
		/// <param name="Look">Where the positive look around it began, or -1.</param>
		/// <param name="Scope">The scope of the outermost lexeme around it, or 0.</param>
		/// <param name="Lexeme">The innermost lexeme called around it, or null.</param>
		/// <param name="Never">Inside a rule that can begin nothing.</param>
		sealed record Context(bool Trivia, int Look, bool Negative, int Scope, RuleSymbol? Lexeme, bool Never);

		static readonly ImmutableDictionary<TextBinding, (int From, int To)> Unbound =
			ImmutableDictionary.Create<TextBinding, (int From, int To)>(ReferenceEqualityComparer.Instance);

		public Answer Whole()
		{
			if (graph.Segmented)
				throw new CannotInterpret("a grammar that reads segments");

			Order();

			var top = new Context(false, -1, false, 0, null, false);

			foreach (var (end, _) in Entry(top))
			{
				if (end == text.Length)
					return new Answer(Said.Success, end, [], null, _records, _assumed, Vocabulary()) { GuardsAssumedAt = _assumedAt, Calls = _calls };

				Record(top, end, "end of input", place: null);
			}

			var counted = _records.Where(static one => one.Fate is not (Fate.LookHeld or Fate.Unnamed)).ToList();
			var at      = counted.Count == 0 ? 0 : counted.Max(static one => one.Position);
			var starved = counted.Any(one => one.Position == at && one.Starved);
			var outcome = starved ? Said.Incomplete : Said.NoMatch;
			var said    = _records.Where(one => one.Fate == Fate.Alive && one.Position == at && !one.Silent).ToList();

			// A rule's own words are the whole answer; of several, the first the grammar writes.
			if (said.Where(static one => one.Spoken).OrderBy(Number).FirstOrDefault() is { } spoken)
				return new Answer(outcome, at, [spoken.Item], spoken.Item, _records, _assumed, Vocabulary()) { GuardsAssumedAt = _assumedAt, Calls = _calls };

			// A guard is the weakest thing named: where anything else stands, that is what would have fit.
			if (said.Any(static one => !one.Guard))
				said.RemoveAll(static one => one.Guard);
			else if (said.Count > 0)
			{
				var guards = string.Join(" or ", said.Select(static one => one.Item).Distinct(StringComparer.Ordinal)) + " said no.";

				return new Answer(outcome, at, [guards], guards, _records, _assumed, Vocabulary()) { GuardsAssumedAt = _assumedAt, Calls = _calls };
			}

			// Each item once, where the first place that named it stands; spacing after the rest, the end of the input last.
			var expected = said
				.GroupBy(static one => one.Item, StringComparer.Ordinal)
				.OrderBy(static group => group.Key == "end of input" ? 2 : group.All(static one => one.Space) ? 1 : 0)
				.ThenBy(group => group.Min(Number))
				.Select(static group => group.Key)
				.ToList();

			return new Answer(outcome, at, expected, Sentence(expected, outcome, Name(rule)), _records, _assumed, Vocabulary()) { GuardsAssumedAt = _assumedAt, Calls = _calls };
		}

		/// <summary>
		/// The publication's rule read between its trivia. Where the rule has words of its own, the entry's call of it is
		/// a call like any other: one that read nothing and whose furthest record stands where it began is said by them
		/// (rule 4), placed after everything the walk meets.
		/// </summary>
		IEnumerable<(int End, ImmutableDictionary<TextBinding, (int From, int To)> Bound)> Entry(Context top)
		{
			var body   = graph.Bodies[rule];
			var says   = Says(rule);
			var trivia = graph.Trivia.GetValueOrDefault(rule);

			if (says is null)
				return Ends(trivia is null ? body : new Node.Sequence([trivia, body, trivia]), 0, Unbound, top);

			return Spoken();

			IEnumerable<(int End, ImmutableDictionary<TextBinding, (int From, int To)> Bound)> Spoken()
			{
				var starts = trivia is null ? [(0, Unbound)] : Ends(trivia, 0, Unbound, top);

				foreach (var (start, bound) in starts)
				{
					var mark  = _records.Count;
					var since = trace?.Mark() ?? 0;
					var read  = false;

					foreach (var (end, after) in Ends(body, start, bound, top))
					{
						read = true;

						if (trivia is null)
							yield return (end, after);
						else
							foreach (var rest in Ends(trivia, end, after, top))
								yield return rest;
					}

					if (!read)
					{
						var entry = new Node.Call(rule, []);

						trace?.Unread(since, start, entry);
						NameInstead(says, rule, mark, start, top, entry);
					}
				}
			}
		}

		/// <summary>The number of the place that made a record in the publication's walk (<see cref="Places"/>); the end of the input wanted after the rule last.</summary>
		int Number(Record record)
		{
			return record.Place is { } place && _places.TryGetValue(place, out var number) ? number : int.MaxValue;
		}

		IReadOnlyList<string> Vocabulary()
		{
			return [.. _keys.OrderBy(static one => one.Value).Select(static one => one.Key)];
		}

		/// <summary>
		/// Every item the publication can say, in the order a walk of the grammar first meets it, the end of the input last:
		/// the vocabulary a message is read back into items with (<see cref="RefusalParity.Items"/>), not the order it is said in.
		/// </summary>

		void Order()
		{
			var visited = new HashSet<RuleSymbol>();
			var pending = new Stack<Node>();

			if (graph.Trivia.TryGetValue(rule, out var trivia))
				Walk(trivia);

			visited.Add(rule);
			Walk(graph.Bodies[rule]);

			Add("end of input");

			void Add(string item)
			{
				_keys.TryAdd(item, _keys.Count);
			}

			void Walk(Node node)
			{
				switch (node)
				{
					case Node.Literal literal:
						Add(Display(literal));

						break;

					case Node.Element element:
						Add(Display(element));

						break;

					case Node.Guard guard:
						Add(Display(guard));

						break;

					case Node.Call(var called, _):
					{
						if (called.IsBuiltIn)
						{
							if (called.Name == "eof")
								Add("end of input");
							else if (called.Name == "any")
								Add("any");
						}

						if (lexemes.Reads(called))
							foreach (var name in lexemes.Names(called))
								Add(name);

						if (Says(called) is { } words)
							Add(words);

						if (visited.Add(called) && graph.Bodies.TryGetValue(called, out var body))
							Walk(body);

						break;
					}
				}

				foreach (var child in node.Children)
					Walk(child);
			}
		}

		/// <summary>Records a refusal of <paramref name="item"/> made at <paramref name="at"/> where the reading stands.</summary>
		void Record(Context context, int at, string item, Node? place, bool guard = false, bool space = false, bool silent = false)
		{
			trace?.Record(at, place, at >= text.Length);

			if (context.Negative)
				return;

			var starved = at >= text.Length;

			// Inside the trivia a refusal is recorded only where the input ran out.
			if (context.Trivia && !starved)
				return;

			Add(new Record
			{
				Position = context.Look >= 0 ? context.Look : at,
				Item     = item,
				Scope    = context.Scope,
				Starved  = starved,
				Guard    = guard,
				Space    = space,
				Silent   = silent,
				Lexeme   = context.Lexeme,
				Place    = place,
				Fate     = context.Never ? Fate.Never : Fate.Alive,
			});
		}

		void Add(Record record)
		{
			_records.Add(record);

			if (record.Scope == 0)
				return;

			if (!_scoped.TryGetValue(record.Scope, out var mine))
				_scoped[record.Scope] = mine = [];

			mine.Add(record);
		}

		IEnumerable<(int End, ImmutableDictionary<TextBinding, (int From, int To)> Bound)> Ends(
			Node node, int at, ImmutableDictionary<TextBinding, (int From, int To)> bound, Context context)
		{
			if (++_steps > budget)
				throw new CannotInterpret("past the budget of steps");

			switch (node)
			{
				case Node.Empty:
				case Node.Glue:
					yield return (at, bound);

					break;

				case Node.Literal literal:
				{
					var value = literal.Text;

					for (var i = 0; i < value.Length; i++)
					{
						if (at + i >= text.Length || !(literal.IgnoreCase ? CaseFold.Matches(value[i], text[at + i]) : text[at + i] == value[i]))
						{
							Record(context, at + i, Display(literal), literal, space: Lexemes.Spacing(literal));

							yield break;
						}
					}

					yield return (at + value.Length, bound);

					break;
				}

				case Node.Element element:
					if (Admits(element, at))
						yield return (at + 1, bound);
					else
						Record(context, at, Display(element), element, space: Lexemes.Spacing(element));

					break;

				case Node.Sequence(var parts):
					foreach (var end in Sequenced(parts, 0, at, bound, context))
						yield return end;

					break;

				case Node.Choice choice:
					if (choice.Selection is not null)
						throw new CannotInterpret("a choice a guard selects");

					foreach (var alternative in choice.Nodes)
						foreach (var end in Ends(alternative, at, bound, context))
							yield return end;

					break;

				case Node.Repeat(var body, var min, var max):
					if (graph.Recoveries.ContainsKey(node))
						throw new CannotInterpret("a repetition marked recover");

					foreach (var end in Turns(node, body, min, max ?? int.MaxValue, 0, at, bound, context))
						yield return end;

					break;

				case Node.Counted(var body, var min, var max):
				{
					var least = Count(min, bound);
					var most  = max is null ? int.MaxValue : Count(max, bound);

					if (least > most)
						break;

					foreach (var end in Turns(node, body, least, most, 0, at, bound, context))
						yield return end;

					break;
				}

				case Node.Atomic(var kept):
					foreach (var end in Ends(kept, at, bound, context))
					{
						yield return end;

						break;
					}

					break;

				case Node.Lookahead(var positive, var seen):
				{
					if (positive)
					{
						var mark    = _records.Count;
						var inside  = context with { Look = context.Look >= 0 ? context.Look : at };
						var looked  = trace?.Look(at) ?? 0;
						var matched = Ends(seen, at, bound, inside).Any();

						trace?.Looked(looked, matched);

						if (matched)
						{
							// A look that holds wants nothing more of the input, whatever its body tried on the way: what it
							// recorded is not said, and does not place the refusal or say whether the input ran out, even where
							// a lexeme inside it has already dropped it (rule 3 keeps the place of what it drops, not of this).
							for (var i = mark; i < _records.Count; i++)
								if (_records[i].Fate != Fate.Unnamed)
									_records[i].Fate = Fate.LookHeld;

							yield return (at, bound);
						}
					}
					else
					{
						trace?.Negative(1);

						var refused = Ends(seen, at, bound, context with { Negative = true }).Any();

						trace?.Negative(-1);

						if (!refused)
							yield return (at, bound);
						else if (Lexemes.OneItem(seen))
						{
							// `?!any` is the end of the input written out, and says what it is, as `eof` does.
							Record(context, at, "end of input", node);
						}
						else
						{
							// Refused on input that was there: the place is where it began, and nothing is named (§7.5).
							Record(context, at, "", node, silent: true);
						}
					}

					break;
				}

				// A look behind refused records a place that names nothing, as any refusal with no items places it: what was
				// read before it is no item that could stand here.
				case Node.Behind(var boundary):
					if (at == 0 || !Admits(boundary, at - 1))
						yield return (at, bound);
					else
						Record(context, at, "", node, silent: true);

					break;

				case Node.Reading(var readings):
					if ((readings >> _reading & 1) != 0)
						yield return (at, bound);

					break;

				case Node.Capture(_, var captured):
					foreach (var end in Ends(captured, at, bound, context))
						yield return end;

					break;

				case Node.Construct(var built, _):
					foreach (var end in Ends(built, at, bound, context))
						yield return end;

					break;

				case Node.Marked(var marked, _):
					foreach (var end in Ends(marked, at, bound, context))
						yield return end;

					break;

				case Node.Guard guard:
				{
					var constant = guard.Text.Trim('(', ')', ' ');

					if (constant is not ("true" or "false"))
					{
						if (!guardsHold)
							throw new CannotInterpret("a guard whose C# is not a constant");

						// Where the reading refuses at the place a guard was taken to hold, the guard may have said no there.
						_assumedAt.Add(at);

						_assumed = true;
						constant = "true";
					}

					if (constant == "true")
						yield return (at, bound);
					else
						Record(context, at, Display(guard), guard, guard: true);

					break;
				}

				case Node.Bind(var binding, var body, _):
					foreach (var (end, inner) in Ends(body, at, bound, context))
						yield return (end, inner.SetItem(binding, (at, end)));

					break;

				case Node.Same(var binding, _):
				{
					if (!bound.TryGetValue(binding, out var span))
						throw new CannotInterpret($"{binding} read where nothing bound it");

					var length = span.To - span.From;

					if (at + length > text.Length || string.CompareOrdinal(text, span.From, text, at, length) != 0)
						throw new CannotInterpret("a text read again that does not match");

					yield return (at + length, bound);

					break;
				}

				case Node.Call call:
					foreach (var end in Called(call, at, bound, context))
						yield return end;

					break;

				default:
					throw new CannotInterpret($"{node.GetType().Name} is not read without a host");
			}
		}

		IEnumerable<(int End, ImmutableDictionary<TextBinding, (int From, int To)> Bound)> Called(
			Node.Call call, int at, ImmutableDictionary<TextBinding, (int From, int To)> bound, Context context)
		{
			var called = call.Rule;

			if (call.Arguments.Count > 0)
				throw new CannotInterpret("a call with arguments");

			if (called.IsBuiltIn)
			{
				switch (called.Name)
				{
					case "eof":
						if (at >= text.Length)
							yield return (at, bound);
						else
							Record(context, at, "end of input", call);

						yield break;

					case "eos":
						throw new CannotInterpret("a grammar that reads segments");
				}
			}

			if (!graph.Bodies.TryGetValue(called, out var body))
				throw new CannotInterpret($"'{called.Name}' has no body");

			// What the trivia reads, and every rule it reaches while it reads, records only where the input ran out. A
			// recorder is told so while the reading is inside, and not while what follows a match of it reads.
			if (!IsSeam(call))
			{
				foreach (var end in Entered(call, body, at, bound, context))
					yield return end;

				yield break;
			}

			trace?.Trivia(1);

			foreach (var end in Entered(call, body, at, bound, context with { Trivia = true }))
			{
				trace?.Trivia(-1);

				yield return end;

				trace?.Trivia(1);
			}

			trace?.Trivia(-1);
		}

		IEnumerable<(int End, ImmutableDictionary<TextBinding, (int From, int To)> Bound)> Entered(
			Node.Call call, Node body, int at, ImmutableDictionary<TextBinding, (int From, int To)> bound, Context context)
		{
			var called = call.Rule;

			// A rule that can begin nothing is never named; what it records is kept for the place, not said (rule 6).
			if (lexemes.Empty(called))
			{
				trace?.Quiet(1);

				foreach (var _ in Ends(body, at, Unbound, context with { Never = true }))
				{
				}

				// What a machine that names it would say, kept to tell the change by.
				if (lexemes.Reads(called))
					trace?.Record(at, call, at >= text.Length);

				trace?.Quiet(-1);

				if (lexemes.Reads(called) && !context.Negative && (!context.Trivia || at >= text.Length))
					foreach (var name in lexemes.Names(called))
						Add(new Record { Position = context.Look >= 0 ? context.Look : at, Item = name, Scope = context.Scope, Fate = Fate.Never, Starved = at >= text.Length, Place = call });

				yield break;
			}

			var lexeme = !context.Trivia && lexemes.Reads(called);
			var says   = Says(called);

			if (!lexeme && says is null)
			{
				var any = false;

				foreach (var (end, _) in Ends(body, at, Unbound, context))
				{
					any = true;

					yield return (end, bound);
				}

				// A rule that is only a look names nothing where it is refused; its name is kept to tell the change by.
				if (!any && !context.Negative && (!context.Trivia || at >= text.Length) && Looks(body))
					Add(new Record { Position = context.Look >= 0 ? context.Look : at, Item = Name(called), Scope = context.Scope, Fate = Fate.Unnamed, Place = call });

				yield break;
			}

			// A lexeme called with none around it opens a scope; one called inside a scope opens none (rule 2).
			var opens  = lexeme && context.Scope == 0;
			var scope  = opens ? ++_scopes : context.Scope;
			var inner  = lexeme ? context with { Scope = scope, Lexeme = called } : context;
			var mark   = _records.Count;
			var read   = false;
			var told   = lexeme ? trace?.Open() ?? 0 : 0;
			var since  = trace?.Mark() ?? 0;

			if (lexeme)
				_calls.Add((call, opens));

			foreach (var (end, _) in Ends(body, at, Unbound, inner))
			{
				read = true;

				// A matched lexeme is not asked what it would have taken next where it ended (rule 3).
				if (opens && _scoped.TryGetValue(scope, out var mine))
				{
					foreach (var one in mine)
						if (one.Fate == Fate.Alive && one.Position <= end)
							one.Fate = Fate.EndOfLexeme;

					mine.RemoveAll(static one => one.Fate != Fate.Alive);
				}

				trace?.Matched(told, end);

				yield return (end, bound);

				trace?.Reopen(told);
			}

			trace?.Refused(told);

			if (read)
				yield break;

			trace?.Unread(since, at, call);

			// A lexeme that read nothing, refused where it began, is named for its insides; a rule's own words are said
			// for them where it is the refusal (rule 4).
			NameInstead(says, called, mark, context.Look >= 0 ? context.Look : at, context, call);
		}

		/// <summary>
		/// What a call that read nothing leaves (rule 4): where the furthest record it made stands at <paramref name="start"/>,
		/// where it began, the records it made are replaced by the rule's words, or by the names of the lexeme it reads.
		/// </summary>
		void NameInstead(string? says, RuleSymbol called, int mark, int start, Context context, Node place)
		{
			var made  = _records.Skip(mark).Where(static one => one.Fate is not (Fate.LookHeld or Fate.Never or Fate.Unnamed)).ToList();

			if (made.Count == 0 || made.Max(static one => one.Position) != start)
				return;

			var alive = made.Where(static one => one.Fate == Fate.Alive).ToList();

			if (alive.Count == 0)
				return;

			foreach (var one in alive)
				one.Fate = Fate.Named;

			var starved = made.Any(static one => one.Starved);

			if (says is not null)
			{
				Add(new Record { Position = start, Item = says, Scope = context.Scope, Starved = starved, Spoken = true, Lexeme = context.Lexeme, Place = place });

				return;
			}

			foreach (var name in lexemes.Names(called))
				Add(new Record
				{
					Position = start, Item = name, Scope = context.Scope, Starved = starved, Lexeme = context.Lexeme, Naming = true,
					Space = lexemes.Spaces(called), Place = place,
				});
		}

		IEnumerable<(int End, ImmutableDictionary<TextBinding, (int From, int To)> Bound)> Sequenced(
			IReadOnlyList<Node> parts, int index, int at, ImmutableDictionary<TextBinding, (int From, int To)> bound, Context context)
		{
			if (index == parts.Count)
			{
				yield return (at, bound);

				yield break;
			}

			foreach (var (end, after) in Ends(parts[index], at, bound, context))
				foreach (var rest in Sequenced(parts, index + 1, end, after, context))
					yield return rest;
		}

		/// <summary>
		/// A repetition, greedy, every suffix of its turns offered in turn. A turn tried and refused at or past the fewest turns
		/// is the repetition stopping below its maximum, and what the turn recorded is marked so (rule 1), with the repetition
		/// and where the turn began.
		/// </summary>
		IEnumerable<(int End, ImmutableDictionary<TextBinding, (int From, int To)> Bound)> Turns(
			Node repetition, Node body, int min, int max, int taken, int at, ImmutableDictionary<TextBinding, (int From, int To)> bound,
			Context context)
		{
			var zeroWidth = false;

			if (taken < max)
			{
				var mark = _records.Count;
				var read = false;

				foreach (var (end, after) in Ends(body, at, bound, context))
				{
					read = true;

					// A turn that read nothing is not turned again, but any count up to the bound is reachable here.
					if (end == at)
					{
						zeroWidth = true;

						continue;
					}

					foreach (var rest in Turns(repetition, body, min, max, taken + 1, end, after, context))
						yield return rest;
				}

				if (!read && taken >= min)
					for (var i = mark; i < _records.Count; i++)
					{
						_records[i].Stop = true;

						// The innermost repetition that stopped is the one whose turn made it.
						if (_records[i].Stopped is null)
						{
							_records[i].Stopped = repetition;
							_records[i].TurnAt  = at;
						}
					}
			}

			if (taken >= min || zeroWidth)
				yield return (at, bound);
		}

		bool Admits(Node.Element element, int at)
		{
			if (element.References.Count > 0)
				throw new CannotInterpret("a class that asks the host");

			if (at >= text.Length)
				return false;

			var inside = element.Ranges.Any(range => range.From <= text[at] && text[at] <= range.To) ||
				element.Categories
					.SelectMany(UnicodeCategories.Expand)
					.Any(name => UnicodeCategories.Of(text[at]).ToString() == name);

			return inside != element.IsNegated;
		}

		static int Count(CountBound count, ImmutableDictionary<TextBinding, (int From, int To)> bound)
		{
			switch (count)
			{
				case CountBound.Items(var items):
					return items;

				case CountBound.Length(var binding, _):
				{
					if (!bound.TryGetValue(binding, out var span))
						throw new CannotInterpret($"{binding} counted where nothing bound it");

					return span.To - span.From;
				}

				default:
					throw new CannotInterpret($"{count.GetType().Name} is not read without a host");
			}
		}

		/// <summary>Whether a body is only looks, which read nothing.</summary>
		static bool Looks(Node body)
		{
			return body switch
			{
				Node.Lookahead           => true,
				Node.Sequence(var parts) => parts.All(Looks),
				_                        => false,
			};
		}

		/// <summary>Whether a node is the seam the grammar's <c>trivia</c> weaves between operands.</summary>
		bool IsSeam(Node.Call call)
		{
			foreach (var seam in graph.Trivia.Values)
				if (Equals(seam, call) || seam is Node.Call(var woven, _) && woven.Equals(call.Rule))
					return true;

			return false;
		}

		string? Says(RuleSymbol called)
		{
			return called.OnFail ?? (graph.Says.TryGetValue(called, out var said) ? said : null);
		}
	}

	/// <summary>A rule by the name its author gave it.</summary>
	public static string Name(RuleSymbol rule)
	{
		return rule.Declaration?.Name ?? rule.Name;
	}

	/// <summary>A literal as a refusal says it: whole, with its <c>i</c>.</summary>
	public static string Display(Node.Literal literal)
	{
		return Unbroken(literal.ToString());
	}

	/// <summary>A class as a refusal says it; every character there is, as <c>any</c>.</summary>
	public static string Display(Node.Element element)
	{
		if (element is { IsNegated: true, Ranges.Count: 0, Categories.Count: 0, References.Count: 0 })
			return "any";

		return Unbroken(element.ToString());
	}

	/// <summary>A guard as a refusal says it, where it said no.</summary>
	public static string Display(Node.Guard guard)
	{
		return "when @" + string.Join(" ", (guard.Written ?? guard.Text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
	}

	/// <summary>A display with no character a message cannot show: a control character written as the grammar writes it.</summary>
	static string Unbroken(string display)
	{
		if (!display.Any(static character => character < ' '))
			return display;

		var said = new StringBuilder(display.Length + 4);

		foreach (var character in display)
			said.Append(character switch
			{
				'\r'  => "\\r",
				'\n'  => "\\n",
				'\t'  => "\\t",
				< ' ' => "\\u" + ((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture),
				_     => character.ToString(),
			});

		return said.ToString();
	}

	/// <summary>
	/// Which rules read one lexeme, as docs/syntax.md §7.5 words it, worked out here and not asked of the emitter, and what a
	/// call of one says where it read nothing.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A rule reads one lexeme where no seam is woven into anything it reads — its own body or a rule it reaches — it
	/// reaches no rule that reaches itself, it cannot match nothing, it is not part of <c>trivia</c>, and it is either a
	/// rule that a rule with a seam woven into its body calls, or a rule spelled out of characters alone: literals,
	/// classes, the built-ins and rules that read one character, however repeated, grouped or chosen between. A guard
	/// reads nothing and does not count against it, unless it says its own words.
	/// </para>
	/// <para>
	/// Where the text is silent this reads it so: a look is a grouping of characters (§7.5 speaks of a lexeme that
	/// begins with one), a capture and a construction are what they hold, and a text read again or counted by a
	/// binding is not characters alone.
	/// </para>
	/// </remarks>
	public sealed class Lexemes
	{
		readonly RecognitionGraph _graph;

		readonly HashSet<RuleSymbol> _nullable = [];

		readonly HashSet<RuleSymbol> _recursive = [];

		readonly Dictionary<RuleSymbol, HashSet<RuleSymbol>> _reaches = [];

		readonly HashSet<RuleSymbol> _triviaReached = [];

		readonly HashSet<RuleSymbol> _acrossSeams = [];

		readonly HashSet<RuleSymbol> _seamed = [];

		readonly HashSet<RuleSymbol> _empty = [];

		readonly Dictionary<RuleSymbol, bool> _reads = [];

		static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RecognitionGraph, Lexemes> Known = new();

		public static Lexemes Of(RecognitionGraph graph)
		{
			return Known.GetValue(graph, static one => new Lexemes(one));
		}

		Lexemes(RecognitionGraph graph)
		{
			_graph = graph;

			Nullables();

			foreach (var rule in graph.Bodies.Keys)
				_reaches[rule] = Reached(rule);

			foreach (var (rule, reached) in _reaches)
				if (reached.Contains(rule))
					_recursive.Add(rule);

			foreach (var seam in graph.Trivia.Values)
				foreach (var node in NodeWalk.Descendants(seam))
					if (node is Node.Call(var woven, _) && _triviaReached.Add(woven) && _reaches.TryGetValue(woven, out var more))
						_triviaReached.UnionWith(more);

			foreach (var (rule, body) in graph.Bodies)
			{
				var nodes = NodeWalk.Descendants(body).ToList();

				if (!nodes.Any(IsSeam))
					continue;

				_seamed.Add(rule);

				foreach (var node in nodes)
					if (node is Node.Call(var called, { Count: 0 }) && !IsSeam(node))
						_acrossSeams.Add(called);
			}

			Empties();
		}

		/// <summary>Whether a rule reads one lexeme.</summary>
		public bool Reads(RuleSymbol rule)
		{
			if (_reads.TryGetValue(rule, out var known))
				return known;

			var reads = !rule.IsBuiltIn &&
				_graph.Bodies.TryGetValue(rule, out var body) &&
				!_nullable.Contains(rule) &&
				!_triviaReached.Contains(rule) &&
				!Reaches(rule).Any(_recursive.Contains) &&
				!Reaches(rule).Any(_seamed.Contains) &&
				(_acrossSeams.Contains(rule) || Spelled(body));

			_reads[rule] = reads;

			return reads;
		}

		/// <summary>Whether a rule can begin nothing: no text at all reads as it.</summary>
		public bool Empty(RuleSymbol rule)
		{
			return _empty.Contains(rule);
		}

		/// <summary>
		/// What a call of a lexeme says where it read nothing: its literals, where every alternative it is written with is one
		/// and they are at most five; its name otherwise.
		/// </summary>
		public IReadOnlyList<string> Names(RuleSymbol rule)
		{
			if (rule.Declaration is { } declared)
			{
				var alternatives = Unwrapped(declared.Body) is Expr.Choice(var written) ? written : [declared.Body];

				if (alternatives.Count <= 5 && alternatives.All(static one => Unwrapped(one) is Expr.Literal))
					return [.. alternatives.Select(static one => (Expr.Literal)Unwrapped(one))
						.Select(static one => Display(new Node.Literal(one.Value) { IgnoreCase = one.IgnoreCase }))];
			}

			return [Name(rule)];
		}

		/// <summary>Whether every character a rule can begin with is spacing: a space, a tab or a line break.</summary>
		public bool Spaces(RuleSymbol rule)
		{
			var first = new List<Node>();

			if (!_graph.Bodies.TryGetValue(rule, out var body))
				return false;

			Begins(body, first, []);

			return first.Count > 0 && first.All(static one => one switch
			{
				Node.Literal literal => Spacing(literal),
				Node.Element element => Spacing(element),
				_                    => false,
			});
		}

		/// <summary>A literal made of spacing alone.</summary>
		public static bool Spacing(Node.Literal literal)
		{
			return literal.Text.Length > 0 && literal.Text.All(static one => one is ' ' or '\t' or '\r' or '\n');
		}

		/// <summary>A class of spacing alone.</summary>
		public static bool Spacing(Node.Element element)
		{
			return !element.IsNegated && element.Categories.Count == 0 && element.References.Count == 0 && element.Ranges.Count > 0 &&
				element.Ranges.All(static range => range.To - range.From < 5 && Enumerable.Range(range.From, range.To - range.From + 1).All(static one => one is ' ' or '\t' or '\r' or '\n'));
		}

		/// <summary>The terminals a node can begin with; true where it can match nothing and what follows it begins too.</summary>
		bool Begins(Node node, List<Node> first, HashSet<RuleSymbol> seen)
		{
			switch (node)
			{
				case Node.Literal { Text.Length: > 0 } or Node.Element:
					first.Add(node);

					return false;

				case Node.Sequence(var parts):
					foreach (var part in parts)
						if (!Begins(part, first, seen))
							return false;

					return true;

				case Node.Choice(var alternatives):
				{
					var empty = false;

					foreach (var alternative in alternatives)
						empty |= Begins(alternative, first, seen);

					return empty;
				}

				case Node.Repeat(var body, var min, _):
					return Begins(body, first, seen) || min == 0;

				case Node.Atomic(var body):
					return Begins(body, first, seen);

				case Node.Capture(_, var body):
					return Begins(body, first, seen);

				case Node.Construct(var body, _):
					return Begins(body, first, seen);

				case Node.Marked(var body, _):
					return Begins(body, first, seen);

				case Node.Call({ IsBuiltIn: true, Name: "any" }, _):
					first.Add(new Node.Element(true, [], [], []));

					return false;

				case Node.Call(var called, _) when _graph.Bodies.TryGetValue(called, out var body):
					return seen.Add(called) ? Begins(body, first, seen) : _nullable.Contains(called);

				default:
					return Nullable(node);
			}
		}

		/// <summary>The rule itself and every rule it reaches.</summary>
		IReadOnlyCollection<RuleSymbol> Reaches(RuleSymbol rule)
		{
			var all = new HashSet<RuleSymbol> { rule };

			if (_reaches.TryGetValue(rule, out var reached))
				all.UnionWith(reached);

			return all;
		}

		HashSet<RuleSymbol> Reached(RuleSymbol rule)
		{
			var reached = new HashSet<RuleSymbol>();
			var pending = new Stack<RuleSymbol>();

			pending.Push(rule);

			while (pending.Count > 0)
			{
				var one = pending.Pop();

				if (!_graph.Bodies.TryGetValue(one, out var body))
					continue;

				foreach (var node in NodeWalk.Descendants(body))
					if (node is Node.Call(var called, _) && reached.Add(called))
						pending.Push(called);
			}

			return reached;
		}

		bool IsSeam(Node node)
		{
			foreach (var seam in _graph.Trivia.Values)
				if (Equals(seam, node) || seam is Node.Call(var woven, _) && node is Node.Call(var called, _) && woven.Equals(called))
					return true;

			return false;
		}

		bool Spelled(Node body)
		{
			foreach (var node in NodeWalk.Descendants(body))
				switch (node)
				{
					case Node.Literal or Node.Element or Node.Empty or Node.Glue or Node.Behind:
					case Node.Sequence or Node.Choice { Selection: null } or Node.Repeat or Node.Atomic:
					case Node.Capture or Node.Construct or Node.Marked or Node.Lookahead:
						break;

					case Node.Call(var called, { Count: 0 }) when called.IsBuiltIn || OneCharacter(called, []):
						break;

					case Node.Guard { OnFail: null }:
						break;

					default:
						return false;
				}

			return true;
		}

		/// <summary>Whether a rule reads one character: a class, a literal of one, <c>any</c>, or a choice of such.</summary>
		bool OneCharacter(RuleSymbol rule, HashSet<RuleSymbol> seen)
		{
			return seen.Add(rule) && _graph.Bodies.TryGetValue(rule, out var body) && One(body);

			bool One(Node node)
			{
				return node switch
				{
					Node.Element                                      => true,
					Node.Literal({ Length: 1 })                       => true,
					Node.Sequence([var only])                         => One(only),
					Node.Atomic(var inside)                           => One(inside),
					Node.Capture(_, var inside)                       => One(inside),
					Node.Construct(var inside, _)                     => One(inside),
					Node.Choice(var alternatives) { Selection: null } => alternatives.All(One),
					Node.Call({ IsBuiltIn: true, Name: "any" }, _)    => true,
					Node.Call(var called, { Count: 0 })               => !called.IsBuiltIn && OneCharacter(called, seen),
					_                                                 => false,
				};
			}
		}

		void Nullables()
		{
			for (var grown = true; grown;)
			{
				grown = false;

				foreach (var (rule, body) in _graph.Bodies)
					if (!_nullable.Contains(rule) && Nullable(body))
						grown = _nullable.Add(rule) || grown;
			}
		}

		bool Nullable(Node node)
		{
			return node switch
			{
				Node.Empty or Node.Glue or Node.Lookahead or Node.Behind or Node.Guard or Node.Reading or Node.Condition => true,
				Node.Literal(var value)                     => value.Length == 0,
				Node.Element                                => false,
				Node.Sequence(var parts)                    => parts.All(Nullable),
				Node.Choice(var alternatives)               => alternatives.Any(Nullable),
				Node.Repeat(var body, var min, _)           => min == 0 || Nullable(body),
				Node.Counted(var body, var min, _)          => min is not CountBound.Items { Count: > 0 } || Nullable(body),
				Node.Atomic(var body)                       => Nullable(body),
				Node.Capture(_, var body)                   => Nullable(body),
				Node.Construct(var body, _)                 => Nullable(body),
				Node.Marked(var body, _)                    => Nullable(body),
				Node.Bind(_, var body, _)                   => Nullable(body),
				Node.Same                                   => true,
				Node.External external                      => external.MayStand,
				Node.Call({ IsBuiltIn: true } called, _)    => called.Name is "none" or "eof" or "trivia" or "wordboundary",
				Node.Call(var called, _)                    => _nullable.Contains(called),
				_                                           => true,
			};
		}

		/// <summary>
		/// The rules that can begin nothing, read over two kinds of place: the end of the input, and a place with a character
		/// standing. A rule is empty where no kind of place it is entered at leaves it anywhere.
		/// </summary>
		void Empties()
		{
			// For each rule, from each kind of place, the kinds of place it may end at: bit 0 the end, bit 1 a character.
			var leaves = _graph.Bodies.Keys.ToDictionary(static rule => rule, static _ => new int[] { 0, 0, 0, 0 });

			for (var grown = true; grown;)
			{
				grown = false;

				foreach (var (rule, body) in _graph.Bodies)
					for (var from = 1; from <= 2; from++)
					{
						var to = Leaves(body, from, leaves);

						if ((to | leaves[rule][from]) != leaves[rule][from])
						{
							leaves[rule][from] |= to;
							grown = true;
						}
					}
			}

			foreach (var (rule, ends) in leaves)
				if ((ends[1] | ends[2]) == 0)
					_empty.Add(rule);
		}

		/// <summary>The kinds of place a node may leave a reading at, entered at the kinds in <paramref name="from"/>.</summary>
		int Leaves(Node node, int from, Dictionary<RuleSymbol, int[]> leaves)
		{
			if (from == 0)
				return 0;

			switch (node)
			{
				case Node.Element or Node.Literal({ Length: > 0 }):
					return (from & 2) != 0 ? 3 : 0;

				case Node.Sequence(var parts):
				{
					var at = from;

					foreach (var part in parts)
						at = Leaves(part, at, leaves);

					return at;
				}

				case Node.Choice(var alternatives):
					return alternatives.Aggregate(0, (all, one) => all | Leaves(one, from, leaves));

				case Node.Repeat(var body, var min, _):
				{
					// The turns it must take, each from where the last left; then, from there, as many more as change
					// anything: over two kinds of place a run of further turns has nothing new to add after four.
					var at = from;

					for (var i = 0; i < min && at != 0; i++)
						at = Leaves(body, at, leaves);

					var all = at;

					for (var i = 0; i < 4 && at != 0; i++)
					{
						at   = Leaves(body, at, leaves);
						all |= at;
					}

					return all;
				}

				case Node.Atomic(var body):
					return Leaves(body, from, leaves);

				case Node.Capture(_, var body):
					return Leaves(body, from, leaves);

				case Node.Construct(var body, _):
					return Leaves(body, from, leaves);

				case Node.Marked(var body, _):
					return Leaves(body, from, leaves);

				case Node.Bind(_, var body, _):
					return Leaves(body, from, leaves);

				// A look of one character: positive, it holds only where one stands; negative, only at the end.
				case Node.Lookahead(var positive, var body) when OneItem(body):
					return from & (positive ? 2 : 1);

				case Node.Guard guard when guard.Text.Trim('(', ')', ' ') == "false":
					return 0;

				case Node.Call({ IsBuiltIn: true, Name: "eof" }, _):
					return from & 1;

				case Node.Call({ IsBuiltIn: true, Name: "any" }, _):
					return (from & 2) != 0 ? 3 : 0;

				case Node.Call(var called, _) when leaves.TryGetValue(called, out var ends):
				{
					var all = 0;

					if ((from & 1) != 0) all |= ends[1];
					if ((from & 2) != 0) all |= ends[2];

					return all;
				}

				// Anything else is taken to hold wherever it is entered and to leave the reading anywhere it can go.
				default:
					return from == 0 ? 0 : Nullable(node) ? 3 : (from & 2) != 0 ? 3 : 0;
			}
		}

		public static bool OneItem(Node node)
		{
			return node is Node.Element { IsNegated: true, Ranges.Count: 0, Categories.Count: 0, References.Count: 0 } ||
				node is Node.Call { Rule: { IsBuiltIn: true, Name: "any" } };
		}

		static Expr Unwrapped(Expr expression)
		{
			while (true)
				switch (expression)
				{
					case Expr.Group(var body):
						expression = body;
						break;

					case Expr.Construct(var pattern, _):
						expression = pattern;
						break;

					case Expr.Sequence { Operands: [var only] }:
						expression = only;
						break;

					default:
						return expression;
				}
		}
	}
}
