using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;

namespace DotGram.Grammar.Emit;

/// <summary>
/// A rule that recognizes and remembers nothing, compiled as a plain method with no
/// arena at all.
/// </summary>
/// <remarks>
/// <para>
/// The rule must wear atomic braces and keep no records, and its body must pass
/// <see cref="Scannable"/>. The braces are the licence: an atomic group commits its
/// first reading, so a compilation that finds the first reading and nothing else — each
/// choice committing the first alternative that matches, each repetition greedy — is not
/// an approximation of §11 inside them, it is §11 inside them. Backtracking state that
/// the automaton would keep in the arena lives in locals, restored on the spot.
/// </para>
/// <para>
/// What this buys is the seam. Trivia is such a rule in every grammar that takes §4.5's
/// advice, it is applied at every seam, and through the automaton each application cost
/// an atomic entry, a repeat entry, their unwinding and a commit walk. Through a scanner
/// it costs what a hand-written <c>SkipWhitespaceAndComments</c> costs: one call.
/// </para>
/// </remarks>
sealed partial class Machine
{
	/// <summary>The scanner a call to <paramref name="rule"/> may become, if any.</summary>
	string? ScannerOf(RuleSymbol rule)
	{
		if (BufferedInput)
			return null;

		// A settled copy is read as the rule it was made from is read, minus the ways back. That
		// rule gave characters back, so it was no scanner, and a refusal inside it names what failed
		// there; read in one scan, the copy's refusal would name the rule instead, and the same input
		// would be refused in other words where a call happened to settle.
		if (_graph.Settled.ContainsKey(rule))
			return null;

		if (_scanners.TryGetValue(rule, out var known))
			return known;

		// Not a rule that reaches another that says its own refusal (§4's `on fail`): read in one
		// scan, that rule's refusal is the scanned rule's, named by it, where §7.5 says the sentence
		// of the rule that was entered and read nothing.
		var name =
			_graph.Bodies.TryGetValue(rule, out var body) && ScanFits(body) && !ReachesSaying(rule) && Scans(rule, body)
				// Tagged like every other name this machine emits: a grammar with two
				// publications has two machines in one class, and both may reach the same
				// scanner — `trivia` does, in every spaced grammar with more than one
				// thing published — which without this is one method defined twice.
				? Tag.Of("Scan", CSharpEmitter.IdentifierOf(rule))
				: null;

		_scanners[rule] = name;

		return name;
	}

	readonly Dictionary<RuleSymbol, string?> _scanners = [];

	/// <summary>
	/// The rules a call to whose scanner was written, the only scanners written out (<see cref="RenderScanners"/>):
	/// that a rule can be scanned is asked of more calls than are compiled as scans — the analysis of what a lowered
	/// method may hold asks it of every call — and a scanner nothing calls is a member nothing uses.
	/// </summary>
	readonly HashSet<RuleSymbol> _scanned = [];

	/// <summary>
	/// The most nodes a scanner is written from, counting the body of every rule it calls at
	/// every call, since a scanner writes each callee out in place; and how deep they may nest.
	/// </summary>
	/// <remarks>
	/// <para>
	/// What these bound is a chain: <c>A1 = 'x' &amp; A0</c>, <c>A2 = 'x' &amp; A1</c>, … — each
	/// rule's scanner is the whole chain below it written out again, so the generated file grew
	/// with the square of the chain, and the walks that judge and write a scanner, which follow
	/// its calls, went as deep as the chain, a frame of kilobytes a level. A rule past either is
	/// read by the machine, where a call stays a call.
	/// </para>
	/// <para>
	/// Far above any scanner the grammars and tests of this repository ask for, the largest of
	/// which is 188 nodes and 61 deep, so nothing they generate moves.
	/// </para>
	/// </remarks>
	const int ScanBudget = 512;

	/// <inheritdoc cref="ScanBudget"/>
	const int ScanNested = 96;

	/// <summary>Whether a scanner of <paramref name="body"/> stays within <see cref="ScanBudget"/> and <see cref="ScanNested"/>.</summary>
	bool ScanFits(Node body)
	{
		var pending = new Stack<(Node Node, int Depth)>();
		var count   = 0;

		pending.Push((body, 1));

		while (pending.Count > 0)
		{
			var (node, depth) = pending.Pop();

			if (++count > ScanBudget || depth > ScanNested)
				return false;

			// Read with a counter, not written out (NestedPair); and a rule that reaches itself is
			// no scanner anyway, which the budget says as soon as it has run round enough times.
			if (node is Node.Call(var called, _) && !NestedPair.Is(called) && _graph.Bodies.TryGetValue(called, out var calledBody))
				pending.Push((calledBody, depth + 1));

			foreach (var child in node.Children)
				pending.Push((child, depth + 1));
		}

		return true;
	}

	bool? _anySays;

	/// <summary>Whether a rule calls, at any depth and in a synchronization too, another rule that says its own refusal.</summary>
	bool ReachesSaying(RuleSymbol rule)
	{
		// Asked of every rule a scanner might read: nothing to find, and no reachability worked out,
		// in a grammar where no rule says its own refusal — which is nearly every one.
		if (!(_anySays ??= _graph.Rules.Any(one => SaysOf(one) is not null)))
			return false;

		foreach (var reached in _graph.Reaches(rule))
			if (!reached.Equals(rule) && SaysOf(reached) is not null)
				return true;

		return false;
	}

	sealed record ScalarScan(string Name, Node.Element Head, Node.Element Tail);

	/// <summary>Every text <c>Falls</c> read, with its answer, where a test asks to see them (this thread only).</summary>
	// Only a test assigns it, through InternalsVisibleTo; an assembly that compiles these sources
	// without that friend (the Guard projects) sees no write, and CS0649 is an error there.
#pragma warning disable CS0649
	[ThreadStatic]
	internal static List<(string Text, bool Falls)>? FallsRead;
#pragma warning restore CS0649

	readonly Dictionary<RuleSymbol, ScalarScan?> _scalarScans = [];

	// A single full-span capture can keep the ordinary deferred-value protocol while
	// recognizing its character run in a method. Failure takes the original path, so
	// diagnostics and recovery still see precisely the terminals that refused.
	ScalarScan? ScalarScanner(RuleSymbol rule)
	{
		if (!Caches || _valuesInLocals || OverKinds)
			return null;

		if (_scalarScans.TryGetValue(rule, out var known))
			return known;

		_scalarScans[rule] = null;

		// Nor a run a repetition marked `recover` reads, which the run would read as a plain one
		// (the same question Scans asks).
		if (!SitedValued(rule) ||
			_graph.Bodies[rule] is not Node.Construct { Body: Node.Capture capture } ||
			HoldsRecovery(capture))
			return null;

		var body = capture.Body;
		var atomic = body is Node.Atomic;

		if (body is Node.Atomic kept)
			body = kept.Body;

		Node.Element head;
		Node.Element tail;

		if (body is Node.Repeat { Body: Node.Element element, Min: 1, Max: null })
		{
			head = tail = element;
		}
		else if (body is Node.Sequence { Nodes.Count: 2 } sequence &&
			sequence.Nodes[0] is Node.Element first &&
			sequence.Nodes[1] is Node.Repeat { Body: Node.Element rest, Min: 0, Max: null })
		{
			head = first;
			tail = rest;
		}
		else
			return null;

		// Start with concrete character ranges. In particular, no user predicate may
		// run twice when the first character sends us back to the ordinary recognizer.
		if (head is not { Ranges.Count: > 0, Categories.Count: 0, References.Count: 0 } ||
			tail is not { Ranges.Count: > 0, Categories.Count: 0, References.Count: 0 })
			return null;

		var following = Follows(rule);
		if (!atomic && !Scannable(body, following.Plain.Or(following.AfterSeam)))
			return null;

		var plan = new ScalarScan(Tag.Of("Read", CSharpEmitter.IdentifierOf(rule)), head, tail);
		_scalarScans[rule] = plan;
		return plan;
	}

	void RenderScalarScanners(Writer file)
	{
		foreach (var plan in _scalarScans.Values)
		{
			if (plan is null)
				continue;

			using (file.Block($"static int {plan.Name}({InputType} text, int p{ScannerParameters})"))
			{
				file.Line($"if ({Short(1)}) return -1;");
				file.Line($"var c = {ReadAt("p")};");
				file.Line($"if (!({CSharpEmitter.Test(plan.Head, Tabulate)})) return -1;");
				file.Line("p++;");
				using (file.Block("while (true)"))
				{
					file.Line($"if ({Short(1)}) break;");
					file.Line($"c = {ReadAt("p")};");
					file.Line($"if (!({CSharpEmitter.Test(plan.Tail, Tabulate)})) break;");
					file.Line("p++;");
				}
				file.Line("return p;");
			}
			file.Line();
		}
	}

	/// <summary>
	/// Whether a rule may be read by committing, and so compiled with nothing written down.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Braces are the author saying so: an atomic group commits its first reading by
	/// definition, so nothing after it can force this search back, and <see cref="Scannable"/>
	/// is asked with nothing following.
	/// </para>
	/// <para>
	/// Without braces the compiler proves the same sentence. What may follow the rule is
	/// <see cref="FollowSets"/>, and <see cref="Scannable"/> already knows what to do with it
	/// — a greedy repetition is safe exactly where what comes after cannot begin where a turn
	/// begins. The set is the union over every call site, so a rule reached from two places
	/// is judged against both, and one place needing the input back keeps it out. `Rfc3986`
	/// has no braces anywhere and forty-four rules that qualify.
	/// </para>
	/// <para>
	/// Two things the proof cannot see, both found by a test rather than by reasoning.
	/// <b>The seam</b>: §4.5 weaves it between operands, and a publication weaves it again
	/// around what it publishes — and that last is not a call site the graph records, so the
	/// follow set has never heard of the one place where giving the spaces back is the whole
	/// parse. <b>Kinds</b>: a split grammar cuts its values out of the extents of the tokens
	/// it ran over, and a scanner swallows tokens without recording any.
	/// </para>
	/// </remarks>
	bool Scans(RuleSymbol rule, Node body)
	{
		// Not a rule lifted out of a marked repetition (§8.2): its body is a repetition marked
		// `recover`, which a scanner, committing to what it reads and recording nothing, would read
		// as a plain one.
		if (_graph.Lifted.ContainsKey(rule))
			return false;

		// Nor a rule that holds a repetition marked `recover` or reaches one through a call, for the
		// same reason, wherever it is called from: a rule plans its own recovery (§8.2), so one
		// reached from a lookahead or a synchronization recovers as written, as it does where it is
		// called directly. Asked here, where a rule becomes a scanner, and not of each shape
		// `Scannable` admits: a shortcut there — the guarded repetition read as one search for its
		// stop — never asked the repetition itself.
		if (HoldsRecovery(body))
			return false;

		// Read as the group it is, so that the choices inside know they stand in braces.
		if (body is Node.Atomic(var kept))
			return !KeepsRecords(kept) && Scannable(body, FirstSets.First.None);

		if (KeepsRecords(body))
			return false;

		// Not over kinds. What a scanner is worth is swallowing a run of input in one call
		// with nothing written down, and over kinds a step is a whole token — there are no
		// runs to swallow, so all that is left is the call. Measured, it made `SqlStandard92`
		// take twice as long.
		if (OverKinds)
			return false;

		// Not a rule whose body names itself better than the rule does. A scanner is one
		// call, so the only thing its refusal can name is the rule — `Expected B.` where the
		// same grammar compiled in place says `Expected "abqy".`, which is what a reader
		// wanted. That is a loss for a literal and a gain for everything else: `Expected
		// RegName.` beats a hundred character ranges, and a class or a repetition has no
		// name of its own to lose.
		if (Spells(body))
			return false;

		foreach (var seam in _graph.Trivia.Values)
			if (seam is Node.Call(var woven, _) && woven == rule)
				return false;

		_follows ??= FollowSets.Of(_graph);

		// Both readings of what follows, with a seam woven in and without: a rule whose
		// callers disagree about the seam is judged against the wider of the two. Asked of the
		// view (Continuation.Taught): a scanner keeps only the first reading, and that loses
		// nothing only where what follows cannot fail and ask for another — a question the
		// stop after a yielded element or a positional reading answers.
		return _follows.TryGetValue(rule, out var following) &&
			Scannable(body, following.Taught);
	}

	/// <summary>
	/// <see cref="Scannable(Node, FirstSets.First, HashSet{RuleSymbol})"/> against both readings
	/// of a continuation, with a seam woven in and without.
	/// </summary>
	bool Scannable(Node body, FollowSets.Continuation following)
	{
		return Scannable(body, following.Plain.Or(following.AfterSeam));
	}

	IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation>? _follows;

	/// <summary>Whether what a body would have said about itself beats naming the rule.</summary>
	/// <remarks>
	/// Literals, and choices of them. Those are the shapes whose expectation is worth
	/// reading — a run of text somebody can look for — and the shapes a scanner would
	/// flatten into its own name.
	/// </remarks>
	static bool Spells(Node node)
	{
		return node switch
		{
			Node.Literal(var text) => text.Length > 0,
			Node.Choice(var alternatives) => alternatives.All(Spells),
			Node.Atomic(var kept) => Spells(kept),
			Node.Marked(var kept, _) => Spells(kept),
			_ => false,
		};
	}

	/// <summary>Whether a node matches at every position — whether it cannot refuse.</summary>
	/// <remarks>
	/// <para>
	/// Not "can it match the empty string", which is what <c>FirstSets.Nullable</c> answers
	/// and what the scanner's caller used to ask. A lookahead matches the empty string when
	/// it succeeds and refuses when it does not: nullable and fallible at once. Reading such
	/// a scanner's answer as a position without asking whether it is one puts <c>-1</c> in
	/// <c>p</c>, and what happens next is whatever the rest of the rule does with a negative
	/// position — in the grammar that found this, the right answer by accident, and in the
	/// one before it the wrong one.
	/// </para>
	/// <para>
	/// Conservative in the safe direction: a false answer costs a comparison the parse did
	/// not need, and a true one has to be true.
	/// </para>
	/// </remarks>
	bool Infallible(Node node)
	{
		return Infallible(node, []);
	}

	bool Infallible(Node node, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Infallible(node, seen));

		return node switch
		{
			Node.Empty => true,
			Node.Literal(var text) => text.Length == 0,
			Node.Repeat(_, var min, _) => min == 0,
			Node.Sequence(var parts) => parts.All(part => Infallible(part, seen)),
			Node.Choice(var alternatives) => alternatives.Any(one => Infallible(one, seen)),
			Node.Atomic(var kept) => Infallible(kept, seen),
			Node.Marked(var kept, _) => Infallible(kept, seen),
			Node.Capture(_, var held) => Infallible(held, seen),
			Node.Construct(var built, _) => Infallible(built, seen),
			Node.Call(var called, _) => seen.Add(called) &&
				_graph.Bodies.TryGetValue(called, out var body) &&
				Infallible(body, seen),
			_ => false,
		};
	}

	/// <summary>
	/// Whether the engine reads a call of the rule as one scan, which the reader's wording follows: the trivia and
	/// what it calls, and outside them a rule whose scan's refusal says all there is to say (ScanSaysAll). A method
	/// lowered into one may scan more; the engine's own states read any other rule in place or call it.
	/// </summary>
	internal bool EngineScans(RuleSymbol rule)
	{
		return ScannerOf(rule) is not null && (SeamReached.Contains(rule) || ScanSaysAll(rule));
	}

	/// <summary>
	/// Whether a call of the rule is scanned first and read in place only where the scan refused or read past where
	/// it matched: a rule with a scanner the engine does not read as one scan (<see cref="EngineScans"/>).
	/// </summary>
	/// <remarks>
	/// What such a rule recorded where it ended, having matched, is what it would have taken next, and the reading
	/// after it says what is wanted there (docs/syntax.md §7.5): the scan that matched records nothing, as it always
	/// did. Where it refused, or matched short of where it read to (<see cref="ScannerReports"/>), the reading in
	/// place says what it wanted further in. The reader scans first too (<see cref="ScanFirst"/>), and where it reads
	/// in place gives back what a call that matched recorded no further than where it ended (Refuse_DotGram_Gave),
	/// which is the same but where the call moved the furthest refusal on: the reader keeps three numbers and not the
	/// sets, and leaves nothing named where it stood.
	/// </remarks>
	internal bool ScansFirst(RuleSymbol rule)
	{
		return ScannerOf(rule) is not null && !SeamReached.Contains(rule) && !ScanSaysAll(rule);
	}

	/// <summary>
	/// The scan a reader makes of a call of <paramref name="rule"/> before the rule's own method is asked, as the call of
	/// the scanner the reader writes; null where the call is read by the method alone.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A rule with a scanner keeps no records and has one reading wherever it is called (<see cref="Scans"/>), so the
	/// scan ends where the method would end, and refuses where it would refuse. The two differ only in what they write
	/// down, and the reader asks the scan where nothing the method would have written is wanted:
	/// </para>
	/// <para>
	/// In the quiet reading, of every such rule. That reading writes down one thing, how far it got, which the reading
	/// that records after it takes as the place below which it tries no turn behind a shut door
	/// (<c>Failure.Doors</c>). A scan writes nothing, matched or refused, and the method that matched or refused there
	/// leaves that place where it was or further on, never nearer: so the reading that records begins its doors no
	/// later than it did, and says what it said. Nor does that reading ask the method where the scan refused: the
	/// method would refuse too, having read the text again, and a lexeme tried in order that refuses after reading (a
	/// float before an integer) would cost every accepted input that text twice.
	/// </para>
	/// <para>
	/// In the reading that records, of a rule the engine scans first (<see cref="ScansFirst"/>), where the scan matched
	/// and read no further than where it ended: the reader gives back whatever a call of such a rule recorded there
	/// (Refuse_DotGram_Gave), so the method's records are not wanted either, and the engine does the same.
	/// </para>
	/// <para>
	/// In the reading that records, where the scan refused, or matched short of where it read to, the method is asked
	/// as it always was, and writes what it always wrote.
	/// </para>
	/// <para>
	/// Not in a trace build, whose sink is told every rule entered, nor in a counted one, which
	/// counts every entry of a rule; not over kinds, where no rule is scanned; not where a window feeds the reading,
	/// which asks every scanner whether the input ran out; not a rule the trivia reaches, which is read under the
	/// trivia's own rule of what is recorded; not a rule that is a token or a few (<see cref="Trivial"/>), whose method
	/// is written where it is called, so that a scan of it would be a call where there was none, nor one that reads no
	/// character at all, a look (<c>eof</c>) or nothing (<c>none</c>), which costs a call either way; and not a rule
	/// that holds what a scanner must not meet (<see cref="HoldsWhatNeverReads"/>); nor a rule that is a run of one
	/// class from none up (<c>Value = any*</c>), whose method is the scanner's loop already and cannot refuse.
	/// </para>
	/// <para>
	/// And not for a target without jumps (<see cref="TargetCapabilities.UnstructuredJumps"/>): a scanner is written
	/// as labels and jumps between them, which such a target cannot write, so its reader asks the rule's method, as
	/// every reader did before it scanned first.
	/// </para>
	/// </remarks>
	/// <param name="reached">
	/// The variable that takes how far the scan read, where its scanner says (<see cref="ScannerReports"/>); null
	/// where nobody asks.
	/// </param>
	internal string? ScanFirst(RuleSymbol rule, string? reached)
	{
		if (Tracing is not null || CountsRules || BufferedInput || OverKinds || _settings.Starves ||
			!_graph.Language.Can.UnstructuredJumps)
			return null;

		if (SeamReached.Contains(rule) || Trivial(rule) || !_graph.Bodies.TryGetValue(rule, out var body) || body is Node.Lookahead or Node.Empty ||
			ScannerOf(rule) is not { } scanner || ScannerRunsOut(rule) || HoldsWhatNeverReads(rule))
			return null;

		// A run of one class from none up, the class written in place or a call of a rule that is one (`any`).
		if (body is Node.Repeat(var turn, 0, null) &&
			(turn is Node.Element ||
				turn is Node.Call(var one, { Count: 0 }) && _graph.Bodies.TryGetValue(one, out var single) && single is Node.Element))
			return null;

		_scanned.Add(rule);
		_scannedFirst.Add(rule);

		// The mark of a literal the input ended inside is not wanted: the quiet reading hands none on, and in the
		// reading that records the method's would have been given back.
		return
			$"{scanner}(text, p{(ScannerTakesFailure(rule) ? ", ref failure" : "")}{(ScannerMarks(rule) ? ", false" : "")}" +
			$"{(ScannerReports(rule) ? reached is null ? ", out _" : $", out var {reached}" : "")})";
	}

	/// <summary>
	/// Whether a rule holds, or reaches through its calls, what a scan made before the rule's own method must not meet:
	/// something that reads at no character at all, or a predicate of the host.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>Never = ?!any &amp; any</c> reads at no character, which RFC 5322's strict parsers put in place of the obsolete
	/// forms. A scanner writes such a part out as it stands, with statements after it that nothing reaches, which the
	/// compiler says of the consumer's build (CS0162).
	/// </para>
	/// <para>
	/// A class that names a predicate of the host, <c>[@IsLetter]</c>, asks the host about a character. A scan that
	/// refused is followed by the method, which asks again of the same characters: the answers are the same, but the
	/// host would be asked more often than it was, which a host that counts its calls would see.
	/// </para>
	/// </remarks>
	bool HoldsWhatNeverReads(RuleSymbol rule)
	{
		if (_holdsNever.TryGetValue(rule, out var known))
			return known;

		var holds = false;

		foreach (var reached in _graph.Reaches(rule).Append(rule))
		{
			if (HoldsItself(reached))
			{
				holds = true;
				break;
			}
		}

		_holdsNever[rule] = holds;

		return holds;

		// Asked of each body once: a rule is reached from many, and the answer is the body's own.
		bool HoldsItself(RuleSymbol one)
		{
			if (_holdsNeverItself.TryGetValue(one, out var said))
				return said;

			var found = false;

			if (_graph.Bodies.TryGetValue(one, out var body))
			{
				foreach (var node in NodeWalk.Descendants(body))
				{
					if (node is Node.Element { References.Count: > 0 } ||
						node is Node.Sequence or Node.Call && !FirstSets.Nullable(node, _graph) && FirstSets.Of(node, _graph).Nothing)
					{
						found = true;
						break;
					}
				}
			}

			_holdsNeverItself[one] = found;

			return found;
		}
	}

	readonly Dictionary<RuleSymbol, bool> _holdsNever       = [];
	readonly Dictionary<RuleSymbol, bool> _holdsNeverItself = [];

	/// <summary>The rules a reader scans before it asks their methods (<see cref="ScanFirst"/>).</summary>
	readonly HashSet<RuleSymbol> _scannedFirst = [];

	/// <summary>The scanners the readers of this machine call (<see cref="ScanFirst"/>), rendered as methods.</summary>
	public string RenderReaderScanners()
	{
		return _scannedFirst.Count == 0 ? "" : RenderScanners(_scannedFirst);
	}

	/// <summary>
	/// The scanner one rule becomes, asked for rather than found by compiling.
	/// </summary>
	/// <remarks>
	/// A machine registers a scanner when it compiles a call to one. A lexical machine has
	/// no calls to compile and still needs the seam — the tokenizer skips trivia between
	/// terminals — so it asks for the one rule it wants and renders that.
	/// </remarks>
	public string? Scanner(RuleSymbol rule)
	{
		var name = ScannerOf(rule);

		if (name is not null)
			_scanned.Add(rule);

		return name;
	}

	/// <summary>
	/// Whether this machine's scanners say where a pair they count was left open by the end of the
	/// text: set on the seam of a grammar cut into a lexer, whose tokenizer refuses there.
	/// </summary>
	/// <remarks>
	/// The counter of <c>Std.Nested</c> reads to the end of the text before it knows a pair is
	/// unclosed. Where the trivia stopped short of such a pair, the tokenizer would otherwise read
	/// on and ask the trivia again inside it, each asking reading to the end again: the square of
	/// the text's length on a text of unclosed openings. A scanner that records it takes
	/// <c>ref int ranOut</c>, raised to where the pair opened.
	/// </remarks>
	internal bool RecordsRunOut { get; init; }

	/// <summary>Whether the scanner of <paramref name="rule"/> takes <c>ranOut</c>: it reads a counted pair.</summary>
	internal bool ScannerRunsOut(RuleSymbol rule)
	{
		if (!RecordsRunOut)
			return false;

		if (_scannerRunsOut.TryGetValue(rule, out var known))
			return known;

		var runsOut = new ScanWriter(_graph, static _ => null, static _ => "true", Tag, _settings.Starves, StopCharacters, recordsRunOut: true, marksRunOut: MarksRunOut)
			.Render(ScanBody(rule))
			.Contains("ranOut", StringComparison.Ordinal);

		_scannerRunsOut[rule] = runsOut;

		return runsOut;
	}

	readonly Dictionary<RuleSymbol, bool> _scannerRunsOut = [];

	/// <summary>
	/// Whether the scanner of <paramref name="rule"/> can match short of where it read to: it gives
	/// input back to itself, so the furthest it reached is worth handing back on a match too.
	/// </summary>
	/// <remarks>
	/// Asked of the scanner's own text, written once with nothing declared — the class tables and
	/// sets a real rendering declares are asked for later, where it is rendered, in the order they
	/// always were.
	/// </remarks>
	internal bool ScannerReports(RuleSymbol rule)
	{
		if (_scannerReports.TryGetValue(rule, out var known))
			return known;

		// A scanner reports where a turn that ends a repetition, or an optional it skipped, began to
		// agree with a literal and stopped — `("ab")?` on `a`, a comment's `--` or `/*` the input
		// ends inside, or does not go on with — which the readers record as they try the turn (§7.5),
		// and a scan that matched short of it would otherwise lose: a literal the input ends inside
		// is refused at the end, as input that ran out, and that reach is the parse's. Its records
		// are kept only where they are read (ScanWriter.Exits), so it is asked written as it would be
		// read, and a scanner whose turns hold no such literal reports nothing and is written as it
		// was. Not the seam a lexer skips with, which says where the text ran out on its own
		// (RecordsRunOut) and records no refusal; asked by its tag, since this is asked while the
		// machine is being built.
		var body    = ScanBody(rule);
		// A scan of the seam a look may refuse reports too: a reach of -1 says the refusal was the
		// look's, which the caller records nothing for (Refuse_q).
		var reports = SeamReached.Contains(rule)
			? Tag != MachineTag.Seam && new ScanWriter(_graph, static _ => null, static _ => "true", Tag, _settings.Starves, StopCharacters, marksRunOut: MarksRunOut) { Seam = true }
				.Render(body, reports: true) is var seamed && (seamed.Contains("> furthest", StringComparison.Ordinal) || seamed.Contains("goto Refuse_q;", StringComparison.Ordinal))
			: new ScanWriter(_graph, static _ => null, static _ => "true", Tag, _settings.Starves, StopCharacters, marksRunOut: MarksRunOut)
				.Render(body, reports: true)
				.Contains("> furthest", StringComparison.Ordinal);

		_scannerReports[rule] = reports;

		return reports;
	}

	readonly Dictionary<RuleSymbol, bool> _scannerReports = [];

	/// <summary>What the scanner of <paramref name="rule"/> is written from.</summary>
	/// <remarks>
	/// The body, inside its braces; or, for Std.Nested itself, a call to it, which is read with
	/// the counter rather than with the body the counter stands for.
	/// </remarks>
	Node ScanBody(RuleSymbol rule)
	{
		if (NestedPair.Is(rule))
			return new Node.Call(rule, []);

		return _graph.Bodies[rule] is Node.Atomic(var kept) ? kept : _graph.Bodies[rule];
	}

	/// <summary>Every scanner the compiled states call, rendered as methods.</summary>
	/// <summary>What a scanner takes beyond the input, where it has anything to say.</summary>
	string ScannerParameters =>
		_settings.Starves ? $", ref {CSharpEmitter.FailureType} failure" : "";

	/// <summary>And what a call to one hands over.</summary>
	string ScannerArguments => _settings.Starves ? ", ref failure" : "";

	/// <summary>
	/// Whether the scanner of <paramref name="rule"/> takes the failure: where a window feeds the
	/// machine, as every scanner does, and otherwise only where it marks the input as run out
	/// (<see cref="MarksRunOut"/>) — a scanner that never writes to it is not handed it, which is
	/// most of them.
	/// </summary>
	internal bool ScannerTakesFailure(RuleSymbol rule)
	{
		return _settings.Starves || ScannerMarks(rule);
	}

	/// <summary>
	/// Whether the scanner of <paramref name="rule"/> marks the input as run out inside a literal
	/// (<see cref="MarksRunOut"/>), and so is told whether to: not inside a negative look the arena
	/// keeps, which holds where its body refuses and wants nothing more of the input (§7.5).
	/// </summary>
	internal bool ScannerMarks(RuleSymbol rule)
	{
		if (!MarksRunOut)
			return false;

		if (_scannerMarks.TryGetValue(rule, out var known))
			return known;

		var marks = new ScanWriter(_graph, static _ => null, static _ => "true", Tag, _settings.Starves, StopCharacters, marksRunOut: true)
			.Render(ScanBody(rule))
			.Contains("failure.OutOfInput", StringComparison.Ordinal);

		_scannerMarks[rule] = marks;

		return marks;
	}

	readonly Dictionary<RuleSymbol, bool> _scannerMarks = [];

	/// <summary>The parameters of the scanner of <paramref name="rule"/> beyond the input.</summary>
	string ScannerParametersOf(RuleSymbol rule)
	{
		return
			(ScannerTakesFailure(rule) ? $", ref {CSharpEmitter.FailureType} failure" : "") +
			(ScannerMarks(rule) ? ", bool marks" : "");
	}

	/// <summary>And what a call to it hands over.</summary>
	internal string ScannerArgumentsOf(RuleSymbol rule)
	{
		return (ScannerTakesFailure(rule) ? ", ref failure" : "") + (ScannerMarks(rule) ? $", {Marks}" : "");
	}

	/// <summary>
	/// Whether some scanner of this machine can mark the input as run out: a literal of more than one
	/// character is read in one, which the input may end inside. The mark is a positive look's to keep
	/// (§7.5): a rule read as a scan inside one answered NoMatch where the same rule read by methods
	/// answered Starved. Every scanner then takes the failure, as the streaming ones do. Not the seam
	/// a lexer skips with (CSharpEmitter.Seam), which records no refusal and is called without one.
	/// </summary>
	internal bool MarksRunOut
	{
		get
		{
			if (_marksRunOut is { } known)
				return known;

			// Asked of every body rather than of the scanners alone: which rules are scanned is
			// settled as they are met, and asking here would settle more of them while the
			// scanners are being written out. A scanner given the failure it never writes to
			// costs a reference at its call and nothing else.
			_marksRunOut = Tag != MachineTag.Seam &&
				_graph.Bodies.Values.Any(static body => NodeWalk.Descendants(body).Any(static one => one is Node.Literal { Text.Length: > 1 }));

			return _marksRunOut.Value;
		}
	}

	bool? _marksRunOut;

	public string RenderScanners()
	{
		return RenderScanners(null);
	}

	/// <param name="only">The rules whose scanners are written, where not every one a call was compiled to is.</param>
	string RenderScanners(HashSet<RuleSymbol>? only)
	{
		Printing();

		var file    = new Writer(0);
		var reaches = false;

		if (only is null)
			RenderScalarScanners(file);

		var cancellation = Ambient.Current.Cancellation;

		foreach (var pair in _scanners)
		{
			cancellation.ThrowIfCancellationRequested();

			if (pair.Value is not { } name || !_scanned.Contains(pair.Key) || only is not null && !only.Contains(pair.Key))
				continue;

			var rule = pair.Key;
			var body = ScanBody(rule);

			var scan  = new ScanWriter(_graph, Tabulate, one => RangesTest(one, Tabulate), Tag, _settings.Starves, StopCharacters, RecordsRunOut, ScannerTakesFailure(rule), ScannerMarks(rule), ScanThrough)
			{
				Seam = SeamReached.Contains(rule) && Tag != MachineTag.Seam,
				LocalsBare = only is not null,
				Counted = CountsRules ? Recognized : null,
			};
			var inner = scan.Render(body, ScannerReports(rule));

			reaches |= scan.Reaches;

			file.Line($"/// <summary><c>{rule.Name}</c>, recognized with nothing written down.</summary>");

			using (file.Block(
				$"static int {name}(global::System.ReadOnlySpan<char> text, int pos{ScannerParametersOf(rule)}" +
				(ScannerRunsOut(rule) ? ", ref int ranOut" : "") +
				(ScannerReports(rule) ? ", out int reachedAt)" : ")")))
			{
				file.Write(inner);
			}

			file.Line();
		}

		if (reaches)
		{
			file.Line("/// <summary>How much of a run matched, asked only when it did not.</summary>");
			file.Line("/// <remarks>");
			file.Line("/// A scanner compares a literal run in one go, which is what it costs when the");
			file.Line("/// run matches. When it does not, a refusal has to say how far it came — so");
			file.Line("/// this walks the run, on the path that was going to refuse anyway.");
			file.Line("/// </remarks>");

			using (file.Block(
				$"static int {Tag.Named("Reach")}(" +
				"global::System.ReadOnlySpan<char> text, int pos, global::System.ReadOnlySpan<char> want)"))
			{
				file.Line("var room = text.Length - pos;");
				file.Line();
				file.Line("if (want.Length < room)");
				file.Then("room = want.Length;");
				file.Line();
				file.Line("var at = 0;");
				file.Line();
				file.Line("while (at < room && text[pos + at] == want[at])");
				file.Then("at++;");
				file.Line();
				file.Line("return pos + at;");
			}

			file.Line();
		}

		return file.ToString();
	}

	/// <summary>How many braces the node <see cref="Scannable(Node, FirstSets.First, HashSet{RuleSymbol})"/> is asking about stands in.</summary>
	int _braced;

	/// <summary>
	/// Whether committing the first reading is the same as finding it by backtracking.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <paramref name="after"/> is what still has to match <em>inside the group</em>
	/// once this node has; <see cref="FirstSets.First.None"/> means nothing does — the
	/// tail, where success is the commit and greed cannot be wrong. Everywhere short of
	/// the tail a construct must have at most one reading, because something after it may
	/// yet fail and this search will not be coming back.
	/// </para>
	/// <para>
	/// So a choice qualifies when its alternatives are mutually exclusive — disjoint
	/// first sets, or leading literals neither of which begins the other — and committing
	/// the first match loses nothing. A repetition qualifies at the tail, where whatever
	/// it greedily takes is final; or when what follows it cannot begin where a turn
	/// begins, which is the settledness proof again; or as the guarded scan
	/// <c>(?!X &amp; …)* &amp; X</c>, judged as a pair in the sequence walk, which stops
	/// exactly at the first <c>X</c> by construction.
	/// </para>
	/// </remarks>
	bool Scannable(Node node, FirstSets.First after, HashSet<RuleSymbol>? seen = null)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Scannable(node, after, seen));

		switch (node)
		{
			case Node.Empty:
			case Node.Literal:
				return true;

			// A reference in an element set is a C# predicate over one character; the
			// test renderer writes the call, and one character keeps the reading unique.
			case Node.Element:
				return true;

			case Node.Sequence(var parts):
			{
				var next = after;

				for (var i = parts.Count - 1; i >= 0; i--)
				{
					if (parts[i] is Node.Repeat scan && GuardOf(scan) is { } guard)
					{
						// Only `*`: the pair is written as a search, which counts no turns, so a bound on
						// them — `{0,2}` — is left to the readings that count them.
						if (scan.Min != 0 || scan.Max is not null ||
							i + 1 >= parts.Count ||
							parts[i + 1] is not Node.Literal(var stop) { IgnoreCase: false } ||
							!string.Equals(stop, guard, StringComparison.Ordinal) ||
							FirstSets.Nullable(scan.Body, _graph) ||
							!Scannable(scan.Body, FirstSets.First.All, seen))
						{
							return false;
						}
					}
					else if (!Scannable(parts[i], next, seen))
						return false;

					next = Before(parts[i], next);
				}

				return true;
			}

			case Node.Choice(var alternatives):
			{
				// An alternative that can read nothing matches at every position, so where it is
				// not the last, what stands after it is never tried however the first sets part:
				// `('b'? | 'a')` reads nothing on `a`, and where what follows then fails, the choice
				// has to be reopened for `'a'`. As the last it is the way out when an earlier one
				// read and what follows refused, and committing to the earlier one loses nothing
				// only where what follows cannot begin where it began — `Word & ('=' & Word)?`
				// before `,` — the settledness argument again. Where nothing follows inside the
				// group, the first reading is the answer either way.
				if (!after.Nothing && alternatives.Count > 1)
				{
					for (var i = 0; i < alternatives.Count; i++)
						if (FirstSets.Nullable(alternatives[i], _graph) &&
							(i < alternatives.Count - 1 ||
							alternatives.Take(i).Any(one => FirstSets.Of(one, _graph).Overlaps(after))))
						{
							return false;
						}
				}

				// Ways that can begin alike are tried in their order, and the first that reads is the
				// reading — where nothing could send the reading back for a later one. Inside braces
				// with nothing of the group still to read after the choice, nothing can: the group
				// commits to its first reading, and that is the first way that reads. The trivia a
				// lexer skips is such a group, and its scanner is the only reading of it there is, so
				// there it is enough: `{ (Std.LineComment("//") | Std.BlockComment("/*", "*/"))* }`
				// begins both ways with `/`. A machine with readers of its own keeps the stricter
				// test, which leaves such a rule to them and their words.
				var ordered = after.Nothing && _braced > 0 && Tag == MachineTag.Seam;

				if (!ordered)
				{
					for (var i = 0; i < alternatives.Count; i++)
						for (var j = i + 1; j < alternatives.Count; j++)
							if (!Exclusive(alternatives[i], alternatives[j]))
								return false;
				}

				foreach (var alternative in alternatives)
					if (!Scannable(alternative, after, seen))
						return false;

				return true;
			}

			// A turn is at the tail only where no turn after it is owed: at the tail a repetition
			// that may stop after its first turn takes what it greedily takes, but one that must
			// turn again has its next turn still to match. `{ ('b'+){2} }` reads `bb` by giving
			// the first run's second `b` back, which a greedy first turn read and then refused.
			case Node.Repeat(var body, var min, _):
				return
					!FirstSets.Nullable(body, _graph) &&
					(after.Nothing || !FirstSets.Of(body, _graph).Overlaps(after)) &&
					Scannable(body, after.Nothing && min <= 1 ? after : FirstSets.Of(body, _graph).Or(after), seen);

			case Node.Lookahead(_, var inside):
				return Scannable(inside, FirstSets.First.All, seen);

			case Node.Behind:
				return true;

			// Over characters the seam was never woven and there is nothing left to ask,
			// so a glued sequence scans like any other. Over kinds it is a question about
			// the tokens, which this rendering does not carry.
			case Node.Glue:
				return !OverKinds;

			case Node.Atomic(var kept):
			{
				_braced++;

				var can = Scannable(kept, after, seen);

				_braced--;

				return can;
			}

			// Std.Nested reaches itself and has one reading all the same, which a counter reads
			// (NestedPair): whatever follows it, there is nothing to come back for.
			case Node.Call(var called, _) when NestedPair.Is(called) && NestedPair.Of(called, _graph) is not null:
				return true;

			case Node.Call(var called, _):
			{
				seen ??= [];

				if (!seen.Add(called) || !_graph.Bodies.TryGetValue(called, out var calledBody))
					return false;

				var can = Scannable(calledBody, after, seen);

				seen.Remove(called);

				return can;
			}

			default:
				return false;
		}
	}

	/// <summary>
	/// What still has to match inside the group where a part of a sequence begins, given what
	/// has to where it ends.
	/// </summary>
	/// <remarks>
	/// The tail stops being one at a part that reads nothing and can refuse: `{ ['a'..'b']+ &amp;
	/// ?='b' }` matches `ab` by giving the `b` back, and greed, which is right where nothing can
	/// fail after it, read both and refused. What then has to match is where the part lets the
	/// reading through — what a positive look looks for, what a refusal of one character does
	/// not refuse (<see cref="FirstSets.Past"/>), and anything for whatever else refuses.
	/// Short of the tail, what reads after the part already says it, the look being only
	/// narrower.
	/// </remarks>
	FirstSets.First Before(Node part, FirstSets.First after)
	{
		if (!after.Nothing || !FirstSets.Nullable(part, _graph) || FirstSets.Unfailing(part, _graph))
			return FollowSets.Plainly(part, after, _graph);

		return part is Node.Lookahead(true, var seen) && !FirstSets.Nullable(seen, _graph) &&
			FirstSets.Of(seen, _graph) is { Anything: false, Nothing: false } wanted
				? wanted
				: FirstSets.Past(part, FirstSets.First.Stop, _graph);
	}

	/// <summary>
	/// Whether a guarded scan's turn is a bare character, so the pair it belongs to is a
	/// search for its delimiter and nothing else.
	/// </summary>
	/// <remarks>
	/// A turn that consumes anything at all — <c>?!"*&#47;" &amp; any</c> — stops exactly
	/// where the delimiter first occurs. A turn narrower than that — <c>?!X &amp;
	/// [^ '\n']</c> — can also stop because its own character test refused, which a
	/// search for the delimiter alone would run straight past: where the characters it refuses
	/// are few they are searched for in what that search passed over (<see cref="EmitScanUntil"/>),
	/// and otherwise that shape keeps the loop.
	/// </remarks>
	/// <returns>
	/// The characters the turn refuses: none for a turn of <c>any</c>, null where the pair is
	/// not a search.
	/// </returns>
	static char[]? ScansUntil(Node.Repeat repeat, RecognitionGraph graph)
	{
		if (repeat.Body is not Node.Sequence({ Count: 2 } parts))
			return null;

		if (Anything(parts[1], graph, []))
			return [];

		return GuardOf(repeat) is { Length: > 0 } && Except(parts[1], graph, []) is { Length: > 0 } except && !except.Any(char.IsSurrogate)
			? except
			: null;
	}

	/// <summary>
	/// The characters a node that is one character refuses, where it is a negated class of at most
	/// five characters and nothing else; null otherwise.
	/// </summary>
	static char[]? Except(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Except(node, graph, seen));

		switch (node)
		{
			case Node.Element { IsNegated: true, Categories.Count: 0, References.Count: 0 } element when !ReadsFewOneByOne.Value:
			{
				var made = new List<char>();

				foreach (var range in element.Ranges)
					for (int c = range.From; c <= range.To; c++)
					{
						if (made.Contains((char)c))
							continue;

						if (made.Count == 5)
							return null;

						made.Add((char)c);
					}

				return [.. made];
			}

			case Node.Atomic(var kept):
				return Except(kept, graph, seen);

			case Node.Call(var called, _) when seen.Add(called) && graph.Bodies.TryGetValue(called, out var body):
				return Except(body, graph, seen);

			default:
				return null;
		}
	}

	/// <summary>Whether a node is one character, whichever character it is.</summary>
	/// <remarks>
	/// <c>any</c> is a built-in rule rather than an element written in
	/// place, so the call is followed — the same unwrapping every other analysis here
	/// does, with a ring of calls refused rather than walked forever.
	/// </remarks>
	static bool Anything(Node node, RecognitionGraph graph, HashSet<RuleSymbol> seen)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Anything(node, graph, seen));

		return node switch
		{
			Node.Element element => string.Equals(
											CSharpEmitter.Test(element), "true", StringComparison.Ordinal),
			Node.Atomic(var kept) => Anything(kept, graph, seen),
			Node.Call(var called, _) => seen.Add(called) &&
										graph.Bodies.TryGetValue(called, out var body) &&
										Anything(body, graph, seen),
			_ => false,
		};
	}

	/// <summary>The literal a guarded scan stops at, where the repetition is one.</summary>
	static string? GuardOf(Node.Repeat repeat)
	{
		return repeat.Body is Node.Sequence(var parts) &&
		parts.Count >= 1 &&
		parts[0] is Node.Lookahead(false, Node.Literal(var guard) { IgnoreCase: false })
			? guard
			: null;
	}

	/// <summary>Whether at most one of the two can match at any one position.</summary>
	bool Exclusive(Node one, Node other)
	{
		if (!FirstSets.Of(one, _graph).Overlaps(FirstSets.Of(other, _graph)))
			return true;

		// A negative lookahead in front of one says where it cannot begin, and where that is
		// wherever the other's leading literal stands the two never meet: `"/*" & …` against
		// `?!"/*" & any`, a comment inside a comment against a character of it.
		if (Refuses(one, LeadingLiteral(other)) || Refuses(other, LeadingLiteral(one)))
			return true;

		if (LeadingLiteral(one) is not { } mine || LeadingLiteral(other) is not { } theirs)
			return false;

		if (Differ(mine, theirs))
			return true;

		// The same literal in front of both: what stands after it decides, where each must
		// read something there and the two cannot read the same thing — `'(' & Expression
		// & ')'` against `'(' & "SELECT" & …` part ways at the second token, and a choice
		// between them needs no way back. The trivia both read after the literal decides
		// nothing and is looked past.
		return mine == theirs &&
			PastLiteral(one) is { } restOne && PastLiteral(other) is { } restOther &&
			!FirstSets.Nullable(restOne, _graph) && !FirstSets.Nullable(restOther, _graph) &&
			FirstSets.Of(restOne, _graph).IsKnown && FirstSets.Of(restOther, _graph).IsKnown &&
			Exclusive(restOne, restOther);
	}

	/// <summary>
	/// The node with its leading literal taken off, and the seam behind that literal with
	/// it — or null where the front is not a literal that stands as a part of its own.
	/// </summary>
	Node? PastLiteral(Node node)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => PastLiteral(node));

		switch (node)
		{
			case Node.Sequence(var parts) when parts.Count > 1 && parts[0] is Node.Literal { IgnoreCase: false }:
			{
				var rest = parts.Skip(1).ToList();

				if (rest.Count > 1 && _seam is not null &&
					rest[0] is Node.Call(var called, { Count: 0 }) && ReferenceEquals(called, _seam))
				{
					rest.RemoveAt(0);
				}

				return rest.Count == 1 ? rest[0] : new Node.Sequence(rest);
			}

			case Node.Sequence(var parts) when parts.Count > 1 && PastLiteral(parts[0]) is { } front:
				return new Node.Sequence([front, .. parts.Skip(1)]);

			case Node.Call(var called, _) when _graph.Bodies.TryGetValue(called, out var body):
				return PastLiteral(body);

			default:
				return null;
		}
	}

	/// <summary>Neither begins the other: they part ways within the shorter's length.</summary>
	static bool Differ(string one, string other)
	{
		var shared = Math.Min(one.Length, other.Length);

		for (var i = 0; i < shared; i++)
			if (one[i] != other[i])
				return true;

		return false;
	}

	string? LeadingLiteral(Node node)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => LeadingLiteral(node));

		return node switch
		{
			Node.Literal(var text) { IgnoreCase: false } => text,
			Node.Sequence(var parts) when parts.Count > 0 => LeadingLiteral(parts[0]),
			Node.Call(var called, _) when _graph.Bodies.TryGetValue(called, out var body)
				=> LeadingLiteral(body),
			_ => null,
		};
	}

	/// <summary>Whether a node refuses wherever <paramref name="literal"/> stands.</summary>
	/// <remarks>
	/// Asked of the negative lookaheads it opens with, the one place a refusal is written
	/// down: <c>?!"/*" &amp; any</c> refuses wherever <c>/*</c> begins, and so wherever
	/// <c>/**</c> does.
	/// </remarks>
	static bool Refuses(Node node, string? literal)
	{
		if (literal is null)
			return false;

		IReadOnlyList<Node> parts = node is Node.Sequence(var sequence) ? sequence : [node];

		foreach (var part in parts)
		{
			if (part is not Node.Lookahead(var positive, var inside))
				return false;

			if (!positive && inside is Node.Literal(var guard) { IgnoreCase: false } &&
				guard.Length > 0 && literal.StartsWith(guard, StringComparison.Ordinal))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// The checkpoint emitter. Every node's code either falls through with <c>p</c>
	/// advanced past it, or jumps to its fail label with <c>p</c> exactly where it was.
	/// </summary>
	/// <param name="starves">
	/// Whether the scanner is to say that its reading ran into the end of the input.
	/// </param>
	sealed class ScanWriter(
		RecognitionGraph graph,
		Func<IReadOnlyList<CharRange>, string?> tabulate,
		Func<IReadOnlyList<CharRange>, string> ranges,
		MachineTag? tag = null,
		bool starves = false,
		Func<Node, char[]?>? stops = null,
		bool recordsRunOut = false,
		bool marksRunOut = false,
		bool marksTold = false,
		Func<Node, UntilScan?>? through = null)
	{
		/// <summary>How many negative looks the node being written is inside: nothing in one marks the input as run out.</summary>
		int _negating;

		/// <summary>
		/// The mark of input that ran out inside a literal, where every character the input held agreed
		/// with it (<paramref name="reached"/> is where the walk stopped): what a positive look over
		/// this scan keeps, as the readers keep it for a literal read in place (Machine.Reached). Only
		/// where the literal's refusal is the scan's own, or a sequence's way back to it: a turn or an
		/// optional that stops agreeing is the loop ending, which no reader marks. Not inside a
		/// negative look, which holds there and wants nothing more. The end is tested as every test of
		/// the end here is (<see cref="Short"/>): where a window feeds the scan, it says it ran out.
		/// </summary>
		string Marked(string reached, string fail)
		{
			// Inside a positive look too: its body running out is the look's refusal, which keeps the mark.
			if (!marksRunOut || _negating > 0 || !(fail == "Refuse" || _restores.Contains(fail) || _positive > 0))
				return "";

			var ended = $"(uint){reached} >= (uint)text.Length";

			// Told whether to mark (Machine.ScannerMarks) after the end is tested, which says on its side
			// that the reading ran out whether or not the mark is written.
			return $"if ({(starves ? $"({ended} && (failure.Starved = true))" : ended)}{(marksTold ? " && marks" : "")} && p + 1 > failure.OutOfInput) failure.OutOfInput = p + 1;";
		}

		/// <summary>
		/// Whether fewer than <paramref name="count"/> characters remain, saying so where the scanner is told
		/// of a window — every test of the end the scanner writes is this one, as the machine's are
		/// (<see cref="Machine.Ran"/>): true only where the end was met, and only then is the flag written.
		/// </summary>
		/// <remarks>
		/// Not left to the exits. A look puts the position back and raises nothing on how far the scan got,
		/// and a negative look turns the test's refusal into a match — <c>eof</c> is <c>?!any</c> — so neither
		/// exit can tell afterwards that it read to the end; the test can.
		/// </remarks>
		string Short(int count)
		{
			var ended = count == 1 ? "(uint)p >= (uint)text.Length" : $"text.Length - p < {count}";

			// Inside a positive look a test that met the end marks the input as run out, which the look
			// reads where it is refused (§7.5): an assignment whose value is true, read only on the side
			// where the end was met. A literal that runs out marks it where it stopped agreeing (Marked).
			if (count == 1 && marksRunOut && _positive > 0 && _negating == 0)
				ended = $"({ended} && ({(marksTold ? "!marks || " : "")}p + 1 <= failure.OutOfInput || (failure.OutOfInput = p + 1) > 0))";

			return starves ? $"({ended} && (failure.Starved = true))" : ended;
		}

		int _labels;
		int _marks;

		/// <summary>
		/// Where a search that found nothing goes inside a look: it read to the end, and a look raises
		/// nothing on how far the scan got, so it says it ran out itself. Outside a look it raises how far
		/// the scan got to the end, which both exits read.
		/// </summary>
		string RanOut(string fail)
		{
			return Inside ? $"{{ failure.Starved = true; goto {fail}; }}" : $"goto {fail};";
		}

		/// <summary>Whether a search written here has to say it ran out (<see cref="RanOut"/>).</summary>
		bool Inside => starves && _lookingAhead > 0;

		/// <summary>How many lookaheads the code being written stands in: a pair left open there is not recorded.</summary>
		int _lookingAhead;
		int _deepestMark;
		int _turns;

		/// <summary>The failure labels that put the position back where a sequence began.</summary>
		readonly HashSet<string> _restores = [];

		/// <summary>How many positive looks the part being written is inside (Marked).</summary>
		int _positive;

		/// <summary>One past the deepest mark a positive look keeps the mark of input that ran out beside.</summary>
		int _kept;

		/// <summary>The labels a repetition's turn fails into where the repetition ends.</summary>
		readonly HashSet<string> _exits = [];

		/// <summary>The labels an alternative fails into where the next one is tried.</summary>
		readonly HashSet<string> _alternatives = [];

		/// <summary>
		/// Whether a literal that fails into <paramref name="fail"/> raises how far the scan got only where
		/// it began to agree: a repetition's end and the next alternative are where the scan goes on, and
		/// the readers record such a literal only as far as it agreed — a turn or an alternative that does
		/// not begin is how every such loop and choice goes on.
		/// </summary>
		bool AgreesFirst(string fail)
		{
			return _exits.Contains(fail) || _alternatives.Contains(fail);
		}

		/// <summary>Whether this is the scan of the seam, whose refusals the readers do not record.</summary>
		public bool Seam { get; init; }

		/// <summary>
		/// Whether the scanner's locals that are always written before they are read — the character, a mark and a
		/// repetition's counter — are declared with no value: the character is loaded before it is tested, a mark
		/// is set where its sequence begins, and a counted repetition sets its counter to 0 right before its loop, so
		/// a value given where each is declared is never read. Set for the scanners a reader asks first
		/// (Machine.ScanFirst), which are written for the first time beside it; the engine's keep their form.
		/// </summary>
		public bool LocalsBare { get; init; }

		/// <summary>
		/// The class's counter of the characters its scans went over (Machine.Recognized), where the parser is
		/// written with its counters; null elsewhere. What a scanner gives back — a look that puts
		/// the position back, a way back to where a part began — is added to it where it is given back, so that
		/// with what the engine adds at the call every character the scan stepped over is counted.
		/// </summary>
		public string? Counted { get; init; }

		/// <summary>Puts the position back to <paramref name="to"/>, counting what it gives back where the scanner counts (<see cref="Counted"/>).</summary>
		void Restore(Writer code, string to)
		{
			foreach (var line in Restored(to))
				code.Line(line);
		}

		/// <summary>The lines of <see cref="Restore"/>.</summary>
		string[] Restored(string to)
		{
			return Counted is { } counter
				? ["#if DOTGRAM_COUNTS", $"{counter} += p - {to};", "#endif", $"p = {to};"]
				: [$"p = {to};"];
		}

		/// <summary>
		/// A step of the position right before it is put back where a look began (<c>p++;</c> then <c>p = mark0;</c>):
		/// the look's last item moved on, and the look gives the position back, so the step is never read.
		/// </summary>
		static readonly System.Text.RegularExpressions.Regex StepBeforeRestore = new(
			@"^[ \t]*p(?:\+\+| \+= \d+);\r?\n(?=[ \t]*p = mark\d+;\r?$)",
			System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

		/// <summary>
		/// Where a look that fails into <paramref name="fail"/> goes: in the seam, a sequence's way back
		/// past the line that raises how far the scan got. A look there puts the position back, and the
		/// readers record nothing it refused — only a literal of the seam's that began to agree says how
		/// far it got — so the place it stands is not how far the scan came. Elsewhere the readers record
		/// what a look refused, and the way back raises as for any part.
		/// </summary>
		string Quiet(string fail)
		{
			return Seam && (_restores.Contains(fail) || _exits.Contains(fail) || fail == "Refuse" && _reports) ? fail + "_q" : fail;
		}

		/// <summary>Whether the scan reports how far it got (Render): a quiet refusal then reports -1, which a caller in the seam records nothing for.</summary>
		bool _reports;

		/// <summary>
		/// Whether a run that fails into <paramref name="fail"/> has to put the position back
		/// itself: not into a sequence's own way back, which puts it further back still, and not
		/// into the scanner's refusal, which reports how far it got and not where it stands.
		/// </summary>
		bool GivesBackTo(string fail)
		{
			return fail != "Refuse" && !_restores.Contains(fail);
		}

		/// <summary>
		/// Whether a refusal that fails into <paramref name="fail"/> raises how far the scan got: the
		/// scan's own refusal, a sequence's way back, which raises it to where the sequence stopped
		/// (a literal's matching beginning included), and a turn that ends its repetition, whose
		/// refusal the readers record as they try it — but never inside a look, which puts the
		/// position back and reaches nothing, as the reader's looks record nothing.
		/// </summary>
		bool Records(string fail)
		{
			return _lookingAhead == 0 && (fail == "Refuse" || _restores.Contains(fail) || AgreesFirst(fail));
		}
		/// <summary>
		/// The marks around what a turn that ends its repetition records (<see cref="Exits"/>).
		/// </summary>
		const string ExitOpen  = "/*exit*/";
		const string ExitElse  = "/*else*/";
		const string ExitClose = "/*end*/";

		/// <summary>
		/// What a turn that ends its repetition recorded of how far it got, kept where anything reads
		/// it — the scan's refusal, the place it reports, its running out on a match — and taken out
		/// where nothing does: the seam's loops end at every operand, and a record nobody reads there
		/// is a comparison on the path that matches.
		/// </summary>
		string Exits(string written, bool read)
		{
			if (written.IndexOf(ExitOpen, StringComparison.Ordinal) < 0)
				return written;

			var keep = read || written.Contains("goto Refuse;", StringComparison.Ordinal);
			var into = keep ? "$1" : "$2";

			// Each mark holds both: what records, then what does not.
			written = Regex.Replace(
				written, @"[ \t]*/\*exit\*/\r?\n(.*?)[ \t]*/\*else\*/\r?\n(.*?)[ \t]*/\*end\*/\r?\n", into,
				RegexOptions.Singleline | RegexOptions.CultureInvariant);
			written = Regex.Replace(written, @"/\*exit\*/(.*?)/\*else\*/(.*?)/\*end\*/", into, RegexOptions.Singleline | RegexOptions.CultureInvariant);

			// A walk nothing calls any more is not asked for.
			_reaches = written.Contains((tag ?? MachineTag.None).Named("Reach") + "(", StringComparison.Ordinal);

			return written;
		}

		bool _character;
		bool _reaches;

		/// <summary>Whether anything written asked how far a literal run matched.</summary>
		public bool Reaches => _reaches;

		/// <summary>
		/// <paramref name="node"/> without what can never match, or null where nothing of it can.
		/// </summary>
		/// <remarks>
		/// What can never match is the look that refuses everywhere, <c>?!</c> of nothing, which is what
		/// an alternative a <c>when … is …</c> ruled out begins with (GrammarNormalizer.Unreachable); and so
		/// is a sequence that holds one, a choice of nothing else, a repetition that has to take a turn of
		/// one. A choice drops such alternatives and a repetition that need not take a turn reads nothing.
		/// Every other node is handed back as it was, so a grammar that rules nothing out is written as
		/// it always was.
		/// </remarks>
		Node? Possible(Node node)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Possible(node));

			switch (node)
			{
				case Node.Lookahead(false, Node.Empty):
					return null;

				// A call is written as the body it calls, so it is as possible as that body is.
				case Node.Call(var called, _) when !NestedPair.Is(called) && graph.Bodies.TryGetValue(called, out var body):
					return Matches(called, body) ? node : null;

				case Node.Sequence(var parts):
				{
					var kept = new List<Node>(parts.Count);

					foreach (var part in parts)
					{
						if (Possible(part) is not { } one)
							return null;

						kept.Add(one);
					}

					return kept.SequenceEqual(parts) ? node : (Node.Sequence)node with { Nodes = kept };
				}

				case Node.Choice({ } alternatives) choice when choice.Selection is null:
				{
					var kept = new List<Node>(alternatives.Count);

					foreach (var alternative in alternatives)
						if (Possible(alternative) is { } one)
							kept.Add(one);

					return kept.Count == 0 ? null
						: kept.SequenceEqual(alternatives) ? node
						: kept.Count == 1 ? kept[0]
						: choice.Rebuild(kept);
				}

				case Node.Repeat(var body, var min, _) repeat:
					return Possible(body) is { } turn
						? ReferenceEquals(turn, body) ? node : repeat with { Body = turn }
						: min == 0 ? Node.Empty.Instance : null;

				case Node.Atomic(var body) atomic:
					return Possible(body) is { } inside
						? ReferenceEquals(inside, body) ? node : atomic with { Body = inside }
						: null;

				case Node.Lookahead(var positive, var body) look:
					return Possible(body) is { } seen
						? ReferenceEquals(seen, body) ? node : look with { Body = seen }
						: positive ? null : Node.Empty.Instance;

				default:
					return node;
			}
		}

		/// <summary>
		/// Whether a called rule's body can match at all (<see cref="Possible"/>), asked once for each rule;
		/// one that calls itself is taken to be able to while it is asked.
		/// </summary>
		bool Matches(RuleSymbol rule, Node body)
		{
			if (_matches.TryGetValue(rule, out var known))
				return known;

			_matches[rule] = true;

			return _matches[rule] = Possible(body) is not null;
		}

		readonly Dictionary<RuleSymbol, bool> _matches = [];

		/// <param name="reports">
		/// Whether the scan hands back how far it read, matched or not, in <c>reachedAt</c>: where it
		/// gave input back to itself, it may match short of a place it read to and refused at.
		/// </param>
		public string Render(Node body, bool reports = false)
		{
			var code = new Writer(0);

			_reports = reports;

			// What a `when … is …` ruled out in this parser is never read, and is left out here: written,
			// it would stand after a refusal nothing can pass, which C# reports as unreachable code
			// (CS0162) in the consumer's build, an error under warnings as errors.
			if (Possible(body) is not { } possible)
			{
				var refusing = new Writer(0);

				refusing.Line("var p = pos;");
				refusing.Line();

				if (starves)
					refusing.Line("if (p >= text.Length) failure.Starved = true;");

				if (reports)
					refusing.Line("reachedAt = p;");

				refusing.Line("return -1 - p;");

				return refusing.ToString();
			}

			body = possible;

			Emit(code, body, "Refuse");

			// The turn's record is settled first: threaded with both forms in the text, a jump that only the form
			// dropped made a label look referenced, and the label and what only it reached stayed (CS0162, CS0164).
			var written = Threaded(Exits(Reloaded(code.ToString()), reports || starves));

			if (LocalsBare)
				written = StepBeforeRestore.Replace(written, "");

			var head = new Writer(0);

			head.Line("var p = pos;");

			if (written.Contains("quietAt", StringComparison.Ordinal))
				head.Line("var quietAt = pos;");

			if (_character)
				head.Line(LocalsBare ? "char c;" : "var c = '\\0';");

			// Only the locals the code actually reads: a mark reserved for a sequence
			// whose later parts turned out unable to fail is never touched, and an
			// assigned-never-read local is a warning in somebody else's build.
			for (var i = 0; i < _deepestMark; i++)
				if (written.Contains($"mark{i}", StringComparison.Ordinal))
				head.Line(LocalsBare ? $"int mark{i};" : $"var mark{i} = 0;");

			for (var i = 0; i < _turns; i++)
				if (written.Contains($"turns{i}", StringComparison.Ordinal))
				head.Line(LocalsBare ? $"int turns{i};" : $"var turns{i} = 0;");

			for (var i = 0; i < _kept; i++)
				if (written.Contains($"kept{i} = failure", StringComparison.Ordinal))
				head.Line($"var kept{i} = 0;");

			// How far the scan ever came, which is not where it ends up: a scanner gives
			// input back to itself as it tries the ways through, and what a refusal has to
			// report is the furthest it reached and not the place it happened to stop.
			// Declared where it is written, the same as every other local here.
			if (written.Contains("furthest", StringComparison.Ordinal))
				head.Line("var furthest = pos;");

			head.Line();
			head.Write(written);
			head.Line();

			// What is written may end in a refusal nothing can skip (`?!none`, which always matches): the
			// match's way out is then unreachable code (CS0162) in the consumer's build.
			if (Falls(written))
			{
				// A scan that succeeded still has to say whether it was cut short, and until
				// this it did not: the furthest it reached was reported on a refusal and
				// thrown away on a match. So a rule reading `18.25` out of a window that ends
				// at `18.` matched `18`, and the caller's failure on the `.` that followed
				// looked like an ordinary mismatch one short of the end rather than what it
				// was — a record the window had cut in half. A stream then closed a repetition
				// that had not ended and refused the input at the next thing (docs/internal/next.md).
				//
				// Only where something streams, because only a stream can do anything with the
				// answer, and asking costs a store on a path that is otherwise free.
				if (starves)
				{
					head.Line(
						written.Contains("furthest", StringComparison.Ordinal)
							? "if (p >= text.Length || furthest >= text.Length) failure.Starved = true;"
							: "if (p >= text.Length) failure.Starved = true;");
					head.Line();
				}

				// A body that never moves the furthest mark (a scan of `eof` reads nothing) declares none,
				// and then the place it ended is the furthest it reached.
				if (reports)
					head.Line(written.Contains("furthest", StringComparison.Ordinal) ? "reachedAt = furthest;" : "reachedAt = p;");

				head.Line("return p;");
			}

			// A look's refusal, in the seam: reaching nowhere (Quiet), refused where the look stood,
			// which a caller of a rule the grammar calls too records where the grammar called it.
			if (written.Contains("goto Refuse_q;", StringComparison.Ordinal))
			{
				head.Line();
				head.Line("Refuse_q:");
				head.Line("reachedAt = -1;");
				head.Line("return -1 - quietAt;");
			}

			if (written.Contains("goto Refuse;", StringComparison.Ordinal))
			{
				head.Line();
				head.Line("Refuse:");

				// And a refusal says it as the match does. A caller that is a look throws away how far the
				// scan reached — its failure is quiet and stands where the look began — so without this a
				// refusal at the end of a window read as the end of the input: the element was answered
				// rather than read again with more of the input in hand.
				if (written.Contains("furthest", StringComparison.Ordinal))
				{
					head.Line("if (p > furthest) furthest = p;");

					if (starves)
						head.Line("if (furthest >= text.Length) failure.Starved = true;");

					head.Line();

					if (reports)
						head.Line("reachedAt = furthest;");

					// Negated, so one value says both that it refused and where it reached,
					// and a caller wanting only the first can still ask `< 0`.
					head.Line("return -1 - furthest;");
				}
				else
				{
					if (starves)
						head.Line("if (p >= text.Length) failure.Starved = true;");

					head.Line("return -1 - p;");
				}
			}

			return head.ToString();
		}

		/// <summary>
		/// Whether control can come out of the end of what was written: false where it ends in a jump that
		/// nothing between it and the end can be jumped into.
		/// </summary>
		/// <remarks>
		/// What a look decided before it ran, `?!any` over a character the choice already loaded, is a jump
		/// that is never skipped; anything written after it is unreachable code (CS0162), a warning in the
		/// consumer's build and an error under warnings as errors. Read off the text, as the choice's
		/// <c>goto next</c> is, so it cannot disagree with what was written. Only the top level of the text
		/// counts: a jump inside a block, or the branch of an `if`, is conditional.
		/// </remarks>
		/// <remarks>
		/// <para>
		/// It reads lines, and is right only for text written by these rules, which every writer in this class
		/// keeps to (a test checks each text it reads against the compiler's own reachability):
		/// </para>
		/// <list type="bullet">
		/// <item>a statement is one line, and a condition is one line: <c>if (…)</c>, <c>else</c>, <c>while (…)</c>
		/// and <c>for (…)</c> stand alone, with nothing after them but the statement on the next line, which is a
		/// jump, or a block;</item>
		/// <item>a block is opened by a line that is only <c>{</c> and closed by one that is only <c>}</c> or <c>};</c>,
		/// and a block on one line is a statement that is not a jump at the top level;</item>
		/// <item>no comment stands between a header and its statement, and a header does not end in <c>;</c>, a
		/// comment or a marker;</item>
		/// <item>a label stands alone on its line, or before one statement, and is jumped to only from the text
		/// that holds it (a way out leaves by the label the caller passed, which is never written in the text);</item>
		/// <item>a jump that is the whole line, ending in <c>;</c>, is unconditional unless the line before is a header.</item>
		/// </list>
		/// <para>
		/// A writer that breaks one of them has to change this first: the answer "cannot fall through" removes code.
		/// </para>
		/// </remarks>
		static bool Falls(string written)
		{
			var answer = Reached(written);

			FallsRead?.Add((written, answer));

			return answer;
		}

		static bool Reached(string written)
		{
			var lines = written.Split('\n');
			var live  = true;
			var depth = 0;
			var held  = false;
			var other = false;

			foreach (var line in lines)
			{
				var trimmed = line.Trim();

				if (trimmed.Length == 0 || trimmed == ";")
					continue;

				// A turn's record of how far it got is written twice, with it and without (Exits), and one
				// of the two stays: the way out is the same in both, so only the second is read.
				if (trimmed == ExitOpen)
				{
					other = true;

					continue;
				}

				if (trimmed == ExitElse)
				{
					other = false;

					continue;
				}

				if (other || trimmed == ExitClose)
					continue;

				if (trimmed == "{")
				{
					depth++;
					held = false;

					continue;
				}

				if (trimmed == "}" || trimmed == "};")
				{
					depth--;
					held = false;

					continue;
				}

				if (depth != 0)
					continue;

				if (IsLabel(line, out var name, out var rest))
				{
					if (written.Contains($"goto {name};", StringComparison.Ordinal))
						live = true;

					trimmed = rest.Trim();
					held    = false;

					if (trimmed.Length == 0 || trimmed == ";")
						continue;
				}

				var jumps = trimmed.StartsWith("goto ", StringComparison.Ordinal) || trimmed.StartsWith("return ", StringComparison.Ordinal);

				if (jumps && trimmed.EndsWith(";", StringComparison.Ordinal) && !held)
					live = false;

				// A header with nothing after it but its branch, which is the next line.
				held = !jumps && !trimmed.EndsWith(";", StringComparison.Ordinal) && !trimmed.EndsWith("*/", StringComparison.Ordinal) &&
					(trimmed.StartsWith("if ", StringComparison.Ordinal) || trimmed.StartsWith("else", StringComparison.Ordinal) ||
					 trimmed.StartsWith("while ", StringComparison.Ordinal) || trimmed.StartsWith("for ", StringComparison.Ordinal));
			}

			return live;
		}

		/// <summary>Whether this scan code assigns <c>c</c>, so that it no longer holds the character it held before.</summary>
		static bool Overwrites(string written)
		{
			return Character.Matches(written).Cast<Match>().Any(static one => one.Groups[1].Success);
		}

		/// <summary>
		/// Where <c>c</c> has to hold the character at the position again (<see cref="Emit"/>): written where it was
		/// lost and resolved once the whole scan is, by what comes after it.
		/// </summary>
		const string Reload = "/*reload*/";

		/// <summary>
		/// The local <c>c</c> where the scan names it — not a character literal, nor a member — and, in the group, the
		/// assignment where it is one.
		/// </summary>
		static readonly Regex Character = new(@"(?<![\w.'\\])c\b(?!')(\s*=(?!=))?", RegexOptions.CultureInvariant);

		/// <summary>
		/// Each <see cref="Reload"/> as the read it asks for where what follows it reads <c>c</c> before it assigns it,
		/// and taken out where it assigns it first or never names it: a read nobody uses would be a warning in the
		/// consumer's build. From the last to the first, so that of two in a row only the later one stays.
		/// </summary>
		static string Reloaded(string written)
		{
			if (!written.Contains(Reload, StringComparison.Ordinal))
				return written;

			var lines = new List<string>(written.Split('\n'));

			// Whether the first line below that names `c` reads it: walked upward, so one pass decides them all.
			var reads = false;

			for (var i = lines.Count - 1; i >= 0; i--)
			{
				if (string.Equals(lines[i].Trim(), Reload, StringComparison.Ordinal))
				{
					if (reads)
					{
						lines[i] = lines[i].Replace(Reload, "c = text[p];");
						reads    = false;
					}
					else
						lines.RemoveAt(i);

					continue;
				}

				if (Character.Match(lines[i]) is { Success: true } first)
					reads = !first.Groups[1].Success;
			}

			return string.Join("\n", lines);
		}

		/// <param name="loaded">
		/// Whether <c>c</c> already holds <c>text[p]</c> and the position is proven in
		/// bounds — true right after a choice's front test, and carried only as far as
		/// nothing has consumed. What it saves is the first thing every alternative used
		/// to do over again: its own bounds check and its own read of the same character.
		/// </param>
		void Emit(Writer code, Node node, string fail, bool loaded = false)
		{
			// A frame of kilobytes for every level of the scanner and of what it writes out in place;
			// where the stack runs low the rest is written on a stack of its own (DeepStack).
			if (DeepStack.Low)
			{
				DeepStack.Run(() =>
				{
					Emit(code, node, fail, loaded);

					return true;
				});

				return;
			}

			switch (node)
			{
				case Node.Empty:
					break;

				case Node.Literal(var text) { IgnoreCase: var folded }:
				{
					if (text.Length == 0)
						break;

					if (loaded && !folded && text.Length == 1)
					{
						code.Line($"if (c != {CSharpEmitter.Char(text[0])}) goto {fail};");
						code.Line("p += 1;");

						break;
					}

					if (!folded && text.Length > 1)
					{
						// One comparison for the whole run, which is what it costs when it
						// matches. When it does not, how much of it did is worth knowing —
						// `"abqy"` and `"abcdefx"` both begin `ab`, and a message should name
						// the one that got furthest — and working that out on the path that
						// is about to refuse anyway costs the path that matches nothing.
						code.Line(
							$"if ({Short(text.Length)} || " +
							"!global::System.MemoryExtensions.SequenceEqual(" +
							$"text.Slice(p, {text.Length}), {Spanned(text)}))");

						// Where this refusal is the scan's answer or a sequence's way back, and at
						// a repetition's end — where the readers record the turn they tried — only
						// where the turn began to agree, the turn that does not begin being how
						// every such loop ends; and that only where something reads how far the
						// scan got (Exits): the seam's loops end at every operand.
						if (Records(fail))
						{
							_reaches = true;

							var exit = AgreesFirst(fail);

							if (exit)
								code.Line(ExitOpen);

							using (code.Block(""))
							{
								if (exit)
									code.Line($"if ({Short(1)} || text[p] != {CSharpEmitter.Char(text[0])}) goto {fail};");

								code.Line($"var reached = {(tag ?? MachineTag.None).Named("Reach")}(text, p, {Spanned(text)});");
								code.Line("if (reached > furthest) furthest = reached;");
								if (Marked("reached", fail) is { Length: > 0 } marked)
									code.Line(marked);
								code.Line($"goto {fail};");
							}

							if (exit)
							{
								code.Line(ExitElse);
								code.Then($"goto {fail};");
								code.Line(ExitClose);
							}
						}
						else if (Marked("reached", fail) is { Length: > 0 } marked)
						{
							_reaches = true;

							using (code.Block(""))
							{
								code.Line($"var reached = {(tag ?? MachineTag.None).Named("Reach")}(text, p, {Spanned(text)});");
								code.Line(marked);
								code.Line($"goto {fail};");
							}
						}
						else
						{
							code.Then($"goto {fail};");
						}
					}
					else
					{
						// Input that ends inside the literal: the refusal reaches past every
						// character there that agrees, to the end where they all do.
						if (Records(fail) && text.Length > 1)
						{
							var exit = AgreesFirst(fail);

							if (exit)
								code.Line(ExitOpen);

							code.Line($"if ({Short(text.Length)})");

							using (code.Block(""))
							{
								code.Line("var reached = p;");
								Machine.ReachLadder(code, text, folded, "reached", "text[reached]", "(uint)reached < (uint)text.Length");
								code.Line(exit ? "if (reached > p && reached > furthest) furthest = reached;" : "if (reached > furthest) furthest = reached;");
								if (Marked("reached", fail) is { Length: > 0 } marked)
									code.Line(marked);
								code.Line($"goto {fail};");
							}

							if (exit)
							{
								code.Line(ExitElse);
								code.Line($"if ({Short(text.Length)}) goto {fail};");
								code.Line(ExitClose);
							}
						}
						else if (text.Length > 1 && Marked("reached", fail) is { Length: > 0 } marked)
						{
							code.Line($"if ({Short(text.Length)})");

							using (code.Block(""))
							{
								code.Line("var reached = p;");
								Machine.ReachLadder(code, text, folded, "reached", "text[reached]", "(uint)reached < (uint)text.Length");
								code.Line(marked);
								code.Line($"goto {fail};");
							}
						}
						else
						{
							code.Line($"if ({Short(text.Length)}) goto {fail};");
						}

						for (var i = 0; i < text.Length; i++)
						{
							var test = CSharpEmitter.Differs($"text[p + {i}]", text[i], folded);

							// The offset is known here and no walk is needed: a run refusing
							// at its fourth character reached its fourth character.
							var records = $"if ({test}) {{ if (p + {i} > furthest) furthest = p + {i}; goto {fail}; }}";
							var plain   = $"if ({test}) goto {fail};";

							code.Line(
								i == 0 || !Records(fail) ? plain
								: AgreesFirst(fail) ? ExitOpen + records + ExitElse + plain + ExitClose
								: records);
						}
					}

					code.Line($"p += {text.Length};");

					break;
				}

				case Node.Element element:
				{
					var test = CSharpEmitter.Test(element, tabulate);

					if (!loaded)
						code.Line($"if ({Short(1)}) goto {fail};");

					// `any` tests nothing; reading the character just to discard it would
					// be an unreachable branch in somebody's build.
					if (!string.Equals(test, "true", StringComparison.Ordinal))
					{
						_character = true;

						if (!loaded)
							code.Line("c = text[p];");
						code.Line($"if (!({test})) goto {fail};");
					}

					code.Line("p++;");

					break;
				}

				case Node.Sequence(var parts):
				{
					// The first part may fail straight out, since p has not moved yet;
					// anything later has to put p back first. Whether anything later can
					// fail at all is only known once it is written, so the parts go into
					// a buffer and the undo machinery is added exactly when referenced.
					if (parts.Count == 1)
					{
						Emit(code, parts[0], fail, loaded);

						break;
					}

					var mark    = Mark();
					var restore = $"L{_labels++}_undo";
					var over    = $"L{_labels++}_on";
					var buffer  = new Writer(0);
					var carry   = loaded;

					_restores.Add(restore);

					for (var i = 0; i < parts.Count; i++)
					{
						if (parts[i] is Node.Repeat scan && GuardOf(scan) is { } guard)
						{
							carry = false;

							// Scannable admitted this repetition only as the pair, so the
							// literal it stops at is the part after it and the two are
							// emitted together — as one search where the body is a bare
							// character, and as loop plus literal where it is more.
							if (ScansUntil(scan, graph) is { } except)
							{
								EmitScanUntil(buffer, guard, except, i == 0 ? fail : restore);
								i++;

								continue;
							}

							EmitGuardedScan(buffer, scan);

							continue;
						}

						var part = new Writer(0);

						Emit(part, parts[i], i == 0 ? fail : restore, carry);
						buffer.Write(part.ToString());

						// A part that always refuses leaves what follows it unreachable (Falls).
						if (!Falls(part.ToString()))
							break;

						// The invariant survives only what consumes nothing.
						carry = carry && parts[i] is Node.Empty or Node.Lookahead or Node.Behind or Node.Glue;
					}

					var written = buffer.ToString();

					var raises = written.Contains($"goto {restore};", StringComparison.Ordinal);
					var quiet  = written.Contains($"goto {restore}_q;", StringComparison.Ordinal);

					if (raises || quiet)
					{
						code.Line($"mark{mark} = p;");
						code.Write(written);
						code.Line($"goto {over};");

						// A way back inside a look raises nothing: the look puts the position back and
						// what it read is not how far the scan came (as the readers record nothing
						// inside one). `R1 = ?!(any & ?=("kK"i))` on `b` reported a reach of 1 from the
						// look's own sequence, and the rule was refused there.
						if (raises)
						{
							code.Line($"{restore}:");
							if (_lookingAhead == 0)
								code.Line("if (p > furthest) furthest = p;");
							Restore(code, $"mark{mark}");
							code.Line($"goto {fail};");
						}

						// The quiet way back goes on quietly (Quiet): a look's refusal passes outward
						// through every sequence and repetition it is nested in, raising nothing.
						if (quiet)
						{
							code.Line($"{restore}_q:");
							Restore(code, $"mark{mark}");
							code.Line($"goto {Quiet(fail)};");
						}

						code.Line($"{over}: ;");
					}
					else
						code.Write(written);

					Unmark();

					break;
				}

				case Node.Choice(var alternatives):
				{
					var took = $"L{_labels++}_took";

					// One test for the whole chain, where every alternative must begin
					// with a character and the union of what they begin with is small
					// enough to write. The scanner's commonest answer is "no trivia
					// here", and without this that answer costs one test per alternative
					// — a bounds check and a span compare apiece for the two comment
					// forms, where the character says no to both at once. At the end of
					// the input it is the same test: nothing that must consume can.
					if (alternatives.Count > 1 && FrontTest(alternatives) is { } front)
					{
						_character = true;

						if (!loaded)
						{
							code.Line($"if ({Short(1)}) goto {fail};");
							code.Line("c = text[p];");
						}
						code.Line($"if (!({front})) goto {fail};");

						// The front test just proved both halves of the invariant for
						// every alternative: the position is in bounds and `c` is the
						// character standing there.
						loaded = true;
					}

					var taken = false;

					// Every alternative begins where the choice began, but not with the character the
					// choice loaded: one that refused after reading further, or after looking behind or
					// ahead, left `c` holding that character. The next one reads the character again,
					// or `('a' & ['x'..'y'] | 'b')` takes the `b` after `a` for its own.
					var reloads = false;

					for (var i = 0; i < alternatives.Count; i++)
					{
						if (reloads)
							code.Line(Reload);

						if (i == alternatives.Count - 1)
						{
							Emit(code, alternatives[i], fail, loaded);

							break;
						}

						var next   = $"L{_labels++}_or";
						var buffer = new Writer(0);

						_alternatives.Add(next);
						Emit(buffer, alternatives[i], next, loaded);

						reloads = reloads || loaded && Overwrites(buffer.ToString());

						// An alternative that cannot fail — `'b'?`, `X*` — is where the choice ends:
						// what is written after it is never reached, and C# says so with CS0162 in
						// a file the consumer did not write, an error under warnings-as-errors.
						if (!buffer.ToString().Contains($"goto {next};", StringComparison.Ordinal))
						{
							code.Write(buffer.ToString());

							break;
						}

						code.Write(buffer.ToString());

						// One that always refuses has nothing after it to jump over (Falls).
						if (Falls(buffer.ToString()))
						{
							code.Line($"goto {took};");

							taken = true;
						}

						code.Line($"{next}: ;");
					}

					if (taken)
						code.Line($"{took}: ;");

					break;
				}

				case Node.Repeat repeat:
					EmitRepeat(code, repeat, fail);

					break;

				case Node.Lookahead(var positive, var inside):
				{
					var mark       = Mark();
					var overwrites = false;
					var falls      = true;

					code.Line($"mark{mark} = p;");

					// A pair left open inside a lookahead is not one the trivia opened: the
					// lookahead put the position back, and what the scan goes on to read decides.
					_lookingAhead++;

					if (positive)
					{
						var over = $"L{_labels++}_past";
						var seen = $"L{_labels++}_seen";

						var body = new Writer(0);

						// What the body marks is put back as it was whatever the look answers, and a
						// look refused where its body ran out — a literal of it marked the input, or a
						// test of it met the end (Short) — marks it where it began: it is refused
						// there, and starved there (§7.5). Not inside a negative look, which marks nothing.
						var keeps = marksRunOut && _negating == 0;

						if (keeps)
						{
							code.Line($"kept{mark} = failure.OutOfInput;");
							_kept = Math.Max(_kept, mark + 1);
						}

						_positive++;
						Emit(body, inside, seen, loaded);
						_positive--;

						var written = body.ToString();

						code.Write(written);
						overwrites = Overwrites(written);

						// A body that always refuses (`?=(?!any)` over a character already loaded) never
						// reaches the look's own answer, and what stands there would be unreachable.
						falls = Falls(written);

						if (falls)
						{
							// A lookahead's own advance is not distance covered: it looked and
							// put the position back. Counting it would have `eof` — which is
							// `?!any` — report a refusal one character past where the input
							// failed to end.
							Restore(code, $"mark{mark}");

							if (keeps)
								code.Line($"failure.OutOfInput = kept{mark};");

							code.Line($"goto {over};");
						}

						// A body that cannot fail, `?=any` over a character already loaded, is never refused, and
						// nothing jumps to where the refusal is written.
						if (written.Contains($"goto {seen};", StringComparison.Ordinal))
						{
							code.Line($"{seen}:");

							if (keeps)
							{
								code.Line($"if (failure.OutOfInput > mark{mark} && mark{mark} + 1 > kept{mark}) kept{mark} = mark{mark} + 1;");
								code.Line($"failure.OutOfInput = kept{mark};");
							}

							// A positive look refused at the end of the input, or where its body ran out, wanted
							// more (§7.5): refused aloud, where the scan of the seam would otherwise say nothing.
							if (Seam)
							{
								var ended = $"(uint)mark{mark} >= (uint)text.Length";

								code.Line($"if ({(starves ? $"({ended} && (failure.Starved = true))" : ended)}{(keeps ? $" || failure.OutOfInput == mark{mark} + 1" : "")}) goto {fail};");
								code.Line($"quietAt = mark{mark};");
							}

							code.Line($"goto {Quiet(fail)};");
						}

						code.Line($"{over}: ;");
					}
					else
					{
						var absent = $"L{_labels++}_absent";

						var body = new Writer(0);

						_negating++;
						Emit(body, inside, absent, loaded);
						_negating--;

						var written = body.ToString();

						code.Write(written);
						overwrites = Overwrites(written);

						// A body that always refuses (`?!eof` over a character already loaded) is a look that
						// always holds, and the refusal it would write after the body is never reached.
						if (Falls(written))
						{
							Restore(code, $"mark{mark}");
							if (Seam)
								code.Line("quietAt = p;");
							code.Line($"goto {Quiet(fail)};");
						}

						code.Line($"{absent}: ;");

						// A body that cannot fail, `?!any` over a character already loaded, makes the look
						// refuse wherever it stands: nothing jumps to `absent`, and nothing follows it.
						falls = written.Contains($"goto {absent};", StringComparison.Ordinal);
					}

					_lookingAhead--;

					// The look put the position back but not `c`, which what follows may still trust.
					if (loaded && overwrites && falls)
						code.Line(Reload);

					Unmark();

					break;
				}

				// Only ever reached over characters (see `Scannable`), where the seam was
				// never woven and adjacency is what the absence of one already says.
				case Node.Glue:
					break;

				case Node.Behind(var boundary):
					_character = true;

					code.Line($"if (p > 0)");
					using (code.Block(""))
					{
						code.Line("c = text[p - 1];");
						code.Line($"if ({CSharpEmitter.Test(boundary, tabulate)}) goto {fail};");
					}

					// What follows may trust `c` to hold the character at the position, which the look
					// behind has just replaced with the one before it.
					if (loaded)
						code.Line(Reload);

					break;

				case Node.Atomic(var kept):
					Emit(code, kept, fail, loaded);

					break;

				case Node.Call(var called, _) when NestedPair.Is(called) && NestedPair.Of(called, graph) is { } pair:
					EmitNested(code, pair, fail, loaded);

					break;

				// What the body cannot match is left out of it here too, as of the scan's own (Possible).
				case Node.Call(var called, _):
					Emit(code, Possible(graph.Bodies[called]) ?? graph.Bodies[called], fail, loaded);

					break;

				default:
					throw new InvalidOperationException(
						$"{node.GetType().Name} passed Scannable but has no scan emission.");
			}
		}

		/// <summary>
		/// Std.Nested, read with its counter: <c>open</c> as any literal is, then the loop to the
		/// <c>close</c> that balances it (NestedPair). A pair the text ends inside of is refused
		/// where it opened, having reached the end — where the rule's own reading reaches too.
		/// </summary>
		void EmitNested(Writer code, NestedPair.Delimiters pair, string fail, bool loaded)
		{
			var mark = Mark();

			code.Line($"mark{mark} = p;");
			Emit(code, new Node.Literal(pair.Open) { IgnoreCase = pair.OpenFolds }, fail, loaded);

			using (code.Block(""))
			{
				CSharpEmitter.WriteNestedRest(code, pair, "p", _labels++.ToString(System.Globalization.CultureInfo.InvariantCulture),
				[
					"if (text.Length > furthest) furthest = text.Length;",
					.. recordsRunOut && _lookingAhead == 0 ? (string[])[$"if (mark{mark} > ranOut) ranOut = mark{mark};"] : [],
					.. Restored($"mark{mark}"),
					$"goto {fail};",
				], starves);
			}

			Unmark();
		}

		void EmitRepeat(Writer code, Node.Repeat repeat, string fail)
		{
			var (body, min, max) = repeat;

			// A run that stops only at one of a few characters is a search for them, as the
			// engine's and the reader's are (Machine.EmitSearch): a field's value in FIX, a
			// string's body.
			if (max is null && stops?.Invoke(body) is { } stop)
			{
				var from  = $"from{_labels}";
				var found = $"found{_labels++}";

				if (min > 0)
					code.Line($"var {from} = p;");

				code.Line(
					$"var {found} = " + (stop.Length switch
					{
						1    => $"global::System.MemoryExtensions.IndexOf(text.Slice(p), {CSharpEmitter.Char(stop[0])});",
						<= 3 => $"global::System.MemoryExtensions.IndexOfAny(text.Slice(p), {string.Join(", ", stop.Select(CSharpEmitter.Char))});",
						_    => $"global::System.MemoryExtensions.IndexOfAny(text.Slice(p), global::System.MemoryExtensions.AsSpan({CSharpEmitter.Quoted(new string(stop))}));",
					}));
				// Where the scanner has to say that it ran into the end, it says so as the loop did:
				// a search that finds nothing stops at the end, and the loop raised nothing else.
				code.Line($"p = {found} < 0 ? text.Length : p + {found};");

				// A run that reads to the end inside a look stops there for want of input, and what the look
				// makes of it — a run short of its fewest, a part after it refused — is an answer only the end of
				// the input gives.
				if (Inside)
					code.Line($"if ({found} < 0) failure.Starved = true;");

				// Short of the least, the run read characters it now gives back: what is tried
				// next begins where the run did.
				if (min > 1 && GivesBackTo(fail))
				{
					code.Line($"if (p - {from} < {min})");

					using (code.Block(""))
					{
						code.Line("if (p > furthest) furthest = p;");
						Restore(code, from);
						code.Line($"goto {fail};");
					}
				}
				else if (min > 0)
					code.Line($"if (p - {from} < {min}) goto {fail};");

				return;
			}
			var loop    = $"L{_labels++}_turn";
			var done    = $"L{_labels++}_done";
			var counted = min > 0 || max is not null;
			var turn    = counted ? _turns++ : -1;

			// A run that needs two turns or more can fail after reading some: `'b'{2}` on `by`
			// reads the `b`, and whatever is tried next has to begin where the run began. Where
			// it fails into a sequence's own way back, that puts the position further back still.
			var mark = min > 1 && GivesBackTo(fail) ? Mark() : -1;

			if (mark >= 0)
				code.Line($"mark{mark} = p;");

			if (counted)
				code.Line($"turns{turn} = 0;");

			code.Line($"{loop}:");

			// Every turn begins past the turns that read one character of the class alone, after an escape as at
			// the start.
			if (max is null && through?.Invoke(body) is { Through: { } passed } until)
				EmitThrough(code, passed, until.Longest, counted ? $"turns{turn}" : null);

			if (max is { } limit)
				code.Line($"if (turns{turn} >= {limit}) goto {done};");

			var buffer = new Writer(0);

			_exits.Add(done);
			Emit(buffer, body, done);

			var written = buffer.ToString();
			var quietly = written.Contains($"goto {done}_q;", StringComparison.Ordinal);

			code.Write(written);

			if (counted)
				code.Line($"turns{turn}++;");

			code.Line($"goto {loop};");

			// A turn refused by a look (Quiet) ends the loop as any refused turn does, but short of
			// the fewest turns it goes on refusing quietly: how far the scan got is not raised here
			// nor on the way back it fails into, as the readers record nothing a look refused.
			var past = quietly ? $"L{_labels++}_past" : null;

			if (quietly)
			{
				code.Line($"{done}_q:");

				if (min > 0)
				{
					code.Line($"if (turns{turn} < {min})");

					using (code.Block(""))
					{
						if (mark >= 0)
							Restore(code, $"mark{mark}");

						code.Line($"goto {Quiet(fail)};");
					}
				}

				code.Line($"goto {past};");
			}

			code.Line($"{done}:");

			if (mark >= 0)
			{
				code.Line($"if (turns{turn} < {min})");

				using (code.Block(""))
				{
					code.Line("if (p > furthest) furthest = p;");
					Restore(code, $"mark{mark}");
					code.Line($"goto {fail};");
				}

				Unmark();
			}
			else if (min > 0)
				code.Line($"if (turns{turn} < {min}) goto {fail};");
			else
				code.Line(";");

			if (quietly)
				code.Line($"{past}: ;");
		}

		/// <summary>
		/// Moves <c>p</c> past the turns of a repetition that each read one character of <paramref name="passed"/>
		/// and nothing else (Machine.ThroughTurns), as the readers do: to the first character outside it, or to
		/// the end of the input, or, where an alternative tried before holds a literal of more than one character,
		/// to where that literal would no longer fit. The loop after it reads on from there as it always did.
		/// </summary>
		/// <remarks>
		/// At such a character every alternative tried before the one that reads it refuses at its first item,
		/// having read nothing, and so raises nothing on how far the scan got; and none after it is tried. A turn
		/// there leaves nothing but the position, which is all a scan keeps.
		/// </remarks>
		/// <param name="turns">A count of turns to add the passed-over ones to, or null.</param>
		void EmitThrough(Writer code, IReadOnlyList<CharRange> passed, int longest, string? turns)
		{
			var test  = ranges(passed);
			var from  = $"through{_labels}";
			var end   = $"throughEnd{_labels++}";
			var room  = longest > 1 ? $"p < {end}" : "(uint)p < (uint)text.Length";

			_character = true;

			if (longest > 1)
				code.Line($"var {end} = text.Length - {longest - 1};");

			if (turns is not null)
				code.Line($"var {from} = p;");

			code.Line($"while ({room})");

			using (code.Block(""))
			{
				code.Line("c = text[p];");
				code.Line($"if (!({test})) break;");
				code.Line("p++;");
			}

			if (turns is not null)
				code.Line($"{turns} += p - {from};");
		}

		/// <summary>
		/// <c>(?!X &amp; …)* &amp; …</c>: run turns until the guard holds, and never
		/// fail — where the scan stops is for what follows to judge.
		/// </summary>
		void EmitGuardedScan(Writer code, Node.Repeat repeat)
		{
			var loop = $"L{_labels++}_scan";
			var done = $"L{_labels++}_done";

			code.Line($"{loop}:");
			Emit(code, repeat.Body, done);
			code.Line($"goto {loop};");
			code.Line($"{done}: ;");
		}

		/// <summary>
		/// <c>(?!L &amp; any)* &amp; L</c> — the two parts together, as the search they
		/// are: find the first <c>L</c>, and take it.
		/// </summary>
		/// <remarks>
		/// <para>
		/// Written out, the pair reads the delimiter twice at every position: once as the
		/// guard, refusing the turn, and once more as the literal after the loop, where
		/// the turn that refused already proved it. Between them the machinery of a turn
		/// — a mark taken, a rewind, a character consumed — runs per character of the
		/// comment, string, or section this is scanning through.
		/// </para>
		/// <para>
		/// What the pair means is one search, and the runtime's own is vectorized where
		/// this loop could not be. The semantics carried over exactly: found is the first
		/// occurrence, which is where the guard would first have held; not found is the
		/// literal failing after a scan to the end, which is the pair failing.
		/// </para>
		/// <para>
		/// Where the turn is <c>?!L &amp; [^ S]</c>, the turns stop at a character of <c>S</c> as
		/// well, where the turn's own item refuses: the loop ends there and <c>L</c> after it fails,
		/// unless <c>L</c> begins there. So the pair is the first <c>L</c> where no character of
		/// <c>S</c> stands before it, and two searches: one for <c>L</c>, and one for <c>S</c> in what
		/// it passed over, or in all of the rest where there is no <c>L</c>. A character of <c>S</c>
		/// where <c>L</c> begins is not before it, which is right when <c>L</c> begins with a
		/// character of <c>S</c>. A refusal reaches where the loop stopped, as the loop's does.
		/// </para>
		/// </remarks>
		void EmitScanUntil(Writer code, string delimiter, char[] except, string fail)
		{
			var found = $"found{_founds++}";

			code.Line(
				$"var {found} = global::System.MemoryExtensions.IndexOf(text.Slice(p), " +
				$"{Spanned(delimiter)});");

			// Not found is the loop reading to the end and the literal after it running out there.
			if (except.Length == 0)
			{
				code.Line(_lookingAhead == 0
					? $"if ({found} < 0) {{ if (text.Length > furthest) furthest = text.Length; goto {fail}; }}"
					: $"if ({found} < 0) {RanOut(fail)}");
				code.Line($"p += {found} + {delimiter.Length};");

				return;
			}

			// Where the loop ends short of L, its last turn refused there and so did L after it: the
			// furthest the scanner reached is that place, a character of S or the end, as the loop's
			// own refusals record it. The turns before it refused nothing a scanner records.
			var stop   = $"stop{_founds - 1}";
			var within = $"{found} < 0 ? text.Slice(p) : text.Slice(p, {found})";

			code.Line($"var {stop} = " + (except.Length switch
			{
				1    => $"global::System.MemoryExtensions.IndexOf({within}, {CSharpEmitter.Char(except[0])});",
				<= 3 => $"global::System.MemoryExtensions.IndexOfAny({within}, {string.Join(", ", except.Select(CSharpEmitter.Char))});",
				_    => $"global::System.MemoryExtensions.IndexOfAny({within}, global::System.MemoryExtensions.AsSpan({CSharpEmitter.Quoted(new string(except))}));",
			}));
			//
			// At the character of S the loop stops at, L is read and refused: past what of it agrees
			// there, which is the end where the input ends inside it. Not inside a look, as above.
			if (_lookingAhead == 0)
			{
				code.Line($"if ({stop} >= 0)");

				using (code.Block(""))
				{
					code.Line($"var reached = p + {stop};");
					Machine.ReachLadder(code, delimiter, false, "reached", "text[reached]", "(uint)reached < (uint)text.Length");
					code.Line("if (reached > furthest) furthest = reached;");
					code.Line($"goto {fail};");
				}

				code.Line($"if ({found} < 0) {{ if (text.Length > furthest) furthest = text.Length; goto {fail}; }}");
			}
			else
			{
				// Where the turn stops at a character of S, L is refused there, which the end of the text can do
				// by cutting it: say so where it does not fit before the end.
				code.Line(Inside
					? $"if ({stop} >= 0) {{ if (text.Length - (p + {stop}) < {delimiter.Length}) failure.Starved = true; goto {fail}; }}"
					: $"if ({stop} >= 0) goto {fail};");
				code.Line($"if ({found} < 0) {RanOut(fail)}");
			}

			code.Line($"p += {found} + {delimiter.Length};");
		}

		int _founds;

		/// <summary>
		/// The one character test that stands for a whole choice, or null where the
		/// alternatives do not all have to begin with one.
		/// </summary>
		FirstSets.First? Front(IReadOnlyList<Node> alternatives)
		{
			var union = FirstSets.First.None;

			foreach (var alternative in alternatives)
			{
				if (FirstSets.Nullable(alternative, graph))
					return null;

				union = union.Or(FirstSets.Of(alternative, graph));
			}

			return union;
		}

		string? FrontTest(IReadOnlyList<Node> alternatives)
		{
			return Front(alternatives) is { Anything: false, Nothing: false, Ends: false } union &&
			union.Ranges.Count is > 0 and <= Emitted
				? ranges(union.Ranges)
				: null;
		}

		int Mark()
		{
			var mark = _marks++;

			_deepestMark = Math.Max(_deepestMark, _marks);

			return mark;
		}

		void Unmark()
		{
			_marks--;
		}

		/// <summary>
		/// The jump threading the emission cannot do for itself: a jump to a label whose
		/// whole block is another jump goes where that jump goes, a jump to the label it
		/// falls into anyway disappears, and a label nothing jumps to any more goes with
		/// it. Emission is compositional — a choice does not know its taken-exit falls
		/// straight into the loop's own back-edge — so the seams it leaves are threaded
		/// here, over the finished text, where following a chain is following lines.
		/// </summary>
		internal static string Threaded(string written)
		{
			var lines = new List<string>(written.Split('\n'));

			for (var i = 0; i < lines.Count; i++)
				lines[i] = lines[i].TrimEnd('\r');

			// The line each label is first written on. Threading rewrites the jumps and never a
			// label, so it stays true while they are threaded; looked up rather than searched for,
			// since a scanner holds a label and a jump for every part, and searching the lines for
			// every jump made a large scanner quadratic in its length.
			var labelled = new Dictionary<string, int>(StringComparer.Ordinal);

			for (var i = 0; i < lines.Count; i++)
				if (IsLabel(lines[i], out var name, out _) && !labelled.ContainsKey(name))
					labelled[name] = i;

			// Where each label resolves: past empty statements and other labels, and
			// through an unconditional jump, to the label whose block does something.
			// A loop rather than a call per jump, so a long run of jumps is not a deep stack.
			string Resolve(string label)
			{
				var walked = new HashSet<string>(StringComparer.Ordinal);

				while (walked.Add(label) && labelled.TryGetValue(label, out var i))
				{
					IsLabel(lines[i], out _, out var rest);

					var first = rest.Trim();

					for (var j = i + 1; first.Length == 0 || first == ";"; j++)
					{
						if (j >= lines.Count)
							return label;

						first = IsLabel(lines[j], out _, out var beyond)
							? beyond.Trim()
							: lines[j].Trim();
					}

					if (!first.StartsWith("goto ", StringComparison.Ordinal) ||
						!first.EndsWith(";", StringComparison.Ordinal))
						return label;

					label = first["goto ".Length..^1].Trim();
				}

				return label;
			}

			// Thread every jump to where its target resolves.
			for (var i = 0; i < lines.Count; i++)
			{
				var trimmed = lines[i].Trim();

				if (!trimmed.StartsWith("goto ", StringComparison.Ordinal) ||
					!trimmed.EndsWith(";", StringComparison.Ordinal))
					continue;

				var target   = trimmed["goto ".Length..^1].Trim();
				var resolved = Resolve(target);

				if (resolved != target)
					lines[i] = lines[i].Replace($"goto {target};", $"goto {resolved};");
			}

			for (var pass = 0; pass < 2; pass++)
			{
			// A jump to the label it falls into anyway says nothing.
			for (var i = 0; i < lines.Count; i++)
			{
				var trimmed = lines[i].Trim();

				if (!trimmed.StartsWith("goto ", StringComparison.Ordinal) ||
					!trimmed.EndsWith(";", StringComparison.Ordinal))
					continue;

				var target = trimmed["goto ".Length..^1].Trim();

				for (var j = i + 1; j < lines.Count; j++)
				{
					var next = lines[j].Trim();

					if (next.Length == 0 || next == ";")
						continue;

					if (IsLabel(lines[j], out var name, out var rest))
					{
						if (name == target)
						{
							lines[i] = "";

							break;
						}

						if (string.IsNullOrWhiteSpace(rest) || rest.Trim() == ";")
							continue;
					}

					break;
				}
			}

			// A label nothing jumps to goes, and takes its empty statement with it.
			var referenced = new HashSet<string>(StringComparer.Ordinal);

			foreach (var line in lines)
			{
				var at = 0;

				while ((at = line.IndexOf("goto ", at, StringComparison.Ordinal)) >= 0)
				{
					var end = line.IndexOf(';', at);

					if (end < 0)
						break;

					referenced.Add(line[(at + "goto ".Length)..end].Trim());
					at = end + 1;
				}
			}

			for (var i = 0; i < lines.Count; i++)
				if (IsLabel(lines[i], out var name, out var rest) &&
					name != "Refuse" &&
					!referenced.Contains(name))
					lines[i] = string.IsNullOrWhiteSpace(rest) || rest.Trim() == ";" ? "" : rest;

			// A jump right after an unconditional jump, with no label between, is dead —
			// the seam a removed label leaves behind — and unreachable code is a warning
			// in somebody else's build. A jump that is the branch of a two-line `if` is
			// conditional, whatever its own line says.
			var falling   = true;
			var dependent = false;

			for (var i = 0; i < lines.Count; i++)
			{
				var trimmed = lines[i].Trim();

				if (trimmed.Length == 0 || trimmed == ";")
					continue;

				if (IsLabel(lines[i], out _, out var rest) &&
					(string.IsNullOrWhiteSpace(rest) || rest.Trim() == ";"))
				{
					falling = true;

					continue;
				}

				if (dependent)
				{
					dependent = false;
					falling   = true;

					continue;
				}

				if (trimmed.StartsWith("if ", StringComparison.Ordinal) &&
					!trimmed.EndsWith(";", StringComparison.Ordinal))
				{
					dependent = true;
					falling   = true;

					continue;
				}

				if (!falling && trimmed.StartsWith("goto ", StringComparison.Ordinal) &&
					trimmed.EndsWith(";", StringComparison.Ordinal))
				{
					lines[i] = "";

					continue;
				}

				falling = !trimmed.StartsWith("goto ", StringComparison.Ordinal) &&
					!trimmed.StartsWith("return ", StringComparison.Ordinal);
			}

			}

			var kept = new List<string>(lines.Count);

			foreach (var line in lines)
				if (line.Length > 0)
					kept.Add(line);

			return string.Join("\r\n", kept) + "\r\n";
		}

		internal static bool IsLabel(string line, out string name, out string rest)
		{
			name = "";
			rest = "";

			var trimmed = line.TrimStart('\t', ' ');
			var colon   = trimmed.IndexOf(':');

			if (colon <= 0 || trimmed.Contains("goto ", StringComparison.Ordinal) &&
				trimmed.IndexOf("goto ", StringComparison.Ordinal) < colon)
				return false;

			// `global::System` is a name, not a label: a label's colon stands alone.
			if (colon + 1 < trimmed.Length && trimmed[colon + 1] == ':')
				return false;

			var candidate = trimmed[..colon];

			foreach (var symbol in candidate)
				if (!char.IsLetterOrDigit(symbol) && symbol != '_')
					return false;

			// `case 3:` is a label to C# but not to this pass; nothing here emits
			// switches, and a name that is a keyword or starts with a digit is not ours.
			if (candidate.Length == 0 || char.IsDigit(candidate[0]) || candidate == "default")
				return false;

			name = candidate;
			rest = trimmed[(colon + 1)..];

			return true;
		}
	}
}
