using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Plan;

namespace DotGram.Grammar.Emit;

/// <summary>
/// A single threaded automaton for a whole recognition graph. Rules are shared label
/// blocks, not C# calls; a call records its continuation in the parser arena.
/// </summary>
sealed partial class Machine
{
	/// <summary>What this machine is built for (<see cref="MachineSettings"/>), read where it is needed.</summary>
	readonly MachineSettings _settings;

	public bool BufferedInput    => _settings.BufferedInput;
	public bool BufferedBytes    => _settings.BufferedBytes;
	public bool BorrowedCaptures => _settings.BufferedBytes || _settings.SpanCaptures && !_ownText;

	/// <summary>Whether the members being written are a type the grammar generates holds, whose text is a string where the rest is a span.</summary>
	bool _ownText;

	/// <summary>
	/// Where text captures are spans, what the type the grammar generates for a rule holds of them is strings: the members of a
	/// rule that has no construction of its own are read as strings, and handed to it as they are.
	/// </summary>
	/// <remarks>Over bytes there is no string to hold, and a type that holds text is refused.</remarks>
	internal IDisposable OwnText(bool own)
	{
		var previous = _ownText;

		_ownText = own && !_settings.BufferedBytes;

		return new Restore(() => _ownText = previous);
	}

	sealed class Restore(Action action) : IDisposable
	{
		public void Dispose()
		{
			action();
		}
	}

	/// <summary>Whether a run of text a rule gathers is joined as a string, where captures are spans.</summary>
	internal bool JoinsText => _settings.SpanCaptures && !_settings.BufferedBytes && _ownText;

	/// <summary>Set once a run of text was joined as a string where captures are spans, which asks for the method that does it.</summary>
	internal bool JoinedText { get; set; }

	/// <summary>
	/// Whether this machine reads bytes the caller already holds, whole (D7), and nothing that
	/// streams: there is no window to let go of, so what keeps a stream on the engine does not
	/// keep this. Set by the buffered emitter on the machine it makes for the memory entries.
	/// </summary>
	public bool InPlace => _settings.InPlace;

	/// <summary>Whether a machine of its own reads this publication's memory entries (<see cref="InPlace"/>).</summary>
	public bool MemoryElsewhere { get; set; }

	/// <summary>Whether some reading of this machine records no failure, so every place that records asks first.</summary>
	/// <remarks>
	/// A reading whose failure nothing reads — a `find` trying each start, the lexer measuring
	/// or valuing a token again — is handed a quiet <c>Failure</c>, and recording is skipped
	/// rather than done and thrown away. A machine no such reading reaches is written as it
	/// always was.
	/// </remarks>
	public bool Quiets => _settings.Quiets;

	/// <summary>
	/// Whether the reader by methods records each refusal by the place of the grammar that made it, into the recorder
	/// every reading that records carries, and says a refusal by the one rule for what it names: what each place names,
	/// once, in the order of the places. Where it does not, it records the sets of old, and says them as they tie.
	/// </summary>
	/// <remarks>
	/// Not in a grammar that recovers: a recovering turn is told what its element wanted from those sets, and the whole
	/// grammar keeps them until the turn is told it from the recorder.
	/// </remarks>
	internal bool SaysByRule => _settings.Said is not null && _graph.Recoveries.Count == 0;

	/// <summary>The tables a reader that says refusals by the rule records into (<see cref="SaysByRule"/>).</summary>
	internal SaidTables SaidPlaces
	{
		get
		{
			var said = _settings.Said ?? throw new InvalidOperationException("A machine that records the sets of old has no refusal tables.");

			said.Facts ??= RefusalPlaces();

			return said;
		}
	}

	/// <summary>
	/// Whether the quiet reading writes down how far it got, for the reading that records after it
	/// to try no turn behind a shut door below there (<c>Failure.Doors</c>).
	/// </summary>
	/// <remarks>
	/// A turn tried behind a shut door refuses where it stands, and a refusal recorded below the
	/// furthest one is wiped when the furthest moves on — so a turn below where the quiet reading
	/// got, which the reading that records gets at least as far as, would say nothing that lasts.
	/// Not in a trace build, whose sink is told every reading as it was: a machine written into
	/// one is told so (<c>CSharpEmitter</c>), as the failure it shares has no place for it there.
	/// </remarks>
	internal bool KeepsDoors => _settings.KeepsDoors ?? (Quiets && Tracing is null);

	string CaptureSpanType => $"global::System.ReadOnlySpan<{CaptureElement}>";

	/// <summary>What a borrowed capture is a span of: the input's own element.</summary>
	internal string CaptureElement => BufferedBytes ? "byte" : "char";
	string EmptyCapture => BorrowedCaptures ? $"default({CaptureSpanType})" : "string.Empty";

	// A first conservative release proof: one source-independent, deterministic rule.
	// Silent proves that its repetitions cannot be shortened by the continuation.
	// More general graphs keep input until their outstanding obligations are tracked —
	// a look behind and a binding among them, which the list of nodes below leaves out:
	// a reference compares with text bound earlier, which the window has to keep.
	internal bool CanReleaseBuffered
	{
		get
		{
			if (!BufferedInput || _settings.BufferedFind || _rules.Count != 1 || _textCaptures.Count != 0)
				return false;

			if (_factories.Values.SelectMany(factories => factories).Any(factory => CSharpEmitter.WantsText(_graph, factory)))
				return false;

			var rule = _rules.First();

			if (!_graph.Types.ContainsKey(rule))
				return false;

			var body = _graph.Bodies[rule];

			while (body is Node.Construct construct)
			{
				if (construct.How is Construction.Expression expression &&
					(CSharpEmitter.Uses(_graph, expression.Text, "parserLine") ||
					 CSharpEmitter.Uses(_graph, expression.Text, "parserColumn") ||
					 CSharpEmitter.Uses(_graph, expression.Text, "parserInput")))
					return false;
				body = construct.Body;
			}

			// A synchronization is read as the body is: a keyword in one looks behind.
			return NodeWalk.Reading(body, _graph).All(node => node is
				Node.Empty or Node.Literal or Node.Element or Node.Sequence or Node.Repeat) &&
				Silent(body, FollowSets.Continuation.End);
		}
	}

	internal string InputType => BufferedBytes ? "BufferedBytes_DotGram" : BufferedInput ? "BufferedText_DotGram" : "global::System.ReadOnlySpan<char>";

	string ReadAt(string position)
	{
		return BufferedInput ? $"text.Get({position})" : $"text[{position}]";
	}

	// What the reader asks of its text, spelled for the text it holds: a span, as always, or a
	// buffer that reads on as it is asked (docs/internal/design/fix-reader-buffered-2026-09-18.md). Over a
	// span each is exactly what the reader wrote before it asked through these.

	/// <summary>Whether <paramref name="position"/> is past the end of the input; where a window feeds the
	/// machine, saying on that side that it ran out (<see cref="Ran"/>).</summary>
	string Past(string position)
	{
		return Ran(RawPast(position));
	}

	/// <summary>Whether <paramref name="position"/> holds a character of the input; where a window feeds
	/// the machine, saying on the other side that it ran out (<see cref="Ran"/>).</summary>
	string Within(string position)
	{
		return GoesOn(RawWithin(position));
	}

	/// <summary>
	/// <see cref="Past"/> as asked by a walk that measures how far a literal agrees, which says nothing
	/// itself: what refuses on its answer says whether it ran out. And by the reader by methods, which
	/// never reads a window.
	/// </summary>
	internal string RawPast(string position)
	{
		return BufferedInput ? $"!text.Ensure({position}, 1)" : $"(uint){position} >= (uint)text.Length";
	}

	/// <summary><see cref="Within"/> as asked by a walk or by the reader by methods (<see cref="RawPast"/>).</summary>
	internal string RawWithin(string position)
	{
		return BufferedInput ? $"text.Ensure({position}, 1)" : $"(uint){position} < (uint)text.Length";
	}

	/// <summary>Whether a window may feed this machine, so that what it reads ends where the window does.</summary>
	bool Windowed => _settings.Starves;

	/// <summary>
	/// A test that is true where the text ends — past it, short of room — made to say so where a window
	/// feeds the machine: the assignment is an expression whose value is true, read only on the side where
	/// the end was met, so the test reads as it did where it is false.
	/// </summary>
	/// <remarks>
	/// Every test of the end the machine writes goes through this or <see cref="GoesOn"/>, and nothing is
	/// left to the site to remember: the end of a window is never an answer (WindowEdgeTests holds the
	/// emitted code to it). What the end then means, the driver decides — it reads the element again
	/// with more of the input unless the window has ended.
	/// </remarks>
	string Ran(string ended)
	{
		return Windowed ? $"({ended} && (failure.Starved = true))" : ended;
	}

	/// <summary><see cref="Ran"/> for a test that is true where the text goes on.</summary>
	string GoesOn(string goesOn)
	{
		return Windowed ? $"({goesOn} || !(failure.Starved = true))" : goesOn;
	}

	/// <summary>Whether fewer than <paramref name="count"/> characters remain from <c>p</c>, for a literal.</summary>
	/// <param name="literal">
	/// The literal the room is for, where it is one: over a buffer, a character already held that
	/// cannot be the literal's answers without asking the source for the rest (<see cref="BufferedRoom"/>).
	/// </param>
	string LacksRoom(int count, string? literal = null, bool fold = false)
	{
		return BufferedInput ? "!" + BufferedRoom(count, literal, fold) : $"(uint)(p + {count}) > (uint)text.Length";
	}

	/// <summary>
	/// Over a buffer, whether <paramref name="count"/> more can be read from <c>p</c>; for a literal
	/// of more than one character, read on only while what is held agrees with it.
	/// </summary>
	/// <remarks>
	/// A live source hands over what it has and blocks until there is more. Room asked for a whole
	/// literal before any of it was compared waited, over a source that had handed over <c>X</c>,
	/// for the two more characters of <c>"abc"</c> that the answer did not need. Held characters are
	/// compared first, and where one cannot be the literal's nothing more is read: held whole, the
	/// literal has its room and is refused by the comparison after it, as before; held in part, it
	/// has none, as where the input ends inside it, and the walk of that refusal stops at the same
	/// character. Where every character held agrees, the room is read for as before.
	/// </remarks>
	string BufferedRoom(int count, string? literal, bool fold)
	{
		if (literal is not { Length: > 1 } || literal.Length != count)
			return $"text.Ensure(p, {count})";

		RoomsLiterals = true;

		return $"text.Ensure(p, {Quoted(literal)}, {(fold ? "true" : "false")})";
	}

	/// <summary>Whether a room was asked for a literal (<see cref="BufferedRoom"/>), which the buffer then carries.</summary>
	public bool RoomsLiterals { get; private set; }

	/// <summary>Whether input remains at <paramref name="position"/>, which a whole reading refuses.</summary>
	string NotAtEnd(string position)
	{
		return BufferedInput ? $"text.Peek({position}, out _)" : $"{position} != text.Length";
	}

	/// <summary>
	/// Writes <c>var <paramref name="into"/> = …;</c>: the position of the first of
	/// <paramref name="stops"/> at or after <paramref name="from"/>, or -1 where the input ends
	/// before one.
	/// </summary>
	/// <remarks>
	/// A search, where the runtime has a vectorized one, for what would otherwise be read a
	/// character at a time: a field's value up to its separator, a broken element up to the
	/// sync. One to five stops; more is a class, and a class is read. What it answers is a
	/// position, never a span (the span contract at <see cref="Cut"/>).
	/// </remarks>
	/// <param name="length">How much of the input from <paramref name="from"/> to search, or null for
	/// the rest of it; over a span only.</param>
	void EmitSearch(Writer writer, string into, string from, IReadOnlyList<char> stops, string? length = null)
	{
		// The buffer searches what it holds and reads on a block at a time, so the answer is
		// already a position.
		if (BufferedInput)
		{
			var each = BufferedBytes ? stops.Select(static stop => "(byte)" + CSharpEmitter.Char(stop)) : stops.Select(CSharpEmitter.Char);
			var set  = stops.Count <= 3 ? string.Join(", ", each)
				: BufferedBytes ? $"new byte[] {{ {string.Join(", ", each)} }}"
				: $"global::System.MemoryExtensions.AsSpan({Quoted(new string([.. stops]))})";

			writer.Line($"var {into} = text.IndexOf({from}, {set});");

			return;
		}

		var span = length is null ? $"text.Slice({from})" : $"text.Slice({from}, {length})";
		var call = stops.Count switch
		{
			1     => $"global::System.MemoryExtensions.IndexOf({span}, {CSharpEmitter.Char(stops[0])})",
			<= 3  => $"global::System.MemoryExtensions.IndexOfAny({span}, {string.Join(", ", stops.Select(CSharpEmitter.Char))})",
			_     => $"global::System.MemoryExtensions.IndexOfAny({span}, global::System.MemoryExtensions.AsSpan({Quoted(new string([.. stops]))}))",
		};

		writer.Line($"var {into}Found = {call};");
		writer.Line($"var {into} = {into}Found < 0 ? -1 : {from} + {into}Found;");
	}

	/// <summary>Where the input ended, once a search or a bounds test has found that it did.</summary>
	string EndOfInput =>
		BufferedInput ? "text.End" : "text.Length";

	/// <summary>The text between two positions, for use at once: over a buffer it lives until the next read.</summary>
	string Slice(string from, string to)
	{
		return $"text.Slice({from}, {to} - {from})";
	}

	const int Return = 0;
	const int Accept = 1;
	const int Fail   = 2;
	const int First  = 3;

	readonly RecognitionGraph _graph;
	readonly ResultTypes _results;

	/// <summary>Whether a repetition is a fold's loop (§4.3) rather than one the author wrote.</summary>
	/// <remarks>
	/// Asked by reference: a node is a record, two of them are equal where they say the same
	/// thing, and what matters here is whether this very repetition is the one the fold made.
	/// A grammar has a handful of folds, so the walk is cheaper than the set it would fill.
	/// </remarks>
	internal bool IsFoldLoop(Node node)
	{
		foreach (var fold in _graph.Folds.Values)
			if (ReferenceEquals(fold.Loop, node))
				return true;

		return false;
	}

	/// <summary>The types this machine builds, for whoever renders a way into it.</summary>
	public ResultTypes Results =>        _results;
	readonly List<Writer>                _states = [];
	readonly Dictionary<RuleSymbol,int>  _entries = [];
	readonly Dictionary<RuleSymbol,int>  _ruleIds = [];
	readonly Dictionary<RuleSymbol,int>  _captureOffsets = [];
	readonly Dictionary<Node,int>        _captureSlots = new(NodeIdentity.Instance);

	/// <summary>The rule whose value each slot holds, or null where it holds text.</summary>
	readonly Dictionary<int,RuleSymbol?> _slotRules = [];
	readonly Dictionary<Node,RuleSymbol> _owners = new(NodeIdentity.Instance);
	readonly HashSet<int>                _textCaptures = [];

	/// <summary>
	/// The text captures whose start cannot be held in a variable.
	/// </summary>
	/// <remarks>
	/// A capture records where it began at its opening and where it ended at its close, and
	/// a variable between the two is right for as long as nothing opens the same capture in
	/// between. A rule that can reach itself does exactly that: the inner opening overwrites
	/// the outer's start, and — the half that a variable can never get right — a failed
	/// inner attempt leaves its start behind, because backtracking restores the arena and
	/// nothing else. The outer then closes with a start from a position the parse has
	/// already given back, and its span comes back with its end before its beginning.
	/// </remarks>
	readonly HashSet<int> _nestedCaptures = [];

	/// <summary>
	/// The text captures a repetition repeats, whose value is the turns joined.
	/// </summary>
	/// <remarks>
	/// §10: repeated text is the text joined. Where the turns happen to be adjacent the
	/// join is also the span from the first start to the last end, and that is the shape
	/// <see cref="GrammarNormalizer.HoistTextCaptures"/> proves before lifting a capture
	/// out of its repetition — but a capture it left inside one has whatever else the
	/// loop's body matched standing between the turns, and there the span is longer than
	/// the text. Both are handled at once: the pieces are measured while they are
	/// collected, and the span is taken only where the measurements say it tiles.
	/// </remarks>
	readonly HashSet<int> _repeatedCaptures = [];

	/// <summary>The machine-wide slot each binding is recorded in (<see cref="CompileBind"/>).</summary>
	readonly Dictionary<TextBinding,int> _bindingSlots = [];

	/// <summary>The bindings a reference or a count of this machine reads.</summary>
	readonly HashSet<TextBinding> _bindingsRead = [];

	/// <summary>
	/// The repeated captures whose pieces can overlap, which are those of a positive lookahead: see
	/// <see cref="Overlaps"/>.
	/// </summary>
	readonly HashSet<int>                                  _overlappingCaptures = [];
	readonly Dictionary<RuleSymbol,IReadOnlyList<Factory>> _factories = [];
	readonly Dictionary<Node,int>                          _constructs = new(NodeIdentity.Instance);
	readonly Dictionary<Node,RecoveryPlan>                 _recoveries = new(NodeIdentity.Instance);
	readonly List<RecoveryPlan>                            _recoveryPlans = [];
	readonly Dictionary<RuleSymbol,int>                    _wholeEntries = [];

	/// <summary>The entry a reading that begins where it is told uses: the trivia there, then the rule (§6.3).</summary>
	readonly Dictionary<RuleSymbol,int>                    _leadEntries = [];
	readonly List<string>                                  _extra = [];

	/// <summary>The sets of the parser class this machine writes into, which number and write them.</summary>
	readonly ExpectedSets                                  _expectedSets;

	/// <summary>Whether the sets are this machine's alone, and so written among its <see cref="Extras"/>.</summary>
	readonly bool                                          _ownsExpectedSets;

	/// <summary>
	/// The calls something actually wrote into a state, for every machine of the class; while the
	/// readers are settled ahead of printing, this machine's own until they are numbered
	/// (<see cref="SettleAhead"/>).
	/// </summary>
	HashSet<string>                                        _expectedUsed;

	/// <summary>The proofs that a choice or a repetition of the readers writes no way (<see cref="WriteProofs"/>).</summary>
	readonly WriteProofs                                   _proofs;

	/// <summary>
	/// What the readers decided about writing a way, place by place, as the first pass over the rules
	/// found it; what the printing pass reads once the machine is planned (<see cref="MachinePlan.Writes"/>).
	/// </summary>
	internal WriteDecisions Writes { get; } = new();

	/// <summary>
	/// What each place of the readers records where it refuses, as the first pass over the rules found
	/// it; what the printing pass reads once the machine is planned (<see cref="MachinePlan.Sites"/>).
	/// </summary>
	internal RecordSites RefusalSites { get; } = new();

	/// <summary>
	/// What the readers print that is C# alone — set numbers, how a test is spelled, the order of
	/// tables, names — as the first pass over the rules and the numbering of its sets found it; what the
	/// printing pass reads once the machine is planned (<see cref="MachinePlan.Ledger"/>).
	/// </summary>
	internal CSharpLedger Ledger { get; } = new();

	/// <summary>Where the readers stand with <see cref="Ledger"/>.</summary>
	enum LedgerUse
	{
		/// <summary>Not asked: the machine is no reader, or its readers are not settled yet.</summary>
		None,

		/// <summary>Settled ahead of printing: what is decided is held.</summary>
		Filling,

		/// <summary>Printed: what is decided is read from what is held.</summary>
		Printing,
	}

	LedgerUse _ledgerUse;

	/// <summary>One call per distinct set, so the same list is not numbered twice.</summary>
	readonly Dictionary<string,string>                     _expectedByItems = new(StringComparer.Ordinal);


	/// <summary>The character classes read from a table rather than written out.</summary>
	readonly List<(string Name,string Declaration)>        _classes = [];

	/// <summary>The same set of ranges asked for twice is the same table.</summary>
	readonly Dictionary<string,string>                     _classesByRanges = new(StringComparer.Ordinal);

	readonly HashSet<string>                               _classesUsed = [];

	int  _classCount;
	bool _usesChar;

	/// <summary>
	/// Whether any state the layout kept reads <c>c</c> — asked of the written bodies
	/// rather than of the compile-time flag, because compilation sets the flag for states
	/// the layout may then drop, and a variable declared for dropped states is a compiler
	/// warning in somebody else's build. Found by the differential fuzzer, as a grammar
	/// whose generated parser did not compile clean.
	/// </summary>
	bool UsesChar
	{
		get
		{
			if (!_usesChar)
				return false;

			foreach (var index in _order)
				if (_bodies[index].Contains("c = text[", StringComparison.Ordinal) ||
					_bodies[index].Contains("c = text.Get(", StringComparison.Ordinal) ||
					_bodies[index].Contains("c = (char)text.Get(", StringComparison.Ordinal) ||
					_bodies[index].Contains("c == ", StringComparison.Ordinal))
					return true;

			return false;
		}
	}
	bool _usesRuns;
	bool _usesCompleted;
	bool _usesDead;
	readonly List<(int Depth, int State)> _turns = [];

	/// <summary>
	/// The turns of <see cref="_turns"/> that a lexeme's door keeps (<see cref="CompileNaming"/>), and no loop, each with the
	/// door that reads it.
	/// </summary>
	readonly Dictionary<(int Depth, int State), int> _namingTurns = [];

	/// <summary>The negative looks kept in locals that put the mark of input that ran out back: the local's depth and the entry that writes it.</summary>
	readonly List<(int Depth, int State)> _ranOuts = [];

	/// <summary>
	/// Declares the locals those looks keep the mark in, as the turn locals are declared: one a
	/// depth, which the looks at that depth share as they share the turn local, and only where the
	/// entry that writes it is written.
	/// </summary>
	void DeclareRanOuts(Writer file)
	{
		foreach (var depth in _ranOuts.Where(kept => Written(kept.State)).Select(static kept => kept.Depth).Distinct().OrderBy(static depth => depth))
			file.Line($"var ranOut{depth} = 0;");
	}
	int _depth;

	/// <summary>
	/// Where a failure goes from here — <see cref="Fail"/>, the arena's dispatcher, unless
	/// something has taken responsibility for the failure itself.
	/// </summary>
	/// <remarks>
	/// Only code that has written nothing into the arena may be redirected, because the
	/// dispatcher is what would otherwise take back what was written. <see cref="Silent"/>
	/// is the test for that, and it is the only thing that sets this.
	/// </remarks>
	/// <summary>The rules this machine is built from — see the constructor's <c>only</c>.</summary>
	readonly IReadOnlyCollection<RuleSymbol> _rules;

	/// <summary>The rules this machine reads, for a report that answers per machine.</summary>
	internal IReadOnlyCollection<RuleSymbol> Reads => _rules;

	/// <summary>What separates this machine's names from a sibling's — the constructor's <c>tag</c>.</summary>
	/// <remarks>Read from the ledger once its readers print from it (<see cref="CSharpLedger.Tag"/>).</remarks>
	internal MachineTag Tag => _ledgerUse == LedgerUse.Printing ? new MachineTag(Ledger.Tag.Variant, Ledger.Tag.Id) : _settings.Tag;

	int  _fail = Fail;
	bool _materializer;
	bool _guardValues;
	int  _guards;
	readonly Dictionary<Node, (Node.SwitchSelection Selection, int[] Targets)> _switches = new(NodeIdentity.Instance);
	int      _sharpens;
	string? _agreeing;
	readonly Dictionary<string, string> _sharpenings = [];
	int _captures;

	/// <summary>
	/// Whether a choice here may keep its way back in locals — the checkpoint class.
	/// </summary>
	/// <remarks>
	/// True only while a flat method is being asked about or written, and only outside
	/// the constructs that route failure somewhere other than <c>Fail:</c> — a silent
	/// repetition's door, an atomic group's chain, a lookahead's rewind. Inside those a
	/// pending way back would be jumped past, so the flag is put down on the way in.
	/// <see cref="Silent"/> and <see cref="Compile"/> both read it, which is what keeps
	/// the two from answering differently about the same choice.
	/// </remarks>
	bool _checkpointsAllowed;

	/// <summary>
	/// Whatever the compilation modes are now, put back on the way out of the block.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <see cref="_checkpointsAllowed"/> and <see cref="_valuesInLocals"/> are the mode the
	/// compiler is in, and the analyses read them because what may be lowered depends on what
	/// the compiler is about to do. Entering a shape that changes the mode therefore means
	/// putting the old one back, and the sites that do it by hand had written it three ways:
	/// saving and restoring, restoring to a constant, and not restoring at all.
	/// </para>
	/// <para>
	/// Restoring to a constant is the one that can be wrong — it says "false afterwards"
	/// rather than "as it was", and would silently change the mode for everything after it if
	/// the block were ever entered with the flag already up. Nothing enters these from inside
	/// a compilation today, so it is a trap rather than a defect; this closes it, and closes
	/// the one that did not restore on the way out of an exception at the same time.
	/// </para>
	/// <para>
	/// The seam is kept with them: a proof asked of a rule is asked against that rule's own seam,
	/// as its method is compiled, and the caller's seam is the one to go back to.
	/// </para>
	/// </remarks>
	Modes Keeping()
	{
		return new(this);
	}

	readonly ref struct Modes(Machine machine)
	{
		readonly bool _checkpointsAllowed = machine._checkpointsAllowed;
		readonly bool _valuesInLocals     = machine._valuesInLocals;
		readonly bool _lowering           = machine._lowering;
		readonly bool _planningLowered    = machine._planningLowered;
		readonly RuleSymbol? _seam        = machine._seam;

		public void Dispose()
		{
			machine._checkpointsAllowed = _checkpointsAllowed;
			machine._valuesInLocals     = _valuesInLocals;
			machine._lowering           = _lowering;
			machine._planningLowered    = _planningLowered;
			machine._seam               = _seam;
		}
	}

	/// <summary>A choice compiled with its way back in locals — one per static site.</summary>
	/// <param name="Id">The site's number, which its locals are named under.</param>
	/// <param name="Count">How many alternatives it has.</param>
	/// <param name="Retries">The state that re-enters each alternative after the first.</param>
	sealed record CheckpointSite(int Id, int Count, IReadOnlyList<int> Retries);

	readonly List<CheckpointSite> _checkpoints = [];
	int _checkpointIds;

	/// <summary>The states something outside the state bodies jumps to by label.</summary>
	readonly HashSet<int> _namedOutside = [];

	/// <summary>
	/// Whether any flat method of this machine can reach the same failure position twice —
	/// which is what decides whether the emitted <c>Failure</c> struct needs
	/// <c>ExpectedMore</c> and whether the wrapper hands it over.
	/// </summary>
	public bool Ties { get; private set; }

	/// <param name="settings">
	/// What this machine is built for: the rules it reads, the input it reads them over, and the
	/// options as it takes them (<see cref="MachineSettings"/>).
	/// </param>
	public Machine(RecognitionGraph graph, ResultTypes results, MachineSettings settings)
	{
		// Before anything is compiled: what the settings say is read as the states are written, the
		// trace's events among it.
		_settings         = settings;
		_expectedSets     = settings.ExpectedSets ?? new ExpectedSets();
		_ownsExpectedSets = settings.ExpectedSets is null;
		_expectedUsed     = _expectedSets.Used;
		_graph            = graph;
		_proofs           = new WriteProofs(graph, settings.SettlesNullableLast);
		_results          = settings.BufferedBytes ? results.ForBytes() : results;
		_rules            = settings.Only ?? graph.Rules;
		_guardValues      = HasTypedGuards(graph);

		var doors        = Doors.ByRule(graph.Rules, graph.Bodies);
		var cancellation = Ambient.Current.Cancellation;

		foreach (var rule in _rules)
		{
			cancellation.ThrowIfCancellationRequested();

			var layout = CaptureLayout.Of(
				graph.Bodies[rule], other => graph.BuildsValue(other),
				lifted: graph.LiftedBody);
			var factories = CSharpEmitter.FactoriesOf(graph, _results, rule);
			if (BufferedBytes) factories = factories.Select(factory => factory with { Method = factory.BytesMethod }).ToArray();

			// A rule lifted out of an element keeps its captures in the slots of the rule it was
			// lifted from, numbered where the call stands (§8.2): none of its own to take.
			var lent = SlotsLent(rule);

			_captureOffsets[rule] = lent is { } within ? within : _captures;
			_factories[rule] = factories;

			var looped = Looped(graph.Bodies[rule], graph.Folds.TryGetValue(rule, out var fold) ? fold.Loop : null);

			foreach (var node in NodeWalk.Descendants(graph.Bodies[rule]))
			{
				_owners[node] = rule;

				if (node is Node.Capture(_, var captured))
				{
					var slot = _captureOffsets[rule] + layout.SlotOf(node);

					_captureSlots[node] = slot;
					_slotRules[slot]    = layout.Slots[layout.SlotOf(node)].Rule;

					if (node is not Node.Capture(_, Node.Lookahead) &&
						(node is not Node.Capture(_, Node.Call(var called, _)) ||
						graph.Results[called].Count == 0 && !graph.Types.ContainsKey(called)))
					{
						_textCaptures.Add(slot);

						// A variable holds the start between the opening and the close, and it
						// is right for exactly as long as nothing opens the same capture in
						// between. Two things do, and the second is the general one:
						//
						//   * a rule that reaches itself, opening the inner before the outer
						//     closes;
						//   * *any* second reading of this capture, once the close can be
						//     reached a second time. A door inside the body is what makes
						//     that possible: the close runs, the parse goes on, the same rule
						//     is read again somewhere else and writes the variable, and then
						//     a failure unwinds to that door and runs the close again — with
						//     a start belonging to the other reading.
						//
						// So the question is only whether the body leaves a door. Where it
						// leaves none there is no way back into the close, and the variable
						// is still right — which is most captures, `port: Digit+` over a set
						// of digits included.
						if (graph.Recursive.Contains(rule) || Doors.LeavesOne(captured, doors))
							_nestedCaptures.Add(slot);

						// And a capture inside a repetition records one entry per turn, whose
						// value §10 says is the text joined. The turns need not be adjacent —
						// anything else in the loop's body stands between them — so the span
						// from the first start to the last end is not that text.
						if (looped.Contains(node))
							_repeatedCaptures.Add(slot);
					}

					// What a lookahead saw is recorded as a piece of its own too, with no
					// opening to keep (CompileLookaheadCapture), and a repetition repeats it
					// the same way: `(y: ?=D & D & ','?){2}` is the turns joined, as §3.4 makes
					// `?=X` produce X's value. Its piece ends where the lookahead stopped
					// reading, not where the turn did, so the next turn's piece can begin
					// inside it — the pieces can overlap, and a sum of lengths no longer says
					// whether they tile.
					else if (node is Node.Capture(_, Node.Lookahead) && looped.Contains(node) &&
						layout.Slots[layout.SlotOf(node)].Rule is null)
					{
						_repeatedCaptures.Add(slot);

						// A negative lookahead's piece is empty, and overlaps nothing.
						if (node is Node.Capture(_, Node.Lookahead(true, _)))
							_overlappingCaptures.Add(slot);
					}
				}
				else if (node is Node.Construct)
					_constructs[node] = IndexOf(factories, node, rule);
				else if (node is Node.Same(var same, _))
					_bindingsRead.Add(same);
				else if (node is Node.Counted(_, var least, var most))
				{
					if (least is CountBound.Length(var shortest, _))
						_bindingsRead.Add(shortest);

					if (most is CountBound.Length(var longest, _))
						_bindingsRead.Add(longest);
				}
				else if (node is Node.Bind(var binding, var bound, _))
				{
					// A binding is recorded as a text capture is, in a slot numbered after the
					// rule's captures, which no member names: what the arena holds of it is
					// read back by a reference and by a count, never by Accept. Kept in the
					// arena rather than a variable for the same two reasons a capture is.
					var slot = _captureOffsets[rule] + layout.SlotOf(binding);

					_bindingSlots[binding] = slot;

					_textCaptures.Add(slot);

					if (graph.Recursive.Contains(rule) || Doors.LeavesOne(bound, doors))
						_nestedCaptures.Add(slot);
				}
			}

			if (lent is null)
				_captures += layout.Slots.Count + layout.Bindings.Count;

			// One plan per marked repetition: each has its own sync, its own `=>` and its
			// own sequence, and the arena has always dispatched a recovery by plan.
			var recoveries = CSharpEmitter.RecoveriesIn(graph, results, rule);

			for (var found = 0; found < recoveries.Count; found++)
			{
				var (repetition, recovery, recoverySlot) = recoveries[found];
				var plan = new RecoveryPlan(
					graph.ValueOwner(rule), recovery, recoverySlot < 0 ? -1 : _captureOffsets[rule] + recoverySlot,
					_recoveryPlans.Count, CSharpEmitter.RecoveryMethod(rule, found, BorrowedCaptures ? Tag : null),
					recoverySlot < 0 ? null : layout.Slots[recoverySlot].Rule);

				if (BorrowedCaptures && recovery.Factory is not null && recoverySlot >= 0)
				{
					var helper = new Writer(0);
					CSharpEmitter.EmitRecoveryFactory(helper, results, rule, plan.Method, recovery, graph, recoverySlot,
						BufferedBytes ? "global::System.ReadOnlySpan<byte>" : "global::System.ReadOnlySpan<char>");
					_extra.Add(helper.ToString());
				}
				_recoveries[repetition] = plan;
				_recoveryPlans.Add(plan);
			}
		}

		var ruleIndex = 0;

		foreach (var rule in _rules)
		{

			_ruleIds[rule] = ruleIndex++;
			_entries[rule] = Reserve(out _);
		}

		_plan    = ExecutionPlan.Of(graph);

		foreach (var rule in _rules)
		{
			cancellation.ThrowIfCancellationRequested();

			if (graph.Bodies.TryGetValue(rule, out var checking))
				foreach (var node in NodeWalk.Reading(checking, graph))
				{
					if (node is Node.Construct { How: Construction.Expression { Text: var built } } &&
						CSharpEmitter.Uses(graph, built, "parserInput"))
					{
						UsesInput = true;
					}

					// A recovery's factory is handed it as a construction is, and is no construction of the body.
					if (node is Node.Repeat && graph.Recoveries.TryGetValue(node, out var recovery) &&
						recovery.Factory is { } rejected && CSharpEmitter.Uses(graph, rejected, "parserInput"))
					{
						UsesInput = true;
					}

					// The same, and for the same reason: the flat rendering builds a
					// factory's arguments out of its members alone, and this is not one —
					// it comes off the arena the flat rendering exists not to have.
					if (graph.State is not null &&
						node is Node.Construct { How: Construction.Expression { Text: var reading } } &&
						(CSharpEmitter.Uses(graph, reading, "parserState") ||
						 CSharpEmitter.Uses(graph, reading, "parserMarks")))
					{
						ReadsState = true;
						ReadsMarks |= CSharpEmitter.Uses(graph, reading, "parserMarks");
					}

					if (NamesContext(graph, node))
						UsesContext = true;

					if (node is Node.Reading)
						UsesReading = true;
				}
		}

		// A token's value is built from this machine by the machine that reads the token again over
		// its text, and that one is handed the context and the reading from here where it asks for
		// them (TokenOf): so this machine has them, whether or not anything of its own names them.
		if (settings.Valuing.Context)
			UsesContext = true;

		if (settings.Valuing.Reading)
			UsesReading = true;

		CollectValueTypes();

		// What follows each rule, before any of them is compiled. A body is compiled once and
		// called from everywhere, so what it is told has to be the union over its callers —
		// and that is only known once every one of them has been looked at.
		_follow = _follows ??= FollowSets.Of(graph);

		// Strategy checks historically start with the final rule's seam. Keep that
		// context while postponing state emission until publication groups are final.
		if (_rules.LastOrDefault() is { } last)
		{
			_seam = FollowSets.SeamOf(last, graph);
			_traceRule = Spoken(last).Name;
		}

		if (!settings.DeferCompilation)
			CompileRules();
	}

	bool _rulesCompiled;

	/// <summary>Emits rule states once, after the emitter has selected the final machines.</summary>
	internal void CompileRules()
	{
		if (_rulesCompiled)
			return;

		_rulesCompiled = true;
		var graph        = _graph;
		var cancellation = Ambient.Current.Cancellation;

		// Site slots are only needed by emitted code, not strategy selection. Wait
		// until this machine survives publication grouping before assigning them.
		PlanSites();

		// Asked by a test, every machine of a file works out the refusal facts through its own settings, held to the
		// ones its graph shares (DotGram.Grammar.Plan.RefusalPlaces.CheckedAcrossMachines).
		if (DotGram.Grammar.Plan.RefusalPlaces.CheckedAcrossMachines)
			RefusalPlaces();

		foreach (var rule in _rules)
		{
			cancellation.ThrowIfCancellationRequested();

			_seam      = FollowSets.SeamOf(rule, graph);
			_traceRule = Spoken(rule).Name;
			_frame      = FrameOf(rule);
			_frameOwner = _graph.ValueOwner(rule);

			// A rule that reads one lexeme says its name where a call of it read nothing: on the engine its
			// call's entry says what it is said by, and Fail: says it (LexemeCalled); a lowered method
			// passes the rule's own states through a door (CompileNaming). Not one a publication reads from
			// the top, which nothing called.
			_withinLexeme = ReadsOneLexeme(rule);
			_lexemeFromTheTop = _withinLexeme && _graph.Publications.Any(one => one.Kind == Parsing.PublishKind.Parse && one.Rule.Equals(rule));

			// Over kinds a rule's answer stands at its boundary (§4): the end of a rule marked `?`, whose
			// choices are revisited inside it, is an end that keeps what reached it (KeptEnd).
			var follows = OverKinds && rule.GivesBack
				? Follows(rule) with { KeptEnd = new FollowSets.Split(FollowSets.Continuation.Stop) }
				: Follows(rule);

			var body = _lowering && !ReadFromTheTop(rule) && NamesAtItsDoor(new Node.Call(rule, []), rule)
				? CompileNaming(new Node.Call(rule, []), rule, () => Compile(graph.Bodies[rule], Return, follows))
				: Compile(graph.Bodies[rule], Return, follows);

			_withinLexeme     = false;
			_lexemeFromTheTop = false;

			_frame      = "call";
			_frameOwner = null;
			var entry = _states[_entries[rule] - First];

			// Nothing but the jump, so that `JumpOnly` can collapse this state away and the
			// callers reach the body directly. It used to trace here as well, which said
			// twice what the call site already says once — `Step_DotGram("call R", …)` sits
			// immediately before the jump in — and cost every rule a state, a dispatch case
			// and a block for the second saying of it. What the trace loses is the root
			// entry, which is not reached from a call site; that one is written once at the
			// top of the method instead.
			entry.Line($"goto {Label(entry, body)};");
		}
	}

	/// <summary>The captures a repetition repeats — the ones that record a turn at a time.</summary>
	/// <remarks>
	/// Identity, not value: two captures written the same way in two places are two
	/// captures, and only the one a loop encloses records more than once. An optional is
	/// a repetition of at most one turn and encloses nothing in that sense — which is not
	/// a nicety: `X?` is how the model spells an optional, so counting it would put every
	/// `(':' & port: Digit+)?` in the arena for a second turn that cannot happen.
	/// <para>
	/// Nor is a fold's loop (<paramref name="fold"/>) the author's repetition: it is what a
	/// left-recursive rule was rewritten into, and each of its turns is a step of the rule
	/// with a value of its own, built at the step's `=>` from what that step captured.
	/// `l: E & ',' & y: D` names one piece at every step, and joining them across steps
	/// would hand a guard every earlier step's `y` too.
	/// </para>
	/// </remarks>
	static HashSet<Node> Looped(Node body, Node? fold)
	{
		var found   = NodeWalk.ByIdentity([]);
		var pending = new Stack<(Node Node, bool Inside)>();

		pending.Push((body, false));

		while (pending.Count > 0)
		{
			var (node, inside) = pending.Pop();

			if (inside && node is Node.Capture)
				found.Add(node);

			// A count's bounds are read while parsing, and any of them may be more than one.
			var loops = node is Node.Repeat(_, _, var most) && most != 1 && !ReferenceEquals(node, fold) ||
				node is Node.Counted;

			foreach (var child in node.Children)
				pending.Push((child, inside || loops));
		}

		return found;
	}

	/// <summary>Whether any rule this machine compiles has a guard that reads a value.</summary>
	/// <remarks>
	/// Asked of this machine's own rules rather than of the whole grammar: the incremental
	/// materializer it turns on is machinery a machine whose rules never ask for a value
	/// mid-parse has no use for, and a sibling machine's guard is not its business.
	/// </remarks>
	bool HasTypedGuards(RecognitionGraph graph)
	{
		var cancellation = Ambient.Current.Cancellation;

		foreach (var own in _rules)
		{
			cancellation.ThrowIfCancellationRequested();

			// A guard of a rule lifted out of an element reads the members of the rule it was
			// lifted from (§8.2), numbered there.
			var rule   = graph.ValueOwner(own);
			var layout = CaptureLayout.Of(
				graph.Bodies[rule], other => graph.BuildsValue(other),
				graph.Folds.TryGetValue(rule, out var fold) ? fold.Loop : null, graph.LiftedBody);

			foreach (var node in NodeWalk.Descendants(graph.Bodies[own]))
			{
				if (node is not Node.Guard)
					continue;

				// The value so far is built from what the steps before this one captured.
				if (GuardAccumulator(rule, node) is not null)
					return true;

				var before = layout.Before(node);

				foreach (var member in GuardMembers(rule))
					if (member.Rule is not null)
						foreach (var slot in member.Slots)
							if (slot < before)
								return true;
			}
		}

		return false;
	}

	sealed record RecoveryPlan(
		RuleSymbol Rule, Recovery Recovery, int Slot, int Id, string Method, RuleSymbol? Element);

	public sealed record Factory(
		Node Of,
		string Method,
		IReadOnlyList<ResultMember> Members,
		string? Accumulator = null,

		/// <summary>
		/// Whether what this builds is told where it was written — a rule whose value is
		/// assignable to the grammar's <c>LocationType</c>, where the construction makes the value
		/// rather than hand back one another rule made (<see cref="HandsBack"/>). It is handed the same
		/// <c>parserSpan</c> an expression may ask for by name, and every path that supplies
		/// one already supplies this.
		/// </summary>
		bool Located = false)
	{
		/// <summary>The same factory over bytes, which hands what it captured over as spans of them.</summary>
		public string BytesMethod { get; init; } = Method;
	}

	/// <remarks>
	/// The message carries the rule it failed on, lowered. A construction reaches here that
	/// the rule's own alternatives did not offer, which means the shape the compiler made is
	/// not the shape something else expected of it — and the shape is the whole of what a
	/// reader needs next. It used to say only that a construction somewhere had no factory,
	/// and the shape was reachable only by building something that would not build.
	/// </remarks>
	int IndexOf(IReadOnlyList<Factory> factories, Node construct, RuleSymbol rule)
	{
		for (var i = 0; i < factories.Count; i++)
			if (ReferenceEquals(factories[i].Of, construct))
				return i;

		throw new InvalidOperationException(
			$"A construction in '{rule.Name}' has no factory. It lowered to:\n" +
			_graph.Dump(rule));
	}

	/// <summary>
	/// What the machine needs beside its methods — helper methods, and the sets a
	/// terminal failure names where no class writes them for it.
	/// </summary>
	/// <remarks>
	/// A set is written only where something reached <see cref="EmitTerminalFailure"/>
	/// with its call. A site may declare one and then not fail that way — a shared-prefix
	/// run that turns out settled writes neither the later texts nor the catch-all — and
	/// what it left behind was a static field, allocated when the type is first touched and
	/// held for the life of the program. In the URL grammar that was 564 of 1,137.
	/// </remarks>
	public IReadOnlyList<string> Extras()
	{
		var kept = new List<string>(_extra);

		// The sentinel, where the arena that reads it at Fail: was rendered: a machine rendered for its
		// direct reader alone renders none.
		if (Sentinel is not null && _arenaRendered)
			kept.Add($"static readonly string[] {Sentinel} = new string[0];");

		// The sets the engine's calls of lexemes are said by, where Fail: asks for them.
		if (_arenaRendered && LexemeHelper() is { Length: > 0 } lexemes)
			kept.Add(lexemes);

		if (_arenaRendered && _tied is not null)
			kept.Add(TiedHelperText());

		if (_joins is not null)
			kept.Add(JoinsHelperText());

		// The one thing a machine over kinds needs that a machine over characters does
		// not: a way from two token positions to the text between them. Emitted here
		// rather than beside the support types because it is tagged like everything else
		// this machine writes, and two machines in one class must not collide.
		if (OverKinds)
			kept.Add(Provenance());

		// The offers stand beside the reader, which an immediate reader and an engine's walk call
		// them from; the generic walk reaches them from inside its class.
		if (Offers() is { Length: > 0 } offers)
			kept.Add(offers);


		if (_ownsExpectedSets && _expectedSets.Render(utf8: false) is { Length: > 0 } sets)
			kept.Add(sets);

		foreach (var (name, declaration) in _classes)
			if (_classesUsed.Contains(name))
				kept.Add(declaration);

		return kept;
	}

	/// <summary>
	/// Whether the generated <c>Parser</c> needs the value-cache fields at all: a typed
	/// guard reads a value before the parse is accepted, or a construction is built where it
	/// is read (<see cref="ContextBuilders"/>), and <c>built[]</c> is what tells an
	/// already-materialized value from one still owed.
	/// </summary>
	public bool Caches => _guardValues || OrdersContext;

	/// <summary>
	/// Every type a rule's value can have, each with a table of its own to sit in.
	/// </summary>
	/// <remarks>
	/// Ordered, and the order is the index: a value of the type at position <c>i</c> is
	/// written to and read from <c>values{i}</c>. Recovery values join them, because a
	/// recovered element is a value of the same kind as the ones around it.
	/// </remarks>
	public IReadOnlyList<string> ValueTypes => _valueTypes;

	/// <summary>
	/// Take the file's table order instead of this machine's own.
	/// </summary>
	/// <remarks>
	/// A machine names a value type by where it sits in this list, and the parser holds one
	/// table per entry — one parser for the file, however many machines wrote into it. So
	/// the order has to be the union of theirs, which is only known once they all exist.
	/// Called before anything is rendered and after every machine is built. Code written while
	/// a machine was being built names its tables by type rather than by number
	/// (<see cref="TableName"/>), so it reads the same tables as code written after this.
	/// </remarks>
	public void ShareValueTables(IReadOnlyList<string> tables)
	{
		if (_materializationTypes is null && _valueTypes.Count < tables.Count)
			_materializationTypes = _valueTypes.ToArray();
		_valueTypes.Clear();
		_valueTypes.AddRange(tables);
	}

	readonly List<string> _valueTypes = [];

	// Keep this machine's own types before table numbering is shared with its siblings.
	string[]? _materializationTypes;

	/// <summary>The value tables this machine's own code reads and writes, by type.</summary>
	/// <remarks>
	/// A subset of <see cref="ValueTypes"/> once the file's order is shared: the parser holds a
	/// table only for a type some machine running on it names, not for every type of the file.
	/// </remarks>
	internal IReadOnlyList<string> MaterializationTypes => _materializationTypes ?? (IReadOnlyList<string>)_valueTypes;

	/// <summary>
	/// Every type that will be stored, gathered before anything is written.
	/// </summary>
	/// <remarks>
	/// The tables are declared at the top of the code that uses them, so what they are has
	/// to be settled before that line is written rather than discovered while writing the
	/// ones below it. The stores are the authority: a value only ever enters a table through
	/// one of them, and each says the type it is storing.
	/// </remarks>
	void CollectValueTypes()
	{
		foreach (var rule in _rules)
			if (ValueRule(rule) >= 0 && _results.QualifiedOf(rule) is { } type)
				Add(type);

		// A recovered element is a value of the kind the repetition collects, not of the
		// rule that holds the repetition.
		foreach (var plan in _recoveryPlans)
			Add(RecoveredType(plan));

		void Add(string type)
		{
			type = StoredType(type);

			if (type != "SourceSpan" && !_valueTypes.Contains(type))
				_valueTypes.Add(type);
		}
	}

	/// <summary>
	/// The table a type is kept in, or −1 for a type nothing was gathered for.
	/// </summary>
	/// <remarks>
	/// A spelling that was not gathered has no table, and falls back to the object one it
	/// always used. That costs the boxing this exists to avoid and nothing else — the wrong
	/// answer here would be a table that does not exist, and this cannot give one.
	/// </remarks>
	int TableFor(string type)
	{
		type = StoredType(type);

		var table = _valueTypes.IndexOf(type);

		// Read from the ledger once the readers print from it, and held there while they are settled: a type
		// they print that was never asked for throws, and so does one whose table has moved since.
		if (_ledgerUse == LedgerUse.Printing && Ledger.TableOf(type) != table)
			throw new InvalidOperationException($"A value of {type} is printed in table {table}, where the plan held {Ledger.TableOf(type)}.");

		return _ledgerUse == LedgerUse.Filling ? Ledger.RecordTable(type, table) : table;
	}

	/// <summary>A value table's number as the emitted text says it: by its type, until the file's order is known.</summary>
	/// <remarks>
	/// <para>
	/// A table is numbered by where its type stands in the file's one list, and that list is
	/// the union of every machine's, known only once they all exist (<see cref="ShareValueTables"/>).
	/// But a machine writes code while it is being built — a guard's arguments are read out of
	/// the tables in the state compiled for it — and a number written then was this machine's
	/// own. With one machine the two orders are one; with two the guard read a string's
	/// argument out of the table of longs, and the file did not compile.
	/// </para>
	/// <para>
	/// So nothing writes a number. It writes the type between two control characters no C#
	/// text holds, and <c>CSharpEmitter.Numbered</c> says every one of them in the file's order
	/// once, after the last machine has shared it.
	/// </para>
	/// </remarks>
	internal static string TableName(string type)
	{
		return TableOpens + type + TableCloses;
	}

	/// <summary>
	/// The register a rule's value is read from, said as a value of the rule's type: a class kept in the table of the same
	/// class that may be absent (<see cref="StoredType"/>) is read as the class its rule built.
	/// </summary>
	string LastRead(RuleSymbol rule)
	{
		var type = _results.ValueOf(rule);

		return StoredType(type) == type ? Carrier.Last(rule) : Carrier.Last(rule) + "!";
	}

	/// <summary>The name of the table a value of this type is kept in (<see cref="StoredType"/>).</summary>
	internal string Table(string type)
	{
		return TableName(StoredType(type));
	}

	/// <summary>
	/// The type of the table a value of this type is kept in: a class, in the table of the same class that may be absent
	/// where a sequence gathers the two, so that the values of rules of either are gathered in the order they were read. A
	/// struct that may be absent is another type, <c>Nullable&lt;T&gt;</c>, with a table of its own.
	/// </summary>
	internal string StoredType(string type)
	{
		return CSharpEmitter.StoredType(_graph, type);
	}

	/// <summary>What a table's type stands between in the emitted text, for <c>CSharpEmitter.Numbered</c> to find.</summary>
	internal const char TableOpens  = (char)3;

	/// <summary>And where it ends.</summary>
	internal const char TableCloses = (char)4;

	string RecoveredType(RecoveryPlan plan)
	{
		return plan.Element is { } element ? _results.ValueOf(element) : _results.ValueOf(plan.Rule);
	}

	public void Register(RuleSymbol root, bool whole)
	{
		// Named from outside the table, so the state it names is a place the parse can begin
		// however little of the grammar reaches it.
		_roots.Add(_entries[root]);
		_tracedRoots[_entries[root]] = root;

		// A reading that begins where it is told reads the trivia at that place, then the rule,
		// and stops there (§6.3). The trivia is a reading of its own so that the wrapper is told
		// where it ended, which is where the value begins and what `Position` answers with.
		if (_graph.Trivia.TryGetValue(root, out var leading) && !_leadEntries.ContainsKey(root))
		{
			_seam      = FollowSets.SeamOf(root, _graph);
			_traceRule = root.Name;
			_leadEntries[root] = Compile(leading, Return, FollowSets.Continuation.All);

			_roots.Add(_leadEntries[root]);
		}

		if (!whole || _wholeEntries.ContainsKey(root))
			return;

		// After the whole-wrapped body there is the end of the input and nothing else —
		// that is what `whole` means, and the engine's Accept enforces it. "Anything" here
		// cost every repetition at the tail of a `parse` its proof.
		_seam      = FollowSets.SeamOf(root, _graph);
		_traceRule = root.Name;

		_wholeEntries[root] = _graph.Trivia.ContainsKey(root)
			? CompileWhole(root, Return)
			: _entries[root];

		_roots.Add(_wholeEntries[root]);
		_tracedRoots[_wholeEntries[root]] = root;
	}

	/// <summary>
	/// A rule's body, wrapped in its leading and trailing <see cref="RecognitionGraph.Trivia"/>
	/// where a whole parse is asked for one and it has it.
	/// </summary>
	/// <remarks>
	/// The one thing <see cref="Register"/> and <see cref="CanLower"/> must never be allowed
	/// to disagree about: whether a rule can be lowered is a fact about the same body
	/// <see cref="Register"/> would otherwise have compiled into the shared table.
	/// </remarks>
	Node BodyOf(RuleSymbol rule, bool whole)
	{
		return whole && _graph.Trivia.TryGetValue(rule, out var trivia)
			? new Node.Sequence([trivia, _graph.Bodies[rule], trivia])
			: _graph.Bodies[rule];
	}

	/// <summary>
	/// Where a whole reading's root builds a value from its own extent, the root's frame ended where
	/// the rule did, before the trivia after it (<see cref="SpansWhole"/>; <see cref="CompileWhole"/>
	/// moved its beginning past the trivia before it): the frame ended where the trivia after the
	/// rule did, and what is cut from it — <c>parserText</c>, <c>parserSpan</c> — is the rule's and
	/// not the parse's (§6).
	/// </summary>
	void SpanRootFrame(Writer file)
	{
		var spanned = _wholeEntries.Keys
			.Where(rule => SpansWhole(rule) && !IsExtent(rule))
			.Select(rule => _ruleIds[rule])
			.Distinct()
			.OrderBy(static id => id)
			.ToList();

		if (spanned.Count == 0)
			return;

		file.Line($"if (whole && ({string.Join(" || ", spanned.Select(static id => $"rootRule == {id}"))}))");

		using (file.Block(""))
		{
			file.Line("var root = entries[0];");
			file.Line(
				"entries[0] = new ParserEntry(root.Kind, root.State, root.Position, root.CallIndex, root.AtomicIndex, " +
				"root.RepeatIndex, root.LookaheadIndex, failure.Ended, root.RuleIndex);");
		}
	}

	/// <summary>
	/// <see cref="BodyOf"/> for a whole parse, compiled; where the value is the rule's extent,
	/// with where it begins and where it ends written down between the trivia and the rule.
	/// </summary>
	/// <remarks>
	/// The trivia on either side is the parse's and not the value's (§6), so the value is cut
	/// from between the two marks. The states are the ones <see cref="BodyOf"/>'s sequence
	/// compiles into, with a state that writes a position put in at each seam: every reading that
	/// is accepted passes each mark once more after any way back into the rule, so what the
	/// failure holds at the end is where this reading's rule began and ended.
	/// </remarks>
	int CompileWhole(RuleSymbol rule, int next)
	{
		var end = FollowSets.Continuation.End;

		// A method lowered with its values in locals builds nothing from the root's extent, which
		// such a method never reads: a rule asking for it is read by the engine.
		if (!TrimsWhole(rule) && !(SpansWhole(rule) && !_valuesInLocals) && !(GuardsWhole(rule) && !_valuesInLocals && !_lowering))
			return Compile(BodyOf(rule, whole: true), next, end);

		var trivia = _graph.Trivia[rule];
		var body   = _graph.Bodies[rule];
		var after  = FollowSets.Precedes(trivia, end, _graph, _seam);

		var trailing = Compile(trivia, next, end);
		var ended    = Reserve(out var atEnded);

		atEnded.Line("failure.Ended = p;");
		atEnded.Line($"goto {Label(atEnded, trailing)};");

		var read  = Compile(body, ended, after);
		var began = Reserve(out var atBegan);

		atBegan.Line("failure.Began = p;");

		// The root's frame begins where the rule does, so that a guard of the rule reading
		// `parserText` or `parserSpan` as the parse stands sees the rule and not the trivia before it
		// (SpanRootFrame puts its end there at Accept), and so that what is built from the frame
		// begins there too. Only the engine has the frame: a lowered method holds its values in
		// locals. A `@SourceSpan` rule's bounds are cut by its wrapper, but its guard reads the frame.
		if ((SpansWhole(rule) && !IsExtent(rule) || GuardsWhole(rule)) && !_valuesInLocals && !_lowering)
		{
			atBegan.Line("var rootFrame = entries[call];");
			atBegan.Line(
				"entries[call] = new ParserEntry(rootFrame.Kind, rootFrame.State, p, rootFrame.CallIndex, rootFrame.AtomicIndex, " +
				"rootFrame.RepeatIndex, rootFrame.LookaheadIndex, rootFrame.Value, rootFrame.RuleIndex);");
		}

		atBegan.Line($"goto {Label(atBegan, read)};");

		return Compile(trivia, began, FollowSets.Precedes(body, after, _graph, _seam));
	}

	/// <summary>
	/// Whether a whole parse of <paramref name="rule"/> writes down where its value begins and
	/// ends: its value is the text it matched, and there is trivia around it to leave out.
	/// </summary>
	/// <remarks>
	/// Over kinds the lexer has already skipped the trivia, and the value is cut from the tokens
	/// read. <c>CSharpEmitter.RecordsEnded</c> asks it of each machine's publications, so that the
	/// field and every write to it are emitted together.
	/// </remarks>
	internal bool TrimsWhole(RuleSymbol rule)
	{
		return !OverKinds && _graph.Trivia.ContainsKey(rule) && ValueRule(rule) < 0;
	}

	/// <summary>
	/// Whether a whole parse of <paramref name="rule"/> writes down where the rule began and ended
	/// for a value built from its extent: the bounds of a <c>@SourceSpan</c> rule, and what
	/// <c>parserText</c> and <c>parserSpan</c> say in the rule's own <c>=&gt;</c>. The engine reads
	/// the rule in place of its call, so the frame those are cut from spans the trivia around the
	/// rule too, and is put to the marks before anything is built from it (§6). A reader by methods
	/// calls the rule, whose frame is its own already.
	/// </summary>
	internal bool SpansWhole(RuleSymbol rule)
	{
		return !OverKinds && _graph.Trivia.ContainsKey(rule) && ValueRule(rule) >= 0 && ReadsOwnExtent(rule);
	}

	/// <summary>
	/// Whether a whole parse of <paramref name="rule"/> in the engine moves the root frame's start
	/// past the trivia before the rule for a guard of its own that reads <c>parserText</c> or
	/// <c>parserSpan</c> as the parse stands, whatever the rule's value is (§6): a text value, a
	/// <c>@SourceSpan</c>, or one built from captures.
	/// </summary>
	internal bool GuardsWhole(RuleSymbol rule)
	{
		if (OverKinds || !_graph.Trivia.ContainsKey(rule))
			return false;

		foreach (var node in NodeWalk.Descendants(_graph.Bodies[rule]))
			if (node is Node.Guard { Text: var condition } && CSharpEmitter.UsesExtent(_graph, condition))
				return true;

		return false;
	}

	/// <summary>
	/// Whether a rule's value reads the rule's own extent: it is a <c>@SourceSpan</c>, it is told
	/// where it was written, or a construction or a guard of its own asks for <c>parserText</c> or
	/// <c>parserSpan</c>. A value that reads none of it is the same whatever the frame says.
	/// </summary>
	bool ReadsOwnExtent(RuleSymbol rule)
	{
		if (IsExtent(rule) || _graph.Located.Contains(rule))
			return true;

		foreach (var node in NodeWalk.Descendants(_graph.Bodies[rule]))
		{
			var text = node switch
			{
				Node.Construct { How: Construction.Expression { Text: var built } } => built,
				Node.Guard { Text: var condition }                                  => condition,
				_                                                                   => null,
			};

			if (text is not null && CSharpEmitter.UsesExtent(_graph, text))
				return true;
		}

		return false;
	}

	/// <summary>
	/// Whether a publication of <paramref name="rule"/> needs none of the three things the
	/// arena is for — no recursion, no backtracking, no deferred construction — and so could
	/// be compiled as an ordinary method instead of a state in the shared automaton.
	/// </summary>
	/// <remarks>
	/// <see cref="Silent"/>'s own recursive definition already is this test: every reachable
	/// call must be inlinable, which already excludes a rule that can reach itself, and
	/// every node kind it has no case for — a capture, a construction, a guard, an external
	/// recognizer, a lookahead, an atomic group — defaults to not silent. Asking it once at
	/// the root asks it of everything reachable.
	/// </remarks>
	public bool CanLower(RuleSymbol rule, bool whole)
	{
		using var modes = Keeping();

		// Asked as the method would be written (RenderFlat): how a call is read depends on it (CallScanned).
		_checkpointsAllowed = true;
		_lowering           = true;
		_planningLowered    = true;

		// And against the rule's own seam, as the method is compiled (RenderFlat): what a call read in place
		// is handed past its own seam depends on whether that seam is this one (SilentInPlace).
		_seam = FollowSets.SeamOf(rule, _graph);

		return Silent(
			BodyOf(rule, whole),
			whole ? FollowSets.Continuation.End : FollowSets.Continuation.All);
	}

	public int Register(Node node)
	{
		var state = Compile(node, Return, FollowSets.Continuation.All);

		_roots.Add(state);

		return state;
	}

	/// <summary>The states something outside the table jumps to.</summary>
	readonly HashSet<int> _roots = [];

	IReadOnlyDictionary<RuleSymbol, FollowSets.Continuation> _follow =
		new Dictionary<RuleSymbol, FollowSets.Continuation>();

	FollowSets.Continuation Follows(RuleSymbol rule)
	{
		return _follow.TryGetValue(rule, out var after) ? after : FollowSets.Continuation.All;
	}

	/// <summary>
	/// The seam of the rule whose body is being compiled — which trivia a leading call
	/// would have to be for the pair's other half to mean anything here.
	/// </summary>
	/// <remarks>
	/// Saved and restored around an inlined call, because an inlined body composes its
	/// continuations against its own namespace's seam, exactly as
	/// <see cref="FollowSets"/>'s walk does at a call it does not inline.
	/// </remarks>
	RuleSymbol? _seam;

	/// <summary>
	/// Whether captures compile to position locals and the construction is left for
	/// Accept — the flat-value rendering, where nothing ever backtracks over either.
	/// Off for the engine, whose captures are arena entries backtracking must unwind.
	/// </summary>
	bool _valuesInLocals;

	/// <summary>
	/// Whether what is being compiled is a lowered recognizer rather than the engine.
	/// </summary>
	/// <remarks>
	/// The two report a failure differently, and one line of emitted code turns on which:
	/// the engine's <c>Fail:</c> reads the position only outside a lookahead — the
	/// <c>lookahead</c> local it tests belongs to the engine and does not exist in a
	/// lowered method, whose own <c>Fail:</c> reads the position unconditionally.
	/// </remarks>
	bool _lowering;

	/// <summary>
	/// A rule that reads one lexeme, read where it is called or as the body a call of it enters: its
	/// failures leave through a door that says the rule's name where it read nothing, as a refusal of
	/// a call of it not begun is said (docs/syntax.md §7.5) — what the reader says over the call's own
	/// refusal (Machine.Reader EmitCall) — and go on where they went.
	/// </summary>
	/// <remarks>
	/// Every failure inside passes the door before it is recorded, so whatever the rule's parts wanted
	/// at the place it began is said by its name, and what they wanted further on by themselves; a
	/// refusal that names nothing, a look's in silence, stays silent. A
	/// lexeme inside another, begun at the same place, is said by the outer one: its door is passed
	/// last. The engine's own states of such a rule have no door: a call of it says the same at
	/// Fail: (<see cref="LexemeCalled"/>).
	/// </remarks>
	int CompileNaming(Node call, RuleSymbol rule, Func<int> compile)
	{
		// Inside a look the refusal is said where the look began, whatever the body read: the lexeme is named there.
		if (_doorLooking > 0 || _lookNaming > 0)
			return CompileNamedInLook(call, rule, compile);

		var mine    = _depth++;
		var start   = "turn" + mine;
		var outward = _fail;
		var named   = DeclareExpected(LexemeSaid(call, rule));
		var door    = Reserve(out var atDoor);

		_expectedUsed.Add(named);

		atDoor.Line($"if (p == {start} && expected != null) expected = {named};");
		atDoor.Line($"goto {Label(atDoor, outward)};");

		_saying[door] = outward;
		_fail         = door;

		_namingDoors.Add((start, named));

		var read = compile();

		_namingDoors.RemoveAt(_namingDoors.Count - 1);

		_fail = outward;

		var enter = Reserve(out var atEnter);

		atEnter.Line($"{start} = p;");
		atEnter.Line($"goto {Label(atEnter, read)};");

		_turns.Add((mine, enter));
		_namingTurns[(mine, enter)] = door;

		_depth = mine;

		return enter;
	}

	/// <summary>How many looks the states being compiled are inside, entered on the arena (<see cref="CompileNaming"/>).</summary>
	int _lookNaming;

	/// <summary>Whether the states being compiled are a rule's own that reads one lexeme.</summary>
	bool _withinLexeme;

	/// <summary>
	/// Whether the states being compiled are a lexeme's own that a publication also parses from the top: read so, on the
	/// arena's first entry, it is no lexeme — nothing called it — and is said by what its body wanted, as any rule is
	/// (<see cref="RecordGivenBack"/>). Not for a search (<c>find</c>), which says no refusal.
	/// </summary>
	bool _lexemeFromTheTop;


	/// <summary>
	/// The doors of the lexemes read in place that the states being compiled are inside, outermost first: where each
	/// began, and what it says there (<see cref="CompileNaming"/>, <see cref="TiedCall"/>).
	/// </summary>
	readonly List<(string Start, string Named)> _namingDoors = [];

	/// <summary>The call being compiled as the reading in place a scan falls back to (<see cref="ScansFirst"/>), or null.</summary>
	Node? _readInPlace;

	/// <summary>
	/// A lexeme read inside a look: its door says its name for whatever refusal leaves it, as the look's refusal is
	/// said where the look began and not where the body stopped, so that what it read further in says nothing there.
	/// </summary>
	int CompileNamedInLook(Node call, RuleSymbol rule, Func<int> compile)
	{
		var outward = _fail;
		var named   = DeclareExpected(LexemeSaid(call, rule));
		var door    = Reserve(out var atDoor);

		_expectedUsed.Add(named);

		atDoor.Line($"if (expected != null) expected = {named};");
		atDoor.Line($"goto {Label(atDoor, outward)};");

		_saying[door] = outward;
		_fail         = door;

		var read = compile();

		_fail = outward;

		return read;
	}

	/// <summary>The sets the engine's calls of lexemes are said by, numbered from 1 as their entries hold them (<see cref="LexemeCalled"/>).</summary>
	readonly List<string> _lexemeCalls = [];

	/// <summary>
	/// What an engine's call of a rule writes into its entry for the refusal of a lexeme (docs/syntax.md §7.5): the
	/// number of the set it is said by, from 1, where the rule reads one lexeme (<see cref="NamesAtItsDoor"/>) and is
	/// not lowered; 0 for any other call. Fail: says the set where the call refused at the place it began.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A door on the rule's own states would say it for every call alike, and a call under the rule's own name says
	/// what the rule begins with; and the door is two states a rule, which in a grammar of many lexemes was enough to
	/// push the engine's dispatch past what the JIT optimizes.
	/// </para>
	/// <para>
	/// A rule a publication also reads from the top is named all the same where another rule calls it, as the
	/// methods' reader names it: what the publication reads from the top is its root entry, which is no call and
	/// says nothing.
	/// </para>
	/// </remarks>
	int LexemeCalled(Node call, RuleSymbol rule)
	{
		if (_lowering || !NamesAtItsDoor(call, rule))
			return 0;

		var said = DeclareExpected(LexemeSaid(call, rule));
		var at   = _lexemeCalls.IndexOf(said);

		if (at < 0)
		{
			at = _lexemeCalls.Count;
			_lexemeCalls.Add(said);
			_expectedUsed.Add(said);
		}

		return at + 1;
	}

	/// <summary>The helper Fail: asks for the set a lexeme's call is said by (<see cref="LexemeCalled"/>); empty where no call is.</summary>
	string LexemeHelper()
	{
		if (_lexemeCalls.Count == 0)
			return "";

		var helper = new Writer(1);

		using (helper.Block($"static string[] {Tag.Named("Lexeme")}(int which)"))
		using (helper.Block("switch (which)"))
		{
			for (var at = 0; at < _lexemeCalls.Count; at++)
				helper.Line($"case {at + 1}: return {_lexemeCalls[at]};");

			helper.Line($"default: return {_lexemeCalls[0]};");
		}

		return helper.ToString();
	}

	/// <summary>
	/// Whether a publication reads <paramref name="rule"/> from the top, where nothing called it, so that it is said
	/// by what its body wanted and not by its name (docs/syntax.md §7.5). Not the element of a <c>yield</c>: the
	/// collection calls it, and the collection's parse names it; it is said as the collection says it, whether or not
	/// the grammar also yields its elements.
	/// </summary>
	internal bool ReadFromTheTop(RuleSymbol rule)
	{
		return _graph.Publications.Any(one => one.Kind != Parsing.PublishKind.Yield && one.Rule.Equals(rule));
	}

	/// <summary>Whether a call is read through <see cref="CompileNaming"/>: of a rule that reads one lexeme, outside the trivia, saying no words of its own.</summary>
	bool NamesAtItsDoor(Node node, RuleSymbol rule)
	{
		return !_seamRule && node is Node.Call { Arguments.Count: 0 } && SaysOf(rule) is null && ReadsOneLexeme(rule);
	}

	/// <summary>
	/// A call of a rule that says what its refusal says (§4's <c>on fail</c>), or a capture of one, in a
	/// flat method: the rule is read where it is called, scanned or inlined, and not through the call
	/// the reader says it at (Machine.Reader EmitCall), so it is said here, through a door the failures
	/// of the read leave by — where the rule was entered and the refusal stands there, as the reader
	/// says it — and they go on where they went.
	/// </summary>
	int CompileSaying(Node node, string says, int next, FollowSets.Continuation following)
	{
		var mine    = _depth++;
		var start   = "turn" + mine;
		var outward = _fail;
		var said    = DeclareExpected([Spoken(says)]);
		var door    = Reserve(out var atDoor);

		_expectedUsed.Add(said);

		atDoor.Line($"if (p <= {start}) expected = {said};");
		atDoor.Line($"goto {Label(atDoor, outward)};");

		// The door only says the sentence on the way to where the failure went: what is read inside
		// treats it as that place (Final), and a literal that stops agreeing past where the rule began
		// moves `p` there as it does on the way to `Fail:`, so the sentence is not said over it.
		_saying[door] = outward;

		var speaking = _speaking;

		_fail     = door;
		_speaking = node;

		var read = Compile(node, next, following);

		_speaking = speaking;
		_fail     = outward;

		var entered = Reserve(out var atEnter);

		atEnter.Line($"{start} = p;");
		atEnter.Line($"goto {Label(atEnter, read)};");

		_turns.Add((mine, entered));

		_depth = mine;

		return entered;
	}

	/// <summary>The sets the engine's calls of rules that say their own refusal say, by the number a call's entry holds.</summary>
	readonly List<string> _saidOnFail = [];

	/// <summary>The number of the set that says this sentence, which a call's entry holds as <c>-1 - n</c>.</summary>
	int SaidOnFail(string says)
	{
		var said = DeclareExpected([Spoken(says)]);
		var at   = _saidOnFail.IndexOf(said);

		if (at < 0)
		{
			at = _saidOnFail.Count;
			_saidOnFail.Add(said);
		}

		return at;
	}

	/// <summary>The doors <see cref="CompileSaying"/> made, and where each goes on to.</summary>
	readonly Dictionary<int, int> _saying = [];

	/// <summary>
	/// Whether a failure that goes here is the reading's own refusal, recorded where it stands: <c>Fail:</c>,
	/// or a door that says a rule's <c>on fail</c> on the way there.
	/// </summary>
	bool Final(int fail)
	{
		return fail == Fail || _saying.TryGetValue(fail, out var outward) && Final(outward);
	}

	/// <summary>The call a flat method is reading now through the door its <c>on fail</c> is said at.</summary>
	Node? _speaking;

	/// <summary>Whether any repetition compiled with a standing exit.</summary>
	bool _usesLoopExits;

	/// <summary>Whether any repetition counts its turns, and so has to un-count them.</summary>
	bool _usesTurns;

	/// <summary>
	/// Whether any repetition ends at a turn that ended where it began (<see cref="EndsWhenStill"/>), and so
	/// has its count's entry say where the turn being read began, which un-counting puts back.
	/// </summary>
	bool _usesStandingTurns;

	/// <summary>
	/// The rule whose body is being compiled, for the trace lines its states carry.
	/// </summary>
	/// <remarks>
	/// Written into each emitted <c>Trace</c> call as a literal, because it is knowable
	/// here and not there: at run time a state is a number, and the engine that owns it
	/// shares those numbers between every rule it inlined. An inlined body traces as the
	/// rule it was inlined into, which is where its states actually live.
	/// </remarks>
	string _traceRule = "";

	/// <summary>
	/// The rule a step names for <paramref name="rule"/>: the rule a lift or a settled copy was made
	/// from, which is the one the grammar calls by that name.
	/// </summary>
	RuleSymbol Spoken(RuleSymbol rule)
	{
		return _graph.Origin(_graph.Counted(rule));
	}

	/// <summary>The trailing arguments of an emitted trace call: input and rule.</summary>
	string Traced => $", text, \"{Escape(_traceRule)}\"";

	/// <summary>
	/// Whether any construction in this grammar asks for the whole input (§8.2).
	/// </summary>
	/// <remarks>
	/// Asked once and answered for the whole grammar, because what it decides is a
	/// parameter on the engine and on the materializer: a grammar that never names it is
	/// compiled exactly as it was before the name existed. Read out of the C# for the same
	/// reason every other supplied name is — §8.2 matches by name.
	/// </remarks>
	public bool UsesInput { get; private set; }

	string InputParameter => UsesInput ? ", string parserInput" : "";

	string InputArgument  => UsesInput ? ", parserInput" : "";

	/// <summary>
	/// Whether this machine reads token kinds rather than characters
	/// (docs/internal/design/lexical-adt-design.md).
	/// </summary>
	/// <remarks>
	/// It changes one thing and only one: a position is a token and not a character, so
	/// nothing may cut a value out of what it is reading. The text and the extents travel
	/// beside the kinds, the same way the whole input already travels for §8.2, and the six
	/// places that cut a value go through <see cref="Cut"/> so that the care is taken in one
	/// place rather than six.
	/// </remarks>
	/// <summary>Whether what this machine reads is token kinds rather than characters.</summary>
	/// <remarks>
	/// Handed to the constructor, in its settings, and not an <c>init</c> property, which it was until it was
	/// wrong: this class does its work <em>in the constructor</em>, so an initializer runs
	/// after every state has already been written. The declaration of the materializer is
	/// emitted late enough to have seen the property and the calls to it early enough not
	/// to, and a guard called one with four arguments where seven were declared.
	/// </remarks>
	public bool OverKinds => _settings.OverKinds;

	string TokensParameter =>
		OverKinds ? ", string parserSource, int[] parserStarts, int[] parserLengths" : "";

	string TokensArgument => OverKinds ? ", parserSource, parserStarts, parserLengths" : "";

	/// <summary>The tokens as locals a lambda may capture without hoisting the closure.</summary>
	string TokensLocals => OverKinds ? ", lexedSource, lexedStarts, lexedLengths" : "";

	/// <summary>The token a character offset begins at, which a reading from a position asks.</summary>
	void TokenAt(Writer helper)
	{
		helper.Line("/// <summary>The token beginning at a character offset, or -1 where none does.</summary>");
		helper.Line("/// <remarks>");
		helper.Line("/// A position is a character offset to a caller holding the text and a token to the");
		helper.Line("/// machine reading it, and this is where the two meet: a reading asked to begin");
		helper.Line("/// somewhere has to begin at a token. Binary, because the starts are ordered and a");
		helper.Line("/// caller with several places to read from would otherwise walk the whole array for");
		helper.Line("/// each of them.");
		helper.Line("/// </remarks>");

		using (helper.Block($"static int {Tag.Named("TokenAt")}(int[] starts, int count, int at)"))
		{
			helper.Line("var low  = 0;");
			helper.Line("var high = count - 1;");
			helper.Line();

			using (helper.Block("while (low <= high)"))
			{
				helper.Line("var middle = low + ((high - low) >> 1);");
				helper.Line("var began  = starts[middle];");
				helper.Line();
				helper.Line("if (began == at)");
				helper.Then("return middle;");
				helper.Line();
				helper.Line("if (began < at)");
				helper.Then("low = middle + 1;");
				helper.Line("else");
				helper.Then("high = middle - 1;");
			}

			helper.Line();
			helper.Line("// Where none begins there, the first one after it: `low` is where the search");
			helper.Line("// ended, and the count where nothing is left to read.");
			helper.Line("return low < count ? low : -1;");
		}

		helper.Line();
	}

	/// <summary>
	/// What a run of tokens came from: its text, and where in the input it stood.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The first token's start and the last one's end, so that trivia standing after the run
	/// is left out — a capture is what was written, not what was written plus the space
	/// following it. A run of none is the empty string and an empty span at where it would
	/// have begun, which is what an optional capture that never ran hands over.
	/// </para>
	/// <para>
	/// Both are emitted whenever a machine reads kinds, because whether the grammar asks for
	/// a span is known here only per site and a static nobody calls costs a build warning at
	/// worst. Over characters neither exists: a position already is one.
	/// </para>
	/// </remarks>
	string Provenance()
	{
		var helper = new Writer(1);

		helper.Line("/// <summary>The strings of one character, made once each rather than per cut.</summary>");
		helper.Line("/// <remarks>");
		helper.Line("/// Filled where it is missed. Two threads that miss the same character write");
		helper.Line("/// the same string, so the race is between two answers that are equal.");
		helper.Line("/// </remarks>");
		helper.Line($"static readonly string[] {Tag.Named("Letters")} = new string[128];");
		helper.Line();

		// Asked only by a form that begins where it is told, which a directive asks for.
		if (_graph.Publications.Any(static one => one.Positional))
			TokenAt(helper);

		helper.Line("/// <summary>The text a run of tokens came from.</summary>");

		using (helper.Block(
			$"static string {Tag.Named("Text")}(" +
			"string source, int[] starts, int[] lengths, int from, int length)"))
		{
			helper.Line("if (length <= 0)");
			helper.Then("return string.Empty;");
			helper.Line();
			helper.Line("var began = starts[from];");
			helper.Line("var ended = starts[from + length - 1] + lengths[from + length - 1];");
			helper.Line();

			// A cut of one character is an operator, a bracket, or a name of one letter,
			// and a grammar makes the same handful of them over and over. Standard SQL
			// captures every operator as the text it stands on, so sixty-four comparisons
			// were sixty-four strings of one character — 1,536 bytes a parse that the
			// hand-written parser reading the same tokens never allocates.
			using (helper.Block("if (ended - began == 1 && source[began] < 128)"))
			{
				helper.Line("var one = source[began];");
				helper.Line();
				helper.Line($"return {Tag.Named("Letters")}[one] ??= source.Substring(began, 1);");
			}

			helper.Line();
			helper.Line("return source.Substring(began, ended - began);");
		}

		if (_gaps)
		{
			helper.Line();
			helper.Line("/// <summary>The input the lexer skipped before a token: the trivia between it and the token before it.</summary>");

			using (helper.Block(
				$"static string {Tag.Named("Gap")}(" +
				"string source, int[] starts, int[] lengths, int at)"))
			{
				// Before the first token the trivia stands at the edge of every rule, and gives nothing; after the last one,
				// where the cutting stopped is written in the slot after it.
				helper.Line("if (at <= 0 || at >= starts.Length)");
				helper.Then("return string.Empty;");
				helper.Line();
				helper.Line("var began = starts[at - 1] + lengths[at - 1];");
				helper.Line();
				helper.Line("return starts[at] > began ? source.Substring(began, starts[at] - began) : string.Empty;");
			}
		}

		if (!_spans)
			return helper.ToString();

		helper.Line();
		helper.Line("/// <summary>Where in the input a run of tokens stood.</summary>");

		using (helper.Block(
			$"static SourceSpan {Tag.Named("Span")}(" +
			"int[] starts, int[] lengths, int from, int length)"))
		{
			// A run of none still has a place: where the next token begins, or, past the last
			// one, where the cutting stopped, which Tokenize writes in the slot after it. A
			// span with no length and no place would say the input began there, which is a
			// different and wrong thing.
			helper.Line("if (length <= 0)");
			using (helper.Block(""))
			{
				helper.Line("var at = from < starts.Length ? starts[from] : 0;");
				helper.Line();
				helper.Line("return new SourceSpan(at, 0);");
			}

			helper.Line();
			helper.Line("var began = starts[from];");
			helper.Line("var ended = starts[from + length - 1] + lengths[from + length - 1];");
			helper.Line();
			helper.Line("return new SourceSpan(began, ended - began);");
		}

		return helper.ToString();
	}

	/// <summary>The text between a position and a length, whatever a position is.</summary>
	/// <remarks>
	/// Over characters a position indexes what is being read, so the cut is a slice of it.
	/// Over kinds it indexes a token and the text is somewhere else entirely — which is the
	/// one thing a split grammar has to be careful about, and the reason this is a method.
	/// <para>
	/// A borrowed capture is a span into the input, and over a buffer that span does not outlive
	/// a fill: growing clears the old array and gives it back to the pool, and compacting moves
	/// what it holds (BufferedText.Fill). So this is the emitter's contract, for every span it
	/// makes into the input — here, the literal comparisons, the searches, <c>Matches</c>: across
	/// anything that can fill (a read, a rule, an external recognizer handed the input's view),
	/// a reading holds positions and never spans. A span is made inside the one expression that
	/// uses it, or handed to code that cannot fill (a guard, a factory in the walk after the
	/// parse). Whoever makes one live across a call breaks the stream forms.
	/// </para>
	/// </remarks>
	string Cut(string from, string length)
	{
		return OverKinds
			? $"{Tag.Named("Text")}(parserSource, parserStarts, parserLengths, {from}, {length})"
			: $"text.Slice({from}, {length}){(BorrowedCaptures ? "" : ".ToString()")}";
	}

	/// <summary>
	/// The text of a text member between a position and a length: a cut, except over kinds for the trivia a joined string
	/// read, which the lexer skipped, and whose text is the input between the token before it and the token after it.
	/// </summary>
	string Cut(ResultMember member, string from, string length)
	{
		// A piece a seam follows, for that seam over tokens: the input after the piece's last token, and nothing where the piece
		// read none, since the input there was given before the piece. Over characters the seam's text is its own.
		if (member.Trails)
		{
			if (!OverKinds)
				return "string.Empty";

			_gaps = true;

			return $"(({length}) > 0 ? {Tag.Named("Gap")}(parserSource, parserStarts, parserLengths, {from} + ({length})) : string.Empty)";
		}

		if (!OverKinds || !member.Seam)
			return Cut(from, length);

		_gaps = true;

		return $"{Tag.Named("Gap")}(parserSource, parserStarts, parserLengths, {from})";
	}

	bool _gaps;

	/// <summary>
	/// The token a terminal that builds stands on: the source it came from, where it begins,
	/// and how many characters it is.
	/// </summary>
	/// <remarks>
	/// One token and never more — the split tests such a terminal as a single kind — so its
	/// extent is that token's start and length, with no run to add up. Only over kinds: a
	/// terminal is read again only because a lexer swallowed it.
	/// </remarks>
	/// <remarks>
	/// Where the token's value is told where it was written (<see cref="_rereadLocates"/>), the reading
	/// again is told whether this one locates: the located door's, or nothing.
	/// </remarks>
	string TokenOf(string at)
	{
		return OverKinds
			? $"parserSource, parserStarts[{at}], parserLengths[{at}]" +
				_settings.Valuing.Arguments("context", "parserReading", UsesLocating ? "parserLocating" : "-1")
			: throw new InvalidOperationException("A terminal is read again only over kinds.");
	}

	/// <summary>What the machine that reads a token again over its text asks of this one's calls into it (<see cref="TokenOf"/>).</summary>
	public ValuingAsks Valuing => _settings.Valuing;

	/// <summary>Where one position of the machine's own stands in the input.</summary>
	/// <remarks>
	/// A token's position is its first character's. Past the last token it is the end of the
	/// input, which is where a refusal for running out has to point.
	/// </remarks>
	string At(string position)
	{
		return OverKinds
			? $"({position} < parserStarts.Length ? parserStarts[{position}] : parserSource.Length)"
			: position;
	}

	/// <summary>The input as characters — what it is being read as, or what it came from.</summary>
	string Source => OverKinds ? "global::System.MemoryExtensions.AsSpan(parserSource)" : "text";

	/// <summary>And where that was, which over kinds is not where the machine is.</summary>
	string Span(string from, string length)
	{
		if (!OverKinds)
			return $"new SourceSpan({from}, {length})";

		// `SourceSpan` is emitted only for a grammar that asks for one, so a helper returning
		// it must be emitted only where one was asked for too — `Extra` reads this after every
		// state is written, the way it already does for the expectation tables.
		_spans = true;

		return $"{Tag.Named("Span")}(parserStarts, parserLengths, {from}, {length})";
	}

	bool _spans;

	/// <summary>
	/// Where locations are decided per call, the walk that builds a reading's values: written into
	/// the generic class (<c>Reading_DotGram</c>) rather than beside the reader.
	/// </summary>
	public string? PerCallBuilder { get; private set; }

	/// <summary>
	/// A call of the walk that builds the values, from a reader: where locations are decided per
	/// call, the walk is generic over whether the reading locates, and the reader, which is not,
	/// picks the one its reading is.
	/// </summary>
	string Materializing(string call)
	{
		if (!UsesLocating)
			return call;

		// No braces: what is carried is formatted again further on, and an `if` before it binds its
		// `else` to this test, which is the one it belongs to.
		return $"if (parserLocating >= 0) {CSharpEmitter.ReadingClass}<{CSharpEmitter.LocatingOn}>.{call} " +
			$"else {CSharpEmitter.ReadingClass}<{CSharpEmitter.LocatingOff}>.{call}";
	}

	/// <summary>
	/// A construction's call, offered the range it was read from where locations are decided per
	/// call and its value is located; the call as it stands otherwise.
	/// </summary>
	/// <remarks>
	/// The construction is the one an unlocated grammar compiles, so a reading that does not ask
	/// calls exactly that and tests one number around it — or, in the walk that builds the values,
	/// which is generic over whether the reading locates, a type the runtime answers while it compiles. A reading that asks offers the range the
	/// way a located construction offers it itself — after the value is made, and only for the
	/// author's own C#, since that is where a located construction offers one.
	/// </remarks>
	string Offered(Factory factory, string call, string from, string length, bool walk = false)
	{
		// A construction that hands back a value another rule made is not located (HandsBack).
		if (!UsesLocating || !factory.Located ||
			factory.Of is not Node.Construct { How: Construction.Expression })
			return call;

		var type = TypeOf(factory);

		(walk ? _offeredInWalk : _offered).Add(type);

		var offer = OverKinds
			? $"{Tag.Named("Offer")}({call}, parserLocating, parserStarts, parserLengths, {from}, {length})"
			: $"{Tag.Named("Offer")}({call}, parserLocating, {from}, {length})";

		// In the generic walk the offer of that name is the walk's own, which asks the type the
		// runtime answers while it compiles; a reader, an engine's walk or an immediate reader is
		// not generic, and the offer beside it asks the reading's own number (Offers).
		return offer;
	}

	/// <summary>
	/// Whether a construction hands back a value another rule made — <c>=&gt; @(e)</c>, where
	/// <c>e</c> captured one call of a rule — rather than making one.
	/// </summary>
	/// <remarks>
	/// Such a construction is not located, whether the locations are compiled in or asked for per
	/// call: the value was told where it was written by the rule that made it, and <c>Locate</c>
	/// is called once, on a value just made (docs/syntax.md §6.8). A span is the range of the rule
	/// that built the value — `WHERE` is not part of the condition after it, nor are the brackets
	/// around an expression a rule hands back from between them.
	/// </remarks>
	internal static bool HandsBack(Node construct, IReadOnlyList<ResultMember> members)
	{
		if (construct is not Node.Construct { How: Construction.Expression { Text: var text } })
			return false;

		var bare = Bare(text);

		foreach (var member in members)
			if (member is { Rule: not null, IsSequence: false } && (bare == member.Name || bare == "@" + member.Name))
				return true;

		return false;
	}

	/// <summary>The type a construction is declared to return, which its rule's is.</summary>
	string TypeOf(Factory factory)
	{
		foreach (var entry in _factories)
			foreach (var one in entry.Value)
				if (ReferenceEquals(one, factory) || one.Method == factory.Method)
					return _results.TypeOf(entry.Key);

		throw new InvalidOperationException($"'{factory.Method}' belongs to no rule.");
	}

	/// <summary>The types <see cref="Offered"/> wrapped a call of, each needing its own offer.</summary>
	readonly SortedSet<string> _offered = new(StringComparer.Ordinal);

	/// <summary>The offers <see cref="Offered"/> called, one per type, and what they share.</summary>
	/// <summary>The types the generic walk offered a value of, which has offers of its own.</summary>
	readonly SortedSet<string> _offeredInWalk = new(StringComparer.Ordinal);

	/// <summary>
	/// The offers the generic walk calls: the same names as those beside the reader, which they
	/// hide inside its class, testing the type argument rather than a number.
	/// </summary>
	public string WalkOffers()
	{
		var helper = new Writer(1);

		if (_offeredInWalk.Count == 0 || !_graph.LocationsPerCall)
			return "";

		var tokens = OverKinds ? ", int[] starts, int[] lengths" : "";
		var handed = OverKinds ? ", starts, lengths" : "";

		foreach (var type in _offeredInWalk)
		{
			helper.Line("/// <summary>A located value told where it was written, where this reading locates.</summary>");

			using (helper.Block(
				$"static {type} {Tag.Named("Offer")}({type} made, int locating{tokens}, int from, int length)"))
			{
				// A type test the runtime answers while it compiles each reading of the walk.
				helper.Line($"if ({LocatingTest})");
				helper.Then($"{Tag.Named("Locate")}(ref made, locating{handed}, from, length);");
				helper.Line();
				helper.Line("return made;");
			}

			helper.Line();
		}

		return helper.ToString();
	}

	public string Offers()
	{
		var helper = new Writer(1);

		if (_offered.Count + _offeredInWalk.Count == 0 || !_graph.LocationsPerCall)
			return "";

		var host    = CSharpLanguage.HostOf(_graph);
		var located = "global::" + host.LocationType;
		var tokens  = OverKinds ? ", int[] starts, int[] lengths" : "";
		var handed  = OverKinds ? ", starts, lengths" : "";

		// A location type with only the two-integer Locate is told no gap, as a reading that
		// compiles its locations in tells none.
		var gapped = host.LocationTakesGap;

		// A value of a class is told through the location type itself, and one of a struct, or of a
		// type nothing says is a class, through a method generic over the value, handed by reference
		// so that the struct is told on the value it is returned as and not on a boxed copy of it. The
		// generic one, written for every value, was one body for all the classes: what a class's
		// `Locate` is was looked up from the type handed in at every call, and then called through
		// that — between one and two per cent of what reading an ordinary T-SQL statement takes,
		// where a call through the interface is one stub. The walk's offers hand by reference
		// whatever the value is.
		var classes = _offered.Where(IsReferenceType).ToList();
		var others  = _offered.Count > classes.Count || _offeredInWalk.Count > 0;

		foreach (var type in _offered)
		{
			helper.Line("/// <summary>A located value told where it was written, where the reading asked.</summary>");

			using (helper.Block(
				$"static {type} {Tag.Named("Offer")}({type} made, int locating{tokens}, int from, int length)"))
			{
				// Below nought where the reading did not ask.
				helper.Line("if (locating >= 0)");
				helper.Then(classes.Contains(type)
					? $"{Tag.Named("Locate")}(made, locating{handed}, from, length);"
					: $"{Tag.Named("Locate")}(ref made, locating{handed}, from, length);");
				helper.Line();
				helper.Line("return made;");
			}

			helper.Line();
		}

		if (classes.Count > 0)
		{
			Summary();

			using (helper.Block(
				$"static void {Tag.Named("Locate")}({located} made, int floor{tokens}, int from, int length)"))
			{
				Told();
			}

			if (others)
				helper.Line();
		}

		if (others)
		{
			Summary();

			using (helper.Block(
				$"static void {Tag.Named("Locate")}<T>(ref T made, int floor{tokens}, int from, int length) where T : {located}"))
			{
				Told();
			}
		}

		return helper.ToString();

		void Summary()
		{
			helper.Line("/// <summary>");
			helper.Line("/// Where a run of tokens stood, and where the text between it and the token before it");
			helper.Line("/// began: the end of that token, or where the reading began where it is the first.");
			helper.Line("/// </summary>");
		}

		void Told()
		{
			// A rule may hand back null for what was not written, and null is no value made.
			helper.Line("if (made is null)");
			helper.Then("return;");
			helper.Line();

			if (!OverKinds)
			{
				// Over characters the trivia is not set apart from what it stands between, so
				// nothing says where the gap began: it is said to be empty.
				helper.Line(gapped ? "made.Locate(from, length, from);" : "made.Locate(from, length);");
			}
			else
			{
				var gap = gapped ? ", gap" : "";

				if (gapped)
				{
					helper.Line("var gap = from > 0 ? starts[from - 1] + lengths[from - 1] : floor;");
					helper.Line();
				}

				// As Span_DotGram: a run of none stands where the next token begins.
				using (helper.Block("if (length <= 0)"))
				{
					helper.Line($"made.Locate(from < starts.Length ? starts[from] : 0, 0{gap});");
					helper.Line();
					helper.Line("return;");
				}

				helper.Line();
				helper.Line("var began = starts[from];");
				helper.Line("var ended = starts[from + length - 1] + lengths[from + length - 1];");
				helper.Line();
				helper.Line($"made.Locate(began, ended - began{gap});");
			}
		}
	}

	/// <summary>How many recognizers asked whether they stand this machine has written, for the locals that hold their copies.</summary>
	int _stills;

	/// <param name="value">
	/// What the value is written to: <c>_</c> for none wanted, or a declaration, for which
	/// <paramref name="valueType"/> is the type the method hands back.
	/// </param>
	/// <remarks>
	/// Called through a method of the generated class (<see cref="CSharpEmitter.HostCall"/>), which
	/// the parameters of this reader cannot hide. A recognizer asked whether it stands
	/// (<see cref="Node.External.Stands"/>) is read from a copy of the position and compared with
	/// it, and consumes nothing either way; one taken only where it moves (<see cref="Node.External.Moves"/>)
	/// is read where it is and refused where it stood; one whose site marks its read length (<see cref="Node.External.Least"/>)
	/// is read where it is and throws where it read less.
	/// </remarks>
	string ExternalCall(Node.External external, string position, string? value = null, string? valueType = null)
	{
		// Read from a copy of the position, and taken only where it is where it was: consumes nothing.
		if (external.Stands is { } stands)
		{
			var still = $"still{_stills++}";
			var asked = ExternalCall(external with { Stands = null }, still, value, valueType);

			return $"{(stands ? "" : "!")}({position} is var {still} && {asked} && {still} == {position})";
		}

		// Read where it is, and taken only where it moved: a success that stood is refused, at the position it stood at.
		if (external.Moves)
		{
			var from  = $"from{_stills++}";
			var asked = ExternalCall(external with { Moves = false }, position, value, valueType);

			return $"({position} is var {from} && {asked} && {position} != {from})";
		}

		// Read where it is, and held to the site's mark: a success that read less than the mark says throws.
		if (external.Least > 0)
		{
			var from  = $"from{_stills++}";
			var asked = ExternalCall(external with { Least = 0 }, position, value, valueType);

			return $"({position} is var {from} && {asked} && {CSharpEmitter.HeldToMark(external, $"{position} - {from}")})";
		}

		var view       = $"ParserInput<{(BufferedBytes ? "byte" : "char")}>";
		var parameters = new List<(string Type, string Mode)>
		{
			(external.UsesInputView ? view : InputType, ""),
			("int", "ref"),
		};

		// In a grammar that names `eos` a recognizer is handed its own segment and nothing else,
		// so that it cannot read the end of one as a character, step over it, or read another
		// segment behind it: the position is moved into the segment for the call and back out of
		// it after, whatever the recognizer answered.
		var input     = _graph.Segmented ? $"{CSharpEmitter.SegmentOf}(text, ref {position}, ref segmentFrom, ref segmentEnd)" : "text";
		var arguments = (external.UsesInputView ? $"new {view}({input})" : input) + ", ref " + position;

		if (value == "_")
			parameters.Add(("", "discard"));
		else if (value is not null)
		{
			parameters.Add((valueType!, "out"));

			arguments += ", out " + value;
		}

		if (external.UsesContext)
		{
			parameters.Add((_graph.Context!, ""));

			arguments += ", context";
		}

		var call = $"{CSharpEmitter.HostCall(external.Name, [.. parameters])}({arguments})";

		return _graph.Segmented ? $"{CSharpEmitter.Rebased}({call}, ref {position}, segmentFrom)" : call;
	}

	/// <summary>
	/// Whether anything in this machine names the grammar's own state (§7.7).
	/// </summary>
	/// <remarks>
	/// Read out of the C# the same way `parserInput` is, and gating the same thing: a
	/// grammar that declares a context and never names it is compiled exactly as one that
	/// declares none, and its publications take no extra argument.
	/// </remarks>
	public bool UsesContext { get; private set; }

	/// <summary>Whether a node a machine reads names the grammar's context (<see cref="UsesContext"/>).</summary>
	/// <remarks>
	/// A `when` may name it as well as a `=>`, which `parserInput` cannot — the input is what a value
	/// keeps, and the context is what a guard writes into.
	/// </remarks>
	internal static bool NamesContext(RecognitionGraph graph, Node node)
	{
		return graph.Context is not null &&
			(node is Node.Construct { How: Construction.Expression { Text: var asked } } &&
				CSharpEmitter.Uses(graph, asked, "context") ||
			node is Node.Guard { Text: var condition } &&
				CSharpEmitter.Uses(graph, condition, "context") ||
			node is Node.External { UsesContext: true });
	}

	string ContextParameter => UsesContext ? $", {_graph.Context} context" : "";

	string ContextArgument  => UsesContext ? ", context" : "";

	/// <summary>
	/// Whether a `when … is …` left this machine a test of which reading it runs as — which is
	/// what lets the parsers of one rule, published in several readings, share it.
	/// </summary>
	public bool UsesReading { get; private set; }

	/// <summary>
	/// Whether this machine's located constructions are told where they were written only when
	/// the call asks (<see cref="RecognitionGraph.PerCall"/>) — which every method that can reach
	/// one learns from <c>parserLocating</c>, handed on beside the reading.
	/// </summary>
	public bool UsesLocating => _graph.LocationsPerCall && _graph.Located.Count > 0;

	/// <summary>
	/// Whether the places this machine tells the host's code — where a located value was read,
	/// where the marks over one were placed, where a guard's rule began — are counted from where
	/// the text it is handed begins in the whole input, rather than from the text: a streamed
	/// reading hands it what its window holds, and the window lets go of what was read before
	/// (<c>Failure.Origin</c>, which the reading writes and the engine keeps on its parser).
	/// </summary>
	/// <remarks>
	/// Asked of the grammar where the machine is made (<see cref="CSharpEmitter.Places"/>): only a
	/// grammar that tells such places and is read a window at a time pays the field and the add.
	/// Read from the plan once the machine is planned (<see cref="MachinePlan.Places"/>).
	/// </remarks>
	public bool Places => Plan?.Places ?? _settings.Places;

	/// <summary>
	/// Whether one of them tells a line or a column, for which the reading writes, beside where the
	/// window begins, the lines and the characters of a line the window let go of.
	/// </summary>
	public bool PlacesLines
	{
		get
		{
			foreach (var recovery in _settings.PlacedRecoveries)
				if (CSharpEmitter.TellsLines(recovery))
					return true;

			return false;
		}
	}

	/// <summary>A position of the text handed to the machine, as a place in the whole input (<see cref="Places"/>).</summary>
	string Placed(string position)
	{
		return Places ? $"{CSharpEmitter.WindowType}.Placed(parser.Origin + {position})" : position;
	}

	string ReadingParameter =>
		(UsesReading ? ", int parserReading" : "") + (UsesLocating ? ", int parserLocating" : "");

	string ReadingArgument  =>
		(UsesReading ? ", parserReading" : "") + (UsesLocating ? ", parserLocating" : "");

	/// <summary>
	/// The arguments a call into a wrapper of this machine (<see cref="RenderWrapper"/>) hands it after the failure and
	/// the value, from outside the machine: every parameter the wrapper takes, in its order, each from what the caller
	/// has for it — the whole input, the context, the reading, and whether the reading locates.
	/// </summary>
	/// <remarks>
	/// Every parameter is asked of the caller whether or not this machine takes it, so a caller cannot leave one out; what
	/// the machine does not take is dropped here. Over characters only: the machine called this way reads a token's text.
	/// </remarks>
	public string Handing(string input, string context, string reading, string locating)
	{
		if (OverKinds)
			throw new InvalidOperationException("Only a machine over characters is called from outside its own parser.");

		return (UsesInput ? ", " + input : "") + ValuingAsks.Of(this).Arguments(context, reading, locating);
	}

	/// <summary>
	/// Every <c>with state</c> site this machine compiled, in the order it reached them —
	/// the index is what an arena entry carries, and the text is the C# that says what the
	/// mark's value is (§7.8).
	/// </summary>
	/// <remarks>
	/// A site rather than a value: what a mark is worth is a C# expression, and the arena
	/// holds ints. So the entry names which site placed it and a generated switch turns
	/// that back into a value — the same trade a <c>Construct</c> entry already makes with
	/// its factory. Nothing here is boxed, and the value's type is whatever the grammar
	/// declared, not something this half had to constrain.
	/// </remarks>
	readonly List<string> _marks = [];

	/// <summary>Whether anything in this machine places a mark.</summary>
	public bool UsesMarks => _marks.Count > 0;

	/// <summary>Whether any factory in it reads the marks standing over it.</summary>
	public bool ReadsState { get; private set; }

	/// <summary>Whether any factory in it reads where those marks were placed (§7.8's `parserMarks`).</summary>
	/// <remarks>
	/// What decides whether the positions are kept beside the values at all: a grammar that
	/// never names them keeps none, and compiles as it did before there were any to keep.
	/// </remarks>
	public bool ReadsMarks { get; private set; }

	/// <summary>Whether any construction of the grammar names `parserMarks`, whichever machine holds it.</summary>
	/// <remarks>
	/// Asked of the store the machines share rather than of one machine: the store is written
	/// once for all of them, and a field one of them writes has to be there for every one.
	/// </remarks>
	internal static bool NamesMarks(RecognitionGraph graph)
	{
		if (graph.State is null)
			return false;

		foreach (var body in graph.Bodies.Values)
			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Construct { How: Construction.Expression { Text: var text } } &&
					CSharpEmitter.Uses(graph, text, "parserMarks"))
				{
					return true;
				}

		return false;
	}

	/// <summary>
	/// Whether a guard's parameter for this capture has to admit absence: whether any route that
	/// reaches the guard can get there without having written it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <b>One function because it was two identical expressions</b>, one in the engine's guard and
	/// one in the reader's, and repairing the engine's left the reader still handing its capture
	/// nullable — in the rendering that ships. Neither caller keeps a rule of its own now, and
	/// <c>GuardNullabilityTests</c> asserts every guard of BOTH renderings beside this, since the
	/// version of that fixture which read only the first guard passed while half the defect stood.
	/// </para>
	/// <para>
	/// What it replaced were two proxies for the question, either of which was enough on its own:
	/// the member's <c>IsOptional</c>, false only where every alternative of the rule writes the
	/// name, and a count of the slots visible at the guard against all of the member's. So a guard
	/// reading a capture of its own alternative was nullable in any rule with a second alternative,
	/// and an author who wrote <c>when @(a.Length > 0)</c> got CS8602 out of the generated code.
	/// </para>
	/// <para>
	/// Answering false makes the reader's read of that capture unconditional, so this must not say
	/// false where a route could skip the capture: <see cref="GrammarNormalizer.WritesBefore"/> is
	/// conservative wherever more than one route can reach the site.
	/// </para>
	/// </remarks>
	internal bool GuardCaptureAdmitsAbsence(RuleSymbol rule, Node guard, ResultMember member)
	{
		// A guard in a fold's step is asked about the step: the base wrote the member once,
		// before every step, and says nothing about whether this one did.
		var within = _graph.Folds.TryGetValue(rule, out var fold) &&
			fold.Loop is Node.Repeat(var steps, _, _) &&
			NodeWalk.Descendants(steps).Any(node => ReferenceEquals(node, guard))
				? steps
				: _graph.Bodies[rule];

		return !GrammarNormalizer.WritesBefore(within, guard, member.Name);
	}

	/// <summary>
	/// The name a guard in a fold's step reads the value so far by, or null where it does
	/// not stand in a step or does not name it.
	/// </summary>
	/// <remarks>
	/// §4.3 makes the leading capture of a left-recursive alternative the accumulator, and
	/// §3.6 lets a guard name any capture before it, building a `=>` value to do so. The
	/// rewrite took the call away, so the name is no longer among the rule's captures and
	/// is handed on its own. A guard in a head the steps share is read under the name they
	/// all give it, and under none where they differ. Whether the condition names it is the
	/// scanner's answer (<see cref="CSharpEmitter.Uses"/>): a name in a string, after a dot
	/// or bound by a lambda is not the accumulator, and naming it builds a fold while the
	/// text is read. Asked once a guard: every emitter asks, and the walks are the rule's.
	/// </remarks>
	internal string? GuardAccumulator(RuleSymbol rule, Node guard)
	{
		if (guard is not Node.Guard { Text: var text } || !_graph.Folds.TryGetValue(rule, out var fold))
			return null;

		if (_guardAccumulators.TryGetValue(guard, out var known))
			return known;

		var found = NodeWalk.Descendants(fold.Loop).Any(node => ReferenceEquals(node, guard))
			? StepAccumulator(fold, guard)
			: null;

		return _guardAccumulators[guard] = found is { Length: > 0 } && CSharpEmitter.Uses(_graph, text, found) ? found : null;
	}

	readonly Dictionary<Node, string?> _guardAccumulators = new(NodeIdentity.Instance);

	/// <summary>The name the steps a guard stands in give the value so far, if they agree on one.</summary>
	static string? StepAccumulator(Fold fold, Node guard)
	{
		string? named = null;
		var     within = false;

		foreach (var step in fold.Accumulators)
			if (NodeWalk.Descendants(step.Key).Any(node => ReferenceEquals(node, guard)))
			{
				named  = step.Value;
				within = true;
			}

		if (!within)
			foreach (var step in fold.Accumulators)
			{
				if (named is not null && named != step.Value)
					return null;

				named = step.Value;
			}

		return named;
	}

	int MarkSite(string text)
	{
		// Two sites writing the same C# are still two sites. Merging them would be sound —
		// they place the same value — but the numbering is what a trace reads back, and a
		// grammar with `checked` written twice should say which of the two ran.
		_marks.Add(text);

		return _marks.Count - 1;
	}

	/// <summary>
	/// What a probe hands over instead, and why it may.
	/// </summary>
	/// <remarks>
	/// A probe exists only for a streamed publication, and a publication whose rules ask
	/// for the input is refused a stream (<c>Retention</c>). So a probe that runs at all
	/// runs over states that never name it — and it recognizes without materializing
	/// besides, which is the other half of the same guarantee.
	/// </remarks>
	const string NoInput = ", null!";

	/// <param name="context">
	/// The type of the grammar's context where the machine takes one, which a probe is then handed
	/// and hands on: a streamed publication passes it to every part it reads.
	/// </param>
	/// <param name="locating">
	/// Whether the engine asks if the reading locates (<see cref="UsesLocating"/>): a probe reads for a
	/// stream, which locates nothing.
	/// </param>
	public static string RenderProbe(string name, string engine, int entry, bool powers, bool input, string? context = null, bool locating = false)
	{
		var file = new Writer(0);

		using (file.Block(
			$"static int {name}(global::System.ReadOnlySpan<char> text, int pos, " +
			$"ref {CSharpEmitter.FailureType} failure{(context is null ? "" : $", {context} context")})"))
		{
			file.Line("object? ignored;");
			file.Line(
				$"return {engine}(text, pos, {entry}, -1{(powers ? ", 0" : "")}, " +
				$"false, false{(input ? NoInput : "")}{(context is null ? "" : ", context")}{(locating ? ", -1" : "")}, ref failure, out ignored);");
		}

		return file.ToString();
	}

	public static string RenderSyncProbe(string name, string engine, int entry, bool powers, bool input, string? context = null, bool locating = false)
	{
		return RenderProbe(name, engine, entry, powers, input, context, locating);
	}

	/// <param name="root">The rule the wrapper reads.</param>
	/// <param name="name">The wrapper's name.</param>
	/// <param name="engine">The engine it calls.</param>
	/// <param name="whole">Whether the rule must end where the text does.</param>
	/// <param name="materialize">
	/// Whether the wrapper hands back the rule's value. A wrapper that only says how far the rule reads
	/// passes false: the value is built when it is wanted, and a construction that throws does not
	/// throw for a reading that only measured.
	/// </param>
	public string RenderWrapper(RuleSymbol root, string name, string engine, bool whole, bool materialize = true)
	{
		var file  = new Writer(0);
		var type  = _results.QualifiedOf(root);
		var output = type is null ? "" : $", out {type} value";
		var entry = Numbered(whole ? _wholeEntries[root] : _entries[root]);
		var lead  = !whole && _leadEntries.TryGetValue(root, out var trivia) ? Numbered(trivia) : (int?)null;
		var strength = _graph.Climbing.ContainsKey(root) ? ", int power" : "";
		var enginePower = _graph.Climbing.Count > 0
			? ", " + (_graph.Climbing.ContainsKey(root) ? "power" : "0")
			: "";

		using (file.Block(
			$"static int {name}({InputType} text, int pos, " +
			$"{strength.TrimStart(',', ' ')}{(strength.Length > 0 ? ", " : "")}" +
			$"ref {CSharpEmitter.FailureType} failure{output}{InputParameter}{TokensParameter}{ContextParameter}{ReadingParameter})"))
		{
			// What a wrapper that does not materialize reads of the engine is the extent alone, so
			// it declares nothing to be written and not read.
			var recognized = materialize ? "recognized" : "_";

			if (materialize)
				file.Line("object? recognized;");

			// The trivia where the reading begins, and then the rule past it: what comes back says
			// where the value began (§6.3), and the trivia refusing is the trivia reading nothing.
			if (lead is { } leadEntry)
			{
				file.Line(
					$"var began = {engine}(text, pos, {leadEntry}, -1{enginePower}, " +
					$"false, true{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument}, ref failure, out {recognized});");
				file.Line();
				file.Line("if (began < 0) began = pos;");
				file.Line();

				// Where nothing reads it there is no field to write it into (CSharpEmitter.RecordsBegan).
				if (CSharpEmitter.RecordsBegan(_graph, OverKinds))
				{
					file.Line("failure.Began = began;");
					file.Line();
				}
			}

			// A reading nothing asks the value of may stand in a trace build over tokens (StandsUnbuilt),
			// and is not materialized: materializing is what runs the constructions.
			var unasked = materialize && StandsUnbuilt && whole && type is not null && !IsExtent(root);
			var builds  = unasked ? "!failure.Unasked" : materialize ? "true" : "false";

			file.Line(
				$"var end = {engine}(text, {(lead is null ? "pos" : "began")}, {entry}, {ValueRule(root)}{enginePower}, " +
				$"{(whole ? "true" : "false")}, {builds}{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument}, ref failure, out {recognized});");

			// An extent root needs nothing that came back: the wrapper handed the position in
			// and was told the position reached, which is the whole of the answer.
			// A whole parse with trivia around the rule says where the rule began and ended (CompileWhole).
			if (IsExtent(root) && whole && SpansWhole(root))
				file.Line($"value = end < 0 ? default : {Span("failure.Began", "failure.Ended - failure.Began")};");
			else if (IsExtent(root))
				file.Line($"value = end < 0 ? default : {Span(lead is null ? "pos" : "began", lead is null ? "end - pos" : "end - began")};");
			else if (type is not null)
				file.Line(materialize
					? $"value = end < 0{(unasked ? " || failure.Unasked" : "")} ? default! : ({type})recognized!;"
					: "value = default!;");

			file.Line("return end;");
		}

		return file.ToString();
	}

	public string RenderEngine(string name, Action<string>? declaration = null)
	{
		// The engine's tables and parts are named by this machine's tag, as the engine itself is.
		System.Diagnostics.Debug.Assert(name == Tag.Named("Recognize"), $"the engine '{name}' is not named by its machine's tag");

		var file = new Writer(0);

		var strength  = _graph.Climbing.Count > 0 ? ", int initialPower" : "";
		var hasValues = false;

		foreach (var rule in _rules)
			hasValues |= ValueRule(rule) >= 0;

		if (hasValues)
			EnsureMaterializer();

		WriteFoldsSoFar();

		PlanLayout();
		// Large split machines would otherwise put thousands of case labels back
		// into the outer dispatcher, defeating the JIT budget of the parts.
		var indexedDispatch = Divided && Dispatching().Count > 1000;

		if (indexedDispatch)
		{
			var dispatch = Dispatching();
			var numbered = Enumerable.Range(0, _parts.Count)
				.SelectMany(part => Numbering(dispatch, part).Select(state => (State: state, Part: part)))
				.ToArray();
			var table    = Enumerable.Repeat(-1, numbered.Max(one => one.State) + 1).ToArray();

			table[Return] = Return;
			table[Accept] = Accept;
			table[Fail]   = Fail;

			foreach (var one in numbered)
				table[one.State] = one.Part + First;

			var field = $"static readonly int[] {Tag.Named("RecognizeDispatch")} = new int[] {{ {string.Join(", ", table)} }};";

			if (declaration is null)
			{
				file.Line(field);
				file.Line();
			}
			else
			{
				declaration(field);
			}
		}

		if (CountsRules && _nestedCaptures.Count > 0)
		{
			file.Line("#if DOTGRAM_COUNTS");
			file.Line("// The records a close searched back over for its opening, for a test that counts them;");
			file.Line("// compiled only under DOTGRAM_COUNTS, which no project defines, and not a supported setting.");
			file.Line($"internal static long {Searched} = 0;");
			file.Line("#endif");
			file.Line();
		}

		if (CountsRules && _walksTurns)
		{
			file.Line("#if DOTGRAM_COUNTS");
			file.Line("// The records the end of a recovering turn looked at, for a test that counts them;");
			file.Line("// compiled only under DOTGRAM_COUNTS, which no project defines, and not a supported setting.");
			file.Line($"internal static long {TurnWalked} = 0;");
			file.Line("#endif");
			file.Line();
		}

		if (CountsRules && _scansRuns)
		{
			file.Line("#if DOTGRAM_COUNTS");
			file.Line("// The characters the runs stepped over, for a test that counts them; compiled only under");
			file.Line("// DOTGRAM_COUNTS, which no project defines, and not a supported setting.");
			file.Line($"internal static long {Scanned} = 0;");
			file.Line("#endif");
			file.Line();
		}

		DeclareStepped(file);

		if (CountsRules && _putsOut)
		{
			file.Line("#if DOTGRAM_COUNTS");
			file.Line("// The records a commit looked at for ways back to put out, for a test that counts them;");
			file.Line("// compiled only under DOTGRAM_COUNTS, which no project defines, and not a supported setting.");
			file.Line($"internal static long {PassedOver} = 0;");
			file.Line("#endif");
			file.Line();
		}

		using (file.Block(
			$"static int {name}({InputType} text, int pos, int state, " +
			$"int rootRule{strength}, bool whole, bool materialize{InputParameter}{TokensParameter}{ContextParameter}{ReadingParameter}, " +
			$"ref {CSharpEmitter.FailureType} failure, out object? recognized)"))
		{
			file.Line("recognized = null;");
			file.Line();

			// Settled before a line of it is written, because what it decides — which states
			// exist — is what says which of the locals below anything still reads.
			PlanLayout();

			// Written with the numbers the layout gave the states it names.
			if (_asksCalls)
				_extra.Add(AskedCallsHelper());

			file.Line("Parser_DotGram parser = null!;");
			file.Line("RentParser_DotGram(ref parser);");
			// Whoever handed it over takes it back: a caller that pools its own gets it
			// returned through the hook, and one that said nothing gets the default pool.
			file.Line("var lent = parser != null;");
			file.Line("parser ??= Recycled_DotGram();");

			// Where the text it was handed begins in the input, for the values it locates.
			if (Places)
				file.Line("parser.Origin = failure.Origin;");

			// And the lines before it, for the recoveries it reads that tell one.
			if (PlacesLines)
			{
				file.Line("parser.OriginLine = failure.OriginLine;");
				file.Line("parser.OriginColumn = failure.OriginColumn;");
				file.Line("parser.OriginSkip = failure.OriginSkip;");
			}

			file.Line();

			using (file.Block("try"))
			{
				// Where a reading begins again once it remembers the endings of its calls (Machine.CallEnds.cs).
				EndsRestart(file);

				file.Line("var entries = parser.Entries;");

				// What the check at a marked rule's calls keeps (Machine.Reentry.cs).
				RenderEngineReentryLocals(file);

				file.Line("var p       = pos;");
				file.Line("var call    = -1;");
				file.Line("var atomic  = -1;");
				file.Line("var repeat  = -1;");
				file.Line("var lookahead = -1;");

				if (_usesNegating)
					file.Line("var negating = 0;");
				if (CountsSeam)
					file.Line("var seaming = 0;");
				if (_graph.Climbing.Count > 0)
					file.Line("var power   = initialPower;");
				if (_recoveries.Count > 0)
				{
					// How far the element got, which is at least where it began: an element refused at
					// its start, where every refusal was inside a look, raises it nowhere, and a reach
					// of nought put its stop at the beginning of the text.
					file.Line("var reach   = pos;");

					// Read only by a recovering repetition's search for its synchronization, which a
					// grammar whose recoveries are all out of the engine's reach does not write: a
					// rule that recovers and is only looked ahead at is scanned, not run in states.
					if (_recoveringStates.Count > 0 && Written(_recoveringStates[0].Asked))
						file.Line("var syncFrom = 0;");

					RecoveryLocals(file);
				}

				// Where the segment a recognizer of the host is called in ends, as far as the last one
				// found it (CSharpEmitter.SegmentOf).
				if (CutsSegment())
				{
					file.Line("var segmentFrom = 0;");
					file.Line("var segmentEnd  = -1;");
				}

				if (UsesChar)
					file.Line(BufferedBytes ? "var c       = 0;" : "var c       = '\\0';");
				file.Line("string[]? expected = null;");
				// Set where a room check fails and read where a failure is recorded, so
				// what it says is of the furthest failure and not of any (§7.5).

				// One per repetition written as a loop, and only where the way out that reads
				// it was kept: a turn that cannot fail after consuming has no way back to
				// write, and its state is dropped as unreachable.
				var depths = new HashSet<int>();

				foreach (var turn in _turns)
					if (Written(turn.State))
						depths.Add(turn.Depth);

				for (var i = 0; i <= _depth + _turns.Count; i++)
					if (depths.Contains(i))
						file.Line($"var turn{i} = 0;");

				DeclareRanOuts(file);
				if (_usesCompleted)
					file.Line("var completedCall = -1;");

				EndsLocals(file);

				// Declared only where a written state reads or writes it: a rule every
				// call of which was compiled as a site leaves its own states unreachable,
				// and an unused local is a warning in somebody else's build.
				for (var i = 0; i < _captures; i++)
					if (_textCaptures.Contains(i) && !_nestedCaptures.Contains(i) && UsesCapture(i))
						file.Line($"var capture{i} = 0;");

				for (var i = 0; i < _captures; i++)
					if (_nestedCaptures.Contains(i) && UsesOpened(i))
						file.Line($"var opened{i} = -1;");

				foreach (var slot in _bindingSlots.Values.OrderBy(static slot => slot))
					if (UsesBound(slot))
						file.Line($"var bound{slot} = -1;");

				foreach (var id in _ruleIds.Values.OrderBy(static id => id))
					if (_marksStarts && UsesBegan(id))
						file.Line($"var began{id} = -1;");

				file.Line();
				// The reading's own first entry is the root's call, and says the root's `on fail` where
				// it is popped open (SaidOnFail): which root, by the state the reading begins at. Popped
				// only where the root itself refused — past its end the call has returned, and a whole
				// parse refused for what follows it is not the root's refusal.
				var saying = _tracedRoots
					.Where   (pair => SaysOf(pair.Value) is not null)
					.Select  (pair => (State: Numbered(pair.Key), Said: SaidOnFail(SaysOf(pair.Value)!)))
					.Distinct()
					.OrderBy (static one => one.State)
					.ToList  ();

				if (saying.Count > 0)
					file.Line(
						"var rootSays = state switch { " +
						string.Concat(saying.Select(static one => $"{one.State} => {-1 - one.Said}, ")) +
						"_ => 0 };");

				file.Line(
					$"entries.Add(new ParserEntry(ParserEntry.Call, {Accept}, pos, -1, -1, -1, -1, " +
					$"{(saying.Count > 0 ? "rootSays" : "0")}, rootRule));");
				file.Line("call = 0;");
				TraceRoot(file);
				file.Line("Step_DotGram(\"enter\", state, p, entries.Count, text, \"\");");

				// The hottest block there is: every return from a rule and every resumption
				// after a failure comes through it. Written here, before the states, rather
				// than after all of them — a jump to the far end of a method this size is a
				// jump out of whatever the processor had ready.
				//
				// Fallen into rather than jumped to: the entry above is the line before it.
				file.Line("Dispatch:");

				using (file.Block(indexedDispatch
					? $"switch ((uint)state < (uint){Tag.Named("RecognizeDispatch")}.Length ? {Tag.Named("RecognizeDispatch")}[state] : -1)"
					: "switch (state)"))
				{
					file.Line($"case {Return}: goto Return;");
					file.Line($"case {Accept}: goto Accept;");
					file.Line($"case {Fail}:   expected = null; goto Fail;");

					// Only the states something can actually arrive at through the dispatch,
					// which is far from all of them: see `Dispatched`.
					if (!Divided)
					{
						foreach (var state in Numbering(Dispatched()))
							file.Line($"case {state}: goto {Label(state)};");
					}
					else
					{
						// Written in more than one method, so the dispatch calls the one a
						// state is written in rather than jumping to it. What comes back is
						// where to go on from, which is this same dispatch again — except a
						// failure, which carries what it was expecting and must not go
						// through the case below that clears it.
						//
						// Left as a switch, and measured: numbering the states in written
						// order makes each part's cases a run, which is what lets the C#
						// compiler lay one jump table over them. Asking the same question as
						// a bisected chain of range tests — the shape the generated lexer's
						// transition table was chosen over a switch for — cost 5-8% on every
						// `SqlStandard92` input but the two shortest. The lexer's answer does
						// not carry: there the next state varies with the character and the
						// indirect branch is unpredictable, and here the parse returns to a
						// handful of the same states over and over, which is the case a
						// branch predictor has no trouble with and four unpredictable
						// comparisons cannot beat.
						var cases = Dispatching();

						for (var part = 0; part < _parts.Count; part++)
						{
							var any = false;

							if (indexedDispatch)
							{
								any = Numbering(cases, part).Any();
								if (any) file.Line($"case {part + First}:");
							}
							else
								foreach (var one in Numbering(cases, part))
								{
									file.Line($"case {one}:");
									any = true;
								}

							if (!any)
								continue;

							using (file.Indent())
							{
								file.Line($"state = {Tag.Named("RecognizePart", part)}(text, ref failure);");
								file.Line($"if (state == {Fail}) goto Fail;");
								file.Line("goto Dispatch;");
							}
						}
					}

					file.Line("default: expected = null; goto Fail;");
				}

				if (!Divided)
					RenderStates(file, dispatched: true);

				file.Line();
				file.Line("Return:");
				file.Line("global::System.Diagnostics.Debug.Assert(call >= 0 && call < entries.Count);");
				file.Line("var returned = entries[call];");
				file.Line(
					"global::System.Diagnostics.Debug.Assert(" +
					"returned.Kind == ParserEntry.Call || returned.Kind == ParserEntry.Completed);");

				if (Tracing is not null)
					file.Line("failure.Trace?.Returned(call, p);");
				file.Line("state = returned.State;");

				if (_graph.Climbing.Count > 0)
					file.Line("power = returned.Power;");

				// A reading of the trivia returned: counted back, and the entry, where it stays below
				// others, no longer counts as one when Fail: takes it back.
				if (CountsSeam)
				{
					using (file.Block("if (returned.RuleIndex == -2)"))
					{
						file.Line("seaming--;");
						file.Line("if (entries.Count != call + 1) entries[call] = new ParserEntry(returned.Kind, returned.State, returned.Position, returned.CallIndex, returned.AtomicIndex, returned.RepeatIndex, returned.LookaheadIndex, returned.Value, -1" + (_graph.Climbing.Count > 0 ? ", returned.Power" : "") + ");");
					}
				}

				file.Line("var previousCall = returned.CallIndex;");

				if (_usesCompleted)
					file.Line("completedCall = call;");

				file.Line("repeat = returned.RepeatIndex;");
				file.Line("lookahead = returned.LookaheadIndex;");
				file.Line();

				using (file.Block("if (returned.RuleIndex >= 0)"))
				{
					file.Line(
						"entries[call] = new ParserEntry(ParserEntry.Completed, returned.State, " +
						"returned.Position, returned.CallIndex, returned.AtomicIndex, " +
						"returned.RepeatIndex, returned.LookaheadIndex, p, returned.RuleIndex" +
						(_graph.Climbing.Count > 0 ? ", returned.Power" : "") + ");");
				}
				if (Caches)
				{
					using (file.Block("else if (entries.Count == call + 1)"))
					{
						file.Line("parser.Truncate(call, entries);");
						file.Line("entries.RemoveAt(call);");
					}
				}
				else
				{
					file.Line("else if (entries.Count == call + 1)");
					file.Then("entries.RemoveAt(call);");
				}

				file.Line();
				EndsReturned(file);
				file.Line("call = previousCall;");
				file.Line("Step_DotGram(\"return\", state, p, entries.Count, text, \"\");");
				file.Line("goto Dispatch;");

				file.Line();
				file.Line("Accept:");
				file.Line(BufferedInput
					? $"if (whole && text.Peek(p, out _)) {{ expected = {EndOfInputExpected()}; goto Fail; }}"
					: $"if (whole && p != text.Length) {{ expected = {EndOfInputExpected()}; goto Fail; }}");

				EndsAccepted(file);

				if (hasValues || _recoveryPlans.Count > 0)
				{
					using (file.Block("if (materialize)"))
					{
						if (hasValues)
						{
							// A call rather than the walk written out here, and the same call
							// either way. What it buys is the size of the method around it:
							// this one is the whole automaton, and docs/internal/next.md's "Future
							// optimization gate" measured that its size is the one thing
							// still worth moving. It also puts a name on the walk, which is
							// the difference between a profile that can say what
							// materialization costs and one that cannot.
							using (file.Block("if (rootRule >= 0)"))
							{
								file.Line("var values = parser.Materialization(entries.Count);");
								DeclareTables(file);

								if (Caches)
								{
									file.Line("var built  = parser.Materialized();");
									file.Line("if (!built[0]) values[0] = parser;");
								}

								// What a construction built where it was read threw is thrown once the reading it was
								// raised in is accepted (BuildsInOrder), as the methods throw what they held.
								if (HoldsOrdered)
									file.Line("if (parser.Held(entries.Count) is { } held) held.Thrown.Throw();");

								SpanRootFrame(file);
								file.Line($"{Tag.Named("Materialize")}(text, parser, entries{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument});");
								RootValue(file);
							}
						}
						if (_recoveryPlans.Count > 0)
						{
							if (hasValues)
								file.Line("else");
							using (file.Block(""))
							{
								file.Line();
								ReportRecoveries(file);
							}
						}
					}
				}

				file.Line("return p;");

				file.Line();
				file.Line("Fail:");

				CountStep(file);

				// The calls open where the failure was (below), read before anything is skipped.
				if (_saidOnFail.Count > 0)
					file.Line("var open = call;");

				// Nor does a refusal that says so (Unrecorded): it unwinds past the record.
				if (Sentinel is not null)
					file.Line($"if (global::System.Object.ReferenceEquals(expected, {Sentinel})) goto Unwind;");

				// Refused inside a lexeme's own states where its call began, it is said as its call says it
				// (LexemeCalled), as a door says it where the body is read in place (CompileNaming); and
				// anywhere in a call made inside a look, whose refusal is said where the look began.
				if (_lexemeCalls.Count > 0)
					file.Line($"if (expected != null && call >= 0 && entries[call].Value > 0 && (p == entries[call].Position || call > lookahead && lookahead >= 0)) expected = {Tag.Named("Lexeme")}(entries[call].Value);");

				// A lookahead records nothing, and neither does a quiet reading — which still writes
				// down how far it got where that is kept (KeepsDoors).
				var recording = Quiets ? "lookahead < 0 && !failure.Quiet" : "lookahead < 0";

				file.Line($"if ({(KeepsDoors ? "lookahead < 0" : recording)} && p > failure.Position)");

				using (file.Block(""))
				{
					file.Line("failure.Position = p;");

					using (KeepsDoors ? file.Block("if (!failure.Quiet)") : null)
					{
						file.Line("failure.Expected = expected;");
						file.Line("failure.ExpectedMore?.Clear();");
					}
				}

				// Inside a positive look nothing is recorded, and a refusal at the end of the input marks it
				// as run out, which the look reads where it is refused (§7.5); not inside a negative one.
				if (_arenaLooks)
					file.Line($"else if (lookahead >= 0{(_usesNegating ? " && negating == 0" : "")} && {Past("p")} && p + 1 > failure.OutOfInput) failure.OutOfInput = p + 1;");

				file.Line($"else if ({recording} && p == failure.Position && expected != null)");

				using (file.Block(""))
				{
					file.Line("Tie_DotGram(ref failure, expected);");
				}

				if (_recoveries.Count > 0)
				{
					file.Line("if (lookahead < 0 && p > reach)");
					file.Then("reach = p;");
					RecoveryReaches(file);
				}

				if (Tracing is not null)
				{
					file.Line("if (lookahead < 0)");
					file.Then("failure.Trace?.Refused(p, expected);");
				}

				file.Line("Step_DotGram(\"fail\", state, p, entries.Count, text, \"\");");
				file.Line();

				// The calls open where the failure was, innermost first: one popped while it is open
				// refused, and one of a rule that says its own refusal says it where it was entered
				// and the furthest refusal stands no further (§7.5), as the reader says it at a call.
				if (Sentinel is not null)
					file.Line("Unwind:");

				using (file.Block("while (entries.Count > 0)"))
				{
					file.Line("var last = entries.Count - 1;");
					file.Line("var entry = entries[last];");

					if (Caches)
						file.Line("parser.Truncate(last, entries);");

					file.Line("entries.RemoveAt(last);");
					file.Line();

					if (_saidOnFail.Count > 0)
					{
						using (file.Block("if (last == open && entry.Kind == ParserEntry.Call)"))
						{
							// Recorded as Fail: records: the furthest refusal, or one tied with it.
							using (file.Block($"if (entry.Value < 0 && entry.LookaheadIndex < 0{(Quiets ? " && !failure.Quiet" : "")} {(CountsSeam ? $" && (seaming == 0 || {RanOut("entry.Position")})" : "")} && failure.Position <= entry.Position)"))
							{
								file.Line("string[] said;");

								using (file.Block("switch (-1 - entry.Value)"))
								{
									for (var at = 0; at < _saidOnFail.Count; at++)
									{
										_expectedUsed.Add(_saidOnFail[at]);
										file.Line($"case {at}: said = {_saidOnFail[at]}; break;");
									}

									file.Line($"default: said = {_saidOnFail[0]}; break;");
								}

								using (file.Block("if (entry.Position > failure.Position)"))
								{
									file.Line("failure.Position = entry.Position;");
									file.Line("failure.Expected = said;");
									file.Line("failure.ExpectedMore?.Clear();");
								}

								file.Line("else");
								file.Then("Tie_DotGram(ref failure, said);");
							}

							file.Line("open = entry.CallIndex;");
						}

						file.Line();
					}

					using (file.Block("if (entry.Kind == ParserEntry.Choice)"))
					{
						file.Line("state  = entry.State;");
						file.Line("p      = entry.Position;");
						file.Line("call   = entry.CallIndex;");
						file.Line("atomic = entry.AtomicIndex;");
						file.Line("repeat = entry.RepeatIndex;");
						file.Line("lookahead = entry.LookaheadIndex;");

						if (Ceiled)              file.Line("power  = entry.Power;");
						if (Tracing is not null) file.Line("failure.Trace?.Resumed(call);");
						if (Caches)              file.Line("parser.Reopen(call, entries);");

						file.Line("Step_DotGram(\"resume\", state, p, entries.Count, text, \"\");");
						file.Line("goto Dispatch;");
					}

					if (_usesTurns)
					{
						using (file.Block("if (entry.Kind == ParserEntry.TurnDone)"))
						{
							file.Line("var counted = entries[entry.RepeatIndex];");
							file.Line();
							file.Line("global::System.Diagnostics.Debug.Assert(counted.Kind == ParserEntry.Repeat);");
							// A turn of a repetition that ends at one standing still hands back where it
							// began, which is where the turn being read begins again.
							file.Line(
								"entries[entry.RepeatIndex] = new ParserEntry(ParserEntry.Repeat, 0, " +
								"counted.Position, counted.CallIndex, counted.AtomicIndex, " +
								"counted.RepeatIndex, counted.LookaheadIndex, counted.Value - 1, " +
								(_usesStandingTurns ? "entry.State != 0 ? entry.Value : counted.RuleIndex" : "counted.RuleIndex") + ");");
							file.Line("Step_DotGram(\"give a turn back\", entry.RepeatIndex, entry.Position, entries.Count, text, \"\");");
							file.Line("continue;");
						}
					}

					if (_usesLoopExits)
					{
						using (file.Block("if (entry.Kind == ParserEntry.LoopExit)"))
						{
							// Only the latest exit of its loop is live. Its Repeat entry —
							// always below it, so always still there — says where the last
							// completed turn ended; an exit standing anywhere else is a
							// turn the parse has since gone past.
							file.Line(
								"if (entry.RepeatIndex < 0 || " +
								"entries[entry.RepeatIndex].Kind != ParserEntry.Repeat || " +
								"entries[entry.RepeatIndex].RuleIndex != entry.Position)");
							file.Then("continue;");
							file.Line();
							file.Line("state  = entry.State;");
							file.Line("p      = entry.Position;");
							file.Line("call   = entry.CallIndex;");
							file.Line("atomic = entry.AtomicIndex;");
							file.Line("repeat = entry.RepeatIndex;");
							file.Line("lookahead = entry.LookaheadIndex;");

							if (Ceiled)              file.Line("power  = entry.Power;");
							if (Tracing is not null) file.Line("failure.Trace?.Resumed(call);");
							if (Caches)              file.Line("parser.Reopen(call, entries);");

							file.Line("Step_DotGram(\"resume exit\", state, p, entries.Count, text, \"\");");
							file.Line("goto Dispatch;");
						}
					}

					if (_usesRuns)
					{
						using (file.Block("if (entry.Kind == ParserEntry.Run)"))
						{
							file.Line("if (entry.Value <= entry.Position) continue;");
							file.Line();
							file.Line("state  = entry.State;");
							file.Line("p      = entry.Value - 1;");
							file.Line("call   = entry.CallIndex;");
							file.Line("atomic = entry.AtomicIndex;");
							file.Line("repeat = entry.RepeatIndex;");
							file.Line("lookahead = entry.LookaheadIndex;");
							if (Ceiled)
								file.Line("power  = entry.Power;");
							file.Line(
								"entries.Add(new ParserEntry(ParserEntry.Run, entry.State, entry.Position, " +
								"entry.CallIndex, entry.AtomicIndex, entry.RepeatIndex, " +
								$"entry.LookaheadIndex, p{(Ceiled ? ", -1, power" : "")}));");
							if (Tracing is not null)
								file.Line("failure.Trace?.Resumed(call);");
							if (Caches)
								file.Line("parser.Reopen(call, entries);");
							file.Line("Step_DotGram(\"shorten run\", state, p, entries.Count, text, \"\");");
							file.Line("goto Dispatch;");
						}

						file.Line();
					}

					TurnsUnwound(file);

					if (_captures > 0 || _constructs.Count > 0 || _recoveries.Count > 0 || _usesDead ||
						_marks.Count > 0 || _marksStarts)
					{
						var ignored =
							"entry.Kind == ParserEntry.Capture || entry.Kind == ParserEntry.Construct || " +
							"entry.Kind == ParserEntry.RuleCapture";

						// An opening is a mark and not a way back, and taking it away again
						// is the whole of what unwinding owes it; so is where a rule written in
						// place began (MarkStart).
						if (_nestedCaptures.Count > 0 || _marksStarts)
							ignored += " || entry.Kind == ParserEntry.CaptureOpen";

						// The same: a mark is a record and not a way back, and popping it is
						// everything unwinding owes it.
						if (_marks.Count > 0)
							ignored += " || entry.Kind == ParserEntry.StateSet || " +
								"entry.Kind == ParserEntry.StateEnd";

						if (_recoveries.Count > 0)
							ignored += " || entry.Kind == ParserEntry.Recovery || " +
								"entry.Kind == ParserEntry.PendingRecovery";

						// Passed over rather than acted on: it was a way back until something
						// committed past it, and what it is now is a hole in the stack that
						// keeps the indexes either side of it meaning what they meant.
						if (_recoveries.Count > 0 || _usesDead)
							ignored += " || entry.Kind == ParserEntry.Dead";

						file.Line($"if ({ignored})");
						file.Then("continue;");
						file.Line();
					}

					using (file.Block("if (entry.Kind == ParserEntry.Call || entry.Kind == ParserEntry.Completed)"))
					{
						// A call still open fails here, and one that returned is taken back.
						if (Tracing is not null) file.Line("failure.Trace?.Popped(last);");
						if (CountsSeam)          file.Line("if (entry.RuleIndex == -2) seaming--;");

						// What a reading remembers of the call, or how many calls it has taken back (Machine.CallEnds.cs).
						EndsPopped(file);

						file.Line("call   = entry.CallIndex;");
						file.Line("atomic = entry.AtomicIndex;");
						file.Line("repeat = entry.RepeatIndex;");
						file.Line("lookahead = entry.LookaheadIndex;");

						if (_graph.Climbing.Count > 0)
							file.Line("power  = entry.Power;");

						file.Line("p      = entry.Position;");
					}
					using (file.Block("else if (entry.Kind == ParserEntry.Atomic)"))
					{
						file.Line("atomic = entry.AtomicIndex;");
						file.Line("repeat = entry.RepeatIndex;");
						file.Line("lookahead = entry.LookaheadIndex;");
					}
					using (file.Block("else if (entry.Kind == ParserEntry.Repeat)"))

					{
						file.Line("p      = entry.Position;");
						file.Line("call   = entry.CallIndex;");
						file.Line("atomic = entry.AtomicIndex;");
						file.Line("repeat = entry.RepeatIndex;");
						file.Line("lookahead = entry.LookaheadIndex;");
					}

					// A way back that hands out a remembered call's endings (Machine.CallEnds.cs).
					EndsUnwound(file);
					file.Line("else");

					using (file.Block(""))
					{
						file.Line("global::System.Diagnostics.Debug.Assert(entry.Kind == ParserEntry.Lookahead);");
						file.Line("p         = entry.Position;");
						file.Line("call      = entry.CallIndex;");
						file.Line("atomic    = entry.AtomicIndex;");
						file.Line("repeat    = entry.RepeatIndex;");
						file.Line("lookahead = entry.LookaheadIndex;");
						file.Line();
						file.Line("if (entry.Value == 0)");

						using (file.Block(""))
						{
							file.Line("state = entry.State;");

							if (_usesNegating)
								file.Line("negating--;");

							using (file.Block("if (entry.RuleIndex >= 0)"))
							{
								file.Line(
									"entries.Add(new ParserEntry(ParserEntry.Capture, entry.RuleIndex, p, " +
									"call, atomic, repeat, lookahead, p));");
								file.Line(
									$"Step_DotGram(\"capture negative lookahead\", entry.RuleIndex, p, entries.Count, text, \"\");");
							}

							if (Tracing is not null)
								file.Line("failure.Trace?.Resumed(call);");

							file.Line("Step_DotGram(\"negative lookahead succeeds\", state, p, entries.Count, text, \"\");");
							file.Line("goto Dispatch;");
						}

						// A look that refused refuses the reading where it began, which is how far
						// the parse got: what the look tried past it was recorded nowhere, the look
						// recording nothing, and without this a look that read its rule in states
						// left the refusal wherever the reading had been before it (§7.5). Not one
						// in the seam (Unrecorded), entered with 2 for its value.
						file.Line();

						// What the body marked is put back, and the look is starved where it began where
						// its body ran out: a literal of it marked the input, or a test was refused at the
						// end (below). Refused there, it is refused where it stands (§7.5).
						if (_arenaLooks)
						{
							file.Line("var keptMark = entry.RuleIndex;");
							file.Line("if (failure.OutOfInput > p && p + 1 > keptMark) keptMark = p + 1;");
							file.Line("failure.OutOfInput = keptMark;");
						}

						file.Line($"if ({(_unrecordsLooks ? $"(entry.Value == 1 || {(CountsSeam ? "seaming == 0 || " : "")}{RanOut("p")}) && " : "")}{(KeepsDoors ? "lookahead < 0" : Quiets ? "lookahead < 0 && !failure.Quiet" : "lookahead < 0")} && p > failure.Position)");

						using (file.Block(""))
						{
							file.Line("failure.Position = p;");

							using (KeepsDoors ? file.Block("if (!failure.Quiet)") : null)
							{
								file.Line("failure.Expected = null;");
								file.Line("failure.ExpectedMore?.Clear();");
							}
						}
					}
				}

				if (_recoveries.Count > 0 && _settings.Starves)
					file.Line("failure.Reach = reach;");

				file.Line();
				file.Line("return -1;");

				// Local functions, so that the C# compiler writes the frame carrying what
				// crosses between them and every state goes on naming the same variables.
				// `text` is the one thing that cannot be carried in it — a ref struct is not
				// a field of anything — so it is handed over instead.
				if (Divided)
				{
					for (var part = 0; part < _parts.Count; part++)
					{
						file.Line();

						using (file.Block(
							$"int {Tag.Named("RecognizePart", part)}({InputType} text, " +
							$"ref {CSharpEmitter.FailureType} failure)"))
						{
							using (file.Block("switch (state)"))
								foreach (var one in Numbering(Dispatching(), part))
									file.Line($"case {one}: goto {Label(one)};");

							file.Line("goto Leave;");

							RenderStates(file, dispatched: true, part);

							file.Line();
							file.Line("Leave:");
							file.Line("return state;");
						}
					}
				}

			}

			file.Line("finally");

			using (file.Block(""))
			{
				file.Line("parser.Reset();");
				file.Line("if (lent) ReturnParser_DotGram(parser); else Recycle_DotGram(parser);");
			}
		}

		RenderEngineReentry(file);

		_arenaRendered = true;

		return Reaching(file.ToString());
	}

	/// <summary>Whether the arena was rendered: the sentinel (<see cref="Sentinel"/>) is declared only where it was, as the arena's <c>Fail:</c> reads it.</summary>
	bool _arenaRendered;

	/// <summary>
	/// Where a state written before every recovering repetition was compiled raises how far each
	/// one's element got: the line that stands for them is written as one line a repetition, now
	/// that they are all known (<see cref="RecordGivenBack"/>).
	/// </summary>
	string Reaching(string text)
	{
		if (text.IndexOf(ReachesMarker, StringComparison.Ordinal) < 0)
			return text;

		var lines = new List<string>();

		foreach (var line in text.Split([Lines.Ending], StringSplitOptions.None))
		{
			var marker = line.IndexOf(ReachesMarker, StringComparison.Ordinal);

			if (marker < 0)
			{
				lines.Add(line);

				continue;
			}

			var indent   = line.Substring(0, marker);
			var from     = marker + ReachesMarker.Length;
			var position = line.Substring(from, line.IndexOf("*/", from, StringComparison.Ordinal) - from);

			for (var id = 0; id < _recoveringStates.Count; id++)
			{
				lines.Add($"{indent}if ({position} > reach{id})");
				lines.Add($"{indent}\treach{id} = {position};");
			}
		}

		return string.Join(Lines.Ending, lines);
	}

	/// <summary>
	/// Stands for the lines that raise how far each recovering repetition's element got to the
	/// position named after it, up to the end of the comment (<see cref="Reaching"/>).
	/// </summary>
	const string ReachesMarker = "/*RECOVERING_REACHES ";

	/// <summary>
	/// Every state <see cref="PlanLayout"/> decided is written, in the order it decided,
	/// each followed by the one it jumps to where that saves the jump.
	/// </summary>
	/// <remarks>
	/// Shared between <see cref="RenderEngine"/> and <see cref="RenderFlat"/>: both write a
	/// state table, one inside the shared automaton and one on its own, and it has to be the
	/// same writing either way — <see cref="PlanLayout"/> already decided what belongs in it.
	/// </remarks>
	/// <param name="dispatched">
	/// Whether a dispatch is written above these states, and so names some of them from
	/// outside. True for the engine; false for a lowered recognizer, which has none.
	/// </param>
	void RenderStates(Writer file, bool dispatched, int part = -1)
	{
		var order = part < 0 ? _order : _parts[part];

		// Which labels anything still names, once the jumps this method is about to drop are
		// gone. A state reached only by falling into it from the one above needs no label,
		// and writing one is a label C# warns about and a consumer's build may refuse. The
		// engine used to be exempt because its dispatch had a case for every written state;
		// now that it has one only for the states that can be resumed at, it needs the same
		// count as anything else — plus the labels those cases name.
		//
		// Worked out once for the whole machine. Not one of the four things that go into it
		// depends on which part is being written — they are the jumps in the finished
		// bodies, the states the dispatch lands on, the ones named from outside it, and the
		// ones a part is entered at — so computing it per part was the same answer found
		// again, over every body, with a regex, once per part.
		var named        = NamedForRender(dispatched);
		var cancellation = Ambient.Current.Cancellation;

		for (var written = 0; written < order.Count; written++)
		{
			cancellation.ThrowIfCancellationRequested();

			var i    = order[written];
			var body = _bodies[i];

			// Chained: what this state ends by jumping to is the state written next, so the
			// jump is the line after it either way. Within the part it is written in: the
			// state after the last of one part is the first of the next, and the jump
			// between them is a departure rather than a line that can be dropped.
			if (written + 1 < order.Count &&
				Tail(body) is { } onward &&
				onward == Number(order[written + 1] + First))
			{
				body = body.Substring(0, body.LastIndexOf($"goto {Label(onward)};", StringComparison.Ordinal));
			}

			if (part >= 0)
				body = Departing(body, i);

			file.Line();

			if (named.Contains(Number(i + First)))
				file.Line($"S{Number(i + First)}:");

			using (file.Block(""))
				file.Write(body);
		}
	}

	/// <param name="following">
	/// What the input must begin with once this node has matched, as far as that is known
	/// here — <see cref="FirstSets.First.All"/> where it is not. It is what tells a
	/// repetition whether handing input back could ever help, so it is threaded down the
	/// tree rather than looked up: a rule compiled into its caller follows that caller's
	/// text, and the same rule compiled on its own follows whatever any caller has.
	/// </param>
	int Compile(Node node, int next, FollowSets.Continuation following)
	{
		// The deepest recursion the generator has, a frame of kilobytes per level of a rule and of
		// what is compiled into it in place: where the stack runs low, the rest of it is compiled
		// on a stack of its own (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => Compile(node, next, following));

		// The seam is known by its nodes, not by the rule being compiled: the trivia is woven into
		// a publication's reading and inlined into the rules that call it, where its refusals are
		// recorded only where the input ran out (EmitTerminalFailure), and a rule read in place of a
		// call is read as the call stands. A rule both the trivia and the grammar call asks at run
		// time which it is being read for (Shared, `seaming`).
		if (InSeam(node) && (!_seamRule || SharedNode(node) != _sharedSeam))
		{
			var wasSeam   = _seamRule;
			var wasShared = _sharedSeam;

			_seamRule   = true;
			_sharedSeam = SharedNode(node);

			try
			{
				return Compile(node, next, following);
			}
			finally
			{
				_seamRule   = wasSeam;
				_sharedSeam = wasShared;
			}
		}

		if (_lowering && !ReferenceEquals(node, _speaking) &&
			(node is Node.Capture(_, Node.Call spoken) ? spoken : node as Node.Call) is { } called &&
			SaysOf(called.Rule) is { } says)
		{
			return CompileSaying(node, says, next, following);
		}

		if (_owners.TryGetValue(node, out var owner) &&
			_graph.Climbing.TryGetValue(owner, out var levels))
		{
			var tail  = levels.TryGetValue(node, out var level);
			var after = Ceils(owner) ? CeilingAfter(node) : null;

			// The ceiling an alternative leaves the next turn, set where it ends (§4.3.1): in
			// the high half of `power`, so that the arena's entries keep and restore it with the
			// strength. A base that leaves none has nothing to say.
			if (after is not null && (tail || after != "int.MaxValue"))
			{
				var set  = Reserve(out var setting);
				var high = after == "int.MaxValue" ? "0" : $"{int.Parse(after, System.Globalization.CultureInfo.InvariantCulture) + 1} << 16";

				setting.Line($"power = (power & 0xFFFF) | {high};");
				setting.Line($"goto {Label(setting, next)};");

				next = set;
			}

			if (tail)
			{
				var inner = CompileUnguarded(node, next, following);
				var state = Reserve(out var writer);

				// Not above the ceiling either: the high half is one more than the strength the
				// last operand was read at, and 0 — no ceiling — wraps to the largest unsigned.
				writer.Line(after is not null
					? $"if ({level} < (power & 0xFFFF) || (uint)((power >> 16) - 1) <= {level}u) {{ {Cleared()} goto Fail; }}"
					: $"if ({level} < power) {{ {Cleared()} goto Fail; }}");
				writer.Line($"goto {Label(writer, inner)};");

				return state;
			}
		}

		return CompileUnguarded(node, next, following);
	}

	/// <summary>
	/// Whether a rule this machine compiles carries a ceiling (<see cref="Ceils"/>): then `power`
	/// changes within a reading of a rule, not only across a call, and every entry a failure
	/// resumes at keeps it, to be put back with the position.
	/// </summary>
	bool Ceiled => _ceiled ??= _rules.Any(Ceils);

	bool? _ceiled;

	/// <summary>The strength an entry a failure resumes at keeps, where <see cref="Ceiled"/>; nothing otherwise.</summary>
	string KeptPower => Ceiled ? ", -1, power" : "";

	/// <summary>The nodes being compiled, or asked about, inside the braces they stand in over kinds.</summary>
	readonly HashSet<Node> _standing = NodeWalk.ByIdentity([]);

	/// <summary>
	/// Whether a node is read over kinds as if braced, and is not already inside its braces.
	/// </summary>
	/// <remarks>
	/// Over kinds a rule's answer stands (docs/syntax.md §4): once it has answered, nothing that
	/// fails after it sends the parse back into it — not even into a rule marked <c>?</c>, which
	/// gives back inside itself and not at its boundary. Inside a rule a choice is decided by the
	/// token in front of it and never revisited, and a repetition or an optional keeps what it
	/// read; only in a rule marked <c>?</c> is either revisited when something later in the rule
	/// fails. The engine, and the flat method lowered from it, revisit anything that matched, as
	/// they do over characters, so every call, and every choice and repetition of a rule not
	/// marked <c>?</c>, is read as if braced. Where what is braced leaves nothing to reopen the
	/// braces cost nothing (<see cref="Silent"/>). <see cref="Silent"/> asks the same question
	/// as the compile, so a node proved silent is compiled silent.
	/// <para>
	/// A choice the token in front of it decides (<see cref="Predictive"/>) is left as it is:
	/// no other alternative can begin there, so nothing could be revisited, and the dispatch on
	/// that token is the form it is compiled in rather than a chain of tries.
	/// </para>
	/// <para>
	/// Nor is anything that holds a repetition that recovers (<see cref="HoldsRecovery"/>). Such a
	/// repetition tries the complete continuation after it before each turn — §8.2, the whole
	/// rest of the parse and not the rest of its rule — and comes back for the turn when that
	/// fails (<see cref="CompileRecoveringRepeat"/>). Braces around it, or around a call, a
	/// choice or a repetition it stands in, would commit the probe's way out: <c>Row* recover
	/// ';' &amp; 'a' &amp; eof</c> refused <c>a;a</c>, and <c>Rows &amp; 'z'</c> with <c>Rows =
	/// Row* recover ';'</c> refused <c>a;z</c>, <c>Rows</c> answering with no element before
	/// <c>'z'</c> was tried. The probe is the recovery's machinery and not a reading the author
	/// chose; what it holds is braced as before.
	/// </para>
	/// </remarks>
	/// <summary>
	/// Whether an atomic group's contents are told that nothing after the group can fail
	/// (<see cref="FollowSets.Continuation.Committed"/>): over characters always; over kinds
	/// only inside a rule marked <c>?</c>, the one place a choice or a repetition is revisited
	/// there (§4). Elsewhere over kinds nothing gives a turn back whatever follows, and every
	/// call, choice and repetition is read as braced (<see cref="Stands"/>): told the stop, they
	/// would only prove more and be emitted otherwise — flat, without their positional forms —
	/// so there the contents see the continuation as it stands. The same question
	/// <see cref="FollowSets"/> asks of the rule it walks.
	/// </summary>
	bool Commits(Node atomic)
	{
		return !OverKinds || _owners.TryGetValue(atomic, out var owner) && owner.GivesBack;
	}

	/// <summary>
	/// The continuation a rule compiled in place is handed — by the inline path, a flat-value
	/// site, an arena site, and <see cref="Silent"/> asking of a call: the caller's, or, for a
	/// rule marked <c>?</c> that an atomic group reaches over kinds, unknown
	/// (<see cref="RecognitionGraph.UnsureFollows"/>) — what <see cref="FollowSets"/> holds for
	/// the rule where it is called rather than expanded: nothing inside it is settled against
	/// what follows, which is a stop the group commits whatever the composition says. Every
	/// place that expands a callee under a continuation goes through here, so that none is
	/// left out.
	/// </summary>
	/// <param name="outerSeam">
	/// The seam of the caller, where the body composes against its own: where the callee's seam
	/// is another namespace's, what the caller knows past its own is no use inside, and the
	/// continuation is handed unseamed — the same crossing <see cref="FollowSets"/> makes at a
	/// call it does not inline, and with the same view.
	/// </param>
	FollowSets.Continuation Handed(RuleSymbol rule, FollowSets.Continuation following, RuleSymbol? outerSeam)
	{
		var handed = Handed(rule, following);

		return ReferenceEquals(FollowSets.SeamOf(rule, _graph), outerSeam) ? handed : handed.Unseamed();
	}

	/// <summary>The same, for a body composed against the caller's own seam.</summary>
	FollowSets.Continuation Handed(RuleSymbol rule, FollowSets.Continuation following)
	{
		return _graph.UnsureFollows?.Contains(rule) == true ? FollowSets.Continuation.All : following;
	}

	/// <summary>
	/// The body a rule expanded in place is compiled from — on the same paths
	/// <see cref="Handed"/> serves: its own, or, over kinds for a rule marked <c>?</c>, its own
	/// inside the boundary a call has. Over kinds a rule's answer stands at its boundary (§4):
	/// what follows the expansion does not reach back into it for a shorter reading, as it
	/// would not into the call, and the braces say so where the body stands in the caller.
	/// </summary>
	Node Expanded(RuleSymbol rule)
	{
		var body = _graph.Bodies[rule];

		return OverKinds && rule.GivesBack ? new Node.Atomic(body) : body;
	}

	bool Stands(Node node)
	{
		return OverKinds && !_standing.Contains(node) && !HoldsRecovery(node) && node switch
		{
			Node.Call => true,
			Node.Choice { Selection: null } or Node.Repeat when
				!_owners.TryGetValue(node, out var owner) || owner.GivesBack => false,
			Node.Choice(var alternatives) { Selection: null } => Predictive(alternatives) is null,
			Node.Repeat => true,
			_ => false,
		};
	}

	/// <summary>
	/// Whether a node is, or holds, a repetition that recovers: in itself, or in a rule it calls
	/// however deep.
	/// </summary>
	bool HoldsRecovery(Node node)
	{
		if (_recoveries.Count == 0)
			return false;

		if (_holdsRecovery.TryGetValue(node, out var known))
			return known;

		var recovering = Recovering();
		var found   = NodeWalk.Descendants(node).Any(one =>
			_recoveries.ContainsKey(one) || one is Node.Call(var rule, _) && recovering.Contains(rule));

		_holdsRecovery[node] = found;

		return found;
	}

	/// <summary>
	/// The rules whose bodies hold a repetition that recovers, themselves or through a call: those
	/// that hold one, and every rule that calls one of them, until no more are added.
	/// </summary>
	HashSet<RuleSymbol> Recovering()
	{
		if (_recovering is { } known)
			return known;

		var probing = new HashSet<RuleSymbol>();
		var calls   = new Dictionary<RuleSymbol, List<RuleSymbol>>();

		foreach (var pair in _graph.Bodies)
		{
			var called = new List<RuleSymbol>();

			foreach (var one in NodeWalk.Descendants(pair.Value))
			{
				if (_recoveries.ContainsKey(one))
					probing.Add(pair.Key);
				else if (one is Node.Call(var callee, _))
					called.Add(callee);
			}

			calls[pair.Key] = called;
		}

		for (var added = true; added;)
		{
			added = false;

			foreach (var pair in calls)
				if (!probing.Contains(pair.Key) && pair.Value.Exists(probing.Contains))
					added |= probing.Add(pair.Key);
		}

		return _recovering = probing;
	}

	readonly Dictionary<Node, bool> _holdsRecovery = new(NodeIdentity.Instance);

	HashSet<RuleSymbol>? _recovering;

	int CompileUnguarded(Node node, int next, FollowSets.Continuation following)
	{
		switch (node)
		{
			case Node.Empty:
				return next;

			case Node.Literal(var value) { IgnoreCase: var ignoreCase }:
			{
				var state     = Reserve(out var writer);
				var arrayName = DeclareExpected(Displays(node));

				// Two or more characters are one comparison, not one per character.
				// `SequenceEqual` against a constant string is folded by the JIT into
				// word-sized compares — "abcd" becomes a single 64-bit `cmp` against
				// 0x64006300620061 — and it is bounds-checked once. The chain of
				// `text[p + i]` it replaces was checked once per character despite the
				// room check above having proved every one of them in range: `p + 4 <=
				// Length` does not tell the range-check eliminator that `p + 1 < Length`
				// without also knowing `p` cannot overflow, so it kept all four. Nor could
				// it widen the chain itself — four short-circuiting comparisons are four
				// branches with an order that is observable, and only what the JIT
				// recognizes as one comparison is emitted as one.
				//
				// Case-insensitive goes the same way where the text is ASCII: the slice is
				// read once into a local and each character is tested against the literal's
				// own cases (`CSharpEmitter.FoldedDiffers`), which for a letter is one OR and
				// one compare. It is not `MemoryExtensions.Equals` with `OrdinalIgnoreCase`,
				// which is the runtime's own folding: on .NET Framework and Mono it may pair
				// U+0131 with `I` or the Kelvin sign with `k`, so `"is"i` would read what
				// `'i'i` refuses, and the parser would depend on the runtime it runs on.
				//
				// Only where the literal is ASCII, because the span's one local suits what a
				// keyword list is made of. Beyond ASCII a literal keeps the chain, which tests
				// the characters `CaseFold` names. Every keyword of every language this is
				// likely to meet is ASCII; what is not is a literal in someone's own alphabet.
				//
				// What it saves is the shape a keyword list is made of. Standard SQL writes
				// 192 case-insensitive literals averaging seven characters, and each was
				// seven comparisons with a five-line failure block beside every one of
				// them — where the whole of the reporting belongs on the branch that has
				// already failed.
				if (value.Length > 1 && (!ignoreCase || Ascii(value)))
				{
					writer.Line($"if ({Short(value.Length, value, ignoreCase)})");

					using (writer.Block(""))
					{
						ShortOf(writer, value, ignoreCase);
						EmitTerminalFailure(writer, _fail, arrayName);
					}

					writer.Line(BufferedBytes
						? $"if (!text.Matches(p, {Quoted(value)}))"
						: ignoreCase
							? $"if ({FoldedDiffers($"text.Slice(p, {value.Length})", value)})"
							: $"if (!global::System.MemoryExtensions.SequenceEqual(text.Slice(p, {value.Length}), {Spanned(value)}))");

					using (writer.Block(""))
					{
						// Where the character that did not fit actually is, worked out on a
						// branch already taken rather than on the way in. The comparison has
						// said they differ; this only says where, and nothing reaches it
						// unless the parse is failing anyway.
						//
						// And only where anything will read it. `p` at a terminal failure is
						// what the caller is told; a failure routed anywhere else is a door
						// that restores `p` from a local — a lookahead rewinding, an atomic
						// group trying its next alternative — and this would be overwritten
						// by the next line to run. Inside `?!Reserved`, which is how a
						// keyword list is usually reached, every one of sixty words walks a
						// ladder to a position nobody reads.
						//
						// A literal run has always been guarded this way; a literal on its
						// own was not, and the two are the same question.
						//
						// And inside a lookahead nothing reads it either, which the engine's
						// own `Fail:` says out loud — `if (lookahead < 0 && p >
						// failure.Position)` — six comparisons after this ladder has run.
						// Asked here instead, it costs one comparison on a branch that is
						// already failing and saves the ladder every time; and a keyword list
						// is reached through `?!Reserved`, where it is *always* inside one.
						//
						// A rule cannot know this about its callers — `Reserved` is compiled
						// once and every caller of it discards the answer — so the question
						// is asked at run time rather than worked out over the graph.
						if (Final(_fail))
						{
							if (_lowering)
							{
								Sharpen(writer, value, ignoreCase);
							}
							else
							{
								writer.Line("if (lookahead < 0)");

								using (writer.Block(""))
									Sharpen(writer, value, ignoreCase);
							}
						}

						// A door that gives a turn or an alternative back records where it stopped,
						// as Fail: does (GiveBack): told where the literal stopped agreeing rather
						// than where it began. Not inside a look kept in locals, whose doors record
						// nothing, nor inside a look the arena keeps, as above.
						else if (_doorLooking == 0)
							Sharpen(writer, value, ignoreCase, _lowering ? "" : "lookahead < 0 && ");

						EmitTerminalFailure(writer, _fail, arrayName);
					}

					writer.Line($"p += {value.Length};");
					writer.Line($"goto {Label(writer, next)};");

					return state;
				}

				// The room check and the first character's test fail the same way, so they
				// are one question wherever nothing is written between them — and the only
				// thing that writes between them is starvation, which marks the failure
				// before reporting it and belongs to the length alone. Folded rather than
				// left as two `if`s with the same body, which is what a reader sees.
				var room = _settings.Starves || value.Length == 0 ? null : Short(value.Length, value, ignoreCase);

				if (room is null)
				{
					writer.Line($"if ({Short(value.Length, value, ignoreCase)})");
					using (writer.Block(""))
					{
						if (value.Length > 1)
						{
							ShortOf(writer, value, ignoreCase);
						}
						else if (Marks == "true")
						{
							writer.Line("if (p + 1 > failure.OutOfInput) failure.OutOfInput = p + 1;");
						}
						else if (Marks != "false")
						{
							writer.Line($"if ({Marks} && p + 1 > failure.OutOfInput) failure.OutOfInput = p + 1;");
						}

						EmitTerminalFailure(writer, _fail, arrayName);
					}
				}

				for (var i = 0; i < value.Length; i++)
				{
					var test = CSharpEmitter.Differs(At(i), value[i], ignoreCase);

					writer.Line($"if ({(i == 0 && room is not null ? room + " || " : "")}{test})");
					using (writer.Block(""))
					{
						// The position at a terminal failure names where the character that
						// did not fit actually is, not where the whole literal started.
						if (i > 0)
							writer.Line($"p += {i};");

						// Which half of the folded test fired, asked where it is already
						// failing: the room check stays folded into the first character's,
						// so nothing is added to the path that matches. Only where more
						// than one character was wanted — a test of one fails for want of
						// room exactly at the end of the input, and the boundary reads
						// that off the position itself (§7.5).
						if (i == 0 && room is not null && value.Length > 1)
						{
							writer.Line($"if ({room})");

							using (writer.Block(""))
								ShortOf(writer, value, ignoreCase);
						}

						EmitTerminalFailure(writer, _fail, arrayName);
					}
				}

				writer.Line($"p += {value.Length};");
				writer.Line($"goto {Label(writer, next)};");

				return state;
			}

			case Node.Element element:
			{
				var state     = Reserve(out var writer);
				var test      = CSharpEmitter.Test(element, Tabulate);
				var arrayName = DeclareExpected(Displays(node));

				if (test == "false")
				{
					EmitTerminalFailure(writer, _fail, arrayName);

					return state;
				}

				{
					writer.Line($"if ({Short(1)})");
					using (writer.Block(""))
						EmitTerminalFailure(writer, _fail, arrayName);
				}

				if (test != "true")
				{
					_usesChar = true;
					writer.Line($"c = {ReadAt("p")};");
					writer.Line($"if (!({test}))");
					using (writer.Block(""))
						EmitTerminalFailure(writer, _fail, arrayName);
				}

				writer.Line("p++;");
				writer.Line($"goto {Label(writer, next)};");

				return state;
			}

			case Node.Sequence(var nodes):
			{
				var target = next;
				var after  = following;

				for (var i = nodes.Count - 1; i >= 0; i--)
				{
					// A `~` over kinds is asked about the item it joins (Unglued).
					if (nodes[i] is Node.Glue && i + 1 < nodes.Count && OverKinds)
						_glued = nodes[i + 1];

					target = Compile(nodes[i], target, after);
					after  = FollowSets.Precedes(nodes[i], after, _graph, _seam);
				}

				return target;
			}

			case Node.Call or Node.Choice or Node.Repeat when Stands(node):
			{
				// Read as if braced over kinds (`Stands`), and what the braces opened is put out
				// the moment they close.
				_standing.Add(node);

				try
				{
					return CompileUnguarded(new Node.Atomic(node), next, following);
				}
				finally
				{
					_standing.Remove(node);
				}
			}

			case Node.Choice(var alternatives) { Selection: { } selected }:
			{
				var targets = alternatives.Select(branch => Compile(branch, next, following)).ToArray();
				_switches[selected.Selector] = (selected, targets);
				return Compile(selected.Selector, next, following);
			}

			case Node.Choice(var alternatives):
			{
				// The engine's alone: a miss is recorded as the engine's `Fail:` records one,
				// outside a lookahead and with its ties, and a lowered method has neither the
				// lookahead count nor, unless something else in it can tie, a list of ties. Its
				// failures may also leave by a door rather than `Fail:`, which the miss knows
				// nothing of. There the choice is compiled as below, dispatched on its first
				// character where the alternatives' first characters tell them apart.
				if (_settings.PrefixTables && !OverKinds && !_lowering && PrefixPlan(alternatives) is { } prefixes)
					return CompilePrefixChoice(alternatives, prefixes, next, following);

				if (Predictive(alternatives) is { } predicted)
					return CompilePredictedChoice(alternatives, predicted, next, following);

				// The checkpoint class: a way back the locals hold. Admitted by the same
				// three questions `Silent`'s own Choice case asks, in the same order, so
				// the two cannot disagree — a run of literals that never comes back is
				// compiled below as it always was, and only a choice that does need
				// coming back to is given its doors.
				if (LiteralRun(alternatives, alternatives.Count - 1, following.Taught.Plain) != alternatives.Count &&
					CheckpointSilent(alternatives, following))
					return CompileCheckpointChoice(alternatives, next, following);

				// One character cannot say which alternative this is, but it can say which
				// group, and for a list of keywords that is nearly the same saving.
				if (Dispatchable(alternatives) is { } groups)
					return CompileDispatchedChoice(alternatives, groups, next, following);

				return CompileChainedChoice(alternatives, next, following);
			}

			case Node.Capture(_, var body):
			{
				var slot = SlotOf(node);

				// Two locals and nothing else: where the span began, and where it ended.
				// Sound because `CanLowerValued` admitted no shape that could backtrack
				// over a finished capture, and the sentinel start is what tells an
				// optional capture that never ran (null) from one that matched nothing.
				if (_valuesInLocals)
				{
					// A capture of a flat-valued call is a site: the callee's body
					// compiled in place under an instance of its own — the same rule
					// inlined twice may not share locals — with its factory run at
					// Accept, guarded by this slot's sentinel saying the site ran.
					if (SiteCallee(node) is { } called)
					{
						var parent = _flatInstance;
						var site   = _flatInstances++;

						_flatSites.Add(new FlatSite(site, called, parent, slot));
						_flatLocals.Add((parent, slot, true));
						_flatRuleOf[site] = called;
						_flatInstance     = site;

						var siteBody = NamesAtItsDoor(body, called)
							? CompileNaming(body, called, () => Compile(Expanded(called), next, Handed(called, following)))
							: Compile(Expanded(called), next, Handed(called, following));

						_flatInstance = parent;

						var siteState = Reserve(out var atSiteOpen);

						atSiteOpen.Line($"flat{parent}_{slot}Start = p;");
						atSiteOpen.Line($"goto {Label(atSiteOpen, siteBody)};");

						return siteState;
					}

					_flatLocals.Add((_flatInstance, slot, false));

					var flatClose = Reserve(out var atFlatClose);
					var flatInner = Compile(body, flatClose, following);
					var flatState = Reserve(out var atFlatOpen);

					atFlatOpen.Line($"flat{_flatInstance}_{slot}Start = p;");
					atFlatOpen.Line($"goto {Label(atFlatOpen, flatInner)};");

					atFlatClose.Line($"flat{_flatInstance}_{slot}End = p;");
					atFlatClose.Line($"goto {Label(atFlatClose, next)};");

					return flatState;
				}

				// A captured call whose callee is the flat-value shape: the body stands
				// where the call was, its captures record into the site's own slots, and
				// the materializer builds the member from those spans — no Call entry, no
				// Completed rewrite, no RuleCapture, no dispatch (Machine.Sites.cs).
				if (_sites.TryGetValue(node, out var sitePlan))
					return CompileSite((Node.Capture)node, sitePlan, next, following);

				if (body is Node.Lookahead(true, var seen))
					return _slotRules[slot] is { } looked
						? CompileLookaheadValueCapture(slot, looked, seen, next)
						: CompileLookaheadCapture(slot, seen, next);

				if (body is Node.Lookahead(false, var rejected))
					return CompileNegativeLookaheadCapture(slot, rejected, next);

				var close = Reserve(out var atClose);
				var inner = Compile(body, close, following);
				var state = Reserve(out var writer);


				if (body is Node.Call(var capturedRule, _) && ValueRule(capturedRule) >= 0)
				{
					_usesCompleted = true;

					writer.Line($"goto {Label(writer, inner)};");

					// The entry to record is the one the call just turned into, and `Return`
					// has its index in hand at the moment it turns it. Searching back for it
					// read the arena until something matched on four fields — a scan for every
					// capture, over everything the parse had built so far.
					atClose.Line("var capturedCall = completedCall;");
					atClose.Line("global::System.Diagnostics.Debug.Assert(capturedCall >= 0);");
					atClose.Line(
						"global::System.Diagnostics.Debug.Assert(" +
						"entries[capturedCall].Kind == ParserEntry.Completed && " +
						"entries[capturedCall].CallIndex == call && " +
						$"entries[capturedCall].RuleIndex == {_ruleIds[capturedRule]} && " +
						"entries[capturedCall].Value == p);");
					atClose.Line(
						$"entries.Add(new ParserEntry(ParserEntry.RuleCapture, {slot}, capturedCall, " +
						$"{_frame}, atomic, repeat, lookahead, p));");

					if (ContextBuilders.Contains(capturedRule) && _frameOwner is { } owner)
						BuildsInOrder(
							atClose, Asked(owner, (Node.Call)body, _frame), "capturedCall", "capturedCall",
							$"{Tag.Named("Materialize")}(text, parser, entries{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument}, capturedCall);",
							marks: true);

					atClose.Line($"Step_DotGram(\"rule capture\", {slot}, p, entries.Count{Traced});");
					atClose.Line($"goto {Label(atClose, next)};");

					return state;
				}

				// A capture the parse can open again before it closes keeps its start in the
				// arena instead of a variable, because the arena is the only thing
				// backtracking puts back. The opening writes an entry of its own and the
				// close finds it by counting openings against closes, the way brackets are
				// counted — never by marking one closed, because an in-place mark survives
				// backtracking that the close which wrote it does not, and the next way in
				// would find an opening that says it is spoken for.
				if (_nestedCaptures.Contains(slot))
				{
					OpenCapture(writer, slot);
					writer.Line($"Step_DotGram(\"open capture\", {slot}, p, entries.Count{Traced});");
					writer.Line($"goto {Label(writer, inner)};");

					CloseOpened(atClose, slot);
					atClose.Line($"goto {Label(atClose, next)};");

					return state;
				}

				writer.Line($"capture{slot} = p;");
				writer.Line($"goto {Label(writer, inner)};");

				atClose.Line(
					$"entries.Add(new ParserEntry(ParserEntry.Capture, {slot}, capture{slot}, " +
					$"{_frame}, atomic, repeat, lookahead, p));");
				atClose.Line($"Step_DotGram(\"capture\", {slot}, p, entries.Count{Traced});");
				atClose.Line($"goto {Label(atClose, next)};");

				return state;
			}

			case Node.Construct(var body, _):
			{
				// The factory runs at Accept, once the whole parse is decided — deferred
				// construction, kept without an entry. Where the body is a choice of
				// constructions, which alternative matched is a tag local written as the
				// alternative closes, and Accept switches on it.
				if (_valuesInLocals)
				{
					var owner = _owners.TryGetValue(node, out var of) ? of : null;

					if (owner is not null &&
						_flatRuleOf.TryGetValue(_flatInstance, out var live) &&
						ReferenceEquals(owner, live) &&
						_factories[owner].Count > 1)
					{
						_flatTags.Add(_flatInstance);

						var tagged = Reserve(out var atTag);

						atTag.Line($"flatWhich{_flatInstance} = {IndexOf(_factories[owner], node, owner)};");
						atTag.Line($"goto {Label(atTag, next)};");

						return Compile(body, tagged, following);
					}

					return Compile(body, next, following);
				}

				// The entry answers one question — which construction ran — and a rule
				// with one factory was never going to answer anything else. The
				// materializer calls that factory without looking. A fold keeps its
				// entries: there, each one is an iteration, not a choice.
				if (_owners.TryGetValue(node, out var constructed) &&
					_factories[constructed].Count == 1 &&
					!_graph.Folds.ContainsKey(constructed))
					return Compile(body, next, following);

				var factory = _constructs[node];
				var close   = Reserve(out var atClose);
				var inner   = Compile(body, close, following);
				var state   = Reserve(out var writer);

				writer.Line($"goto {Label(writer, inner)};");
				atClose.Line(
					$"entries.Add(new ParserEntry(ParserEntry.Construct, {factory}, p, " +
					"call, atomic, repeat, lookahead, 0));");

				// A fold's step is built where it is read, as its call is where it is captured
				// (ContextBuilders): the value so far, kept at each construction for the next.
				if (constructed is not null && _graph.Folds.ContainsKey(constructed) && ContextBuilders.Contains(constructed))
					BuildsInOrder(
						atClose, Asked(constructed, null, "call"), "entries.Count - 1", "call",
						$"_ = {FoldSoFar(constructed)}(text, parser, " +
						$"entries{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument}, call);",
						marks: false);

				atClose.Line($"Step_DotGram(\"construct\", {factory}, p, entries.Count{Traced});");
				atClose.Line($"goto {Label(atClose, next)};");

				return state;
			}

			case Node.Call(var rule, _) when !ReferenceEquals(_readInPlace, node) && ScansFirst(rule) &&
				!CallScanned(rule, following) && ScannerOf(rule) is { } first:
			{
				// Scanned first, read in place only where the scan refused or read past where it matched
				// (ScansFirst): what a lexeme that matched would have taken next is not said, and what one
				// that refused or read further wanted is.
				var outer = _readInPlace;

				_readInPlace = node;

				var inPlace = Compile(node, next, following);

				_readInPlace = outer;
				_scanned.Add(rule);

				var reports = ScannerReports(rule);
				var state   = Reserve(out var atFirst);

				atFirst.Line($"var scannedFirst = {Scanning(rule, $"{first}(text, p{ScannerArgumentsOf(rule)}{(reports ? ", out var scanReached" : "")})")};");
				CountRecognized(atFirst, "p", "scannedFirst");
				atFirst.Line($"if (scannedFirst >= 0{(reports ? " && scanReached <= scannedFirst" : "")}) {{ p = scannedFirst; goto {Label(atFirst, next)}; }}");
				atFirst.Line($"goto {Label(atFirst, inPlace)};");

				return state;
			}

			case Node.Call(var rule, _):
			{
				// A rule that recognizes and remembers nothing costs a call, the way it
				// would in a hand-written parser. Nullable scanners cannot say no, and
				// trivia — the scanner every spaced grammar calls at every seam — is one.
				// Outside the trivia, only where a refusal of the scan says all there is to say
				// (ScanSaysAll), or inside a look, whose refusal is said where the look began whatever
				// its body read: a scan tells how far it read, not what it wanted there. The engine reads
				// any other rule in place or calls it; a lowered method, which makes no calls, still
				// scans one it could not read in place without the arena (Silent), as the plan that
				// chose the method counted on.
				if (CallScanned(rule, following) && ScannerOf(rule) is { } scanner)
				{
					_scanned.Add(rule);

					var scanned = Reserve(out var atScan);
					var reports = ScannerReports(rule);
					var reached = reports ? ", out var scanReached" : "";

					// Without the check only where there is nothing to check: a scanner that
					// cannot refuse. Nullable is a different question and was the wrong one —
					// see `Infallible`.
					if (Infallible(_graph.Bodies[rule] is Node.Atomic(var inside)
							? inside
							: _graph.Bodies[rule]))
					{
						KeepRecognizedFrom(atScan);
						atScan.Line($"p = {Scanning(rule, $"{scanner}(text, p{ScannerArgumentsOf(rule)}{reached})")};");
						CountRecognized(atScan, "recognizedFrom", "p");

						if (reports)
							RecordReached(atScan, node, DeclareExpected([Named(rule)]));
					}
					else
					{
						var arrayName = DeclareExpected([Named(rule)]);

						atScan.Line($"var scanned = {Scanning(rule, $"{scanner}(text, p{ScannerArgumentsOf(rule)}{reached})")};");
						CountRecognized(atScan, "p", "scanned");
						atScan.Line("if (scanned < 0)");

						using (atScan.Block(""))
						{
							// A scan of the seam refused by a look says so with a reach of -1 (ScanWriter
							// Refuse_q): the refusal records nothing, as the look would not.
							if (_seamRule && !_lowering && reports && Sentinel is not null)
							{
								atScan.Line(_sharedSeam ? "if (seaming > 0 && scanReached < 0)" : "if (scanReached < 0)");
								using (atScan.Block(""))
								{
									atScan.Line($"expected = {Sentinel};");
									atScan.Line($"goto {Label(atScan, _fail)};");
								}
							}

							// A refusal comes back negated and carrying how far the scan
							// reached, so the failure is recorded there rather than where the
							// rule began — which is all the caller would otherwise know.
							// On the engine the rule's own `on fail` is said here where the scan refused at
							// its first character (§7.5); a flat method says it at its door (CompileSaying).
							if (!_lowering && SaysOf(rule) is { } says)
							{
								var said = DeclareExpected([Spoken(says)]);

								atScan.Line("var own = scanned == -1 - p;");
								atScan.Line("p = -1 - scanned;");
								_expectedUsed.Add(arrayName);
								_expectedUsed.Add(said);
								atScan.Line($"expected = own ? {said} : {arrayName};");
								atScan.Line($"goto {Label(atScan, _fail)};");
							}

							// A rule that is nothing but a look is refused where it began, and says what the look
							// says there (LookSaid): mostly nothing, as the reading in place — a buffer's, which
							// scans nothing — says it. Not its name as written, which is what a call said by what
							// can begin it falls back to where nothing can.
							else if (!_seamRule && Unheld(_graph.Bodies[rule]) is Node.Lookahead look && LookSaysNothing(look))
							{
								atScan.Line("p = -1 - scanned;");
								atScan.Line(Cleared());
								atScan.Line($"goto {Label(atScan, _fail)};");
							}

							// Refused at its first character, the call is said as any call not begun is
							// (docs/syntax.md §7.5): a rule that reads one lexeme by its name, any other
							// by what can begin it, as a reader says it. Past it the scan cannot tell what
							// it wanted there, and the rule's name is all it has.
							else if (!_seamRule && node is Node.Call { Arguments.Count: 0 } &&
								DeclareExpected(Displays(node)) is var begun && begun != arrayName)
							{
								atScan.Line("var own = scanned == -1 - p;");
								atScan.Line("p = -1 - scanned;");
								_expectedUsed.Add(arrayName);
								_expectedUsed.Add(begun);
								atScan.Line($"expected = own ? {begun} : {arrayName};");
								atScan.Line($"goto {Label(atScan, _fail)};");
							}
							else
							{
								atScan.Line("p = -1 - scanned;");
								EmitTerminalFailure(atScan, _fail, arrayName);
							}
						}

						atScan.Line("p = scanned;");

						if (reports)
							RecordReached(atScan, node, arrayName);
					}

					atScan.Line($"goto {Label(atScan, next)};");

					return scanned;
				}

				// A rule that says its own refusal (§4's `on fail`) is entered on the engine rather than
				// inlined (CanInline), so that its call is an entry `Fail:` pops when the rule refused,
				// and says the sentence there (SaidOnFail).
				// A rule that says its own refusal says nothing inside the trivia (§7.5); where a rule
				// the grammar calls too is read, Fail: asks whether the reading is inside the trivia.
				var saying = _lowering || SaysOf(rule) is not { } spoken || _seamRule && !_sharedSeam ? -1 : SaidOnFail(spoken);

				// The trivia is entered rather than read in place where a reading counts how many
				// readings of it it is inside (Shared): its call is the entry Return: and Fail: count
				// it back by. Only on the arena: a lowered method counts none.
				if (CallInPlace(rule))
				{
					// The inlined body composes continuations against its own seam. Where
					// that seam is another namespace's, what this site knows past its own
					// is no use inside — the same crossing FollowSets makes at a call it
					// does not inline.
					var outerSeam = _seam;
					var handed    = Handed(rule, following, outerSeam);

					_seam = FollowSets.SeamOf(rule, _graph);

					// A guard of the rule that reads its own extent reads where this copy began (GuardsOwnExtent).
					var marked = !_lowering && GuardsOwnExtent(rule);

					if (marked)
						_markedInPlace.Add(rule);

					var inlined = NamesAtItsDoor(node, rule)
						? CompileNaming(node, rule, () => Compile(Expanded(rule), next, handed))
						: Compile(Expanded(rule), next, handed);

					_seam = outerSeam;

					if (!marked)
						return inlined;

					_markedInPlace.Remove(rule);

					return MarkStart(rule, inlined);
				}

				var state = Reserve(out var writer);
				var calledPower = _graph.Climbing.ContainsKey(rule)
					? (_graph.Powers.TryGetValue(node, out var requested) ? requested : 0)
					: 0;

				if (node is Node.Call(_, { Count: 0 }) && ScalarScanner(rule) is { } scalar)
				{
					_usesCompleted = true;

					writer.Line($"var scalarEnd = {scalar.Name}(text, p{ScannerArguments});");

					using (writer.Block("if (scalarEnd >= 0)"))
					{
						CountStep(writer);
						CountRecognized(writer, "p", "scalarEnd");
						writer.Line("completedCall = entries.Count;");
						writer.Line(
							$"entries.Add(new ParserEntry(ParserEntry.Completed, {Resuming(writer, next)}, p, " +
							$"call, atomic, repeat, lookahead, scalarEnd, {ValueRule(rule)}" +
							(_graph.Climbing.Count > 0 ? ", power" : "") + "));");

						if (Tracing is not null)
							writer.Line($"failure.Trace?.Scanned(completedCall, call, {Tracing.RuleOf(rule)}, p, scalarEnd);");

						writer.Line("p = scalarEnd;");
						writer.Line($"Step_DotGram(\"read {Escape(Spoken(rule).Name)}\", {Mark(Lands, next)}, p, entries.Count{Traced});");
						writer.Line($"goto {Label(writer, next)};");
					}
				}

				// A call into the trivia is counted while it is open (Shared): entered with -2 for its
				// rule, which Return: and Fail: count it back by.
				var seams = CountsSeam && SeamRoots.Contains(rule);

				if (seams)
					writer.Line("seaming++;");

				// A rule that may be entered again where it stands is asked first whether it is (Machine.Reentry.cs).
				EngineReentering(writer, rule);

				// A recursive rule whose endings here may be known already (Machine.CallEnds.cs).
				if (EndsSite(node, rule, saying, seams))
				{
					if (ValueRule(rule) >= 0)
						EndsExpansion();

					EndsAsked(writer, rule, next);
				}

				CountStep(writer);
				NoteCallDemand((Node.Call)node, rule, next);
				writer.Line("var callIndex = entries.Count;");
				writer.Line(
					$"entries.Add(new ParserEntry(ParserEntry.Call, {Resuming(writer, next)}, p, call, atomic, repeat, " +
					$"lookahead, {(saying >= 0 ? (-1 - saying) : LexemeCalled(node, rule)).ToString(System.Globalization.CultureInfo.InvariantCulture)}, {(seams ? "-2" : EngineRuleIndex(rule))}" +
					(_graph.Climbing.Count > 0 ? ", power" : "") + "));");

				if (Tracing is not null)
					writer.Line($"failure.Trace?.Called(callIndex, call, {Tracing.RuleOf(rule)}, p);");

				writer.Line("call = callIndex;");

				if (_graph.Climbing.Count > 0)
					writer.Line($"power = {calledPower};");

				writer.Line(
					$"Step_DotGram(\"call {Escape(Spoken(rule).Name)}\", {Mark(Lands, _entries[rule])}, p, entries.Count{Traced});");
				writer.Line($"goto {Label(writer, _entries[rule])};");

				return state;
			}

			case Node.External external:
			{
				var state = Reserve(out var writer);

				// Recognition only ever needs the bool and the moved position — the value,
				// where there is one, is recovered later by re-invoking the method against
				// the recorded start position (Machine.Materialization.cs), not trusted from
				// a call that may run on an abandoned path.
				writer.Line($"if (!{ExternalCall(external, "p", external.HasValue ? "_" : null)}) {{ {Cleared()} goto {Label(writer, _fail)}; }}");
				writer.Line($"goto {Label(writer, next)};");

				return state;
			}

			case Node.Guard(var condition):
			{
				var dispatch = _switches.TryGetValue(node, out var selection);

				// What a guard in a rule lifted out of an element reads is the members of the rule
				// whose slots it keeps, and of them only what its own call captured (§8.2).
				var own    = _owners[node];
				var rule   = _graph.ValueOwner(own);
				var layout = CaptureLayout.Of(
					_graph.Bodies[rule],
					other => _graph.BuildsValue(other),
					_graph.Folds.TryGetValue(rule, out var fold) ? fold.Loop : null,
					_graph.LiftedBody);
				var before = layout.Before(node);
				var from   = SlotsLent(own) is { } lentAt ? lentAt - _captureOffsets[rule] : 0;
				var frame  = FrameOf(own);

				// Whether a member is one value or a sequence is the lifted rule's own shape, as it would
				// be in a rule written for the part: the enclosing rule's repetition is not around it.
				var shape  = ReferenceEquals(own, rule)
					? null
					: CaptureLayout.Of(
						_graph.Bodies[own], other => _graph.BuildsValue(other),
						lifted: _graph.LiftedBody);
				var guard      = _guards++;
				var method     = Tag.Named("RecognizeGuard", guard);
				var key        = Tag.Named("RecognizeGuardKey", guard);
				var helper     = new Writer(0);
				var parameters = new List<string>();
				var arguments  = new List<string>();

				// A guard runs at every position the rule reaches it, and what the rule has
				// matched so far is a string built to run it. Built only where the condition
				// names it — most conditions ask about the captures, not about the run.
				if (node is Node.Guard { Text: var guardText } && CSharpEmitter.Uses(_graph, guardText, "parserText"))
				{
					parameters.Add((BorrowedCaptures ? CaptureSpanType : "string") + " parserText");
					arguments.Add(Cut("ruleStart", "p - ruleStart"));
				}

				// The same extent unread. A guard runs before its rule is finished, so this
				// is the rule from where it began to where the parse now stands — which is
				// what "the current rule's span" can mean at a point that is not the end,
				// and the only thing here that says *where* rather than *what*.
				if (node is Node.Guard { Text: var spanning } && CSharpEmitter.Uses(_graph, spanning, "parserSpan"))
				{
					parameters.Add("SourceSpan parserSpan");
					arguments.Add(Span(Placed("ruleStart"), "p - ruleStart"));
				}

				// The grammar's own state (§7.7), where the condition names it. A guard is
				// where one is usually written into: it runs while the text is read, which
				// is the only moment a grammar has in the order it is written.
				if (node is Node.Guard { Text: var stateful } &&
					_graph.ContextOf(rule) is { } contract &&
					CSharpEmitter.Uses(_graph, stateful, "context"))
				{
					// Typed by this rule's own contract, not the effective type — see the
					// factory's own parameters for why. The argument is the same object
					// either way; passing it upcasts.
					parameters.Add($"{contract} context");
					arguments.Add("context");
				}
				var visible = new List<(ResultMember Member, IReadOnlyList<int> Slots)>();

				// A guard in a fold's step takes a member as the step's `=>` does: a slot under
				// the fold's loop is kept as a sequence because the loop writes it once per step
				// (§4.3), and is one thing to the step unless a repetition of the author's inside
				// the step collects it.
				var inStep = fold is not null && NodeWalk.Descendants(fold.Loop).Any(one => ReferenceEquals(one, node));

				// The value so far, where the guard names it: the steps before this one folded
				// (FoldSoFar), from the base's value up.
				var accumulator = GuardAccumulator(rule, node);

				if (accumulator is not null)
				{
					parameters.Add($"{_results.TypeOf(rule)} {ResultTypes.ParameterOf(accumulator)}");
					arguments.Add("guardAccumulated");
				}

				foreach (var written in GuardMembers(rule))
				{
					var slots = new List<int>();

					foreach (var slot in written.Slots)
						if (slot >= from && slot < before)
							slots.Add(slot);

					if (slots.Count == 0 || written.Name == accumulator)
						continue;

					var member = inStep
						? written with { IsSequence = slots.Exists(slot => layout.Slots[slot].Collects) }
						: shape is not null
							? written with { IsSequence = slots.Exists(slot => shape.Slots[slot - from].IsSequence) }
							: written;

					// Only what the condition names. Every one of these is materialized to run
					// it — a rule's value built, a run cut into a string — and a condition
					// asking about one capture was handed all of them. Whether it names one is
					// the scanner's answer (CSharpEmitter.Uses), like the supplied names above,
					// not merely whether its text contains the name's spelling — and asked by
					// the capture's own name, not the parameter it becomes: `class` is escaped
					// to `@class` as a parameter, but the scanner's free names hold `class`
					// either way.
					if (node is Node.Guard { Text: var asked } &&
						!CSharpEmitter.Uses(_graph, asked, member.Name))
					{
						continue;
					}

					var optional = GuardCaptureAdmitsAbsence(own, node, member);

					var parameterType = member.Rule is null
						? BorrowedCaptures ? CaptureSpanType : "string"
						: _results.ValueOf(member.Rule) + (member.IsSequence ? "[]" : "");

					parameters.Add(
						(optional && !member.IsSequence && !(BorrowedCaptures && member.Rule is null)
							? _results.Optional(parameterType)
							: parameterType) +
						" " + ResultTypes.ParameterOf(member));
					arguments.Add($"guardCaptured{visible.Count}");
					visible.Add((member with { IsOptional = optional }, slots));
				}

				if (dispatch)
				{
					helper.Line($"static int {key}(int value) => value;");
					helper.Line($"static uint {key}(uint value) => value;");
					helper.Line($"static long {key}(long value) => value;");
					helper.Line($"static ulong {key}(ulong value) => value;");
					helper.Line($"static string? {key}(string? value) => value;");

					using (helper.Block($"static int {method}({string.Join(", ", parameters)})"))
					{
						helper.Line($"switch ({key}(");
						CSharpEmitter.Handed(helper, _settings.Lines, ((Node.Guard)node).At, condition + "))");

						using (helper.Block(""))
						{
							for (var index = 0; index < selection.Selection.Labels.Count; index++)
								helper.Line((selection.Selection.Labels[index] is { } label ? $"case {label}" : "default") + $": return {index};");
							if (!selection.Selection.Labels.Contains(null)) helper.Line("default: return -1;");
						}
					}
				}
				else
				{
					helper.Line($"static bool {method}({string.Join(", ", parameters)}) =>");
					CSharpEmitter.Handed(
						helper, _settings.Lines, node is Node.Guard { At: var at } ? at : -1, condition + ";");
				}
				_extra.Add(helper.ToString());

				var state = Reserve(out var writer);

				writer.Line("global::System.Diagnostics.Debug.Assert(call >= 0 && call < entries.Count);");

				// Where the guard's rule began (§4.1): where it is written in place of its call, here if it
				// has read nothing yet, else the mark this copy of it wrote (GuardsOwnExtent); else its frame's.
				if (_plan.WrittenInPlace.Contains(own) && AtRuleStart(_graph.Bodies[own], (Node.Guard)node))
				{
					writer.Line("var ruleStart = p;");
				}
				else if (_markedInPlace.Contains(own))
				{
					var began = $"began{_ruleIds[own]}";
					var mark  = $"ParserEntry.CaptureOpen && entries[guardBegan].State == {StartMark(own)} && entries[guardBegan].CallIndex == call";

					writer.Line($"var guardBegan = {began};");
					writer.Line();

					using (writer.Block($"if ((uint)guardBegan >= (uint)entries.Count || !(entries[guardBegan].Kind == {mark}))"))
					{
						using (writer.Block("for (guardBegan = entries.Count - 1; guardBegan > call; guardBegan--)"))
						using (writer.Block($"if (entries[guardBegan].Kind == {mark})"))
							writer.Line("break;");

						writer.Line();
						writer.Line($"{began} = guardBegan;");
					}

					writer.Line();
					writer.Line("global::System.Diagnostics.Debug.Assert(guardBegan > call);");
					writer.Line("var ruleStart = entries[guardBegan].Position;");
				}
				else
				{
					writer.Line("var ruleStart = entries[call].Position;");
				}

				// A fold's step is handed what it captured itself (§4.3): everything its rule
				// captured before is earlier steps', each of which ended in the construction
				// that made it. So what a guard reads in a fold begins after the last of those,
				// and the same pieces the step's `=>` is built from are the ones it sees.
				var floor = "call";

				if (fold is not null && visible.Count > 0)
				{
					floor = "guardFloor";

					writer.Line("var guardFloor = call;");
					writer.Line();

					using (writer.Block("for (var floorAt = entries.Count - 1; floorAt > call; floorAt--)"))
					using (writer.Block("if (entries[floorAt].Kind == ParserEntry.Construct && entries[floorAt].CallIndex == call)"))
					{
						writer.Line("guardFloor = floorAt;");
						writer.Line("break;");
					}
				}

				var hasTyped = false;

				foreach (var item in visible)
					hasTyped |= item.Member.Rule is not null;

				// Selecting the next demanded leaf costs one comparison per member.
				// Keep wide guards on the linear dependency walk, and never infer a
				// factory from the value type shared by different captured rules.
				// Buffered FIX measurements did not show a stable benefit from this path.
				var scalarGuard = !BufferedInput && hasTyped && visible.Count(item => item.Member.Rule is not null) <= 4 &&
					visible.All(item => item.Member.Rule is null ||
						!item.Member.IsSequence && ScalarScanner(item.Member.Rule) is not null &&
						item.Slots.All(slot => ReferenceEquals(layout.Slots[slot].Rule, item.Member.Rule)));

				if (hasTyped)
				{
					writer.Line("var guardValues = parser.Materialization(entries.Count);");
					DeclareTables(writer);
					writer.Line("var guardBuilt  = parser.Materialized();");

					if (!scalarGuard)
						writer.Line("var guardNeedsMaterialization = false;");

					// Both captured calls and directly requested recovery entries contribute
					// their arena index below. Their dependencies are written after them.
					if (!scalarGuard)
						writer.Line("var guardFrom = entries.Count;");
				}

				for (var memberIndex = 0; memberIndex < visible.Count; memberIndex++)
				{
					var (member, slots) = visible[memberIndex];
					var tests = new List<string>(slots.Count);

					foreach (var slot in slots)
						tests.Add($"candidate.State == {_captureOffsets[rule] + slot}");

					if (member.Rule is not null && member.IsSequence)
					{
						var collected = GuardSequenceTest(rule, slots, frame);

						using (writer.Block($"for (var candidateAt = {floor} + 1; candidateAt < entries.Count; candidateAt++)"))
						{
							writer.Line("var candidate = entries[candidateAt];");

							using (writer.Block($"if ({collected})"))
							{
								writer.Line("var guardValueAt = candidate.Kind == ParserEntry.Recovery ? candidateAt : candidate.Position;");

								using (writer.Block("if (!guardBuilt[guardValueAt])"))
								{
									writer.Line("guardValues[guardValueAt] = parser;");
									writer.Line("guardFrom = global::System.Math.Min(guardFrom, guardValueAt);");
									writer.Line("guardNeedsMaterialization = true;");
								}

								if (HoldsOrdered)
									writer.Line("else if (guardValues[guardValueAt] is Parser_DotGram.Fault held) held.Thrown.Throw();");
							}
						}

						continue;
					}

					// A text capture a repetition repeats is the pieces joined (§7.3), and the guard is
					// handed that: measured and joined by the code the walk at the end uses, newest
					// first. The last piece alone would be a value the rule never builds —
					// `(y: D & ','?){2}` over "1,2" is "12", not "2". A guard inside the loop joins
					// every turn so far at every turn, which is quadratic in the turns; accepted, as
					// that is the value it names, and no shipped grammar has one.
					if (member.Rule is null && Joined(_captureOffsets[rule], member))
					{
						var overlaps = Overlaps(_captureOffsets[rule], member);

						DeclareMeasure(writer, $"guardCaptured{memberIndex}", joined: true, overlaps);

						using (writer.Block($"for (var candidateAt = entries.Count - 1; candidateAt > {floor}; candidateAt--)"))
						{
							writer.Line("var candidate = entries[candidateAt];");

							using (writer.Block(
								$"if (candidate.Kind == ParserEntry.Capture && candidate.CallIndex == {frame} && " +
								$"({string.Join(" || ", tests)}))"))
							{
								Measure(writer, $"guardCaptured{memberIndex}", joined: true, overlaps);
							}
						}

						CheckMeasured(writer, $"guardCaptured{memberIndex}", member, rule);

						WriteJoin(
							writer, $"guardCaptured{memberIndex}", member.IsOptional, overlaps,
							$"for (var candidateAt = entries.Count - 1; candidateAt > {floor}; candidateAt--)",
							"candidateAt", frame, slots.Select(slot => _captureOffsets[rule] + slot));

						continue;
					}

					writer.Line($"var guardCaptured{memberIndex}At = -1;");

					using (writer.Block($"for (var candidateAt = entries.Count - 1; candidateAt > {floor}; candidateAt--)"))
					{
						writer.Line("var candidate = entries[candidateAt];");

						using (writer.Block(
							$"if (candidate.Kind == {(member.Rule is null ? "ParserEntry.Capture" : "ParserEntry.RuleCapture")} && " +
							$"candidate.CallIndex == {frame} && " +
							$"({string.Join(" || ", tests)}))"))
						{
							writer.Line($"guardCaptured{memberIndex}At = " +
								(member.Rule is null ? "candidateAt;" : "candidate.Position;"));
							writer.Line("break;");
						}
					}

					if (member.Rule is null)
						writer.Line(
							$"var guardCaptured{memberIndex} = guardCaptured{memberIndex}At < 0 ? " +
							(BorrowedCaptures ? EmptyCapture : member.IsOptional ? "null" : "string.Empty") + " : " +
							Cut(
								member,
								$"entries[guardCaptured{memberIndex}At].Position",
								$"entries[guardCaptured{memberIndex}At].Value - " +
								$"entries[guardCaptured{memberIndex}At].Position") + ";");
					else if (!scalarGuard)
					{
						using (writer.Block(
							$"if (guardCaptured{memberIndex}At >= 0 && !guardBuilt[guardCaptured{memberIndex}At])"))
						{
							writer.Line($"guardValues[guardCaptured{memberIndex}At] = parser;");
							writer.Line($"guardFrom = global::System.Math.Min(guardFrom, guardCaptured{memberIndex}At);");
							writer.Line("guardNeedsMaterialization = true;");
						}

						// What building the value threw where it was read is thrown before the guard is handed it.
						if (HoldsOrdered)
							writer.Line(
								$"else if (guardCaptured{memberIndex}At >= 0 && guardValues[guardCaptured{memberIndex}At] is Parser_DotGram.Fault held{memberIndex}) " +
								$"held{memberIndex}.Thrown.Throw();");
					}
				}

				if (hasTyped)
				{
					if (scalarGuard)
						MaterializeScalarGuard(writer, visible);
					else
						writer.Line(
							$"if (guardNeedsMaterialization) {Tag.Named("Materialize")}(text, parser, " +
							$"entries{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument}, guardFrom);");

					for (var memberIndex = 0; memberIndex < visible.Count; memberIndex++)
					{
						var (member, slots) = visible[memberIndex];

						if (member.Rule is null)
							continue;

						var type = _results.ValueOf(member.Rule);

						if (!member.IsSequence)
						{
							if (!member.IsOptional)
								writer.Line($"global::System.Diagnostics.Debug.Assert(guardCaptured{memberIndex}At >= 0);");

							writer.Line(member.IsOptional
								? $"{_results.Optional(type)} guardCaptured{memberIndex} = guardCaptured{memberIndex}At < 0 ? " +
									$"default({_results.Optional(type)}) : " +
									ValueFrom(type, $"guardCaptured{memberIndex}At") + ";"
								: $"var guardCaptured{memberIndex} = " +
									ValueFrom(type, $"guardCaptured{memberIndex}At") + ";");

							continue;
						}

						var tests = new List<string>(slots.Count);

						foreach (var slot in slots)
							tests.Add($"candidate.State == {_captureOffsets[rule] + slot}");

						var collected = GuardSequenceTest(rule, slots, frame);

						writer.Line($"var guardCaptured{memberIndex}Count = 0;");

						using (writer.Block($"for (var candidateAt = {floor} + 1; candidateAt < entries.Count; candidateAt++)"))
						{
							writer.Line("var candidate = entries[candidateAt];");
							writer.Line($"if ({collected}) guardCaptured{memberIndex}Count++;");
						}

						writer.Line($"var guardCaptured{memberIndex} = {CSharpEmitter.FilledArray(type, $"guardCaptured{memberIndex}Count")};");
						writer.Line($"var guardCaptured{memberIndex}Item = 0;");

						using (writer.Block($"for (var candidateAt = {floor} + 1; candidateAt < entries.Count; candidateAt++)"))
						{
							writer.Line("var candidate = entries[candidateAt];");

							using (writer.Block($"if ({collected})"))
							{
								writer.Line("var guardValueAt = candidate.Kind == ParserEntry.Recovery ? candidateAt : candidate.Position;");
								writer.Line(
									$"guardCaptured{memberIndex}[guardCaptured{memberIndex}Item++] = " +
									ValueFrom(type, "guardValueAt") + ";");
							}
						}
					}
				}

				if (accumulator is not null)
					writer.Line(
						$"var guardAccumulated = {FoldSoFar(rule)}(text, parser, " +
						$"entries{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument}, call);");

				// To wherever failure is routed, like a terminal test — which today is
				// `Fail:` everywhere but inside a committed choice, where a refused guard
				// falls to the next tail rather than into the unwinder. A guard reads
				// nothing and records nothing, so there is nothing to unwind past.
				var guardCall = $"{method}({string.Join(", ", arguments)})";

				if (dispatch)
				{
					// What the guard chose, told as whether it let the reading on at all.
					if (Tracing is not null)
					{
						writer.Line($"var chosen = {guardCall};");
						writer.Line(
							$"{(_lowering ? "" : "if (lookahead < 0) ")}failure.Trace?.Guard({Tracing.GuardOf((Node.Guard)node)}, p, (uint)chosen < {selection.Targets.Length}u);");
						guardCall = "chosen";
					}

					using (writer.Block($"switch ({guardCall})"))
					{
						for (var index = 0; index < selection.Targets.Length; index++)
							writer.Line($"case {index}: goto {Label(writer, selection.Targets[index])};");
						writer.Line($"default: {Cleared()} goto {Label(writer, _fail)};");
					}

					return state;
				}

				if (Tracing is not null)
				{
					Tracing.AsksGuards = true;
					guardCall = $"GuardAsked_DotGram(ref failure, {Tracing.GuardOf((Node.Guard)node)}, p, {guardCall}, {(_lowering ? "true" : "lookahead < 0")})";
				}

				writer.Line($"if (!{guardCall}) {{ {GuardCleared((Node.Guard)node)} goto {Label(writer, _fail)}; }}");
				writer.Line($"goto {Label(writer, next)};");

				return state;
			}

			case Node.Marked(var body, var text):
			{
				// Two entries and no dispatch: nothing reads a mark while the text is read,
				// so neither of these is a state the engine ever comes back to. The opening
				// stands over what follows until the close is reached, and unwinding needs
				// no case of its own — an abandoned reading takes both away with everything
				// else it wrote, which is the whole of what restoring a mark means here.
				var site   = MarkSite(text);
				var closed = Reserve(out var atClose);
				var inner  = Compile(body, closed, following);
				var opened = Reserve(out var atOpen);

				atOpen.Line(
					$"entries.Add(new ParserEntry(ParserEntry.StateSet, {site}, p, " +
					"call, atomic, repeat, lookahead, 0));");
				atOpen.Line($"Step_DotGram(\"set state\", {site}, p, entries.Count{Traced});");
				atOpen.Line($"goto {Label(atOpen, inner)};");

				atClose.Line(
					$"entries.Add(new ParserEntry(ParserEntry.StateEnd, {site}, p, " +
					"call, atomic, repeat, lookahead, 0));");
				atClose.Line($"Step_DotGram(\"end state\", {site}, p, entries.Count{Traced});");
				atClose.Line($"goto {Label(atClose, next)};");

				return opened;
			}

			case Node.Atomic atomic:
				return CompileAtomic(atomic, next, following);

			case Node.Repeat repeat:
			{
				if (_recoveries.TryGetValue(node, out var recovery))
					return CompileRecoveringRepeat(repeat, recovery, next, following);

				// A lowered method has no arena and no trace: the scans below keep a run entry to
				// give back from and trace it, so a repetition the lowering proved silent is
				// compiled as the loop it was proved to be.
				if (_lowering && SilentRepeat(repeat, following))
					return CompileSilentRepeat(repeat, next, following);

				if (PaddedDelimiter(repeat) is { } delimiter)
					return CompilePaddedScan(repeat, delimiter.Padding, delimiter.Stop, next, following);

				if (GuardedCharacterTest(repeat.Body) is { } guardedTest)
					return CompileRun(repeat, guardedTest, next, following);

				if (SilentRepeat(repeat, following))
					return CompileSilentRepeat(repeat, next, following);

				return RunTest(repeat.Body) is { } runTest
					? CompileRun(repeat, runTest, next, following)
					: CompileRepeat(repeat, next, following);
			}

			// Nothing was skipped here (§4.5's `~`). Over characters the seam was never
			// woven and there is nothing to ask, so this is not a state at all; over kinds
			// the tokens carry where each began and how long it is, and adjacency is the
			// one comparison over the pair.
			case Node.Glue:
			{
				if (!OverKinds)
					return next;

				var apart = Unglued(_glued);

				_glued = null;

				if (apart is null)
					return next;

				var glued = Reserve(out var atGlue);

				atGlue.Line($"if ({apart})");

				using (atGlue.Block(""))
					EmitTerminalFailure(atGlue, _fail, DeclareExpected(Displays(node)));

				atGlue.Line($"goto {Label(atGlue, next)};");

				return glued;
			}

			// One comparison against the character behind, and nothing else: no entry,
			// no state of its own beyond this one, and failing it is an ordinary failure.
			case Node.Behind(var boundary):
			{
				var state     = Reserve(out var writer);
				var arrayName = DeclareExpected(Displays(node));

				_usesChar = true;

				using (writer.Block("if (p > 0)"))
				{
					writer.Line($"c = {ReadAt("p - 1")};");
					writer.Line($"if ({CSharpEmitter.Test(boundary, Tabulate)})");
					using (writer.Block(""))
						EmitTerminalFailure(writer, _fail, arrayName);
				}

				writer.Line($"goto {Label(writer, next)};");

				return state;
			}

			// Which parsers keep this alternative was answered while they were generated; the one
			// question left is whether this is one of them, and it is one shift.
			case Node.Reading(var readings):
			{
				var state = Reserve(out var writer);

				writer.Line($"if (((0x{readings:X}UL >> parserReading) & 1UL) == 0UL)");
				using (writer.Block(""))
					EmitFailure(writer, _fail);

				writer.Line($"goto {Label(writer, next)};");

				return state;
			}

			case Node.Lookahead(var isPositive, var body):
			{
				// A silent body needs no entry: entering is a checkpoint local, leaving is
				// putting the position back — the same door a possessive turn leaves by.
				// The same test `Silent`'s own Lookahead case asks, so the two agree.
				if (SilentLook(body))
				{
					// A body one character decides needs no checkpoint either: the
					// lookahead is its test and nothing else — no local, no consuming,
					// no rewinding. §4.6 weaves one of these around every word literal,
					// so the boundary of a keyword is one comparison each side.
					if (RunTest(body) is { } asked && asked != "true")
					{
						_usesChar = true;

						var predicate = Reserve(out var atAsk);
						var askedName = LookSaid(node);

						// At the end of the text the look is asked of nothing, and records nothing either way:
						// where a stream reads it, that is said here or nowhere.
						if (isPositive)
						{
							atAsk.Line($"if ({Short(1)})");
							using (atAsk.Block(""))
								EmitLookRefusal(atAsk, node, askedName, atEnd: true);
							atAsk.Line($"c = {ReadAt("p")};");
							atAsk.Line($"if (!({asked}))");
							using (atAsk.Block(""))
								EmitLookRefusal(atAsk, node, askedName);
						}
						else
						{
							using (atAsk.Block($"if ({Room(1)})"))
							{
								atAsk.Line($"c = {ReadAt("p")};");
								atAsk.Line($"if ({asked})");
								using (atAsk.Block(""))
									EmitLookRefusal(atAsk, node, askedName);
							}

						}

						atAsk.Line($"goto {Label(atAsk, next)};");

						return predicate;
					}

					var mine = _depth++;

					// The rewind doors are where the body's outcomes go, and a pending
					// site opened inside would be jumped past — the flag `Silent`'s own
					// Lookahead case put down.
					var checkpoints = _checkpointsAllowed;

					_checkpointsAllowed = false;

					if (isPositive)
					{
						// Body matched: rewind and carry on. Body failed: rewind first,
						// then fail outward — a lookahead does not report how far it
						// looked, and both doors go through the same local.
						// What the body marked is put back as it was whatever the look answers, and a
						// look refused where the body ran out — a literal of it marked the input, or a
						// test of it was refused at the end, which the body's ways back mark (GiveBack)
						// and the way out finds it standing at — marks it where it began: it is refused
						// there, and starved there (§7.5). A look that holds wants nothing more of the
						// input, whatever its body tried on the way.
						var marking   = _doorNegating == 0;
						var rewind    = GiveBack(next, mine, out var start, before: marking ? [$"failure.OutOfInput = ranOut{mine};"] : null, marks: false);
						var failed    = _fail;
						var outward   = failed;

						// In the seam, what the body refused is not recorded (Unrecorded): put back,
						// the refusal goes outward as one that records nothing.
						if (Unrecords(node))
						{
							outward = Reserve(out var atQuiet);

							atQuiet.Line($"expected = {Recorded("p")} ? null : {Unrecorded()};");
							atQuiet.Line($"goto {Label(atQuiet, failed)};");
						}

						// Elsewhere what the body wanted is not what the parse was refused for: the look refuses where
						// it began and names nothing, as the methods' reader records it. Not inside a lexeme, whose
						// door names the lexeme where the look began only where something was refused there; nor
						// where the body reads a lexeme, which is named where the look began (§7.5: `?=(Name)`).
						else if (!LooksNamedByLexeme && !ReadsALexeme(body))
						{
							outward = Reserve(out var atSilent);

							atSilent.Line("expected = null;");
							atSilent.Line($"goto {Label(atSilent, failed)};");
						}

						// Nor inside a lexeme where nothing names it: past where the lexeme began, or on the reading's first
						// entry of one a publication reads from the top (LookUnnamedWhere).
						else if (LookUnnamedWhere(node) is { } unnamed)
						{
							outward = Reserve(out var atSilent);

							atSilent.Line($"if ({unnamed}) expected = null;");
							atSilent.Line($"goto {Label(atSilent, failed)};");
						}

						var backOut   = GiveBack(outward, mine, out _, before: marking
							? [$"if ((failure.OutOfInput > {start} || {Past("p")}) && {start} + 1 > ranOut{mine}) ranOut{mine} = {start} + 1;", $"failure.OutOfInput = ranOut{mine};"]
							: null, marks: false);

						_fail = backOut;
						_doorLooking++;

						var flatInner = Compile(body, rewind, FollowSets.Continuation.All);

						_doorLooking--;
						_fail = failed;

						var flatState = Reserve(out var atFlatEnter);

						atFlatEnter.Line($"{start} = p;");

						if (marking)
						{
							atFlatEnter.Line($"ranOut{mine} = failure.OutOfInput;");
							_ranOuts.Add((mine, flatState));
						}

						atFlatEnter.Line($"goto {Label(atFlatEnter, flatInner)};");

						_depth = mine;
						_checkpointsAllowed = checkpoints;

						return flatState;
					}

					// Negative: the body failing is this succeeding, so the body's own
					// failures rewind and continue; the body matching is this failing.
					// A negative look holds where its body refuses and wants nothing more of the input:
					// the mark of input that ran out inside it — in a rule it calls read in states, or
					// in a scanner, which its own literals never write under `_doorNegating` — is put
					// back whatever the look answered.
					var marks   = MayRunOut(body);
					var after   = next;

					if (marks)
					{
						after = Reserve(out var atRestored);

						atRestored.Line($"failure.OutOfInput = ranOut{mine};");
						atRestored.Line($"goto {Label(atRestored, next)};");
					}

					var resume    = GiveBack(after, mine, out var begun, marks: false);
					var matched   = Reserve(out var atMatched);
					var arrayName = LookSaid(node);
					var saved     = _fail;

					_fail = resume;
					_doorLooking++;
					_doorNegating++;

					var refused = Compile(body, matched, FollowSets.Continuation.All);

					_doorNegating--;
					_doorLooking--;
					_fail = saved;
					_checkpointsAllowed = checkpoints;

					var entered = Reserve(out var atEnter);

					atEnter.Line($"{begun} = p;");

					if (marks)
						atEnter.Line($"ranOut{mine} = failure.OutOfInput;");

					atEnter.  Line($"goto {Label(atEnter, refused)};");
					atMatched.Line($"p = {begun};");

					if (marks)
						atMatched.Line($"failure.OutOfInput = ranOut{mine};");

					EmitLookRefusal(atMatched, node, arrayName);

					if (marks)
						_ranOuts.Add((mine, entered));

					// The entry writes the local and the way out on a match reads it, so it is
					// declared wherever the entry is written and not only where the door the body's
					// refusals leave by is: a body that cannot refuse (one that matches nothing as
					// well as something) never writes that door, and the local went undeclared (CS0103).
					_turns.Add((mine, entered));

					_depth = mine;

					return entered;
				}

				var success = Reserve(out var atSuccess);

				_lookNaming++;

				var inner   = Compile(body, success, FollowSets.Continuation.All);

				_lookNaming--;

				var state   = Reserve(out var writer);

				// Entered with 2 for its value where its refusal records nothing (Unrecorded): Fail:
				// records a positive look's refusal where it pops the entry, and asks the value.
				var quietly = isPositive && Unrecords(node);

				_unrecordsLooks |= quietly;
				_arenaLooks     |= isPositive;

				// A positive look keeps the mark of input that ran out as it found it where it is
				// entered (as its rule index, which a positive look has no use for), to put it back
				// whatever it answers (Fail:).
				writer.Line("var lookaheadIndex = entries.Count;");
				writer.Line(
					$"entries.Add(new ParserEntry(ParserEntry.Lookahead, {Resuming(writer, next)}, p, call, atomic, " +
					$"repeat, lookahead, {(isPositive ? quietly ? 2 : 1 : 0)}{(isPositive ? ", failure.OutOfInput" : "")}));");
				writer.Line("lookahead = lookaheadIndex;");

				if (!isPositive)
					writer.Line("negating++;");

				writer.Line($"Step_DotGram(\"enter {(isPositive ? "positive" : "negative")} lookahead\", {Mark(Lands, inner)}, p, entries.Count{Traced});");
				writer.Line($"goto {Label(writer, inner)};");

				atSuccess.Line("global::System.Diagnostics.Debug.Assert(lookahead >= 0 && lookahead < entries.Count);");
				atSuccess.Line("var looked = entries[lookahead];");
				atSuccess.Line("global::System.Diagnostics.Debug.Assert(looked.Kind == ParserEntry.Lookahead);");

				if (Caches)
					atSuccess.Line("parser.Truncate(lookahead, entries);");

				atSuccess.Line("entries.RemoveRange(lookahead, entries.Count - lookahead);");
				atSuccess.Line("p         = looked.Position;");
				atSuccess.Line("call      = looked.CallIndex;");
				atSuccess.Line("atomic    = looked.AtomicIndex;");
				atSuccess.Line("repeat    = looked.RepeatIndex;");
				atSuccess.Line("lookahead = looked.LookaheadIndex;");

				if (isPositive)
				{
					atSuccess.Line("failure.OutOfInput = looked.RuleIndex;");
				}
				else
				{
					atSuccess.Line("negating--;");
					_usesNegating = true;
				}

				atSuccess.Line($"Step_DotGram(\"lookahead body matched\", {Mark(Lands, next)}, p, entries.Count{Traced});");

				// A negative look in the seam records nothing when refused (Unrecorded). Elsewhere its
				// refusal is recorded with what `expected` holds, which a look inside the trivia before
				// it may have left as the sentinel: that is put back to nothing, or the refusal went
				// unrecorded too. What else the body's last refusal left there is said as it was.
				// Whether the machine has the sentinel is asked of the grammar (Sentinel), not of what
				// was compiled so far: the trivia whose look declares it may be a namespace's, compiled
				// after the rule that calls it.
				if (!isPositive && Unrecords(node))
					atSuccess.Line($"expected = {Unrecorded()};");
				else if (!isPositive && !LooksNamedByLexeme)
					atSuccess.Line("expected = null;");
				else if (!isPositive)
				{
					// Inside a lexeme, where no lexeme's name stands in for it, it names nothing (LookUnnamedWhere).
					if (LookUnnamedWhere(node) is { } unnamed)
						atSuccess.Line($"if ({unnamed}) expected = null;");

					if (!_lowering && Sentinel is not null)
						atSuccess.Line($"if (global::System.Object.ReferenceEquals(expected, {Sentinel})) expected = null;");
				}

				atSuccess.Line($"goto {(isPositive ? Label(atSuccess, next) : "Fail")};");

				return state;
			}

			case Node.Bind(var binding, var bound, _):
				return CompileBind(binding, bound, next, following);

			case Node.Same(var binding, _):
				return CompileSame(node, binding, next);

			case Node.Counted counted:
				return CompileCounted(counted, next, following);

			default:
				throw new InvalidOperationException($"Unsupported unified-automaton node: {node.GetType().Name}.");
		}
	}

	/// <summary>
	/// Whether a call to this rule is compiled as the rule's own code, in place of the call.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A call costs a frame in the arena, a jump away and a dispatch back. None of that buys
	/// anything for a rule that produces no value and cannot reach itself: its body is
	/// ordinary control flow, and control flow is what the caller already is. Expansion
	/// terminates because the call graph beneath a non-recursive rule is a DAG, and what the
	/// duplication costs is code size, which this project spends freely.
	/// </para>
	/// <para>
	/// The conditions are each about something the frame is the only place to keep. A
	/// declared type or a result means a value is materialized at the rule's boundary; a
	/// capture inside the body means a span is recorded against that boundary; recursion
	/// means the depth is bounded by the input rather than by the grammar. Anything else is
	/// a rule only in the source text.
	/// </para>
	/// </remarks>
	/// <remarks>
	/// <para>
	/// Not a rule that says its own refusal (§4's <c>on fail</c>), on the engine: there it is entered,
	/// so that its call is an entry <c>Fail:</c> pops and says the sentence at (SaidOnFail). Asked here,
	/// where the analyses ask it too (Silent and the rest), so that what they prove of a call and how
	/// the call is written cannot disagree. A flat method inlines it and says it at a door.
	/// </para>
	/// <para>
	/// Three answers in one, and only one of them is C#'s. That a rule saying its own refusal is
	/// entered by its call is recognition: the refusal it says is its own words, which any target says
	/// (<see cref="MachinePlan.ReadInPlace"/> leaves such a rule out, <see cref="MessageSite"/> records it).
	/// The ceiling on what is written in place (<see cref="ExecutionPlan.WrittenInPlace"/>, against
	/// <see cref="MeantInPlace"/>'s <see cref="ExecutionPlan.CompiledInPlace"/>) is the size of the text
	/// C# is given, and where the readers ask it of a one-character test it chooses only how the test is
	/// spelled, the body written out or its distinct tests (<see cref="CSharpLedger.TestOf"/>), which test
	/// the same characters. Where the delimited scans ask it (<c>Machine.Delimiter.cs</c>) it chooses the
	/// shape of a loop — a search for the stop characters, or a test a turn — which says nothing a
	/// refusal says either, but is a choice of how to lower the loop that another target makes against
	/// a ceiling of its own. No grammar of the repository's reaches the ceiling with a call a reader
	/// tests as one character.
	/// </para>
	/// </remarks>
	bool CanInline(RuleSymbol rule)
	{
		return _plan.WrittenInPlace.Contains(rule) && (_lowering && !_planningLowered || SaysOf(rule) is null);
	}

	/// <summary>
	/// The rules of <see cref="ExecutionPlan.WrittenInPlace"/> with a guard that reads its own extent,
	/// <c>parserText</c> or <c>parserSpan</c>, after something the rule read; found the first time it is asked.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Both are cut from where the guard's rule began (§4.1), and the engine takes that from the frame the
	/// guard stands in. Written in place of its call, the frame is the caller's, and the guard was handed the
	/// caller's text from the caller's start: it refused what a reader by methods accepted, and at every turn
	/// of a repetition around the call it cut a longer string. So where such a rule is written in place, its
	/// body begins by marking where it began (<see cref="MarkStart"/>), and its guards read the mark.
	/// </para>
	/// <para>
	/// A guard before anything its rule reads (<see cref="AtRuleStart"/>) is where its rule began, and is
	/// handed that without a mark: the rules that open with a test of what they may read, one character or a
	/// block of them, are the ones a reading calls most often.
	/// </para>
	/// <para>
	/// Over what the rule reads (<see cref="NodeWalk.Reading(Node, RecognitionGraph)"/>), its recoveries'
	/// synchronizations included, as a guard there is compiled with the body.
	/// </para>
	/// </remarks>
	HashSet<RuleSymbol>? _guardsOwnExtent;

	bool GuardsOwnExtent(RuleSymbol rule)
	{
		if (_guardsOwnExtent is null)
		{
			_guardsOwnExtent = [];

			foreach (var written in _plan.WrittenInPlace)
			{
				var body = _graph.Bodies[written];

				foreach (var node in NodeWalk.Reading(body, _graph))
					if (node is Node.Guard { Text: var condition } guard &&
						CSharpEmitter.UsesExtent(_graph, condition) &&
						!AtRuleStart(body, guard))
					{
						_guardsOwnExtent.Add(written);

						break;
					}
			}
		}

		return _guardsOwnExtent.Contains(rule);
	}

	/// <summary>
	/// Whether <paramref name="guard"/> stands where <paramref name="body"/> begins, with nothing read before
	/// it: only looks, guards and nothing stand before it, in the alternative it is in, and no repetition that
	/// may turn more than once holds it.
	/// </summary>
	static bool AtRuleStart(Node body, Node.Guard guard)
	{
		var node = body;

		while (true)
		{
			switch (node)
			{
				case Node.Guard when ReferenceEquals(node, guard):
					return true;

				case Node.Sequence(var parts):
				{
					Node? holding = null;

					foreach (var part in parts)
					{
						if (NodeWalk.Descendants(part).Any(one => ReferenceEquals(one, guard)))
						{
							holding = part;

							break;
						}

						if (part is not (Node.Empty or Node.Guard or Node.Lookahead or Node.Behind))
							return false;
					}

					if (holding is null)
						return false;

					node = holding;

					break;
				}

				case Node.Choice(var alternatives):
				{
					var holding = alternatives.FirstOrDefault(one => NodeWalk.Descendants(one).Any(inner => ReferenceEquals(inner, guard)));

					if (holding is null)
						return false;

					node = holding;

					break;
				}

				case Node.Lookahead(_, var looked):
					node = looked;

					break;

				case Node.Atomic(var inside):
					node = inside;

					break;

				case Node.Marked(var inside, _):
					node = inside;

					break;

				case Node.Repeat(var repeated, _, var most) when most == 1:
					node = repeated;

					break;

				default:
					return false;
			}
		}
	}

	/// <summary>
	/// The rules whose bodies are being compiled in place of a call with a mark of where they began
	/// (<see cref="MarkStart"/>), which a guard of theirs reads instead of the frame.
	/// </summary>
	/// <remarks>
	/// A set and not a stack: a rule written in place reaches no call of itself.
	/// </remarks>
	readonly HashSet<RuleSymbol> _markedInPlace = [];

	/// <summary>Whether a written state puts a start mark in the arena, which unwinding then passes over.</summary>
	bool _marksStarts;

	/// <summary>
	/// The mark's <c>State</c>: a <c>ParserEntry</c> of kind <c>CaptureOpen</c> that no capture's
	/// slot can be, so that a capture's bracket count passes it over.
	/// </summary>
	int StartMark(RuleSymbol rule)
	{
		return -2 - _ruleIds[rule];
	}

	/// <summary>
	/// The state that marks where <paramref name="rule"/>'s body, written in place, began, and goes on to it.
	/// </summary>
	/// <remarks>
	/// An entry in the arena rather than a local, so that a way back into the body finds the mark its own
	/// reading of the rule wrote, whatever was read since: the mark is given back with what it began, as a
	/// capture's opening is. The local beside it is only a hint of where the latest mark stands, which a
	/// guard checks and searches behind when it no longer holds (<see cref="CloseOpened"/>'s protocol).
	/// </remarks>
	int MarkStart(RuleSymbol rule, int body)
	{
		var marking = Reserve(out var atMark);
		var id      = _ruleIds[rule];

		_marksStarts = true;

		atMark.Line($"began{id} = entries.Count;");
		atMark.Line($"entries.Add(new ParserEntry(ParserEntry.CaptureOpen, {StartMark(rule)}, p, call, atomic, repeat, lookahead, 0));");
		atMark.Line($"goto {Label(atMark, body)};");

		return marking;
	}

	/// <summary>Whether any written state touches the local a start mark is hinted in (<see cref="MarkStart"/>).</summary>
	bool UsesBegan(int id)
	{
		foreach (var index in _order)
			if (_bodies[index].Contains($"began{id} ", StringComparison.Ordinal) ||
				_bodies[index].Contains($"began{id};", StringComparison.Ordinal))
				return true;

		return false;
	}

	/// <summary>
	/// Whether <see cref="Silent"/> is asked whether a publication may be lowered (<see cref="CanLower"/>,
	/// <see cref="CanLowerValued"/>): asked as the lowered method is written, but for the one rule the plan keeps on
	/// the engine.
	/// </summary>
	/// <remarks>
	/// A lowered method reads in place a rule that says its own refusal (§4's <c>on fail</c>) and says it at a door,
	/// where the reader and a stream say the rule's refusal otherwise inside a look (§7.5): such a rule read in place
	/// keeps the publication off the lowered path. One the method scans keeps the plan it had before this question
	/// was asked; that does not make its refusal read as the reader's: the lowered method still says such a rule's
	/// refusal, and a look's, in words of its own, with the same outcome and position.
	/// </remarks>
	bool _planningLowered;

	/// <summary>
	/// Whether a call of the rule is read here as one scan and nothing else, which fails where the call is failed to;
	/// the first of the three ways <see cref="Compile"/> writes a call, and the one <see cref="Silent"/> takes for
	/// silent without asking the body.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A call of a rule with a scanner is not always that. Outside the trivia and the looks the engine scans first
	/// and reads the rule where the scan refused (<see cref="ScansFirst"/>); that reading is the call written as
	/// any other, in place (<see cref="CallInPlace"/>) or entered on the arena, and its refusal leaves as that way
	/// of writing it leaves: through <c>Fail:</c> where the call is an entry. Taking such a call for one scan, the
	/// analysis compiled a repetition over it into a loop kept in locals whose turns leave by a door, while the
	/// reading's refusal went to <c>Fail:</c>, where the loop has no way back: the whole reading was refused where
	/// the loop should have ended.
	/// </para>
	/// <para>
	/// Asked by <see cref="Compile"/>, and by <see cref="Silent"/> through <see cref="ScannedHere"/> under the
	/// same modes, so that what is proved of a call and how it is written are one decision. Asked where fewer of
	/// the modes that scan are on (a look entered on the arena, the trivia) it answers no more often, which only
	/// proves less.
	/// </para>
	/// </remarks>
	bool CallScanned(RuleSymbol rule, FollowSets.Continuation following)
	{
		return ScannerOf(rule) is not null &&
			(ScannedHere(rule) || _lowering && !(CanInline(rule) && SilentInPlace(rule, following)));
	}

	/// <summary>
	/// The part of <see cref="CallScanned"/> the modes decide alone: the trivia and what it calls, a rule whose scan
	/// says all of its refusal (<see cref="ScanSaysAll"/>), and any call inside a look. A lowered method scans
	/// besides only what it cannot read in place silently, so there a call with a scanner is silent either way.
	/// </summary>
	bool ScannedHere(RuleSymbol rule)
	{
		return _seamRule || SeamReached.Contains(rule) || ScanSaysAll(rule) || _doorLooking > 0 || _lookNaming > 0;
	}

	/// <summary>
	/// Whether a call not scanned alone (<see cref="CallScanned"/>) is read in place rather than entered on the
	/// arena: the second of the ways <see cref="Compile"/> writes a call, and the only one besides the scan that
	/// <see cref="Silent"/> may find silent. Not the trivia where a reading counts how many readings of it it is
	/// inside (Shared): its call is the entry <c>Return:</c> and <c>Fail:</c> count it back by.
	/// </summary>
	bool CallInPlace(RuleSymbol rule)
	{
		return CanInline(rule) && !(CountsSeam && !_lowering && SeamRoots.Contains(rule));
	}

	readonly ExecutionPlan _plan;

	/// <summary>
	/// Writes the opening of a capture kept in the arena: an entry of its own, and where it is
	/// in a local, the hint <see cref="CloseOpened"/> tries first.
	/// </summary>
	void OpenCapture(Writer writer, int slot)
	{
		writer.Line($"opened{slot} = entries.Count;");
		writer.Line(
			$"entries.Add(new ParserEntry(ParserEntry.CaptureOpen, {slot}, p, " +
			$"{_frame}, atomic, repeat, lookahead, 0));");
	}

	/// <summary>
	/// Writes the close of a capture whose opening is an arena entry, and the capture recorded
	/// from where it opened to here.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The opening is where the local the opening wrote says, wherever that still holds an
	/// opening of this capture in this call. That is the latest opening of it, and in one call
	/// the capture cannot open again before it closes — only a rule that reaches itself opens it
	/// again, in a call of its own. Backtracking does not put the local back, but whatever it
	/// gives back is cut from the arena: a later opening given back leaves the local past the
	/// end, or on an entry that is no opening of this capture in this call, and a close reached
	/// again inside a turn already closed finds its own opening there still. Searching back for
	/// every close counted every record the capture held, and a repetition inside it given back
	/// a turn at a time made that quadratic.
	/// </para>
	/// <para>
	/// Where the local does not hold, the opening is found by counting openings against
	/// closes, the way brackets are counted: an inner call's close, or one reached again after
	/// a later opening was given back. What is found goes back into the local, where a close
	/// reached again inside the same capture finds it: no other opening of the capture in this
	/// call can stand after it, as the capture cannot open again in one call before it closes.
	/// So a capture given back a turn at a time is searched for once, over its own records, and
	/// not once per turn.
	/// </para>
	/// </remarks>
	/// <summary>
	/// The records a close searched back over for its opening, counted where a test asks for it
	/// (<see cref="CountsRules"/>, under <c>DOTGRAM_COUNTS</c>).
	/// </summary>
	string Searched => Tag.Named("Searched");

	void CloseOpened(Writer atClose, int slot, bool stepped = true)
	{
		atClose.Line($"var openedAt = opened{slot};");
		atClose.Line();

		using (atClose.Block(
			"if ((uint)openedAt >= (uint)entries.Count || " +
			"entries[openedAt].Kind != ParserEntry.CaptureOpen || " +
			$"entries[openedAt].State != {slot} || " +
			$"entries[openedAt].CallIndex != {_frame})"))
		{
			atClose.Line("var closed = 0;");
			atClose.Line();

			using (atClose.Block("for (openedAt = entries.Count - 1; openedAt >= 0; openedAt--)"))
			{
				if (CountsRules)
				{
					atClose.Line("#if DOTGRAM_COUNTS");
					atClose.Line($"{Searched}++;");
					atClose.Line("#endif");
				}

				atClose.Line("var opened = entries[openedAt];");
				atClose.Line();
				atClose.Line($"if (opened.State != {slot}) continue;");
				atClose.Line();

				using (atClose.Block("if (opened.Kind == ParserEntry.Capture)"))
				{
					atClose.Line("closed++;");
					atClose.Line("continue;");
				}

				atClose.Line();
				atClose.Line("if (opened.Kind != ParserEntry.CaptureOpen)");
				atClose.Then("continue;");
				atClose.Line();
				atClose.Line("if (closed == 0)");
				atClose.Then("break;");
				atClose.Line();
				atClose.Line("closed--;");
			}

			// What was found is the hint from here on: a turn given back into this capture
			// closes it again, and searched once per turn the search is quadratic again.
			atClose.Line();
			atClose.Line($"opened{slot} = openedAt;");
		}

		atClose.Line();
		atClose.Line("global::System.Diagnostics.Debug.Assert(openedAt >= 0);");
		atClose.Line(
			$"entries.Add(new ParserEntry(ParserEntry.Capture, {slot}, " +
			$"entries[openedAt].Position, {_frame}, atomic, repeat, lookahead, p));");

		if (stepped)
			atClose.Line($"Step_DotGram(\"capture\", {slot}, p, entries.Count{Traced});");
	}

	/// <summary>The machine-wide slot a binding is recorded in.</summary>
	int BindingSlot(TextBinding binding)
	{
		if (!_bindingSlots.TryGetValue(binding, out var slot))
			throw new InvalidOperationException($"{binding} of '{binding.Rule.Name}' is read where no rule of this machine binds it.");

		return slot;
	}

	/// <summary>
	/// <c>$q: X</c>: the span the body matched, recorded in the arena as a text capture is and
	/// in the binding's own slot, which no member names.
	/// </summary>
	/// <remarks>
	/// The arena and not a variable, because the arena is what backtracking puts back: a turn
	/// given back takes the record it made with it, and the reference after it finds the one
	/// made before. Tagged with the call, so that a rule that reaches itself — an element whose
	/// closing tag repeats its opening one — reads its own binding and not an inner one. Opened
	/// and closed in the arena where the rule can open it again before it closes, exactly where
	/// a text capture would be (<see cref="_nestedCaptures"/>).
	/// </remarks>
	int CompileBind(TextBinding binding, Node bound, int next, FollowSets.Continuation following)
	{
		if (_valuesInLocals || _lowering)
			throw new InvalidOperationException($"A binding reached a reading that keeps nothing in the arena: {binding}.");

		var slot    = BindingSlot(binding);
		var close   = Reserve(out var atClose);
		var inner   = Compile(bound, close, following);
		var state   = Reserve(out var writer);

		if (_nestedCaptures.Contains(slot))
		{
			OpenCapture(writer, slot);
			writer.Line($"Step_DotGram(\"open capture\", {slot}, p, entries.Count{Traced});");
			writer.Line($"goto {Label(writer, inner)};");

			CloseOpened(atClose, slot);
			Recorded(atClose, binding, slot);
			atClose.Line($"goto {Label(atClose, next)};");

			return state;
		}

		writer.Line($"capture{slot} = p;");
		writer.Line($"goto {Label(writer, inner)};");

		atClose.Line(
			$"entries.Add(new ParserEntry(ParserEntry.Capture, {slot}, capture{slot}, " +
			"call, atomic, repeat, lookahead, p));");
		atClose.Line($"Step_DotGram(\"capture\", {slot}, p, entries.Count{Traced});");
		Recorded(atClose, binding, slot);
		atClose.Line($"goto {Label(atClose, next)};");

		return state;
	}

	/// <summary>
	/// Where a binding something reads was just recorded, kept in a variable as a hint the
	/// reference checks before it searches (<see cref="FindBinding"/>).
	/// </summary>
	void Recorded(Writer atClose, TextBinding binding, int slot)
	{
		if (_bindingsRead.Contains(binding))
			atClose.Line($"bound{slot} = entries.Count - 1;");
	}

	/// <summary>Whether a written state hands a recognizer of the host its segment (<see cref="ExternalCall"/>).</summary>
	bool CutsSegment()
	{
		// Only a grammar that names `eos` writes the call.
		if (!_graph.Segmented)
			return false;

		foreach (var index in _order)
			if (_bodies[index].Contains("ref segmentEnd", StringComparison.Ordinal))
				return true;

		return false;
	}

	/// <summary>Whether a written state names a binding's hint.</summary>
	bool UsesBound(int slot)
	{
		foreach (var index in _order)
			if (_bodies[index].Contains($"bound{slot} ", StringComparison.Ordinal) ||
				_bodies[index].Contains($"bound{slot};", StringComparison.Ordinal))
				return true;

		return false;
	}

	/// <summary>
	/// Writes <c>var <paramref name="into"/> = …;</c>: the arena index of what a binding last
	/// recorded in the current call.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The newest record of the binding's slot above the call: every route to a reference binds
	/// before it, which lowering made sure of, and a record a failure took back is no longer
	/// there to be found. A look around keeps the call it was entered in, so a reference inside
	/// one finds the binding made outside it.
	/// </para>
	/// <para>
	/// The record the binding last made is where it is nearly always, and that is asked first:
	/// <c>(?!$q &amp; any)*</c> asks at every item, and a search down past every way back the
	/// loop has kept would make the scan the square of the text. The hint is only ever the index
	/// the last close of the slot wrote, so where it still holds a record of the slot and the
	/// call, no newer one can stand above it — a newer one would have moved it. Where it does
	/// not — a failure took the record back, or the rule reached itself and an inner call
	/// recorded since — the arena is searched.
	/// </para>
	/// </remarks>
	void FindBinding(Writer writer, TextBinding binding, string into)
	{
		var slot = BindingSlot(binding);

		writer.Line($"var {into} = bound{slot};");
		writer.Line();

		using (writer.Block(
			$"if ((uint){into} >= (uint)entries.Count || entries[{into}].Kind != ParserEntry.Capture || " +
			$"entries[{into}].State != {slot} || entries[{into}].CallIndex != call)"))
		{
			writer.Line($"{into} = -1;");

			using (writer.Block("for (var candidateAt = entries.Count - 1; candidateAt > call; candidateAt--)"))
			{
				writer.Line("var candidate = entries[candidateAt];");

				using (writer.Block(
					$"if (candidate.Kind == ParserEntry.Capture && candidate.State == {slot} && candidate.CallIndex == call)"))
				{
					writer.Line($"{into} = candidateAt;");
					writer.Line("break;");
				}
			}
		}

		writer.Line($"global::System.Diagnostics.Debug.Assert({into} > call);");
	}

	/// <summary>
	/// <c>$q</c>: the items the binding recorded, compared ordinally with those at the position
	/// and read past — refused at the reference's start, saying it was wanted, where they differ
	/// or the input ends first, as the reader refuses it.
	/// </summary>
	int CompileSame(Node node, TextBinding binding, int next)
	{
		if (_valuesInLocals || _lowering)
			throw new InvalidOperationException($"A reference reached a reading that keeps nothing in the arena: {node}.");

		var state     = Reserve(out var writer);
		var arrayName = DeclareExpected(Displays(node));

		FindBinding(writer, binding, "boundAt");
		writer.Line("var bound = entries[boundAt];");

		using (writer.Block($"if (!{SameText()}(text, p, bound.Position, bound.Value))"))
			EmitTerminalFailure(writer, _fail, arrayName);

		writer.Line("p += bound.Value - bound.Position;");
		writer.Line($"goto {Label(writer, next)};");

		return state;
	}

	/// <summary>
	/// <c>X{#q}</c>, <c>X{#q,}</c>, <c>X{n,#q}</c>: a repetition whose bounds are read where it is
	/// reached and kept, for as long as it runs, in an entry of their own above its count.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The general loop of <see cref="CompileRepeat"/> — a count in the Repeat entry, a way out
	/// per turn past the fewest, a turn taken back where a failure unwinds into it — with none of
	/// its proofs: nothing knows the bounds before the parse, so no turn is taken to be settled
	/// and none is skipped for the character it would begin on. The bounds stand in a passed-over
	/// entry right above the count, which unwinding pops as it pops the count, so a length read
	/// once is the length every turn compares with, as the reader reads it once.
	/// </para>
	/// <para>
	/// A count whose most is below its fewest stops at the most and is refused there, saying
	/// that one more turn was wanted — as the reader says it.
	/// </para>
	/// </remarks>
	int CompileCounted(Node.Counted counted, int next, FollowSets.Continuation following)
	{
		if (_valuesInLocals || _lowering)
			throw new InvalidOperationException($"A count reached a reading that keeps nothing in the arena: {counted}.");

		var (body, min, max) = counted;

		if (RunTest(body) is { } test)
			return CompileCountedRun(body, test, min, max, next);

		_usesTurns = true;
		_usesDead  = true;

		var exit  = Reserve(out var atExit);
		var loop  = Reserve(out var atLoop);
		var after = Reserve(out var atAfter);
		var entry = Reserve(out var atEntry);

		var inner = Compile(
			body, after,
			following.Map(one => new FollowSets.Continuation(
				FirstSets.Of(body, _graph).Or(one.Plain),
				FirstSets.Of(body, _graph).Or(one.Plain))));

		var least  = CountBoundRead(atEntry, min, "leastAt");
		var most   = max is null ? null : SameCountBound(min, max) ? least : CountBoundRead(atEntry, max, "mostAt");
		var stands = FirstSets.StandsStill(body, _graph);

		atEntry.Line("var repeatIndex = entries.Count;");
		atEntry.Line($"entries.Add(new ParserEntry(ParserEntry.Repeat, 0, p, call, atomic, repeat, lookahead, 0{(stands ? ", p" : "")}));");
		atEntry.Line($"entries.Add(new ParserEntry(ParserEntry.Dead, 0, {least}, call, atomic, repeatIndex, lookahead, {most ?? "-1"}));");
		atEntry.Line("repeat = repeatIndex;");
		atEntry.Line($"Step_DotGram(\"enter repeat\", {Mark(Lands, loop)}, p, entries.Count{Traced});");
		atEntry.Line($"goto {Label(atEntry, loop)};");

		atLoop.Line("global::System.Diagnostics.Debug.Assert(repeat >= 0 && repeat + 1 < entries.Count);");
		atLoop.Line("var repeating = entries[repeat];");
		atLoop.Line("var bounds    = entries[repeat + 1];");
		atLoop.Line("global::System.Diagnostics.Debug.Assert(repeating.Kind == ParserEntry.Repeat);");

		if (max is not null)
		{
			using (atLoop.Block("if (repeating.Value >= bounds.Value)"))
			{
				// Only where the two can cross: one number never does, and one length neither.
				if (!SameCountBound(min, max) && min is not CountBound.Items { Count: 0 })
				{
					var wanted = DeclareExpected(Displays(body));

					using (atLoop.Block("if (repeating.Value < bounds.Position)"))
						EmitTerminalFailure(atLoop, _fail, wanted);
				}

				atLoop.Line($"goto {Label(atLoop, exit)};");
			}
		}

		if (min is CountBound.Items { Count: 0 })
			PushRepeatExit(atLoop, exit);
		else
		{
			atLoop.Line("if (repeating.Value >= bounds.Position)");
			atLoop.Then(
				$"entries.Add(new ParserEntry(ParserEntry.Choice, {Resuming(atLoop, exit)}, p, call, atomic, repeat, " +
				$"lookahead, 0{KeptPower}));");
		}

		atLoop.Line($"goto {Label(atLoop, inner)};");

		// The fewest is read where the count is reached, and kept in the entry above it.
		if (stands)
			StandingTurn(atAfter, "entries[repeat + 1].Position", exit);
		else
		{
			atAfter.Line("global::System.Diagnostics.Debug.Assert(repeat >= 0 && repeat < entries.Count);");
			atAfter.Line("var repeated = entries[repeat];");
			atAfter.Line(
				"entries[repeat] = new ParserEntry(ParserEntry.Repeat, 0, repeated.Position, " +
				"repeated.CallIndex, repeated.AtomicIndex, repeated.RepeatIndex, " +
				"repeated.LookaheadIndex, repeated.Value + 1);");
			atAfter.Line(
				"entries.Add(new ParserEntry(ParserEntry.TurnDone, 0, p, call, atomic, repeat, " +
				"lookahead, 0));");
		}

		atAfter.Line($"goto {Label(atAfter, loop)};");

		// The count and its bounds go together, where nothing above them is left to name them.
		atExit.Line("global::System.Diagnostics.Debug.Assert(repeat >= 0 && repeat + 1 < entries.Count);");
		atExit.Line("var finished = entries[repeat];");
		atExit.Line("global::System.Diagnostics.Debug.Assert(finished.Kind == ParserEntry.Repeat);");

		using (atExit.Block("if (entries.Count == repeat + 2)"))
		{
			if (Caches)
				atExit.Line("parser.Truncate(repeat, entries);");

			atExit.Line("entries.RemoveRange(repeat, 2);");
		}

		atExit.Line("repeat = finished.RepeatIndex;");
		atExit.Line("lookahead = finished.LookaheadIndex;");
		atExit.Line($"Step_DotGram(\"leave repeat\", {Mark(Lands, next)}, p, entries.Count{Traced});");
		atExit.Line($"goto {Label(atExit, next)};");

		return entry;
	}

	/// <summary>Whether two bounds of a count are the same number or the same binding's length.</summary>
	static bool SameCountBound(CountBound one, CountBound other)
	{
		return (one, other) switch
		{
			(CountBound.Items(var a), CountBound.Items(var b))         => a == b,
			(CountBound.Length(var a, _), CountBound.Length(var b, _)) => ReferenceEquals(a, b),
			_                                                          => false,
		};
	}

	/// <summary>
	/// A count's bound as C#: a number as written, or the length of what the binding recorded,
	/// looked up into <paramref name="at"/> where the count is reached.
	/// </summary>
	string CountBoundRead(Writer writer, CountBound bound, string at)
	{
		switch (bound)
		{
			case CountBound.Items(var count):
				return count.ToString(CultureInfo.InvariantCulture);

			case CountBound.Length(var binding, _):
				FindBinding(writer, binding, at);

				return $"entries[{at}].Value - entries[{at}].Position";

			default:
				throw new InvalidOperationException($"A count bound the engine does not know: {bound}.");
		}
	}

	/// <summary>
	/// A count whose body is one item a test decides: read as a run, as <see cref="CompileRun"/>
	/// reads a repetition of one, up to the most, and given back an item at a time down to the
	/// fewest — and refused where the run stops short of the fewest, saying the body was wanted
	/// there, as the reader says it.
	/// </summary>
	int CompileCountedRun(Node body, string test, CountBound min, CountBound? max, int next)
	{
		var state = Reserve(out var writer);
		var least = min is CountBound.Items { Count: 0 } ? null : CountBoundRead(writer, min, "leastAt");
		var most  = max is null ? null : least is not null && SameCountBound(min, max) ? least : CountBoundRead(writer, max, "mostAt");

		_usesRuns  = true;
		_scansRuns = true;

		writer.Line("var runStart = p;");

		if (least is not null)
			writer.Line($"var runLeast = {least};");

		if (most is not null)
			writer.Line($"var runMost = {(ReferenceEquals(most, least) ? "runLeast" : most)};");

		using (writer.Block("while (true)"))
		{
			if (most is not null)
				writer.Line("if (p - runStart >= runMost) break;");

			if (_settings.Starves)
			{
				writer.Line($"if ({Short(1)}) break;");
			}
			else
				writer.Line($"if ({Short(1)}) break;");

			if (test != "true")
			{
				_usesChar = true;
				writer.Line($"c = {ReadAt("p")};");
				writer.Line($"if (!({test})) break;");
			}

			writer.Line("p++;");

			CountScanned(writer, Scanned);
		}

		var floor = least is null ? "runStart" : "runStart + runLeast";

		if (least is not null)
		{
			var wanted = DeclareExpected(Displays(body));

			using (writer.Block($"if (p < {floor})"))
				EmitTerminalFailure(writer, _fail, wanted);
		}

		writer.Line($"if (p > {floor})");
		writer.Then(
			$"entries.Add(new ParserEntry(ParserEntry.Run, {Resuming(writer, next)}, {floor}, " +
			$"call, atomic, repeat, lookahead, p{KeptPower}));");
		writer.Line($"Step_DotGram(\"run\", {Mark(Lands, next)}, p, entries.Count{Traced});");
		writer.Line($"goto {Label(writer, next)};");

		return state;
	}

	int CompileLookaheadCapture(int slot, Node seen, int next)
	{
		var success = Reserve(out var atSuccess);
		var inner   = Compile(seen, success, FollowSets.Continuation.All);
		var state   = Reserve(out var writer);

		_arenaLooks = true;

		writer.Line("var lookaheadIndex = entries.Count;");
		writer.Line(
			$"entries.Add(new ParserEntry(ParserEntry.Lookahead, {Resuming(writer, next)}, p, call, atomic, " +
			"repeat, lookahead, 1, failure.OutOfInput));");
		writer.Line("lookahead = lookaheadIndex;");
		writer.Line($"Step_DotGram(\"enter captured positive lookahead\", {Mark(Lands, inner)}, p, entries.Count{Traced});");
		writer.Line($"goto {Label(writer, inner)};");

		atSuccess.Line("global::System.Diagnostics.Debug.Assert(lookahead >= 0 && lookahead < entries.Count);");
		atSuccess.Line("var seenTo = p;");
		atSuccess.Line("var looked = entries[lookahead];");
		atSuccess.Line("global::System.Diagnostics.Debug.Assert(looked.Kind == ParserEntry.Lookahead);");

		if (Caches)
			atSuccess.Line("parser.Truncate(lookahead, entries);");

		atSuccess.Line("entries.RemoveRange(lookahead, entries.Count - lookahead);");
		atSuccess.Line("p         = looked.Position;");
		atSuccess.Line("call      = looked.CallIndex;");
		atSuccess.Line("atomic    = looked.AtomicIndex;");
		atSuccess.Line("repeat    = looked.RepeatIndex;");
		atSuccess.Line("lookahead = looked.LookaheadIndex;");
		atSuccess.Line("failure.OutOfInput = looked.RuleIndex;");
		atSuccess.Line(
			$"entries.Add(new ParserEntry(ParserEntry.Capture, {slot}, p, {_frame}, atomic, " +
			"repeat, lookahead, seenTo));");
		atSuccess.Line($"Step_DotGram(\"capture lookahead\", {slot}, seenTo, entries.Count{Traced});");
		atSuccess.Line($"goto {Label(atSuccess, next)};");

		return state;
	}

	/// <summary>
	/// A positive lookahead at a rule that builds a value, captured: §3.4 has <c>?=X</c> produce
	/// <c>X</c>'s value, and the capture holds that value as a capture of the call would.
	/// </summary>
	/// <remarks>
	/// The lookahead commits the way an atomic group that keeps its records does: the ways back
	/// inside it are put out, and what it recognised stays where it is, so the call it read
	/// stands completed in the arena for a <see cref="ParserEntry"/> of the rule capture kind to
	/// name. Then the input goes back to where the lookahead began. A text capture of a lookahead
	/// takes everything it read off the arena instead, which a value cannot be built from.
	/// </remarks>
	int CompileLookaheadValueCapture(int slot, RuleSymbol looked, Node seen, int next)
	{
		_usesCompleted = true;
		_usesDead      = true;

		var success = Reserve(out var atSuccess);
		var inner   = Compile(seen, success, FollowSets.Continuation.All);
		var state   = Reserve(out var writer);

		_arenaLooks = true;

		writer.Line("var lookaheadIndex = entries.Count;");
		writer.Line(
			$"entries.Add(new ParserEntry(ParserEntry.Lookahead, {Resuming(writer, next)}, p, call, atomic, " +
			"repeat, lookahead, 1, failure.OutOfInput));");
		writer.Line("lookahead = lookaheadIndex;");
		writer.Line($"Step_DotGram(\"enter captured positive lookahead\", {Mark(Lands, inner)}, p, entries.Count{Traced});");
		writer.Line($"goto {Label(writer, inner)};");

		atSuccess.Line("global::System.Diagnostics.Debug.Assert(lookahead >= 0 && lookahead < entries.Count);");
		atSuccess.Line("var seenTo = p;");
		atSuccess.Line("var lookedAt = lookahead;");
		atSuccess.Line("var looked = entries[lookedAt];");
		atSuccess.Line("global::System.Diagnostics.Debug.Assert(looked.Kind == ParserEntry.Lookahead);");
		atSuccess.Line("var capturedCall = completedCall;");
		atSuccess.Line(
			"global::System.Diagnostics.Debug.Assert(" +
			"capturedCall > lookedAt && " +
			"entries[capturedCall].Kind == ParserEntry.Completed && " +
			$"entries[capturedCall].RuleIndex == {_ruleIds[looked]} && " +
			"entries[capturedCall].Value == seenTo);");

		PutOutWaysBack(atSuccess, "lookedAt", inclusive: true);

		atSuccess.Line("p         = looked.Position;");
		atSuccess.Line("call      = looked.CallIndex;");
		atSuccess.Line("atomic    = looked.AtomicIndex;");
		atSuccess.Line("repeat    = looked.RepeatIndex;");
		atSuccess.Line("lookahead = looked.LookaheadIndex;");
		atSuccess.Line("failure.OutOfInput = looked.RuleIndex;");
		atSuccess.Line(
			$"entries.Add(new ParserEntry(ParserEntry.RuleCapture, {slot}, capturedCall, {_frame}, atomic, " +
			"repeat, lookahead, p));");

		if (ContextBuilders.Contains(looked) && _frameOwner is { } owner)
			BuildsInOrder(
				atSuccess, Asked(owner, null, _frame), "capturedCall", "capturedCall",
				$"{Tag.Named("Materialize")}(text, parser, entries{InputArgument}{TokensArgument}{ContextArgument}{ReadingArgument}, capturedCall);",
				marks: true);

		atSuccess.Line($"Step_DotGram(\"capture lookahead value\", {slot}, seenTo, entries.Count{Traced});");
		atSuccess.Line($"goto {Label(atSuccess, next)};");

		return state;
	}

	string GuardSequenceTest(RuleSymbol rule, IReadOnlyList<int> slots, string frame)
	{
		var states = new List<string>(slots.Count);

		foreach (var slot in slots)
			states.Add($"candidate.State == {_captureOffsets[rule] + slot}");

		var accepted =
			$"candidate.Kind == ParserEntry.RuleCapture && candidate.CallIndex == {frame} && " +
			$"({string.Join(" || ", states)})";
		var recovered = new List<string>();

		foreach (var plan in _recoveryPlans)
			if (plan.Rule == rule && plan.Recovery.Factory is not null)
				foreach (var slot in slots)
					if (plan.Slot == _captureOffsets[rule] + slot)
						recovered.Add(
							$"candidate.Kind == ParserEntry.Recovery && candidate.CallIndex == {frame} && " +
							$"candidate.State == {plan.Id}");

		return recovered.Count == 0
			? accepted
			: $"({accepted}) || ({string.Join(" || ", recovered)})";
	}

	int CompileNegativeLookaheadCapture(int slot, Node rejected, int next)
	{
		var matched = Reserve(out var atMatched);
		var inner   = Compile(rejected, matched, FollowSets.Continuation.All);
		var state   = Reserve(out var writer);

		writer.Line("var lookaheadIndex = entries.Count;");
		writer.Line(
			$"entries.Add(new ParserEntry(ParserEntry.Lookahead, {Resuming(writer, next)}, p, call, atomic, " +
			$"repeat, lookahead, 0, {slot}));");
		writer.Line("lookahead = lookaheadIndex;");
		writer.Line("negating++;");

		_usesNegating = true;

		writer.Line($"Step_DotGram(\"enter captured negative lookahead\", {Mark(Lands, inner)}, p, entries.Count{Traced});");
		writer.Line($"goto {Label(writer, inner)};");

		atMatched.Line("global::System.Diagnostics.Debug.Assert(lookahead >= 0 && lookahead < entries.Count);");
		atMatched.Line("var looked = entries[lookahead];");
		atMatched.Line("global::System.Diagnostics.Debug.Assert(looked.Kind == ParserEntry.Lookahead);");

		if (Caches)
			atMatched.Line("parser.Truncate(lookahead, entries);");

		atMatched.Line("entries.RemoveRange(lookahead, entries.Count - lookahead);");
		atMatched.Line("p         = looked.Position;");
		atMatched.Line("call      = looked.CallIndex;");
		atMatched.Line("atomic    = looked.AtomicIndex;");
		atMatched.Line("repeat    = looked.RepeatIndex;");
		atMatched.Line("lookahead = looked.LookaheadIndex;");
		atMatched.Line("negating--;");
		atMatched.Line("expected  = null;");
		atMatched.Line("goto Fail;");

		return state;
	}

	/// <summary>
	/// A run of literal alternatives, read once and decided in place.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Ordinarily a choice writes down where to come back to, goes into the first
	/// alternative, and — when that one fails halfway through — unwinds to the entry, puts
	/// the position back and reads the same characters again from the start.
	/// <c>"abc_x" | "abc_y"</c> reads <c>abc_</c> twice for one character of disagreement.
	/// </para>
	/// <para>
	/// Text alternatives need none of it. What they have in common is read once, and the
	/// position is not moved until one of them has matched whole — so where two of them
	/// differ is simply where the next one is tried, with nothing written down and nothing
	/// unwound. The prefix is what makes it cheap; not moving the position is what makes it
	/// possible, and that holds whether there is a prefix or not.
	/// </para>
	/// </remarks>
	/// <summary>
	/// What is left of the alternatives that continue one already matched, tried in the order
	/// they were written.
	/// </summary>
	/// <remarks>
	/// Reached only by resuming the way back <see cref="CompileLiterals"/> pushes once the
	/// shorter alternative has matched and moved the position, so the characters they share
	/// are behind it and none of them is compared again.
	/// </remarks>
	int CompileCarries(int matched, IReadOnlyList<string> carries, IReadOnlyList<string> displays, int next, int fail)
	{
		var arrayName = DeclareExpected(displays);
		var after     = -1;

		// Last first, so that each knows the state of the ones after it. One that fits goes on
		// and leaves a way back to the ones after it that continue it in turn: `'b' | "bc" | "bcc"`
		// takes "bc" first and comes back for "bcc" where the parse goes wrong past it.
		for (var at = carries.Count - 1; at >= 0; at--)
		{
			var carry = carries[at];
			var rest  = carry.Substring(matched);
			var tests = new List<string> { Room(rest.Length, rest) };
			var state = Reserve(out var writer);
			var again = false;

			for (var later = at + 1; later < carries.Count; later++)
				again |= carries[later].StartsWith(carry, StringComparison.Ordinal);

			if (rest.Length > 1)
				tests.Add(BufferedBytes ? $"text.Matches(p, {Quoted(rest)})" :
					$"global::System.MemoryExtensions.SequenceEqual(text.Slice(p, {rest.Length}), " +
					$"{Spanned(rest)})");
			else
				tests.Add($"{At(0)} == {CSharpEmitter.Char(rest[0])}");

			using (writer.Block($"if ({string.Join(" && ", tests)})"))
			{
				if (again)
				{
					writer.Line(
						$"entries.Add(new ParserEntry(ParserEntry.Choice, {Resuming(writer, after)}, p, call, atomic, " +
						$"repeat, lookahead, 0{KeptPower}));");
					writer.Line($"Step_DotGram(\"push choice\", {Mark(Lands, after)}, p, entries.Count{Traced});");
				}

				writer.Line($"p += {rest.Length};");
				writer.Line($"goto {Label(writer, next)};");
			}

			// Where this one stopped agreeing, or the end where the input ends inside it, recorded as a
			// refusal of its own: the next one is tried from the same place, and the last fails here.
			// Agreed from where the alternative began, prefix and all: the mark of input that ran
			// out inside it stands where the literal began, as it does in a reader that compares
			// the whole literal (§7.5), not past the prefix the run shares. Inside the trivia, recorded
			// only where the input ran out (FurtherSeamed).
			FurtherSeamed(
				writer,
				$"{RanOut()}(text, p - {matched}, {Quoted(carry)}, false, true, {Marks}, ref failure)",
				arrayName);

			if (after >= 0)
				writer.Line($"goto {Label(writer, after)};");
			else
				EmitTerminalFailure(writer, fail, arrayName);

			after = state;
		}

		return after;
	}

	int CompileLiterals(IReadOnlyList<Node> alternatives, int from, int to, int next, int fail)
	{
		var texts    = new List<string>(to - from + 1);
		var displays = new List<string>(to - from + 1);

		for (var i = from; i <= to; i++)
			if (alternatives[i] is Node.Literal(var text))
			{
				texts.Add(text);
				displays.Add(Display(alternatives[i]));
			}

		var shared = texts[0];

		foreach (var text in texts)
		{
			var common = 0;

			while (common < shared.Length && common < text.Length && shared[common] == text[common])
				common++;

			shared = shared.Substring(0, common);
		}

		var state     = Reserve(out var writer);
		var arrayName = DeclareExpected(displays);

		if (shared.Length > 1)
		{
			// One comparison rather than one per character, the same trade Node.Literal makes
			// for a literal of its own and for the same reason: SequenceEqual against a
			// constant is folded into word-sized compares and bounds-checked once, where the
			// chain of text[p + i] it replaces was checked once per character despite the room
			// test above having proved every one of them in range.
			// Input that ends inside what they all begin with: refused where the first of
			// those characters that does not fit stands, or at the end where they all do.
			writer.Line($"if ({Short(shared.Length, shared)})");

			using (writer.Block(""))
			{
				// Where the run gives way to the alternatives after it, which read from where it
				// began, the place is recorded and the position left where it is.
				if (Final(fail))
					ShortOf(writer, shared, false, fail);
				else
				{
					FurtherSeamed(writer, $"{RanOut()}(text, p, {Quoted(shared)}, false, true, {Marks}, ref failure)", arrayName);
					Tied(writer, "p", arrayName);
				}

				EmitTerminalFailure(writer, fail, arrayName);
			}

			writer.Line(BufferedBytes ? $"if (!text.Matches(p, {Quoted(shared)}))" :
				"if (!global::System.MemoryExtensions.SequenceEqual(" +
				$"text.Slice(p, {shared.Length}), {Spanned(shared)}))");

			using (writer.Block(""))
			{
				// Name the character that did not fit, not where the shared prefix started —
				// worked out on a branch the comparison has already failed rather than on the
				// way in, so what it costs is a cost of failing.
				//
				// Only where the failure goes to `Fail:`, which puts the position back from
				// the arena. A prefix conflict chains several of these runs through `fail`,
				// and the run this jumps to reads from where this one started.
				if (Final(fail))
					Sharpen(writer, shared);
				else
				{
					FurtherSeamed(writer, $"{Agreeing()}(text, p, {Quoted(shared)}, false)", arrayName);
					Tied(writer, "p", arrayName);
				}

				EmitTerminalFailure(writer, fail, arrayName);
			}
		}
		else if (shared.Length == 1)
		{
			// A single character has nothing to widen. Its test and the room check fail the
			// same way, so they are folded into one question wherever starvation does not
			// have to be marked between them — the same as Node.Literal's own.
			var room = _settings.Starves ? null : Short(1);

			if (room is null)
			{
				writer.Line($"if ({Short(1)})");

				using (writer.Block(""))
				{
					if (!Final(fail))
						Tied(writer, "p", arrayName);

					EmitTerminalFailure(writer, fail, arrayName);
				}
			}

			writer.Line($"if ({(room is not null ? room + " || " : "")}{At(0)} != {CSharpEmitter.Char(shared[0])})");

			using (writer.Block(""))
			{
				if (!Final(fail))
					Tied(writer, "p", arrayName);

				EmitTerminalFailure(writer, fail, arrayName);
			}
		}

		// One of the texts may be the shared prefix itself — a shorter alternative that
		// begins a longer one, admitted by `PrefixSettled` because nothing can come back
		// for it. Its own test is then empty, which is to say it matches wherever the
		// shared prefix did: it takes the position unconditionally, and neither the
		// alternatives written after it nor the catch-all below can be reached. Writing
		// them anyway is a CS0162 in somebody else's build.
		var settled = false;

		foreach (var text in texts)
		{
			// Not written at all where something before it is its own beginning: this chain
			// is reached by falling past the earlier tests, and a text that continues one of
			// them cannot match where that one did not. It is reached instead by the way
			// back that one pushes, which is where its remainder is compared.
			var reached = true;

			foreach (var earlier in texts)
			{
				if (ReferenceEquals(earlier, text))
					break;

				reached &= !text.StartsWith(earlier, StringComparison.Ordinal);
			}

			if (!reached)
				continue;

			var tests = new List<string>();

			if (text.Length > shared.Length)
				tests.Add(Room(text.Length, text));

			// What is left of this alternative once the shared prefix is behind it, as one
			// comparison rather than one per character — the same trade `Node.Literal`
			// makes, and for the same reason: the room test above has proved every one of
			// these in range and the range-check eliminator will not take its word for it,
			// while `SequenceEqual` against a constant is checked once and compared a
			// machine word at a time. Nothing is sharpened here, and nothing needs to be:
			// an alternative that does not fit is not a failure, it is the next
			// alternative. Where they all fail to fit, the catch-all below walks them
			// together to find how far any of them got.
			var rest = text.Substring(shared.Length);

			if (rest.Length > 1)
				tests.Add(BufferedBytes ? $"text.Matches(p + {shared.Length}, {Quoted(rest)})" :
					$"global::System.MemoryExtensions.SequenceEqual(text.Slice({(shared.Length == 0 ? "p" : $"p + {shared.Length}")}, {rest.Length}), {Spanned(rest)})");
			else if (rest.Length == 1)
				tests.Add($"{At(shared.Length)} == {CSharpEmitter.Char(rest[0])}");

			settled = tests.Count == 0;

			// Everything written after this one that continues it. `"http"` matching does
			// not mean `"https"` cannot: ordered choice prefers the one written first and
			// comes back for the longer if the parse goes wrong past here.
			var carries = new List<string>();

			foreach (var later in texts.GetRange(texts.IndexOf(text) + 1, texts.Count - texts.IndexOf(text) - 1))
				if (later.Length > text.Length && later.StartsWith(text, StringComparison.Ordinal))
					carries.Add(later);

			using (writer.Block(settled ? "" : $"if ({string.Join(" && ", tests)})"))
			{
				if (text.Length > 0)
					writer.Line($"p += {text.Length};");

				// Pushed after the position has moved, which is the whole point: what
				// resumes there resumes past the characters this alternative matched, and
				// the continuation compares only its own remainder. Written the other way
				// round the parse would compare `"http"` a second time to find `"https"`.
				if (carries.Count > 0)
				{
					// A continuation that does not fit fails the choice: it stands past the
					// characters this one matched, where an alternative after the run would be
					// read from the wrong place, and the run is taken only where none of those
					// can be needed once a member has matched (`LaterSettled`).
					var carry = CompileCarries(text.Length, carries, displays, next, Fail);

					writer.Line(
						$"entries.Add(new ParserEntry(ParserEntry.Choice, {Resuming(writer, carry)}, p, call, atomic, " +
						$"repeat, lookahead, 0{KeptPower}));");
					writer.Line($"Step_DotGram(\"push choice\", {Mark(Lands, carry)}, p, entries.Count{Traced});");
				}

				writer.Line($"goto {Label(writer, next)};");
			}

			if (settled)
				break;
		}

		// The shared-prefix guards above name the full set of `texts`, which is right:
		// where the shared prefix itself did not fit, none of them did and none got
		// further than another. This catch-all is where they differ, and `SharpenAll`
		// walks them together — moving to the deepest character any of them agreed with
		// and naming the ones that were still agreeing there.
		//
		// One known gap remains: where a prefix conflict (`"p" | "q" | "pr"`) splits one
		// grammar-level choice into several entry-less `CompileLiterals` runs chained by
		// `fail`, a later run's own `expected` can overwrite an earlier one's before
		// either reaches the real `Fail:` — under-reporting, never mis-attributing or
		// over-reporting.
		if (!settled)
		{
			// How far any of them agreed, and which of them were still agreeing there —
			// which together decide whether this failure or another one is the one
			// reported, and what it says. The shared-prefix guard above sharpens its own
			// branch; this covers the characters past it, where the alternatives differ
			// and each was compared whole.
			if (Final(fail))
			{
				_expectedUsed.Add(arrayName);
				writer.Line($"expected = {arrayName};");

				SharpenAll(writer, texts, displays);

				// The walk stops at the end of the text only where every character it held agreed with
				// one of the texts: input that ran out, which a look records nothing of.
				if (_settings.Starves)
					writer.Line("if (p >= text.Length) failure.Starved = true;");

				// Inside the trivia, recorded only where the input ran out (§7.5), as EmitTerminalFailure
				// takes it: the sentinel where the texts stopped agreeing on input that was there.
				if (_seamRule && !_lowering && Sentinel is not null)
					writer.Line($"if (!{Recorded("p")}) expected = {Sentinel};");

				writer.Line($"goto {Label(writer, fail)};");
			}
			else
			{
				// Given way to the alternatives after the run: where any of them got is recorded,
				// and the position is left where they read from. Where a stream reads, also whether
				// they ran into the end of the text — the alternatives after the run may all be refused
				// inside a look, which records nothing, and a negative look takes that for an answer.
				if (_settings.Starves)
				{
					_expectedUsed.Add(arrayName);
					writer.Line($"expected = {arrayName};");

					using (writer.Block(""))
					{
						writer.Line($"var ranTo = {Sharpening(texts, displays)}(text, p, ref expected);");
						writer.Line("if (ranTo >= text.Length) failure.Starved = true;");

						if (!_lowering)
							FurtherSeamed(writer, "ranTo", "expected");
					}
				}
				// And in a lowered method inside a positive look, where nothing records but the walk that
				// agreed to the end of the input marks it as run out (Further).
				else if (!_lowering || _doorLooking > 0 && Marks != "false")
				{
					_expectedUsed.Add(arrayName);
					writer.Line($"expected = {arrayName};");
					FurtherSeamed(writer, $"{Sharpening(texts, displays)}(text, p, ref expected)", "expected");
				}

				Tied(writer, "p", arrayName);
				EmitTerminalFailure(writer, fail, arrayName);
			}
		}

		return state;
	}

	/// <summary>
	/// A choice whose way back lives in three locals instead of an arena entry — the
	/// checkpoint class. C, E and F of the Minimal catalog are the shapes it exists for.
	/// </summary>
	/// <remarks>
	/// <para>
	/// What an arena entry holds for a choice is where to resume, from where, and which
	/// ways back were pending before it — and for a choice no repetition sits over, each
	/// is one local: <c>way</c> is the position, <c>alt</c> the next alternative to try,
	/// <c>over</c> the site that was pending before this one opened. <c>pending</c> is
	/// the dispatcher's stack pointer: any later failure, the continuation's included,
	/// goes to <c>Fail:</c>, which records it and resumes the innermost open site — the
	/// engine's pop, without the engine.
	/// </para>
	/// <para>
	/// No repetition may stand over a site, because one set of locals holds one
	/// activation; <see cref="Deterministic"/> already refuses the choice, so a silent
	/// repetition never contains one, and <see cref="_checkpointsAllowed"/> is put down
	/// inside every construct that routes failure around <c>Fail:</c>. Re-entering the
	/// site from an outer resume runs its entry again, which re-arms all three locals.
	/// </para>
	/// </remarks>
	int CompileCheckpointChoice(
		IReadOnlyList<Node> alternatives, int next, FollowSets.Continuation following)
	{
		var id      = ++_checkpointIds;
		var entries = new int[alternatives.Count];
		var retries = new int[alternatives.Count - 1];

		for (var at = alternatives.Count - 1; at >= 0; at--)
			entries[at] = Compile(alternatives[at], next, following);

		// One state per alternative after the first: rewind, say which comes after it,
		// and go in. Reached only from the dispatcher below `Fail:`, which no state
		// names — so each is a root of its own, or the layout would drop it.
		for (var at = 1; at < alternatives.Count; at++)
		{
			var retry = Reserve(out var atRetry);

			atRetry.Line($"p = way{id};");
			atRetry.Line($"alt{id} = {at + 1};");
			atRetry.Line($"goto {Label(atRetry, entries[at])};");

			retries[at - 1] = retry;
			_roots.Add(retry);
			_namedOutside.Add(retry);
		}

		_checkpoints.Add(new CheckpointSite(id, alternatives.Count, retries));

		var state = Reserve(out var writer);

		writer.Line($"way{id} = p;");
		writer.Line($"alt{id} = 1;");
		writer.Line($"over{id} = pending;");
		writer.Line($"pending = {id};");
		writer.Line($"goto {Label(writer, entries[0])};");

		return state;
	}

	/// <summary>
	/// A choice one character decides: read it, jump to the alternative it belongs to.
	/// </summary>
	/// <summary>
	/// A choice as a chain: each alternative tried in turn, with a way back to the next.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The general form, and what every other one is measured against. It is also what a
	/// dispatched choice's groups are made of — a group is a choice of its own members and
	/// nothing else, so the same code writes it.
	/// </para>
	/// <para>
	/// <paramref name="proven"/> is what the caller has already established about the
	/// character at <c>p</c>: that there is one, and that it is in this set. Only a
	/// dispatched group can say it, and it is worth saying — an alternative whose own first
	/// set covers what is proven asks a question with a known answer, so neither the test
	/// nor the bounds check around it is written at all. That the elision is sound rests on
	/// the switch being the only way in: the ways back written below name states in this
	/// same group and carry the position the switch tested, and the one path that used to
	/// arrive untested — the end of the input — now fails at the switch before any of them
	/// exists.
	/// </para>
	/// </remarks>
	int CompileChainedChoice(
		IReadOnlyList<Node> alternatives, int next, FollowSets.Continuation following,
		FirstSets.First? proven = null, Dictionary<Node, int>? prefixHeads = null,
		Dictionary<Node, int>? bodies = null)
	{
		var last   = alternatives.Count - 1;
		var run    = LiteralGroup(alternatives, last, following.Taught.Plain);
		// The last run fails where the choice fails, which is not the arena's `Fail` inside a look or
		// a group held in locals: there it is the door that puts the position back, and a run that
		// went to `Fail` skipped it — a negative look over a choice of literals then refused
		// whatever the body did, and the code after it was never reached.
		var target = run > 0
			? CompileLiterals(alternatives, last - run + 1, last, next, _fail)
			: CompileAlternative(alternatives[last], next, following, bodies);

		if (prefixHeads is not null)
			prefixHeads[alternatives[last]] = target;

		var rest   = run > 0 ? Begins(alternatives, last - run + 1, last) : Decidable(alternatives[last]);

		var cancellation = Ambient.Current.Cancellation;

		for (var i = last - run - (run > 0 ? 0 : 1); i >= 0; i--)
		{
			cancellation.ThrowIfCancellationRequested();

			// Alternatives that are all text need neither. Nothing is written down to
			// come back to and the position is not moved until one of them has
			// matched, so where they differ is where the next is tried — which is
			// what a common prefix is worth, and it is worth it whether or not there
			// is one.
			//
			// That holds against the alternatives after the run only where none of them is
			// needed once a member has matched, since nothing comes back for them then
			// (`LaterSettled`). `"ccc" | 'a' | "cc"` before `'c'` is the run `"ccc" | 'a'` with
			// `"cc"` after it, and `ccc` is read only by coming back from `"ccc"` to `"cc"`.
			// Where one is needed, each member is compiled as an alternative of its own,
			// with its way back.
			if (LiteralGroup(alternatives, i, following.Taught.Plain) is var here and > 0 &&
				LaterSettled(alternatives, i - here + 1, i, following.Taught.Plain))
			{
				var from = i - here + 1;

				rest   = Begins(alternatives, from, i).Or(rest is null ? FirstSets.First.All : rest);
				target = CompileLiterals(alternatives, from, i, next, target);
				i      = from;

				continue;
			}

			var first = CompileAlternative(alternatives[i], next, following, bodies);
			if (prefixHeads is not null) prefixHeads[alternatives[i]] = first;
			var mine  = Decidable(alternatives[i]);
			var state = Reserve(out var writer);

			// What is already proven about the character is not asked about again. A
			// set that covers the proven one holds every character the parse can be
			// standing on, so its test cannot fire; and with both tests gone the bounds
			// check they sat inside goes too, the switch that let the parse in having
			// already made it.
			//
			// The accumulators keep the unelided sets — they say what is *known* at the
			// next alternative, which eliding a test does not change. `_dispatchers`
			// takes the elided one, because `Skipped` jumps from a test and there is
			// none to jump from.
			var asked  = proven is { } sure    && mine is { } opens && opens.Covers(sure)   ? null : mine;
			var others = proven is { } settled && rest is { } later && later.Covers(settled) ? null : rest;

			// What may begin anything — a literal of no characters after this one, or an
			// alternative whose first set is not known, joined to a run — turns nothing away,
			// and has no ranges a test could be written over.
			if (others is { Anything: true })
				others = null;

			// One character can say two things here, and each saves something
			// different. That this alternative cannot begin here saves going into it;
			// that none of the ones after it can saves the entry that would have let
			// the parse come back for them.
			//
			// Both are kept because both were measured. Keeping only the second — on
			// the reasoning that the first merely repeats the test the alternative
			// makes anyway — came out level with doing neither: what going in costs
			// is not the character test but everything around it, the frame and the
			// setup of a rule that was never going to match.
			//
			// Neither is `Predictive`, which needs every alternative told apart from
			// every other. This asks about one at a time and takes what it is given.
			// And only at a character there is: at the end of the input nothing is
			// asked and the entry is written, which is what always happened.
			if (asked is not null || others is not null)
			{
				_usesChar = true;

				using (writer.Block($"if ({Room(1)})"))
				{
					writer.Line($"c = {ReadAt("p")};");

					// Not to the next alternative's own test but past it, wherever
					// that test is one this jump has already answered. Reaching it
					// means `c` is outside this alternative's set, so a next one
					// whose set is inside this one asks a question with a known
					// answer and jumps straight on — which was two states and two
					// reads of the same character to arrive where one goes now.
					//
					// The way back written below is untouched, and not because
					// nothing is known there — something is. It is pushed only on
					// the path this test let through, so whatever resumes at it
					// resumes with `c` inside this alternative's set, and the link
					// it names asks a question it could answer. What stops the same
					// trick there is the other way in: the entry is pushed at the
					// end of the input too, where no test ran, and that path goes
					// through the link rather than past it. Skipping it would drop a
					// failure the parse reports, so `expected` would change even
					// though what is accepted would not. Left, with the trap named
					// (docs/internal/next.md).
					if (asked is { } begins)
					{
						var skipped = Skipped(begins, target);

						// A reading that records says what it passed over, as entering would have:
						// this alternative, and every one after it the jump goes past.
						if (SkipRecord(alternatives[i], target, skipped) is { } said)
						{
							writer.Line($"if (!({RangesTest(begins.Ranges, Tabulate)}))");

							using (writer.Block(""))
							{
								writer.Line(TiedCall("p", said, null));
								writer.Line($"goto {Label(writer, skipped)};");
							}
						}
						else
							writer.Line($"if (!({RangesTest(begins.Ranges, Tabulate)})) goto {Label(writer, skipped)};");
					}

					// The second is read knowing the first did not fire, where there
					// was a first: `c` is in this alternative's own set by then, so
					// what is being asked is whether that set holds anything outside
					// the later ones'. Written as it stood, the two ignored each
					// other and said things that could not be true — `if (!(c ==
					// 'h')) goto X; if (!(c == 'h' || c == 'f')) goto Y;`, where the
					// second cannot fire at all.
					//
					// Only in the quiet reading, where the reading records (SkipRecord): what the
					// alternatives after this one would have wanted is said only where the parse
					// comes back for them, which it does only once this one has failed and nothing
					// that closed over it — braces, a commit — has let it go. Recorded at the jump
					// instead, it would name them also where nothing comes back.
					if (others is { } after)
					{
						var quiet = SkipRecords ? " && failure.Quiet" : "";

						if (asked is not { } known)
							writer.Line($"if (!({RangesTest(after.Ranges, Tabulate)}){quiet}) goto {Label(writer, first)};");
						else if (!known.Overlaps(after))
							writer.Line(quiet.Length > 0 ? $"if (failure.Quiet) goto {Label(writer, first)};" : $"goto {Label(writer, first)};");     // always fires
						else if (!after.Covers(known))               // never fires: not written
							writer.Line($"if (!({RangesTest(after.Ranges, Tabulate)}){quiet}) goto {Label(writer, first)};");
					}
				}
			}

			writer.Line(
				$"entries.Add(new ParserEntry(ParserEntry.Choice, {Resuming(writer, target)}, p, call, atomic, " +
				$"repeat, lookahead, 0{KeptPower}));");
			writer.Line($"Step_DotGram(\"push choice\", {Mark(Lands, target)}, p, entries.Count{Traced});");
			writer.Line($"goto {Label(writer, first)};");

			if (asked is not null)
			{
				_dispatchers[state] = (asked, target);
				_dispatcherSaid[state] = alternatives[i];
			}

			target = state;
			rest   = mine is null || rest is null ? null : mine.Or(rest);
		}

		return target;
	}

	/// <summary>
	/// One alternative of a chain, compiled once however many chains it is a member of.
	/// </summary>
	/// <remarks>
	/// The groups of a dispatched choice overlap: an alternative that can begin with two
	/// characters the switch tells apart is a member of both groups, and each group is a chain
	/// of its own. What the chain writes around an alternative depends on the group — the tests
	/// that skip it, the way back to the next member — but the alternative itself does not: it
	/// is the same node, continuing at the same state, against the same follow. Compiled again
	/// for every group it was a copy, and a copy of everything inside it, so a choice nested in
	/// a choice nested in a choice, each dispatched over overlapping groups, multiplied its
	/// alternatives level by level — a grammar of a few lines wrote a method of ten thousand.
	/// Shared, the chains jump into one body, and what a choice costs is its alternatives once
	/// and a link per membership.
	/// </remarks>
	int CompileAlternative(Node alternative, int next, FollowSets.Continuation following, Dictionary<Node, int>? bodies)
	{
		if (bodies is null)
			return Compile(alternative, next, following);

		if (!bodies.TryGetValue(alternative, out var state))
			bodies[alternative] = state = Compile(alternative, next, following);

		return state;
	}

	/// <summary>
	/// A choice entered through a switch on its first character.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The chain <see cref="CompileChainedChoice"/> writes asks the alternatives one group
	/// at a time — <see cref="Skipped"/> makes a failed character test jump past everything
	/// that begins the same way — so a list of sixty keywords costs twenty-six tests to
	/// refuse. This asks once. The switch is over a partition
	/// (<see cref="Dispatchable"/>), so the group it lands in holds every alternative that
	/// could match here and the ones it skips could not have.
	/// </para>
	/// <para>
	/// It is also what makes the groups themselves cheaper. The switch proves both halves
	/// of what each alternative in a group was testing — that there is a character, and
	/// that it is this one's — so neither the bounds check nor the first-character test is
	/// written inside the group at all. A group of eight keywords loses eight of each.
	/// </para>
	/// <para>
	/// What is expected here is every alternative, spelled out. The chain would have named
	/// only the ones it actually entered, which is a subset that depends on where the
	/// skipping stopped; naming all of them is both the simpler rule and the more useful
	/// message — a reader who wrote <c>SELCT</c> wants the list of words, not the set of
	/// letters one may start with.
	/// </para>
	/// </remarks>
	int CompileDispatchedChoice(
		IReadOnlyList<Node>                                     alternatives,
		IReadOnlyList<(FirstSets.First Set,List<Node> Members)> groups,
		int                                                     next,
		FollowSets.Continuation                                 following,
		Dictionary<Node,int>?                                   prefixHeads = null)
	{
		var heads  = new int[groups.Count];
		var bodies = new Dictionary<Node, int>(NodeIdentity.Instance);

		for (var i = 0; i < groups.Count; i++)
			heads[i] = CompileChainedChoice(groups[i].Members, next, following, groups[i].Set, prefixHeads, bodies);

		var state     = Reserve(out var writer);
		var arrayName = DeclareExpected([.. alternatives.SelectMany(Displays).Distinct()]);

		_usesChar = true;

		writer.Line($"if ({Short(1)})");

		using (writer.Block(""))
			EmitTerminalFailure(writer, _fail, arrayName);

		writer.Line($"c = {ReadAt("p")};");

		using (writer.Block("switch (c)"))
		{
			for (var i = 0; i < groups.Count; i++)
			{
				var labels = "";

				foreach (var range in groups[i].Set.Ranges)
					for (var c = range.From; ; c++)
					{
						labels += $"case {CSharpEmitter.Char(c)}: ";

						if (c == range.To)
							break;
					}

				writer.Line($"{labels}goto {Label(writer, heads[i])};");
			}
		}

		// No `default:` — falling out of the switch is the default, and it is here.
		EmitTerminalFailure(writer, _fail, arrayName);

		return state;
	}

	int CompilePredictedChoice(
		IReadOnlyList<Node> alternatives, string[] tests, int next, FollowSets.Continuation following)
	{
		var targets      = new int[alternatives.Count];
		var advanced     = new bool[alternatives.Count];
		var cancellation = Ambient.Current.Cancellation;

		for (var i = 0; i < alternatives.Count; i++)
		{
			cancellation.ThrowIfCancellationRequested();

			if (CompileTested(alternatives[i], tests[i], next, following) is { } entered)
				(targets[i], advanced[i]) = (entered, true);
			else
				targets[i] = Compile(alternatives[i], next, following);
		}

		var state = Reserve(out var writer);

		_usesChar = true;

		// Predicted by disjoint first sets (Predictive), which already proved every
		// alternative's first set is known and finite — none is Anything, Nothing or
		// nullable, or Predictive would have refused to predict at all — so the union of
		// their ranges is exactly what this position accepts, on either failure path
		// below.
		var arrayName = DeclareExpected(PredictedDisplays(alternatives));

		writer.Line($"if ({Short(1)})");

		using (writer.Block(""))
			EmitTerminalFailure(writer, _fail, arrayName);

		writer.Line($"c = {ReadAt("p")};");

		for (var i = 0; i < targets.Length; i++)
			writer.Line(advanced[i]
				? $"if ({tests[i]}) {{ p++; goto {Label(writer, targets[i])}; }}"
				: $"if ({tests[i]}) goto {Label(writer, targets[i])};");

		EmitTerminalFailure(writer, _fail, arrayName);

		return state;
	}

	/// <summary>
	/// Where an alternative continues once a leading terminal the dispatch has already tested
	/// is stepped over — or <c>null</c> where it does not begin with exactly that terminal.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A predicted dispatch reads <c>text[p]</c>, proves it in range, and tests it against
	/// each alternative's first set. An alternative that is a terminal, or begins with one,
	/// then asked all three questions over again — its own bounds check, its own load, its
	/// own comparison — about a character nothing had moved past. The loops a grammar spends
	/// its time in are exactly this shape: <c>(Unreserved | SubDelim | PctEncoded | ':')*</c>
	/// paid for it once per character of every host and every path segment.
	/// </para>
	/// <para>
	/// So the dispatch advances and jumps past that terminal itself, and what comes back here
	/// is where to land. Nothing is shared and nothing is rewritten — the untested form is
	/// simply never compiled, and this is the only edge that would have reached it. A
	/// predicted choice writes no way back and no arena entry names the state, so there is no
	/// second way in for a resume to arrive by.
	/// </para>
	/// <para>
	/// The <c>p++</c> goes in the dispatch's own branch rather than into a state of its own,
	/// which is not a matter of taste. A state is a block the resume switch can jump to, so
	/// it survives every optimizer as a block, and a two-line one between a test and its
	/// continuation is a block the profile-guided layout can put anywhere. Measured with one:
	/// four inputs faster and the fifth 9% slower, and the fifth turned into a 6% gain the
	/// moment dynamic PGO was switched off — an unmistakeable signature of layout rather than
	/// of work (docs/internal/next.md).
	/// </para>
	/// <para>
	/// The two tests are compared as text on purpose. Identical text is the whole of what has
	/// to hold — the same expression over the same <c>c</c> — and where the first-set builder
	/// and the terminal's own builder word the same set differently, this declines and the
	/// ordinary form is compiled. Wrong is not among the answers; missed is. The one wording
	/// difference bridged here is the outer bracket: <see cref="CSharpEmitter.Test"/> wraps
	/// what it builds and <c>RangesTest</c> does not, and a negated element's <c>!(…)</c>
	/// cannot collide with the bracketed form whatever it contains.
	/// </para>
	/// </remarks>
	int? CompileTested(Node node, string test, int next, FollowSets.Continuation following)
	{
		// Asked before anything is written: a sequence's tail would otherwise be compiled
		// only to be abandoned when its head turned out not to qualify, and an abandoned
		// state is still a state in the method.
		//
		// "true" and "false" cannot arrive here — Predictive refuses a first set that is
		// Anything or Nothing — but neither would be a terminal anybody had tested.
		if (test is "true" or "false" || !BeginsWith(node, test))
			return null;

		return Entered(node, next, following);

		int Entered(Node at, int to, FollowSets.Continuation after)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Entered(at, to, after));

			return at switch
			{
				// The terminal itself contributes no state: the dispatch steps over it.
				Node.Element => to,

				// The same step <see cref="Compile"/> takes for a call it inlines, so the
				// body is entered exactly where the ordinary form would have entered it.
				Node.Call(var rule, _) => Entered(_graph.Bodies[rule], to, after),

				Node.Sequence(var nodes) => Threaded(nodes, to, after),

				// BeginsWith admits these three and nothing else.
				_ => throw new InvalidOperationException($"{at.GetType().Name} does not begin with a terminal."),
			};
		}

		int Threaded(IReadOnlyList<Node> nodes, int to, FollowSets.Continuation after)
		{
			var target = to;
			var rest   = after;

			for (var i = nodes.Count - 1; i >= 1; i--)
			{
				target = Compile(nodes[i], target, rest);
				rest   = FollowSets.Precedes(nodes[i], rest, _graph, _seam);
			}

			return Entered(nodes[0], target, rest);
		}
	}

	/// <summary>
	/// Whether the node begins with exactly the terminal a dispatch has already tested.
	/// </summary>
	/// <remarks>
	/// Looks through an inlined call, because that is what compiling one does — the rule
	/// <c>Unreserved = [Digit | 'a'..'z' | 'A'..'Z' | '-' | '.' | '_' | '~']</c> is a
	/// character class wearing a name, and an alternative that is a call to it begins with
	/// its element as surely as if the class had been written in place.
	/// <para>
	/// It decides on its own how such a call is read, by <see cref="CanInline"/> and not by <see cref="CallScanned"/>:
	/// a call the compile would scan is read in place here. Where the call is not one scan for the modes alone
	/// (<see cref="ScannedHere"/>), <see cref="Silent"/> asks of the body read in place too, and the two agree. Where it
	/// is, and the body is an element (a rule whose scan says all of its refusal), the reading in place is as silent
	/// as the scan. Left open: a body begun by the element and not silent in place, under a mode that scans (the
	/// trivia, a look), would be taken for silent by <see cref="Silent"/> and written with entries here; no grammar
	/// of the repository's or its tests' is known to reach it.
	/// </para>
	/// </remarks>
	bool BeginsWith(Node node, string test)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => BeginsWith(node, test));

		return node switch
		{
			Node.Element element       => CSharpEmitter.Test(element) == $"({test})",
			Node.Call    (var rule, _) => CanInline(rule) && _graph.Bodies.TryGetValue(rule, out var body) && BeginsWith(body, test),
			Node.Sequence(var nodes)   => nodes.Count > 0 && BeginsWith(nodes[0], test),
			_                          => false,
		};
	}

	/// <summary>What a predicted choice's first sets accept, said as one element set would be.</summary>
	/// <remarks>
	/// In the order the alternatives give them, each said once: alternatives that begin alike would
	/// otherwise say the same range twice in one set — `['(' | 'a'..'z' | '(' | 'a'..'z']` where the
	/// engine says it once.
	/// </remarks>
	IReadOnlyList<string> PredictedDisplays(IReadOnlyList<Node> alternatives)
	{
		var predicting = _predicting;

		_predicting = true;

		try
		{
			var said = Predicted(alternatives);

			TellNonReaderPredicted(alternatives, said, predicting);

			return said;
		}
		finally
		{
			_predicting = predicting;
		}
	}

	IReadOnlyList<string> Predicted(IReadOnlyList<Node> alternatives)
	{
		// Over characters each alternative is said by what begins it, as a refusal of it alone
		// would say it: a word whole, a rule that reads one lexeme by its name, a class as
		// written — never by the characters the alternatives begin with, which is how the choice
		// is read and not what it wanted (`['h' | 'f']` where `"https"`, `"http"` or `"ftp"` was).
		// The seam is passed over: spaces may come first, and what was wanted is what follows them.
		if (!OverKinds)
			return [.. alternatives.SelectMany(Displays).Distinct()];

		var ranges = new List<CharRange>();

		foreach (var alternative in alternatives)
			foreach (var range in FirstSets.Of(alternative, _graph).Ranges)
				if (!ranges.Exists(one => one.From <= range.From && range.To <= one.To))
					ranges.Add(range);

		return Displays(new Node.Element(false, ranges, [], []));
	}

	/// <summary>
	/// A repetition of a single-character body, compiled as a run: one scan, one entry.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The general form pays a list append and two struct rewrites per character, because it
	/// must be able to resume the body at each iteration. Here the body cannot be resumed —
	/// it either matched that one character or it did not — so the only thing a later failure
	/// can ask for is a shorter run. The states a shorter run can take are the interval from
	/// the minimum to the end reached, and an interval is two integers rather than a stack of
	/// them.
	/// </para>
	/// <para>
	/// So the scan is a plain loop over the span, and what it leaves behind is one
	/// <c>Run</c> entry holding the floor and the end. Failing back into it hands one
	/// character back and re-enters the continuation, which is exactly what unwinding the
	/// per-iteration choices did, at one entry instead of one per character. The entry is
	/// only written at all when the run is longer than the minimum: a run with nothing to
	/// give back leaves no trace.
	/// </para>
	/// </remarks>
	int CompileRun(Node.Repeat repeatNode, string test, int next, FollowSets.Continuation following)
	{
		var (_, min, max) = repeatNode;

		if (max == 0)
			return next;

		var state = Reserve(out var writer);

		_usesRuns  = true;
		_scansRuns = true;

		writer.Line("var runStart = p;");

		// A run that stops only at a few characters is a search for them, with the answer the
		// loop would give: `(?!Separator & any)+` before a one-character separator is a FIX
		// field's value.
		if (!_settings.Starves && max is null && StopCharacters(repeatNode.Body) is { } stops)
		{
			EmitSearch(writer, "stop", "p", stops);
			writer.Line($"p = stop < 0 ? {EndOfInput} : stop;");

			FinishScan(writer, repeatNode, next,
				min > 0 && GuardedCharacterTest(repeatNode.Body) != null ? CompileRepeat(repeatNode, next, following) : null);

			return state;
		}

		using (writer.Block("while (true)"))
		{
			if (max is { } limit)
				writer.Line($"if (p - runStart >= {limit}) break;");

			if (_settings.Starves)
			{
				writer.Line($"if ({Short(1)}) break;");
			}
			else
				writer.Line($"if ({Short(1)}) break;");

			if (test != "true")
			{
				_usesChar = true;
				writer.Line($"c = {ReadAt("p")};");
				writer.Line($"if (!({test})) break;");
			}

			writer.Line("p++;");

			CountScanned(writer, Scanned);
		}

		var retry = min > 0 && GuardedCharacterTest(repeatNode.Body) != null ? CompileRepeat(repeatNode, next, following) : (int?)null;

		FinishScan(writer, repeatNode, next, retry);

		return state;
	}

	/// <summary>
	/// The characters a run of this body stops at, where it stops at nothing else and they are
	/// few: <c>[^ ',' | ';']</c>, or <c>?!Stop &amp; any</c> with a stop of one to five
	/// characters. Null otherwise.
	/// </summary>
	char[]? StopCharacters(Node body)
	{
		var stop = body switch
		{
			Node.Element { IsNegated: true } negated => negated,
			Node.Sequence({ Count: 2 } parts) when parts[0] is Node.Lookahead(false, var guard) &&
				RunTest(parts[1]) == "true" => DelimiterBody(guard),
			_ => null,
		};

		IReadOnlyList<CharRange> ranges;

		switch (stop)
		{
			// An ignore-case literal stops at every character its matcher folds together,
			// not just the written one. Leave those literals to the per-turn matcher.
			case Node.Literal(var text) { IgnoreCase: false } when text.Length == 1:
				return [text[0]];

			// The body's own negated class, or a class the lookahead refuses: never a negated
			// one there, which would stop at nearly everything.
			case Node.Element { Categories.Count: 0, References.Count: 0 } element
				when element.IsNegated == ReferenceEquals(stop, body):
				ranges = element.Ranges;
				break;

			default:
				return null;
		}

		var made = new List<char>();

		foreach (var range in ranges)
			for (int c = range.From; c <= range.To; c++)
			{
				if (made.Count == 5)
					return null;

				made.Add((char)c);
			}

		return made.Count == 0 ? null : [.. made];
	}

	void FinishScan(Writer writer, Node.Repeat repeatNode, int next, int? retry = null, bool settled = false)
	{
		var min   = repeatNode.Min;
		var floor = min == 0 ? "runStart" : $"runStart + {min}";

		if (min > 0)
		{
			var arrayName = DeclareExpected(Displays(repeatNode.Body));

			writer.Line($"if (p < {floor})");

			using (writer.Block(""))
			{
				if (retry is { } fallback)
				{
					writer.Line("p = runStart;");
					writer.Line($"goto {Label(writer, fallback)};");
				}
				else
				{
					EmitTerminalFailure(writer, Fail, arrayName);
				}
			}
		}

		// Not inside a look kept in locals: nothing pops what it pushed when the look is over, and a
		// failure after the look gave characters back into a reading the look had already decided —
		// `?!((?!';' & any)* & ';') & 'x'` accepted "xx" over a buffer. A look is kept in locals
		// only where its body is silent, whose runs nothing asks back.
		if (!settled && _doorLooking == 0)
		{
			writer.Line($"if (p > {floor})");
			writer.Then(
				$"entries.Add(new ParserEntry(ParserEntry.Run, {Resuming(writer, next)}, {floor}, " +
				$"call, atomic, repeat, lookahead, p{KeptPower}));");
		}

		writer.Line($"Step_DotGram(\"run\", {Mark(Lands, next)}, p, entries.Count{Traced});");
		writer.Line($"goto {Label(writer, next)};");
	}

	/// <summary>
	/// A repetition that is a loop and nothing else: no entry, no count, no way back.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Everything the arena was doing for a repetition is gone here, and each piece for its
	/// own reason. The resume points are gone because <see cref="Possessive"/> proved nothing
	/// would come back for them. The entry that held the count is gone because the required
	/// turns are written out one after another instead of counted. And the way out is a plain
	/// jump because <see cref="Silent"/> proved the body leaves nothing behind that failing
	/// past the dispatcher would strand.
	/// </para>
	/// <para>
	/// What is left is the loop the grammar meant: match, go round, and leave by the door
	/// when the input stops matching. A required turn keeps the ordinary failure, because
	/// failing one of those is the repetition failing rather than ending.
	/// </para>
	/// </remarks>
	/// <summary>
	/// The way out of a turn that failed after consuming: put the position back to where the
	/// turn began, then leave.
	/// </summary>
	/// <remarks>
	/// A body of one character cannot fail after consuming, which is why the run form needs
	/// none of this. A body of several parts can — <c>'%' &amp; Hex &amp; Hex</c> eats the
	/// per cent and then finds no digit — and the general machinery puts the position back
	/// out of the entry it wrote. Written out as a loop there is no entry, so where the turn
	/// began is kept in a local of its own and the way out reads it. The repetition ends
	/// where its last whole turn ended, not where a broken one stopped.
	/// </remarks>
	/// <summary>
	/// Whether every failure of this node happens before it has moved the position — so
	/// the door that puts the position back would put back what never changed.
	/// </summary>
	/// <remarks>
	/// One character is the shape: the test refuses before <c>p++</c>. A literal longer
	/// than one is not, and not only for the obvious reason — its failure branch moves
	/// <c>p</c> to the character that did not fit, for the diagnostic.
	/// </remarks>
	static bool FailsWhereItBegan(Node node)
	{
		return node switch
		{
			Node.Empty or Node.Behind => true,
			Node.Glue                 => true,
			Node.Reading              => true,
			Node.Element              => true,
			Node.Literal(var text)    => text.Length == 1,
			Node.Atomic (var kept)    => FailsWhereItBegan(kept),
			Node.Marked (var kept, _) => FailsWhereItBegan(kept),
			_                         => false,
		};
	}

	/// <param name="recording">
	/// The construct whose failure leaves by this door, where what refused there is a failure of
	/// the parse to record: a turn of a possessive repetition or an alternative of a group that
	/// commits, which read past where it began and stopped. Null for a look around, which does
	/// not say how far it looked.
	/// </param>
	/// <param name="before">What is written before the position is put back.</param>
	/// <param name="marks">
	/// Whether a way back inside a positive look kept in locals marks the input as run out where the
	/// refusal it takes back stood at the end (§7.5): the look reads the mark where it is refused. Not
	/// the look's own ways out, nor a negative look's, whose body refusing is its holding.
	/// </param>
	int GiveBack(int next, int depth, out string start, IReadOnlyList<string>? resetLocals = null, Node? recording = null, IReadOnlyList<string>? before = null, bool marks = true)
	{
		start = "turn" + depth;

		var state = Reserve(out var writer);

		if (recording is not null && _doorLooking == 0 && !InSeam(recording))
			RecordGivenBack(writer, start);
		// In the seam, only where the input ran out (§7.5). A lowered method counts no readings of
		// the trivia: it reads for the grammar, so a rule the grammar calls too records there as any.
		else if (recording is not null && _doorLooking == 0)
			RecordFurther(writer, $"p > {start} && {(_lowering ? _sharedSeam ? "true" : RanOut("p") : Recorded("p"))}", "p", "expected");

		if (before is not null)
			foreach (var line in before)
				writer.Line(line);

		if (marks && _doorLooking > 0 && Marks is var marked && marked != "false")
			writer.Line(MarkedPast("p", marked));
		else if (marks && _doorLooking == 0 && !_lowering && recording is null && PositiveLooks)
			writer.Line(MarkedPast("p", ArenaMarks));

		writer.Line($"p = {start};");

		// A capture the given-back turn opened is a record backtracking would have
		// unwound; kept in locals, the door it leaves by has to unset it (the sentinel
		// is what tells an optional capture that never happened from one that did).
		if (resetLocals is not null)
			foreach (var local in resetLocals)
				writer.Line($"{local} = -1;");

		writer.Line($"goto {Label(writer, next)};");

		_turns.Add((depth, state));

		return state;
	}

	/// <summary>
	/// What refused inside a turn or an alternative given back at its door, recorded where it is
	/// further than anything before: the door puts the position back, and the parse goes on from
	/// where the turn began and may refuse there, short of where reading got.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>Number = Digit+ &amp; ('.' &amp; ['0'..'9']+)?</c> on <c>1.x</c> got to the <c>x</c>
	/// wanting a digit, gave the point back and refused the point itself, wanting the end of the
	/// input; the refusal said the second. Where the engine kept the turn in the arena, its failure
	/// went through <c>Fail:</c> and was recorded there; a turn kept in locals leaves by this door
	/// and never reached it.
	/// </para>
	/// <para>
	/// A turn that refused where it began refused at the place the parse goes on from, where what it
	/// wanted ties with whatever refuses there next: an optional that could not begin is named beside
	/// what follows it, as the reader names it (<c>C? &amp; E? &amp; 'd'</c> on <c>cx!</c> is
	/// <c>Expected E or 'd'</c>, not <c>Expected 'd'</c>) — but not inside a lexeme, which is not asked
	/// what it would have taken next where it matched. Never in a look around, a quiet reading or the
	/// seam, which record nothing either way.
	/// </para>
	/// </remarks>
	void RecordGivenBack(Writer writer, string start)
	{
		// Inside a look kept in locals nothing is recorded: a look does not say how far it looked, nor what its
		// body wanted (LookSaid). Its own door says its refusal.
		if (_doorLooking > 0 && !_lowering)
			return;

		RecordFurther(writer, $"p > {start}", "p", "expected");

		// Not inside a lexeme: one that read and matched is not asked what it would have taken next where it
		// ended (docs/syntax.md §7.5), `Digit+` its next digit.
		if (_seamRule && Sentinel is not null || _namingDoors.Count > 0)
			return;

		if (_withinLexeme && !_lowering)
		{
			// But where a publication reads the lexeme from the top, its states run on the arena's first entry too, and
			// there nothing called it: it is said by what its body wanted, a turn refused where it began beside what
			// follows, as a method lowered from it says it (`("ab"* | "aa") & 'c'` on `b`: `"ab", 'c' or "aa"`). Where a
			// rule calls it, it is still not asked.
			if (_lexemeFromTheTop)
				writer.Line(TiedCall("p", "expected", $"p == {start} && expected != null && call == 0"));

			return;
		}

		if (!_lowering)
		{
			writer.Line(TiedCall("p", "expected", $"p == {start} && expected != null"));

			return;
		}

		// A lowered method has no helper of the engine's, no list of ties and no look but those kept in locals, which
		// the caller has answered for: what was wanted here is joined to what was wanted here before, and its own
		// Fail: joins to it rather than writing over it (RecordFlatFailure).
		_recordsBeforeFail = true;
		_joins           ??= Tag.Named("RecognizeBeside");

		writer.Line(
			$"if ({(Quiets ? "!failure.Quiet && " : "")}p == {start} && expected != null && p >= failure.Position) " +
			$"failure.Expected = {_joins}(ref failure, p, expected);");

		if (Tracing is not null)
		{
			writer.Line($"if (p == {start} && expected != null)");
			writer.Then("failure.Trace?.Refused(p, expected);");
		}
	}

	/// <summary>The helper a lowered method joins what was wanted at one place with (<see cref="RecordGivenBack"/>), or null where none does.</summary>
	string? _joins;

	/// <summary>What <see cref="_joins"/> names: what was wanted at <c>at</c>, joined to what was wanted there before.</summary>
	string JoinsHelperText()
	{
		var helper = new Writer(0);

		helper.Line($"static string[] {_joins}(ref {CSharpEmitter.FailureType} failure, int at, string[] expected)");

		using (helper.Block(""))
		{
			helper.Line("var before = failure.Expected;");
			helper.Line();
			helper.Line("if (at > failure.Position || before == null)");

			using (helper.Block(""))
			{
				// No set tied at a place behind this one is said with it, should the method carry any.
				if (Ties)
					helper.Line("if (at > failure.Position) failure.ExpectedMore?.Clear();");

				helper.Line("failure.Position = at;");
				helper.Line();
				helper.Line("return expected;");
			}

			helper.Line();
			helper.Line("if (global::System.Object.ReferenceEquals(before, expected))");
			helper.Then("return before;");
			helper.Line();
			helper.Line("var joined = new string[before.Length + expected.Length];");
			helper.Line();
			helper.Line("before.CopyTo(joined, 0);");
			helper.Line("expected.CopyTo(joined, before.Length);");
			helper.Line();
			helper.Line("return joined;");
		}

		return helper.ToString();
	}

	/// <summary>
	/// A refusal at <paramref name="at"/> recorded where <paramref name="asked"/> holds and it is
	/// further than anything before, as the engine's <c>Fail:</c> records one; and, in the engine,
	/// counted as far as the element of every recovering repetition got, as <c>Fail:</c> counts it.
	/// </summary>
	void RecordFurther(Writer writer, string asked, string at, string said)
	{
		// A lowered method has no look around but those kept in locals, which the caller has
		// answered for, and no recovering repetition to count for.
		var looking   = _lowering ? "" : " && lookahead < 0";
		var recording = (Quiets && !KeepsDoors ? "!failure.Quiet && " : "") + $"{at} > failure.Position";
		var counting  = !_lowering && _recoveries.Count > 0;

		using (writer.Block(counting ? $"if ({asked}{looking})" : $"if ({asked}{looking} && {recording})"))
		{
			using (counting ? writer.Block($"if ({recording})") : null)
			{
				writer.Line($"failure.Position = {at};");

				// A lowered method carries no list of ties where nothing in it can tie.
				var records = new List<string> { $"failure.Expected = {said};" };

				if (!_lowering || Ties)
					records.Add("failure.ExpectedMore?.Clear();");

				if (Tracing is not null)
					records.Add($"failure.Trace?.Refused({at}, {said});");

				// The quiet reading writes down how far it got and no more (KeepsDoors).
				if (!KeepsDoors)
				{
					foreach (var record in records)
						writer.Line(record);
				}
				else if (records.Count == 1)
				{
					writer.Line("if (!failure.Quiet)");
					writer.Then(records[0]);
				}
				else
				{
					using (writer.Block("if (!failure.Quiet)"))
						foreach (var record in records)
							writer.Line(record);
				}
			}

			// How far a recovering element got is counted in every reading, the quiet one included:
			// it is where the element's own refusal is said to stand (parserFailurePosition).
			if (counting)
			{
				writer.Line($"if ({at} > reach)");
				writer.Then($"reach = {at};");
				writer.Line($"{ReachesMarker}{at}*/");
			}
		}

		// Inside a positive look the arena keeps nothing is recorded, and a refusal at the end of the
		// input marks it as run out (MarkedPast), as at Fail:.
		if (!_lowering && PositiveLooks)
			writer.Line(MarkedPast(at, ArenaMarks));

		if (_lowering)
			_recordsBeforeFail = true;
	}

	/// <summary>
	/// Where a scanner that matched had read further and refused, that refusal recorded, as the
	/// rule's own refusal is: the scanner gave input back to itself and matched short of it, and
	/// what refuses next, from where it matched, may be short of it too.
	/// </summary>
	/// <remarks>
	/// The same conditions as <see cref="RecordGivenBack"/>, of which this is the case kept inside
	/// a method: one comparison where the scan matched as far as it read, which is nearly always.
	/// </remarks>
	void RecordReached(Writer writer, Node call, string said)
	{
		if (_doorLooking > 0 || InSeam(call))
			return;

		_expectedUsed.Add(said);

		// How far the seam's scan got is recorded only where the input ran out there (§7.5); a rule
		// the grammar calls too, where it called it, as any rule's. A lowered method reads for the
		// grammar, and counts no readings of the trivia.
		var seamed = call is Node.Call(var called, _) && SeamReached.Contains(called)
			? Shared.Contains(called) ? _lowering ? "scanReached > p" : $"scanReached > p && (seaming == 0 || {RanOut("scanReached")})" : $"scanReached > p && {RanOut("scanReached")}"
			: "scanReached > p";

		RecordFurther(writer, seamed, "scanReached", said);
	}

	/// <summary>How many look arounds kept in locals the states being compiled are inside.</summary>
	int _doorLooking;

	/// <summary>
	/// Whether a lowered method records a failure anywhere but at <c>Fail:</c> — a door that gave a
	/// turn back, or a scanner that read further than it matched — so that <c>Fail:</c> keeps a
	/// further place it finds there.
	/// </summary>
	bool _recordsBeforeFail;

	/// <summary>
	/// What follows a turn of a repetition kept in locals: another turn, or what follows the repetition; past
	/// the seam, anything — the turn's own seam may have read where either would begin, as FollowSets says of a
	/// turn. The one continuation the body of such a loop is compiled under and proved silent under
	/// (<see cref="SilentRepeat"/>): proved under a narrower one, a repetition inside it was taken for a plain
	/// loop and then compiled with arena entries, which a lowered method has no arena for.
	/// It governs that loop only: the arena's repetitions and the reader hand their turns continuations of
	/// their own, each proved and compiled under the same one.
	/// </summary>
	FollowSets.Continuation TurnFollowing(Node.Repeat repeat, FollowSets.Continuation following)
	{
		var first = FirstSets.Of(repeat.Body, _graph);

		return following.Map(one => new FollowSets.Continuation(first.Or(one.Plain), FirstSets.First.All));
	}

	int CompileSilentRepeat(Node.Repeat repeatNode, int next, FollowSets.Continuation following)
	{
		var (body, min, max) = repeatNode;
		var inside = TurnFollowing(repeatNode, following);
		var target = next;

		// A turn's failure leaves by the loop's door, and one set of site locals holds
		// one activation — the flag `SilentRepeat`'s own body question put down.
		var checkpoints = _checkpointsAllowed;

		_checkpointsAllowed = false;

		// One local per depth rather than per repetition. Two of them are live at once only
		// where one of these is written inside another, and that nests two or three deep in
		// the grammars there are — where the count of them was sixteen, all live at once in a
		// method that already keeps the position, the frame, the arena indexes and the
		// character in locals. Registers run out long before sixteen, and what pays for that
		// is every line of the method, not the loops.
		var mine = _depth++;

		// The capture locals a given-back turn would leave set (flat-value rendering
		// only; the engine's captures unwind with the arena). A site's inner locals
		// need no reset of their own — its parent slot here is the guard they sit
		// behind at Accept.
		List<string>? resets = null;

		if (_valuesInLocals)
			foreach (var descendant in NodeWalk.Descendants(body))
				if (descendant is Node.Capture)
					(resets ??= []).Add($"flat{_flatInstance}_{_captureSlots[descendant]}Start");

		// A body whose every failure happens where its turn began needs no door at all:
		// there is nothing to put back, and the way out is a plain jump.
		var direct = resets is null && FailsWhereItBegan(body);

		if (max is null)
		{
			var loop  = Reserve(out var atLoop);
			var saved = _fail;

			// Round again, or out — and out is through the door that puts the position back.
			_fail = direct ? next : GiveBack(next, mine, out _, resets, repeatNode);

			var inner = Compile(body, loop, inside);

			_fail = saved;

			// `(?!X & any)*` goes straight to where X may begin: nothing asks a silent loop back.
			if (UntilStops(repeatNode) is { } stops)
			{
				_usesChar = true;
				EmitUntilSkip(atLoop, stops, recognized: true);
			}

			if (!direct)
				atLoop.Line($"turn{mine} = p;");
			if (mine == 0 && CanReleaseBuffered)
				atLoop.Line("text.ReleaseBefore(p);");

			atLoop.Line($"goto {Label(atLoop, inner)};");

			target = loop;
		}
		else
			for (var turn = min; turn < max; turn++)
			{
				var saved = _fail;
				var after = target;

				_fail  = direct ? after : GiveBack(after, mine, out _, resets, repeatNode);
				target = Compile(body, after, inside);
				_fail  = saved;

				var began = Reserve(out var atBegan);

				if (!direct)
					atBegan.Line($"turn{mine} = p;");

				atBegan.Line($"goto {Label(atBegan, target)};");

				target = began;
			}

		for (var turn = 0; turn < min; turn++)
			target = Compile(body, target, inside);

		_depth = mine;
		_checkpointsAllowed = checkpoints;

		return target;
	}

	/// <summary>The states of an atomic group: <see cref="Compile"/>'s Atomic case.</summary>
	int CompileAtomic(Node.Atomic node, int next, FollowSets.Continuation following)
	{
		var body = node.Body;

		// What the contents are followed by: the group's continuation, which commits
		// the first reading and so never asks the contents back for another
		// (Continuation.Committed) — the same view FollowSets hands a rule called inside
		// the braces, and Silent's own Atomic case asks of (Commits).
		//
		// Over kinds, where the contents see the continuation as it stands, the group's end is still
		// an end that keeps what reached it: told as a kept end (KeptEnd), which only the settled
		// optional's entry reads (MayStop).
		var inside = Commits(node) ? following.Committed() :
			OverKinds ? following with { KeptEnd = new FollowSets.Split(FollowSets.Continuation.Stop) } :
			following;

		// A committed choice whose tails read nothing — the fold's residue, where
		// past the shared operand the alternatives differ in which factory runs
		// and not in what the text says. Compiled as the decision it is: each
		// guard is evaluated where it stands and the first tail to pass is taken,
		// with a refused guard falling to the tail behind it. No choice entry, no
		// atomic boundary, no commit walk — nothing is written that a commit
		// would have to put out, which is the whole of what the braces meant.
		if (body is Node.Choice(var decided) { Selection: null } && decided.Count > 1 && decided.All(Weightless))
		{
			var chosen = Compile(decided[decided.Count - 1], next, inside);

			for (var at = decided.Count - 2; at >= 0; at--)
			{
				var saved = _fail;

				_fail  = chosen;
				chosen = Compile(decided[at], next, inside);
				_fail  = saved;
			}

			return chosen;
		}

		// First-match-commits held in locals: each alternative is tried through
		// the give-back door, and the first that matches is final. The same test
		// `Silent`'s own Atomic case asks, so the two agree.
		if (body is Node.Choice(var options) { Selection: null }
			? AllSilent(options, inside, sequence: false)
			: Silent(body, inside))
		{
			// No pending site may open inside: the chain's doors are where a
			// failure goes here, and a way back they jumped past would stand
			// armed for ever. The same flag `Silent`'s Atomic case put down.
			var checkpoints = _checkpointsAllowed;

			_checkpointsAllowed = false;

			if (body is not Node.Choice(var tried) || tried.Count == 1)
			{
				var kept = Compile(body is Node.Choice(var only) ? only[0] : body, next, inside);

				_checkpointsAllowed = checkpoints;

				return kept;
			}

			var mine  = _depth++;
			var doors = false;

			// Built back to front: the last alternative fails outward, and each
			// earlier one fails into the door that rewinds and tries the next —
			// unless it fails where it began, in which case the next alternative
			// is the failure target directly. A capture a failed alternative
			// opened is unset on the way through.
			var target = Compile(tried[tried.Count - 1], next, inside);

			for (var at = tried.Count - 2; at >= 0; at--)
			{
				List<string>? undone = null;

				if (_valuesInLocals)
					foreach (var descendant in NodeWalk.Descendants(tried[at]))
						if (descendant is Node.Capture)
							(undone ??= []).Add(
								$"flat{_flatInstance}_{_captureSlots[descendant]}Start");

				var saved  = _fail;
				var direct = undone is null && FailsWhereItBegan(tried[at]);

				if (!direct)
					doors = true;

				_fail  = direct ? target : GiveBack(target, mine, out _, undone, tried[at]);
				target = Compile(tried[at], next, inside);
				_fail  = saved;
			}

			var entered = Reserve(out var atEnter);

			// Declared wherever it is written, and not only where a door reads it: an
			// alternative after one that cannot fail is never tried, so its door is never
			// written, and the local this line sets went undeclared (CS0103).
			if (doors)
			{
				atEnter.Line($"turn{mine} = p;");

				_turns.Add((mine, entered));
			}

			atEnter.Line($"goto {Label(atEnter, target)};");

			_depth              = mine;
			_checkpointsAllowed = checkpoints;

			return entered;
		}

		var commit = Reserve(out var atCommit);
		var inner  = Compile(body, commit, inside);
		var state  = Reserve(out var writer);

		writer.Line("var atomicIndex = entries.Count;");
		writer.Line("entries.Add(new ParserEntry(ParserEntry.Atomic, 0, p, call, atomic, repeat, lookahead, 0));");
		writer.Line("atomic = atomicIndex;");
		writer.Line($"Step_DotGram(\"enter atomic\", {Mark(Lands, inner)}, p, entries.Count{Traced});");
		writer.Line($"goto {Label(writer, inner)};");

		atCommit.Line("global::System.Diagnostics.Debug.Assert(atomic >= 0 && atomic < entries.Count);");
		atCommit.Line("var boundary = entries[atomic];");
		atCommit.Line("global::System.Diagnostics.Debug.Assert(boundary.Kind == ParserEntry.Atomic);");

		// The arena holds two unlike things — where the parse could return to, and
		// what it recognised on the way — and committing is about the first only.
		// Taking the length off the end took both, which is why a capture written
		// inside `{ … }` did not come out of it.
		//
		// Where the group recognised nothing worth keeping, the length still comes
		// off: nothing above the boundary is named by anything below it, and a group
		// under a repetition would otherwise leave its entries behind on every turn.
		// Where it did, the ways back are put out and everything stays where it is,
		// because an entry's index is its name — a capture of a rule's value names
		// the entry the call completed into — and closing the gaps would rename them.
		if (KeepsRecords(body))
		{
			PutOutWaysBack(atCommit, "atomic", inclusive: false);
			EndsCut(atCommit, "atomic", removed: false);
		}
		else
		{
			if (Caches)
				atCommit.Line("parser.Truncate(atomic, entries);");

			atCommit.Line("entries.RemoveRange(atomic, entries.Count - atomic);");
			EndsCut(atCommit, "atomic", removed: true);
		}

		atCommit.Line("atomic = boundary.AtomicIndex;");
		atCommit.Line("repeat = boundary.RepeatIndex;");
		atCommit.Line("lookahead = boundary.LookaheadIndex;");
		atCommit.Line($"Step_DotGram(\"commit\", {Mark(Lands, next)}, p, entries.Count{Traced});");
		atCommit.Line($"goto {Label(atCommit, next)};");

		return state;

	}

	/// <summary>
	/// The records a commit looked at while it put out the ways back above its boundary, counted
	/// where a test asks for it (<see cref="CountsRules"/>, under <c>DOTGRAM_COUNTS</c>).
	/// </summary>
	string PassedOver => Tag.Named("PassedOver");

	/// <summary>Whether a commit that puts out the ways back above it was written.</summary>
	bool _putsOut;

	/// <summary>
	/// Puts out every way back above <paramref name="floor"/> — above it, or from it on where
	/// <paramref name="inclusive"/> — as an atomic group that keeps its records does when it
	/// commits, and a lookahead that hands on a value when it succeeds.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Each record is looked at once over the whole parse, not once per commit around it. A commit
	/// nested in another has already put out everything above its own boundary, and the records it
	/// left say so: a record pushed while an atomic group or a captured lookahead was open carries
	/// that group's index, and a group opened above the floor has closed by the time the floor
	/// commits — committed, or taken off the arena with everything it pushed. So from such a record
	/// the walk goes straight down to the group's boundary. Looking at every record instead cost
	/// the square of the depth on a value collected in a nest of atomic groups: a type nested ten
	/// thousand deep read in seconds.
	/// </para>
	/// <para>
	/// A boundary passed over is told how far down the commit that passed it reaches, in its value,
	/// which nothing else reads on an atomic entry: a commit further out, coming to the same
	/// boundary from a record deep inside, goes on down to there at once and does not climb the
	/// nest one boundary at a time. The way is put out before the jump is asked about, so a record
	/// is never kept alive by what its indexes say. The arena is a stack, so everything below a
	/// record was there before it and has not been replaced since: a record that still stands
	/// vouches for what lies below it down to the boundary it names, whatever was popped above it.
	/// </para>
	/// <para>
	/// Only the kinds that carry the open group in those fields are followed: a recovery's records
	/// keep a position there (<c>Recovery</c>, <c>PendingRecovery</c> and the turn of a recovering
	/// repetition, numbered after <c>StateEnd</c>), and a kind added later is not followed until it
	/// is put in the range.
	/// </para>
	/// </remarks>
	void PutOutWaysBack(Writer writer, string floor, bool inclusive)
	{
		_usesDead = true;
		_putsOut  = true;

		using (writer.Block($"for (var back = entries.Count - 1; back {(inclusive ? ">=" : ">")} {floor}; back--)"))
		{
			if (CountsRules)
			{
				writer.Line("#if DOTGRAM_COUNTS");
				writer.Line($"{PassedOver}++;");
				writer.Line("#endif");
			}

			writer.Line("var inside = entries[back];");
			writer.Line();

			using (writer.Block(
				"if (inside.Kind == ParserEntry.Choice || inside.Kind == ParserEntry.Run || " +
				"inside.Kind == ParserEntry.Lookahead" + (RemembersCallEnds ? $" || inside.Kind == {EndsStore}.Kind" : "") + ")"))
			{
				writer.Line(
					"entries[back] = new ParserEntry(ParserEntry.Dead, inside.State, inside.Position, " +
					"inside.CallIndex, inside.AtomicIndex, inside.RepeatIndex, inside.LookaheadIndex, " +
					"inside.Value);");
			}

			writer.Line();
			writer.Line("if (inside.Kind > ParserEntry.Dead && inside.Kind < ParserEntry.Run || inside.Kind > ParserEntry.StateEnd)");
			writer.Then("continue;");
			writer.Line();
			writer.Line(
				"var within = inside.AtomicIndex > inside.LookaheadIndex ? inside.AtomicIndex : inside.LookaheadIndex;");
			writer.Line();
			writer.Line($"if (within <= {floor} || within >= back)");
			writer.Then("continue;");
			writer.Line();
			writer.Line("var passed = entries[within];");
			writer.Line();

			using (writer.Block("if (passed.Kind == ParserEntry.Atomic)"))
			{
				writer.Line(
					"entries[within] = new ParserEntry(ParserEntry.Atomic, passed.State, passed.Position, " +
					$"passed.CallIndex, passed.AtomicIndex, passed.RepeatIndex, passed.LookaheadIndex, {floor});");
				writer.Line();
				writer.Line($"if (passed.Value > {floor} && passed.Value < within)");
				writer.Then("within = passed.Value;");
			}

			writer.Line();
			writer.Line("back = within;");
		}
	}

	int CompileRepeat(Node.Repeat repeatNode, int next, FollowSets.Continuation following)
	{
		var (body, min, max) = repeatNode;

		if (max == 0)
			return next;

		// One standing way out instead of one per turn. The proof is NeverGivesBack's;
		// what it buys is that a failure behind the repetition resumes one exit and pops
		// past the stale ones, where it used to resume every one of them and re-read the
		// suffix per turn — the exponential this engine was measured to have.
		// An optional is a repetition of one, and its skip is a way back like any other:
		// three of them in a row are eight readings of the same failure. The mechanism
		// already handles a bounded loop — the count-exit marks the standing exit spent —
		// so nothing excludes them.
		//
		// Asked of the view (Continuation.Taught): a turn given back is wanted only where what
		// follows failed, and a positional stop with nothing that can refuse before it does not.
		//
		// Not one that ends at a turn that stood still (EndsWhenStill): its count's entry says where the turn
		// being read began, where a settled one keeps its standing exit's place.
		var stands  = EndsWhenStill(repeatNode);
		var settled = !stands && Determinism.NeverGivesBack(repeatNode, following.Taught, _graph, _seam);

		// A settled optional whose body one character decides needs no arena at all. The
		// character says whether the body is entered; entered, it must finish, because
		// skipping instead would ask the continuation to begin on the character the test
		// let through — which is what settled rules out. What was a Repeat entry, a
		// standing exit, a count and their unwinding per optional becomes one comparison,
		// and the grammar of the notation carries several optionals per operand.
		//
		// That is another question: not whether what follows can fail, but whether it can
		// begin where a body that failed began — and asked of the characters alone. The
		// standing exit's proof may rest on a look the body leads with: a turn of `?!Q & 'a'`
		// begins only where `Q` refused, so a continuation that is `Q` cannot begin where a
		// completed turn did. Where the body *failed* it says nothing — the look failing is
		// `Q` matching, which is where the continuation begins — and `(?!Q & 'a')? & Q`
		// entered on the `a` of `ac` refused what skipping would have read. A positional
		// stop can begin anywhere, so it is asked of the halves, where the stop is anything.
		//
		// Not inside the trivia: a refusal there is recorded only where the input ran out (§7.5),
		// so a body that failed after it was entered — `{ Separator? }` over `/x`, a comment's
		// opener cut short — must give its turn back for the rule after the trivia to say what it
		// wanted, as the direct reader and the scan of the trivia do; entered with no way back
		// out, the reading would be refused with nothing recorded.
		//
		// Nor where the end of braces can stand next with nothing that refuses between (MayStop).
		// Skipping there ends the braces, which keep that reading; what follows them
		// refusing goes back past the braces. A body entered and failed instead goes back to the
		// ways inside them: in `'a' & { ('b' & 'c' & Start?)? | 'b' }` over `ab`, to the second
		// alternative the braces never reach. The halves say what may stand past the braces, not
		// whether a failure lands where the skip's would.
		// Over kinds the end of a choice's alternative keeps what reached it too (KeptEnd).
		if (settled && min == 0 && max == 1 && !InSeam(repeatNode) && Decidable(body) is { } begins &&
			!following.MayStop && !begins.Overlaps(following.Surface.Plain))
		{
			_usesChar = true;

			var entered = Compile(body, next, following);
			var state   = Reserve(out var atTest);

			using (atTest.Block($"if ({Room(1)})"))
			{
				atTest.Line($"c = {ReadAt("p")};");
				atTest.Line($"if ({RangesTest(begins.Ranges, Tabulate)}) goto {Label(atTest, entered)};");
			}

			// Left where the body cannot begin — and said, where the reading records, as the
			// body's own refusal would have said it: where what follows refuses too, the optional
			// not taken is half of the message (the reader's door says it, since 9f292dd6). Not
			// entered to say it: a settled optional entered has no way back out. Not inside the
			// seam, whose refusals neither records.
			// The engine's own states only: a lowered method has no `lookahead`, and its failure
			// may carry no list of ties.
			if (Quiets && !_lowering && !InSeam(repeatNode))
			{
				// Over characters the body is said by what begins it, as a refusal of it would say it;
				// over kinds the kinds it begins with are what the inventory names.
				var said = DeclareExpected(Displays(OverKinds ? new Node.Element(false, begins.Ranges, [], []) : body));

				_expectedUsed.Add(said);

				// The quiet reading writes down how far it got and no more (KeepsDoors).
				using (atTest.Block(KeepsDoors ? "if (lookahead < 0)" : "if (lookahead < 0 && !failure.Quiet)"))
				{
					atTest.Line("if (p > failure.Position)");

					using (atTest.Block(""))
					{
						atTest.Line("failure.Position = p;");

						using (KeepsDoors ? atTest.Block("if (!failure.Quiet)") : null)
						{
							atTest.Line($"failure.Expected = {said};");
							atTest.Line("failure.ExpectedMore?.Clear();");
						}
					}

					atTest.Line(KeepsDoors ? "else if (!failure.Quiet && p == failure.Position)" : "else if (p == failure.Position)");
					atTest.Then($"Tie_DotGram(ref failure, {said});");

					if (Tracing is not null)
						atTest.Line($"failure.Trace?.Refused(p, {said});");
				}
			}

			atTest.Line($"goto {Label(atTest, next)};");

			return state;
		}


		if (settled)
			_usesLoopExits = true;

		var exit  = Reserve(out var atExit);
		var loop  = Reserve(out var atLoop);
		var after = Reserve(out var atAfter);
		var entry = Reserve(out var atEntry);

		// What a turn is followed by: another turn, or what the repetition is followed
		// by — unless there is no other turn to be followed by (§FollowSets, the same
		// reasoning).
		var inner = Compile(
			body, after,
			max == 1
				? following
				: following.Map(one => new FollowSets.Continuation(
					FirstSets.Of(body, _graph).Or(one.Plain),
					FirstSets.Of(body, _graph).Or(one.Plain))));

		atEntry.Line("var repeatIndex = entries.Count;");
		atEntry.Line($"entries.Add(new ParserEntry(ParserEntry.Repeat, 0, p, call, atomic, repeat, lookahead, 0{(stands ? ", p" : "")}));");
		atEntry.Line("repeat = repeatIndex;");
		atEntry.Line($"Step_DotGram(\"enter repeat\", {Mark(Lands, loop)}, p, entries.Count{Traced});");
		atEntry.Line($"goto {Label(atEntry, loop)};");

		// `(?!X & any)*` goes straight to where X may begin (UntilStops). A settled loop owes
		// nothing for the turns it passed over; one that may be asked back leaves them as a run
		// resuming at its exit, as each turn's own exit would have. Not where turns are counted,
		// nor the turns of a choice (UntilScan.Through) where they may be asked back.
		if (min == 0 && UntilStops(repeatNode) is { } stops && (settled || stops.Through is null))
		{
			_usesChar = true;
			EmitUntilSkip(atLoop, stops, settled ? null : exit, recognized: true);
		}

		if (settled || min > 0 || max is not null)
		{
			atLoop.Line("global::System.Diagnostics.Debug.Assert(repeat >= 0 && repeat < entries.Count);");
			atLoop.Line("var repeating = entries[repeat];");
			atLoop.Line("global::System.Diagnostics.Debug.Assert(repeating.Kind == ParserEntry.Repeat);");
		}

		if (max is { } limit)
			atLoop.Line($"if (repeating.Value >= {limit}) goto {Label(atLoop, exit)};");

		if (settled)
		{
			// The standing exit, and the note of where it stands. The Repeat entry's
			// second field holds where the last completed turn ended, which is what makes
			// every earlier LoopExit visibly stale; it is not a state and Layout's
			// Resumable list must not think it is.
			using (atLoop.Block(min == 0 ? "" : $"if (repeating.Value >= {min})"))
			{
				atLoop.Line(
					$"entries.Add(new ParserEntry(ParserEntry.LoopExit, {Resuming(atLoop, exit)}, p, call, atomic, " +
					$"repeat, lookahead, 0{KeptPower}));");
				atLoop.Line(
					"entries[repeat] = new ParserEntry(ParserEntry.Repeat, 0, repeating.Position, " +
					"repeating.CallIndex, repeating.AtomicIndex, repeating.RepeatIndex, " +
					"repeating.LookaheadIndex, repeating.Value, p);");
				atLoop.Line($"Step_DotGram(\"stand exit\", {Mark(Lands, exit)}, p, entries.Count{Traced});");
			}
		}
		else if (min == 0)
			PushRepeatExit(atLoop, exit);
		else
		{
			atLoop.Line($"if (repeating.Value >= {min})");
			atLoop.Then(
				$"entries.Add(new ParserEntry(ParserEntry.Choice, {Resuming(atLoop, exit)}, p, call, atomic, repeat, " +
				$"lookahead, 0{KeptPower}));");
		}

		atLoop.Line($"goto {Label(atLoop, inner)};");

		// The count is only ever read to decide whether a bound has been reached. An
		// unbounded repetition with nothing to reach has no such decision to make, and
		// counting for a reader that does not exist costs a read and a write of the entry
		// on every iteration. A settled repetition goes through here whatever its bounds:
		// the standing exit's position is written by the loop head it is about to re-enter.
		if (stands)
			StandingTurn(atAfter, min.ToString(CultureInfo.InvariantCulture), exit);
		else if (min > 0 || max is not null)
		{
			_usesTurns = true;

			atAfter.Line("global::System.Diagnostics.Debug.Assert(repeat >= 0 && repeat < entries.Count);");
			atAfter.Line("var repeated = entries[repeat];");
			atAfter.Line(
				"entries[repeat] = new ParserEntry(ParserEntry.Repeat, 0, repeated.Position, " +
				"repeated.CallIndex, repeated.AtomicIndex, repeated.RepeatIndex, " +
				"repeated.LookaheadIndex, repeated.Value + 1" + (settled ? ", repeated.RuleIndex" : "") + ");");

			// The count rewritten above survives backtracking; this is what does not. A
			// resume into this turn's own machinery pops it, and popping it takes the
			// turn back out of the count before the body re-completes and counts again.
			atAfter.Line(
				"entries.Add(new ParserEntry(ParserEntry.TurnDone, 0, p, call, atomic, repeat, " +
				"lookahead, 0));");
		}

		atAfter.Line($"goto {Label(atAfter, loop)};");

		// Out through the count rather than through the standing exit, which is the one
		// path that leaves it standing and valid. Marked spent, or a failure after the
		// repetition would come back and end a run that has already ended.
		if (settled && max is not null)
		{
			atExit.Line("global::System.Diagnostics.Debug.Assert(repeat >= 0 && repeat < entries.Count);");
			atExit.Line("var closing = entries[repeat];");
			atExit.Line(
				"entries[repeat] = new ParserEntry(ParserEntry.Repeat, 0, closing.Position, " +
				"closing.CallIndex, closing.AtomicIndex, closing.RepeatIndex, " +
				"closing.LookaheadIndex, closing.Value, -1);");
		}

		LeaveRepeat(atExit, next);

		// A repetition that may take nothing, met where its body cannot begin, takes
		// nothing — and one character says so before the machinery is built, where the
		// machinery is a Repeat entry, a way out, a failed probe and their unwinding.
		// The same test a choice link makes before going into an alternative, kept for
		// the same measured reason; unlike the settled form above, entering commits to
		// nothing — every way back the general machinery keeps is still kept. The body
		// must not match empty: taking nothing and matching nothing differ by exactly
		// the records §10 tells apart, and only the first may be chosen here.
		// Nor where a turn may stand still: it is then a turn taken wherever it stands, not one that
		// begins on a character.
		var barred = stands
			? null
			: Decidable(body) is { } heads
			? RangesTest(heads.Ranges, Tabulate)
			: !FirstSets.Nullable(body, _graph)
				? EntryTest(body)
				: null;

		if (min == 0 && barred is { } could && could != "true")
		{
			_usesChar = true;

			var probed = Reserve(out var atProbe);

			using (atProbe.Block($"if ({Room(1)})"))
			{
				atProbe.Line($"c = {ReadAt("p")};");
				atProbe.Line($"if ({could}) goto {Label(atProbe, entry)};");
			}

			// Only where nothing is recorded. A reading that records goes in anyway, so that
			// what refused the turn is said: where what follows refuses too, the turn's
			// refusal is half of the message — as the reader's door does (Machine.Reader.cs,
			// EmitTurns), and not inside the seam, whose refusals neither records. Nor where the
			// turn would run code of the host before its first item: the reading that records
			// must answer what the quiet one did (RunsCodeBeforeItsFirstItem).
			// Not below where the quiet reading got (Failure.Doors), where what the turn would say
			// is wiped when the furthest refusal moves on — unless the turn looks around before
			// its first item, which may read past where it stands (LooksBeforeItsFirstItem).
			if (Quiets && !_lowering && !InSeam(repeatNode) && !RunsCodeBeforeItsFirstItem(body))
				atProbe.Line(KeepsDoors && !LooksBeforeItsFirstItem(body)
					? $"if (lookahead < 0 && !failure.Quiet && p >= failure.Doors) goto {Label(atProbe, entry)};"
					: $"if (lookahead < 0 && !failure.Quiet) goto {Label(atProbe, entry)};");

			atProbe.Line($"goto {Label(atProbe, next)};");

			return probed;
		}

		return entry;
	}

	/// <summary>
	/// The test over <c>c</c> for whether a node could begin at the character standing
	/// here — or null where that is not knowable as one test.
	/// </summary>
	/// <remarks>
	/// Wider than <see cref="Decidable"/> on purpose: that one goes through a
	/// <see cref="FirstSets.First"/>, and a Unicode category is a few hundred ranges no
	/// rendering should spell out — where the same category as an element is one
	/// classification call (<see cref="CSharpEmitter.Test"/>). So this walks the node
	/// instead, to the first thing that must consume, and lets each leaf write the test
	/// it already knows how to write. Sound in one direction only: the test may admit
	/// more than the body would (a nullable head contributes alongside what follows it),
	/// never less — a false positive builds machinery that was going to be built anyway.
	/// </remarks>
	string? EntryTest(Node node, HashSet<RuleSymbol>? seen = null)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(() => EntryTest(node, seen));

		switch (node)
		{
			case Node.Literal(var text) { IgnoreCase: false } when text.Length > 0:
				return $"c == {CSharpEmitter.Char(text[0])}";

			case Node.Element element:
			{
				var test = CSharpEmitter.Test(element, Tabulate);

				return test == "false" ? null : test;
			}

			case Node.Capture(_, var captured): return EntryTest(captured, seen);
			case Node.Construct(var built, _):  return EntryTest(built, seen);
			case Node.Atomic(var kept):         return EntryTest(kept, seen);
			case Node.Marked(var kept, _):      return EntryTest(kept, seen);

			// A repetition that recovers steps over a bad first element whatever it begins with.
			case Node.Repeat when _graph.Recoveries.ContainsKey(node):
				return "true";

			case Node.Repeat(var repeated, var least, _):
				return least > 0 ? EntryTest(repeated, seen) : null;

			case Node.Bind(_, var bound, _):
				return EntryTest(bound, seen);

			// A length may be nothing: only a fewest that is a number above none says a turn is owed.
			case Node.Counted(var counted, CountBound.Items { Count: > 0 }, _):
				return EntryTest(counted, seen);

			case Node.Call(var called, _):
			{
				seen ??= [];

				if (!seen.Add(called) || !_graph.Bodies.TryGetValue(called, out var calledBody))
					return null;

				var inner = EntryTest(calledBody, seen);

				seen.Remove(called);

				return inner;
			}

			case Node.Choice(var alternatives):
			{
				var tests = new List<string>(alternatives.Count);

				foreach (var alternative in alternatives)
				{
					if (EntryTest(alternative, seen) is not { } one)
						return null;

					if (one == "true")
						return "true";

					tests.Add(one);
				}

				return Joined(tests);
			}

			case Node.Sequence(var parts):
			{
				var tests = new List<string>();

				foreach (var part in parts)
				{
					if (part is Node.Empty or Node.Lookahead or Node.Behind or Node.Guard or Node.Glue or Node.Reading)
						continue;

					if (EntryTest(part, seen) is not { } head)
						return null;

					if (head == "true")
						return "true";

					tests.Add(head);

					// A part that must consume settles what the sequence begins with;
					// a nullable one and the next could each be what actually begins.
					if (!FirstSets.Nullable(part, _graph))
						break;
				}

				return tests.Count == 0 ? null : Joined(tests);
			}

			default:
				return null;
		}

		static string Joined(List<string> tests)
		{
			return tests.Count == 1
				? tests[0]
				: string.Join(" || ", tests.Select(static test => $"({test})"));
		}
	}

	/// <summary>
	/// Whether a turn of <paramref name="repeat"/> that ends where it began ends the repetition: one
	/// whose turn may do that only through a recognizer of the host (<see cref="FirstSets.StandsStill"/>),
	/// where a turn after it would begin where it did and read what it read, round and round. A
	/// repetition of one turn has no turn after it to stop.
	/// </summary>
	bool EndsWhenStill(Node.Repeat repeat)
	{
		return repeat.Max != 1 && FirstSets.StandsStill(repeat.Body, _graph);
	}

	/// <summary>
	/// The end of a turn of a repetition that <see cref="EndsWhenStill"/>. A turn short of the fewest
	/// is counted whatever it read, as the turns of the repetition written out one after another
	/// would be; one that ended where it began once the fewest are read is not taken: what it wrote
	/// goes, its own ways back with it, and the repetition leaves by <paramref name="exit"/> where the
	/// turn began. Its other readings are not asked for — a turn that stood still ends the
	/// repetition, whatever else it could have read. Any other is counted, and where it ended is
	/// where the next begins.
	/// </summary>
	/// <remarks>
	/// Where the turn being read began is kept in the count's entry (its <c>RuleIndex</c>), and
	/// each turn's <c>TurnDone</c> holds where that turn began, so that backtracking into a turn
	/// puts back where it began as it puts back the count (<see cref="_usesStandingTurns"/>).
	/// What goes is everything above the way out its loop head pushed, which a turn past the fewest
	/// always has, and that way out with it; not through <c>Fail:</c>, since the turn refused nothing.
	/// </remarks>
	/// <param name="least">The fewest turns, as C# read where the turn ends.</param>
	void StandingTurn(Writer atAfter, string least, int exit)
	{
		_usesTurns         = true;
		_usesStandingTurns = true;

		atAfter.Line("global::System.Diagnostics.Debug.Assert(repeat >= 0 && repeat < entries.Count);");
		atAfter.Line("var repeated = entries[repeat];");

		using (atAfter.Block(least == "0"
			? "if (p == repeated.RuleIndex)"
			: $"if (p == repeated.RuleIndex && repeated.Value >= {least})"))
		{
			using (atAfter.Block("while (true)"))
			{
				atAfter.Line("var given = entries[entries.Count - 1];");

				if (Caches)
					atAfter.Line("parser.Truncate(entries.Count - 1, entries);");

				atAfter.Line("entries.RemoveAt(entries.Count - 1);");
				atAfter.Line($"if (given.Kind == ParserEntry.Choice && given.RepeatIndex == repeat && given.State == {Mark(Lands, exit)}) break;");
			}

			EndsCut(atAfter, "entries.Count - 1", removed: true);

			atAfter.Line($"goto {Label(atAfter, exit)};");
		}

		atAfter.Line(
			"entries[repeat] = new ParserEntry(ParserEntry.Repeat, 0, repeated.Position, " +
			"repeated.CallIndex, repeated.AtomicIndex, repeated.RepeatIndex, " +
			"repeated.LookaheadIndex, repeated.Value + 1, p);");
		atAfter.Line(
			"entries.Add(new ParserEntry(ParserEntry.TurnDone, 1, p, call, atomic, repeat, " +
			"lookahead, repeated.RuleIndex));");
	}

	void LeaveRepeat(Writer writer, int next)
	{
		writer.Line("global::System.Diagnostics.Debug.Assert(repeat >= 0 && repeat < entries.Count);");
		writer.Line("var finished = entries[repeat];");
		writer.Line("global::System.Diagnostics.Debug.Assert(finished.Kind == ParserEntry.Repeat);");
		writer.Line("var previousRepeat = finished.RepeatIndex;");

		if (Caches)
		{
			using (writer.Block("if (entries.Count == repeat + 1)"))
			{
				writer.Line("parser.Truncate(repeat, entries);");
				writer.Line("entries.RemoveAt(repeat);");
			}
		}
		else
		{
			writer.Line("if (entries.Count == repeat + 1) entries.RemoveAt(repeat);");
		}

		writer.Line("repeat = previousRepeat;");
		writer.Line("lookahead = finished.LookaheadIndex;");
		writer.Line($"Step_DotGram(\"leave repeat\", {Mark(Lands, next)}, p, entries.Count{Traced});");
		writer.Line($"goto {Label(writer, next)};");
	}

	int ValueRule(RuleSymbol rule)
	{
		return _graph.Results[rule].Count > 0 || _graph.Types.ContainsKey(rule) ? _ruleIds[rule] : -1;
	}

	/// <summary>
	/// The states something still names once the chained jumps are dropped.
	/// </summary>
	/// <remarks>
	/// A jump is dropped exactly where its target is the state written next, which is what
	/// laying the states out in execution order made common — so this has to be worked out
	/// against the same order rather than against the bodies as compiled.
	/// </remarks>
	/// <summary>
	/// Every label a render writes, worked out once for the machine rather than once per
	/// part.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The four sets that go into it are all facts about the finished bodies and the
	/// finished layout — the jumps a body still holds, the states the dispatch lands on,
	/// the ones named from outside it, and the ones a part is entered at. None is a fact
	/// about which part is being written, so the answer is the same every time and was
	/// found again every time, with a regex over every body.
	/// </para>
	/// <para>
	/// Keyed by <paramref name="dispatched"/> rather than assumed constant: a machine
	/// renders its engine and the lowered recognizers beside it, and those two answer it
	/// differently. Cleared where the bodies change, which is <see cref="PlanLayout"/>.
	/// </para>
	/// </remarks>
	HashSet<int> NamedForRender(bool dispatched)
	{
		if (_namedForRender is { } held && _namedDispatched == dispatched)
			return held;

		var named = Named();

		if (dispatched)
			foreach (var state in Dispatched())
				named.Add(Numbered(state));

		// Named from outside the state bodies — a checkpoint site's retries, which only
		// the dispatcher below `Fail:` jumps to, and a flat method's entry where the
		// layout did not put it first.
		foreach (var state in _namedOutside)
			named.Add(Numbered(state));

		// A part is entered at its own label, and the jump that used to name it is a
		// departure now — so nothing inside the text names it any more, and the chain the
		// layout threaded runs across the cut where the jump was dropped for being the next
		// line. Both leave a state the dispatch jumps to with no label to jump to.
		//
		// Only where there is a dispatch to jump from. `Divided` is a fact about this
		// machine's engine, and a lowered recognizer written beside it is one method with
		// no dispatch and no parts — so the states the engine's dispatch reaches name
		// nothing here, and labelling them writes labels nobody jumps to. That is a
		// warning in a consumer's build and an error in one that treats warnings as
		// errors, and it only appears once a grammar is divided finely enough for a
		// dispatched state to fall inside a flat method's own run.
		if (dispatched && Divided)
			foreach (var one in Dispatching())
				named.Add(Numbered(one.Key));

		_namedDispatched = dispatched;

		return _namedForRender = named;
	}

	HashSet<int>? _namedForRender;
	bool          _namedDispatched;

	HashSet<int> Named()
	{
		var named        = new HashSet<int>();
		var cancellation = Ambient.Current.Cancellation;

		for (var written = 0; written < _order.Count; written++)
		{
			cancellation.ThrowIfCancellationRequested();

			var body = _bodies[_order[written]];
			var next = written + 1 < _order.Count ? Number(_order[written + 1] + First) : -1;
			var tail = Tail(body);

			foreach (Match match in Gotos.Matches(body))
			{
				var target = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);

				// The one occurrence this method drops is the trailing jump to the next
				// state, and only when it is that state.
				if (target == next && target == tail && body.LastIndexOf($"goto {Label(target)};", StringComparison.Ordinal) == match.Index)
					continue;

				named.Add(target);
			}
		}

		return named;
	}

	/// <summary>
	/// Where a jump taken because <c>c</c> is outside <paramref name="known"/> should land.
	/// </summary>
	/// <remarks>
	/// A choice is a chain, and each link begins by asking whether its own alternative can
	/// start here. Arriving because the link before it said no is arriving with that
	/// question already answered, wherever this link's set is inside the previous one's —
	/// the two literals of <c>"http" | "https"</c> both begin with <c>h</c>, so the second
	/// link asked whether <c>c</c> was <c>h</c> having been reached only when it was not.
	/// Followed to the first link that could say something new.
	/// </remarks>
	int Skipped(FirstSets.First known, int target)
	{
		var at    = target;
		var steps = 0;

		while (_dispatchers.TryGetValue(at, out var link) && known.Covers(link.Mine) && steps++ <= _dispatchers.Count)
		{
			at = link.Target;
		}

		return at;
	}

	/// <summary>Each choice link's own first set, and where it goes when that set says no.</summary>
	readonly Dictionary<int, (FirstSets.First Mine, int Target)> _dispatchers = [];

	/// <summary>Each choice link's own alternative, said where a jump passes over it (<see cref="SkipRecord"/>).</summary>
	readonly Dictionary<int, Node> _dispatcherSaid = [];

	/// <summary>
	/// What a choice link's test says an alternative was passed over for, where the reading records:
	/// the alternative and every link the jump to <paramref name="skipped"/> goes past, as each would
	/// have said it had it been entered. Null where nothing is recorded there: a machine with no quiet
	/// reading, a lowered method, a look kept in locals, and the seam, whose refusals neither records.
	/// </summary>
	/// <remarks>
	/// The test is a quiet reading's saving: it keeps the parse out of an alternative that cannot begin
	/// on the character standing there. A reading that records passes over it all the same, and what it
	/// passed over was never said — an input refused there named only the alternatives the jump landed
	/// on, where the string's reading by methods named all of them.
	/// </remarks>
	string? SkipRecord(Node alternative, int target, int skipped)
	{
		if (!SkipRecords)
			return null;

		var said = new List<string>(Displays(alternative));

		for (var at = target; at != skipped && _dispatcherSaid.TryGetValue(at, out var passed) && _dispatchers.TryGetValue(at, out var link); at = link.Target)
		{
			if (CountsRules)
				_refusalListSteps++;

			said.AddRange(Displays(passed));
		}

		var declared = DeclareExpected([.. said.Distinct()]);

		_expectedUsed.Add(declared);

		return declared;
	}

	/// <summary>
	/// Whether a choice link written here keeps, in a reading that records, what it passes over: a machine with a quiet
	/// reading, outside a lowered method, a look kept in locals and the seam (<see cref="SkipRecord"/>).
	/// </summary>
	bool SkipRecords => Quiets && !_lowering && _doorLooking == 0 && !_seamRule;

	/// <summary>Whether any state's body jumps to this one.</summary>
	/// <remarks>
	/// Asked of the first state written and of nothing else, so what
	/// <see cref="RenderStates"/> strips as it goes cannot change the answer: a trailing
	/// jump is dropped only where it names the state written next, and nothing is written
	/// before the first.
	/// </remarks>
	bool Entered(int state)
	{
		var jump = $"goto {Label(state)};";

		foreach (var body in _bodies)
			if (body is not null && body.Contains(jump))
				return true;

		return false;
	}

	/// <summary>
	/// The character <paramref name="offset"/> along from the position, said the short way
	/// at zero.
	/// </summary>
	/// <remarks>
	/// <c>text[p + 0]</c> and <c>text[p]</c> are one instruction either way; the difference
	/// is that somebody reads this file. The same goes for <see cref="Short"/> and
	/// <see cref="Room"/> beside it — a literal of one character asks whether there is one
	/// character left, and <c>p + 1 &gt; text.Length</c> is the general form of that
	/// question rather than the question.
	/// </remarks>
	string At(int offset)
	{
		return ReadAt(offset == 0 ? "p" : $"p + {offset}");
	}

	/// <summary>Whether the input is too short for <paramref name="count"/> more.</summary>
	/// <remarks>
	/// Unsigned at one, which is not a flourish. Every one of these guards is followed by a
	/// read of <c>text[p]</c>, and that read carries a bounds check of its own — an unsigned
	/// one, because that is how a bounds check is written. A signed <c>p &gt;= text.Length</c>
	/// beside it is a different comparison, so the range-check eliminator keeps both, and the
	/// disassembly of a character run showed exactly that: <c>cmp/jge</c> and then <c>cmp/jae</c>
	/// on the same two registers, once per character. Written the same way, they are one
	/// comparison and the throw path disappears with them.
	///
	/// Nothing is given up. <c>p</c> is never negative — it starts at a position and moves
	/// forward or is restored from one — and were it ever to be, the unsigned form refuses
	/// where the signed one would have read out of bounds.
	/// </remarks>
	/// <remarks>
	/// <para>
	/// More than one is asked the other way round — <c>text.Length - p</c> against the
	/// count, rather than <c>p + count</c> against the length. Two reasons, and the first is
	/// not a nicety.
	/// </para>
	/// <para>
	/// <c>p + count</c> can overflow. A span may hold <c>int.MaxValue</c> characters, so a
	/// position near the end plus a literal's length wraps negative, the check passes, and
	/// what was an ordinary refusal to match becomes an exception out of a slice. It takes a
	/// four-gigabyte input to reach and it is still a wrong answer rather than a slow one.
	/// Subtracting cannot overflow: both sides are non-negative and the difference is
	/// between them.
	/// </para>
	/// <para>
	/// Signed, and deliberately, where the single-character form above is unsigned. There
	/// the unsigned comparison is the same one the indexer's own bounds check makes, which
	/// is the whole point of writing it that way. Here it would be wrong: were <c>p</c> ever
	/// past the end, <c>text.Length - p</c> is negative, and casting that to
	/// <c>uint</c> makes it enormous — the check would report room where there is none,
	/// which is the one direction a room check may not fail in.
	/// </para>
	/// </remarks>
	/// <param name="literal">The literal the room is for, where it is one (<see cref="BufferedRoom"/>).</param>
	string Short(int count, string? literal = null, bool fold = false)
	{
		return Ran(RawShort(count, literal, fold));
	}

	/// <summary><see cref="Short"/> without saying that it ran out, for a walk (<see cref="RawPast"/>).</summary>
	string RawShort(int count, string? literal = null, bool fold = false)
	{
		return BufferedInput
			? "!" + BufferedRoom(count, literal, fold)
			: count == 1 ? "(uint)p >= (uint)text.Length" : $"text.Length - p < {count}";
	}

	/// <summary>Whether there is room for <paramref name="count"/> more.</summary>
	/// <remarks>The same the other way up — see <see cref="Short"/>.</remarks>
	string Room(int count, string? literal = null, bool fold = false)
	{
		return GoesOn(RawRoom(count, literal, fold));
	}

	/// <summary><see cref="Room"/> without saying that it ran out, for a walk (<see cref="RawPast"/>).</summary>
	string RawRoom(int count, string? literal = null, bool fold = false)
	{
		return BufferedInput
			? BufferedRoom(count, literal, fold)
			: count == 1 ? "(uint)p < (uint)text.Length" : $"text.Length - p >= {count}";
	}

	/// <summary>The literal as a span, for a comparison to be made against.</summary>
	/// <remarks>
	/// <c>AsSpan</c> written out rather than left to the implicit conversion, which arrived
	/// with .NET Core 2.1: the emitted file may land in a <c>netstandard2.0</c> compilation,
	/// where <c>string</c> does not convert to <c>ReadOnlySpan&lt;char&gt;</c> on its own and
	/// this is a compile error in somebody else's build. <c>DotGram.Compatibility</c> is
	/// there to catch exactly this, and did.
	/// </remarks>
	static string Spanned(string value)
	{
		return $"global::System.MemoryExtensions.AsSpan({Quoted(value)})";
	}

	/// <summary>The literal as C# source (<see cref="CSharpEmitter.Quoted"/>).</summary>
	static string Quoted(string value)
	{
		return CSharpEmitter.Quoted(value);
	}

	/// <summary>
	/// Move <c>p</c> to the character of a literal that did not fit, knowing one of them
	/// did not.
	/// </summary>
	/// <remarks>
	/// Written only inside a branch the comparison has already failed, so what it costs is
	/// a cost of failing. The last character needs no test of its own: if every earlier one
	/// matched and the whole did not, it is the one.
	/// </remarks>
	/// <summary>
	/// The same for a run of them: move <c>p</c> to the deepest character any of these
	/// still agreed with, knowing that none of them matched whole.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A failed literal's position is not a caret, it is a selector: <c>Fail:</c> keeps the
	/// furthest failure and reports that one's expectation, so how far a literal got is what
	/// decides whether the reader is told the one thing they almost wrote or every thing
	/// that could have stood there. A run of alternatives left unsharpened reported the
	/// start of the run — `"abcdef" | "abq"` against `abcdez` naming both, where five
	/// characters into the first is plainly the better answer.
	/// </para>
	/// <para>
	/// Written as the walk of a trie rather than as one <see cref="Sharpen"/> per text,
	/// because the alternatives share their beginnings and so should share the reading of
	/// them. On the failing branch only, like everything else here.
	/// </para>
	/// </remarks>
	void SharpenAll(Writer writer, IReadOnlyList<string> texts, IReadOnlyList<string> displays)
	{
		writer.Line($"p = {Sharpening(texts, displays)}(text, p, ref expected);");
	}

	/// <summary>
	/// The walk <see cref="SharpenAll"/> calls, written out of line and named: from <c>p</c> to
	/// the deepest character any of <paramref name="texts"/> agrees with, narrowing
	/// <c>expected</c> to the ones still agreeing there. The reader calls it too, so that the
	/// renderings refuse a run of literals at one place.
	/// </summary>
	/// <param name="places">
	/// Where the reader says refusals by the rule, each text's place, whose code the walk narrows to the places still
	/// agreeing (<see cref="SaidTables.Code"/>); an empty list where it narrows nothing and only moves the position;
	/// null where it narrows the set of old.
	/// </param>
	string Sharpening(IReadOnlyList<string> texts, IReadOnlyList<string> displays, IReadOnlyList<int>? places = null)
	{
		// One walk for one set of texts, whichever rendering asked for it first.
		var key = string.Concat(texts.Select(text => text.Length + ":" + text)) +
			(places is null ? "" : "@" + string.Join(",", places));

		if (_sharpenings.TryGetValue(key, out var written))
			return written;

		// Out of line, and that is a measurement rather than tidiness. Written into the
		// recognizer, this cold walk sat between hot states and cost the URL corpus five
		// per cent on inputs that never reach it — a method of ten thousand lines has
		// nowhere to put anything without moving something else. A call on the failing
		// branch costs nothing that is not already failing.
		var method = Tag.Named("RecognizeSharpen", _sharpens++);
		var helper = new Writer(0);

		var coded = places is { Count: > 0 };

		helper.Line(
			$"static int {method}({InputType} text, int p" +
			(places is null ? ", ref string[]? expected)" : coded ? ", ref int said)" : ")"));

		using (helper.Block(""))
		{
			var body = new Writer(0);

			Deepest([.. Enumerable.Range(0, texts.Count)], 0, body);

			helper.Write(body.ToString());
			helper.Line("return p;");
		}

		_extra.Add(helper.ToString());
		_sharpenings.Add(key, method);

		return method;

		void Deepest(IReadOnlyList<int> here, int depth, Writer writer)
		{
			var branches = here
				.Where  (one => texts[one].Length > depth)
				.GroupBy(one => texts[one][depth])
				.ToList ();

			if (branches.Count == 0)
				return;

			var first = true;

			foreach (var branch in branches)
			{
				// `p` moves as the walk descends, so every level reads the character it
				// stands on and steps one — which is also why the room test is the same
				// one at every level.
				writer.Line($"{(first ? "if" : "else if")} ({RawRoom(1)} && {At(0)} == {CSharpEmitter.Char(branch.Key)})");

				using (writer.Block(""))
				{
					writer.Line("p += 1;");

					// And which of them are still agreeing, which is the other half of what
					// a reader is told. Written only where the walk has actually narrowed
					// the set: naming the same texts again would be one more assignment for
					// nothing.
					if (branch.Count() < here.Count && coded)
						writer.Line($"said = {SaidPlaces.Code([.. branch.Select(one => places![one])]).ToString(CultureInfo.InvariantCulture)};");
					else if (branch.Count() < here.Count && places is null)
					{
						var narrowed = DeclareExpected([.. branch.Select(one => displays[one])]);

						_expectedUsed.Add(narrowed);
						writer.Line($"expected = {narrowed};");
					}

					Deepest([.. branch], depth + 1, writer);
				}

				first = false;
			}
		}
	}

	/// <summary>Whether every character is ASCII, which is where ordinal folding agrees
	/// with <see cref="CaseFold"/>.</summary>
	int _foldings;

	/// <summary><see cref="CSharpEmitter.FoldedDiffers"/> with a local of its own: no other in the file is named alike.</summary>
	internal string FoldedDiffers(string span, string value)
	{
		return CSharpEmitter.FoldedDiffers(span, value, $"folded{_foldings++}");
	}

	static bool Ascii(string value)
	{
		foreach (var character in value)
			if (character > 0x7F)
				return false;

		return true;
	}

	/// <param name="guard">What the first test is asked after, written with its <c>&amp;&amp;</c>.</param>
	void Sharpen(Writer writer, string value, bool ignoreCase = false, string guard = "")
	{
		writer.Line($"if ({guard}{CSharpEmitter.Agrees(At(0), value[0], ignoreCase)})");

		if (value.Length == 2)
		{
			writer.Then("p += 1;");

			return;
		}

		using (writer.Block(""))
		{
			for (var i = 1; i < value.Length - 1; i++)
			{
				writer.Line(
					$"{(i == 1 ? "if" : "else if")} " +
					$"({CSharpEmitter.Differs(At(i), value[i], ignoreCase)})");
				writer.Then($"p += {i};");
			}

			writer.Line("else");
			writer.Then($"p += {value.Length - 1};");
		}
	}

	/// <summary>
	/// The branch of a literal of two or more characters where the input ends inside it. Refused at
	/// the first character the input holds that does not fit — input that did not fit, which more
	/// input cannot change — and at the end of the input where every one there agrees: there it ran
	/// out (§7.5). A stream is told it starved only then.
	/// </summary>
	/// <remarks>
	/// <c>p</c> moves only where the failure is recorded, as for a character that does not fit
	/// (<see cref="Sharpen"/>): at <c>Fail:</c>, or at the door that records how far a turn or an
	/// alternative it gives back got, which then puts it back; inside a look nothing reads it.
	/// The walk is the reader's, out of line, wherever the literal is ASCII or keeps its case.
	/// </remarks>
	void ShortOf(Writer writer, string value, bool ignoreCase, int? fail = null)
	{
		// Recorded at Fail:, or at the door a literal of its own fails into, which records how far
		// the turn or the alternative it gives back got (GiveBack) — but not one inside a look kept
		// in locals, which records nothing.
		var door  = fail is null && _fail != Fail && _doorLooking == 0;
		var reads = Final(fail ?? _fail) || door;
		var guard = !reads ? null : _lowering || fail is not null ? "" : "lookahead < 0";

		Reached(writer, value, ignoreCase, guard, Marks);
	}

	/// <summary>
	/// Whether a literal the input ends inside marks the refusal as one of input that ran out
	/// (<see cref="Reached"/>): not inside a negative look. A negative look holds where its body
	/// refuses, and what ran out inside it wanted nothing more of the input: the parse is refused
	/// where the look stands by input that was there, or goes on (§7.5). A positive look that ran
	/// out wanted more, and its mark stands. Kept in locals the polarity is known here; on the
	/// arena it is counted as the looks are entered and left (<c>negating</c>).
	/// </summary>
	string Marks => _doorNegating > 0 ? "false" : _lowering ? "true" : Negating;

	/// <summary>How many negative looks kept in locals the states being compiled are inside.</summary>
	int _doorNegating;

	/// <summary>
	/// Whether reading <paramref name="node"/> can mark the input as run out: a literal of more than one
	/// character is in it, or in a rule it reaches. Only a literal the input ends inside writes the mark
	/// (<see cref="Reached"/>, and a scanner's own), and a literal of one character is read without it,
	/// so a look over a class, a single character or a recognizer of the host has no mark to keep out.
	/// </summary>
	internal bool MayRunOut(Node node)
	{
		var seen = new HashSet<RuleSymbol>();

		return Reaches(node);

		bool Reaches(Node inside)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Reaches(inside));

			foreach (var one in NodeWalk.Descendants(inside))
			{
				if (one is Node.Literal { Text.Length: > 1 })
					return true;

				if (one is Node.Call(var called, _) && seen.Add(called) &&
					_graph.Bodies.TryGetValue(called, out var body) && Reaches(body))
					return true;
			}

			return false;
		}
	}

	/// <summary>The engine's count of the negative looks it is inside, declared where some state reads it.</summary>
	string Negating
	{
		get
		{
			_usesNegating = true;

			return "negating == 0";
		}
	}

	bool _usesNegating;

	/// <summary>
	/// Moves <c>p</c> where a literal the input ends inside stops agreeing, where <paramref name="moves"/>
	/// says to — always where it is empty, and otherwise where it holds — and marks the refusal at the
	/// literal's beginning as one of input that ran out where every character there agrees, where
	/// <paramref name="marks"/> holds (<see cref="Marks"/>).
	/// </summary>
	/// <remarks>
	/// The mark is for where the refusal is not recorded where the literal stops agreeing — inside a
	/// look, behind a door — and something recorded at its beginning is what the parse is refused by.
	/// A call out of line rather than a local: a local in each of the hundreds of such branches of
	/// one state machine is a variable more in every flow the C# compiler works out over it, and the
	/// trace build of the SQL parsers took it from minutes to more than half an hour.
	/// </remarks>
	internal void Reached(Writer writer, string value, bool ignoreCase, string? moves, string marks)
	{
		if (ignoreCase && !Ascii(value))
		{
			using (writer.Block(""))
			{
				writer.Line("var literalReach = p;");
				ReachLadder(writer, value, true, "literalReach");

				// The end is tested whether or not it is marked: where a window feeds the machine, the
				// test says on that side that the reading ran out (Ran), look or no look.
				using (writer.Block($"if ({Past("literalReach")})"))
				{
					if (marks == "true")
						writer.Line("if (p + 1 > failure.OutOfInput) failure.OutOfInput = p + 1;");
					else if (marks != "false")
						writer.Line($"if ({marks} && p + 1 > failure.OutOfInput) failure.OutOfInput = p + 1;");
				}

				if (moves is not null)
					writer.Line(moves.Length == 0 ? "p = literalReach;" : $"if ({moves}) p = literalReach;");
			}

			return;
		}

		var call = $"{RanOut()}(text, p, {Quoted(value)}, {(ignoreCase ? "true" : "false")}, " +
			$"{(moves is null ? "false" : moves.Length == 0 ? "true" : moves)}, {marks}, ref failure);";

		writer.Line(moves is null ? call : "p = " + call);
	}

	string? _ranOut;

	string? _unrecorded;

	/// <summary>Whether a look the arena keeps was entered with 2 for its value, to record nothing when it refuses (<see cref="Unrecorded"/>).</summary>
	bool _unrecordsLooks;

	/// <summary>Whether a positive look is read on the arena, which keeps the mark of input that ran out for it (Fail:).</summary>
	bool _arenaLooks;

	/// <summary>
	/// The sentinel a refusal that records nothing reaches <c>Fail:</c> with, which unwinds past the
	/// record on seeing it: a look's, in the seam or what it calls, where the engine reads in states
	/// what it otherwise scans without recording (ScannerOf) — the direct reader records nothing
	/// for such a look either, and a parse refused by the rule after the seam answers where the
	/// seam stood in every form (§7.5).
	/// </summary>
	string Unrecorded()
	{
		return Sentinel ?? throw new InvalidOperationException("A look in the seam of a machine without the sentinel.");
	}

	/// <summary>
	/// The sentinel's name, or null in a machine that has none: decided from the grammar alone — a
	/// look in a rule the seam reaches, read in states — and not from what has been compiled so far,
	/// so that every place that asks gets one answer whatever the order the rules are compiled in.
	/// Not in the machine that is the seam itself (CSharpEmitter.Seam), which renders a scanner and
	/// no arena.
	/// </summary>
	string? Sentinel
	{
		get
		{
			if (_sentinelDecided)
				return _unrecorded;

			_sentinelDecided = true;

			// Every rule of the seam read in states refuses with it where the input did not run out
			// (EmitTerminalFailure), not only its looks.
			if (Tag != MachineTag.Seam && SeamReached.Any(_graph.Bodies.ContainsKey))
				_unrecorded = Tag.Named("RecognizeUnrecorded");

			return _unrecorded;
		}
	}

	bool _sentinelDecided;

	/// <summary>Whether a look's refusal records nothing (<see cref="Unrecorded"/>). Not in a lowered method, whose own <c>Fail:</c> records.</summary>
	bool Unrecords(Node look)
	{
		// Not in the machine that is the seam itself (CSharpEmitter.Seam), which renders a scanner and
		// no arena: the sentinel would be declared and read nowhere.
		return !_lowering && Tag != MachineTag.Seam && InSeam(look);
	}

	/// <summary>
	/// What a look's refusal names (docs/syntax.md §7.5): nothing — the look refuses where it began, and what its body
	/// wanted, or that it matched, is not what the parse was refused for — but where the look is the end of the input
	/// or of a segment, which it says, as the methods' reader says it; and inside a lexeme, whose door names the lexeme
	/// where something was refused where it began (<see cref="LooksNamedByLexeme"/>).
	/// </summary>
	string LookSaid(Node look)
	{
		return LookIsAnEnd(look) || LooksNamedByLexeme ? DeclareExpected(Displays(look)) : "null";
	}

	/// <summary>Whether a look is the end of the input or of a segment, which its refusal says (<see cref="LookSaid"/>).</summary>
	bool LookIsAnEnd(Node look)
	{
		return look is Node.Lookahead { BeforeSegmentEnd: true } || IsEndOfInput(look) ||
			look is Node.Lookahead(false, var refused) && IsSegmentAny(refused);
	}

	/// <summary>
	/// Whether a look's refusal names nothing at all where it is read here: not the end of the input or of a segment,
	/// not inside a lexeme, and not a positive look whose body reads a lexeme, which names it (<see cref="LookSaid"/>).
	/// </summary>
	bool LookSaysNothing(Node.Lookahead look)
	{
		return !LookIsAnEnd(look) && !LooksNamedByLexeme && !(look.IsPositive && ReadsALexeme(look.Body));
	}

	/// <summary>
	/// Whether a look's refusal is said by the lexeme it is part of: inside a lexeme's own states, or a door that names
	/// one, where the refusal has to be something for the lexeme to be named in its place (docs/syntax.md §7.5).
	/// </summary>
	bool LooksNamedByLexeme => _withinLexeme || _namingDoors.Count > 0 || _lookNaming > 0;

	/// <summary>Whether a look's body calls a rule that reads one lexeme, which a positive look's refusal names where it began.</summary>
	bool ReadsALexeme(Node body)
	{
		return NodeWalk.Descendants(body).Any(node => node is Node.Call call && ReadsOneLexeme(call.Rule));
	}

	/// <summary>A look's refusal: a terminal's, or one that records nothing in the seam (<see cref="Unrecorded"/>).</summary>
	void EmitLookRefusal(Writer writer, Node look, string arrayName, bool atEnd = false)
	{
		if (arrayName == "null" && !Unrecords(look))
		{
			writer.Line(Cleared());
			writer.Line($"goto {Label(writer, _fail)};");

			return;
		}

		if (Unrecords(look))
		{
			// A positive look refused at the end of the input, in the seam, wanted more: recorded,
			// the parse is starved there (§7.5). In a rule the grammar calls too, a look refused
			// where the grammar called it is recorded as any look's.
			if (arrayName != "null")
				_expectedUsed.Add(arrayName);

			writer.Line(
				atEnd && look is Node.Lookahead(true, _) ? "expected = null;"
				: _sharedSeam ? $"expected = seaming == 0 ? {arrayName} : {Unrecorded()};"
				: $"expected = {Unrecorded()};");
			writer.Line($"goto {Label(writer, _fail)};");

			return;
		}

		// Where no lexeme's name stands in for it, the look names nothing, as outside a lexeme (LookUnnamedWhere).
		if (LookUnnamedWhere(look) is { } unnamed)
		{
			writer.Line($"if ({unnamed})");

			using (writer.Block(""))
			{
				writer.Line(Cleared());
				writer.Line($"goto {Label(writer, _fail)};");
			}
		}

		EmitTerminalFailure(writer, _fail, arrayName);
	}

	/// <summary>
	/// Where a look inside a lexeme names nothing, as C#: a look's refusal names nothing (<see cref="LookSaid"/>), and
	/// inside a lexeme it is said only so that the lexeme's name can stand in for it where the lexeme began — its door
	/// (<see cref="CompileNaming"/>) or its call (<see cref="LexemeCalled"/>) renames a refusal there. Anywhere else no
	/// name stands in, and what the look would say is the look as written: past where every lexeme it is inside began,
	/// and on the reading's first entry of a lexeme a publication parses from the top, which nothing called. Null where
	/// the look is said everywhere it refuses: outside a lexeme's states and doors, inside a look entered on the arena,
	/// at the end of the input or of a segment, and for a positive look whose body reads a lexeme, which it names.
	/// </summary>
	string? LookUnnamedWhere(Node look)
	{
		if (_lookNaming > 0 || LookIsAnEnd(look) || look is Node.Lookahead(true, var body) && ReadsALexeme(body))
			return null;

		var apart = _namingDoors.Select(static door => $"p != {door.Start}").ToList();

		if (_withinLexeme && !_lowering)
			apart.Add(_lexemeFromTheTop ? "(call == 0 || p != entries[call].Position)" : "p != entries[call].Position");

		return apart.Count == 0 ? null : string.Join(" && ", apart);
	}

	/// <summary>
	/// Records a refusal at <paramref name="at"/> where it is further than anything before, leaving the
	/// position where it is: for a literal that gives way to what is tried next from the same place —
	/// the alternatives after a run, the next continuation of one — so that where it stopped agreeing,
	/// or the end where the input ends inside it, is not lost to the refusal of what comes after it.
	/// </summary>
	/// <remarks>
	/// A call out of line (<see cref="Furthered"/>) where nothing but the failure is asked, as
	/// <see cref="Reached"/> is; written in place, with a local, where the engine also counts how
	/// far a recovering element got or traces the refusal. Not in a lowered method, whose literals
	/// give way through its own locals.
	/// </remarks>
	void Further(Writer writer, string at, string said)
	{
		var walks = _ranOut is not null && at.StartsWith(_ranOut + "(", StringComparison.Ordinal);

		// Nor inside a look kept in locals, which records nothing (as ShortOf): what a negative look's
		// body wanted is not what the input was refused for, and the string form said it nowhere. The
		// mark of input that ran out is written all the same: by the walk where it marks (RanOut), and
		// where the literals it walked agreed to the end of the input (MarkedPast). A positive look
		// keeps it (§7.5). Nor in a lowered method, whose literals give way through its own locals.
		if (_doorLooking > 0 && Marks != "false")
		{
			if (walks)
				writer.Line($"{at};");
			else if (PastAt(at))
				writer.Line($"{{ var further = {at}; {MarkedPast("further", Marks)} }}");

			return;
		}

		if (_lowering || _doorLooking > 0)
			return;

		// The local the walk narrows is not an array of the file's.
		if (said != "expected")
			_expectedUsed.Add(said);

		if (_recoveries.Count > 0 || Tracing is not null)
		{
			using (writer.Block(""))
			{
				writer.Line($"var further = {at};");
				RecordFurther(writer, "further > p", "further", said);
			}

			return;
		}

		// The walk marks the input as run out inside a positive look the arena keeps as well, where
		// nothing is recorded (§7.5): it is called before the record asks whether it is in a look.
		if (_ranOut is not null && at.StartsWith(_ranOut + "(", StringComparison.Ordinal) && Marks != "false")
		{
			using (writer.Block(""))
			{
				writer.Line($"var further = {at};");
				writer.Line($"if (lookahead < 0) {Furthered()}(ref failure, further, {said});");
			}

			return;
		}

		// Inside a positive look the arena keeps, where nothing is recorded, a walk that agreed to the end
		// of the input marks it as run out, as a refusal at the end does there (Fail:).
		if (PositiveLooks && PastAt(at))
		{
			using (writer.Block(""))
			{
				writer.Line($"var further = {at};");
				writer.Line($"if (lookahead < 0) {Furthered()}(ref failure, further, {said});");
				writer.Line($"else {MarkedPast("further", NegativeLooks ? Negating : "true")}");
			}

			return;
		}

		writer.Line($"if (lookahead < 0) {Furthered()}(ref failure, {at}, {said});");
	}

	/// <summary>
	/// Whether a walk's answer may stand at the end of the input: not one that agrees with a literal
	/// there was room for (Agreeing), which stops at a character that does not fit.
	/// </summary>
	bool PastAt(string at)
	{
		return !(_agreeing is not null && at.StartsWith(_agreeing + "(", StringComparison.Ordinal));
	}

	/// <summary>
	/// The statement that marks the input as run out where a refusal inside a positive look stood at
	/// its end (§7.5): the look reads the mark where it is refused. <paramref name="marks"/> is whether
	/// marks are written here at all (<see cref="Marks"/>).
	/// </summary>
	string MarkedPast(string at, string marks)
	{
		return $"if ({(marks == "true" ? "" : marks + " && ")}{Past(at)} && {at} + 1 > failure.OutOfInput) failure.OutOfInput = {at} + 1;";
	}

	/// <summary>
	/// Whether marks are written where the arena may hold a positive look (<see cref="MarkedPast"/>): inside a
	/// look, and not inside a negative one where the grammar has any.
	/// </summary>
	string ArenaMarks => NegativeLooks ? $"lookahead >= 0 && {Negating}" : "lookahead >= 0";

	/// <summary>Whether the grammar holds a negative look anywhere, inside which nothing marks the input as run out.</summary>
	bool NegativeLooks => _negativeLooks ??= HoldsLooks(positive: false);

	bool? _negativeLooks;

	/// <summary>Whether the grammar holds a positive look anywhere, inside which a refusal at the end of the input marks it (<see cref="MarkedPast"/>).</summary>
	bool PositiveLooks => _positiveLooks ??= HoldsLooks(positive: true);

	bool? _positiveLooks;

	/// <summary>Whether some rule of the grammar holds a look of the polarity asked.</summary>
	bool HoldsLooks(bool positive)
	{
		return _graph.Bodies.Values.Any(body =>
			NodeWalk.Descendants(body).Any(node => node is Node.Lookahead look && look.IsPositive == positive));
	}

	/// <summary>
	/// <see cref="Further"/> inside the trivia: the walk runs — it marks the input that ran out — and
	/// how far it got is recorded only where the input ran out there (§7.5), as the trivia's
	/// terminals record. Outside the trivia, or inside a look kept in locals, <see cref="Further"/>.
	/// </summary>
	void FurtherSeamed(Writer writer, string at, string said)
	{
		if (!(_seamRule && !_lowering && Sentinel is not null) || _doorLooking > 0)
		{
			Further(writer, at, said);
			return;
		}

		var walked = $"walked{_walks++}";

		using (writer.Block(""))
		{
			writer.Line($"var {walked} = {at};");

			using (writer.Block($"if ({Recorded(walked)})"))
				Further(writer, walked, said);
		}
	}

	/// <summary>How many walks <see cref="FurtherSeamed"/> has kept in a local of their own.</summary>
	int _walks;

	string? _furthered;

	/// <summary>The record <see cref="Further"/> calls: <see cref="RecordFurther"/>'s, once for the machine.</summary>
	string Furthered()
	{
		if (_furthered is not null)
			return _furthered;

		_furthered = Tag.Named("RecognizeFurther");

		var helper = new Writer(0);

		helper.Line($"static void {_furthered}(ref {CSharpEmitter.FailureType} failure, int at, string[]? expected)");

		using (helper.Block(""))
		{
			helper.Line(Quiets && !KeepsDoors
				? "if (failure.Quiet || at <= failure.Position)"
				: "if (at <= failure.Position)");
			helper.Then("return;");
			helper.Line();
			helper.Line("failure.Position = at;");

			using (KeepsDoors ? helper.Block("if (!failure.Quiet)") : null)
			{
				helper.Line("failure.Expected = expected;");
				helper.Line("failure.ExpectedMore?.Clear();");
			}
		}

		_extra.Add(helper.ToString());

		return _furthered;
	}

	/// <summary>
	/// Where a run of literals gives way to the alternative after it without a way back, what the
	/// run wanted recorded at <paramref name="at"/> as <c>Fail:</c> records a refusal: the furthest
	/// place moved to it, or the set tied there.
	/// </summary>
	/// <remarks>
	/// The run is entered through no entry, so <c>Fail:</c> never sees it refused: what it set in
	/// <c>expected</c> was written over by the alternative after it, and where that one refused at
	/// the same place the message named it alone, while the reader that walks the same choice named
	/// both. Recorded only where the reading records and outside a look, as <c>Fail:</c> records.
	/// </remarks>
	void Tied(Writer writer, string at, string said)
	{
		if (_lowering || _doorLooking > 0 || _seamRule && Sentinel is not null)
			return;

		writer.Line(TiedCall(at, said, null));
	}

	/// <summary>
	/// The call that records <paramref name="said"/> at <paramref name="at"/> as <c>Fail:</c> would, where
	/// <paramref name="asked"/> (C#, or null for always) holds: one call and one test on the line, since a line
	/// of the engine is counted against the size its method may grow to (<see cref="Branches(string)"/>).
	/// </summary>
	/// <remarks>
	/// Not in the quiet reading, which every input pays for and which says nothing. The doors of the lexemes read
	/// in place that the line is inside say what was wanted on the way out, as their doors say it to <c>Fail:</c>
	/// (<see cref="CompileNaming"/>), the outermost last; the helper says a lexeme's call where it began, as
	/// <c>Fail:</c> does (<see cref="LexemeCalled"/>).
	/// </remarks>
	string TiedCall(string at, string said, string? asked)
	{
		_expectedUsed.Add(said);

		_tied ??= Tag.Named("RecognizeTied");

		var named = said;

		for (var door = _namingDoors.Count - 1; door >= 0; door--)
			named = $"{at} == {_namingDoors[door].Start} ? {_namingDoors[door].Named} : {named}";

		var tests = new List<string>();

		if (Quiets)
			tests.Add("!failure.Quiet");

		if (asked is not null)
			tests.Add(asked);

		return (tests.Count == 0 ? "" : $"if ({string.Join(" && ", tests)}) ") +
			$"{_tied}(ref failure, {at}, lookahead, entries, call, {named});";
	}

	string? _tied;

	/// <summary>What <see cref="TiedCall"/> calls: written only where the arena that calls it was rendered, and once every lexeme's call is known.</summary>
	string TiedHelperText()
	{
		var helper = new Writer(0);

		helper.Line($"static void {_tied}(ref {CSharpEmitter.FailureType} failure, int at, int lookahead, ParserArena_DotGram entries, int call, string[] expected)");

		using (helper.Block(""))
		{
			// A look records nothing, and neither does a quiet reading (TiedCall asks before the call). Nor below
			// where the quiet reading got (Failure.Doors): what is recorded there is wiped when the furthest
			// refusal moves on, which the reading that records gets at least as far as.
			helper.Line(KeepsDoors ? "if (lookahead >= 0 || at < failure.Doors)" : "if (lookahead >= 0)");
			helper.Then("return;");
			helper.Line();

			if (_lexemeCalls.Count > 0)
			{
				helper.Line("if (call >= 0 && entries[call].Value > 0 && at == entries[call].Position)");
				helper.Then($"expected = {Tag.Named("Lexeme")}(entries[call].Value);");
				helper.Line();
			}
			else
			{
				// No call of a lexeme is said by its name in this machine: the call is only the reading's own.
				helper.Line("global::System.Diagnostics.Debug.Assert(call < entries.Count);");
				helper.Line();
			}

			helper.Line("if (at > failure.Position)");

			using (helper.Block(""))
			{
				helper.Line("failure.Position = at;");
				helper.Line("failure.Expected = expected;");
				helper.Line("failure.ExpectedMore?.Clear();");

				if (Tracing is not null)
					helper.Line("failure.Trace?.Refused(at, expected);");
			}

			helper.Line("else if (at == failure.Position)");

			using (helper.Block(""))
			{
				helper.Line("Tie_DotGram(ref failure, expected);");

				if (Tracing is not null)
					helper.Line("failure.Trace?.Refused(at, expected);");
			}
		}

		return helper.ToString();
	}

	/// <summary>
	/// The walk of <see cref="Agreeing"/> on the branch where the input ends inside the literal, with
	/// what it says of the input running out (<see cref="Reached"/>): one method for the machine,
	/// answering where the walk stopped where it is asked to move, and otherwise where it began.
	/// </summary>
	string RanOut()
	{
		if (_ranOut is not null)
			return _ranOut;

		_ranOut = Tag.Named("RecognizeRanOut");

		var agreeing = Agreeing();
		var helper   = new Writer(0);

		helper.Line(
			$"static int {_ranOut}({InputType} text, int p, string value, bool fold, bool moves, bool marks, " +
			$"ref {CSharpEmitter.FailureType} failure)");

		using (helper.Block(""))
		{
			helper.Line($"var reach = {agreeing}(text, p, value, fold);");
			helper.Line();

			// The end is tested whether or not it is marked: where a window feeds the machine, the test
			// says on that side that the reading ran out (Ran), look or no look.
			using (helper.Block($"if ({Past("reach")})"))
			{
				helper.Line("if (marks && p + 1 > failure.OutOfInput) failure.OutOfInput = p + 1;");
			}

			helper.Line();
			helper.Line("return moves ? reach : p;");
		}

		_extra.Add(helper.ToString());

		return _ranOut;
	}

	/// <summary>
	/// Moves <paramref name="target"/>, which stands where a literal begins, past every character of
	/// it the input holds and agrees with: to the first that does not fit, or to the end of the input.
	/// For the branch where the input ends inside the literal, so at most all but its last are read.
	/// </summary>
	/// <remarks>
	/// Nested rather than a walk over the literal, for the one beyond ASCII that ignores case, whose
	/// characters each fold their own way; and for the scanner, which reads a span of its own.
	/// </remarks>
	void ReachLadder(Writer writer, string value, bool ignoreCase, string target = "p")
	{
		ReachLadder(writer, value, ignoreCase, target, ReadAt(target), RawWithin(target));
	}

	/// <summary><see cref="ReachLadder(Writer, string, bool, string)"/> with the read and the bound given, for the scanner.</summary>
	internal static void ReachLadder(Writer writer, string value, bool ignoreCase, string target, string read, string within)
	{
		Level(0);

		void Level(int at)
		{
			if (at >= value.Length - 1)
				return;

			using (writer.Block($"if ({within} && {CSharpEmitter.Agrees(read, value[at], ignoreCase)})"))
			{
				writer.Line($"{target} += 1;");
				Level(at + 1);
			}
		}
	}

	/// <summary>
	/// <see cref="Sharpen"/> out of line, for the reader: one method for the whole file, called
	/// with the literal, where the ladder would be written once per literal. The reader tests a
	/// keyword wherever it may stand, and a ladder at each of those places put a fifth on the
	/// size of the SQL:2023 parser for a branch that is only ever taken when failing.
	/// </summary>
	/// <remarks>
	/// Also called where the input ends inside the literal, and then answers the end where every
	/// character there is agrees: the place a reading that ran out is refused (§7.5).
	/// </remarks>
	string Agreeing()
	{
		if (_agreeing is not null)
			return _agreeing;

		_agreeing = Tag.Named("RecognizeAgreeing");

		var helper = new Writer(0);
		var read   = ReadAt("p + i");

		helper.Line($"static int {_agreeing}({InputType} text, int p, string value, bool fold)");

		// Folded only for an ASCII literal (the reader writes the ladder out for any other), and
		// then as `CaseFold` folds it: an ASCII letter's two cases, which differ in the bit
		// `| 0x20` sets, and nothing beyond ASCII.
		using (helper.Block(""))
		{
			helper.Line("var i = 0;");
			helper.Line();
			helper.Line(
				$"while (i < value.Length - 1 && {RawWithin("(p + i)")} && ({read} == value[i] || fold && " +
				"(uint)((value[i] | 0x20) - 'a') <= 'z' - 'a' && " +
				$"({read} | 0x20) == (value[i] | 0x20)))");
			helper.Then("i++;");
			helper.Line();
			helper.Line("return p + i;");
		}

		_extra.Add(helper.ToString());

		return _agreeing;
	}

	int Reserve(out Writer writer)
	{
		writer = new Writer(0) { State = _states.Count };
		_states.Add(writer);
		_edges.Add(new Edges());

		return _states.Count - 1 + First;
	}

	/// <summary>
	/// Whether a tail reads nothing at all — guards, factories, <c>none</c> — so that a
	/// committed choice of such tails can be compiled as a plain decision. The emitter's
	/// answer to the shape the fold's <c>Committed</c> builds, asked of the same tails.
	/// </summary>
	static bool Weightless(Node node)
	{
		return node switch
		{
			Node.Empty or Node.Guard => true,
			Node.Construct(var body, _) => Weightless(body),
			Node.Sequence(var parts) => parts.All(Weightless),
			_ => false,
		};
	}

	bool KeepsRecords(Node body)
	{
		foreach (var node in NodeWalk.Descendants(body))
			switch (node)
			{
				case Node.Capture:
				case Node.Construct:
					return true;

				// What a binding recorded is read by the reference after the group, so the
				// commit keeps it: `{ $q: '"'{3,} }` is how a run is bound whole.
				case Node.Bind:
					return true;

				case Node.Call(var rule, _) when ValueRule(rule) >= 0:
					return true;
			}

		return false;
	}

	/// <summary>Whether a rule's value is where it matched rather than something built.</summary>
	static string Escape(string value)
	{
		return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
	}

	/// <summary>
	/// A precomputed, once-per-occurrence table of what a terminal test would have
	/// wanted, named so the site that failed can point at it.
	/// </summary>
	/// <remarks>
	/// One array per occurrence, not deduplicated by content — the same shape as every
	/// other per-occurrence `Reserve`, and for the same reason: two occurrences of `'a'`
	/// in different places are two different things that can fail.
	/// </remarks>
	/// <summary>
	/// The test a character class is read from a table by, over <c>c</c>, or null where it is
	/// written out instead.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Within <see cref="TableSize"/> a byte a character, which is what makes the table a few
	/// hundred bytes and the guard one comparison: a plain array, one per distinct class,
	/// built once.
	/// </para>
	/// <para>
	/// Past it and within <see cref="KindTableSize"/>, a bit a character, from the first
	/// character the class holds (<see cref="Bits"/>). That is where the kinds of a token path
	/// are: a class of the words that are not reserved is a hundred ranges, which written out
	/// was a hundred comparisons and searched (<see cref="Wide"/>) was a call of seven steps.
	/// A span over a literal, lowered to the assembly's data at the floor too, as the group
	/// tables are (<see cref="KindTable"/>). A class reaching further, a Unicode category or an
	/// inverted class, is written out as before.
	/// </para>
	/// </remarks>
	string? Tabulate(IReadOnlyList<CharRange> ranges)
	{
		if (ranges.Count < Tabulated)
			return null;

		if (ranges[ranges.Count - 1].To >= TableSize)
			return Bits(ranges);

		var table = new byte[TableSize];

		foreach (var range in ranges)
		{
			if (range.To >= TableSize)
				return Bits(ranges);

			for (int c = range.From; c <= range.To; c++)
				table[c] = 1;
		}

		var items = string.Join(",", table);

		if (_classesByRanges.TryGetValue(items, out var already))
		{
			_classesUsed.Add(already);

			return TableTest(already);
		}

		var name = Tag.Named("RecognizeClass", _classCount++);

		_classesByRanges[items] = name;
		_classesUsed.Add(name);
		_classes.Add((name, $"static readonly byte[] {name} = {{ {items} }};"));

		return TableTest(name);
	}

	/// <summary>
	/// The test a class wider than <see cref="TableSize"/> is read from a bit table by, or null
	/// where it reaches past <see cref="KindTableSize"/>.
	/// </summary>
	string? Bits(IReadOnlyList<CharRange> ranges)
	{
		var from = int.MaxValue;
		var to   = 0;

		foreach (var range in ranges)
		{
			from = global::System.Math.Min(from, range.From);
			to   = global::System.Math.Max(to, range.To);
		}

		from &= ~7;

		if (to - from + 1 > KindTableSize)
			return null;

		var bits = new byte[(to - from) / 8 + 1];

		foreach (var range in ranges)
			for (int c = range.From; c <= range.To; c++)
				bits[(c - from) >> 3] |= (byte)(1 << ((c - from) & 7));

		var items = string.Join(",", bits);

		if (!_bitTables.TryGetValue(items, out var name))
		{
			name = Tag.Named("RecognizeBits", _bitTables.Count);

			_bitTables[items] = name;
			_classes.Add((name, $"static global::System.ReadOnlySpan<byte> {name} => new byte[] {{ {items} }};"));
		}

		_classesUsed.Add(name);

		if (_classesUsed.Add(Bit))
			_classes.Add((Bit, BitMethod));

		return $"{Bit}({name}, {(from == 0 ? "c" : $"c - {from}")})";
	}

	readonly Dictionary<string, string> _bitTables = new(StringComparer.Ordinal);

	string Bit => Tag.Named("RecognizeBit");

	/// <summary>Whether a bit table holds the character <paramref name="at"/> places past its start.</summary>
	string BitMethod =>
		"[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]\n" +
		$"static bool {Bit}(global::System.ReadOnlySpan<byte> bits, int at) =>\n" +
		"\t(uint)at < (uint)(bits.Length << 3) && (bits[at >> 3] & (1 << (at & 7))) != 0;";

	/// <summary>
	/// The table a choice's groups are found by, one byte a character: the group's number
	/// from one, and nought for a character no group begins with. Null where the groups reach
	/// past <see cref="KindTableSize"/> or are more than a byte can number.
	/// </summary>
	/// <remarks>
	/// <para>
	/// What a switch on the characters cannot name (<see cref="Switched"/>): on a token path the
	/// kinds an identifier begins with are every word the grammar does not reserve, hundreds of
	/// them, and a choice among alternatives that begin with a name was tried alternative by
	/// alternative, each a call that refused the token in hand. The table names them all in one
	/// load, and the switch is then on the group, a handful of labels.
	/// </para>
	/// <para>
	/// A span over a literal, which the compiler lowers to the assembly's own data, so reading it
	/// is neither a field load nor an allocation. DotGram.Compatibility builds it at the floor,
	/// where <c>System.Memory</c> gives the span the constructor that lowering needs.
	/// </para>
	/// </remarks>
	internal (string Name, int From)? KindTable(List<(FirstSets.First Set, List<Node> Members)> groups)
	{
		if (groups.Count > byte.MaxValue)
			return null;

		// From the first character a group begins with to the last: below it the table would be
		// noughts, and on a token path the kinds of punctuation and literals come first.
		var from = int.MaxValue;
		var to   = 0;

		foreach (var (set, _) in groups)
			foreach (var range in set.Ranges)
			{
				from = global::System.Math.Min(from, range.From);
				to   = global::System.Math.Max(to, range.To);
			}

		if (to - from + 1 > KindTableSize)
			return null;

		var table = new byte[to - from + 1];

		for (var g = 0; g < groups.Count; g++)
			foreach (var range in groups[g].Set.Ranges)
				for (int c = range.From; c <= range.To; c++)
					table[c - from] = (byte)(g + 1);

		var items = string.Join(",", table);

		if (_kindTables.TryGetValue(items, out var already))
		{
			_classesUsed.Add(already);

			return (already, from);
		}

		var name = Tag.Named("RecognizeGroups", _kindTables.Count);

		_kindTables[items] = name;
		_classesUsed.Add(name);
		_classes.    Add((name, $"static global::System.ReadOnlySpan<byte> {name} => new byte[] {{ {items} }};"));

		return (name, from);
	}

	/// <summary>How far a group table reaches: past the kinds of the largest token path, short of a Unicode category.</summary>
	internal const int KindTableSize = 4096;

	readonly Dictionary<string, string> _kindTables = new(StringComparer.Ordinal);

	/// <summary>
	/// The name of an array holding a set's ranges, for a set too wide to write out and too
	/// wide to tabulate.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A Unicode category is a few hundred ranges. Written out it is a page of comparisons,
	/// which is why the analyses declined to render one at all and every alternative
	/// beginning with an identifier went unpredicted — the set was exact and the spelling was
	/// the problem. Held as bounds and searched, any set is one call however wide it is.
	/// </para>
	/// <para>
	/// Bounds in pairs and a binary search over them: a hundred ranges is seven steps, on a
	/// path that is taken once per alternative rather than once per character. The table is
	/// still the better answer where the set fits in it, and this is what the ones that do
	/// not get instead of nothing.
	/// </para>
	/// </remarks>
	string Wide(IReadOnlyList<CharRange> ranges)
	{
		// Found by the ranges themselves: nearly every set asked for is one already declared,
		// and spelling all its bounds out only to look it up was a string the size of the set
		// every time. Two lists of ranges spell the same items exactly when they are the same
		// ranges, so nothing is shared that was not shared before.
		if (_setsByRanges.TryGetValue(ranges, out var already))
		{
			_classesUsed.Add(already);

			return already;
		}

		var items = new StringBuilder(ranges.Count * 16);

		for (var i = 0; i < ranges.Count; i++)
		{
			if (i > 0)
				items.Append(", ");

			items.Append(CSharpEmitter.Char(ranges[i].From)).Append(", ").Append(CSharpEmitter.Char(ranges[i].To));
		}

		var name = Tag.Named("RecognizeSet", _setCount++);

		// A copy for the key: what was asked with may be a list its owner goes on using.
		CharRange[] key = [.. ranges];

		_setsByRanges[key] = name;
		_classesUsed.Add(name);
		_classes.    Add((name, $"static readonly char[] {name} = {{ {items} }};"));

		if (_classesUsed.Add(Search))
			_classes.Add((Search, SearchMethod));

		return name;
	}

	string Search => Tag.Named("RecognizeIn");

	/// <summary>Whether a character stands in one of a set's ranges.</summary>
	string SearchMethod =>
		$$"""
		static bool {{Search}}(char[] set, {{(BufferedBytes ? "int" : "char")}} c)
		{
			var low  = 0;
			var high = set.Length / 2 - 1;

			while (low <= high)
			{
				var mid = (low + high) / 2;

				if (c < set[mid * 2])
					high = mid - 1;
				else if (c > set[mid * 2 + 1])
					low = mid + 1;
				else
					return true;
			}

			return false;
		}
		""";

	readonly Dictionary<IReadOnlyList<CharRange>, string> _setsByRanges = new(SameRanges.Instance);

	/// <summary>Two lists of ranges are the same set when they hold the same ranges in the same order.</summary>
	sealed class SameRanges : IEqualityComparer<IReadOnlyList<CharRange>>
	{
		public static readonly SameRanges Instance = new();

		public bool Equals(IReadOnlyList<CharRange>? left, IReadOnlyList<CharRange>? right)
		{
			if (ReferenceEquals(left, right))
				return true;

			if (left is null || right is null || left.Count != right.Count)
				return false;

			for (var i = 0; i < left.Count; i++)
				if (left[i].From != right[i].From || left[i].To != right[i].To)
					return false;

			return true;
		}

		public int GetHashCode(IReadOnlyList<CharRange> ranges)
		{
			var hash = ranges.Count;

			for (var i = 0; i < ranges.Count; i++)
				hash = (hash * 31 + ranges[i].From) * 31 + ranges[i].To;

			return hash;
		}
	}

	int _setCount;

	/// <summary>The test a tabulated class is, over <c>c</c>.</summary>
	static string TableTest(string name)
	{
		return $"c <= {TableSize - 1} && {name}[c] != 0";
	}

	/// <summary>
	/// How far a class table reaches: the whole of Latin-1, which is also where the kinds
	/// of a token path live — a grammar with more than a hundred reserved words is past
	/// ASCII there, and a set read from a table is one load where a search is a call.
	/// </summary>
	internal const int TableSize = 256;

	/// <summary>What a node accepts, said the way the grammar's author wrote it.</summary>
	/// <remarks>
	/// <para>
	/// Over characters that is the node itself, printed. Over kinds it is not: a kind is a
	/// number the lexer made up, and <c>['\u0001'..')']</c> is what a set of them looks like
	/// printed as characters — which is what every refusal of a split grammar said until this
	/// asked the inventory what each number stands for.
	/// </para>
	/// <para>
	/// A set of kinds comes out as the classes that fill it, the widest first — <c>Word</c>
	/// for every kind an identifier can be, keywords included — and then as the literal or
	/// the class each remaining kind was made for, so that <c>?!Keyword &amp; Word</c> is
	/// <c>Word</c> as well, and the first set of an expression is <c>Word</c>, <c>'('</c>,
	/// <c>"new"</c> and the rest of what can begin one.
	/// </para>
	/// </remarks>
	IReadOnlyList<string> Displays(Node node)
	{
		var said = Displays(node, leading: true);

		TellNonReader(node, said);

		return said;
	}

	/// <summary>Whether a choice is being said by what it predicts, whose own display is asked inside.</summary>
	bool _predicting;

	/// <summary>Whether a reader is asking, whose displays are the ones its places record (<see cref="RefusalSites"/>).</summary>
	bool _reading;

	/// <summary><see cref="Displays(Node)"/>, asked by a reader.</summary>
	internal IReadOnlyList<string> ReaderDisplays(Node node)
	{
		var reading = _reading;

		_reading = true;

		try
		{
			return Displays(node);
		}
		finally
		{
			_reading = reading;
		}
	}

	/// <summary><see cref="PredictedDisplays"/>, asked by a reader.</summary>
	internal IReadOnlyList<string> ReaderPredicted(IReadOnlyList<Node> alternatives)
	{
		var reading = _reading;

		_reading = true;

		try
		{
			return PredictedDisplays(alternatives);
		}
		finally
		{
			_reading = reading;
		}
	}

	/// <summary>
	/// The same, where <paramref name="leading"/> says whether a node made of others is said by
	/// what can begin it — a set of what was expected — or printed whole, as a comment or a
	/// diagnostic shows the node itself.
	/// </summary>
	IReadOnlyList<string> Displays(Node node, bool leading)
	{
		// The look a grammar that names `eos` puts before a class that calls a predicate says
		// nothing: the end of a segment is no character for the class, and what was wanted is said
		// by what reads there next.
		if (node is Node.Lookahead { BeforeSegmentEnd: true })
			return [];

		// A literal or a class that holds the joiner, or every character but it, said or printed.
		if (_graph.Segmented && node is Node.Literal or Node.Element && Unjoined(node) is { } unjoined)
			return unjoined;

		// One character that does not begin something, `(?!Separator & any)+`'s turn, is what a
		// person would call it: printed as written it is the notation and not what was wanted.
		if (AnythingBut(node) is { } anything)
			return [anything];

		// No item at all is the end of the input, which is what `eof` is, and over kinds
		// it is what `eof` became: the built-in is rewritten through to its body there, so its
		// name is gone and the look was said as written, `?![^ ]`.
		if (leading && IsEndOfInput(node))
			return ["eof"];

		// `?!any` where `any` leaves the joiner out holds at the end of a segment, and that is what it wants.
		if (leading && node is Node.Lookahead(false, var refused) && IsSegmentAny(refused))
			return [EndOfSegmentSaid];

		if (!OverKinds || _settings.Inventory is not { Kinds.Count: > 0 } inventory)
			return leading && Leading(node) is { Count: > 0 } items ? items
				: _graph.Segmented ? [Unjoined(node.ToString())]
				: [node.ToString()];

		return node switch
		{
			Node.Literal literal                                              => [string.Join(" ", literal.Text.Select(kind => Said(inventory, kind)))],
			Node.Element { Categories.Count: 0, References.Count: 0 } element => Covered(inventory, element),
			Node.Choice choice                                                => [.. choice.Nodes.SelectMany(one => Displays(one, leading)).Distinct()],
			Node.Sequence { Nodes.Count: > 0 } sequence                       => Displays(sequence.Nodes[0], leading),

			// What holds a node and reads nothing of its own is said by what it holds, as over characters (Lead): printed
			// as written, a group of kinds is the kinds' numbers, `('\u0004' | '\u0005')+`, which name nothing.
			Node.Repeat  (var body, _, _) when leading                        => Displays(body, leading),
			Node.Counted (var body, _, _) when leading                        => Displays(body, leading),
			Node.Capture (_, var body)    when leading                        => Displays(body, leading),
			Node.Construct(var body, _)   when leading                        => Displays(body, leading),
			Node.Atomic  (var body)       when leading                        => Displays(body, leading),
			Node.Marked  (var body, _)    when leading                        => Displays(body, leading),
			Node.Bind    (_, var body, _) when leading                        => Displays(body, leading),
			_                                                                 => [KindsWritten(node)],
		};
	}

	/// <summary>
	/// A node over kinds printed whole, as <see cref="Node.ToString"/> prints one over characters, but with each kind
	/// by its name: printed as written, a kind is the character its number is, `?!['\u0001'..'\u00B3']`, which names
	/// nothing. What holds a node and reads nothing of its own is printed as what it holds.
	/// </summary>
	string KindsWritten(Node node)
	{
		switch (node)
		{
			case Node.Literal or Node.Element { Categories.Count: 0, References.Count: 0 }:
				return Grouped(Displays(node, leading: false));

			case Node.Lookahead(var positive, var looked):
				return (positive ? "?=" : "?!") + Grouped([KindsWritten(looked)]);

			case Node.Choice(var alternatives):
				return Grouped([.. alternatives.Select(one => KindsWritten(one))]);

			case Node.Sequence(var parts) when parts.Count > 0:
				return parts.Count == 1 ? KindsWritten(parts[0]) : "(" + string.Join(" & ", parts.Select(one => KindsWritten(one))) + ")";

			case Node.Repeat(var body, var min, var max):
				var repeated = KindsWritten(body);

				return (min, max) switch
				{
					(0, 1)                    => repeated + "?",
					(0, null)                 => repeated + "*",
					(1, null)                 => repeated + "+",
					var (_, _) when min == max => repeated + "{" + min + "}",
					(_, null)                 => repeated + "{" + min + ",}",
					_                         => repeated + "{" + min + "," + max + "}",
				};

			case Node.Capture  (_, var body):    return KindsWritten(body);
			case Node.Construct(var body, _):    return KindsWritten(body);
			case Node.Atomic   (var body):       return KindsWritten(body);
			case Node.Marked   (var body, _):    return KindsWritten(body);
			case Node.Bind     (_, var body, _): return KindsWritten(body);

			default:
				return node.ToString();
		}

		static string Grouped(IReadOnlyList<string> items)
		{
			return items.Count == 1 ? items[0] : "(" + string.Join(" | ", items) + ")";
		}
	}

	/// <summary>
	/// One character that does not begin something, `(?!Separator &amp; any)+`'s turn, as a person would
	/// call it — printed as written it is the notation and not what was wanted — whatever the sequence
	/// reads after the character; null for any other node.
	/// </summary>
	string? AnythingBut(Node node)
	{
		return node is Node.Sequence { Nodes: [Node.Lookahead(false, var excluded), var one, ..] } &&
			(IsAny(one) || _graph.Segmented && Unjoined(one) is ["any"])
				? "anything but " + (_graph.Segmented ? Unjoined(excluded.ToString()) : excluded.ToString())
				: null;
	}

	/// <summary>
	/// What can begin a node over characters, each item a literal, a class or a rule's name: the
	/// set a refusal names where the node was wanted, and never the node's own source — an
	/// alternative that reads <c>trivia &amp; '+' &amp; trivia &amp; right: Expr</c> is <c>'+'</c>
	/// where it was expected.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A sequence is said by its first part, and by the parts after it for as long as those before
	/// can match nothing. What takes no input — a look around, a guard, a mark — says nothing, and
	/// neither does the seam: spaces may come before an operator, but what was wanted there is the
	/// operator, and a refusal listing the whitespace classes first is one nobody can act on.
	/// </para>
	/// <para>
	/// Empty where the node says nothing of its own, for the caller to print it as written instead.
	/// </para>
	/// </remarks>
	IReadOnlyList<string> Leading(Node node)
	{
		var items = new List<string>();

		Lead(node, items, []);

		return items;
	}

	/// <summary>The rules <see cref="Lead"/> is saying by what begins them, whose calls inside say nothing more.</summary>
	readonly HashSet<RuleSymbol> _leading = [];

	/// <summary>
	/// For a test that holds the walks of what a refusal lists to a count of steps against the size of a grammar, rather
	/// than to a clock: the nodes <see cref="Lead"/> was asked of and the links <see cref="SkipRecord"/> passed over since
	/// the test last set it, counted only where the grammar is compiled with its counters (<see cref="CountsRules"/>), so
	/// that an ordinary compilation does not write it. Not a setting; nothing written depends on it.
	/// </summary>
	/// <remarks>
	/// One count for the process and not a thread's: a walk deep enough goes on on a thread of its own (DeepStack). A
	/// test that reads it compiles with nothing beside it; anything compiled beside it adds to it, and that is all.
	/// </remarks>
	internal static long RefusalListSteps
	{
		get { return _refusalListSteps; }
		set { _refusalListSteps = value; }
	}

	static long _refusalListSteps;

	/// <summary>
	/// Adds what can begin <paramref name="node"/> to <paramref name="items"/>, each once. <paramref name="said"/> holds
	/// the rules already said by what begins them into these items.
	/// </summary>
	/// <remarks>
	/// A rule said once into the items is not said again: everything it can add is there already, or is left out
	/// because a rule being said still stands above it, as it would be a second time. Without that a diamond of rules —
	/// each a choice of two that call the next — is walked down every path, twice as many for each level.
	/// </remarks>
	void Lead(Node node, List<string> items, HashSet<RuleSymbol> said)
	{
		if (CountsRules)
			_refusalListSteps++;

		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
		{
			DeepStack.Run(() =>
			{
				Lead(node, items, said);

				return true;
			});

			return;
		}

		switch (node)
		{
			case Node.Literal or Node.Element when _graph.Segmented && Unjoined(node) is { } spoken:
				foreach (var one in spoken)
					Add(one);
				break;

			// Every character, written out as the class of none refused, is what the grammar calls it.
			case Node.Element when IsAny(node):
				Add("any");
				break;

			case Node.Literal or Node.Element or Node.External:
				Add(node.ToString());
				break;

			case Node.Call({ IsBuiltIn: true, Name: "eos" }, _):
				Add(EndOfSegmentSaid);
				break;

			// A rule that reads one lexeme by the name the author gave it: a publication's `with`
			// reads a clone of the rule, and `Expr_With1` appears nowhere in the grammar. So is a
			// rule that says its own refusal, a built-in but `eol`, and a call with arguments as
			// written. Any other rule is said by what can begin it: `Statement` is the words a
			// statement begins with, `eol` the line endings, and the reading of a rule that reaches
			// itself is said once.
			case Node.Call(var rule, var arguments):
				if (Seam(node))
					break;

				if (arguments.Count > 0)
					Add(node.ToString());
				else if (rule.IsBuiltIn && rule.Name != "eol" || SaysOf(rule) is not null || !_graph.Bodies.TryGetValue(rule, out var called))
					Add(rule.Declaration?.Name is { } declared ? declared : node.ToString());
				else if (ReadsOneLexeme(rule))
				{
					foreach (var one in LexemeSaid(node, rule))
						Add(one);
				}
				else if (!said.Contains(rule) && _leading.Add(rule))
				{
					said.Add(rule);
					Lead(called, items, said);
					_leading.Remove(rule);
				}

				break;

			case Node.Capture  (_, var body):    Lead(body, items, said); break;
			case Node.Construct(var body, _):    Lead(body, items, said); break;
			case Node.Atomic   (var body):       Lead(body, items, said); break;
			case Node.Marked   (var body, _):    Lead(body, items, said); break;
			case Node.Repeat   (var body, _, _): Lead(body, items, said); break;

			// A binding is said by what it binds, a count by what it repeats, and a reference
			// as written: what it matches is known only while parsing.
			case Node.Bind   (_, var body, _): Lead(body, items, said); break;
			case Node.Counted(var body, _, _): Lead(body, items, said); break;
			case Node.Same:                    Add(node.ToString()); break;

			case Node.Choice(var alternatives):
				foreach (var alternative in alternatives)
					Lead(alternative, items, said);
				break;

			// Said as a refusal of it alone says it, whatever follows the character (`?!q & any & ""`).
			case Node.Sequence when AnythingBut(node) is { } anything:
				Add(anything);
				break;

			case Node.Sequence(var parts):
				foreach (var part in parts)
				{
					if (Seam(part))
						continue;

					Lead(part, items, said);

					if (!FirstSets.Nullable(part, _graph))
						break;
				}
				break;
		}

		void Add(string item)
		{
			if (!items.Contains(item))
				items.Add(item);
		}
	}

	/// <summary>Whether a node can begin with the seam: spaces may come first, and what it wants after them.</summary>
	/// <remarks>
	/// A look around ahead of the seam says what may begin there, and the seam then begins
	/// nothing of its own.
	/// </remarks>
	bool BeginsWithSeam(Node node)
	{
		switch (node)
		{
			case Node.Capture(_, var body):     return BeginsWithSeam(body);
			case Node.Construct(var body, _):   return BeginsWithSeam(body);
			case Node.Atomic(var body):         return BeginsWithSeam(body);
			case Node.Marked(var body, _):      return BeginsWithSeam(body);
			case Node.Bind(_, var body, _):     return BeginsWithSeam(body);
			case Node.Counted(var body, _, _):  return BeginsWithSeam(body);
			case Node.Choice(var alternatives): return alternatives.Any(BeginsWithSeam);
			case Node.Sequence(var parts):
				foreach (var part in parts)
				{
					if (part is Node.Lookahead or Node.Behind)
						return false;

					if (Seam(part) || BeginsWithSeam(part))
						return true;

					if (!FirstSets.Nullable(part, _graph))
						return false;
				}

				return false;
			default:
				return Seam(node);
		}
	}

	/// <summary>
	/// A rule by the name its author gave it: a clone a publication's <c>with</c> made is called
	/// <c>Number_With1</c> inside the generator, and what the grammar says is <c>Number</c>.
	/// </summary>
	internal static string Named(RuleSymbol rule)
	{
		return rule.Declaration?.Name ?? rule.Name;
	}

	/// <summary>Whether a node is the seam a grammar's <c>trivia</c> weaves between operands.</summary>
	bool Seam(Node node)
	{
		foreach (var seam in _graph.Trivia.Values)
			if (Equals(seam, node) || seam is Node.Call(var woven, _) && node is Node.Call(var called, _) && woven == called)
				return true;

		return false;
	}

	/// <summary>Whether a node is one item, whatever it is: <c>any</c>, called or written out.</summary>
	/// <param name="segmented">
	/// Whether the grammar names <c>eos</c>, where <c>any</c> is every character but the joiner and
	/// so not one item whatever it is (<see cref="IsSegmentAny"/>); only the class written out is.
	/// </param>
	internal static bool IsAny(Node node, bool segmented = false)
	{
		return !segmented && node is Node.Call { Rule: { IsBuiltIn: true, Name: "any" } } ||
			node is Node.Element { IsNegated: true, Ranges.Count: 0, Categories.Count: 0, References.Count: 0 };
	}

	/// <summary>
	/// Whether a node is <c>any</c> in a grammar that names <c>eos</c>: every character but the
	/// joiner, so that a look refusing it holds at the end of a segment as at the end of the input.
	/// </summary>
	internal bool IsSegmentAny(Node node)
	{
		return _graph.Segmented &&
			(node is Node.Call { Rule: { IsBuiltIn: true, Name: "any" } } || node is Node.Element && Unjoined(node) is ["any"]);
	}

	/// <summary>What a refusal by <c>?!any</c> says in a grammar that names <c>eos</c>: the end of a segment.</summary>
	internal string EndOfSegmentExpected()
	{
		var name = DeclareExpected([EndOfSegmentSaid]);

		_expectedUsed.Add(name);

		return name;
	}

	/// <summary>
	/// Whether reading a node may run code of the host before it has read its first item: a
	/// guard, a condition, an external recognizer, a computed switch, a mark placed with
	/// <c>with state</c>, a call that hands arguments, or a construction of what may be empty —
	/// in the node itself or in a rule it begins with.
	/// </summary>
	/// <remarks>
	/// The reading that records tries a turn whose door is shut, as the engine does, for what
	/// refused it. The door being shut, no item of the turn is read: what runs is only what
	/// stands before the first item. Where that is code of the host, its effects would outlive
	/// the turn and could change what the quiet reading answered — so such a turn is not tried:
	/// its refusal goes unsaid, or is said from its first items where the turn was owed. Conservative: a rule is looked into once, and anything
	/// that is not plain recognition counts.
	/// </remarks>
	internal bool RunsCodeBeforeItsFirstItem(Node node)
	{
		return Leads(node, []);

		bool Leads(Node node, HashSet<RuleSymbol> seen)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Leads(node, seen));

			switch (node)
			{
				case Node.Guard or Node.Condition or Node.External or Node.Marked:
					return true;

				case Node.Choice choice:
					return choice.Selection is not null || choice.Nodes.Any(one => Leads(one, seen));

				case Node.Sequence(var parts):
					foreach (var part in parts)
					{
						if (Leads(part, seen))
							return true;

						if (!FirstSets.Nullable(part, _graph))
							return false;
					}

					return false;

				case Node.Construct(var built, _):      return FirstSets.Nullable(built, _graph) || Leads(built, seen);
				case Node.Repeat   (var body, _, _):    return Leads(body,     seen);
				case Node.Capture  (_, var captured):   return Leads(captured, seen);
				case Node.Bind     (_, var bound, _):   return Leads(bound,    seen);
				case Node.Counted  (var counted, _, _): return Leads(counted,  seen);
				case Node.Atomic   (var body):          return Leads(body,     seen);
				case Node.Lookahead(_, var looked):     return Leads(looked,   seen);

				case Node.Call(var rule, var arguments):
					return arguments.Count > 0 ||
						seen.Add(rule) && _graph.Bodies.TryGetValue(rule, out var called) && Leads(called, seen);

				default:
					return false;
			}
		}
	}

	/// <summary>
	/// Whether reading a node may look around before it has read its first item — a look ahead,
	/// a look behind, a bound text matched again — in the node itself or in a rule it begins with;
	/// or reaches anything this does not know to read nothing before that item.
	/// </summary>
	/// <remarks>
	/// A turn behind a shut door, tried for what refused it, refuses at its first item where it
	/// stands: whatever it records is recorded there, and is wiped once the furthest refusal moves
	/// on. A look before that item is the one thing that reads further — a literal inside it that
	/// finds the text ending writes that the input ran out where the look got to, and that is kept
	/// whether the look saw or not — so such a turn is tried wherever it stands (Failure.Doors), as
	/// every turn was. Conservative like <see cref="RunsCodeBeforeItsFirstItem"/>: a rule is looked
	/// into once, and anything not plainly reading nothing counts as looking.
	/// </remarks>
	internal bool LooksBeforeItsFirstItem(Node node)
	{
		return Looks(node, []);

		bool Looks(Node node, HashSet<RuleSymbol> seen)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Looks(node, seen));

			switch (node)
			{
				case Node.Element or Node.Literal or Node.Empty or Node.Glue:
					return false;

				case Node.Choice choice:
					return choice.Selection is not null || choice.Nodes.Any(one => Looks(one, seen));

				case Node.Sequence(var parts):
					foreach (var part in parts)
					{
						if (Looks(part, seen))
							return true;

						if (!FirstSets.Nullable(part, _graph))
							return false;
					}

					return false;

				case Node.Construct(var built, _):      return Looks(built,    seen);
				case Node.Repeat   (var body, _, _):    return Looks(body,     seen);
				case Node.Counted  (var counted, _, _): return Looks(counted,  seen);
				case Node.Capture  (_, var captured):   return Looks(captured, seen);
				case Node.Bind     (_, var bound, _):   return Looks(bound,    seen);
				case Node.Atomic   (var body):          return Looks(body,     seen);

				case Node.Call(var rule, var arguments):
					return arguments.Count > 0 ||
						!_graph.Bodies.TryGetValue(rule, out var called) ||
						seen.Add(rule) && Looks(called, seen);

				default:
					return true;
			}
		}
	}

	/// <summary>Whether a node is the end of the input: a look that refuses one item, whatever it is — <c>eof</c>'s body.</summary>
	internal bool IsEndOfInput(Node node)
	{
		return node is Node.Lookahead(false, var looked) && IsAny(looked, _graph.Segmented);
	}

	/// <summary>The same, as one entry: an alternative among literals has exactly one.</summary>
	internal string Display(Node node)
	{
		return string.Join(" or ", Displays(node, leading: false));
	}

	/// <summary>
	/// The kinds an element over kinds admits, its complement where it is negated, as a mask
	/// indexed by kind — slot zero is never one.
	/// </summary>
	static bool[] KindsIn(Node.Element element, int count)
	{
		var kinds = new bool[count + 1];

		foreach (var range in element.Ranges)
			for (int kind = Math.Max(1, (int)range.From); kind <= range.To && kind <= count; kind++)
				kinds[kind] = true;

		if (element.IsNegated)
			for (var kind = 1; kind <= count; kind++)
				kinds[kind] = !kinds[kind];

		return kinds;
	}

	/// <summary>What an element over kinds admits, said as <see cref="Covered(TerminalInventory, bool[])"/> says it.</summary>
	/// <remarks>
	/// Asked for every refusal a machine over kinds writes, which in T-SQL is tens of thousands
	/// of times over an inventory of a few thousand kinds, and mostly of the same few elements
	/// — every machine of a grammar asks again for what its siblings asked. So the classes and
	/// what each covers are worked out once per inventory, and so is each answer.
	/// </remarks>
	static IReadOnlyList<string> Covered(TerminalInventory inventory, Node.Element element)
	{
		var covering = _coveringOf.GetValue(inventory, static inventory => new Covering(inventory));
		var key      = new StringBuilder(element.IsNegated ? "!" : "");

		foreach (var range in element.Ranges)
			key.Append((int)range.From).Append('-').Append((int)range.To).Append(',');

		var asked = key.ToString();

		lock (covering.Answers)
			if (covering.Answers.TryGetValue(asked, out var known))
				return known;

		var said = Covered(inventory, KindsIn(element, inventory.Kinds.Count));

		lock (covering.Answers)
			covering.Answers[asked] = said;

		return said;
	}

	/// <summary>A set of kinds as the classes that fill it, and then each kind left by its own name.</summary>
	static IReadOnlyList<string> Covered(TerminalInventory inventory, bool[] kinds)
	{
		var said = new List<string>();
		var once = new HashSet<string>(StringComparer.Ordinal);
		var left = (bool[])kinds.Clone();

		// Each name once, in the order first said: a list asked whether it holds a name was a scan
		// of every name said so far for each of a few thousand kinds.
		foreach (var (pattern, covered) in _coveringOf.GetValue(inventory, static inventory => new Covering(inventory)).Classes)
			if (Within(covered, kinds) && Meets(covered, left))
			{
				if (once.Add(Named(pattern)))
					said.Add(Named(pattern));

				foreach (var kind in covered)
					left[kind] = false;
			}

		for (var kind = 1; kind < left.Length; kind++)
			if (left[kind] && Said(inventory, kind) is var name && once.Add(name))
				said.Add(name);

		return said;

		static bool Within(int[] covered, bool[] mask)
		{
			foreach (var kind in covered)
				if (kind >= mask.Length || !mask[kind])
					return false;

			return true;
		}

		static bool Meets(int[] covered, bool[] mask)
		{
			foreach (var kind in covered)
				if (kind < mask.Length && mask[kind])
					return true;

			return false;
		}
	}

	/// <summary>What one inventory's kinds are said as, kept beside the inventory.</summary>
	sealed class Covering(TerminalInventory inventory)
	{
		/// <summary>
		/// Every class that covers some kind, with the kinds it covers in ascending order, the
		/// widest class first and classes of one width in the order the inventory has them.
		/// </summary>
		public readonly IReadOnlyList<(TerminalInventory.Pattern.Class Pattern, int[] Kinds)> Classes =
		[
			.. inventory.Patterns
				.OfType<TerminalInventory.Pattern.Class>()
				.Select(pattern => (Pattern: pattern, Kinds: Numbers(inventory.KindsOf(pattern))))
				.Where(one => one.Kinds.Length > 0)
				.OrderByDescending(one => one.Kinds.Length),
		];

		/// <summary>Each element's answer, by its ranges and whether it is negated.</summary>
		public readonly Dictionary<string, IReadOnlyList<string>> Answers = new(StringComparer.Ordinal);
	}

	static readonly ConditionalWeakTable<TerminalInventory, Covering> _coveringOf = new();

	/// <summary>A list of what was expected, as the items of the array that declares it.</summary>
	static readonly ConditionalWeakTable<IReadOnlyList<string>, string> _itemsOf = new();

	/// <summary>Every kind in some runs of them, once each and ascending.</summary>
	static int[] Numbers(IReadOnlyList<TerminalInventory.Group> runs)
	{
		var numbers = new SortedSet<int>();

		foreach (var run in runs)
			for (var kind = run.From; kind <= run.To; kind++)
				numbers.Add(kind);

		return [.. numbers];
	}

	/// <summary>
	/// One kind by what it was made for: the literal whose kind it is where there is one — a
	/// keyword is also a word, and the keyword is what the grammar asked for — and the class
	/// where there is not.
	/// </summary>
	static string Said(TerminalInventory inventory, int kind)
	{
		if (kind < 1 || kind > inventory.Kinds.Count)
			return CharRange.Quote((char)kind);

		var matched = inventory.Kinds[kind - 1].Matched;

		return (matched.FirstOrDefault(one => one is not TerminalInventory.Pattern.Class) ?? matched.FirstOrDefault())
			is { } pattern ? Named(pattern) : CharRange.Quote((char)kind);
	}

	/// <summary>A pattern as the grammar wrote it: a literal as itself, a class by its rule's declared name.</summary>
	/// <remarks>
	/// The declared name and not the rule's own: a specialization is a clone, called
	/// <c>UnsignedLong_Hex</c> inside the generator, and what the author wrote is
	/// <c>UnsignedLong</c> — the same leak a publication's <c>Lambda_With1</c> once was.
	/// </remarks>
	static string Named(TerminalInventory.Pattern pattern)
	{
		return pattern is TerminalInventory.Pattern.Class @class
			? @class.Rule.OnFail ?? @class.Rule.Declaration?.Name ?? @class.Rule.Name
			: pattern.ToString();
	}

	/// <summary>
	/// What a refusal of this rule says: what it declared, or what a rule that collapsed into
	/// it left behind (§4's <c>on fail</c>).
	/// </summary>
	internal string? SaysOf(RuleSymbol rule)
	{
		return rule.OnFail ?? (_graph.Says.TryGetValue(rule, out var said) ? said : null);
	}

	/// <summary>What a rule's <c>on fail</c> says, marked as the whole answer (§4, §7.5).</summary>
	/// <remarks>
	/// One item like any other, so that the furthest position, the ties and the sets a later
	/// failure drops all go on working as they do — and marked with a character a grammar
	/// cannot write, which is how <c>Match&lt;T&gt;.Error</c> tells it from what could have
	/// stood here and hands it back alone.
	/// </remarks>
	internal static string Spoken(string message)
	{
		return "\u0000" + message;
	}

	/// <summary>A guard that said no, as a refusal names it: the guard as the grammar writes it, marked.</summary>
	/// <remarks>
	/// <para>
	/// A guard that refused at the furthest place was recorded there naming nothing, and where
	/// nothing else was named there the message was the one for nothing at all — "Expected more
	/// input." at the end of a line that was all there, its last field refused by a <c>when</c>.
	/// So the guard is one item like any other, and the furthest position, the ties and the sets a
	/// later failure drops go on working as they do.
	/// </para>
	/// <para>
	/// It is marked with a character a grammar cannot write, because it is the weakest thing that
	/// can be said at a place: where anything else is named there, that is what would have fit,
	/// and <c>Match&lt;T&gt;.Error</c> leaves the guard out (<c>Unguarded_DotGram</c>); only where
	/// nothing else is does it say that the guard said no. Its C# is written on one line, for a
	/// message that is one.
	/// </para>
	/// <para>
	/// A guard written with its own <c>on fail "…"</c> is said by those words instead, marked twice:
	/// the guard's mark, and after it a rule's own words' (<see cref="Spoken"/>), which
	/// <c>Unguarded_DotGram</c> hands back as the whole answer where only guards stood.
	/// </para>
	/// </remarks>
	internal static string Guarded(Node.Guard guard)
	{
		return guard.OnFail is { } said ? "\u0002\u0000" + said : "\u0002when @" + OneLine(guard.Written ?? guard.Text);
	}

	/// <summary>
	/// C# on one line: each run of whitespace between tokens said as one space, and what a string or
	/// a character literal holds left as it is written — a regular, a verbatim, an interpolated or a
	/// raw one.
	/// </summary>
	/// <remarks>
	/// Lexical only, as far as a message needs: an interpolated string is read to its closing quote
	/// with its holes inside it, braces counted, so a literal inside a hole is part of it.
	/// </remarks>
	internal static string OneLine(string text)
	{
		var said  = new StringBuilder(text.Length);
		var space = false;
		var at    = 0;

		while (at < text.Length)
		{
			var character = text[at];

			if (char.IsWhiteSpace(character))
			{
				space = said.Length > 0;
				at++;

				continue;
			}

			if (space)
			{
				said.Append(' ');
				space = false;
			}

			var end = LiteralEnd(text, at);

			said.Append(text, at, end - at);
			at = end;
		}

		return said.ToString();
	}

	/// <summary>Where the literal that begins at <paramref name="at"/> ends, or the next character where none begins there.</summary>
	static int LiteralEnd(string text, int at)
	{
		var prefix = at;

		while (prefix < text.Length && text[prefix] is '$' or '@')
			prefix++;

		if (prefix >= text.Length || text[prefix] is not ('"' or '\''))
			return at + 1;

		var verbatim = text.IndexOf('@', at, prefix - at) >= 0;
		var holes    = text.IndexOf('$', at, prefix - at) >= 0;

		// A raw string: three quotes or more, closed by as many.
		if (text[prefix] == '"' && prefix + 2 < text.Length && text[prefix + 1] == '"' && text[prefix + 2] == '"')
		{
			var quotes = 0;

			while (prefix + quotes < text.Length && text[prefix + quotes] == '"')
				quotes++;

			var close = text.IndexOf(new string('"', quotes), prefix + quotes, StringComparison.Ordinal);

			return close < 0 ? text.Length : close + quotes;
		}

		var quote = text[prefix];
		var depth = 0;

		for (var i = prefix + 1; i < text.Length; i++)
		{
			var one = text[i];

			if (holes && one == '{')
			{
				if (i + 1 < text.Length && text[i + 1] == '{' && depth == 0)
					i++;
				else
					depth++;
			}
			else if (holes && one == '}' && depth > 0)
				depth--;
			else if (depth > 0)
				continue;
			else if (!verbatim && one == '\\')
				i++;
			else if (one == quote)
			{
				if (verbatim && i + 1 < text.Length && text[i + 1] == quote)
					i++;
				else
					return i + 1;
			}
		}

		return text.Length;
	}

	string DeclareExpected(IReadOnlyList<string> display)
	{
		// Written out once per list: an answer kept by `Covered` is the same list every time it
		// is asked for, and in T-SQL some of them name every keyword there is.
		var items = _itemsOf.GetValue(display, static display => string.Join(", ", display.Select(d => $"\"{EscapeExpected(Said(d))}\"")));

		// The same set asked for twice is the same array. Two terminals that accept the
		// same thing are commonplace — a rule called from two places, a character class
		// written out in two alternatives — and each used to get a field of its own.
		if (_ledgerUse == LedgerUse.Printing)
			return Ledgered(items);

		if (_expectedByItems.TryGetValue(items, out var already))
			return Noted(items, already);

		// Settled ahead of printing: noted, and numbered where the machine is printed.
		if (_pendingSets is not null)
		{
			if (_pendingByItems!.TryGetValue(items, out var noted))
				return noted;

			var pending = ExpectedSets.Call(PendingNumbers + _pendingSets.Count);

			_pendingSets.Add((display, pending));
			_pendingByItems[items] = pending;

			return pending;
		}

		// Numbered by the list this machine looks sets up in, which sibling machines share and
		// a machine of its own does not: the same items in two lists are two numbers, and so
		// two arrays at run time, as they were two fields before (ExpectedSets). Built where a
		// refusal first asks for it, not by the type's initializer: only the recording reading
		// of a refused input reads a set, and a grammar read over kinds has a thousand of them,
		// hundreds naming every keyword, which the first call of any parse paid for in the
		// initializer's JIT (D17).
		if (_settings.ExpectedTables is null || !_settings.ExpectedTables.TryGetValue(items, out var id))
		{
			id = _expectedSets.Add([.. display.Select(static d => EscapeExpected(Said(d)))]);
			_settings.ExpectedTables?.Add(items, id);
		}

		var call = ExpectedSets.Call(id);

		_expectedByItems[items] = call;

		return Noted(items, call);
	}

	/// <summary>
	/// A set's call, held in the ledger with its number where the readers are settled ahead (<see cref="CSharpLedger.Sets"/>);
	/// a set still held unnumbered is held once it is numbered (<see cref="NumberPendingSets"/>).
	/// </summary>
	string Noted(string items, string call)
	{
		if (_ledgerUse == LedgerUse.Filling && ExpectedSets.TryId(call, out var id) && id < PendingNumbers)
			Ledger.RecordSet(items, id);

		return call;
	}

	/// <summary>A set's call as the readers print it: by the number the ledger holds, which the list gave it.</summary>
	string Ledgered(string items)
	{
		var call = ExpectedSets.Call(Ledger.SetOf(items));

		if (!_expectedByItems.TryGetValue(items, out var listed) || listed != call)
			throw new InvalidOperationException($"The ledger numbers a set as {call}, and the list the machine looks it up in as {listed ?? "nothing"}.");

		return call;
	}

	/// <summary>
	/// The set named where <paramref name="condition"/> holds, <paramref name="whenTrue"/>, or
	/// where it does not, <paramref name="whenFalse"/>: one call, with the number chosen.
	/// </summary>
	internal static string ExpectedEither(string condition, string whenTrue, string whenFalse)
	{
		return ExpectedSets.TryId(whenTrue, out var first) && ExpectedSets.TryId(whenFalse, out var second)
			? $"{ExpectedSets.Accessor}({condition} ? {first} : {second})"
			: $"{condition} ? {whenTrue} : {whenFalse}";
	}

	/// <summary>
	/// The set a whole reading refuses with where input is left after what it read: the end of
	/// the input, which is what it wanted there.
	/// </summary>
	/// <remarks>
	/// Without it the refusal there said nothing, and where nothing else was recorded at that place
	/// the message fell back to "does not match" for input that had matched, and only went on.
	/// </remarks>
	internal string EndOfInputExpected()
	{
		var name = DeclareExpected([EndOfInputSaid]);

		_expectedUsed.Add(name);

		return name;
	}

	/// <summary>How a refusal says the end of the input: <c>eof</c> is the grammar's word for it, not a reader's.</summary>
	const string EndOfInputSaid = "end of input";

	/// <summary>How a refusal says the end of a segment, which a grammar that names <c>eos</c> reads as the joiner.</summary>
	const string EndOfSegmentSaid = "end of segment";

	/// <summary>
	/// What a literal or a class is said as in a grammar that names <c>eos</c>, where it holds the
	/// joiner (GrammarNormalizer.Joiner); null where it does not. The joiner is the end of a
	/// segment and no character: <c>eos</c>'s own literal is said as that, a class that takes it is
	/// said as the rest of it and the end of a segment, and one that refuses it as though it were
	/// not there, which is how the grammar wrote it.
	/// </summary>
	static IReadOnlyList<string>? Unjoined(Node node)
	{
		const char joiner = GrammarNormalizer.Joiner;

		switch (node)
		{
			case Node.Literal(var text) when text.Length == 1 && text[0] == joiner:
				return [EndOfSegmentSaid];

			case Node.Element element when element.Ranges.Any(static range => range.From <= joiner && joiner <= range.To):
			{
				var ranges = new List<CharRange>();

				foreach (var range in element.Ranges)
					if (range.From > joiner || range.To < joiner)
						ranges.Add(range);
					else if (range.To > joiner)
						ranges.Add(new CharRange((char)(joiner + 1), range.To));

				var rest = element with { Ranges = ranges };

				// `any`, which refuses the end of a segment and nothing else.
				if (element.IsNegated)
					return ranges.Count == 0 && element.Categories.Count == 0 && element.References.Count == 0
						? ["any"]
						: [rest.ToString()];

				if (element.Categories.Count == 0 && element.References.Count == 0 && AllButJoiner(ranges))
					return ["any", EndOfSegmentSaid];

				return ranges.Count > 0 || element.Categories.Count > 0 || element.References.Count > 0
					? [rest.ToString(), EndOfSegmentSaid]
					: [EndOfSegmentSaid];
			}

			// Every character there is, which is what can begin `any` there.
			case Node.Element { IsNegated: false, Categories.Count: 0, References.Count: 0 } element when AllButJoiner(element.Ranges):
				return ["any"];

			default:
				return null;
		}
	}

	/// <summary>Whether ranges cover every character but the joiner, the first.</summary>
	static bool AllButJoiner(IReadOnlyList<CharRange> ranges)
	{
		var reached = (int)GrammarNormalizer.Joiner;

		foreach (var range in ranges.OrderBy(static range => range.From))
		{
			if (range.From > reached + 1)
				return false;

			reached = Math.Max(reached, range.To);
		}

		return reached == char.MaxValue;
	}

	/// <summary>
	/// A node printed whole, as a grammar that names <c>eos</c> wrote it: the joiner its lowering put
	/// into <c>any</c>, into the negated classes and before a class that calls a predicate left out
	/// again, and the joiner <c>eos</c> reads written <c>eos</c>. No author's literal or class holds it
	/// (GRAM4047), so what holds it here is the generator's.
	/// </summary>
	static string Unjoined(string said)
	{
		var made = said
			.Replace("?!'\0' & ", "")
			.Replace("[^ '\0']", "any")
			.Replace("[^ '\0' | ", "[^ ")
			.Replace("'\0'..", "'\u0001'..");

		return made.Replace("'\0'", "eos");
	}

	/// <summary>One item of what was expected, as a refusal says it.</summary>
	/// <remarks>
	/// A character a message cannot show is written as the grammar writes it: a literal of more
	/// than one character is printed as it stands (<c>"\r\n"</c> in <c>eol</c>), and a line break
	/// inside a message broke the message in two. A rule's own words (<see cref="Spoken"/>) are
	/// the author's, and pass as they are, mark included.
	/// </remarks>
	static string Said(string display)
	{
		if (display == "eof")
			return EndOfInputSaid;

		if (display.StartsWith("\u0000", StringComparison.Ordinal) || display.StartsWith("\u0002", StringComparison.Ordinal) ||
			!display.Any(static character => character < ' '))
			return display;

		var said = new StringBuilder(display.Length + 4);

		foreach (var character in display)
			said.Append(character switch
			{
				'\r'  => "\\r",
				'\n'  => "\\n",
				'\t'  => "\\t",
				< ' ' => "\\u" + ((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture),
				_ => character.ToString(),
			});

		return said.ToString();
	}

	/// <summary>
	/// Wider than <see cref="Escape"/>: this embeds <see cref="Node.ToString"/> output —
	/// arbitrary grammar text — rather than a rule name, and needs the same per-character
	/// care <see cref="CSharpEmitter.Char"/> already takes for a matched character, not
	/// just <c>\</c>/<c>"</c>. A multi-character <see cref="Node.Literal"/> does not
	/// escape control characters the way a single one does through
	/// <see cref="CharRange.Quote"/>, and even a single one only escapes the common
	/// cases — U+2028 LINE SEPARATOR, "legal in a grammar, not in C# source"
	/// (<c>SemanticTests.cs</c>'s own words for it), is one of the characters C# itself
	/// treats as a newline inside a string literal and would otherwise break the file
	/// this lands in.
	/// </summary>
	/// <summary>An item of what was expected as a refusal says it, escaped for a string literal (<see cref="SaidTables"/>).</summary>
	internal static string SaidItem(string display)
	{
		return EscapeExpected(Said(display));
	}

	static string EscapeExpected(string value)
	{
		// Almost everything expected is a rule's name or a keyword, which needs nothing
		// escaped, and is handed back as it is rather than copied a character at a time.
		var plain = true;

		foreach (var character in value)
			if (character is < ' ' or > '~' or '\\' or '"')
			{
				plain = false;

				break;
			}

		if (plain)
			return value;

		var text = new StringBuilder(value.Length);

		foreach (var character in value)
		{
			if (character is >= ' ' and <= '~' and not '\\' and not '"')
			{
				text.Append(character);

				continue;
			}

			text.Append(character switch
			{
				'\\' => "\\\\",
				'"'  => "\\\"",
				'\0' => "\\0",
				'\a' => "\\a",
				'\b' => "\\b",
				'\f' => "\\f",
				'\n' => "\\n",
				'\r' => "\\r",
				'\t' => "\\t",
				'\v' => "\\v",
				_    => $"\\u{(int)character:X4}",
			});
		}

		return text.ToString();
	}

	/// <summary>
	/// A failure that names what would have fit — a terminal test's own `goto`, with
	/// `expected` set right before it so <c>Fail:</c> knows what to blame this on.
	/// </summary>
	void EmitTerminalFailure(Writer writer, int fail, string arrayName)
	{
		_expectedUsed.Add(arrayName);

		// Inside the trivia, and what it calls, a refusal is recorded only where the input ran out
		// (§7.5): elsewhere it goes to Fail: with the sentinel, and the parse answers from the rule
		// after the trivia, as the direct reader's Refusal answers.
		if (_seamRule && !_lowering && Sentinel is not null)
			writer.Line($"expected = {Recorded("p")} ? {arrayName} : {Sentinel};");
		else
			writer.Line($"expected = {arrayName};");

		writer.Line($"goto {Label(writer, fail)};");
	}

	/// <summary>Whether a node of the seam — the trivia's body, or that of a rule it reaches — is being compiled (<see cref="Compile"/>, <see cref="EmitTerminalFailure"/>).</summary>
	bool _seamRule;

	/// <summary>Whether the node of the seam being compiled is one of a rule the grammar calls too (<see cref="Shared"/>), read as the call stands.</summary>
	bool _sharedSeam;

	/// <summary>
	/// Whether a refusal at <paramref name="at"/> inside the seam is recorded: where the input ran out
	/// (§7.5), or, in a rule the grammar calls too, where the reading is not inside the trivia at all.
	/// </summary>
	string Recorded(string at)
	{
		return _sharedSeam ? $"(seaming == 0 || {RanOut(at)})" : RanOut(at);
	}

	/// <summary>The rules the trivia reaches that the grammar reaches too, by calls that do not pass through the trivia: read as each call stands.</summary>
	internal HashSet<RuleSymbol> Shared => _shared ??= SharedRules();

	HashSet<RuleSymbol>? _shared;

	/// <summary>The item the `~` being compiled joins, where it stands before one in a sequence (<see cref="Unglued"/>).</summary>
	Node? _glued;

	/// <summary>
	/// What a `~` over kinds refuses on, or null where it refuses nowhere: the token at the position does not begin
	/// where the one before it ended — and, where the item the `~` joins can read nothing, it is a token that item
	/// could begin with.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Over characters, an item after a `~` that can read nothing meets the trivia where any stands, reads nothing
	/// there, and the seam after it lets what follows stand apart: §4.5's <c>Std.Digits ~ ('.' ~ Std.Digits)?</c>
	/// reads <c>1 ;</c>. Over kinds the trivia was skipped before the tokens were made, so the token at the position
	/// is the next one whatever reads it, and asked of every token, the `~` refused the space before the <c>;</c>,
	/// which the optional part never reached for. A token the item cannot begin with is read by what follows it, and
	/// is not the `~`'s to ask about.
	/// </para>
	/// <para>
	/// A token apart that the item could begin with is still refused. Over characters the item would read nothing
	/// there and leave the token to what follows; that differs only where what follows can read the same token after
	/// a space, which a `~` written to keep the two together is seldom followed by.
	/// </para>
	/// <para>
	/// An item that looks at the text without reading it — a lookahead, a look behind, the host — sees the trivia
	/// over characters, so of such an item every token apart is asked, as before.
	/// </para>
	/// </remarks>
	internal string? Unglued(Node? glued)
	{
		const string Apart = "p > 0 && p < text.Length && parserStarts[p - 1] + parserLengths[p - 1] != parserStarts[p]";

		if (glued is null || !FirstSets.Nullable(glued, _graph) || Looks(glued, []))
			return Apart;

		var first = FirstSets.Of(glued, _graph);

		if (first.Nothing)
			return null;

		if (first.Anything || first.Ranges.Count == 0)
			return Apart;

		var begins = first.Ranges.Select(static range => range.IsSingle
			? $"text[p] == {CSharpEmitter.Char(range.From)}"
			: $"(text[p] >= {CSharpEmitter.Char(range.From)} && text[p] <= {CSharpEmitter.Char(range.To)})");

		return $"{Apart} && ({string.Join(" || ", begins)})";
	}

	/// <summary>Whether a node, or a rule it calls, looks at the text without reading it (<see cref="Unglued"/>).</summary>
	bool Looks(Node node, HashSet<RuleSymbol> inside)
	{
		// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
		if (DeepStack.Low)
			return DeepStack.Run(static state => state.Machine.Looks(state.Node, state.Inside), (Machine: this, Node: node, Inside: inside));

		if (node is Node.Lookahead or Node.Behind or Node.External)
			return true;

		if (node is Node.Call(var called, _) && inside.Add(called) && _graph.Bodies.TryGetValue(called, out var body) &&
			Looks(body, inside))
		{
			return true;
		}

		foreach (var child in node.Children)
		{
			if (Looks(child, inside))
				return true;
		}

		return false;
	}

	/// <summary>Whether a reading counts how many readings of the trivia it is inside: only where a rule is shared (<see cref="Shared"/>).</summary>
	internal bool CountsSeam => Tag != MachineTag.Seam && Shared.Count > 0;

	/// <summary>The rules the trivia of each namespace is: what a reading enters the seam by.</summary>
	HashSet<RuleSymbol> SeamRoots => _seamRoots ??= new HashSet<RuleSymbol>(_graph.Trivia.Values.OfType<Node.Call>().Select(static call => call.Rule));

	HashSet<RuleSymbol>? _seamRoots;

	HashSet<RuleSymbol> SharedRules()
	{
		var main    = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>();

		// The grammar reads every rule the seam does not reach, and every published one, which a
		// reading enters for the grammar whether or not the trivia reaches it too.
		foreach (var rule in _graph.Bodies.Keys.Concat(_graph.Publications.Select(static publication => publication.Rule)))
			if ((!SeamReached.Contains(rule) || _graph.Publications.Any(publication => publication.Rule.Equals(rule))) && main.Add(rule))
				pending.Push(rule);

		while (pending.Count > 0)
			if (_graph.Bodies.TryGetValue(pending.Pop(), out var body))
				foreach (var node in NodeWalk.Descendants(body))
					if (node is Node.Call(var called, _) && !SeamRoots.Contains(called) && main.Add(called))
						pending.Push(called);

		return new HashSet<RuleSymbol>(SeamReached.Where(main.Contains));
	}

	/// <summary>Whether a node stands in the body of a rule the trivia and the grammar both call.</summary>
	bool SharedNode(Node node)
	{
		return (_sharedNodes ??= NodeWalk.ByIdentity(Shared.Where(_graph.Bodies.ContainsKey).SelectMany(rule => NodeWalk.Descendants(_graph.Bodies[rule])))).Contains(node);
	}

	HashSet<Node>? _sharedNodes;

	/// <summary>Whether the input ran out at <paramref name="at"/>: the end of the text, or a literal there that marked it.</summary>
	string RanOut(string at)
	{
		// Tested as every end is (Ran): where a window feeds the machine, the test says that the reading ran out.
		return $"({Past(at)} || failure.OutOfInput > {at})";
	}

	/// <summary>
	/// A failure that is not a terminal test — a binding-power guard, a `when`, an
	/// external recognizer, leftover input, and the rest of the "clear" sites this
	/// mechanism has to account for. Must clear `expected` rather than leave whatever the
	/// last terminal test set: `Fail:` cannot otherwise tell a stale value from one that
	/// belongs to this failure.
	/// </summary>
	void EmitFailure(Writer writer, int fail)
	{
		writer.Line(Cleared());
		writer.Line($"goto {Label(writer, fail)};");
	}

	/// <summary>
	/// What a guard that said no leaves for <c>Fail:</c> to record: the guard itself, named as
	/// <see cref="Guarded"/> names it, and inside the trivia as a terminal there is
	/// (<see cref="EmitTerminalFailure"/>) — recorded where the input ran out, the sentinel
	/// elsewhere — as the methods' <c>Refusal</c> records it.
	/// </summary>
	/// <remarks>
	/// Inside a decision of tails that read nothing (<see cref="CompileAtomic"/>) a refused guard falls
	/// to the tail behind it and not to <c>Fail:</c>, and what it left there was written over by the
	/// next: of two guards that said no at one place only the last was said, where the methods say
	/// both, and the first. So there it is recorded where it refused, as <c>Fail:</c> records it.
	/// </remarks>
	string GuardCleared(Node.Guard guard)
	{
		var set     = GuardRefusal(guard);
		var cleared = _seamRule && !_lowering && Sentinel is not null
			? $"expected = {Recorded("p")} ? {set} : {Sentinel};"
			: $"expected = {set};";

		if (_fail == Fail || _lowering)
			return cleared;

		var recording = Quiets ? "lookahead < 0 && !failure.Quiet" : "lookahead < 0";
		var furthest  = KeepsDoors
			? "{ failure.Position = p; if (!failure.Quiet) { failure.Expected = expected; failure.ExpectedMore?.Clear(); } }"
			: "{ failure.Position = p; failure.Expected = expected; failure.ExpectedMore?.Clear(); }";

		return cleared +
			$" if ({(KeepsDoors ? "lookahead < 0" : recording)} && p > failure.Position) {furthest}" +
			$" else if ({recording} && p == failure.Position && expected != null) Tie_DotGram(ref failure, expected);";
	}

	/// <summary>The set a guard that said no is recorded with, declared once per guard text.</summary>
	internal string GuardRefusal(Node.Guard guard)
	{
		var name = DeclareExpected([Guarded(guard)]);

		_expectedUsed.Add(name);

		return name;
	}

	/// <summary>
	/// The statement that clears <c>expected</c> for a failure that is not a terminal test
	/// (<see cref="EmitFailure"/>): a guard, an external recognizer, a binding-power ceiling.
	/// Inside the trivia it is the sentinel where the input has not run out (§7.5), as
	/// <see cref="EmitTerminalFailure"/> takes it: the parse answers from the rule after the trivia.
	/// </summary>
	string Cleared()
	{
		return _seamRule && !_lowering && Sentinel is not null
			? $"expected = {Recorded("p")} ? null : {Sentinel};"
			: "expected = null;";
	}

	void PushRepeatExit(Writer writer, int exit)
	{
		writer.Line(
			$"entries.Add(new ParserEntry(ParserEntry.Choice, {Resuming(writer, exit)}, p, call, atomic, repeat, lookahead, 0{KeptPower}));");
	}

	static string Label(int state)
	{
		return state switch
		{
			Return => "Return",
			Accept => "Accept",
			Fail   => "Fail",
			_      => "S" + state,
		};
	}
}
