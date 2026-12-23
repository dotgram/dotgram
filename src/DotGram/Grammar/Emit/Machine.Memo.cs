using System;
using System.Collections.Generic;
using System.Linq;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

/// <summary>
/// The memo of failures: a reader over tokens remembers where a rule that can reach itself has
/// failed, and answers a second entry there at once. And the memo of successes beside it, for the
/// rules of a recursion an ordered choice reads twice before it decides: where such a rule
/// succeeded, and what it left.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why.</b> A bracket in SQL can be a condition, a value or a subquery, and the reader finds
/// out which by trying them in turn. Each attempt that fails reads everything inside the bracket
/// before it fails, and the next attempt reads all of it again; a nest of brackets read that way
/// costs the cube of its depth, and almost every one of those entries is the same rule entered
/// at the same token after it has already failed there. One bit a rule and a token, set where the
/// rule fails and asked where it is entered, makes every such nest cost its depth.
/// </para>
/// <para>
/// <b>Which rules.</b> The ones the reader already probes the stack in (<see cref="Deepens"/>):
/// the entries of the grammar's recursion, which is where a reading can be repeated without bound.
/// A rule anywhere else is read at most a bounded number of times at a position, and asking a bit
/// there would cost every reading something to save nothing. A grammar without recursion has no
/// such rule, and its reader is written exactly as it was.
/// </para>
/// <para>
/// <b>What a bit may stand for.</b> Only a failure, and only one that a second reading would
/// repeat. Over tokens a rule's answer is a function of where it begins: its arguments are
/// written into it, its strength is a parameter (and only strength zero, where a bracket enters a
/// rule, is remembered), and the C# it runs answers from its arguments and the text (§7.2) — and
/// so does a construction whose value a guard reads, which runs during recognition too. That is a
/// contract and not something this file can check: C# that reads state other than by naming
/// <c>context</c> (a static field, say) is not seen, and a rule that reaches it is remembered all
/// the same. What can be seen is refused, decided over everything a candidate reaches:
/// </para>
/// <list type="bullet">
/// <item><description><c>context</c> — a hook that names <c>context</c> or the reading's state,
/// which a reading writes as it goes and never puts back;</description></item>
/// <item><description><c>gives back</c> — a rule marked <c>?</c>, which can be asked for another
/// reading after it answered;</description></item>
/// <item><description><c>counted</c> — a rule that comes back to itself where it stands and counts its
/// entries there (<see cref="Reentry.Bounded"/>): an entry inside its own chain reads under a bound
/// the outermost does not, and what it read is no answer for a shallower entry;</description></item>
/// <item><description><c>recover</c> — every rule of a machine that recovers: a recovery reads its
/// continuation and its element at one position and records what it rejected, which a remembered
/// failure would not record again;</description></item>
/// <item><description><c>buffered</c> — every rule of a machine reading a buffered input, where a
/// failure may be the buffer running out rather than the text;</description></item>
/// <item><description><c>characters</c> — every rule read over characters, where the lexer's
/// context or a window's end can make the same position read differently, and a literal of more
/// than one character over tokens, whose failure says the input ran out.</description></item>
/// </list>
/// <para>
/// <b>What a failure leaves behind.</b> Nothing on either carrier: the tape is put back to the
/// mark of whatever tried the rule, and the immediate carrier built nothing a failure keeps. What
/// it does leave is on the failure: the furthest position and what was expected there. A reading
/// that remembers a failure has already recorded it, and recording it again changes neither — with
/// one exception. Inside a look nothing is recorded, so a failure read inside one is not
/// remembered for a reading outside it: met again outside the look, it has to be read to say
/// what it expected. Where the class "while looking" is asked for, it is remembered apart (below).
/// </para>
/// <para>
/// <b>Where it lives.</b> On the <c>Ways</c> the reading rents, a word a token counted from where
/// the reading began, cleared over what the last reading used and kept under the pool's own
/// bound. Each reading clears it, so a parse that reads a refused input twice to say what it
/// expected reads it twice in full.
/// </para>
/// <para>
/// <b>Successes.</b> A failure remembered answers the shape where a bracket is tried as one thing
/// after another and each attempt fails inside it. It does not answer the shape where an attempt
/// <i>succeeds</i> through the nest and is refused only after it: an ordered choice whose
/// alternatives share a prefix holding a nested instance of the recursion they stand in, and
/// whose deciding token comes after that instance — <c>(CASE WHEN … END = 1)</c> read as a value
/// in brackets, refused at <c>=</c>, and read again as a condition in brackets, at every level:
/// two to the depth. <see cref="SharedRecursion"/> finds those choices at generation time, and
/// for the first rule of the cycle both alternatives enter at one token the reader remembers
/// successes too: where the rule ended and the value it left, two integers a rule and a token in
/// a run a rule, and whether a token has one a bit of the memo word beside the failure's, cleared
/// with it. A second entry at a remembered place hands the value over and returns the end, and
/// every level of the nest is read once. Only on the immediate carrier, whose values are objects
/// a register hands on: the tape numbers its records by where they were written, and a reading
/// given up has unwound them; and not where a construction may throw, since what a reading held
/// of that is let go with the reading. And only for the rules the failure memo remembers, under
/// the same contract (a rule's answer is a function of where it begins), at strength zero,
/// outside a look, for a reading of four tokens or more, and where the reading builds: a success
/// read unbuilt left no value to hand over, and is remembered as that. And a success is stored
/// only while the reading is inside an earlier alternative of a choice that keeps the rule, which
/// the reader counts (<see cref="KeepsPending"/>): stored while an earlier alternative is being
/// read, whether or not it wins, and not otherwise. Every success is stored instead where some
/// flagged alternative is not counted around
/// — read in place rather than called, or in a clone of its rule the reader could not match to the
/// choice the analysis named — and the carriers report says so. What it costs then is a store at
/// each success of a remembered rule inside such an alternative, and 8 bytes a token a rule.
/// </para>
/// <para>
/// <b>A look's pair.</b> A positive look that reads a rule whole, followed by the same rule read
/// again — <c>(AFTER ?=RegexSearch)? RegexSearch</c> — reads a nest of it twice at every level,
/// once in the look and once after it, and inside the look nothing is stored. So the rule a look
/// reads is kept for its pair, and its success inside the look is stored as well, its end
/// complemented: a reading that recorded nothing it refused on the way. Such a cell answers only
/// inside a look, where nothing is recorded either; a reading outside one reads the rule again to
/// record what it refused. A hit reads nothing, and a look refused around it is starved by what the
/// reading it stands for ran out at or was refused at the end of the input; so beside such a cell is
/// kept what the reading left marked, and a hit leaves it again. Every level is then read once
/// inside the looks and once after them. The
/// look's body is counted around as an earlier alternative is, and where the rule it reads is no
/// entry of the failure memo, it is remembered for the look alone, with a failure bit and a cell,
/// under the same contract, and answers no other choice. A cell kept for no look is written as it
/// was.
/// </para>
/// <para>
/// <b>While looking</b>, where <see cref="GramCompilerOptions.MemoiseWhileLooking"/> asks for it, and
/// nowhere else: with it off, a reader is written as above. Everything remembered is in one of two
/// classes. <i>Recorded</i>: read outside any look, where what it refused was recorded; it answers
/// everywhere. <i>While looking</i>: read inside a look, where nothing is recorded; it answers only a
/// reading inside a look, which owes no record either. Without the second, nothing a look read was
/// remembered but a look's pair, and two shapes cost two to their depth: a nest that fails inside a
/// look, tried two ways a level, and a look followed by the text it looked at read again — a look at
/// a bracket and then the bracket — at every level of a nest, where no choice the analysis names
/// keeps the rule.
/// </para>
/// <para>
/// So every remembered rule a look can read (<see cref="ChooseLooked"/>) has a second bit, set
/// where it fails inside a look and asked only inside one; and a cell, its end complemented, for
/// where it succeeded inside a look. The cell is a choice's cell where a choice keeps the rule,
/// and one of the look's own otherwise, which stores nothing read outside a look; a look's pair is
/// the general case of it. A reading that builds takes a cell only with its value, and a cell
/// written by a reading that built nothing says so and is written again by one that builds. Where a
/// construction may throw, and on the tape, a cell holds the end alone: it answers a reading that
/// builds nothing, and on the tape no rule a guard's value is built from has one, since the guard
/// builds from records an answer never wrote.
/// </para>
/// <para>
/// <b>What a reading inside a look leaves marked.</b> An answer reads nothing, and a positive
/// look refused around it is starved by what the reading it stands for ran out at or was refused
/// at the end of the input; a negative look puts those marks back around itself, so a rule read
/// under one and asked again under a positive look at the same token has to leave them again. So
/// beside each bit and cell of this class is kept what its reading left marked, and an answer
/// leaves it, as beside a look's pair: inside a look the reading begins from no marks, so that what
/// it leaves is its own, and the marks it found are put back under it where it ends
/// (<see cref="KeptBegun"/>); outside one it reads on the marks it found, and where it cannot tell
/// what it left from them, its cell keeps what it found as a bound (<see cref="KeptLeft"/>). Kept
/// only where the reader holds a positive look.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>
	/// Whether this machine's reader may remember where its rules failed
	/// (<see cref="GramCompilerOptions.MemoiseFailures"/>).
	/// </summary>
	internal bool MemoisesFailures => _settings.MemoisesFailures;

	/// <summary>
	/// Whether this machine's reader may remember where its rules succeeded as well
	/// (<see cref="GramCompilerOptions.MemoiseSuccesses"/>).
	/// </summary>
	internal bool MemoisesSuccesses => _settings.MemoisesSuccesses;

	/// <summary>
	/// The choices the shared-recursion analysis found in the grammar, each with the cycle it stands
	/// in (<see cref="SharedRecursion"/>): what decides which rules' successes are remembered. Null
	/// where the analysis was not run.
	/// </summary>
	internal IReadOnlyList<SharedRecursion.Pair>? SharedChoices => _settings.SharedChoices;

	/// <summary>The rules whose failures the reader remembers, each with the number of its bit.</summary>
	readonly Dictionary<RuleSymbol, int> _memo = [];

	/// <summary>The rules whose successes the reader remembers too, each with the number of its cell.</summary>
	readonly Dictionary<RuleSymbol, int> _kept = [];

	/// <summary>The candidates the reader does not remember, and why, for the report.</summary>
	readonly List<(RuleSymbol Rule, string Why)> _memoRefused = [];

	/// <summary>Whether the reader remembers any rule's failures.</summary>
	internal bool Memoises => _memo.Count > 0;

	/// <summary>The rules remembered, in the order of their bits.</summary>
	internal IEnumerable<RuleSymbol> Memoised => _memo.OrderBy(static one => one.Value).Select(static one => one.Key);

	/// <summary>The rules that probe the stack and are not remembered, each with its reason.</summary>
	internal IReadOnlyList<(RuleSymbol Rule, string Why)> MemoRefused => _memoRefused;

	/// <summary>Whether the reader keeps cells: where a rule succeeded and what it left, or what a reading read inside a look left marked.</summary>
	internal bool Keeps => Cells > 0 || Marked;

	/// <summary>
	/// The remembered rules a look can read — called inside one, through any chain of calls — each with its number in
	/// the class "while looking": what fails or succeeds inside a look is remembered apart, and answers inside a look.
	/// </summary>
	readonly Dictionary<RuleSymbol, int> _looked = [];

	/// <summary>The cells of the rules remembered while looking that no choice keeps, numbered after the cells choices keep.</summary>
	readonly Dictionary<RuleSymbol, int> _lookedCells = [];

	/// <summary>How many cells the reader has: those kept for choices, then those kept for looks alone.</summary>
	int Cells => _kept.Count + _lookedCells.Count;

	/// <summary>
	/// Whether what a reading read inside a look left marked is kept beside what is remembered of it: where the
	/// reader holds a positive look, which is what such a mark starves.
	/// </summary>
	bool Marked => _looked.Count > 0 && ReadsPositiveLooks;

	/// <summary>
	/// Whether this machine's reader remembers what its rules read inside a look apart, in the class "while looking"
	/// (<see cref="GramCompilerOptions.MemoiseWhileLooking"/>).
	/// </summary>
	bool MemoisesWhileLooking => _settings.MemoisesWhileLooking;

	/// <summary>
	/// Whether this machine's reader remembers under its context's version
	/// (<see cref="GramCompilerOptions.MemoiseUnderVersion"/>): a reader over tokens of a grammar that declares a
	/// context, and not a trace build, which says what it entered and left.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <b>Under a version.</b> A rule that reaches a hook naming the context reads more than its position says, so a
	/// reader that knows nothing of the context remembers nothing of it. A context that counts its own changes says
	/// the rest: a rule entered under one version and failing under the same one read a context that did not change
	/// while it was read, and fails again wherever it is entered at that position while the version is still that
	/// one. So the failure is written down with the version, a stamp a word of the memo, and answers only a reading
	/// that finds the stamp it holds; a word written under another version is cleared by the write that finds it.
	/// </para>
	/// <para>
	/// The entries of the recursion, and the units where a build asks for them (Machine.MemoUnits.cs), whose key takes
	/// the stamp as one more part. A cell holds what a rule left and a look's pair what it marked, and neither has a
	/// stamp here, so a reader under a version keeps none of them.
	/// </para>
	/// </remarks>
	internal bool Versioned => _settings.MemoisesUnderVersion && OverKinds && _graph.Context is not null && UsesContext && Tracing is null;

	/// <summary>Whether what a version answers is read again and held to the reading (<see cref="GramCompilerOptions.CheckRemembered"/>).</summary>
	bool ChecksVersioned => Versioned && _settings.ChecksRemembered;

	/// <summary>The context's version, as the C# a rule's method reads it by.</summary>
	const string VersionNow = "context.Version";

	/// <summary>
	/// Which of its constructions the reader runs where it stands, as the C# of three bits, or nothing where it runs
	/// them all wherever it stands.
	/// </summary>
	/// <remarks>
	/// A reader that builds as it reads leaves a construction out while an exception one threw is held, and inside a
	/// call whose value nothing reads, and runs it all the same inside a call whose value a guard asks for
	/// (Machine.Immediate.cs). A construction may write what a guard reads, so the same rule entered at the same place
	/// under the same version may fail where its constructions run and not where they do not, or the other way about.
	/// The three are therefore part of what a failure is remembered under: it answers only an entry that stands as the
	/// one that failed stood.
	/// </remarks>
	string? Standing
	{
		get
		{
			if (Carrier is not ImmediateCarrier immediate)
				return null;

			var standing = new List<string>();

			if (immediate.Holds)
				standing.Add("(faults != 0 ? 1 : 0)");

			if (immediate.Asks)
				standing.Add("(asking != 0 ? 2 : 0)");

			if (immediate.Unbuilding)
				standing.Add("(unbuilt != 0 ? 4 : 0)");

			return standing.Count == 0 ? null : string.Join(" | ", standing);
		}
	}

	/// <summary>What a failure under a version is remembered under, as C#: the version, with how the reader stands beside it (<see cref="Standing"/>).</summary>
	string StampNow => Standing is { } standing ? $"({VersionNow} << 3 | {standing})" : VersionNow;

	/// <summary>Whether the version is still the one something was entered under, as C#: nothing was written while it was read.</summary>
	/// <param name="entered">The local that holds what it was entered under (<see cref="StampNow"/>).</param>
	string StampStands(string entered)
	{
		return Standing is null ? $"{VersionNow} == {entered}" : $"{VersionNow} == {entered} >> 3";
	}

	/// <summary>Whether the reach is being asked for the entries a version stands over: a hook that names the context refuses none of them.</summary>
	bool _underVersion;

	/// <summary>How many runs of marks the reader keeps after its cells: one a rule remembered while looking, or one a look's pair.</summary>
	int MarkRuns => Marked ? _looked.Count : _lookMarks.Count;

	/// <summary>
	/// The run of a rule's marks after the cells — what a reading of it inside a look left marked — or null where none is
	/// kept: a rule remembered while looking where marks are, or a rule kept for a look's pair.
	/// </summary>
	int? MarksOf(RuleSymbol rule)
	{
		if (_looked.TryGetValue(rule, out var look))
			return Marked ? Cells + look : null;

		return _kept.TryGetValue(rule, out var cell) && _lookMarks.TryGetValue(cell, out var marks) ? marks : null;
	}

	/// <summary>
	/// Whether a rule's success read inside a look is stored, its end complemented, to answer a reading inside a look:
	/// a rule remembered while looking, or one kept for a look's pair.
	/// </summary>
	bool KeptInsideLooks(RuleSymbol rule)
	{
		return _looked.ContainsKey(rule) || _kept.TryGetValue(rule, out var cell) && _lookCells.Contains(cell);
	}

	/// <summary>
	/// Whether a reading of a rule takes the marks as it found them where it begins and puts them back where it ends
	/// (<see cref="KeptBegun"/>): a rule remembered while looking where marks are kept, and a rule kept for a look's
	/// pair whose body succeeds somewhere.
	/// </summary>
	bool MarksTaken(RuleSymbol rule, string body)
	{
		return MarksOf(rule) is not null && (_looked.ContainsKey(rule) || body.Contains("return p;", StringComparison.Ordinal));
	}

	/// <summary>The bit that says a rule failed at a token inside a look: after the cells' bits, in the same words.</summary>
	int LookedSlot(int look)
	{
		return _memo.Count + Cells + look;
	}

	/// <summary>The cell of a rule, kept for a choice or for looks alone.</summary>
	bool CellOf(RuleSymbol rule, out int cell)
	{
		return _kept.TryGetValue(rule, out cell) || _lookedCells.TryGetValue(rule, out cell);
	}

	/// <summary>
	/// Whether the reader writes a rule's cell: a choice's always; a look's own on the immediate carrier that holds
	/// what a construction throws only where the rule builds nothing or can be read unbuilt, since there an end is
	/// kept without its value and answers only a reading that builds nothing.
	/// </summary>
	bool CellWritten(RuleSymbol rule)
	{
		return _kept.ContainsKey(rule) || Carrier is not ImmediateCarrier { Holds: true } || KeptRegister(rule) is null || ReadUnbuilt(rule);
	}

	/// <summary>Whether a cell holds the value its rule left: on the immediate carrier, where a construction may not throw.</summary>
	bool CellsHoldValues => Carrier is ImmediateCarrier { Holds: false };

	/// <summary>The remembered rules a look can read, in the order of their numbers.</summary>
	internal IEnumerable<RuleSymbol> LookedRules => _looked.OrderBy(static one => one.Value).Select(static one => one.Key);

	/// <summary>The rules whose successes are remembered, in the order of their cells.</summary>
	internal IEnumerable<RuleSymbol> KeptRules => _kept.OrderBy(static one => one.Value).Select(static one => one.Key);

	/// <summary>The rules of a cycle whose successes this reader remembers, in the order of their cells.</summary>
	internal List<RuleSymbol> KeptOf(IReadOnlyList<RuleSymbol> cycle)
	{
		return KeptRules.Where(rule => cycle.Any(one => SameRule(one, rule))).ToList();
	}

	/// <summary>The rules whose successes this reader remembers for one choice: what answers its later alternative.</summary>
	internal IReadOnlyList<RuleSymbol> KeptFor(SharedRecursion.Pair pair)
	{
		return _keptFor.TryGetValue(pair, out var rules) ? rules : [];
	}

	/// <summary>Whether two rules are one rule as written: a rule is cloned per context and strength, and the analysis names the first clone.</summary>
	bool SameRule(RuleSymbol one, RuleSymbol other)
	{
		return ReferenceEquals(one, other) || ReferenceEquals(_graph.Origin(one), _graph.Origin(other));
	}

	/// <summary>Why this reader remembers no success of a cycle's rules, or null where it reads none of them.</summary>
	internal string? WhyNotKept(IReadOnlyList<RuleSymbol> cycle)
	{
		if (_directRules is null || !cycle.Any(_directRules.Contains))
			return null;

		if (!MemoisesSuccesses)
			return "the memo of successes is off (DOTGRAM_NO_SUCCESS_MEMO)";

		if (Tracing is not null)
			return "a trace build enters and leaves every rule it reads";

		if (Carrier is not ImmediateCarrier)
			return "the rules are carried deferred, whose records a reading given up has unwound";

		if (Carrier is ImmediateCarrier { Holds: true })
			return "a construction may throw (ConstructionsMayThrow), and what a reading held of that is let go with the reading";

		if (!OverKinds)
			return "the rules are read over characters";

		if (BufferedInput || BufferedBytes)
			return "the rules read a buffered input";

		if (ReadsRecovery)
			return "the reader recovers";

		var refused = _memoRefused.Where(one => cycle.Contains(one.Rule)).Select(static one => one.Why).Distinct().ToList();

		return refused.Count > 0
			? "a rule of the recursion " + string.Join(", ", refused.Select(static why => why switch
			{
				"context"    => "reaches a hook that names its context",
				"gives back" => "is marked '?' and can be asked for another reading",
				"characters" => "reads a literal of more than one character",
				"counted"    => "comes back to itself through a recognizer that does not move, and counts its entries",
				_            => why,
			}))
			: "no rule of the recursion is an entry of it that the failure memo remembers";
	}

	/// <summary>Whether the reader could remember successes at all: over tokens, immediately carried, not traced.</summary>
	/// <remarks>
	/// A trace build says what it entered and left, and an entry answered from the memo would be a
	/// frame it never opened; the tape's records are unwound with the reading that wrote them.
	/// </remarks>
	internal bool CouldKeep => MemoisesSuccesses && Memoises && Tracing is null && Carrier is ImmediateCarrier { Holds: false };

	/// <summary>What answers each flagged choice's later alternative: the rules kept for it (<see cref="ChooseKept"/>).</summary>
	readonly Dictionary<SharedRecursion.Pair, IReadOnlyList<RuleSymbol>> _keptFor = [];

	/// <summary>
	/// The earlier alternative of every flagged choice, with the choices it is the earlier
	/// alternative of: while one of them is being read, a later alternative of its choice is still
	/// to come, and a success of the rule kept for that choice may be asked for again. A success read
	/// while none is cannot be, so it is not stored (<see cref="KeepsPending"/>).
	/// </summary>
	readonly Dictionary<Node, List<SharedRecursion.Pair>> _pendingFirsts = new(NodeIdentity.Instance);

	/// <summary>Those of them the reader was written to count around: a part called from a choice or an option.</summary>
	readonly HashSet<Node> _wrapped = new(NodeIdentity.Instance);

	/// <summary>
	/// Whether every success is stored, the count notwithstanding: a flagged alternative the reader
	/// does not count around (an alternative read in place rather than called), or a clone of a
	/// flagged rule whose own choice could not be matched to the one the analysis named, would
	/// otherwise leave its nest unremembered.
	/// </summary>
	bool _keptAlways;

	/// <summary>Why every success is stored, for the carriers report; empty where the count decides.</summary>
	readonly List<string> _keptAlwaysWhy = [];

	/// <summary>Why every success is stored rather than those inside a flagged alternative, or null where the count decides.</summary>
	internal string? KeptAlwaysWhy => _keptAlways && _kept.Count > 0 ? string.Join("; ", _keptAlwaysWhy.Distinct()) : null;

	/// <summary>
	/// Whether the reader counts the flagged alternatives it is inside, a count a kept rule, and
	/// stores a success of a kept rule only inside an earlier alternative of a choice that keeps it.
	/// </summary>
	/// <remarks>
	/// Sound because a success is asked for again only by a later alternative of a flagged choice,
	/// after an earlier one read it: that reading is inside the earlier alternative, where the count
	/// of the rule kept for that choice is above zero. A count left raised by a part that failed
	/// costs stores, never a hit.
	/// </remarks>
	internal bool KeepsPending => _kept.Count > 0 && !_keptAlways && _pendingFirsts.Count > 0;

	/// <summary>Whether a node is the earlier alternative of a flagged choice, to be counted around: known before the kept rules are.</summary>
	internal bool IsPending(Node node)
	{
		return _pendingFirsts.ContainsKey(node);
	}

	/// <summary>The counts a node raises, being the earlier alternative of flagged choices: the cells of the rules kept for them; none where it is not.</summary>
	internal IReadOnlyList<int> Pending(Node node)
	{
		if (!_pendingFirsts.TryGetValue(node, out var pairs))
			return [];

		var cells = new List<int>();

		foreach (var pair in pairs)
			foreach (var rule in KeptFor(pair))
				if (_kept.TryGetValue(rule, out var cell) && !cells.Contains(cell))
					cells.Add(cell);

		cells.Sort();

		return cells;
	}

	/// <summary>The name of the count of a kept rule's cell.</summary>
	internal static string PendingOf(int cell)
	{
		return "keptPending" + cell.ToString(System.Globalization.CultureInfo.InvariantCulture);
	}

	/// <summary>The cell of a rule whose successes are remembered.</summary>
	internal int KeptCell(RuleSymbol rule)
	{
		return _kept[rule];
	}

	/// <summary>A flagged alternative the reader counts around, noted while the readers are first rendered.</summary>
	internal void Wrapped(Node node)
	{
		_wrapped.Add(node);
	}

	/// <summary>The earlier alternatives of the flagged choices, found before the readers are first rendered (<see cref="Settle"/>).</summary>
	void ChoosePending(IReadOnlyList<RuleSymbol> rules)
	{
		_pendingFirsts.Clear();
		_wrapped.Clear();
		_keptAlwaysWhy.Clear();
		_keptAlways = false;

		if (SharedChoices is null)
			return;

		foreach (var pair in SharedChoices)
		{
			if (pair.Level < SharedRecursion.Remembered)
				continue;

			// The choice as the analysis named it, in the rule it walked; and the same choice in every
			// clone of that rule this reader reads — a clone is walked in the same order, so the choice
			// is the one at the same place among the clone's.
			foreach (var rule in rules)
			{
				if (!ReferenceEquals(_graph.Origin(rule), _graph.Origin(pair.Rule)))
					continue;

				var choice = ReferenceEquals(rule, pair.Rule) ? pair.Choice : CloneOf(rule, pair);

				if (choice is null)
				{
					_keptAlways = true;
					_keptAlwaysWhy.Add($"'{pair.Rule.Name}' has a clone whose choice could not be matched to the one the analysis named");

					continue;
				}

				switch (choice)
				{
					case Node.Choice { Selection: null } alternatives when pair.First <= alternatives.Nodes.Count:
						Pend(alternatives.Nodes[pair.First - 1], pair);
						break;

					// An option's reading, or a repetition's turn: a part called from the loop, counted around as an alternative is.
					case Node.Repeat repeat:
						Pend(repeat.Body, pair);
						break;

					// A look's body: what it reads is the earlier reading, and what follows the look the later one.
					case Node.Lookahead { IsPositive: true } look:
						Pend(look.Body, pair);
						break;

					default:
						_keptAlways = true;
						_keptAlwaysWhy.Add($"'{pair.Rule.Name}' has a choice of a shape the reader does not count around ({pair.Shape})");
						break;
				}
			}
		}
	}

	/// <summary>
	/// The choice of a clone that stands where the analysis's choice stands in the rule it walked:
	/// the one at the same place among the clone's choices and repetitions, of the same kind and
	/// width; null where the clone's body is not laid out as the original's.
	/// </summary>
	Node? CloneOf(RuleSymbol clone, SharedRecursion.Pair pair)
	{
		if (!_graph.Bodies.TryGetValue(pair.Rule, out var original) || !_graph.Bodies.TryGetValue(clone, out var body))
			return null;

		var looks = pair.Choice is Node.Lookahead;
		var place = Choices(original, looks).FindIndex(node => ReferenceEquals(node, pair.Choice));
		var own   = Choices(body, looks);

		if (place < 0 || place >= own.Count)
			return null;

		return (pair.Choice, own[place]) switch
		{
			(Node.Choice a, Node.Choice b) when a.Nodes.Count == b.Nodes.Count && (a.Selection is null) == (b.Selection is null) => b,
			(Node.Repeat a, Node.Repeat b) when a.Min == b.Min && a.Max == b.Max => b,
			(Node.Lookahead, Node.Lookahead b) => b,
			_ => null,
		};
	}

	/// <summary>Every choice and repetition of a body, or every positive look of it, in the order a walk meets them.</summary>
	static List<Node> Choices(Node body, bool looks)
	{
		return NodeWalk.Descendants(body).Where(node => looks ? node is Node.Lookahead { IsPositive: true } : node is Node.Choice or Node.Repeat).ToList();
	}

	void Pend(Node alternative, SharedRecursion.Pair pair)
	{
		if (!_pendingFirsts.TryGetValue(alternative, out var pairs))
			_pendingFirsts[alternative] = pairs = [];

		pairs.Add(pair);
	}

	/// <summary>After the readers were first rendered: a flagged alternative none counted around means every success is stored.</summary>
	void SettlePending()
	{
		foreach (var entry in _pendingFirsts)
			if (!_wrapped.Contains(entry.Key))
			{
				_keptAlways = true;
				_keptAlwaysWhy.Add($"'{entry.Value[0].Rule.Name}' has an alternative the reader reads in place rather than calls");
			}
	}

	/// <summary>Whether anything this machine's reader writes is read inside a look: set where a look is written.</summary>
	/// <remarks>
	/// Kept as the reader is written rather than asked of the text afterwards: the text of a large
	/// grammar's reader is fifteen megabytes in a builder of thousands of chunks, and a search of it a
	/// character at a time cost seconds of the generator's time.
	/// </remarks>
	bool _looks;

	/// <summary>Whether the reader by methods writes how far the refusals inside a look got (Failure.Looked): where it holds a positive look.</summary>
	internal bool ReadsPositiveLooks { get; private set; }

	/// <summary>Words a token: one bit for every rule remembered, one more for every cell, and one for every rule remembered while looking, sixty-four to a word.</summary>
	int MemoWords => (_memo.Count + Cells + _looked.Count + 63) / 64;

	/// <summary>The bit that says a rule's success is remembered at a token: after the failures' bits, in the same words.</summary>
	int KeptSlot(int cell)
	{
		return _memo.Count + cell;
	}

	/// <summary>
	/// The shortest reading worth remembering, in tokens. A rule read again over one or two tokens costs
	/// what the store would, and the nest the memo is for re-reads its longer levels: the innermost
	/// ones are read once per alternative, a bounded number of times, and every level above them is
	/// answered. So the hot, short successes — a name, a literal, a bracket around one — are not stored.
	/// </summary>
	const int KeptSpan = 4;

	/// <summary>Which of the rules that probe the stack the reader remembers, and why not the rest.</summary>
	void ChooseMemo(IReadOnlyList<RuleSymbol> rules)
	{
		_memo.Clear();
		_memoRefused.Clear();
		_kept.Clear();
		_looked.Clear();
		_lookedCells.Clear();

		// What the last render wrote down, so that a second render of this machine writes only the methods its own bodies call.
		_lookFails  = false;
		_keeps      = false;
		_keepsMarks = false;

		if (!MemoisesFailures)
			return;

		var candidates = rules.Where(Deepens).ToList();

		if (candidates.Count == 0)
			return;

		var whole =
			!OverKinds ? "characters" :
			BufferedInput || BufferedBytes ? "buffered" :
			ReadsRecovery ? "recover" :
			null;

		// Under a version a hook that names the context refuses nothing: the stamp answers for it.
		_underVersion = Versioned;

		var reach = whole is null ? MemoReach(rules) : null;

		_underVersion = false;

		foreach (var rule in candidates)
		{
			// A rule whose entries at one position are counted answers, at a depth, only what is left below it: what an
			// entry inside its own chain read is no answer a shallower entry there could take.
			var why = whole ??
				(_opens is not null && _opens.Contains(rule) ? "gives back" :
				Reentry.Bounded(_graph, rule) ? "counted" :
				reach!.TryGetValue(rule, out var found) ? found : null);

			if (why is null)
				_memo[rule] = _memo.Count;
			else
				_memoRefused.Add((rule, why));
		}

		ChooseKept(rules, reach);
		ChooseLooked(rules);
	}

	/// <summary>
	/// Which of the remembered rules are remembered while looking as well: those a look can read. Inside a look
	/// nothing is recorded, so what fails there is not remembered for the reading outside it, and a nest read inside
	/// a look that tries a level two ways reads it two to the depth. Such a rule keeps a second bit, set where it
	/// fails inside a look and asked only inside one; and a cell, where it succeeded inside a look and what it left,
	/// which answers only inside one too.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The cell holds the value on the immediate carrier, and a reading that builds takes it only with one
	/// (<see cref="KeptAsked"/>). Where a construction may throw it holds the end alone, which answers a reading that
	/// builds nothing. On the tape a value is built by the guard that asks for it, after the rule has returned, from
	/// the records under it, and a reading answered from a cell wrote none: so there the end alone is kept, and only
	/// for a rule no guard's value is built from. A rule a guard builds from is read again inside a look, as it was.
	/// </para>
	/// <para>
	/// Only where <see cref="GramCompilerOptions.MemoiseWhileLooking"/> asks for it, and not in a trace build, which
	/// says what it entered and left.
	/// </para>
	/// </remarks>
	void ChooseLooked(IReadOnlyList<RuleSymbol> rules)
	{
		if (!MemoisesWhileLooking || _memo.Count == 0 || !_looks || Tracing is not null || Versioned)
			return;

		var inside = new HashSet<RuleSymbol>();

		foreach (var rule in rules)
		{
			if (!_graph.Bodies.TryGetValue(rule, out var body))
				continue;

			foreach (var look in NodeWalk.Descendants(body).OfType<Node.Lookahead>())
				foreach (var node in NodeWalk.Descendants(look.Body))
					if (node is Node.Call(var called, _))
						inside.Add(called);
		}

		Called(inside);

		foreach (var rule in Memoised)
			if (inside.Contains(rule))
				_looked[rule] = _looked.Count;

		// The cells are the memo of successes', and off with it.
		if (_looked.Count == 0 || !MemoisesSuccesses)
			return;

		// What a guard's value is built from, on the tape: the rule the guard stands in and whatever it calls.
		HashSet<RuleSymbol>? built = null;

		if (Carrier is not ImmediateCarrier)
		{
			built = [];

			foreach (var rule in rules)
				if (_graph.Bodies.TryGetValue(rule, out var body) && NodeWalk.Descendants(body).OfType<Node.Guard>().Any(guard => GuardAsksValue(rule, guard)))
					built.Add(rule);

			Called(built);
		}

		foreach (var rule in LookedRules)
			if (!_kept.ContainsKey(rule) && (built is null || !built.Contains(rule)))
				_lookedCells[rule] = _kept.Count + _lookedCells.Count;
	}

	/// <summary>Adds to a set of rules every rule they call, through any chain of calls.</summary>
	void Called(HashSet<RuleSymbol> reached)
	{
		var pending = new Stack<RuleSymbol>(reached);

		while (pending.Count > 0)
		{
			if (!_graph.Bodies.TryGetValue(pending.Pop(), out var body))
				continue;

			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Call(var called, _) && reached.Add(called))
					pending.Push(called);
		}
	}

	/// <summary>
	/// Which of the remembered rules remember their successes too: for every choice that reads a
	/// nested instance of its cycle before it decides (<see cref="SharedRecursion"/>, levels 2 and
	/// 3), the first rule of the cycle both alternatives enter at one token that the failure memo
	/// remembers — from that entry on the two readings are one reading, and a second entry there is
	/// answered without the nest being read — or, where no such rule is remembered, every
	/// remembered rule of the cycle, each of which some way round it passes. For a look's pair, the
	/// rule the look reads, remembered for the look alone where the failure memo did not choose it.
	/// </summary>
	/// <remarks>
	/// The fewest rules that answer the nest, because every rule remembered costs a store at each
	/// of its successes on the accepted path: the whole cycle read +13 % to +34 % on SQL:2023's
	/// nests of brackets, the one rule both alternatives enter does not.
	/// </remarks>
	void ChooseKept(IReadOnlyList<RuleSymbol> rules, Dictionary<RuleSymbol, string?>? reach)
	{
		_keptFor.Clear();
		_lookCells.Clear();
		_lookMarks.Clear();

		if (SharedChoices is null || reach is null || !MemoisesSuccesses || Tracing is not null || Versioned || Carrier is not ImmediateCarrier { Holds: false })
			return;

		var looked = new HashSet<RuleSymbol>();

		// The rule a look reads whole, where the look is the earlier reading of its pair, may be no entry
		// of the recursion's failure memo: nothing comes back into the recursion through it. It is
		// remembered then for the look alone, a failure bit and a cell, under the candidates' contract.
		foreach (var pair in SharedChoices)
		{
			if (pair.Level < SharedRecursion.Remembered || pair.Choice is not Node.Lookahead(true, Node.Call(var read, _)) || !pair.Cycle.Any(one => SameRule(one, read)))
				continue;

			foreach (var rule in rules)
			{
				if (!SameRule(rule, read) || _memo.ContainsKey(rule))
					continue;

				var refused = !reach.TryGetValue(rule, out var why) || why is not null || _opens is not null && _opens.Contains(rule) || Reentry.Bounded(_graph, rule);

				if (refused)
					continue;

				_memo[rule] = _memo.Count;
				looked.Add(rule);
			}
		}

		if (!CouldKeep)
			return;

		var kept  = new HashSet<RuleSymbol>();
		var looks = new HashSet<RuleSymbol>();

		foreach (var pair in SharedChoices)
		{
			if (pair.Level < SharedRecursion.Remembered)
				continue;

			var mine = new List<RuleSymbol>();

			// A look's pair is answered by the rule the look reads, both readings entering it at one token;
			// a rule remembered for a look alone answers no other pair.
			if (pair.Choice is Node.Lookahead(true, Node.Call(var read, _)))
				mine.AddRange(Remembered([read]));

			foreach (var joint in pair.Joint)
			{
				if (mine.Count > 0)
					break;

				mine.AddRange(Remembered(joint).Where(rule => !looked.Contains(rule)));
			}

			if (mine.Count == 0)
				mine.AddRange(Remembered(pair.Cycle).Where(rule => !looked.Contains(rule)));

			_keptFor[pair] = mine;
			kept.UnionWith(mine);

			// Remembered while looking, every rule a look reads answers inside a look (ChooseLooked): the pair is the
			// general case of it, and has no cell of its own kind.
			if (pair.Choice is Node.Lookahead && !MemoisesWhileLooking)
				looks.UnionWith(mine);
		}

		foreach (var rule in Memoised)
			if (kept.Contains(rule))
			{
				_kept[rule] = _kept.Count;

				if (looks.Contains(rule))
					_lookCells.Add(_kept[rule]);
			}

		foreach (var cell in _lookCells.OrderBy(static one => one))
			_lookMarks[cell] = _kept.Count + _lookMarks.Count;
	}

	/// <summary>
	/// Beside each cell kept for a look's pair, a run of its own after the cells: what the reading it
	/// stands for left marked — how far the input ran out, and how far a refusal at the end got — so
	/// that a hit leaves what the reading would have (<see cref="KeptLeft"/>).
	/// </summary>
	readonly Dictionary<int, int> _lookMarks = [];

	/// <summary>
	/// The cells kept for a look's pair: a success read inside the look is stored there too, as read
	/// unrecorded (its end complemented), since nothing the reading refused on its way was recorded. It
	/// answers inside a look, where nothing is recorded either, and a reading outside one reads it
	/// again to record what it refused. None where the reader remembers while looking, of which this is a case.
	/// </summary>
	readonly HashSet<int> _lookCells = [];

	/// <summary>The remembered rules among the clones of the rules named, as this machine reads them.</summary>
	List<RuleSymbol> Remembered(IReadOnlyList<RuleSymbol> named)
	{
		return Memoised.Where(rule => named.Any(one => SameRule(one, rule))).ToList();
	}

	/// <summary>
	/// For every rule the reader reaches, why its reading could depend on more than where it
	/// begins, or nothing where it could not: its own body, and everything it calls, to a fixpoint.
	/// </summary>
	Dictionary<RuleSymbol, string?> MemoReach(IReadOnlyList<RuleSymbol> rules)
	{
		var verdict = new Dictionary<RuleSymbol, string?>();
		var calls   = new Dictionary<RuleSymbol, List<RuleSymbol>>();
		var pending = new Stack<RuleSymbol>(rules);

		while (pending.Count > 0)
		{
			var rule = pending.Pop();

			if (verdict.ContainsKey(rule))
				continue;

			verdict[rule] = null;
			calls[rule]   = [];

			if (!_graph.Bodies.TryGetValue(rule, out var body))
				continue;

			foreach (var node in NodeWalk.Descendants(body))
			{
				if (verdict[rule] is null && MemoRefusal(rule, node) is { } why)
					verdict[rule] = why;

				if (node is Node.Call(var called, _))
				{
					calls[rule].Add(called);
					pending.Push(called);
				}
			}
		}

		// A rule is what it calls: one refusal anywhere below is the rule's own.
		for (var changed = true; changed; )
		{
			changed = false;

			foreach (var pair in calls)
			{
				if (verdict[pair.Key] is not null)
					continue;

				foreach (var one in pair.Value)
				{
					if (verdict[one] is { } why)
					{
						verdict[pair.Key] = why;
						changed       = true;

						break;
					}
				}
			}
		}

		return verdict;
	}

	/// <summary>Why one node of a rule makes its reading depend on more than where it begins, or null.</summary>
	string? MemoRefusal(RuleSymbol rule, Node node)
	{
		switch (node)
		{
			// A `when`, and a `switch`'s selector, which is one.
			case Node.Guard guard when NamesState(rule, guard.Text):
				return "context";

			// A `=>` runs during recognition on the immediate carrier, and on the tape wherever a
			// guard asks for its value.
			case Node.Construct { How: Construction.Expression expression } when NamesState(rule, expression.Text):
				return "context";

			case Node.External { UsesContext: true } when !_underVersion:
				return "context";

			// Over tokens a literal is one kind; one of more is read as characters, and the input
			// running out inside it is recorded beside the refusal.
			case Node.Literal { Text.Length: > 1 }:
				return "characters";

			default:
				return null;
		}
	}

	/// <summary>Whether C# a hook in a rule runs names what a reading writes as it goes.</summary>
	/// <remarks>
	/// <c>context</c> is the reading's only where the rule has one declared; elsewhere it is a name
	/// like any other — T-SQL's <c>EXECUTE</c> captures its <c>context</c> clause under it.
	/// </remarks>
	bool NamesState(RuleSymbol rule, string text)
	{
		return !_underVersion && _graph.ContextOf(rule) is not null && CSharpEmitter.Uses(_graph, text, "context") ||
			CSharpEmitter.Uses(_graph, text, "parserState") ||
			CSharpEmitter.Uses(_graph, text, "parserMarks");
	}

	/// <summary>Where the memo word of a rule entered at <c>pos</c> is, as C#.</summary>
	string MemoIndex(int slot)
	{
		return MemoWords == 1 ? "pos - memoAt" : $"(pos - memoAt) * {MemoWords} + {slot / 64}";
	}

	/// <summary>The bit of a rule in its word, as C#.</summary>
	static string MemoBit(int slot)
	{
		return "0x" + (1UL << (slot % 64)).ToString("X", System.Globalization.CultureInfo.InvariantCulture) + "UL";
	}

	/// <summary>
	/// The memo asked at the top of a remembered rule's method: failed here already, fail again.
	/// </summary>
	/// <remarks>
	/// Before the stack probe, since an answer that reads nothing needs no stack. Where entries are
	/// counted, the answer is one entry, as a reading would have been.
	/// </remarks>
	/// <param name="body">The rule's body as rendered, which says whether it ever succeeds and whether it is read unbuilt.</param>
	void MemoAsked(Writer file, RuleSymbol rule, int slot, string body)
	{
		var index = MemoIndex(slot);
		var power = _graph.Climbing.ContainsKey(rule) ? "power == 0 && " : "";

		if (Versioned)
		{
			VersionedAsked(file, rule, $"{power}(uint)({index}) < (uint)memo.Length && (memo[{index}] & {MemoBit(slot)}) != 0 && stamps[{index}] == memoEntered");

			return;
		}

		if (CellOf(rule, out var cell) && CellWritten(rule) && body.Contains("return p;", StringComparison.Ordinal))
		{
			KeptAsked(file, rule, slot, cell, body);

			return;
		}

		// A rule a look can read, with no cell: the word of its two bits read once.
		if (_looked.TryGetValue(rule, out var look))
		{
			file.Line("// Failed here already in this reading, and a second reading would fail again; failed here inside a look,");
			file.Line("// and a reading inside a look, which records nothing either, would fail again (Machine.Memo.cs).");

			using (file.Block($"if ({power}(uint)({index}) < (uint)memo.Length)"))
			{
				file.Line($"var word = memo[{index}];");
				file.Line();
				file.Line($"if ((word & {MemoBit(slot)}) != 0)");
				MemoAnswered(file, rule);
				file.Line();
				LookedAsked(file, rule, slot, look);
			}

			file.Line();

			return;
		}

		file.Line("// Failed here already in this reading, and a second reading would fail again (Machine.Memo.cs).");
		file.Line(
			$"if ({power}(uint)({index}) < (uint)memo.Length && " +
			$"(memo[{index}] & {MemoBit(slot)}) != 0)");

		if (CountsRules || Tracing is not null)
		{
			using (file.Block(""))
			{
				if (CountsRules)
				{
					file.Line("#if DOTGRAM_COUNTS");
					file.Line($"{EnteredOf(rule)}++;");
					file.Line("#endif");
					file.Line();
				}

				// Answered without being read: neither entered nor left, and said so.
				if (Tracing is not null)
					file.Line($"failure.Trace?.Remembered({TraceOf(rule)}, pos);");

				file.Line("return -1;");
			}
		}
		else
		{
			file.Then("return -1;");
		}

		file.Line();
	}

	/// <summary>
	/// The memo asked under a version: failed here already while the context was as it is now, fail again. And the
	/// version the rule is entered under, which its failure is written down with.
	/// </summary>
	/// <remarks>
	/// A build that checks answers nothing: it notes that the memo would have, reads the rule, and counts a rule that
	/// then succeeds (<see cref="MemoBody"/>).
	/// </remarks>
	void VersionedAsked(Writer file, RuleSymbol rule, string asked)
	{
		file.Line("// What the rule is entered under: the context's version, and how the reader stands. Its failure is remembered under it.");
		file.Line($"var memoEntered = {StampNow};");
		file.Line();
		file.Line("// Failed here already in this reading while the context was as it is now, and a second reading would fail again (Machine.Memo.cs).");

		if (ChecksVersioned)
		{
			file.Line($"var memoHit = {asked};");
			file.Line("if (memoHit) MemoChecked_DotGram++;");
		}
		else
		{
			file.Line($"if ({asked})");
			MemoAnswered(file, rule);
		}

		file.Line();
	}

	/// <summary>What follows the test of a failure's bit: the rule answered as failed, counted and told where a build counts or traces.</summary>
	void MemoAnswered(Writer file, RuleSymbol rule)
	{
		if (CountsRules || Tracing is not null)
		{
			using (file.Block(""))
			{
				if (CountsRules)
				{
					file.Line("#if DOTGRAM_COUNTS");
					file.Line($"{EnteredOf(rule)}++;");
					file.Line("#endif");
					file.Line();
				}

				// Answered without being read: neither entered nor left, and said so.
				if (Tracing is not null)
					file.Line($"failure.Trace?.Remembered({TraceOf(rule)}, pos);");

				file.Line("return -1;");
			}
		}
		else
		{
			file.Then("return -1;");
		}
	}

	/// <summary>
	/// The bit of the class "while looking" asked, inside the test of the memo word a rule's failure bit was read
	/// from: failed here inside a look, and asked inside one, fail again, leaving what that reading left marked.
	/// </summary>
	void LookedAsked(Writer file, RuleSymbol rule, int slot, int look)
	{
		var bit  = LookedSlot(look);
		var word = slot / 64 == bit / 64 ? "word" : $"memo[{MemoIndex(bit)}]";

		using (file.Block($"if (({word} & {MemoBit(bit)}) != 0 && failure.Looking > 0)"))
		{
			if (CountsRules)
			{
				file.Line("#if DOTGRAM_COUNTS");
				file.Line($"{EnteredOf(rule)}++;");
				file.Line("#endif");
				file.Line();
			}

			if (Marked)
				MarksLeft(file, rule);

			file.Line("return -1;");
		}
	}

	/// <summary>What the reading a remembered answer stands for left marked, left again: a look refused around the answer is starved by it.</summary>
	void MarksLeft(Writer file, RuleSymbol rule)
	{
		file.Line($"var marksAt = {MarksOf(rule)} * keptRun + (pos - memoAt) * 2;");
		file.Line();
		file.Line("if (kept[marksAt] > failure.OutOfInput) failure.OutOfInput = kept[marksAt];");
		file.Line("if (kept[marksAt + 1] > failure.Looked) failure.Looked = kept[marksAt + 1];");
		file.Line();
	}

	/// <summary>Conditions as one: each that is a choice of its own in brackets, where there is more than one.</summary>
	static string All(List<string> when)
	{
		return when.Count == 1 ? when[0] : string.Join(" && ", when.Select(static one => one.Contains("||", StringComparison.Ordinal) ? $"({one})" : one));
	}

	/// <summary>
	/// The marks a reading inside a look left, as the two arguments that keep them: how far the input ran out, and a
	/// refusal at the end of the input. Its own, since it began from none (<see cref="KeptBegun"/>).
	/// </summary>
	string MarksOwn()
	{
		return $"failure.OutOfInput, {RawPast("(failure.Looked - 1)")} ? failure.Looked : 0";
	}

	/// <summary>
	/// The marks a reading outside a look left, as the two arguments that keep them. It read on the marks it found,
	/// and a mark it did not move it either left at or short of where it found it; where it found the mark past where
	/// it began, or a refusal at the end already counted, what it left cannot be told apart, and what it found is kept,
	/// complemented: a bound that answers only a reading that finds the marks at least that far (<see cref="KeptAsked"/>).
	/// </summary>
	string MarksFound()
	{
		return
			"failure.OutOfInput > keptOut ? failure.OutOfInput : keptOut > pos ? ~keptOut : 0, " +
			$"failure.Looked > keptLooked ? {RawPast("(failure.Looked - 1)")} ? failure.Looked : 0 : keptLooked != 0 && {RawPast("(keptLooked - 1)")} ? ~keptLooked : 0";
	}

	/// <summary>
	/// A remembered rule's body: every failure goes through one place, which remembers it.
	/// </summary>
	/// <returns>False where the body never fails, and so has nothing to remember.</returns>
	/// <remarks>
	/// A trace build's body was written sending its failures here already (ReaderWriter.Fails),
	/// each closing the frames open where it stood, and the rule is left here once.
	/// </remarks>
	bool MemoBody(Writer file, RuleSymbol rule, int slot, string body)
	{
		const string Refused   = "return -1;";
		const string Succeeded = "return p;";

		if (!body.Contains(Tracing is null ? Refused : "goto Failed;", StringComparison.Ordinal))
			return false;

		// A success leaves through one place too, where it is remembered: every `return p;` of the
		// body is the rule succeeding at p, and a body with none never succeeds.
		var celled = CellOf(rule, out var cell) && CellWritten(rule) && body.Contains(Succeeded, StringComparison.Ordinal);
		var looked = _looked.TryGetValue(rule, out var look);

		// Where a reading took the marks as it found them (KeptBegun), it puts them back at either end.
		var marked = MarksTaken(rule, body);

		// A success of a rule whose marks are taken leaves through one place as well, cell or none.
		var kept = celled || marked && body.Contains(Succeeded, StringComparison.Ordinal);

		// A build that checks what a version answers counts a rule the memo would have answered that succeeds.
		if (ChecksVersioned)
			body = body.Replace(Succeeded, "{ if (memoHit) MemoBroken_DotGram++; return p; }");

		file.Write(Tracing is null ? (kept ? body.Replace(Refused, "goto Failed;").Replace(Succeeded, "goto Kept;") : body.Replace(Refused, "goto Failed;")) : body);
		file.Line();

		if (kept)
			KeptLeft(file, rule, celled ? cell : null);

		file.Line("Failed:");

		// A look's pair puts the marks back before the failure is written down, which reads none of them.
		if (marked && !looked)
			KeptFound(file);

		var call   = Versioned
			? $"if ({StampStands("memoEntered")}) MemoFailed(pos, {slot / 64}, {MemoBit(slot)}, memoEntered);"
			: $"MemoFailed(pos, {slot / 64}, {MemoBit(slot)});";
		var climbs = _graph.Climbing.ContainsKey(rule);

		// `power` is the strength the rule was entered at, as at the top of the method: the
		// ceiling a climbing rule carries across its turns is a local of its own (Machine.Ceils)
		// and never folded into it, so a failure after a turn has set one is still remembered.
		//
		// Inside a look nothing is recorded, and the failure is remembered for a reading inside a look alone, with
		// what it left marked, which is its own (KeptBegun): taken before the marks it found are put back.
		if (looked)
		{
			var bit    = LookedSlot(look);
			var marks  = marked ? $", {MarksOf(rule)}, {MarksOwn()}" : "";
			var failed = $"LookFailed(pos, {bit / 64}, {MemoBit(bit)}{marks});";

			using (file.Block("if (failure.Looking > 0)"))
			{
				if (climbs)
				{
					file.Line("if (power == 0)");
					file.Then(failed);
				}
				else
				{
					file.Line(failed);
				}
			}

			file.Line(climbs ? "else if (power == 0)" : "else");
			file.Then(call);

			_lookFails = true;

			if (marked)
			{
				file.Line();
				KeptFound(file);
			}
		}
		else if (climbs)
		{
			file.Line("if (power == 0)");

			if (Versioned)
			{
				using (file.Block(""))
					file.Line(call);
			}
			else
			{
				file.Then(call);
			}
		}
		else
		{
			file.Line(call);
		}

		if (!looked || !marked)
			file.Line();

		file.Line(Tracing is null ? Refused : $"return Exited_DotGram({TraceOf(rule)}, pos, -1);");

		return true;
	}

	/// <summary>Whether a rule's failure inside a look is written down somewhere: said where one is, and read by what is written after the methods.</summary>
	bool _lookFails;

	/// <summary>Whether a rule's success is written down somewhere, and whether one is with its marks.</summary>
	bool _keeps, _keepsMarks;

	/// <summary>The reader's fields the remembered rules read, and where they come from.</summary>
	void MemoFields(Writer header)
	{
		header.Line("/// <summary>Where each remembered rule has failed in this reading: a bit a rule, from <c>Ways_DotGram.Memo</c>.</summary>");
		header.Line("readonly ulong[] memo;");
		header.Line("/// <summary>The token the memo's first word stands for: where the reading began.</summary>");
		header.Line("readonly int memoAt;");

		if (Versioned)
		{
			header.Line("/// <summary>The version of the context each word of the memo was written under, from <c>Ways_DotGram.MemoStamps</c>.</summary>");
			header.Line("readonly int[] stamps;");
		}

		if (ChecksVersioned)
		{
			header.Line("/// <summary>How many rules the memo would have answered as failed went on to succeed: none, where the context counts its changes.</summary>");
			header.Line("internal static long MemoBroken_DotGram;");
			header.Line();
			header.Line("/// <summary>The answers the memo would have given, each read again.</summary>");
			header.Line("internal static long MemoChecked_DotGram;");
		}

		if (Keeps)
		{
			header.Line("/// <summary>Where each remembered rule's successes ended and what they left: two integers a token, a run of them a rule, from <c>Ways_DotGram.Kept</c>.</summary>");
			header.Line("readonly int[] kept;");
			header.Line("/// <summary>How long one rule's run is: two integers a token of the reading.</summary>");
			header.Line("readonly int keptRun;");
		}
	}

	/// <summary>The constructor's half: the memo is the tape's, and so travels with it to another stack.</summary>
	void MemoTaken(Writer header)
	{
		header.Line("this.memo    = ways.Memo;");
		header.Line("this.memoAt  = ways.MemoAt;");

		if (Versioned)
			header.Line("this.stamps  = ways.MemoStamps;");

		if (Keeps)
		{
			header.Line("this.kept    = ways.Kept;");
			header.Line("this.keptRun = ways.KeptRun;");
		}
	}

	/// <summary>Where a remembered rule's failure is written down.</summary>
	/// <param name="looks">Whether anything this reader reads is read inside a look.</param>
	void MemoFailedMethod(Writer header, bool looks)
	{
		// A look's pair is written down wherever there are cells; a cell remembered while looking only where a
		// success is.
		if (_keeps || !MemoisesWhileLooking && Keeps)
			KeptMethod(header);

		if (_lookFails)
			LookFailedMethod(header);

		header.Line();
		header.Line("/// <summary>Remembers that a rule entered at <paramref name=\"pos\"/> failed there (Machine.Memo.cs).</summary>");

		if (Versioned)
			header.Line("/// <param name=\"version\">What the rule was entered under and failed under: the version of the context, and how the reader stood.</param>");

		using (header.Block(Versioned ? "void MemoFailed(int pos, int word, ulong bit, int version)" : "void MemoFailed(int pos, int word, ulong bit)"))
		{
			if (looks)
			{
				header.Line("// Nothing a look refuses is recorded; a reading outside it that met the bit would record");
				header.Line("// nothing either, and what was expected there would go unsaid.");
				header.Line("if (failure.Looking > 0)");
				header.Then("return;");
				header.Line();
			}

			header.Line($"var at = (pos - memoAt) * {MemoWords} + word;");
			header.Line();

			using (header.Block("if ((uint)at < (uint)memo.Length)"))
			{
				if (Versioned)
				{
					header.Line("// A word written under another version holds nothing of this one.");

					using (header.Block("if (stamps[at] != version)"))
					{
						header.Line("stamps[at] = version;");
						header.Line("memo[at]   = bit;");
					}

					header.Line("else");
					header.Then("memo[at] |= bit;");
				}
				else
				{
					header.Line("memo[at] |= bit;");
				}

				header.Line();
				header.Line("if (at >= ways.MemoUsed)");
				header.Then("ways.MemoUsed = at + 1;");
			}
		}
	}

	/// <summary>Where a rule's failure inside a look is written down, with what its reading left marked where marks are kept.</summary>
	void LookFailedMethod(Writer header)
	{
		header.Line();
		header.Line("/// <summary>Remembers that a rule entered at <paramref name=\"pos\"/> inside a look failed there, for a reading inside a look (Machine.Memo.cs).</summary>");

		if (Marked)
			header.Line("/// <param name=\"marks\">The run of the rule's marks: how far the input ran out in the reading, and how far a refusal at the end got, or 0.</param>");

		using (header.Block(Marked ? "void LookFailed(int pos, int word, ulong bit, int marks, int outOfInput, int looked)" : "void LookFailed(int pos, int word, ulong bit)"))
		{
			header.Line($"var at = (pos - memoAt) * {MemoWords} + word;");
			header.Line();

			using (header.Block("if ((uint)at < (uint)memo.Length)"))
			{
				header.Line("memo[at] |= bit;");
				header.Line();
				header.Line("if (at >= ways.MemoUsed)");
				header.Then("ways.MemoUsed = at + 1;");

				if (Marked)
				{
					header.Line();
					header.Line("var marksAt = marks * keptRun + (pos - memoAt) * 2;");
					header.Line();
					header.Line("kept[marksAt]     = outOfInput;");
					header.Line("kept[marksAt + 1] = looked;");
				}
			}
		}
	}

	/// <summary>The entry's half: what an earlier reading remembered is not this one's.</summary>
	void MemoBegun(Writer file)
	{
		file.Line("// What an earlier reading remembered is not this one's: each reading begins with nothing failed.");
		file.Line($"ways.Memoise(pos, (text.Length - pos + 1) * {MemoWords});");

		if (Versioned)
			file.Line("ways.Stamp();");

		if (Keeps)
			file.Line($"ways.KeepRoom({Cells + MarkRuns}, text.Length - pos + 1);");
	}

	/// <summary>The register a remembered rule's value is handed through, or null where it has none.</summary>
	string? KeptRegister(RuleSymbol rule)
	{
		return Valued(rule) ? Carrier.Last(rule) : null;
	}

	/// <summary>Whether a rule can be read unbuilt — a call whose value nobody reads, or after a loop gave a way back twice — where its construction does not run (Machine.Immediate.cs, Held).</summary>
	bool ReadUnbuilt(RuleSymbol rule)
	{
		return Carrier is ImmediateCarrier { Unbuilding: true } && Demands.ReadUnbuilt(rule);
	}

	/// <summary>
	/// The memo asked at the top of a rule whose successes are remembered too: the word of its two
	/// bits read once — failed here already, fail again; succeeded here already, hand over what it
	/// left and return where it ended.
	/// </summary>
	/// <remarks>
	/// A success read unbuilt left no value, and is remembered as that: a reading that builds
	/// reads the rule again rather than take it, and a reading that does not build takes any.
	/// So the probe answers in every reading, and a nest the reader reads unbuilt — a refused
	/// text read again for its message, behind a look — costs its depth as an accepted one does.
	/// </remarks>
	void KeptAsked(Writer file, RuleSymbol rule, int slot, int cell, string body)
	{
		var register = CellsHoldValues ? KeptRegister(rule) : null;
		var unbuilt  = register is not null && ReadUnbuilt(rule);
		var power    = _graph.Climbing.ContainsKey(rule) ? "power == 0 && " : "";
		var index    = MemoIndex(slot);
		var sameWord = slot / 64 == KeptSlot(cell) / 64;
		var looked   = KeptInsideLooks(rule);
		var marks    = MarksOf(rule);

		// A cell that holds a value says where a reading built none (-2), and a reading that builds reads the rule
		// again. One that holds none — the end alone, where a construction may throw — answers only a reading that
		// builds nothing; and on the tape only a rule no guard's value is built from has one (ChooseLooked).
		var built =
			unbuilt ? " && (unbuilt != 0 || kept[keptAt + 1] != -2)" :
			Carrier is ImmediateCarrier { Holds: true } && KeptRegister(rule) is not null ? " && unbuilt != 0" :
			"";

		file.Line("// Failed here already in this reading, and a second reading would fail again; succeeded here");
		file.Line("// already, and the same reading would end at the same place with the same value (Machine.Memo.cs).");

		using (file.Block($"if ({power}(uint)({index}) < (uint)memo.Length)"))
		{
			file.Line($"var word = memo[{index}];");
			file.Line();
			file.Line($"if ((word & {MemoBit(slot)}) != 0)");
			MemoAnswered(file, rule);
			file.Line();

			if (_looked.TryGetValue(rule, out var look))
			{
				LookedAsked(file, rule, slot, look);
				file.Line();
			}

			file.Line($"var keptAt = {cell} * keptRun + (pos - memoAt) * 2;");
			file.Line();

			// A success read inside a look recorded nothing it refused on the way, and its end is kept
			// complemented: it answers inside a look, and a reading outside one reads the rule again.
			// Where the reading could not tell its own marks from those it found (KeptLeft), the cell
			// holds what it found, complemented, and answers only where the marks stand at least as far.
			var recorded = looked
				? " && (kept[keptAt] >= 0 || failure.Looking > 0)" +
				  (marks is { } run
					? $" && (kept[{run} * keptRun + (pos - memoAt) * 2] >= 0 || failure.OutOfInput >= ~kept[{run} * keptRun + (pos - memoAt) * 2])" +
					  $" && (kept[{run} * keptRun + (pos - memoAt) * 2 + 1] >= 0 || failure.Looked >= ~kept[{run} * keptRun + (pos - memoAt) * 2 + 1])"
					: "")
				: "";

			using (file.Block($"if (({(sameWord ? "word" : $"memo[{MemoIndex(KeptSlot(cell))}]")} & {MemoBit(KeptSlot(cell))}) != 0{built}{recorded})"))
			{
				if (CountsRules)
				{
					file.Line("#if DOTGRAM_COUNTS");
					file.Line($"{EnteredOf(rule)}++;");
					file.Line("#endif");
					file.Line();
				}

				if (register is not null)
					file.Line($"{(unbuilt ? "if (unbuilt == 0) " : "")}{register} = kept[keptAt + 1] >= 0 ? ({_results.ValueOf(rule)})ways.KeptValues[kept[keptAt + 1]]! : default!;");

				// What the reading left marked, left again: a look refused around this one is starved by it.
				if (marks is not null)
					MarksLeft(file, rule);

				file.Line(looked ? "return kept[keptAt] >= 0 ? kept[keptAt] : ~kept[keptAt];" : "return kept[keptAt];");
			}
		}

		file.Line();
	}

	/// <summary>
	/// The marks as a reading of a look's cell found them, so that the store can tell what the reading itself
	/// left (KeptLeft). Inside a look the reading begins from none, and what it leaves is its own; the marks it
	/// found are put back under it where it ends, either way. Outside one it reads on the marks it found: what it
	/// records of its refusals depends on them.
	/// </summary>
	/// <remarks>
	/// <para>
	/// After the stack probe, not with the memo asked above it: a reading carried onto a stack of its own leaves
	/// through the probe's <c>return</c>, which passes neither <c>Kept:</c> nor <c>Failed:</c>, and enters the rule
	/// again there, where it finds the marks as they stand and puts them back itself.
	/// </para>
	/// <para>
	/// A rule kept for a look's pair, where its body succeeds somewhere; and a rule remembered while looking, where
	/// marks are kept, whose failure inside a look is written down with what it left as well (MemoBody).
	/// </para>
	/// </remarks>
	internal void KeptBegun(Writer file, RuleSymbol rule, string body)
	{
		if (!MarksTaken(rule, body))
			return;

		file.Line("var keptOut    = failure.OutOfInput;");
		file.Line("var keptLooked = failure.Looked;");
		file.Line();

		using (file.Block("if (failure.Looking > 0)"))
		{
			file.Line("failure.OutOfInput = 0;");
			file.Line("failure.Looked     = 0;");
		}

		file.Line();
	}

	/// <summary>The one place a remembered rule's body succeeds through: the success written down, then returned.</summary>
	/// <remarks>
	/// <para>
	/// At the strength the rule was entered at, as at the top of the method (MemoBody says why). A rule no look can
	/// read is written down for a choice alone: not inside a look, and only a reading of four tokens or more, while
	/// an earlier alternative of a choice that keeps it is being read.
	/// </para>
	/// <para>
	/// A rule kept for a look's pair, and a rule remembered while looking, is written down inside a look too, its
	/// end complemented: a reading that recorded nothing it refused on the way, which answers only inside a look; a
	/// look's pair stores a short success as well, since the rule a look and its pair both read can end short of a
	/// nested level it tried and gave up, which a second reading would try again. And beside it what the reading
	/// left marked, which an answer leaves again: a look refused is starved where its body ran out or was refused at
	/// the end of the input (EmitLookahead), and an answer reads nothing. Inside a look the reading began from none
	/// (KeptBegun), so the marks it leaves are its own, kept as they are, and the marks it found are put back under
	/// them. Outside a look it read on the marks it found (MarksFound). Outside a look the marks only move forward,
	/// so every later reading finds them that far.
	/// </para>
	/// </remarks>
	/// <param name="cell">The rule's cell, or null where it has none and only what it left marked is settled.</param>
	void KeptLeft(Writer file, RuleSymbol rule, int? cell)
	{
		var register = CellsHoldValues ? KeptRegister(rule) : null;
		var climbs   = _graph.Climbing.ContainsKey(rule);
		var chosen   = _kept.ContainsKey(rule);
		var marks    = MarksOf(rule);

		// A cell that holds no value is written as one read unbuilt, whatever was built.
		var value =
			!CellsHoldValues ? "null, false" :
			register is null ? "null, true" :
			ReadUnbuilt(rule) ? $"(object?){register}, unbuilt == 0" : $"(object?){register}, true";

		file.Line("Kept:");

		if (!_looked.ContainsKey(rule))
		{
			var when   = new List<string>();
			var at     = cell!.Value;
			var looked = _lookCells.Contains(at);

			if (climbs)
				when.Add("power == 0");

			if (_looks && !looked)
				when.Add("failure.Looking == 0");

			if (KeepsPending)
				when.Add($"{PendingOf(at)} > 0");

			if (!looked)
				when.Add($"p - pos >= {KeptSpan}");

			var store = $"Kept(pos, {KeptSlot(at) / 64}, {MemoBit(KeptSlot(at))}, {at}, {(looked ? "failure.Looking == 0 ? p : ~p" : "p")}, {value});";

			if (looked)
			{
				using (file.Block(when.Count > 0 ? $"if ({string.Join(" && ", when)})" : ""))
				{
					file.Line(store);
					file.Line(
						$"KeptMarks(pos, {marks}, failure.Looking > 0 || failure.OutOfInput > keptOut ? failure.OutOfInput : keptOut > pos ? ~keptOut : 0, " +
						$"failure.Looking > 0 || failure.Looked > keptLooked ? {RawPast("(failure.Looked - 1)")} ? failure.Looked : 0 : keptLooked != 0 && {RawPast("(keptLooked - 1)")} ? ~keptLooked : 0);");
				}

				file.Line();
				KeptFound(file);
			}
			else
			{
				file.Line(when.Count > 0 ? $"if ({string.Join(" && ", when)}) {store}" : store);
			}

			file.Line("return p;");
			file.Line();

			_keeps = true;

			return;
		}

		// Inside a look, a success read there, with the marks it left, which are its own.
		if (cell is { } inside)
		{
			using (file.Block("if (failure.Looking > 0)"))
				Stored(file, climbs ? ["power == 0"] : [], inside, "~p", MarksOwn());
		}

		// Outside a look, what a choice keeps: a look's own cell answers no reading outside one. Every success
		// is stored here, without the shortest reading worth remembering that a rule without a look's cell
		// keeps to (KeptSpan): a short success answers as reading it again would, so this is sound, and
		// costs only the stores the threshold would have saved.
		if (cell is { } outside && chosen)
		{
			var when = new List<string>();

			if (climbs)
				when.Add("power == 0");

			if (KeepsPending)
				when.Add($"{PendingOf(outside)} > 0");

			using (file.Block(when.Count > 0 ? $"else if ({All(when)})" : "else"))
				Stored(file, [], outside, "p", MarksFound());
		}

		if (marks is not null)
		{
			if (cell is not null)
				file.Line();

			KeptFound(file);
		}

		file.Line("return p;");
		file.Line();

		void Stored(Writer code, List<string> when, int at, string end, string left)
		{
			using (when.Count > 0 ? code.Block($"if ({All(when)})") : null)
			{
				code.Line($"Kept(pos, {KeptSlot(at) / 64}, {MemoBit(KeptSlot(at))}, {at}, {end}, {value});");

				if (marks is not null)
					code.Line($"KeptMarks(pos, {marks}, {left});");
			}

			_keeps      = true;
			_keepsMarks |= marks is not null;
		}
	}

	/// <summary>The marks a reading of a look's cell found, put back under what it left: inside a look it began from none (KeptAsked).</summary>
	static void KeptFound(Writer file)
	{
		file.Line("if (keptOut > failure.OutOfInput)");
		file.Then("failure.OutOfInput = keptOut;");
		file.Line("if (keptLooked > failure.Looked)");
		file.Then("failure.Looked = keptLooked;");
		file.Line();
	}

	/// <summary>Where a remembered rule's success is written down.</summary>
	void KeptMethod(Writer header)
	{
		header.Line();
		header.Line("/// <summary>Remembers that a rule entered at <paramref name=\"pos\"/> succeeded there, where it ended and what it left (Machine.Memo.cs).</summary>");
		header.Line("/// <param name=\"built\">Whether the reading built: read unbuilt, the rule left no value, and the cell says so (-2) for a reading that builds to read it again.</param>");

		using (header.Block("void Kept(int pos, int word, ulong bit, int cell, int end, object? value, bool built)"))
		{
			header.Line($"var at = (pos - memoAt) * {MemoWords} + word;");
			header.Line();

			using (header.Block("if ((uint)at < (uint)memo.Length)"))
			{
				header.Line("memo[at] |= bit;");
				header.Line();
				header.Line("if (at >= ways.MemoUsed)");
				header.Then("ways.MemoUsed = at + 1;");
				header.Line();
				header.Line("var keptAt = cell * keptRun + (pos - memoAt) * 2;");
				header.Line();
				header.Line("kept[keptAt]     = end;");
				header.Line("kept[keptAt + 1] = !built ? -2 : value == null ? -1 : ways.Keep(value);");
			}
		}

		if (!_keepsMarks && _lookMarks.Count == 0)
			return;

		var reading = MemoisesWhileLooking ? "a reading a look can read" : "a reading kept for a look's pair";

		header.Line();
		header.Line($"/// <summary>What {reading} left marked, beside its cell: how far the input ran out, and how far a refusal at the end got, or 0 (Machine.Memo.cs).</summary>");

		using (header.Block("void KeptMarks(int pos, int marks, int outOfInput, int looked)"))
		{
			header.Line("var at = (pos - memoAt) * 2;");
			header.Line();

			using (header.Block("if ((uint)at < (uint)keptRun)"))
			{
				header.Line("kept[marks * keptRun + at]     = outOfInput;");
				header.Line("kept[marks * keptRun + at + 1] = looked;");
			}
		}
	}
}
