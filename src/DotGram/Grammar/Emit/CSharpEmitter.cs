using System;
using System.Security.Cryptography;
using System.Text;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Model;
using DotGram.Grammar.Parsing;
using DotGram.Grammar.Plan;

namespace DotGram.Grammar.Emit;

/// <summary>
/// Turns a recognition graph into C#.
/// </summary>
/// <remarks>
/// <para>
/// One machine per published rule — `parse R` and `find R` share one, two publications of
/// different rules get one each — and their recognizers are thin entry wrappers selecting a
/// label and the expected result. Every recognizer has the same external shape: take the
/// input and a position and return the new position or -1. Not every publication reaches a
/// machine at all: one needing none of the three things the arena is for is rendered as an
/// ordinary method instead (<see cref="Machine.CanLower"/>, <c>Machine.Flat.cs</c>).
/// </para>
/// <para>
/// What this file is responsible for is everything around the machines — the published
/// methods, the result types, the factories a <c>=&gt;</c> becomes, the support types
/// shared with the machines, and the layout of the file they all go in. The machines
/// themselves are compiled by <see cref="Machine"/>.
/// </para>
/// <para>
/// The text produced here is compiled in the consumer's project, which is a different
/// set of rules from this assembly's own: see .claude/rules/emitted-code.md.
/// </para>
/// </remarks>
static partial class CSharpEmitter
{
	/// <param name="graph">The normalized grammar.</param>
	/// <param name="className">
	/// The partial class the generated members go into. A nested host is named by its
	/// chain — <c>Outer.Inner</c> — and written back out nested.
	/// </param>
	/// <param name="namespace">Its namespace, or null for the global one.</param>
	/// <param name="lines">
	/// Where the grammar's own C# came from, for the <c>#line</c> directives of §7.6. Null
	/// emits none, which is right for a caller with no file to point at.
	/// </param>
	/// <summary>
	/// The hint for every choice the shared-recursion analysis found at the levels where a nest is
	/// read once per alternative (GRAM4054, information): whether the readers of this file remember
	/// the recursion's successes and read the nest once, and the rewrite that reads the shared text
	/// once and needs no memo.
	/// </summary>
	/// <remarks>
	/// Said here and not where the analysis ran, because only a machine knows whether it remembers:
	/// over characters, on the tape, in a trace build and for a rule that names its context nothing
	/// is remembered, and then the hint says that the nest costs its depth's power and the rewrite
	/// is the remedy rather than the faster way.
	/// </remarks>
	static void SharedRecursionTold(
		RecognitionGraph graph, IReadOnlyList<SharedRecursion.Pair> shared, List<Compiled> machines, ICollection<GramDiagnostic> diagnostics)
	{
		foreach (var pair in shared)
		{
			if (pair.Level < SharedRecursion.Remembered)
				continue;

			IReadOnlyList<RuleSymbol>? kept = null;
			string?           why  = null;

			foreach (var compiled in machines)
			{
				if (!compiled.Direct)
					continue;

				if (compiled.Machine.KeptFor(pair) is { Count: > 0 } remembered)
				{
					kept = remembered;

					break;
				}

				why ??= compiled.Machine.WhyNotKept(pair.Cycle);
			}

			var names = kept is null
				? ""
				: string.Join(", ", kept.Select(rule => "'" + graph.Origin(rule).Name + "'").Distinct());

			var shape = pair.Shape switch
			{
				"?"  => $"reads its optional (alternative {pair.First}) and what follows it (alternative {pair.Second})",
				"*"  => $"reads a turn of its repetition (alternative {pair.First}) and what follows the repetition (alternative {pair.Second})",
				"?=" => $"reads its lookahead (alternative {pair.First}) and then what follows it (alternative {pair.Second})",
				_    => $"tries its alternatives {pair.First} and {pair.Second} in turn",
			};

			var guarded = pair.Guarded
				? " A 'when' on the way may tell the two apart, which the analysis does not read."
				: "";

			var remedy =
				"factor the prefix the alternatives share ('A & (X | Y)'), read a bracket's content in one rule and " +
				"tell what it was by a 'switch' on it, or read the value and then its tail (docs/syntax.md §4.7).";

			var message = kept is not null
				? $"'{pair.Rule.Name}' {shape}, and after {pair.Witness} both read the same text through the recursion " +
				  "the rule stands in before the first can be refused: a nest of that text would be read once per " +
				  $"alternative at every level, doubling with the depth. The parser remembers where {names} {(kept.Count > 1 ? "succeed" : "succeeds")}, " +
				  $"which both alternatives enter at the same token, and reads every level {(pair.Shape == "?=" ? "once inside the look and once after it" : "once")}, at a store at each success of " +
				  $"{(kept.Count > 1 ? "those rules" : "that rule")} inside the earlier alternative and 8 bytes a token for {(kept.Count > 1 ? "each" : "it")}. " +
				  "Written to read the shared text once it would need no memo: " + remedy + guarded
				: $"'{pair.Rule.Name}' {shape}, and after {pair.Witness} both read the same text through the recursion " +
				  "the rule stands in before the first can be refused: a nest of that text is read once per " +
				  $"alternative at every level, doubling with the depth, and the parser cannot remember the recursion's successes here ({why ?? "no reader of this file reads the rule"}). " +
				  "Write the alternatives to read the shared text once: " + remedy + guarded;

			diagnostics.Add(new GramDiagnostic(
				GramCompiler.SharedRecursions,
				message,
				pair.Rule.Declaration?.At.Position ?? 0,
				pair.Rule.Declaration?.At.Length ?? 0,
				GramSeverity.Info));
		}
	}

	/// <summary>
	/// Every method of the finished file held against the size the JIT stops optimizing at.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Over the text, because the text is what every rendering produces and the estimate is
	/// textual anyway — a detector inside one rendering measures that rendering's own
	/// bookkeeping and misses the next one, which is how the first version of this warned
	/// about nothing. A local function is a method of its own to the JIT and is measured as
	/// one here: a header at deeper indent ends the enclosing method's stretch, which is
	/// exactly how the JIT sees it too.
	/// </para>
	/// <para>
	/// A warning, not an error: the parser is correct and merely compiled the way a method
	/// is on its first call, several times slower. The message carries the numbers the
	/// generator acted under, because the remedy is chosen against them.
	/// </para>
	/// </remarks>
	static void Oversee(string file, RuleSymbol? anchor, ICollection<GramDiagnostic>? diagnostics)
	{
		if (diagnostics is null)
			return;

		var name         = default(string);
		var bodyStart    = 0;
		var cancellation = Ambient.Current.Cancellation;

		// Inspect slices of the emitted file. Splitting every line and rebuilding each
		// method body duplicates a large fraction of the SQL output just for warnings.
		for (var at = 0; at <= file.Length;)
		{
			cancellation.ThrowIfCancellationRequested();

			var end = file.IndexOf('\n', at);

			if (end < 0)
				end = file.Length;

			var header = MethodHeader(file, at, end);

			if (header is not null)
			{
				Warn(at);
				name = header;
				bodyStart = end < file.Length ? end + 1 : end;
			}

			if (end == file.Length)
				break;

			at = end + 1;
		}

		Warn(file.Length);

		void Warn(int end)
		{
			if (name is not null && Machine.Branches(file, bodyStart, end) is var cost && cost > 2000)
			{
				var at = anchor?.Declaration?.At ?? default;

				diagnostics.Add(new GramDiagnostic(
					Machine.Unoptimized,
					$"The generated method '{name}' is estimated at {cost} basic blocks; " +
					"past about 2000, the JIT compiles a method without optimization and " +
					"this one will run several times slower than it needs to. The " +
					"generator divides what it can under a budget of 1500 per method; " +
					"what is left this large cannot be divided — usually one rule or one " +
					"alternative whose compiled body is over the budget by itself. " +
					"Splitting that rule restores optimization.",
					at.Position, at.Length, GramSeverity.Warning));
			}
		}
	}

	/// <summary>The name a line declares a method or local function under, if it does.</summary>
	static string? MethodHeader(string text, int start, int end)
	{
		while (start < end && char.IsWhiteSpace(text[start]))
			start++;

		foreach (var opening in Openings)
		{
			if (end - start < opening.Length ||
				string.CompareOrdinal(text, start, opening, 0, opening.Length) != 0)
			{
				continue;
			}

			// The name is the word before the parameters, whatever stands between it and the
			// opening: `public static bool Try…(` names a method as `public int Read…(` does,
			// and a header not recognized is a body counted into the method before it — which is
			// how a publication's own methods came to be measured as part of the support type
			// above them.
			var first = start + opening.Length;
			var opens = text.IndexOf('(', first);

			if (opens < 0 || opens >= end)
				continue;

			// An assignment before them makes it a field holding something, not a method.
			if (text.IndexOf('=', first, opens - first) >= 0)
				continue;

			var at = opens;

			while (at > first && (char.IsLetterOrDigit(text[at - 1]) || text[at - 1] == '_'))
				at--;

			if (at < opens)
				return text.Substring(at, opens - at);
		}

		return null;
	}

	static readonly string[] Openings =
	[
		"static int ", "static bool ", "static void ", "static string ",
		// The lexer's and the expectation tables' own: a header not listed is a body counted
		// into the method before it, and the warning named that method.
		"static Tokens_DotGram ", "static string[] ",
		"internal static int ", "internal static bool ", "internal static void ",
		"public static ", "private static ",
		// The reader's members, and the reader's own constructor.
		"public int ", "internal ",
		"int ", "bool ", "void ",
	];

	/// <summary>
	/// A grammar, as it is published, needs what the language it is generated in cannot do
	/// (<see cref="TargetCapabilities"/>), and there is no other way to read it.
	/// </summary>
	public const string TargetCannot = "GRAM5020";

	/// <summary>Writes the C# of one graph: the file the generator adds for a grammar.</summary>
	/// <param name="options">
	/// What the grammar's host asked for, read as the compiler reads it: the class and namespace,
	/// the carrier, the input forms and the rest. Its <c>PartSize</c> is how large a divided
	/// recognizer's parts should be aimed to be, or null for the measured default — a wish rather
	/// than a requirement, see <c>Machine.PartSize</c>.
	/// </param>
	/// <param name="context">
	/// What the compiler worked out before emission and what it collects from it; null where
	/// there is neither (<see cref="EmitContext"/>).
	/// </param>
	/// <returns>The file; null where the plan refuses what the grammar asks of the target (<see cref="ReadingPlan.Refused"/>), and nothing is printed.</returns>
	public static string? Emit(RecognitionGraph graph, GramCompilerOptions options, EmitContext? context = null)
	{
		if (options is null)
			throw new ArgumentNullException(nameof(options));

		var lexical       = context?.Lexical;
		var diagnostics   = context?.Diagnostics;
		var grammarSource = context?.GrammarSource;
		var sourceParts   = context?.SourceParts;
		var carriers      = context?.Carriers;
		var sharedChoices = context?.SharedChoices;
		var carrier       = options.Carrier;

		// What this file gathers as it is written: the masks of categories it tests (CategoryTests)
		// and the methods that call the author's (HostCall).
		Ambient.Current.Emission = new EmissionScope();

		// Asked before each machine, each publication and each pass over the text that follows: a
		// grammar with one publication is one machine, and its file is written after that machine
		// has been compiled rule by rule.
		var cancellation = Ambient.Current.Cancellation;

		// A grammar left to choose is compiled exactly as one that asks for the immediate carrier:
		// every machine that carrier does not refuse is carried by it, and a refused one is on the
		// tape, as it would be under the request by name. What was asked is kept for what is said
		// about it — the diagnostics and the carriers report — and for nothing that is written.
		var requested = carrier;

		if (carrier == CarrierKind.Auto)
			carrier = CarrierKind.Immediate;

		var overKinds = lexical is not null;
		var directAllowed = options.Direct;

		if (graph is null)
			throw new ArgumentNullException(nameof(graph));

		// What the target can do, asked once for the file. Jumps are what the flat machine and the
		// jump machine are written with; a target without them has neither, and the reader is then
		// asked about every machine. The lexer's tables are bytes only where both the author asked
		// and the target can; where it cannot they are text, the other way they have always been
		// written, and nothing need be said.
		var jumps = graph.Language.Can.UnstructuredJumps;
		var utf8  = options.Utf8Literals && graph.Language.Can.ByteStringLiterals;

		var file    = new Writer(0);
		var scope   = new Stack<IDisposable>();
		var scoped  = options.Suffix is { Length: > 0 } ? options.ClassName + "." + options.Suffix : options.ClassName;
		var results = new ResultTypes(graph, scoped, options.Namespace, lexical: lexical is not null, classes: ClassesOf(options));

		// What a trace build numbers its events by, one table for every machine of the file; null
		// where the build is not one, which writes nothing of it anywhere.
		var tracing = options.Trace && graph.Publications.Count > 0 ? new TraceTables(graph) : null;

		// One machine per published rule. `parse R` and `find R` share one — the same rule,
		// two entry states — while two publications of different rules get one each, even
		// where both call a third rule, which is then compiled into both. `parse R with
		// (...)` twice needs no case of its own: `with` clones what it reaches, so what
		// reaches here is two rules.
		//
		// A grammar with nothing published is one machine over everything, which is what a
		// caller asking only for the recognizers wants.
		var groups     = Published(graph);
		var candidates = new List<Candidate>();
		// Exact ordered diagnostic lists may be shared by sibling machines in this scope.
		// A single machine needs no shared registry: it looks its sets up in its own.
		var expectedTables = groups.Count > 1 || options.BufferedInput || options.BufferedBytes ||
			graph.Publications.Any(static one => one.BufferedInput || one.BufferedBytes)
			? new Dictionary<string, int>(StringComparer.Ordinal)
			: null;

		// And the sets themselves, one list of items and one numbering for every machine the class
		// holds, the ones with a table of their own included (ExpectedSets): each machine still
		// numbers by its own table, so no two sets become one.
		var expectedSets = new ExpectedSets();

		// The places the readers by methods record refusals at, one table for the class, where they say refusals by the
		// rule: everywhere but in a grammar that recovers (Machine.SaysByRule), which keeps the sets of old whole.
		var saidTables = graph.Recoveries.Count == 0 ? new SaidTables() : null;

		// A machine's tag names everything it writes, and two machines sharing one write the same
		// names twice. A group's is its rule's identifier, which no other rule has; the two the file
		// keeps for itself — the second read of a terminal's value and the seam — are told by their
		// variant, which is part of the kind, so a rule named `Value` is no longer one of them.

		// What the graph says about readings that may not stand, asked once for every machine the
		// immediate carrier was asked for, and not at all on the tape. The gates need it to say what
		// the tape would have held back (Machine.GateReasons). Nothing emitted moves by it: the one
		// place that reads it otherwise computes the same report for itself where it is null
		// (`Commit.Of(_graph, _replay ?? Replay.Of(_graph))`), and `Commit` asks the report only for
		// `Keeps`, which `sites` does not enter into.
		var replay = carrier == CarrierKind.Immediate
			? Replay.Of(graph, sites: carriers is not null)
			: null;

		// A `find` over text tries every start and throws each failure away, and a parse of text in
		// memory reads quietly first where it may; so their machines are written to ask before they
		// record (Q7.2).
		var quiets = graph.Publications.Any(publication =>
			publication.Kind == PublishKind.Find ||
			publication.Kind == PublishKind.Parse && ReadsQuietlyFirst(graph));

		// What every machine of the file is built on: the options as a machine takes them, and what
		// the file's machines share. Each machine is this with what is its own (MachineSettings).
		var basis = new MachineSettings
		{
			Lines                 = options.LineMap,
			PartSize              = options.PartSize,
			Carrier               = carrier,
			Replay                = replay,
			SpanCaptures          = options.SpanCaptures,
			PrefixTables          = options.PrefixTables,
			WordTables            = options.WordTables,
			ExpectedTables        = expectedTables,
			ExpectedSets          = expectedSets,
			Said                  = saidTables,
			Tracing               = tracing,
			Reporting             = carriers is not null,
			CountsRules           = options.CountRules,
			Depth                 = options.Depth is not null,
			ConstructionsMayThrow = options.ConstructionsMayThrow,
			RemembersRunEnds      = options.RememberRunEnds,
			SettlesNullableLast   = options.SettleNullableLast,
			WritesCeilings        = options.WriteCeilings,
		};

		// And what the machines over the file's own input add, which a buffered machine does not.
		var woven = basis with
		{
			Starves          = Streaming(graph, overKinds),
			OverKinds        = overKinds,
			Reread           = lexical?.Valued,
			Inventory        = lexical?.Inventory,
			Quiets           = quiets,
			Places           = Places(graph, overKinds, options.BufferedInput),
			PlacedRecoveries = PlacedRecoveries(graph, overKinds, options.BufferedInput),
			Valuing          = ValuingAsksOf(lexical),

			// Over tokens only, which the machine asks itself (Machine.Memo.cs).
			MemoisesFailures     = options.MemoiseFailures,
			MemoisesSuccesses    = options.MemoiseSuccesses,
			UnitBudget           = options.MemoUnitBudget,
			MeasuresUnitWork     = options.MeasureUnitWork,
			MemoisesWhileLooking = options.MemoiseWhileLooking,
			SharedChoices        = sharedChoices,
		};

		foreach (var group in groups)
		{
			var tag = groups.Count > 1 && group.Rule is not null ? new MachineTag("", IdentifierOf(group.Rule)) : MachineTag.None;
			var only = groups.Count > 1 ? Reaches(graph, group.Rule) : null;
			// Compiled later where it counts, so that what it writes for the count is written: the
			// count is told after construction, and a machine compiled in it would never hear.
			var made = new Machine(graph, results, woven with
			{
				Only             = only,
				Tag              = tag,
				DeferCompilation = groups.Count > 1 || options.CountRules,
			});

			// Every publication of this rule needs none of the three things the arena is
			// for: no recursion, no backtracking, no deferred construction. Asked of one
			// machine's own publications now — a sibling that cannot lower no longer costs
			// this one its flat path (docs/internal/next.md, "Future optimization gate") — and of
			// the rules this machine actually reaches: a recovery, a climb or a streamed
			// read elsewhere in the grammar is some other machine's business.
			// Each publication's flat form, where all of them have one: the value's own where the
			// plain one cannot be lowered. Asked in this order once, and kept for the printing.
			var valued  = new Dictionary<Publication, bool>();
			var unflat  = Unlowered();
			var lowered = unflat is null;

			string? Unlowered()
			{
				if (!jumps)
					return $"{graph.Language.Wording.Name} as it is targeted here has no jumps";

				if (!options.Flat)
					return "flat methods are not asked for";

				if (group.Publications.Count == 0)
					return "there is nothing published";

				if (RecoversWithin(graph, only))
					return "a rule it reaches recovers";

				if (ClimbsWithin(graph, only))
					return "a rule it reaches climbs";

				if (group.Publications.Any(publication => Streams(graph, publication, overKinds)))
					return "it is read a window at a time";

				foreach (var publication in group.Publications)
				{
					var whole = publication.Kind == PublishKind.Parse;

					if (made.CanLower(publication.Rule, whole))
						valued[publication] = false;
					else if (made.CanLowerValued(publication.Rule, whole))
						valued[publication] = true;
					else
						return "a rule it reaches recurses, backtracks or holds a construction back";
				}

				return null;
			}

			made.Anchor = group.Publications.Count > 0 ? group.Publications[0].Rule : group.Rule;

			// Methods where the flat path cannot go and the engine need not: the rules this
			// machine reaches recognize and build nothing, and every publication reads the
			// whole input (Machine.Direct.cs).
			var asMethods = !lowered && directAllowed &&
				!group.Publications.Any(publication => Streams(graph, publication, overKinds)) &&
				made.CanDirect(group.Publications);

			// Said once where the one reason keeps it from both: nothing published, or read a window at a time.
			var reason = lowered ? null : unflat + (
				asMethods      ? "" :
				!directAllowed ? "; and methods are not asked for" :
				group.Publications.Count == 0 ? (jumps ? "" : "; and there is nothing published") :
				group.Publications.Any(publication => Streams(graph, publication, overKinds)) ? "" :
				made.Refusal is var (rule, unread)
					? $"; and {(rule is null ? "it" : $"'{graph.Origin(rule).Name}'")} cannot be read by methods because {unread}"
					: "; and it is not read by methods");

			candidates.Add(new Candidate(
				made, group.Publications, tag.Named("Recognize"), tag, lowered, asMethods, Reason: reason)
			{
				FlatValued = lowered ? valued : Unvalued,
			});
		}

		// A publication whose rule another machine already reaches is read by that machine,
		// entered at its own rule, rather than by a second copy of everything it reaches.
		Joined(graph, candidates, overKinds);
		// Share substantial overlap only among machines that will carry the same way: the tape's
		// with the tape's, the immediate carrier's with its own, each judged on the carrier it will
		// actually have — the tape a refused request falls back to included. A small
		// publication must not acquire a large sibling's parsing infrastructure.
		//
		// The union is one machine with one carrier. Machines on the tape stay there as one: what
		// kept each is among the union's rules too. Machines the immediate carrier will carry are
		// folded only where it carries the union as well; otherwise they stay apart, since sharing
		// must not put a machine on the tape that would have carried immediately on its own.
		var reached   = candidates.ToDictionary(compiled => compiled, Rules);
		var shareable = new Dictionary<Candidate, bool?>();
		for (var host = 0; host < candidates.Count; host++)
		{
			var owner = candidates[host];
			if (Shareable(owner) is not { } immediately) continue;
			var union = new HashSet<RuleSymbol>(reached[owner]);
			var guests = new List<int>();
			var publications = owner.Publications.ToList();
			for (var guest = host + 1; guest < candidates.Count; guest++)
			{
				var candidate = candidates[guest];
				if (Shareable(candidate) != immediately || candidate.Machine.BuildsDuringRecognition != owner.Machine.BuildsDuringRecognition) continue;
				var other = reached[candidate];
				if (union.Count(other.Contains) * 10 < Math.Max(union.Count, other.Count) * 9) continue;
				union.UnionWith(other);
				guests.Add(guest);
				publications.AddRange(candidate.Publications);
			}
			if (guests.Count == 0) continue;
			// Reported, traced and remembering as the machines it replaces were.
			var made = new Machine(graph, results, woven with
			{
				Only             = graph.Rules.Where(union.Contains).ToArray(),
				Tag              = owner.Tag,
				DeferCompilation = true,
			});
			made.Anchor = owner.Machine.Anchor;
			if (!made.CanDirect(publications)) continue;
			// Kept only where the union carries as its members do.
			if (immediately && !made.WillCarryImmediately) continue;
			candidates[host] = owner with { Machine = made, Publications = publications };
			for (var guest = guests.Count - 1; guest >= 0; guest--)
				candidates.RemoveAt(guests[guest]);
		}

		// Whether a machine may share, and with which: false among the tape's, true among the
		// immediate carrier's, null alone.
		bool? Shareable(Candidate compiled)
		{
			if (shareable.TryGetValue(compiled, out var known))
				return known;

			return shareable[compiled] = Judged(compiled);
		}

		bool? Judged(Candidate compiled)
		{
			// A reading is passed by each publication at runtime, so different readings
			// may share the same rule bodies without sharing their selected version.
			if (!compiled.Direct || compiled.Flat || reached[compiled].Count < 128 ||
				compiled.Publications.Any(publication => Streams(graph, publication, overKinds)))
			{
				return null;
			}

			if (carrier == CarrierKind.Deferred)
				return false;

			// Shared where the immediate carrier will carry it. A machine it refuses stays alone,
			// as it did.
			return compiled.Machine.WillCarryImmediately ? true : null;
		}
		HashSet<RuleSymbol> Rules(Candidate compiled)
		{
			return new(compiled.Publications.SelectMany(publication => Reaches(graph, publication.Rule)));
		}

		foreach (var compiled in candidates)
			compiled.Machine.CompileRules();

		AddBufferedMachines(graph, results, candidates, options, basis, overKinds, diagnostics);
		AddPositionalMachines(graph, results, candidates, woven, directAllowed);

		// A machine the reader refused is the jump machine's, and a target without jumps has none:
		// said at the publication, with what the reader said of it. A refusal of the plan, so that
		// nothing is printed for it (Planned).
		var refusals = new List<GramDiagnostic>();
		var refused  = new Dictionary<Candidate, string>();

		if (!jumps)
			foreach (var compiled in candidates)
				if (!compiled.Direct)
					foreach (var publication in compiled.Publications)
					{
						var said = new GramDiagnostic(
							TargetCannot,
							$"'{publication.Rule.Name}' is not read by methods" +
							(compiled.Machine.Refusal is var (_, why) ? $", because {why}" : "") +
							$", and {graph.Language.Wording.Name} as it is targeted here has no jumps to read it by: this " +
							"publication is not supported for this target.",
							publication.At.Position,
							publication.At.Length,
							GramSeverity.Error);

						refusals.Add(said);

						if (!refused.ContainsKey(compiled))
							refused.Add(compiled, said.Message);

						diagnostics?.Add(said);
					}

		// A second machine over the characters, for the terminals whose value the lexer
		// cannot carry — see `LexicalSplit.Valued`. It parses one token's text and builds
		// what that rule builds, which is the same code the character parser would have run
		// and is reached from the syntactic machine's materializer.
		//
		// Built here rather than beside the lexer because it has to join the file's value
		// tables: it writes into the same parser, and a machine numbers a type by where it
		// sits in one list they all agree on.
		var valuing = lexical is not null && (lexical.Valued.Count > 0 || Measuring(lexical).Count > 0)
			? new Machine(
				lexical.Source,
				new ResultTypes(lexical.Source, scoped, options.Namespace, lexical: true, classes: ClassesOf(options)),
				new MachineSettings
				{
					Lines        = options.LineMap,
					Only         = Rereads(lexical),
					Tag          = MachineTag.Value,
					Quiets       = true,
					ExpectedSets = expectedSets,
					// The failure of a trace build has no place for how far a quiet reading got.
					KeepsDoors   = tracing is null,
					CountsRules  = options.CountRules,

					// The endings of a recursive call, remembered for the rest of one reading (Machine.CallEnds.cs).
					RemembersCallEnds = options.RememberCallEnds && tracing is null,
				})
			: null;

		// What the syntactic machines were told that machine would ask for, and what it does: the two have to
		// agree, or a call into it hands it the wrong arguments (ValuingAsks).
		// The machine that reads a token again is a jump machine too. No one publication asks for
		// it, so it is said of the grammar as a whole, at its start.
		string? valuingRefused = null;

		if (valuing is not null && !jumps)
		{
			var said = new GramDiagnostic(
				TargetCannot,
				$"A terminal's value is built by reading its token again, which is done by jumps, and {graph.Language.Wording.Name} " +
				"as it is targeted here has none: this grammar is not supported for this target read over tokens.",
				0,
				0,
				GramSeverity.Error);

			refusals.Add(said);
			valuingRefused = said.Message;
			diagnostics?.Add(said);
		}

		if (valuing is not null && ValuingAsks.Of(valuing) != woven.Valuing)
			throw new InvalidOperationException(
				$"The machine that reads tokens again asks for {ValuingAsks.Of(valuing)}, and the syntactic machines were told {woven.Valuing}.");

		// Each terminal that builds is a root of its own, and a whole one: the text handed to
		// it is exactly what the lexer measured, so anything left over is the two machines
		// disagreeing rather than a longer match. Registered before the tables are gathered,
		// because compiling a root is what discovers the types under it.
		if (valuing is not null && lexical is not null)
		{
			foreach (var rule in lexical.Valued)
			{
				valuing.Register(rule, whole: true);

				// And the alternative that binds nothing of a terminal whose other alternatives
				// bind text: a token the tags passed is read for its value through it alone, as
				// a root of its own, entered where the token begins and stopping where its first
				// reading stops (Through).
				if (Through(lexical, valuing, rule) is { } through)
					valuing.Register(through.Rule, whole: false);
			}

			// And what measures the rest of a terminal the lexer only begins. Not whole: it is
			// entered where the beginning ended, and where it stops is the answer.
			foreach (var rule in Measuring(lexical))
				valuing.Register(rule, whole: false);

			// A terminal whose value is built by reading its token again runs its guards again then, against the
			// context as the parse has written it by that time and not as the lexer saw it. Where one of them names
			// the context the two can answer otherwise — a risk the generator cannot settle, since a context that
			// holds configuration never changes. A terminal built from its token's text alone is not read again.
			if (diagnostics is not null)
				foreach (var rule in lexical.Valued)
					if (Verbatim(lexical.Source, valuing.Results, rule) is null && GuardsNameContext(lexical, rule))
						diagnostics.Add(new GramDiagnostic(
							GramCompiler.RereadContextGuard,
							$"'{rule.Name}' is read again from its token where its value is built, and a guard it reads names " +
							"'context': the check runs again then, against the context as the parse has written it by then. " +
							"Where the context has changed since the token was read, the value can differ from the token the " +
							"lexer read — another alternative's — or the reading again is refused, which throws. A risk, not " +
							"a proven error: a guard that reads configuration holding for the whole parse is safe; one that " +
							"reads what the syntax writes needs the grammar read over characters, without Lexical = true " +
							"(docs/syntax.md §7.1).",
							rule.Declaration?.At.Position ?? 0,
							rule.Declaration?.At.Length ?? 0,
							GramSeverity.Warning));
		}

		// Every machine numbers a value type by where it sits in one list, because the parser
		// they share holds one table per entry. The union is only knowable once they all
		// exist, so it is handed back to each of them before a line is rendered.
		var tables = ValueTables(candidates, valuing);

		foreach (var compiled in candidates)
			compiled.Machine.ShareValueTables(tables);

		valuing?.ShareValueTables(tables);
		Machine.ShareAdaptiveStores(candidates.Where(static compiled => compiled.Direct).Select(static compiled => compiled.Machine), options.ValueStorage);

		// The plan: what every machine of the file is, read and carried as, decided once and before
		// a line is printed. What follows prints it and decides none of it again.
		var (plan, printed) = Planned(candidates, valuing, lexical is not null, refused, valuingRefused, refusals, requested);

		if (context is not null)
			context.Plan = plan;

		// A graph with settled copies is printed only where every machine reads by methods over a
		// string. Any other machine records what a refusal expected from how each place was printed
		// — an engine (a jump or a flat machine), one over a buffer, one read from a position, the one
		// that values tokens — and a copy, told less of what follows it, may be printed another way
		// there and refused in other words. The compiler then compiles the grammar without the copies.
		if (context is { ReadersOnly: true } && (valuing is not null || printed.Exists(NotAReader)))
		{
			context.LeftTheReaders = true;

			context.Blocked = BlockedBy(printed);

			return null;
		}

		// What the target cannot read is said, and not printed: no parser comes out for it.
		if (plan.Refused)
			return null;

		// MaxDepth asks the readers to count their levels, and the engine counts none: where it reads a
		// publication of a grammar that nests, the input nests as deep as it likes whatever the limit says,
		// and the member a caller sets would be trusted in vain without a word.
		if (options.Depth is not null && diagnostics is not null)
			foreach (var compiled in printed)
				if (compiled.Plan.Strategy == ReadingStrategy.Jump && compiled.Machine.Probes)
					foreach (var publication in compiled.Publications)
						diagnostics.Add(new GramDiagnostic(GramCompiler.DepthUncounted,
							$"MaxDepth is written, and '{publication.MethodName}' is read by the engine, which does not count " +
							"levels: it reads input nested as deep as it goes, bounded only by MaxExtraStacks. Read it by methods " +
							"(let the generator choose, or avoid what puts it on the engine), or bound its input otherwise.",
							publication.At.Position, publication.At.Length, GramSeverity.Warning));

		// The printer: everything after this writes the file, from the plan.
		var machines = printed;

		if (context is not null)
			context.Printed = true;

		file.Line("// <auto-generated/>");

		foreach (var alias in ExternAliases(options.StaticImports))
			file.Line(alias);

		file.Line("#nullable enable");

		// A dialect names its publications what the grammar it inherits named its own,
		// and both classes are whole parsers — so the derived one hides the base's
		// members, deliberately: `TransactSql.ParseSelect` reads T-SQL. The question
		// CS0108 asks is answered here, where the code it is about was written.
		if (options.Inherits)
		{
			file.Line("#pragma warning disable CS0108 // a dialect hides what it inherits, on purpose");
		}

		file.Line();

		// A block namespace rather than a file-scoped one: the consumer's language
		// version is unknown (.claude/rules/emitted-code.md).
		if (options.Namespace is not null)
			scope.Push(file.Block($"namespace {options.Namespace}"));

		// The grammar's own `@using` directives and no others. Everything this file
		// generates is written with `global::`; these are here for the C# the grammar
		// supplied, which was written expecting them (§1). And the hosts of the grammars this
		// one includes, whether or not it has any of its own: they used to be written only
		// beside those, and a grammar that included another and said no `@using` called the
		// helpers of the included class by names nothing in its file could see.
		if (graph.HostImports.Count > 0 || graph.HostAliases.Count > 0 || options.StaticImports.Count > 0)
		{
			foreach (var import in graph.HostImports)
				file.Line($"using {Rooted(import)};");

			foreach (var alias in graph.HostAliases)
				file.Line($"using {alias.Name} = {Rooted(alias.Target)};");

			// The host of every grammar this one is built on, so that a rule which came from
			// there goes on calling the helpers its author wrote. Two of them offering the
			// same name is an ordinary C# ambiguity and is refused as one; a member the
			// including class declares under a name an included grammar calls is used instead
			// of theirs, silently, which is the one collision nothing here can see.
			foreach (var import in options.StaticImports)
				file.Line(StaticImport(import));

			file.Line();
		}

		var namespaceEnd = file.Length;
		var classParts = options.ClassName.Split('.');
		for (var i = 0; i < classParts.Length; i++)
		{
			// The grammar itself, so that a class in a referenced assembly can be included
			// without its `.gram` file being anywhere near. Only on the compilation that owns
			// the class: a `Suffix` puts a second reading in a nested class, and what an
			// including grammar names is the class, not the reading.
			if (i == classParts.Length - 1 && grammarSource is not null && options.Suffix is not { Length: > 0 })
				file.Line($"[global::DotGram.GramSourceAttribute({Quoted(grammarSource)})]");

			if (i == classParts.Length - 1 && options.LanguageId is not null && options.LanguageSource is not null)
				file.Line(LanguageDescriptorAttribute(
					graph,
					options.LanguageId,
					options.LanguageSource,
					options.LanguageClassifications ?? "",
					options.LanguageRecognitionContract ?? ""));

			scope.Push(file.Block($"partial class {classParts[i]}"));
		}

		// A second compilation of the same grammar in the same host goes in a class of its
		// own, because a file's support — the match, the failure, the lexer, the value tables
		// — is written once and named for what it is, and two copies in one scope would
		// collide name for name. Written out here rather than declared by the author, so it
		// is `public static` and not the `private` a nested class would default to, and
		// `partial` so that the pooling hooks it declares have somewhere to be written.
		// The types the host's own C# names — the span a factory is handed, and the match a
		// caller reads — belong to the host and not to a compilation of it. Where there are
		// several readings no reading writes them: each says what it needs, and the host has
		// them written once, in a file of its own, where at least one needs them (SharedTypes).
		// A nested class reads them by their simple names, and a grammar whose `=>` hands a
		// span to a method of the host hands it the host's span.

		// The span is the one type a host with one reading may hold either way: the reading's class
		// writes it, unless the author declared a part of it in the host, which the reading's class
		// then reads it from. Written there rather than beside the reading, so that there is one
		// span and it is the author's (GramCompilerOptions.SpanDeclaredInReading).
		var publicTypes = PublicResultTypes(graph, results, options.TypesDeclared);
		var spanNeeded  = UsesSourceSpan(graph) || lexical is not null && UsesSourceSpan(lexical.Source);
		var spanShown   = spanNeeded && ShowsSourceSpan(graph, results, publicTypes);
		var spanInHost  = options.Suffix is { Length: > 0 } && options.SpanDeclared;

		if (!options.SharedTypes && spanNeeded && spanInHost)
		{
			file.Write(SourceSpanOf(declared: !options.AccessUnstated.Contains("SourceSpan"), spanShown));
			file.Line();
		}

		// The view of the input a recognizer of the host takes, written only where one takes it, goes the same
		// way: into the host where the author declared a part of it there, with what it reads a buffer through.
		var inputViewed = NodeWalk.CallsTheHost(graph, static external => external.UsesInputView);
		var inputInHost = options.Suffix is { Length: > 0 } && options.InputDeclared;

		if (!options.SharedTypes && inputViewed && inputInHost)
		{
			file.Write(ParserInputSource);
			file.Write(ParserInputOf(declared: !options.AccessUnstated.Contains("ParserInput")));
			file.Line();
		}

		// Unless the author declared that class, in which case what the author wrote says who
		// may see it and this part says nothing: `internal static partial class Immediate { }`
		// beside `[GramParserVariant("Immediate")]` is a reading nobody outside can reach.
		if (options.Suffix is { Length: > 0 })
			scope.Push(file.Block(SuffixClass(options.Suffix, options.SuffixDeclared)));

		var separated = new List<string>();
		if (sourceParts is not null && options.SourceFileSize > 0)
			file.SeparateMethods = methods =>
			{
				if (methods.Length < options.SourceFileSize)
					return false;
				var part = new Writer(file.Depth);
				part.Write(methods);
				separated.Add(part.ToString());
				return true;
			};

		void Publish(bool? locating)
		{
			foreach (var compiled in machines)
				foreach (var publication in compiled.Publications)
				{
					cancellation.ThrowIfCancellationRequested();

					if (compiled.Machine.BufferedInput)
					{
						if (locating != true)
							EmitBufferedPublication(file, graph, results, compiled, publication, tracing);
						continue;
					}

					EmitPublication(file, graph, results, compiled, publication, options, context, tracing, locating);

					file.Line();
				}
		}

		// Where locations are decided per call, the class's own methods do not ask, and the
		// nested class named for them holds the same methods asking: one parser, two doors.
		if (graph.LocationsPerCall)
		{
			var host = CSharpLanguage.HostOf(graph);

			Publish(false);

			using (file.Block(host.LocatedFacadeDeclared
				? $"static partial class {host.LocatedFacade}"
				: $"public static partial class {host.LocatedFacade}"))
			{
				results.Facade = host.LocatedFacade;

				Publish(true);
				PublishOverSegments();

				results.Facade = null;
			}

			file.Line();
		}
		else
		{
			Publish(null);
		}

		// What a publication read from a reader or lines may do differently from one read from a string.
		if (diagnostics is not null && graph.Context is not null)
			foreach (var compiled in machines)
				foreach (var publication in compiled.Publications)
					if (compiled.Machine.BufferedInput || publication.BufferedInput || publication.BufferedBytes ||
						!options.BufferedInput && Streams(graph, publication, overKinds))
						ContextChanges(graph, publication, diagnostics);

		// The hooks a reading handed to another stack calls, once a class however many machines probe.
		if (machines.Any(static one => one.Machine.Probes))
		{
			file.Write(HandOffHooks.Declarations);
			file.Line();
		}


		foreach (var rule in results.Built)
		{
			cancellation.ThrowIfCancellationRequested();

			EmitResultType(
				file, graph, results, rule,
				options.TypesDeclared.Contains(results.NameOf(rule)!) ? "" : publicTypes.Contains(rule) ? "public " : "internal ");
			file.Line();
		}

		var byteRules = new HashSet<RuleSymbol>(machines.Where(compiled => compiled.Machine.BufferedBytes)
			.SelectMany(compiled => compiled.Publications.SelectMany(publication => Reaches(graph, publication.Rule))));
		var locates = false;

		// A list every reading builds without its factory (Machine.TakesListTogether) gets none:
		// a method nothing calls is a warning in somebody else's build. Asked of the readings over
		// characters for the factory, and of those over bytes for its bytes twin.
		var overCharacters = machines.Where(static compiled => !compiled.Machine.BufferedBytes).ToList();
		var overBytes      = machines.Where(static compiled => compiled.Machine.BufferedBytes).ToList();

		static bool Uncalled(List<Compiled> readings, RuleSymbol rule, int index)
		{
			return readings.Count != 0 &&
				readings.TrueForAll(compiled => compiled.Direct && compiled.Machine.TakesListTogether(rule, index));
		}

		foreach (var rule in graph.Rules)
		{
			cancellation.ThrowIfCancellationRequested();

			if (!graph.Types.ContainsKey(rule))
				continue;

			var factories = FactoriesOf(graph, results, rule);

			for (var index = 0; index < factories.Count; index++)
			{
				var factory = factories[index];
				var emitted = !Uncalled(overCharacters, rule, index);

				if (emitted)
					EmitFactory(file, graph, rule, factory, results, options.LineMap, options.SpanCaptures);

				if (byteRules.Contains(rule) && !Uncalled(overBytes, rule, index))
				{
					EmitFactory(file, graph, rule, factory with { Method = factory.BytesMethod }, results.ForBytes(), options.LineMap, true, true);
					emitted = true;
				}

				if (!emitted)
					continue;

				locates |= factory.Located && !graph.LocationsPerCall && ((Node.Construct)factory.Of).How is Construction.Expression;

				file.Line();
			}
		}

		// What a joined string read as a part of another is carried as, where one is.
		if (graph.Types.Values.Contains(JoinedPairType))
		{
			file.Write(JoinedPairSupport);
			file.Line();
		}

		// And the ones the second read calls. A terminal that builds keeps its `=>` where the
		// captures it names still exist, which is over characters — the syntactic graph holds
		// that rule with no members at all, so nothing above would write these.
		if (valuing is not null && lexical is not null)
			foreach (var rule in Rereads(lexical))
			{
				if (!lexical.Source.Types.ContainsKey(rule))
					continue;

				foreach (var factory in FactoriesOf(lexical.Source, valuing.Results, rule))
				{
					locates |= factory.Located && !lexical.Source.LocationsPerCall && ((Node.Construct)factory.Of).How is Construction.Expression;
					EmitFactory(file, lexical.Source, rule, factory, valuing.Results, options.LineMap);
					file.Line();
				}
			}

		// What a located value is told through, written once for the class where a construction
		// tells one (EmitFactory): generic and by reference, constrained to the interface, so that the
		// call goes through the interface — an explicit implementation of it is called as well as a
		// public one — and a struct is told in place rather than as a boxed copy.
		if (locates && (graph.Located.Count > 0 || lexical?.Source.Located.Count > 0) &&
			CSharpLanguage.HostOf(graph).LocationType is { } locationType)
		{
			file.Line("/// <summary>A located value told where it was written, through the interface it is located by.</summary>");

			// Rooted where the name is qualified, as the generator gives it; a bare name is looked up
			// from here, as a grammar compiled on its own names one.
			var rooted = locationType.IndexOf('.') >= 0 ? "global::" + locationType : locationType;

			// A class is called on itself, whatever the value's own class: a constraint cannot name a
			// sealed one, and nothing a class declares is hidden from it as an explicit implementation is.
			if (options.LocationTypeIsClass)
			{
				using (file.Block($"static void {Named("Locate")}<T>(ref T made, int at, int length) where T : class"))
					file.Line($"(({rooted})(object)made).Locate(at, length);");
			}
			else
			{
				using (file.Block($"static void {Named("Locate")}<T>(ref T made, int at, int length) where T : {rooted}"))
					file.Line("made.Locate(at, length);");
			}

			file.Line();
			file.Line("/// <summary>What a located construction builds, told where it was written; null is no value made, and nothing is told of it.</summary>");

			// Not `is not null`, which a consumer on C# 8 cannot compile. A struct is never null, and the test costs
			// it nothing. It is what the factory once did with a local of its own: the same value, the same test and one
			// call of Locate, so a parse gives what it gave; what is gone is a name of the generator's beside the C#.
			using (file.Block($"static T {Named("Written")}<T>(T made, int at, int length) where T : {(options.LocationTypeIsClass ? "class" : rooted)}"))
			{
				file.Line("if (!(made is null))");
				file.Then($"{Named("Locate")}(ref made, at, length);");
				file.Line();
				file.Line("return made!;");
			}

			file.Line();
		}

		if (machines.Count > 0)
			foreach (var rule in graph.Rules)
			{
				var recoveries = RecoveriesIn(graph, results, rule);

				for (var found = 0; found < recoveries.Count; found++)
				{
					var (_, recovery, slot) = recoveries[found];

					if (recovery.Factory is not null && slot >= 0)
						EmitRecoveryFactory(
							file, results, rule, RecoveryMethod(rule, found), recovery, graph, slot);
				}
			}

		var continuationProbes = new Dictionary<(RuleSymbol Rule, int Stage), (string Name, int Entry)>();
		var streamedParts = new Dictionary<(RuleSymbol Rule, int Stage), (string Name, int Entry)>();
		var streamedSyncs = new Dictionary<RuleSymbol, (string Name, int Entry)>();

		foreach (var compiled in machines)
		{
			cancellation.ThrowIfCancellationRequested();

			EmitRecognizers(
				file, graph, results, compiled,
				continuationProbes, streamedParts, streamedSyncs, overKinds);
		}


		// `parse` demands the input end. Asking the rule and then checking would leave it
		// unable to go back for a longer match — the check has to be inside the machine,
		// where failing it is an ordinary failure and the stack still has somewhere to
		// resume. So the rule's body is compiled again, with end-of-input on the end.
		foreach (var publication in graph.Publications)
		{
			cancellation.ThrowIfCancellationRequested();

			if (publication.Kind != PublishKind.Parse)
				continue;

			// §6.3 over a reader. The parts that are not calls — `eof`, a separator, the
			// trivia normalization inserted — have no recognizer of their own, so each gets
			// one: the driver runs them in order and they have to be runnable one at a time.
			if (!options.BufferedInput && !publication.BufferedInput && Streams(graph, publication, overKinds) && StagesOf(graph, publication.Rule) is { } stages)
			{
				var parts = new List<string>(stages.Count);

				for (var i = 0; i < stages.Count; i++)
				{
					if (stages[i].Rule is not null)
					{
						parts.Add("");

						continue;
					}

					parts.Add(streamedParts[(publication.Rule, i)].Name);
				}

				// What the repetition was told to do about a bad element, and where the
				// parse may pick up again — compiled here rather than inside a machine,
				// because in a stream it is the driver that steps over one.
				// One, and one is all a streamed rule may mark: the driver steps over a
				// bad element as it hands the good ones back, and it is reading one
				// repetition at a time (GRAM4010, GrammarNormalizer.Checks.cs).
				var found   = RecoveryIn(graph, results, publication.Rule);
				var sync    = (string?)null;
				var factory = RecoveryMethod(publication.Rule, 0);

				if (found is not null)
					sync = streamedSyncs[publication.Rule].Name;

				var compiled = machines.Find(one => one.Publications.Contains(publication));

				// The engine that registered the stages (EmitRecognizers), where one did: its wrapper
				// of a stage's rule is the one written, under the name worked out the same way there —
				// the plain one where a publication of the rule already wrote it (every one but a whole
				// parse over segments, which has no positional overload to write it for), the machine's
				// own otherwise. The first machine of the publication may be another (one read by
				// methods), whose names a stage called methods nobody wrote (CS0103).
				var staging = machines.Find(one => !one.Flat && !one.Direct && one.Publications.Contains(publication));

				string Recognizer(RuleSymbol rule)
				{
					if (staging is not null)
						return staging.Publications.Any(one =>
								one.Rule == rule &&
								(one.Kind != PublishKind.Parse || one.Positional && !graph.Segmented))
							? MethodOf(rule)
							: MethodOf(graph, rule, staging.Machine.Anchor, staging.Tag);

					// Joined publications already share the plain wrapper in this machine, where one
					// of them reads the rule without demanding the end.
					if (compiled is not null && compiled.Publications.Any(one =>
							one.Rule == rule && (one.Kind != PublishKind.Parse || one.Positional)))
						return MethodOf(rule);

					return MethodOf(graph, rule, compiled?.Machine.Anchor, compiled?.Tag ?? MachineTag.None);
				}

				EmitStreamingParse(file, graph, results, publication, tracing, new StreamedParse
				{
					Stages       = stages,
					Parts        = parts,
					Trivia       = streamedParts.TryGetValue((publication.Rule, -1), out var trivia) ? trivia.Name : null,
					Recovery     = found?.Recovery,
					Sync         = sync,
					Factory      = factory,
					Continuation = stage => continuationProbes.TryGetValue((publication.Rule, stage), out var probe)
						? probe.Name
						: null,
					Input        = machines.Exists(static compiled => compiled.Machine.UsesInput),
					Recognize    = Recognizer,
					Takes        = compiled is { Machine.UsesContext: true } ? $", {graph.Context} context" : "",
					Locates      = compiled is { Machine.UsesLocating: true },
					Probes       = machines.Exists(static compiled => compiled.Direct && compiled.Machine.Probes),
					Ties         = machines.Exists(static compiled => !compiled.Flat || compiled.Machine.Ties),
					Named        = rule => compiled is { } reading ? Named(reading.Machine, rule) : null,
				});
				file.Line();
			}
		}

		// Whether the publication's streamed reading takes a reader and a sequence in place of the
		// whole one (EmitStreamingFind, EmitStreamingParse).
		bool StreamsOverSegments(Publication publication)
		{
			return !options.BufferedInput && !publication.BufferedInput && Streams(graph, publication, overKinds) &&
				(publication.Kind == PublishKind.Find ||
				 publication.Kind == PublishKind.Parse && StagesOf(graph, publication.Rule) is not null);
		}

		// What a grammar that names `eos` publishes: its forms over segments, read through the forms
		// over text written above (SegmentEmitter).
		PublishOverSegments();

		void PublishOverSegments()
		{
			foreach (var publication in graph.Publications)
			{
				cancellation.ThrowIfCancellationRequested();

				if (!publication.Joined)
					continue;

				var compiled = machines.Find(one => one.Publications.Contains(publication));
				var context  = compiled is { Machine.UsesContext: true } ? $", {graph.Context} context" : "";
				var value    = publication.ResultType is { } contract
					? contract.Element + (contract.IsSequence ? "[]" : "")
					: results.QualifiedOf(publication.Rule) ?? "string";
				// What the streamed reading hands back, where there is one (EmitStreamingFind, EmitStreamingParse).
				var streamed = !StreamsOverSegments(publication) ? null
					: publication.Kind == PublishKind.Find
						? $"global::System.Collections.Generic.IEnumerable<{MatchType}<{value}>>"
					: $"global::System.Collections.Generic.IEnumerable<{graph.Types[publication.Rule].Substring(0, graph.Types[publication.Rule].Length - "[]".Length)}>";

				EmitOverSegments(file, publication, value, context, streamed, options.MaybeNullWhen);
			}
		}

		// Every machine's, not one machine's: a materializer and its guards belong to the
		// machine that named them, and a file has one set per machine. The sets a refusal
		// names are the class's, and written once at its end (ExpectedSets).
		foreach (var compiled in machines)
		{
			cancellation.ThrowIfCancellationRequested();

			foreach (var extra in compiled.Machine.Extras())
			{
				file.Write(extra);
				file.Line();
			}
		}

		// Where locations are decided per call, what depends on whether a reading locates — the walk
		// that builds the values — is written once inside a generic class
		// and compiled by the runtime once for each argument: the IL is one parser, the native code
		// a reading that locates and one that does not. The readers stay outside it, so the bulk of
		// the machine is compiled once and as cheaply as any other class's; the generic one is
		// entered once a reading, to build what was read.
		if (graph.LocationsPerCall)
		{
			var genericAt    = file.Length;
			var genericDepth = file.Depth + 1;

			// Not split out to a part of its own: a part repeats the host's class and not this one, and
			// what moved there would stand outside the generic class its callers name.
			var separate = file.SeparateMethods;

			file.SeparateMethods = null;

			using (file.Block(PerCallClass))
				foreach (var compiled in machines)
				{
					if (compiled.Machine.PerCallBuilder is { Length: > 0 } builder)
						file.Methods(builder);

					if (compiled.Machine.WalkOffers() is { Length: > 0 } offers)
					{
						file.Write(offers);
						file.Line();
					}

				}

			file.SeparateMethods = separate;

			// What the readers call from outside, which is all of the generic class that has to be
			// more than private (Writer.Expose): in this file, and in the parts a split source moved
			// methods out to.
			var called = new HashSet<string>(StringComparer.Ordinal);

			foreach (var text in separated.Prepend(file.ToString()))
				foreach (System.Text.RegularExpressions.Match one in System.Text.RegularExpressions.Regex.Matches(
					text, ReadingClass + @"<\w+>\.(\w+)\("))
					called.Add(one.Groups[1].Value);

			file.Expose(genericAt, genericDepth, called);
			file.Expose(genericAt, genericDepth + 1, called);
		}

		if (graph.LocationsPerCall)
		{
			file.Line("/// <summary>The argument of a reading that does not say where its values were written.</summary>");
			using (file.Block($"internal struct {LocatingOff}"))
			{
			}

			file.Line();
			file.Line("/// <summary>The argument of a reading that does.</summary>");
			using (file.Block($"internal struct {LocatingOn}"))
			{
			}

			file.Line();
		}
		// The source graph too, where there is one: a rule that names a span may have moved
		// into the second read, and the type it names is the file's either way.
		if (!options.SharedTypes && spanNeeded && !spanInHost)
		{
			file.Write(SourceSpanOf(
				(options.Suffix is { Length: > 0 } ? options.SpanDeclaredInReading : options.SpanDeclared) && !options.AccessUnstated.Contains("SourceSpan"),
				spanShown));
			file.Line();
		}

		// Whether some reader of the class says refusals by the rule, whose refusals keep what its recorder holds.
		var byRule = saidTables is not null && machines.Exists(static compiled => compiled.Direct);

		if (!options.SharedTypes && graph.Publications.Count > 0)
		{
			file.Write(OutcomeEnum);
			file.Line();
			file.Write(byRule ? MatchStructSaid(MatchStructOf(graph.LocationsPerCall)) : MatchStructOf(graph.LocationsPerCall));
			file.Line();
		}

		// A reader that recovers asks how far the element it last began got, which the
		// failure carries and its refusals keep (Refuse_DotGram): the engine's `reach`.
		var readsRecovery = machines.Exists(static compiled => compiled.Direct && compiled.Machine.ReadsRecovery);

		// Whether a reader by methods holds a positive look, whose refusals inside it say how far they got, or a memo that keeps
		// what a reading inside a look recorded, which the recorder keeps with its looks: the look the memo answers inside may
		// be a negative one, in a grammar with no other.
		var looked = machines.Exists(static compiled => compiled.Direct && (compiled.Machine.ReadsPositiveLooks || compiled.Machine.KeepsLookedRecords));

		// Two of the failure's fields exist only where something writes them, and the trace's helpers
		// read them only where they exist.
		var quietField = quiets || valuing is not null || machines.Exists(static compiled => compiled.Machine.Quiets);
		var moreField  = valuing is not null || machines.Exists(static compiled => !compiled.Flat || compiled.Machine.Ties);

		// Whether some entry reads a refused input again asking nothing of its value, and says so
		// on the failure, which a reader that builds as it reads acts on (Machine.ReplaysUnasked).
		var unaskedField = machines.Exists(static compiled => compiled.Machine.ReplaysUnasked);

		if (machines.Count > 0)
		{
			file.Write(Recorded(byRule, FailureStructWith(
				(graph.Recoveries.Count > 0 && (Streaming(graph, overKinds) || readsRecovery) ? FailureFields.Reach : 0) |
				// What stood where a turn of a recovering repetition began, where its element is told
				// what would have fit (Expecting_DotGram).
				(machines.Exists(static compiled => compiled.Direct && compiled.Machine.ReadsExplainedRecovery) ? FailureFields.Stood : 0) |
				(Streaming(graph, overKinds) ? FailureFields.Starved : 0) |
				FailureFields.Expected |
				// The machine that reads a terminal again is an engine too, and an engine
				// writes the ties it meets. It is not among `machines`, so a grammar whose
				// syntax was all flat declared a failure its lexical half could not compile.
				(moreField ? FailureFields.ExpectedMore : 0) |
				(graph.Publications.Any(publication => publication.YieldRecovery) ? FailureFields.RecoveryOrdinal : 0) |
				// A reader's refusals inside a lookahead are counted on the failure (Refuse_DotGram), and
				// where it holds a positive look, how far they got (Machine.ReadsPositiveLooks).
				(machines.Exists(static compiled => compiled.Direct) ? FailureFields.Looking : 0) |
				(looked ? FailureFields.Looked : 0) |
				// How many readings of the trivia a reading is inside, where a rule both the trivia and
				// the grammar call records as the call stands (Machine.CountsSeam).
				(machines.Exists(static compiled => compiled.Machine.CountsSeam) ? FailureFields.Seaming : 0) |
				// A reading whose failure nothing reads records none (Q7.2): a `find` over text, and the
				// lexer measuring or valuing a token again.
				(quietField ? FailureFields.Quiet : 0) |
				(unaskedField ? FailureFields.Unasked : 0) |
				// Where the quiet reading got, below which the reading that records after it tries
				// no turn behind a shut door (Machine.KeepsDoors); not in a trace build.
				(quietField && tracing is null ? FailureFields.Doors : 0) |
				// Where the value began, for a reading that begins where it is told over characters
				// (§6.3): the entry writes it past the trivia it started on.
				(RecordsBegan(graph, overKinds) ? FailureFields.Began : 0) |
				// Where a whole reading's value ended, for one whose value is its rule's extent: the
				// entry writes it before the trivia after the rule (Machine.TrimsWhole).
				(RecordsEnded(machines) ? FailureFields.Ended : 0) |
				// Where what a window holds begins in the input, for the values a streamed reading locates.
				(Places(graph, overKinds, options.BufferedInput) ? FailureFields.Origin : 0) |
				(PlacesLines(graph, overKinds, options.BufferedInput) ? FailureFields.OriginLines : 0) |
				// The limits a parse began with, carried to every reading of it, where a reader may
				// carry a reading onto another stack (Machine.Reader.cs, Rec).
				(machines.Exists(static compiled => compiled.Direct && compiled.Machine.Probes) ? FailureFields.Limits : 0) |
				(tracing is not null ? FailureFields.Trace : 0))));
			file.Line();

			// One counter for the class, beside the failure every machine writes, that the scans of any of them add to
			// (Machine.Recognized): a machine of lowered methods alone declares none of the engine's own counters.
			if (options.CountRules)
			{
				file.Write(RecognizedCounter);
				file.Line();
			}

			// The thread's list for a reading's ties, where some machine writes ties at all. Ties are taken back past
			// the first so many by a reader by methods, of a reading it replays, and by the engine that reads tokens
			// again, of a reading it begins again with the endings of its calls (Machine.CallEnds.cs).
			if (moreField)
			{
				var direct = machines.Exists(static compiled => compiled.Direct);
				var untied = direct || valuing is { RemembersCallEnds: true };

				file.Write(Region(Region(Region(Region(Region(TiesSupport, "tied", tracing is not null), "handed", tracing is null), "counted", options.CountRules), "direct", direct), "untied", untied));
				file.Line();
			}

			if (tracing is not null)
			{
				var traced = TraceSupport(tracing, quietField, moreField, lexical is not null, saidTables is { Used: true });

				// A trace says where it is as a line and a column, which over segments are a segment
				// and an offset in it (SegmentEmitter).
				file.Write(graph.Segmented ? Segmented(traced) : traced);
				file.Line();
			}
		}

		// What a buffered reader reads its input through, and the view of it a recognizer of the host takes,
		// where one takes it (ParserInputOf).
		var inputNeeded = inputViewed || machines.Exists(static compiled => compiled.Machine.BufferedInput);

		if (!options.SharedTypes && !(inputViewed && inputInHost))
		{
			if (inputNeeded)
				file.Write(ParserInputSource);

			if (inputViewed)
				file.Write(ParserInputOf(
					(options.Suffix is { Length: > 0 } ? options.InputDeclaredInReading : options.InputDeclared) &&
						!options.AccessUnstated.Contains("ParserInput")));
		}

		// The limits a caller may change at run time: what the readers and the buffered overloads read as a
		// parse begins, defaulting to the [Gram] values written below. One set for every reading of a host that
		// agrees with the first on those values, in the host, which the classes of the others read by its simple
		// name; a reading that says other values declares its own.
		var limitsNeeded   = graph.Publications.Count > 0 || machines.Count > 0;
		var limitsShared   = options.SharedTypes && options.SharesLimits;
		var limitsBuffered = machines.Exists(static compiled => compiled.Machine.BufferedInput);

		// What this reading reads from the host, where the host writes it for all of its readings.
		if (options.SharedTypes && context is not null)
			context.SharedNeeds =
				(spanNeeded ? SharedNeeds.Span : 0) |
				(spanShown ? SharedNeeds.SpanShown : 0) |
				(graph.Publications.Count > 0 ? SharedNeeds.Match : 0) |
				(graph.Publications.Count > 0 && graph.LocationsPerCall ? SharedNeeds.ReadingEnd : 0) |
				(inputNeeded ? SharedNeeds.Input : 0) |
				(inputViewed ? SharedNeeds.InputView : 0) |
				(options.Inherits ? SharedNeeds.Hides : 0) |
				(limitsNeeded && limitsShared ? SharedNeeds.Limits : 0) |
				(limitsNeeded && limitsShared && limitsBuffered ? SharedNeeds.BufferedLimits : 0) |
				(graph.Publications.Count > 0 && byRule ? SharedNeeds.Said : 0);

		if (limitsNeeded && !limitsShared)
		{
			file.Write(LimitsSupport(options.MaxRetained, options.Stacks, limitsBuffered, options.Depth));
			file.Line();
		}

		if (limitsBuffered)
		{
			// What a streaming overload takes where its caller passes null: the grammar's own
			// [Gram(MaxBufferedInputLength, InitialBufferSize)], read-only here, overridden per call.
			file.Line("/// <summary>What a buffered parse retains at most where a call does not say ([Gram(MaxBufferedInputLength)]).</summary>");
			file.Line($"internal const int DefaultMaxBufferedInputLength = {options.MaxRetained.ToString(System.Globalization.CultureInfo.InvariantCulture)};");
			file.Line("/// <summary>A buffered parse's initial capacity where a call does not say ([Gram(InitialBufferSize)]).</summary>");
			file.Line($"internal const int DefaultInitialBufferSize = {options.BufferSize.ToString(System.Globalization.CultureInfo.InvariantCulture)};");
			file.Line();
		}

		// A buffer's trace hook calls the engine's own, which is written only where an engine is:
		// a buffer read by methods alone goes without it.
		var engined = machines.Exists(static compiled => !compiled.Flat && !compiled.Direct) || valuing is not null;

		// And one that counts line breaks as it lets input go, where a recovery asks for a line or
		// a column, or for the message that says one: what it has let go it can no longer read.
		// Bytes are asked only for the message (ByteRefusal), which counts a byte a column.
		var locating = Locating(graph) || Wording(graph);

		// The room of a literal read on only while what is held agrees with it, where a reader asks
		// for one (Machine.BufferedRoom).
		var textRooms  = machines.Exists(static compiled => compiled.Machine.BufferedInput && !compiled.Machine.BufferedBytes && compiled.Machine.RoomsLiterals);
		var bytesRooms = machines.Exists(static compiled => compiled.Machine.BufferedBytes && compiled.Machine.RoomsLiterals);

		if (machines.Exists(static compiled => compiled.Machine.BufferedInput && !compiled.Machine.BufferedBytes))
			file.Write(Located(Region(engined ? BufferedTextClass : WithoutEngineTrace(BufferedTextClass), "literalroom", textRooms), locating));
		if (machines.Exists(static compiled => compiled.Machine.BufferedBytes))
			file.Write(Located(Region(engined ? BufferedByteClass() : WithoutEngineTrace(BufferedByteClass()), "literalroom", bytesRooms), locating));

		if (Streaming(graph, overKinds))
		{
			var window = Region(Region(WindowClass, "behind", LooksBehind(graph)), "origin", TellsOrigin(graph, overKinds));

			file.Write(graph.Segmented ? Segmented(window) : window);
			file.Line();
			file.Write(graph.Segmented ? Segmented(LinesClass) : LinesClass);
			file.Line();
		}

		if (graph.Segmented)
		{
			file.Write(SegmentSupport(
				NodeWalk.CallsTheHost(graph),
				readsWhole: graph.Publications.Any(publication => publication.Joined && !StreamsOverSegments(publication)),
				readsTried: graph.Publications.Any(static publication => publication.Joined && publication.Kind == PublishKind.Parse)));
			file.Line();
		}

		if (Reporting(graph))
		{
			file.Write(RecoveredHook);
			file.Line();
		}

		if (Locating(graph) || Wording(graph))
		{
			file.Write(graph.Segmented ? Segmented(LocateHelper) : LocateHelper);
			file.Line();
		}

		// What a rejected element is told about where it stopped (§8.2), each piece only where
		// a recovery says it: the sets, the words a factory asks for, and the message.
		if (Explaining(graph))
		{
			// What the continuation wanted beside what the element wanted, where a stream or a yield's step says it.
			file.Write(Region(ExpectingHelper, "continued",
				graph.Publications.Any(static one => one.YieldRecovery) || Streaming(graph, overKinds)));
			file.Line();

			// Kept by the place it stopped where the element is built after the parse: by the
			// engine, and by the tape's walk.
			if (machines.Exists(static compiled => !compiled.Flat && !compiled.Direct && compiled.Machine.KeepsExpectations) ||
				machines.Exists(static compiled => compiled.Direct && compiled.Machine.TapeKeepsExpectations))
			{
				file.Write(RecalledHelper);
				file.Line();
			}

			if (graph.Recoveries.Values.Any(static recovery => recovery.Asks.Contains("parserExpected")))
			{
				file.Write(ExpectedHelper);
				file.Line();
			}

			if (graph.Recoveries.Values.Any(static recovery => recovery.Factory is null || recovery.Asks.Contains("parserMessage")))
			{
				file.Write(RejectedHelper);
				file.Line();
			}
		}

		// The lexical half: the machine that reads characters and answers with kinds, the
		// seam it skips between them, and the loop that puts the two together. Written here
		// rather than beside the publications because every publication of a split grammar
		// calls the same one.
		if (lexical is not null)
		{
			file.Write(Lexical(lexical, valuing, utf8, expectedSets, plan.Machines.Single(static one => one.Name == SeamPlanName)));
			file.Line();
		}

		// One runtime for the file however many machines there are: the arena, the value
		// tables and the links are the parser's, not a machine's, and a machine that lowered
		// needs none of them. The tables have to be the union — every machine numbers a type
		// by where it sits in this list, so they must all be looking at the same list.
		if (machines.Exists(static compiled => compiled.Direct))
		{
			// The memo of failures is on the tape too, and counts in its bound where a machine keeps one.
			var memoises = machines.Exists(static compiled => compiled.Direct && compiled.Machine.Memoises);

			// And the memo of successes beside it, where some machine remembers those.
			var keeps = machines.Exists(static compiled => compiled.Direct && compiled.Machine.Keeps);

			var expectations = machines.Exists(static compiled => compiled.Direct && compiled.Machine.TapeKeepsExpectations);

			// A reader that tells its rejected elements what they wanted marks where each turn began,
			// and a refusal records a set the turn says again though it was said there before.
			var turns = machines.Exists(static compiled => compiled.Direct && compiled.Machine.ReadsExplainedRecovery);

			// The snapshot a give-back takes and restores is the tape's, and it puts the watermarks of
			// what a guard built back with the log only in a machine whose guards build: each form is
			// written where some machine of the file uses it.
			var tape     = machines.FindAll(static compiled => compiled.Direct && compiled.Plan.Carrier?.Immediate != true);
			var builds   = tape.Exists(static compiled => compiled.Machine.BuildsDuringRecognition);
			var rewinds  = tape.Exists(static compiled => !compiled.Machine.BuildsDuringRecognition);
			var regioned = Region(Region(Region(Region(DirectSupport, "rewind", rewinds), "rewindbuilt", builds), "snap", tape.Count > 0), "counted", options.CountRules);

			// A reading that is quiet writes down how far it got where the reading after it tries the
			// turns behind shut doors from there (Machine.KeepsDoors); a trace build keeps every reading as it was.
			var furthest = (quiets || machines.Exists(static compiled => compiled.Machine.Quiets)) && tracing is null;

			// Where a way's reading stood, where some reader replays a run or a repetition's turns in
			// one move (Machine.KeepsPlaces), and counted in the tape's bound with the rest.
			var places = machines.Exists(static compiled => compiled.Direct && compiled.Machine.KeepsPlaces);

			// And what writes down a turn that opens ways of its own (Machine.ChainsTurns).
			var chains = machines.Exists(static compiled => compiled.Direct && compiled.Machine.ChainsTurns);

			// The ceiling a turn written down began under, where some reader steps over turns that may
			// move it (Machine.KeepsCeilings), and the turns of a repetition that keeps no way per turn
			// (Machine.StepsTurns).
			var ceilings = machines.Exists(static compiled => compiled.Direct && compiled.Machine.KeepsCeilings);
			var stepped  = machines.Exists(static compiled => compiled.Direct && compiled.Machine.StepsTurns);

			// Where a sealed stretch begins, beside the way it ends at, where some reader seals: a
			// seal or a retry steps over a stretch already spent in one move. Read off what the
			// readers wrote — this file and the parts a split file has moved its methods into, all of
			// which are written by now — and not flagged where a seal is emitted: such a flag also went
			// up for grammars whose written readers seal nothing (RFC 9110, JSON), which would have
			// cost them the pointers for nothing.
			var seals = file.ToString().Contains("ways.Seal(")
				|| separated.Exists(static part => part.Contains("ways.Seal("));

			// What says a lexeme's name over what its call recorded, where some reader's plan holds a call that does.
			var named = machines.Exists(static compiled => compiled.Direct && compiled.Plan.Sites?.All().Any(static place => place.Site is LexemeSite) == true);

			// What gives back what such a call recorded, kept as three numbers (Refuse_DotGram_Gave).
			var gave = file.ToString().Contains("_Gave(ref failure", StringComparison.Ordinal)
				|| separated.Exists(static part => part.Contains("_Gave(ref failure", StringComparison.Ordinal));

			// And its form for a parser that reads tokens.
			var namedKinds = machines.Exists(static compiled => compiled.Direct && compiled.Machine.OverKinds && compiled.Plan.Sites?.All().Any(static place => place.Site is LexemeSite) == true);

			// The store of the memo's units, where some reader wrote to it, and how its readings end (Support.MemoUnits.cs).
			var units    = machines.Exists(static compiled => compiled.Direct && compiled.Machine.WritesUnits);
			var measured = machines.Exists(static compiled => compiled.Direct && compiled.Machine.MeasuresUnitWork);

			file.Write(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(Region(regioned, "units", units), "looked", looked), "nolooked", !looked), "marks", graph.State is not null), "memo", memoises), "kept", keeps), "expectations", expectations), "turn", turns), "noturn", !turns), "furthest", furthest), "places", places), "placechain", chains), "ceilings", ceilings), "turnsteps", stepped), "sealskip", seals), "nosealskip", !seals), "growinline", !seals && !stepped), "growcall", seals || stepped), "stampgrow", stepped && !seals), "named", named), "namedkinds", namedKinds), "gave", gave), "tiedhere", named || gave)
				.Replace("/*DEEPER*/", DeeperSpares.ToString(System.Globalization.CultureInfo.InvariantCulture))
				.Replace("\t/*UNITS*/", (MemoUnitsSupport + (measured ? MemoUnitsMeasuredEnd : MemoUnitsEnd)).TrimEnd('\r', '\n'))
				.Replace("/*TIEDHERE*/", Machine.TiedHere)
				.Replace("/*MEMOROOM*/", memoises ? " + ways.Memo.Length * 2L" + (keeps ? " + ways.Kept.Length + ways.KeptValues.Length * 2L" : "") : "")
				.Replace("/*PLACESROOM*/",
					(places ? " + ways.Places.Length" : "") +
					(ceilings ? " + ways.Ceilings.Length" : "") +
					(stepped ? " + ways.Stamps.Length + ways.Notes.Length + ways.Turns.Length" : ""))
				.Replace("/*SKIPROOM*/", seals ? " + ways.Skip.Length" : "")
				// Two integers a way on the tape, and beside it two more where the places are kept, one
				// where the ceilings are, and three where repetitions are stamped and their turns written
				// down: one for a stamp and two for a turn. What a replay wrote down for a repetition it
				// found stamped is counted as it was written, eight integers each.
				.Replace(
					"/*WAYWIDTH*/2L",
					(2 + (places ? 2 : 0) + (ceilings ? 1 : 0) + (stepped ? 3 : 0)).ToString(System.Globalization.CultureInfo.InvariantCulture) + "L")
				// A refusal a recording reading records is told to the sink, where the build traces.
				.Replace("\t/*REFUSED*/\r\n", tracing is null ? "" : "\tfailure.Trace?.Refused(at, expected);\r\n\r\n")
				.Replace("\t/*REFUSED*/\n", tracing is null ? "" : "\tfailure.Trace?.Refused(at, expected);\n\n")
				.Replace("/*MEMOUSED*/", (memoises ? " + ways.MemoUsed * 2L" + (keeps ? " + ways.KeptUsed + ways.KeptPeak * 2L" : "") : "") + (stepped ? " + ways.Noted * 8L" : ""))
				.Replace(
					"/*REACH*/",
					readsRecovery
						? "if (at > failure.Reach)" + Lines.Ending + "\t\t\t\tfailure.Reach = at;" + Lines.Ending + Lines.Ending + "\t\t\t"
						: ""));
			file.Line();

			// Each carrier's own store, where its machines rent one: the tables the tape's
			// walk fills, or the stacks an immediate parse gathers on. Asked of the carrier
			// rather than switched on here, so that a carrier renting nothing — one that
			// keeps what it read in the reader — writes nothing, and two machines carrying
			// the same way write it once.
			Machine.ShareImmediateStacks(machines.Where(static compiled => compiled.Direct).Select(static compiled => compiled.Machine));
			Machine.ShareDirectStores(machines.Where(static compiled => compiled.Direct).Select(static compiled => compiled.Machine));
			var stores = new List<string>();

			foreach (var compiled in machines)
			{
				if (!compiled.Direct)
					continue;

				var store = compiled.Machine.CarrierStore(tables, graph.State);

				if (store.Length > 0 && !stores.Contains(store))
					stores.Add(store);
			}

			foreach (var store in stores)
			{
				file.Write(store);
				file.Line();
			}
		}

		// The engine's runtime — the pooled parser, its arena and the pooling hooks over it —
		// is written only where a machine runs on the engine, the valuing machine over the
		// characters included. A file rendered by methods throughout carries none of it:
		// the tape above is all those methods need, and a class a consumer cannot reach from
		// any parse is two hundred lines to compile for nothing. A host that had implemented
		// the hooks over such a file loses them with the class, which is right — what they
		// rented, nothing rents.
		if (machines.Exists(static compiled => !compiled.Flat && !compiled.Direct) || valuing is not null)
			file.Write(ParserRuntime(
				graph.Climbing.Count > 0,
				// The valuing machine's own guards too: one that reads a capture's value inside a terminal the lexer
				// measures or reads again builds that value as it reads, through the parser both machines write into.
				machines.Exists(static compiled => compiled.Machine.Caches) || valuing is { Caches: true },
				// The valuing machine's own marks too: a terminal `with state` whose value reads
				// `parserState` places them in the reading again, where the syntax may place none.
				machines.Exists(static compiled => compiled.Machine.UsesMarks) || valuing is { UsesMarks: true },
				tables,
				Locating(graph) || Wording(graph),
				machines.Exists(static compiled => !compiled.Flat && !compiled.Direct && compiled.Machine.KeepsExpectations),
				machines.Exists(static compiled => !compiled.Flat && !compiled.Direct && compiled.Machine.KeepsTurns),
				machines.Exists(static compiled => !compiled.Flat && !compiled.Direct && compiled.Machine.Places),
				machines.Exists(static compiled => !compiled.Flat && !compiled.Direct && compiled.Machine.PlacesLines),
				EngineTypes(machines, valuing),
				machines.Exists(static compiled => !compiled.Flat && !compiled.Direct && compiled.Machine.HoldsOrdered)));

		// What is said about the carrier, said here: which carrier a machine took is settled by what
		// it turned out to hold, and nothing before the readers are written knows.
		if (diagnostics is not null)
			Told(diagnostics, requested, carrier, machines, graph, overKinds, options.ConstructionsMayThrow, options.Direct);

		if (carriers is not null)
		{
			if (requested == CarrierKind.Auto)
			{
				Carriers(carriers, machines, replay, graph);
			}
			else
			{
				// What was asked for, and whether it was given: a carrier that refused the grammar
				// (GRAM5007) left it on the tape, and a report saying only what was asked read as the
				// carrier the parser has.
				var given = carrier != CarrierKind.Immediate ||
					(machines.Exists(static one => one.Direct) &&
						machines.TrueForAll(static one => !one.Direct || one.Plan.Carrier?.Immediate == true));

				carriers.Add($"carrier: {carrier.ToString().ToLowerInvariant()}{(given ? "" : " refused")}, the author's" +
					Points(graph, null));
				Memoised(carriers, [.. machines.Where(static one => one.Direct)]);
				Sites(carriers, [.. machines.Where(static one => one.Direct)]);
			}
		}

		// The bits of every mask of categories something wrote a test of, known like the sets below
		// only once everything is written, the parts of a divided file included.
		var emission      = Ambient.Current.Emission!;
		var categoryMasks = emission.CategoryMasks;

		Ambient.Current.Emission = null;

		if (CategoryTests(categoryMasks) is { Length: > 0 } categoryTests)
		{
			file.Line();
			file.Write(categoryTests);
		}

		// The methods of the author's that the generated readers call, each through a method of its
		// own whose parameters carry names the author cannot have used (HostCall).
		var hostCalls = emission.HostCalls;

		if (hostCalls is { Count: > 0 })
			foreach (var declaration in hostCalls.Values)
			{
				file.Line();
				file.Write(declaration);
			}

		// The sets every machine's refusals name, last: what a machine writes a call to is known
		// only once all of them are written, the lexical half's included.
		if (expectedSets.Render(utf8) is { Length: > 0 } sets)
		{
			file.Line();
			// Kept where a set is still asked for by its number (Unused).
			file.Write(sets.EndsWith("\n", StringComparison.Ordinal) ? $"\t\t// <used {ExpectedSets.Accessor}>{Lines.Ending}{sets}\t\t// </used>{Lines.Ending}" : sets);
		}

		// And the recorder the readers that say refusals by the rule record into, with the places of the grammar.
		if (saidTables is { Used: true })
		{
			file.Line();

			// What a quiet reading calls, where some reader reads quietly first and keeps how far it got (Machine.KeepsDoors):
			// as the old support's own form of it is written.
			var furthest = (quiets || machines.Exists(static compiled => compiled.Machine.Quiets)) && tracing is null;

			file.Write(RefusalsOf(saidTables, Machine.SaidItem, looked, furthest, tracing is not null, options.CountRules));
		}

		while (scope.Count > 0)
			scope.Pop().Dispose();

		// Every value table the machines named by its type, said as its number in the one
		// order they all share — which is only known now (Machine.TableName).
		var written = Numbered(file.ToString(), tables);

		// The walks a literal the input ends inside calls (Machine.Reached, Machine.Further), where
		// nothing written calls them: a machine compiled once and written another way, or a seam
		// read only by its scanners, keeps what the compile it did not use asked for. Before the
		// suppressions, which are decided by what assigns a field.
		written = Unwalked(written, separated);

		// The support a reader that says refusals by the rule no longer calls: what only the old sets of what was wanted
		// needed, where every reader of the file records into the recorder instead, and the recorder's own parts that
		// no reading of this grammar reaches. Left out with the suppressions below, in the one copy they make.
		var unused = Unused(written, separated, saidTables is { Used: true });

		// And the suppressions, which could not be decided where the fields were written: a
		// field is emitted where the capability is present, and its suppression is needed only
		// where no assignment site was emitted. Observed rather than derived (Assigned), and
		// answered here because this is the earliest the answer exists.
		written = Suppressed(written, unused);

		// A mark stands for a state whose final name was not known when it was written, and
		// `Settle` puts the name in. One that reaches here would be a control character in
		// the consumer's source — so it is caught here, where the failure names the
		// generator, rather than there, where it names nothing.
		if (written.IndexOf('\u0001') >= 0)
			throw new InvalidOperationException(
				"A state mark reached the generated file, which means a body was written " +
				"and never settled (Machine.Graph.cs).");

		if (diagnostics is not null)
		{
			// A grammar cut in two is cut to be read by methods. A machine the methods refused
			// runs on the engine, which reads the same committed reading over kinds (§4) and
			// is the slower rendering — so the grammar is told which rule cost it that.
			if (lexical is not null)
				foreach (var compiled in machines)
					if (!compiled.Direct && !compiled.Flat && compiled.Machine.Refusal is var (rule, why))
					{
						var at = (rule ?? compiled.Publications[0].Rule).Declaration?.At ?? default;

						diagnostics.Add(new GramDiagnostic(
							Machine.Backtracks,
							$"'{graph.Origin(rule ?? compiled.Publications[0].Rule).Name}' cannot be read by methods because " +
							$"{why}, so this grammar's syntactic half runs on the shared engine. It reads what " +
							"the methods would — a rule's answer stands, and a choice or a repetition that has " +
							"matched is revisited only inside a rule marked '?' (docs/syntax.md §4) — but it is " +
							"the slower rendering.",
							at.Position, at.Length, GramSeverity.Warning));
					}

			foreach (var compiled in machines)
				foreach (var warning in compiled.Machine.Oversized)
					diagnostics.Add(warning);

			if (sharedChoices is not null)
				SharedRecursionTold(graph, sharedChoices, machines, diagnostics);

			Oversee(
				written,
				machines.Count > 0 ? machines[0].Machine.Anchor : null,
				diagnostics);
		}

		if (separated.Count > 0)
		{
			// Repeat only the namespace/imports and partial declarations. Attributes,
			// fields, initializers and constructors remain in the original file.
			var header = new Writer(options.Namespace is null ? 0 : 1);
			var closing = new Stack<IDisposable>();
			foreach (var part in classParts)
				closing.Push(header.Block($"partial class {part}"));
			if (options.Suffix is { Length: > 0 })
				closing.Push(header.Block(SuffixClass(options.Suffix, options.SuffixDeclared)));
			var opening = written.Substring(0, namespaceEnd) + header.ToString();
			var closeAt = header.Length;
			while (closing.Count > 0)
				closing.Pop().Dispose();
			var ending = header.ToString().Substring(closeAt) + (options.Namespace is null ? "" : "}" + Lines.Ending);
			foreach (var methods in separated)
			{
				var part = Numbered(opening + methods + ending, tables);
				if (part.IndexOf('\u0001') >= 0)
					throw new InvalidOperationException("An unsettled state mark reached a generated source part.");
				Oversee(part, machines.Count > 0 ? machines[0].Machine.Anchor : null, diagnostics);
				sourceParts!.Add(Finished(part, options.Checks, options.Steps));
			}
		}

		// What was printed is what was planned: every machine of the plan wrote something, and none
		// was printed without a plan (Machine.Printing).
		foreach (var compiled in machines)
			if (!compiled.Machine.Printed)
				throw new InvalidOperationException($"The plan holds '{compiled.Plan.Name}', and nothing of it was printed.");

		if (valuing is { Printed: false })
			throw new InvalidOperationException("The plan holds the machine that reads a token again, and nothing of it was printed.");

		// Last, so that every offset taken in the text above is an offset in the text it was taken in.
		return Finished(written, options.Checks, options.Steps);
	}

	/// <summary>
	/// A namespace or a type the grammar imports, as the generated file writes it inside the host's
	/// namespace: the framework's from <c>global::</c>.
	/// </summary>
	/// <remarks>
	/// A directive inside a namespace reads a name from that namespace outward, so <c>System.Text</c>
	/// found a type <c>System</c> the host declared there before the framework's namespace, and the
	/// file did not build (CS0426) — where the same directive at the head of the host's own file reads
	/// it from the root. The framework's roots, <c>System</c> and <c>Microsoft</c>, are written from
	/// <c>global::</c> wherever they begin a name — <c>@using System;</c> itself, and the arguments of a
	/// generic one; any other
	/// name is written as the grammar wrote it, which may mean a namespace of the host's own.
	/// </remarks>
	internal static string Rooted(string name)
	{
		return FrameworkRoot.Replace(name, "global::$1");
	}

	static readonly System.Text.RegularExpressions.Regex FrameworkRoot =
		new(@"(?<![\w.:@])((?:System|Microsoft)(?![\w]))", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

	/// <summary>
	/// The import of an included grammar's host, by its name under the root it is reached from
	/// (<c>global::App.G</c>, or <c>X::App.G</c> through an extern alias): the directive stands inside
	/// the host's namespace, where an unrooted name is read from that namespace outward, and
	/// <c>App.G</c> inside <c>namespace App</c> would be <c>App.App.G</c> once there is an <c>App.App</c>.
	/// </summary>
	internal static string StaticImport(string import)
	{
		return "using static " + import + ";";
	}

	/// <summary>
	/// The extern aliases the imports are rooted at, which a file declares before anything else; not
	/// <c>global</c>, which needs no declaring.
	/// </summary>
	internal static IEnumerable<string> ExternAliases(IReadOnlyList<string> imports)
	{
		var said = new HashSet<string>(StringComparer.Ordinal);

		foreach (var import in imports)
			if (import.IndexOf("::", StringComparison.Ordinal) is var root && root > 0 &&
				import.Substring(0, root) is var alias && alias != "global" && said.Add(alias))
			{
				yield return "extern alias " + alias + ";";
			}
	}

	/// <summary>
	/// The head of the nested class a second reading is compiled into: public unless the author declared
	/// it, whose declaration then says who may see it.
	/// </summary>
	internal static string SuffixClass(string suffix, bool declared)
	{
		return declared ? $"static partial class {suffix}" : $"public static partial class {suffix}";
	}

	static void EmitEngine(Writer file, Machine machine, string engine)
	{
		var methods = machine.RenderEngine(engine, field => { file.Line(field); file.Line(); });
		file.Methods(methods);
	}

	/// <summary>The file with every value table said by its number rather than by its type.</summary>
	/// <remarks>
	/// Once, here, because only here is the order every machine agreed on known. A type the
	/// file keeps no table for is the generator's mistake, and it says so rather than writing
	/// a number that reads another table.
	/// </remarks>
	static string Numbered(string text, IReadOnlyList<string> tables)
	{
		var open = text.IndexOf(Machine.TableOpens);

		if (open < 0)
			return text;

		var into = new StringBuilder(text.Length);
		var from = 0;

		while (open >= 0)
		{
			var close  = text.IndexOf(Machine.TableCloses, open);
			var type   = text.Substring(open + 1, close - open - 1);
			var number = -1;

			for (var at = 0; at < tables.Count; at++)
			{
				if (tables[at] == type)
				{
					number = at;

					break;
				}
			}

			if (number < 0)
				throw new InvalidOperationException($"A value table for '{type}' was named, and the file keeps none.");

			into.Append(text, from, open - from).Append(number.ToString(System.Globalization.CultureInfo.InvariantCulture));

			from = close + 1;
			open = text.IndexOf(Machine.TableOpens, from);
		}

		return into.Append(text, from, text.Length - from).ToString();
	}

	static string LanguageDescriptorAttribute(
		RecognitionGraph graph,
		string languageId,
		string source,
		string classifications,
		string recognitionContract)
	{
		return "[global::DotGram.GramLanguageDescriptorAttribute(" +
		$"3, {Quoted(languageId)}, \"{Hash(source)}\", " +
		$"\"{Base64(source)}\", \"{Base64(Entries(graph))}\", \"{Base64(classifications)}\", " +
		$"\"{Base64(recognitionContract)}\")]";
	}

	static string Entries(RecognitionGraph graph)
	{
		return string.Join(
		"\n",
		graph.Publications.Select(publication =>
			publication.MethodName + "\t" + publication.Kind + "\t" + publication.Rule.Name));
	}

	static string Base64(string value)
	{
		return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
	}

	static string Hash(string value)
	{
		using var sha = SHA256.Create();
		var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
		var text = new StringBuilder(bytes.Length * 2);

		foreach (var item in bytes)
			text.Append(item.ToString("x2"));

		return text.ToString();
	}

	/// <summary>
	/// One directive (docs/syntax.md §6). <c>parse</c> makes an asserting method and an
	/// asking one; <c>find</c> makes a sequence.
	/// </summary>
	/// <remarks>
	/// No <c>out</c> parameters anywhere: what a match has to say goes in
	/// <see cref="MatchType"/>, where the next thing it has to say is a field rather than
	/// another parameter on every signature.
	/// </remarks>
	/// <summary>
	/// One machine's recognizers: the lowered methods where it lowered, and the engine, its
	/// wrappers and its probes where it did not.
	/// </summary>
	/// <remarks>
	/// Called once per published rule. The dictionaries are the file's rather than this
	/// machine's, because what fills them here is read again where the streaming entry
	/// points are written, and they are keyed by rule, which belongs to one machine.
	/// </remarks>
	static void EmitRecognizers(
		Writer file,
		RecognitionGraph graph,
		ResultTypes results,
		Compiled compiled,
		Dictionary<(RuleSymbol Rule, int Stage), (string Name, int Entry)> continuationProbes,
		Dictionary<(RuleSymbol Rule, int Stage), (string Name, int Entry)> streamedParts,
		Dictionary<RuleSymbol, (string Name, int Entry)> streamedSyncs,
		bool overKinds)
	{
		var machine = compiled.Machine;
		var engine  = compiled.Engine;

		if (machine.BufferedInput && compiled.Direct)
		{
			// The reader over the buffer, entered under the name the buffered publication calls:
			// the same parameters in the same order as the engine's wrapper takes them.
			file.Methods(machine.RenderReader(compiled.Publications));

			foreach (var publication in compiled.Publications)
			{
				var whole  = publication.Kind == PublishKind.Parse;
				var core   = EntryOf(publication.Rule, whole, machine.Tag);
				var type   = machine.Results.QualifiedOf(publication.Rule);
				var climbs = graph.Climbing.ContainsKey(publication.Rule);
				var reads  = (machine.UsesReading ? ", int parserReading" : "") + (machine.UsesLocating ? ", int parserLocating" : "");
				var passes = (machine.UsesReading ? ", parserReading" : "") + (machine.UsesLocating ? ", parserLocating" : "");
				var context = machine.UsesContext ? $", {graph.Context} context" : "";

				file.Line();
				file.Line(
					$"static int {BufferedMethod(publication, machine.BufferedBytes, machine.InPlace)}({machine.InputType} text, int pos{(climbs ? ", int power" : "")}, " +
					$"ref {FailureType} failure{(type is null ? "" : $", out {type} value")}{context}{reads}) =>");
				file.Then(
					$"{core}(text, pos{(climbs ? ", power" : "")}, ref failure{(type is null ? "" : ", out value")}" +
					$"{(machine.UsesContext ? ", context" : "")}{passes});");
			}

			return;
		}

		if (machine.BufferedInput)
		{
			foreach (var publication in compiled.Publications)
				machine.Register(publication.Rule, whole: publication.Kind == PublishKind.Parse);
			EmitEngine(file, machine, engine);
			file.Write(machine.RenderScanners());
			foreach (var publication in compiled.Publications)
				file.Write(machine.RenderWrapper(publication.Rule, BufferedMethod(publication, machine.BufferedBytes, machine.InPlace), engine, whole: publication.Kind == PublishKind.Parse));
			return;
		}

		// This machine's own, unlike the dictionaries: what it holds is read only here, to
		// decide which rules need a wrapper besides the published ones. Shared, a machine
		// would try to wrap a rule that belongs to another and does not exist in this one.
		var streamedRules = new HashSet<RuleSymbol>();

		// What this machine added, kept apart from what the file holds: the
		// dictionaries are read again where the streaming entry points are written, so
		// every machine writes into them, but each may only emit its own — a probe
		// belongs to the states it probes.
		var mine = new List<(string Name, int Entry, bool Sync)>();

		if (compiled.Direct)
		{
			file.Methods(machine.RenderReader(compiled.Publications));

			// The scanners a reader asks before a rule's method (Machine.ScanFirst) are methods of their own, the same
			// as when the engine or a flat method calls them.
			var scanners = machine.RenderReaderScanners();

			if (scanners.Length > 0)
				file.Write(scanners);

			return;
		}

		if (compiled.Flat)
		{
			var rendered = new HashSet<(RuleSymbol Rule, bool Whole)>();

			foreach (var publication in compiled.Publications)
			{
				var whole = publication.Kind == PublishKind.Parse;

				if (!rendered.Add((publication.Rule, whole)))
					continue;

				// Under the name the caller uses, with no wrapper between: the valueless
				// form has nothing for a wrapper to do, and the valued form carries the
				// same `out` parameter the wrapper would otherwise have added.
				var name = whole ? WholeOf(publication.Rule) : MethodOf(publication.Rule);

				// Plain or with its value, as the plan lowered it.
				file.Write(!compiled.Plan.FlatValued[publication]
					? machine.RenderFlat(publication.Rule, name, whole)
					: machine.RenderFlatValued(publication.Rule, name, whole));
				file.Line();
			}

			// The scanners the flat states call are methods of their own, the same as
			// when the engine calls them.
			var flatScanners = CalledScanners(file, machine.RenderScanners(), graph.Segmented);

			if (flatScanners.Length > 0)
				file.Write(flatScanners);
		}



		if (!compiled.Flat && !compiled.Direct)

		{

			foreach (var publication in compiled.Publications)

			{

				// A machine that reads only from a position has no whole entry to compile: the whole
				// reading is the flat machine's, and its root here would be states nothing enters.
				machine.Register(
					publication.Rule, publication.Kind == PublishKind.Parse && !compiled.PositionalOnly);



				if (publication.Kind != PublishKind.Parse || !Streams(graph, publication, overKinds) ||

					StagesOf(graph, publication.Rule) is not { } stages)

					continue;



				for (var stage = 0; stage < stages.Count; stage++)

				{

					// The seam of a spaced collection is read by the driver between the
					// elements it hands over, so it needs a recognizer under its own name.
					if (stages[stage].Seam is { } seamRule)
					{
						streamedRules.Add(seamRule);
						machine.Register(seamRule, whole: false);
					}

					if (stages[stage].Rule is { } stagedRule)

					{

						streamedRules.Add(stagedRule);

						machine.Register(stagedRule, whole: false);

					}

					// A part is the rule's, not the publication's: every streamed form of the
					// rule reads the same stages, so the second publication of it reuses the
					// recognizer the first registered rather than declaring it again.
					else if (!streamedParts.ContainsKey((publication.Rule, stage)))

					{

						var part = WholeOf(publication.Rule, "WholePart", stage);

						var at = machine.Register(stages[stage].Turn ?? stages[stage].Node);

						streamedParts[(publication.Rule, stage)] = (part, at);
						mine.Add((part, at, Sync: false));
					}



					// Only the marked repetition asks the rest of the rule first: §8.2 makes it
					// possessive and lets the continuation refuse each element. Any other one is read
					// greedily, as over a string, and a continuation that recovers would otherwise
					// take its first element for a bad one of its own.
					if (!stages[stage].Repeated || !graph.Recoveries.ContainsKey(stages[stage].Node) ||
						continuationProbes.ContainsKey((publication.Rule, stage)))

						continue;



					var suffix = new List<Node>(stages.Count - stage - 1);



					for (var after = stage + 1; after < stages.Count; after++)

						suffix.Add(stages[after].Node);



					// A parse continuation includes the implicit end-of-input check, and the
					// trivia a whole parse allows before it.
					if (graph.Trivia.TryGetValue(publication.Rule, out var trailing))
						suffix.Add(trailing);

					suffix.Add(new Node.Lookahead(false, new Node.Element(true, [], [], [])));

					var continuation = suffix.Count switch

					{

						0 => new Node.Empty(),

						1 => suffix[0],

						_ => new Node.Sequence(suffix),

					};

					var probe = WholeOf(publication.Rule, "WholeContinue", stage);



					var entry = machine.Register(continuation);

					continuationProbes[(publication.Rule, stage)] = (probe, entry);
					mine.Add((probe, entry, Sync: false));
				}



				// A whole parse allows the rule's trivia before it and after it, as the string reads
				// it (Machine.BodyOf); the driver skips it on either side of the stages.
				if (graph.Trivia.TryGetValue(publication.Rule, out var around) &&
					!streamedParts.ContainsKey((publication.Rule, -1)))
				{
					var name = WholeOf(publication.Rule, "WholeTrivia");
					var at   = machine.Register(around);

					streamedParts[(publication.Rule, -1)] = (name, at);
					mine.Add((name, at, Sync: false));
				}

				if (RecoveryIn(graph, results, publication.Rule) is { } recoveryFound &&

					!streamedSyncs.ContainsKey(publication.Rule))

				{

					var sync = WholeOf(publication.Rule, "WholeSync");

					var at = machine.Register(recoveryFound.Recovery.Sync);

					streamedSyncs[publication.Rule] = (sync, at);
					mine.Add((sync, at, Sync: true));
				}

			}



			EmitEngine(file, machine, engine);

			file.Line();

			var scanners = CalledScanners(file, machine.RenderScanners(), graph.Segmented);

			if (scanners.Length > 0)
				file.Write(scanners);



			var wrappers = new HashSet<(RuleSymbol Rule, bool Whole)>();



			foreach (var publication in compiled.Publications)

			{

				var whole = publication.Kind == PublishKind.Parse;



				if (!wrappers.Add((publication.Rule, whole)))

					continue;

				// A machine that reads only from a position has no whole form to call this.
				if (!compiled.PositionalOnly)
				{
					file.Write(machine.RenderWrapper(
						publication.Rule,
						whole ? WholeOf(publication.Rule) : MethodOf(publication.Rule),
						engine,
						whole));

					file.Line();
				}

				// And the same rule entered where the caller says it begins, which is what a
				// positional overload calls: only where the directive asked for one (§6.3). A
				// grammar that names `eos` publishes no positional overload (SegmentEmitter), so none
				// calls it. The state is already a root — `Register` adds the one that demands no
				// end whatever the publication asked for — so this is a wrapper over it and nothing
				// more.
				// Asked of the rule, not of this directive: two may publish it, one of them positional.
				var positional = compiled.Publications.Any(one =>
					one.Rule == publication.Rule && one.Kind == PublishKind.Parse && one.Positional);

				if (whole && positional && !graph.Segmented && wrappers.Add((publication.Rule, false)))
				{
					file.Write(machine.RenderWrapper(
						publication.Rule, EntryOf(publication.Rule, false, compiled.Tag), engine,
						whole: false));

					file.Line();
				}
			}



			if (compiled.Publications.Count == 0)

				foreach (var rule in graph.Rules)

				{

					file.Write(machine.RenderWrapper(rule, MethodOf(rule), engine, whole: false));

					file.Line();

				}



			foreach (var rule in streamedRules)

				if (wrappers.Add((rule, false)))

				{

					file.Write(machine.RenderWrapper(
						rule,
						MethodOf(graph, rule, machine.Anchor, compiled.Tag),
						engine,
						whole: false));

					file.Line();

				}



			foreach (var probe in mine)
			{
				var entry = machine.Numbered(probe.Entry);

				file.Write(probe.Sync
					? Machine.RenderSyncProbe(
						probe.Name, engine, entry, graph.Climbing.Count > 0, machine.UsesInput,
						machine.UsesContext ? graph.Context : null, machine.UsesLocating)
					: Machine.RenderProbe(
						probe.Name, engine, entry, graph.Climbing.Count > 0, machine.UsesInput,
						machine.UsesContext ? graph.Context : null, machine.UsesLocating));
				file.Line();
			}
		}
	}

	/// <param name="direct">
	/// Whether this machine's rules are read by methods rather than by the engine. Together
	/// with <paramref name="flat"/> it says which of the three renderings stands behind this
	/// publication, and so which entries there are to call — a question the published methods
	/// have to ask now that a rule may be entered at a position as well as at zero.
	/// </param>
	/// <param name="diagnostics">
	/// Where a remark about this publication goes. Null where the caller wants none; an
	/// overload that is not offered says so here, as §6.3's reader overload does.
	/// </param>
	/// <summary>
	/// What stands for <c>parserLocating</c>'s value in a publication's arguments until the form
	/// being written says what it is.
	/// </summary>
	const string LocatingFloor = "\u0001locating\u0001";

	/// <summary>The generic class a per-call located grammar's machines are written in.</summary>
	internal const string ReadingClass = "Reading_DotGram";

	/// <summary>Its arguments: a reading that does not locate, and one that does.</summary>
	internal const string LocatingOff = "LocatingOff_DotGram";

	internal const string LocatingOn = "LocatingOn_DotGram";

	const string PerCallClass = "static partial class " + ReadingClass + "<TLocating> where TLocating : struct";

	/// <summary>
	/// Whether no reading of the grammar can run code its author wrote: no guard and no recovery
	/// factory, and — where the reading builds (<paramref name="building"/>) — no construction in C#
	/// and no constructor or initializer of a type: only the values the generator builds itself, a
	/// sequence or an operand handed on.
	/// </summary>
	/// <remarks>
	/// What a trace build may read for its sink alone and nobody asked for (the tokens before a
	/// lexer stop, read once more) is read only where this holds: a construction or a guard run by
	/// that reading is one the host would see run with a sink and not without. A reading that
	/// builds nothing runs no construction, and is asked with <paramref name="building"/> false;
	/// a guard it asks all the same. Every rule is looked at, reached or not, which errs on the side
	/// of reading nothing.
	/// </remarks>
	static bool RunsNothingOfTheAuthors(RecognitionGraph graph, bool building)
	{
		if (graph.Recoveries.Values.Any(static one => one.Factory is not null))
			return false;

		foreach (var node in NodeWalk.Descendants(graph.Bodies.Values.Concat(graph.Trivia.Values)))
		{
			if (node is Node.Guard)
				return false;

			if (building &&
				node is Node.Construct { How: not (Construction.Sequence or Construction.Operand or Construction.Join) })
				return false;
		}

		return true;
	}

	/// <summary>
	/// What the form of a publication that takes the limits of one call is named: <c>Limited_DotGram_&lt;Name&gt;</c>,
	/// and <c>LimitedTry_DotGram_&lt;Name&gt;</c> for its <c>Try</c>. Null over segments, whose forms over text are the
	/// parser's own and read the class's limits (SegmentEmitter).
	/// </summary>
	/// <remarks>
	/// Every public form of a publication reads with null for its limits, which is the class's own <c>Limits</c>,
	/// read as the parse begins as it always was, and its limited form is the same body with them for a parameter. Code beside the grammar that holds limits of its
	/// own — one parser object of many, each with its own — calls the limited form instead, and nothing about the
	/// class's setting changes for anybody else. Internal, as everything the generator names for itself is.
	/// </remarks>
	internal static string? LimitedOf(Publication publication, bool tries)
	{
		if (publication.Joined)
			return null;

		return Named(tries ? "LimitedTry" : "Limited", publication.MethodName);
	}

	/// <summary>
	/// Opens a form of a publication, whose body the caller writes: where it takes limits, the same body is written
	/// again as the limited form (<see cref="LimitedOf"/>, <see cref="Limiting"/>) when the form is closed. The limited
	/// form's parameters are the public form's after the limits, their defaults left out.
	/// </summary>
	/// <param name="reads">
	/// Whether the body the caller writes reads the limits: a reader that probes the stack, a buffer they bound, or
	/// another limited form handed them. Said by the caller, which writes the reading, and not looked for in the
	/// text, where a rule called <c>limits</c> names methods and messages after itself.
	/// </param>
	/// <param name="lazy">
	/// Whether the body the caller writes is an iterator. Its arguments are then checked at the call and not at the first
	/// <c>MoveNext</c>: the form checks them and returns what a local iterator of the same parameters enumerates, and the
	/// caller writes the body into that iterator. Where there is nothing to check, the form is the iterator itself.
	/// </param>
	static IDisposable Form(Writer file, Publication publication, string returns, string name, string parameters, string? limited, bool reads, bool lazy = false)
	{
		return Form(file, AccessOf(publication), returns, name, parameters, limited, reads, lazy);
	}

	/// <summary>The same, declared as <paramref name="access"/> says rather than as the publication's directive does.</summary>
	/// <remarks>
	/// Every form checks its input, and the grammar's context where its type is not nullable, before anything else: a
	/// null is the caller's mistake, said as <c>ArgumentNullException</c> naming the parameter, whatever form was called.
	/// </remarks>
	static IDisposable Form(Writer file, string access, string returns, string name, string parameters, string? limited, bool reads, bool lazy = false)
	{
		var block  = file.Block($"{access} static {returns} {name}({parameters})");
		var start  = file.Length;
		var checks = NullChecks(parameters);

		foreach (var check in checks)
		{
			file.Line(check.Condition);
			file.Then(check.Throw);
		}

		if (checks.Count > 0)
			file.Line();

		var declared = file.Length;
		var outer    = limited is null
			? block
			: new Limiting(file, start, declared, block, $"{(access == "private" ? "private" : "internal")} static {returns} {limited}(ParserLimits? limits, {WithoutDefaults(parameters)})", reads);

		if (lazy && checks.Count > 0)
		{
			var handsLimits = limited is not null && reads;
			var arguments   = (handsLimits ? "limits, " : "") + "input" + (HasContext(parameters) ? ", context" : "");

			file.Line($"return {LazyIterator}({arguments});");
			file.Line();

			var iterator = file.Block($"static {returns} {LazyIterator}({(handsLimits ? "ParserLimits? limits, " : "")}{WithoutDefaults(parameters)})");

			// The iterator closes before the form does, and so before the form's body is written again as its
			// limited form's.
			return new Closing(iterator, outer);
		}

		return outer;
	}

	/// <summary>What a form reading from a position says it throws where the position is not in the input.</summary>
	const string AtOutside = "/// <exception cref=\"global::System.ArgumentOutOfRangeException\"><paramref name=\"at\"/> is negative or past the end of the input.</exception>";

	/// <summary>The same of a window's length.</summary>
	const string LengthOutside = "/// <exception cref=\"global::System.ArgumentOutOfRangeException\"><paramref name=\"length\"/> is negative or reaches past the end of the input.</exception>";

	/// <summary>What the local iterator of a lazy form is called (<see cref="Form(Writer, string, string, string, string, string?, bool, bool)"/>).</summary>
	const string LazyIterator = "Lazily_DotGram";

	/// <summary>Two blocks closed in turn: the inner one, then the outer.</summary>
	sealed class Closing(IDisposable inner, IDisposable outer) : IDisposable
	{
		public void Dispose()
		{
			inner.Dispose();
			outer.Dispose();
		}
	}

	/// <summary>A check of one parameter against null: the condition and what it throws.</summary>
	readonly record struct NullCheck(string Condition, string Throw);

	/// <summary>
	/// The checks a form with <paramref name="parameters"/> makes first: its <c>input</c>, unless that is a value type
	/// (memory or a span of it), and its <c>context</c>, unless the grammar wrote that type nullable.
	/// </summary>
	/// <remarks>
	/// The context's type is a name the generator never resolves (§7.7), so it may be a struct: it is compared as an
	/// object, which is never null for a struct and which an optimising compiler folds away there, and which calls no
	/// equality operator the type may declare.
	/// </remarks>
	static List<NullCheck> NullChecks(string parameters)
	{
		var checks = new List<NullCheck>();

		foreach (var parameter in Declared(parameters))
		{
			if (parameter.Name == "input" && !Nullable(parameter.Type) &&
				!parameter.Type.StartsWith("global::System.ReadOnlyMemory<", StringComparison.Ordinal) &&
				!parameter.Type.StartsWith("global::System.ReadOnlySpan<", StringComparison.Ordinal))
				checks.Add(new NullCheck("if (input == null)", "throw new global::System.ArgumentNullException(nameof(input));"));

			if (parameter.Name == "context" && !Nullable(parameter.Type))
				checks.Add(new NullCheck("if ((object)context == null)", "throw new global::System.ArgumentNullException(nameof(context));"));
		}

		return checks;
	}

	/// <summary>
	/// Whether a parameter's type, as it is written, may be null: <c>T?</c>, or <c>Nullable&lt;T&gt;</c> however it
	/// is qualified.
	/// </summary>
	static bool Nullable(string type)
	{
		if (type.EndsWith("?", StringComparison.Ordinal))
			return true;

		var name = type.Replace(" ", "");

		foreach (var prefix in new[] { "global::", "System." })
			if (name.StartsWith(prefix, StringComparison.Ordinal))
				name = name.Substring(prefix.Length);

		return name.StartsWith("Nullable<", StringComparison.Ordinal);
	}

	/// <summary>Whether <paramref name="parameters"/> take the grammar's context.</summary>
	static bool HasContext(string parameters)
	{
		return Declared(parameters).Exists(static one => one.Name == "context");
	}

	/// <summary>
	/// One parameter of a form as it is declared: its attributes, its type with any modifier in front of it, its name,
	/// and the declaration without the attributes or a default.
	/// </summary>
	readonly record struct Parameter(string Attributes, string Type, string Name, string Plain);

	/// <summary>
	/// <paramref name="parameters"/> taken apart as C# reads a parameter list: split at the commas outside brackets,
	/// parentheses and literals, each one's attributes, default and name taken off by the same rule. Not searched for a
	/// name: an attribute's literal (a language id) may hold any text, a parameter's name and a comma included.
	/// </summary>
	static List<Parameter> Declared(string parameters)
	{
		var declared = new List<Parameter>();
		var start    = 0;

		for (var at = 0; at <= parameters.Length; at = PastDeclared(parameters, at))
		{
			if (at < parameters.Length && parameters[at] != ',')
				continue;

			var one        = parameters.Substring(start, at - start).Trim();
			var attributes = 0;

			while (attributes < one.Length && one[attributes] == '[')
			{
				attributes = PastDeclared(one, attributes);

				while (attributes < one.Length && one[attributes] == ' ')
					attributes++;
			}

			var bare     = one.Substring(attributes);
			var assigned = bare.IndexOf(" = ", StringComparison.Ordinal);
			var typed    = assigned < 0 ? bare : bare.Substring(0, assigned);
			var space    = typed.LastIndexOf(' ');

			if (one.Length > 0)
				declared.Add(new Parameter(one.Substring(0, attributes), typed.Substring(0, space), typed.Substring(space + 1), typed));

			start = at + 1;
		}

		return declared;
	}

	/// <summary>
	/// Where what begins at <paramref name="at"/> ends: past a literal, or past the bracket or parenthesis that closes
	/// one opened there, or one character on.
	/// </summary>
	static int PastDeclared(string text, int at)
	{
		if (at >= text.Length)
			return at + 1;

		var c = text[at];

		if (c is '"' or '\'')
		{
			for (at++; at < text.Length && text[at] != c; at++)
				if (text[at] == '\\')
					at++;

			return at + 1;
		}

		var close = c switch { '[' => ']', '(' => ')', '<' => '>', '{' => '}', _ => '\0' };

		if (close == '\0')
			return at + 1;

		for (at++; at < text.Length && text[at] != close; at = PastDeclared(text, at))
		{
		}

		return at + 1;
	}

	/// <summary>
	/// A public form and its limited form, written from one body: the body the caller wrote into the public form is
	/// written again as the limited form's, which has the limits for a parameter where the public form has them as a
	/// local that is null. The public form is thus what it was before limits were taken per call — no call in front
	/// of the reading — and both say the same, which is the body.
	/// </summary>
	/// <remarks>
	/// Where nothing in the body reads the limits — a reading whose reader does not probe the stack, over input it
	/// does not buffer — the public form declares no local, and the limited form says its parameter is unread where it
	/// begins (<c>_ = limits;</c>): the parameter is there for the signature, one for every grammar.
	/// <para>
	/// The limited form is never inlined. The JIT takes a whole reading into a caller that hands it a limits object
	/// it knows (a field, a static), and the reading then runs slower than the public form by 2 to 4 % on a refusal:
	/// either the caller's budget runs out and the reading's own helpers stay calls, or the body lands in the
	/// caller's frame and its try/finally. Called, it is compiled alone, as the public form is.
	/// </para>
	/// </remarks>
	/// <param name="declared">Where the public form declares its local limits: past the checks of its arguments.</param>
	sealed class Limiting(Writer file, int start, int declared, IDisposable block, string header, bool reads) : IDisposable
	{
		public void Dispose()
		{
			var body = Outdented(file.Since(start), file.Depth);

			if (reads)
				file.InsertLine(file.InsertLine(declared, "ParserLimits? limits = null;"), "");

			block.Dispose();

			file.Line();
			file.Line($"/// <summary>The form above held to <paramref name=\"limits\"/>, or to the class's <c>Limits</c> where null.</summary>");
			file.Line("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");

			using (file.Block(header))
			{
				var at = file.Length;

				file.Write(body);

				if (!reads)
					file.InsertLine(file.InsertLine(at, "_ = limits;"), "");
			}
		}

		/// <summary>The body without the indentation it was written at, which writing it again puts back.</summary>
		static string Outdented(string body, int depth)
		{
			var lines = body.Split('\n');

			for (var i = 0; i < lines.Length; i++)
			{
				var cut = 0;

				while (cut < depth && cut < lines[i].Length && lines[i][cut] == '\t')
					cut++;

				lines[i] = lines[i].Substring(cut);
			}

			return string.Join("\n", lines);
		}
	}

	/// <summary>
	/// The parameters of a declaration without their defaults (<c>int? initialBufferSize = null</c>) and without the
	/// attributes a public form declares on them: for the limited form, which nobody calls with a literal, and for a lazy
	/// form's local iterator, whose parameters take none below C# 9 (<see cref="Declared"/>).
	/// </summary>
	static string WithoutDefaults(string parameters)
	{
		return string.Join(", ", Declared(parameters).Select(static one => one.Plain));
	}

	/// <summary>
	/// What the limits a parse is held to are read as where a form names them: the call's own, or the class's
	/// where it was handed none. The class's alone where the form takes no limits.
	/// </summary>
	static string LimitsRead(string? limited)
	{
		return limited is null ? "Limits" : "(limits ?? Limits)";
	}

	/// <summary>Writes the methods one publication is called by, over what reads it.</summary>
	/// <param name="compiled">The machine that reads the publication, as the file keeps it.</param>
	/// <param name="locating">
	/// Where locations are decided per call, whether this door locates; null where they are not, and
	/// for a machine that never asks.
	/// </param>
	static void EmitPublication(
		Writer file, RecognitionGraph graph, ResultTypes results, Compiled compiled, Publication publication,
		GramCompilerOptions options, EmitContext? context, TraceTables? tracing, bool? locating)
	{
		var lexical     = context?.Lexical;
		var diagnostics = context?.Diagnostics;
		var overKinds   = lexical is not null;
		var climbs      = graph.Climbing.ContainsKey(publication.Rule);
		var streams     = Streams(graph, publication, overKinds) && !options.BufferedInput && !publication.BufferedInput;
		var flat        = compiled.Flat;
		var ties        = compiled.Machine.Ties;
		var input       = compiled.Machine.UsesInput;
		var direct      = compiled.Direct;
		var probes      = compiled.Direct && compiled.Machine.Probes;
		// Whether the reader records refusals by place and says them by the rule (Machine.SaysByRule): its reading that
		// records carries a recorder, and a refusal keeps what the recorder holds at the furthest place.
		var byRule      = compiled.Direct && compiled.Machine.SaysByRule;
		var reading     = compiled.Machine.UsesReading ? publication.Reading : (int?)null;
		var tag         = compiled.Tag;
		var quietFirst  = ReadsQuietlyFirst(graph);
		var rewinds     = compiled.Machine.UsesContext && graph.ContextRewinds;
		// Whether a reading that begins where it is told writes down where the value began:
		// over characters it reads the trivia at the position and says where it ended.
		var leads       = graph.Trivia.ContainsKey(publication.Rule) && !overKinds;
		var bare        = lexical is not null && lexical.Bare.Contains(publication.Rule);
		var machine     = compiled.Direct ? "methods" : compiled.Flat ? "flat" : "engine";
		// Whether the tokens before a lexer stop may be read once more for a sink: where that
		// reading runs nothing of the author's. It builds nothing where it says nothing asks
		// its value and the machine holds to that even where the reading stands
		// (Machine.StandsUnbuilt); then the grammar's constructions are not run by it.
		var unbuilt     = tracing is not null && compiled.Machine.StandsUnbuilt;
		var inert       = tracing is not null && RunsNothingOfTheAuthors(graph, building: !unbuilt);
		// A refused input read again for its message is read with nothing asked of its
		// value, which a reader that builds as it reads acts on (Machine.ReplaysUnasked).
		var unasked     = compiled.Machine.ReplaysUnasked;
		var trims       = TrimsWhole(graph, publication, overKinds);
		var places      = compiled.Machine.Places;
		var lines       = compiled.Machine.PlacesLines;

		if (!compiled.Machine.UsesLocating)
			locating = null;

		// The grammar's own state (§7.7), where anything in this machine names it. The
		// caller makes one and hands it over; a grammar that declares none, or declares one
		// and never names it, is published exactly as it was before the name existed.
		var state = compiled.Machine.UsesContext ? graph.Context : null;
		var takes = state is null ? "" : $", {state} context";

		// The text the public forms take, said to be in the grammar's language where it has one (TextInput).
		var stringInput = TextInput(publication, options);
		var gives = state is null ? "" : ", context";

		// What the tokenizer is handed to hand on where it measures a terminal over its text: the context and the
		// reading this parser is, where that machine asks for them (ValuingAsks). A cutting whose measuring reads
		// the context is this parse's and not the string's, so it is not kept for the next reading of the same
		// string (CuttingAsks); one that reads only the reading is kept beside it.
		var cutting = compiled.Machine.Valuing.Arguments(
			"context", publication.Reading.ToString(System.Globalization.CultureInfo.InvariantCulture), locating: null);
		var keeps   = !CuttingAsks(lexical).Context;

		// Which reading of the grammar this publication is (`when … is …`), where the machine it
		// shares with the others asks. A number and not an argument the caller writes: the
		// parser is the reading, and nothing about it is chosen while it runs.
		var numbered = (reading is { } number ? $", {number}" : "") + (locating is null ? "" : ", " + LocatingFloor);

		var method = EmittedNameOf(publication);
		// What the author called it, which is not always what the rule is called by now: a
		// publication carrying `with (...)` publishes a clone of the rule, and `Lambda_With1`
		// is a name that appears nowhere in the grammar and should appear nowhere a reader
		// looks — not in the summary, and not in what a refusal says.
		var name   = publication.Rule.Declaration?.Name ?? publication.Rule.Name;
		var built  = results.QualifiedOf(publication.Rule);
		var value  = publication.ResultType is { } contract ? contract.Element + (contract.IsSequence ? "[]" : "") : built ?? "string";
		var match  = $"{MatchType}<{value}>";

		// The forms that take the limits of one call, and what the public forms call (LimitedOf).
		var limited      = LimitedOf(publication, tries: false);
		var limitedTries = LimitedOf(publication, tries: true);

		// What a reading's failure starts as. In a trace build the reading is handed the sink as it
		// begins (Begun), which puts itself on the failure. The second reading of a refused input
		// says that nothing reads what it would build (Machine.ReplaysUnasked). Where the reader
		// probes the stack, the call's limits, which its first reading takes over the class's.
		string Fresh(bool quiet, bool unasked = false)
		{
			if (byRule && !quiet)
				return Recording(FreshOf(quiet, unasked));

			return FreshOf(quiet, unasked);
		}

		// A reading that records, given the recorder it records into where the reader says refusals by the rule. After a
		// quiet reading the recorder keeps nothing behind where that one got (`floor`), which this one gets to too.
		string Recording(string fresh, string? floor = null)
		{
			var recorder = $"Refusals = {SaidTables.Tables}.Recorder({compiled.Machine.SaidPlaces.IndexOf(publication)}{(floor is null ? "" : ", " + floor)})";

			return fresh.EndsWith("()", StringComparison.Ordinal)
				? fresh.Substring(0, fresh.Length - 2) + " { " + recorder + " }"
				: fresh.Substring(0, fresh.Length - 2) + ", " + recorder + " }";
		}

		string FreshOf(bool quiet, bool unasked)
		{
			if (probes && limited is not null)
				return quiet ? $"new {FailureType} {{ Quiet = true, Limits = limits }}" : unasked ? $"new {FailureType} {{ Unasked = true, Limits = limits }}" : $"new {FailureType} {{ Limits = limits }}";

			return quiet ? $"new {FailureType} {{ Quiet = true }}" : unasked ? $"new {FailureType} {{ Unasked = true }}" : $"new {FailureType}()";
		}

		// What the second reading of a refused input starts as: fresh, and told how far the quiet
		// reading got, below which it tries no turn behind a shut door (Failure.Doors). Not in a
		// trace build, whose readings are kept as they were.
		string Again(bool unasked)
		{
			// And handed the limits the first reading began with, where the failure carries them.
			var limits = probes ? "Limits = failure.Limits, " : "";

			if (tracing is null)
			{
				var again = $"new {FailureType} {{ {limits}{(unasked ? "Unasked = true, " : "")}Doors = failure.Position }}";

				return byRule ? Recording(again, "failure.Position") : again;
			}

			if (!probes)
				return Fresh(false, unasked);

			var kept = $"new {FailureType} {{ Limits = failure.Limits{(unasked ? ", Unasked = true" : "")} }}";

			return byRule ? Recording(kept) : kept;
		}

		// A refusal the call answers with, told to the sink on its way out in a trace build.
		void Refusing(string line)
		{
			file.Line(tracing is null
				? line
				: "return Rejected_DotGram(" + line.Substring("return ".Length, line.Length - "return ".Length - 1) + ");");
		}

		// The reading the call makes, told to the sink as it begins: what it reads, from where, and
		// over tokens what turns a token into a character.
		void Begun(string start, bool windowed, bool declare = true)
		{
			if (tracing is null)
				return;

			var line = TraceBegin(
				"read", name, start, machine, overKinds ? "source" : "input",
				overKinds
					? "starts, count, " + (windowed ? "at + length" : "source.Length")
					: null);

			file.Line(declare ? line : line.Substring("var ".Length));
		}

		// Where the lexer stopped, in a trace build with a sink set: the tokens before the stop read
		// once more, for the sink alone, so that it is told which rules were reading where the
		// tokens ran out. Not where the reading writes into a context, which a reading the caller
		// did not ask for must not touch, and not where it could run anything the grammar's author
		// wrote (`inert`): a trace build must not change what the host's code sees, and without a
		// sink nothing is read at all. It says that nothing asks its value where the machine then
		// builds nothing (`unbuilt`), so that a grammar's constructions do not keep it from being
		// read: an editor colouring from the trace has the words before the stop either way. What
		// it throws is the sink's to have seen and nobody's to catch: the call answers with the
		// lexer's refusal all the same.
		void ExplainUnlexed(string halt, string reading)
		{
			using (file.Block("if (Tracing_DotGram.Value != null)"))
			{
				file.Line($"var unlexed = {Fresh(false, unbuilt)};");
				file.Line("var prefix  = new global::System.ReadOnlySpan<char>(tokens.Kinds, 0, count);");

				if (probes)
					file.Line("var unlexedWhole = new global::System.ReadOnlyMemory<char>(tokens.Kinds, 0, count);");

				file.Line(TraceBegin(
					"explained", name, "0", machine, "source", $"starts, count, {halt}", failure: "unlexed"));
				file.Line();

				using (file.Block("try"))
				{
					var call = reading
						.Replace("ref failure", "ref unlexed")
						.Replace("out var recognized", "out var unlexedValue")
						.Replace(", parserWhole", ", unlexedWhole");

					TracedRead(file, call, built, declare: true, read: "explained", failure: "unlexed", end: "reached");
				}

				file.Line("catch (global::System.Exception)");

				using (file.Block(""))
				{
				}
			}

			file.Line();
		}

		// The reading itself. In a trace build it is guarded, so that a reading an exception
		// leaves — a construction that threw — still ends for the sink, whose count of readings
		// open would otherwise take the next call for one inside it.
		void Reads(string call, bool declare)
		{
			if (tracing is null)
			{
				file.Line(declare ? $"var end = {call};" : $"end     = {call};");

				return;
			}

			TracedRead(file, call, declare ? built : null, declare);
		}

		// A rule that builds hands its value back through the recognizer; one that does
		// not leaves the extent it matched, and the text is cut from the input.
		// A rule of binding powers is asked at strength 0, which admits all of it (§4.3.1).
		var handing = (climbs ? ", 0" : "") +
			(built is null ? ", ref failure" : ", ref failure, out var recognized") +
			(input ? ", input" : "") + (overKinds ? ", source, starts, lengths" : "") + gives + numbered +
			(probes ? ", parserWhole" : "");

		// Where locations are decided per call, what the reading is handed says whether this one
		// asks, and where it began: the window's start inside a window, the start of the input
		// otherwise, and below nought where the call does not ask. Reassigned before the window's
		// forms, which the local functions below read it after.
		var hands = handing.Replace(LocatingFloor, locating == true ? "0" : "-1");

		// The same call from a window, where there is no whole input to hand over — and no
		// rule under it that could ask for one, because a publication whose rules do is
		// refused a stream (Retention, GRAM5001).
		//
		// The context is handed over here as everywhere else. It is the caller's object and
		// says nothing about how much input is held, so a window changes nothing about it —
		// unlike the input itself, which a window by definition does not have. Leaving it
		// out was a recognizer called with one argument short, in generated code.
		var streamedHands = (climbs ? ", 0" : "") +
			(built is null ? ", ref failure" : ", ref failure, out var recognized") +
			(input ? ", null!" : "") + gives + numbered.Replace(LocatingFloor, locating == true ? "0" : "-1") +
			(probes ? ", default" : "");

		// Over kinds a position is a token, so what a publication hands back has to be cut
		// from the text the tokens came from rather than from what the machine was reading —
		// the same care the machine takes for a capture, taken once more at the edge.
		// What the value's own beginning is called: `at` where nothing stands between it and the
		// value, and a local past the trivia where something does.
		var begun = overKinds || leads ? "began" : "at";

		// Where the value begins, past the trivia the reading started on: over kinds the lexer
		// skipped it, so it is where the first token it read stands; over characters the entry read
		// it and wrote down where it ended (§6.3).
		string Began(bool windowed)
		{
			return overKinds
				? windowed ? "count > 0 ? starts[0] : at" : "starts[from]"
				: leads ? "failure.Began" : "at";
		}

		// Where a publication of a rule without trivia meets trivia the lexer skipped (see
		// LexicalSplit.Bare): before the first token, or after the last where the end is asked for.
		static string BareEdge(bool positional, bool windowed)
		{
			return !positional ? "count > 0 && (starts[0] != 0 || starts[count - 1] + lengths[count - 1] != source.Length)"
				: windowed ? "starts[0] != at"
				: "starts[from] != at";
		}

		string Recognized(string from, string to)
		{
			return built is not null ? "recognized" :
			overKinds ? $"{tag.Named("Text")}(source, starts, lengths, {from}, {to})" :
			$"input.Substring({from}, {to})";
		}

		// The value of a whole reading, cut from where the rule began to where it ended: the trivia
		// before and after it is the parse's, not the value's (§6). Where the value is the rule's
		// extent and there is trivia around it; the entry wrote both down (Machine.TrimsWhole).
		var trimmed = Recognized("failure.Began", "failure.Ended - failure.Began");

		// Where the reading begins, which recognizer reads it, and what the match then says
		// about where it was. Named rather than written inline because the same body writes
		// the form that begins where it was told: there the position is the caller's, the
		// recognizer is the one that demands no end, and the extent is measured from it.
		var begins   = "0";
		var reader   = WholeOf(publication.Rule);
		var position = "0";
		var extent   = overKinds ? "over" : "end";

		// What the methods of a `yield` and a `find` are written with, which are written apart.
		var text = new PublicationText
		{
			Publication = publication,
			Method      = method,
			Name        = name,
			Value       = value,
			Match       = match,
			Built       = built,
			Takes       = takes,
			Gives       = gives,
			Machine     = machine,
			Tracing     = tracing,
			Places      = places,
			PlacesLines = lines,
			Probes      = probes,
			Input       = stringInput,
			Named       = ElementNamed(compiled.Machine, publication),
			Said        = byRule ? compiled.Machine.SaidPlaces.IndexOf(publication) : null,
		};

		if (publication.Kind == PublishKind.Yield)
		{
			EmitYield(file, text, hands, tied: !flat || ties);
			return;
		}

		if (publication.Kind == PublishKind.Find)
		{
			EmitFind(file, text, hands, Recognized);

			if (streams)
			{
				file.Line();

				EmitStreamingFind(file, results, text, streamedHands);
			}

			return;
		}

		// A machine that reads only from a position leaves the whole forms to the flat one.
		if (!compiled.PositionalOnly)
		{
			file.Line($"/// <summary>Parses the whole input as <c>{name}</c>.</summary>");
			file.Line("/// <exception cref=\"global::System.FormatException\">");
			file.Line($"/// The input is not <c>{name}</c>. <c>Try{method}</c> answers instead.");
			file.Line("/// </exception>");

			using (Form(file, publication, value, method, $"{stringInput}{takes}", limited, reads: true))
			{
				file.Line(limitedTries is null ? $"var match = Try{method}(input{gives});" : $"var match = {limitedTries}(limits, input{gives});");
				file.Line();
				file.Line("if (match.IsSuccess)");
				file.Then("return match.Value;");
				file.Line();
				ThrowRefusal(file, publication.Joined ? "input" : null);
			}

			file.Line();
			file.Line($"/// <summary>Parses the whole input as <c>{name}</c>, answering rather than throwing.</summary>");

			Asking(stringInput, positional: false);

			file.Line();
			Answering(positional: false);
		}

		// And the same rule read where the caller says it begins. No end of input is
		// demanded — what comes back says how far the reading got — which is what lets a
		// host read one piece of a text it is already holding, with every position in it
		// still meaning what it meant.
		//
		// Written where the directive says `positional`, and only there: whether the rules are
		// read by methods, by the engine or by one flat method does not decide it (§6.3). A
		// lowered publication was compiled with the single entry a whole parse asks for — its
		// rules were proved to need nothing more only against the end of the input — so its
		// forms from a position are written by the machine beside it (AddPositionalMachines),
		// and not here. Over segments a position is the caller's to make only by joining the
		// segments, which is the parser's to do: no form begins where it is told (GRAM4055).
		if (publication.Positional && !flat && !publication.Joined)
		{
			if (!compiled.PositionalOnly)
				file.Line();

			file.Line($"/// <summary>Reads a <c>{name}</c> beginning at <paramref name=\"at\"/>.</summary>");
			file.Line("/// <remarks>");
			file.Line("/// The input is not required to end there: what comes back says where the");
			file.Line("/// reading began and how far it got, so a caller may go on from it. A position");
			file.Line("/// is an offset into the text" +
				(overKinds
					? ", and a reading begins at a token, so it begins at the first one at or after it."
					: "."));
			file.Line("/// </remarks>");
			file.Line(AtOutside);

			begins   = overKinds ? "from" : "at";
			reader   = EntryOf(publication.Rule, false, compiled.Tag);
			// The reading may have begun past the position it was handed: over kinds the trivia
			// between two tokens is the lexer's to skip, and over characters the entry reads the
			// trivia at the position and says where it ended (§6.3).
			position = begun;
			extent   = overKinds ? $"over - {begun}" : $"end - {begun}";

			Asking($"{stringInput}, int at", positional: true);

			file.Line();
			Answering(positional: true);

			// And read inside a window: from `at`, and seeing nothing past `at + length`. What
			// a host holding a text reads a piece of it with when the piece is not where a
			// token of the whole text begins — the hole of an interpolated string, the body
			// of a template — and when what follows the piece is not this language at all.
			file.Line();
			file.Line($"/// <summary>Reads a <c>{name}</c> inside a window of the input.</summary>");
			file.Line("/// <remarks>");
			file.Line("/// The reading begins at <paramref name=\"at\"/> and sees no character from");
			file.Line("/// <c>at + length</c> on; it is not required to reach that far, and what comes back");
			file.Line("/// says how far it got. Positions are offsets into the whole input." +
				(overKinds
					? " Only the window is cut into tokens, so a reading may begin where no token of"
					: ""));
			if (overKinds)
			{
				file.Line("/// the whole input does, and a character no token begins with refuses only a");
				file.Line("/// reading that reaches it.");
			}
			file.Line("/// </remarks>");
			file.Line(AtOutside);
			file.Line(LengthOutside);

			// A window is cut into tokens from its own start, so a reading may begin where no
			// token of the whole text does — and it still begins past the trivia there.
			begins   = overKinds ? "0" : "at";
			position = begun;
			extent   = overKinds ? $"over - {begun}" : $"end - {begun}";
			hands    = handing.Replace(LocatingFloor, locating == true ? "at" : "-1");

			Asking($"{stringInput}, int at, int length", positional: true, windowed: true);

			file.Line();
			Answering(positional: true, windowed: true);
		}

		// The number a form's rental of the tokens is stamped with: the pool tells the entries
		// that use its buffer apart by it (Machine.EntryNumber).
		int Stamped(Machine.EntryForm form)
		{
			return compiled.Machine.EntryNumber(publication.Rule, form);
		}

		// Whether the input is the rule, and its value where it is — and nothing about why not.
		// One reading, quiet where the machine can be, and no message: a caller that only asks
		// yes or no pays for none of what a refusal says, not even the second reading the form
		// above makes to say it (§6). Where it begins where it is told, it moves the position
		// it was handed to the end of what it read, and leaves it where it was on a refusal.
		void Answering(bool positional, bool windowed = false)
		{
			// A reading that begins where it is told cuts the whole input, and the cutting is kept
			// for the next reading of the same string (Tokenized_DotGram), so what it holds is never
			// handed back to the pool here.
			var kept = positional && !windowed && keeps;

			var parameters = positional
				? windowed ? $"{stringInput}, ref int at, int length" : $"{stringInput}, ref int at"
				: stringInput;

			file.Line(positional
				? $"/// <summary>Reads a <c>{name}</c> at <paramref name=\"at\"/>, answering only whether one is there.</summary>"
				: $"/// <summary>Parses the whole input as <c>{name}</c>, answering only whether it is one.</summary>");
			file.Line("/// <remarks>");
			file.Line($"/// Nothing is said about a refusal: <c>Try{method}</c> returning a match says where and why.");

			if (positional)
			{
				file.Line("/// On a reading, <paramref name=\"at\"/> moves to the end of what was read; on a");
				file.Line("/// refusal it stays where it was.");
			}

			file.Line("/// </remarks>");

			if (positional)
				file.Line(AtOutside);

			if (windowed)
				file.Line(LengthOutside);

			// The value is the type's default where the form answers false, whatever the type says of null.
			var annotated = options.MaybeNullWhen ? MaybeNullWhenFalse : "";

			using (Form(file, publication, "bool", $"Try{method}", $"{parameters}{takes}, {annotated}out {value} value", limitedTries, probes))
			{
				// A position of the caller's own making that is nowhere in the input is the
				// caller's mistake, and not something the input could answer for.
				if (positional)
					OutOfRange(windowed);

				if (overKinds)
				{
					file.Line("var source = input;");
					file.Line(windowed
						? $"var tokens = Tokenize_DotGram(Rented_DotGram({Stamped(Machine.EntryForm.Windowed)}), source, at, at + length, true{cutting});"
						: kept
							? $"var tokens = Tokenized_DotGram(source{cutting});"
							: $"var tokens = Tokenize_DotGram(Rented_DotGram({Stamped(positional ? Machine.EntryForm.Positional : Machine.EntryForm.Whole)}), source{cutting});");
					file.Line();
					file.Line("var starts  = tokens.Starts;");
					file.Line("var lengths = tokens.Lengths;");
					file.Line("var count   = tokens.Count;");
					file.Line();

					// A whole reading has to reach the end, so a character no token begins with
					// anywhere in the input refuses it. A reading from a position does not: the
					// character is a token of no kind there, as it is inside a window, which no
					// terminal reads and which is not the end of the text, and what the reading
					// needed is answered by what there is — a bad character in the last line of a
					// script is not a reason to refuse its first statement. Nor is a whole reading
					// one where the text ends inside a token (Tokens_DotGram.Cut): it would have to
					// read that token to reach the end, and nothing reads one unfinished.
					if (!positional)
					{
						using (file.Block("if (tokens.Stopped >= 0 || tokens.Cut)"))
						{
							if (!kept) file.Line("Recycle_DotGram(tokens);");
							file.Line();
							file.Line("value = default!;");
							file.Line("return false;");
						}

						file.Line();
					}

					// Out here a position is an offset into the text; in there it is a token. A
					// window cut into no token at all is refused the same way: nothing is there.
					if (positional && windowed)
					{
						using (file.Block("if (count == 0)"))
						{
							file.Line("Recycle_DotGram(tokens);");
							file.Line();
							file.Line("value = default!;");
							file.Line("return false;");
						}

						file.Line();
					}
					else if (positional)
					{
						file.Line($"var from = {tag.Named("TokenAt")}(starts, count, at);");
						file.Line();

						using (file.Block("if (from < 0)"))
						{
							if (!kept) file.Line("Recycle_DotGram(tokens);");
							file.Line();
							file.Line("value = default!;");
							file.Line("return false;");
						}

						file.Line();
					}

					if (bare)
					{
						using (file.Block($"if ({BareEdge(positional, windowed)})"))
						{
							if (!kept) file.Line("Recycle_DotGram(tokens);");
							file.Line();
							file.Line("value = default!;");
							file.Line("return false;");
						}

						file.Line();
					}

					file.Line("var text    = new global::System.ReadOnlySpan<char>(tokens.Kinds, 0, count);");
				}
				else
				{
					file.Line(windowed
						? "var text    = global::System.MemoryExtensions.AsSpan(input, 0, at + length);"
						: "var text    = global::System.MemoryExtensions.AsSpan(input);");
				}

				if (probes)
					file.Line(
						overKinds
							? "var parserWhole = new global::System.ReadOnlyMemory<char>(tokens.Kinds, 0, count);"
							: windowed
								? "var parserWhole = global::System.MemoryExtensions.AsMemory(input, 0, at + length);"
								: "var parserWhole = global::System.MemoryExtensions.AsMemory(input);");

				// The answer is yes or no, and nothing is said: a reading that records is given no recorder.
				file.Line($"var failure = {FreshOf(quietFirst, unasked: false)};");
				file.Line();
				Begun(positional ? begins : "0", windowed);
				Reads($"{(positional ? reader : WholeOf(publication.Rule))}(text, {(positional ? begins : "0")}{hands})", declare: true);
				file.Line();

				// A reading from a position that read the token the text ends inside of read
				// something unfinished, and is refused as the match form is starved.
				using (file.Block(overKinds && positional ? "if (end < 0 || (tokens.Cut && end == count))" : "if (end < 0)"))
				{
					if (overKinds)
					{
						if (!kept) file.Line("Recycle_DotGram(tokens);");
						file.Line();
					}

					file.Line("value = default!;");
					file.Line("return false;");
				}

				file.Line();

				// Where the value begins: past the trivia the reading started on, which over kinds the
				// lexer skipped and over characters the entry wrote down (§6.3).
				if (positional && begun != "at")
				{
					file.Line($"var began = {Began(windowed)};");
					file.Line();
				}

				// What is cut is named by where it starts and how much of it there is: tokens over
				// kinds, characters over characters, and both counted from where the reading began.
				var cuts = !positional ? "0" : overKinds ? begins : begun;

				file.Line($"value = {(!positional && trims ? trimmed : Recognized(cuts, positional ? $"end - {cuts}" : "end"))};");

				// Where the reading stopped, said as the caller says positions: an offset into
				// the input, which over kinds is the end of the last token it read.
				// A reading of nothing ends where it began, which over kinds is the first token
				// at or after `at` and not the start of the text.
				if (positional)
					file.Line(overKinds
						? $"at = end == {begins} ? began : starts[end - 1] + lengths[end - 1];"
						: "at = end;");

				if (overKinds)
				{
					file.Line();
					if (!kept) file.Line("Recycle_DotGram(tokens);");
				}

				file.Line();
				file.Line("return true;");
			}
		}

		// Where the reading stopped looking, said on a match where the grammar decides locations
		// per call: the input's end, the window's end where the reading read every token in it, or
		// — from a position, or a window it stopped short in, where the reading is not required to
		// reach anything — the end of what it read.
		string ReadingEnd(bool positional, bool windowed)
		{
			if (locating is null)
				return "";

			if (!positional)
				return ", input.Length";

			if (!overKinds)
				return ", end";

			return windowed ? ", readTo" : ", over";
		}

		// The check of a position, and of a window's length, that a form reading from a position makes
		// first: each named as the parameter that is out of range.
		void OutOfRange(bool windowed)
		{
			file.Line("if (at < 0 || at > input.Length)");
			file.Then("throw new global::System.ArgumentOutOfRangeException(nameof(at));");

			if (windowed)
			{
				file.Line("if (length < 0 || length > input.Length - at)");
				file.Then("throw new global::System.ArgumentOutOfRangeException(nameof(length));");
			}

			file.Line();
		}

		void Asking(string parameters, bool positional, bool windowed = false)
		{
			// As in Answering: what the cutting cache holds is not recycled here.
			var kept = positional && !windowed && keeps;

			// The positional form takes a parameter called `at`, so what the body would have
			// called the place it stopped is called something else there. Only there: the
			// whole form is emitted exactly as it always was.
			var halt = positional ? "halted" : "at";

			using (Form(file, publication, match, $"Try{method}", $"{parameters}{takes}", limitedTries, probes))
			{
				// A position or a window the caller made up is nowhere in the text, over kinds as over
				// characters, and the tokens have no answer for it either (§6.3): the caller's mistake,
				// thrown as the form that answers only whether throws it, and not a refusal of the input.
				if (positional)
					OutOfRange(windowed);

				// A split grammar reads its input twice: once into kinds and once as kinds. What
				// the caller hands over is a string either way — the two halves are the parser's
				// business and not theirs.
				if (overKinds)
				{
					file.Line("var source = input;");
					file.Line(windowed
						? $"var tokens = Tokenize_DotGram(Rented_DotGram({Stamped(Machine.EntryForm.Windowed)}), source, at, at + length, true{cutting});"
						: kept
							? $"var tokens = Tokenized_DotGram(source{cutting});"
							: $"var tokens = Tokenize_DotGram(Rented_DotGram({Stamped(positional ? Machine.EntryForm.Positional : Machine.EntryForm.Whole)}), source{cutting});");
					file.Line();
					file.Line("var starts  = tokens.Starts;");
					file.Line("var lengths = tokens.Lengths;");
					file.Line("var count   = tokens.Count;");
					file.Line();

					// Inside a window a character no token begins with refuses only a reading that
					// reaches it: what the caller asked for is a reading of what can be read from
					// `at`, and the piece of text after it is commonly not this language at all.
					// From a position it means the same — the reading was never required to reach
					// the end, so it must not be refused by a character it never read.
					if (!positional)
					{
						using (file.Block("if (tokens.Stopped >= 0)"))
						{
							file.Line($"var {halt} = tokens.Stopped;");
							file.Line();

							// In a trace build the tokens are given back only after the sink has been
							// told and the tokens before the stop read again for it, below: whatever
							// the sink does when it is told — read another text, with this parser —
							// would otherwise be handed these tokens and write over them.
							if (tracing is null)
							{
								if (!kept) file.Line("Recycle_DotGram(tokens);");
								file.Line();
							}

							// The lexer stopped where no token begins, and the character standing
							// there is what there is to say: the syntactic half never ran, so it has
							// no expectation to offer (Unexpected_DotGram, beside the tokenizer).
							if (tracing is not null)
							{
								file.Line($"Unlexed_DotGram(source, {halt});");
								file.Line();

								if (state is null && inert)
									ExplainUnlexed(halt, $"{reader}(prefix, 0{hands})");

								if (!kept)
								{
									file.Line("Recycle_DotGram(tokens);");
									file.Line();
								}
							}

							Refusing(
								$"return {match}.Failed({OutcomeType}.NoMatch, " +
								$"Unexpected_DotGram(source, {halt}), {halt}, null, null);");
						}

						file.Line();
					}

					// Out here a position is an offset into the text; in there it is a token.
					// A reading has to begin where one begins, and where none does the caller
					// named a place inside a token or past the end.
					if (positional && windowed)
					{
						// A window cut into no token at all holds nothing to read either: trivia, or
						// nothing. The same refusal as from a position, said at the window's end. A
						// character no token begins with is a token of no kind, and the reading is
						// answered by it (§6.3).
						using (file.Block("if (count == 0)"))
						{
							file.Line("Recycle_DotGram(tokens);");
							file.Line();
							Refusing(
								$"return {match}.Failed({OutcomeType}.Incomplete, " +
								"\"Expected more input.\", at + length, null, null);");
						}

						file.Line();
					}
					else if (positional)
					{
						// Named with this machine's tag, as everything it writes is: two machines
						// in one class must not collide (Machine.Provenance).
						file.Line($"var from = {tag.Named("TokenAt")}(starts, count, at);");
						file.Line();

						// Nothing at or after it is a token, so there is nothing there to read: the
						// rest of the input is trivia, or there is no rest. A character no token
						// begins with is a token of no kind: the reading begins at it and is answered
						// by it, as over characters (§6.3).
						using (file.Block("if (from < 0)"))
						{
							if (!kept) file.Line("Recycle_DotGram(tokens);");
							file.Line();
							Refusing(
								$"return {match}.Failed({OutcomeType}.Incomplete, " +
								"\"Expected more input.\", source.Length, null, null);");
						}

						file.Line();
					}

					// A publication of a rule whose namespace has no trivia, where the lexer skipped
					// some before its first token or after its last: over characters it is refused
					// there, and so it is here.
					if (bare)
					{
						using (file.Block($"if ({BareEdge(positional, windowed)})"))
						{
							if (!kept) file.Line("Recycle_DotGram(tokens);");
							file.Line();
							Refusing(
								$"return {match}.Failed({OutcomeType}.NoMatch, \"Input does not match '{name}'.\", " +
								(positional ? "at" : "starts[0] != 0 ? 0 : starts[count - 1] + lengths[count - 1]") +
								", null, null);");
						}

						file.Line();
					}
				}

				// Fully qualified, and as a static call rather than an extension method:
				// the emitted file carries no usings at all (.claude/rules/emitted-code.md).
				file.Line(
					overKinds
						? "var text    = new global::System.ReadOnlySpan<char>(tokens.Kinds, 0, count);"
						: windowed
							? "var text    = global::System.MemoryExtensions.AsSpan(input, 0, at + length);"
							: "var text    = global::System.MemoryExtensions.AsSpan(input);");

				// The same characters again, in the one shape that may be handed to another
				// thread: what a reading that runs the stack low goes on with.
				if (probes)
					file.Line(
						overKinds
							? "var parserWhole = new global::System.ReadOnlyMemory<char>(tokens.Kinds, 0, count);"
							: windowed
								? "var parserWhole = global::System.MemoryExtensions.AsMemory(input, 0, at + length);"
								: "var parserWhole = global::System.MemoryExtensions.AsMemory(input);");

				// Carried through every recognizer this call reaches, so that what comes back
				// is the furthest the input was followed and not merely "no".
				// Over a context the reading writes into, where it was when the reading began: the
				// second reading begins there too (§7.7).
				if (quietFirst && rewinds)
					file.Line("var mark    = context.Mark();");

				file.Line($"var failure = {Fresh(quietFirst)};");
				file.Line();
				Begun(begins, windowed);
				Reads($"{reader}(text, {begins}{hands})", declare: true);
				file.Line();

				// A reading that records nothing is the fast one, and most input is accepted by
				// it. Where it refused, the same reading is run again recording, and what that one
				// says is the refusal — the one a single recording reading would have given, as
				// nothing the first did depended on what it did not record (Q7.2).
				if (quietFirst)
				{
					using (file.Block("if (end < 0)"))
					{
						if (rewinds)
							file.Line("context.Rollback(mark);");

						file.Line($"failure = {Again(unasked)};");
						Begun(begins, windowed, declare: false);
						Reads(
							$"{reader}(text, {begins}" +
							$"{hands.Replace("out var recognized", "out recognized")})",
							declare: false);

						// A guard, written only where a call gives back (Machine.EmitCall): the quiet reading gives
						// back nothing a call of a rule the engine scans first recorded where it matched, so in theory
						// it could get further than the recording reading and shut doors that reading never got to.
						// In practice it does not: what a call gave back lies inside its span and the reading goes on
						// from the end of it, where the recording reading refuses too. Were it to, the recording
						// reading is made once more, its doors no further than where the quiet one got: a turn tried
						// below that refuses where it stands, so it says what a reading with every door open says.
						if (direct && tracing is null && (compiled.Machine.Gives || compiled.Machine.ReadsAgainGuarded))
						{
							file.Line();

							using (file.Block("if (end < 0 && failure.Position < failure.Doors)"))
							{
								if (rewinds)
									file.Line("context.Rollback(mark);");

								file.Line($"failure = {Again(unasked)};");
								Reads(
									$"{reader}(text, {begins}" +
									$"{hands.Replace("out var recognized", "out recognized")})",
									declare: false);
							}
						}
					}

					file.Line();
				}

				// Where the value begins, past the trivia the reading started on: over kinds the
				// lexer skipped it and `began` is the first token's place, over characters the entry
				// wrote it down (§6.3). Read before the refusal, which does not use it, so that both
				// halves of the method see one name.
				if (positional && begun != "at")
				{
					file.Line($"var began = {Began(windowed)};");
					file.Line();
				}

				file.Line("if (end < 0)");
				using (file.Block(""))
				{
					// A reading that begins where it is told is refused no earlier than there (§6.3):
					// one that recorded nothing — a lookahead refused it, or a choice was dispatched
					// past every alternative — stands at the start of the text, before the place it
					// began, and is told where it began instead.
					if (positional && begins != "0")
					{
						file.Line($"if (failure.Position < {begins})");
						file.Then($"failure.Position = {begins};");
						file.Line();
					}

					// Refused at a token the text ends inside of, or past it: what the reading wanted
					// there is what that token would have been once finished, so it is starved, as the
					// reading over characters is where the text ends inside a string it is reading
					// (§7.5). What the machine expected of the token is not said: the token is already
					// under way, and the end of the text is where more is wanted.
					if (overKinds)
					{
						using (file.Block("if (tokens.Cut && failure.Position >= count - 1)"))
						{
							if (!kept) file.Line("Recycle_DotGram(tokens);");
							file.Line();
							Refusing(
								$"return {match}.Failed({OutcomeType}.Incomplete, \"Expected more input.\", " +
								$"{(windowed ? "at + length" : "source.Length")}, null, null);");
						}

						file.Line();
					}

					// Nothing is built here. What the arrays recorded is handed over as it
					// stands, and `Match<T>.Error` merges and words it if anybody asks —
					// a caller that only wants to know whether the input matched pays for
					// none of it. `.NET`'s own `Group.Value` is the same bargain from the
					// other side: it stores where a capture was and cuts the string on
					// access. A flat recognizer without checkpoint sites never reaches a
					// tie at all (Machine.Flat.cs's own Fail:), so it has no second array
					// to hand over; one with them accumulates ties the way the engine does.
					//
					// The one thing chosen here rather than there is which literal stands in
					// when nothing named what would have fit: only this end knows how far the
					// input went, and both answers are literals, so choosing costs a branch
					// and no allocation at all. The same test says which outcome this is
					// (§7.5), which is why the two are read off one comparison.
					file.Line("var starved = failure.OutOfInput == failure.Position + 1 || failure.Position >= text.Length;");
					file.Line();
					file.Line("var otherwise = starved");
					file.Then("? \"Expected more input.\"");
					file.Then($": \"Input does not match '{name}'.\";");
					file.Line();
					if (overKinds)
					{
						// Past the last token is the window's edge or the end of the input. A
						// character no token begins with is a token of its own to a reading from a
						// position or in a window, and stops nothing; a whole reading never gets here
						// past one, being refused first.
						file.Line(
							$"var {halt} = failure.Position < count ? starts[failure.Position] : " +
							$"{(windowed ? "at + length" : "source.Length")};");
						file.Line();
						if (!kept) file.Line("Recycle_DotGram(tokens);");
						file.Line();
					}

					Refusing(
						$"return {match}.Failed(" +
						$"starved ? {OutcomeType}.Incomplete : {OutcomeType}.NoMatch, " +
						"otherwise, " +
						// Against the token count and not the array's length: the caller sizes the
						// arrays for the worst case and fills the front of them, so past the count
						// they hold zeros — and a refusal at the end came back as a refusal at the
						// beginning, which the character parser next door reported correctly. The
						// count is the length of the kinds, there being one character a token.
						(overKinds ? $"{halt}, " : "failure.Position, ") +
						// What the recorder holds at the furthest place, said where the message is asked for, where the
						// reader says refusals by the rule.
						(byRule
							? $"Said_DotGram(failure.Refusals, failure.Position, {compiled.Machine.SaidPlaces.IndexOf(publication)}, starved));"
							: "failure.Expected, " +
						// The ties go to the match as an array, and the list back to the thread; a trace build
						// leaves the list as it is, for the sink that is told the reading's end.
						(flat && !ties ? "null);" : tracing is null ? "Handed_DotGram(failure.ExpectedMore));" : "Tied_DotGram(failure.ExpectedMore));")));
				}
				file.Line();

				// A reader that reads once, recording, gives its recorder back where the reading answered too.
				if (byRule && !quietFirst)
				{
					file.Line($"{SaidTables.Tables}.Return(failure.Refusals);");
					file.Line();
				}

				if (overKinds)
				{
					// A reading that read the token the text ends inside of read something unfinished:
					// what it is depends on what comes next, so the reading is starved, not answered.
					using (file.Block("if (tokens.Cut && end == count)"))
					{
						if (!kept) file.Line("Recycle_DotGram(tokens);");
						file.Line();
						Refusing(
							$"return {match}.Failed({OutcomeType}.Incomplete, \"Expected more input.\", " +
							$"{(windowed ? "at + length" : "source.Length")}, null, null);");
					}

					file.Line();

					// Both read the arrays, so both are worked out before the set goes back.
					file.Line($"var whole = {Recognized(begins, begins == "0" ? "end" : $"end - {begins}")};");
					// Where the reading stopped: the end of the last token it read, or where it
					// began where it read none — not the start of the text, and not the end of a
					// token before the one it began at.
					file.Line($"var over  = end == {begins} ? {position} : starts[end - 1] + lengths[end - 1];");

					// Read to the window's end only where every token of it was read and the lexer
					// found nothing it could not cut before the end: a character no token begins with
					// stops what can be read there, and the reading never looked past it.
					if (locating is not null && positional && windowed)
						file.Line("var readTo = end == count && tokens.Stopped < 0 ? at + length : over;");

					file.Line();
					if (!kept) file.Line("Recycle_DotGram(tokens);");
					file.Line();
					file.Line($"return {match}.Success(whole, {position}, {extent}{ReadingEnd(positional, windowed)});");
				}
				else
				{
					// Cut from where the value began and not from the position the caller named: the
					// trivia before it is the reading's to skip and nobody's to carry (§6.3).
					var cut = !positional && trims ? trimmed : Recognized(positional ? begun : begins, extent);

					file.Line($"return {match}.Success({cut}, {position}, {extent}{ReadingEnd(positional, windowed)});");
				}
			}
		}
	}

	/// <summary>How many runs of kinds the lexer tests for by comparison before it takes a table.</summary>
	const int AskedRuns = 3;

	/// <summary>
	/// What the lexer asks after a keyword: the kind a token is without its keywords, and
	/// whether a character continues a word.
	/// </summary>
	/// <remarks>
	/// <para>
	/// One test where the grammar has one boundary, which is nearly always; where its keywords
	/// were woven under several, one test a boundary and a table saying which a kind asks.
	/// </para>
	/// <para>
	/// The test answers ASCII from two words of bits, since a keyword's neighbour is nearly
	/// always ASCII and a category would otherwise be a lookup in its bits for it (see
	/// <see cref="CategoryTests"/>). The rest is the boundary's own
	/// test, or its ranges above ASCII where it is nothing else.
	/// </para>
	/// </remarks>
	static void Unworded(Writer file, TerminalInventory inventory)
	{
		var boundaries = inventory.WordBoundaries;

		file.Line("/// <summary>By kind, the kind a token is without its keywords, where a word goes on after it.</summary>");
		file.Line($"static readonly int[] Unworded_DotGram = {{ {string.Join(", ", inventory.Unworded)} }};");
		file.Line();

		if (inventory.Asked.Count > AskedRuns)
		{
			var asked = new int[inventory.Unworded.Count];

			foreach (var run in inventory.Asked)
				for (var number = run.From; number <= run.To; number++)
					asked[number] = 1;

			file.Line("/// <summary>By kind, whether a token of it can stand right before a character that continues a word.</summary>");
			file.Line($"static readonly byte[] Asked_DotGram = {{ {string.Join(", ", asked)} }};");
			file.Line();
		}

		if (boundaries.Count > 1)
		{
			file.Line("/// <summary>By kind, which boundary its keywords were woven with.</summary>");
			file.Line($"static readonly {(boundaries.Count > 256 ? "int" : "byte")}[] WordBoundaryOf_DotGram = {{ {string.Join(", ", inventory.WordBoundaryOf.Select(static one => Math.Max(one, 0)))} }};");
			file.Line();
			file.Line("/// <summary>Whether a character continues a word after a keyword of this kind.</summary>");

			using (file.Block("static bool WordGoesOn_DotGram(int kind, char c)"))
			{
				file.Line("switch (WordBoundaryOf_DotGram[kind])");

				using (file.Block(""))
				{
					for (var at = 0; at < boundaries.Count - 1; at++)
						file.Line($"case {at}: return WordGoesOn_DotGram{at}(c);");

					file.Line($"default: return WordGoesOn_DotGram{boundaries.Count - 1}(c);");
				}
			}

			file.Line();
		}

		for (var at = 0; at < boundaries.Count; at++)
			WordGoesOn(file, boundaries.Count > 1 ? at.ToString(System.Globalization.CultureInfo.InvariantCulture) : "", boundaries[at]);
	}

	static void WordGoesOn(Writer file, string suffix, Node.Element boundary)
	{
		file.Line("/// <summary>Whether a character continues a word, which no keyword may be followed by.</summary>");

		using (file.Block($"static bool WordGoesOn_DotGram{suffix}(char c)"))
		{
			if (boundary.References.Count > 0)
			{
				file.Line($"return {Test(boundary)};");

				return;
			}

			var ranges = FirstSets.OfElement(boundary).Ranges;
			var low    = 0UL;
			var high   = 0UL;

			foreach (var range in ranges)
				for (var c = (int)range.From; c <= range.To && c < 128; c++)
					if (c < 64)
						low |= 1UL << c;
					else
						high |= 1UL << (c - 64);

			file.Line("if (c < 128)");
			file.Then($"return ((c < 64 ? 0x{low:X}UL >> c : 0x{high:X}UL >> (c - 64)) & 1) != 0;");
			file.Line();

			if (boundary.Categories.Count > 0)
			{
				file.Line($"return {Test(boundary)};");

				return;
			}

			var above = ranges
				.Where(range => range.To >= 128)
				.Select(range => range.From >= 128 ? range : new CharRange((char)128, range.To))
				.ToList();

			file.Line(above.Count == 0
				? "return false;"
				: $"return {Test(new Node.Element(false, above, [], []))};");
		}

		file.Line();
	}

	/// <summary>
	/// Writes what a refusal says where the tokenizer stopped: one method for every entry that
	/// refuses there, kept out of line as the refusal is.
	/// </summary>
	/// <remarks>
	/// The character is quoted as <see cref="CharacterText.Shown"/> quotes it, written out here: the
	/// generated parser has no runtime to call.
	/// </remarks>
	static void WriteUnexpected(Writer file)
	{
		file.Line("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");

		using (file.Block("static string Unexpected_DotGram(string source, int at)"))
		{
			file.Line("if (at >= source.Length)");
			file.Then("return \"Expected more input.\";");
			file.Line();
			file.Line("var stopped = source[at];");
			file.Line("string shown;");
			file.Line();

			using (file.Block("switch (stopped)"))
			{
				file.Line("case '\\'': shown = \"\\\\'\"; break;");
				file.Line("case '\\\\': shown = \"\\\\\\\\\"; break;");
				file.Line("case '\\t': shown = \"\\\\t\"; break;");
				file.Line("case '\\r': shown = \"\\\\r\"; break;");
				file.Line("case '\\n': shown = \"\\\\n\"; break;");
				file.Line("default:");
				file.Then(
					"shown = global::System.Char.IsSurrogatePair(source, at) ? source.Substring(at, 2) : " +
					"stopped != ' ' && " +
					"global::System.Char.GetUnicodeCategory(stopped) >= global::System.Globalization.UnicodeCategory.SpaceSeparator && " +
					"global::System.Char.GetUnicodeCategory(stopped) <= global::System.Globalization.UnicodeCategory.Surrogate " +
					"? \"\\\\u\" + ((int)stopped).ToString(\"X4\", global::System.Globalization.CultureInfo.InvariantCulture) " +
					": stopped.ToString();");
				file.Then("break;");
			}

			file.Line();
			file.Line("return \"Unexpected character '\" + shown + \"'.\";");
		}

		file.Line();
	}

	/// <summary>
	/// The lexical half of a split grammar: the scanner, the seam, and the loop.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Three things and none of them new. <c>LexerEmitter</c> writes the machine that reads
	/// the patterns together; §4.5's <c>trivia</c> is already an atomic-braced rule that
	/// compiles to a scanner with nothing written down, so it is asked for rather than
	/// recognized again; and the loop between them is what a tokenizer is.
	/// </para>
	/// <para>
	/// Whitespace is skipped and not reported, which is why it is not a pattern. Making it
	/// one was tried: the subset construction crosses a comment's <c>any</c> with every atom
	/// of every other pattern, and it ran for ten minutes without finishing.
	/// </para>
	/// </remarks>
	static string Lexical(LexicalSplit lexical, Machine? valuing, bool utf8Literals, ExpectedSets expectedSets, MachinePlan seamPlan)
	{
		var file = new Writer(0);

		file.Write(LexerEmitter.Emit(lexical.Inventory.Machine!, utf8: utf8Literals));
		file.Line();

		// And the same machine without the terminals the lexer begins and something else measures,
		// answering in the first machine's kinds: read where one of them was begun and what
		// measures it refused, so that the position is lexed as if the terminal were not there.
		// Nothing asks it whether the text ends inside a token, so it has no RunsOut.
		if (lexical.Inventory.Masked is { } masked)
		{
			file.Write(LexerEmitter.Emit(masked, "_Unbound", utf8: utf8Literals, kinds: lexical.Inventory.MaskedKinds, runsOut: false));
			file.Line();
		}

		// And for a terminal that binds text in some alternatives only, the machine over what
		// those necessarily begin with: run at a token's start, it says whether the rule has to
		// read the token again at all.
		foreach (var continuation in lexical.Inventory.Continued)
			if (continuation.Tagged is { } tagged)
			{
				file.Write(LexerEmitter.Emit(tagged, $"_Tag{continuation.Kind}", utf8: utf8Literals, runsOut: false));
				file.Line();
			}

		if (lexical.Inventory.Asked.Count > 0)
			Unworded(file, lexical.Inventory);

		var seam = Seam(lexical, expectedSets);

		seam.Plan = seamPlan;

		var skipping = lexical.Trivia
			.Select(rule => (Rule: rule, Name: seam.Scanner(rule)))
			.FirstOrDefault(one => one.Name is not null);

		// The scanners first: a character table is declared by the scanner that tests with it, and
		// the extras name only the tables some scanner used.
		var scanners = seam.RenderScanners();

		foreach (var extra in seam.Extras())
		{
			file.Write(extra);
			file.Line();
		}

		file.Write(scanners);

		if (valuing is not null)
			file.Write(Rereading(lexical, valuing));

		file.Line("/// <summary>What a tokenized parse reads: the kinds, and where each one was.</summary>");
		file.Line("/// <remarks>");
		file.Line("/// Three arrays and a count, kept for the next parse on this thread the way the");
		file.Line("/// parser itself is. Allocated afresh they were the whole of what a split grammar");
		file.Line("/// cost over a character one on a short input — three allocations sized to the");
		file.Line("/// input, against a parse that reads a dozen tokens.");
		file.Line("/// </remarks>");
		file.Line("/// <remarks>");
		file.Line("/// Sized by the tokens there turn out to be rather than by the characters there");
		file.Line("/// are. A token is several characters, so the input's length is a bound four or");
		file.Line("/// more times what a document needs: three and three-quarter megabytes of SQL");
		file.Line("/// asked for thirty-eight of arrays and used nine. The guess starts at a quarter");
		file.Line("/// of the input and doubles, which for ordinary text never grows at all.");
		file.Line("/// </remarks>");

		using (file.Block("sealed class Tokens_DotGram"))
		{
			file.Line("internal char[] Kinds   = new char[0];");
			file.Line("internal int[]  Starts  = new int[0];");
			file.Line("internal int[]  Lengths = new int[0];");
			file.Line("internal int    Count;");
			file.Line("internal int    Stopped;");
			file.Line();
			file.Line("/// <summary>Whether the text ends inside the last token, which is then of no kind.</summary>");
			file.Line("/// <remarks>");
			file.Line("/// An unclosed string, a comment that is a token, half an operator, at the end of the text");
			file.Line("/// or of the window: not a character no token begins with, but a token more input could");
			file.Line("/// finish. A reading that reaches it is starved, whether it refused there or read it.");
			file.Line("/// </remarks>");
			file.Line("internal bool   Cut;");
			file.Line();
			file.Line("/// <summary>What the last parse asked of this buffer: its room, in its own unit.</summary>");
			file.Line("/// <remarks>");
			file.Line("/// The arrays are sized from a GUESS at the token count, so their length is not a");
			file.Line("/// count of anything and cannot be held against Count: a document of long tokens");
			file.Line("/// guesses high and would read as idle on every parse of it, steady or not. What");
			file.Line("/// the guess WAS is the honest other side, and Room is where it is known.");
			file.Line("/// </remarks>");
			file.Line("internal int    Asked;");
			file.Line();
			file.Line("/// <summary>The entry the parse holding this buffer was rented by (Machine.EntryNumber).</summary>");
			file.Line("internal int    Renter;");
			file.Line();
			file.Line("/// <summary>The entry whose parse last used the room, or that made the buffer: its parses age it by whole rounds.</summary>");
			file.Line("internal int    Owner;");
			file.Line();
			using (file.Block("internal void Room(int length)"))
			{
				file.Line("Asked = length;");
				file.Line();
				file.Line("if (Kinds.Length >= length)");
				file.Then("return;");
				file.Line();
				file.Line("Kinds   = new char[length];");
				file.Line("Starts  = new int[length];");
				file.Line("Lengths = new int[length];");
			}

			file.Line();
			file.Line("/// <summary>Room for one more, keeping what is already written.</summary>");

			using (file.Block("internal void Grow(int count)"))
			{
				file.Line("if (Kinds.Length > count)");
				file.Then("return;");
				file.Line();
				file.Line("var size = Kinds.Length < 16 ? 16 : Kinds.Length * 2;");
				file.Line();
				file.Line("global::System.Array.Resize(ref Kinds,   size);");
				file.Line("global::System.Array.Resize(ref Starts,  size);");
				file.Line("global::System.Array.Resize(ref Lengths, size);");
			}
		}

		file.Line();
		file.Line("/// <summary>The last set this thread used — one slot, taken out while in use.</summary>");
		file.Line("/// <remarks>");
		file.Line("/// Taken out rather than shared, so a parse reached from inside another — a guard");
		file.Line("/// that parses, a value that does — gets its own. Ordinary buffers are reused;");
		file.Line("/// stores exceeding the retained-capacity budget are left for collection.");
		file.Line("/// </remarks>");
		file.Line("[global::System.ThreadStatic]");
		file.Line("static Tokens_DotGram? _spareTokens;");
		file.Line();
		file.Line("/// <summary>Spares below the one slot, for parses reached from inside others; made the first time one is.</summary>");
		file.Line("[global::System.ThreadStatic]");
		file.Line("static Tokens_DotGram?[]? _deeperTokens;");
		file.Line();
		file.Line("[global::System.ThreadStatic]");
		file.Line("static int _deeperTokenCount;");
		file.Line();
		file.Line("/// <summary>A buffer past the bound, kept while this thread keeps wanting it.</summary>");
		file.Line("[global::System.ThreadStatic]");
		file.Line("static Tokens_DotGram? _largeTokens;");
		file.Line();
		file.Line("/// <summary>Parses in a row that did not use the room, each by its part of a round (a round counts 2^24); at eight rounds it is let go of.</summary>");
		file.Line("[global::System.ThreadStatic]");
		file.Line("static long _largeTokensIdle;");
		file.Line();
		file.Line("/// <summary>And where it goes then: reachable until the memory is wanted elsewhere.</summary>");
		file.Line("[global::System.ThreadStatic]");
		file.Line("static global::System.WeakReference<Tokens_DotGram>? _largeTokensLetGo;");
		file.Line();
		file.Line("/// <summary>Parses in a row that left most of the ordinary spare's room unused, counted the same way.</summary>");
		file.Line("[global::System.ThreadStatic]");
		file.Line("static long _spareTokensIdle;");
		file.Line();
		file.Line("/// <summary>And where the ordinary spare goes when it has been too big for too long.</summary>");
		file.Line("[global::System.ThreadStatic]");
		file.Line("static global::System.WeakReference<Tokens_DotGram>? _spareTokensLetGo;");
		file.Line();

		using (file.Block("static Tokens_DotGram Rented_DotGram(int entry)"))
		{
			file.Line("var spare = _spareTokens;");
			file.Line();
			file.Line("if (spare != null)");
			file.Then("_spareTokens = null;");

			using (file.Block("else if (_deeperTokenCount > 0)"))
			{
				file.Line("spare = _deeperTokens![--_deeperTokenCount]!;");
				file.Line("_deeperTokens![_deeperTokenCount] = null;");
			}

			using (file.Block("else if (_largeTokens != null)"))
			{
				file.Line("spare = _largeTokens;");
				file.Line("_largeTokens = null;");
			}

			using (file.Block("else if (_largeTokensLetGo != null && _largeTokensLetGo.TryGetTarget(out var letGo))"))
			{
				file.Line("spare = letGo;");
				file.Line("_largeTokensLetGo.SetTarget(null!);");
			}

			using (file.Block("else if (_spareTokensLetGo != null && _spareTokensLetGo.TryGetTarget(out var letGoSpare))"))
			{
				file.Line("spare = letGoSpare;");
				file.Line("_spareTokensLetGo.SetTarget(null!);");
			}

			file.Line("else");
			file.Then("return new Tokens_DotGram { Renter = entry, Owner = entry };");
			file.Line();
			file.Line("spare.Renter = entry;");
			file.Line();
			file.Line("return spare;");
		}

		file.Line();

		using (file.Block("static void Recycle_DotGram(Tokens_DotGram tokens)"))
		{
			file.Line("// Past the bound the buffer is not thrown away - that was a cliff and not a");
			file.Line("// bound: a document one token over rebuilt it on every parse. It goes to a slot");
			file.Line("// of its own, held while the work keeps wanting it and let go of afterwards.");
			file.Line("// Its three arrays hold numbers, so what the slot pins is numbers.");
			file.Line("var room = (long)tokens.Kinds.Length;");
			file.Line("var used = (long)tokens.Asked;");
			file.Line();
			using (file.Block("if (room + tokens.Starts.Length + tokens.Lengths.Length > 1048576)"))
			{
				file.Line("if (_largeTokens != null && !ReferenceEquals(_largeTokens, tokens))");
				file.Then("(_largeTokensLetGo ??= new global::System.WeakReference<Tokens_DotGram>(_largeTokens)).SetTarget(_largeTokens);");
				file.Line();
				file.Line("// The same question the ordinary slot asks below: is the room far larger than");
				file.Line("// the room this parse asked for. The bound decides which slot holds the buffer.");
				file.Line("// A parse of another entry than the one that last used the room counts only its share");
				file.Line("// of a round, and never less than 1/512 of one, as every pool of the parser counts it");
				file.Line("// (CSharpEmitter.Aged says why).");
				using (file.Block("if (room <= 4L * used)"))
				{
					file.Line("_largeTokensIdle = 0;");
					file.Line("tokens.Owner = tokens.Renter;");
				}

				using (file.Block("else if ((_largeTokensIdle += tokens.Renter == tokens.Owner ? 1L << 24 : global::System.Math.Max((global::System.Math.Min(room, 8L * (used + 1L)) << 24) / room, 1L << 15) + 1L) >= 8L << 24)"))
				{
					file.Line("(_largeTokensLetGo ??= new global::System.WeakReference<Tokens_DotGram>(tokens)).SetTarget(tokens);");
					file.Line("_largeTokens = null;");
					file.Line("_largeTokensIdle = 0;");
					file.Line();
					file.Line("return;");
				}
				file.Line();
				file.Line("_largeTokens = tokens;");
				file.Line();
				file.Line("return;");
			}
			file.Line();
			file.Line("// The ordinary slot lets go by the rule the parked one uses, and against the same");
			file.Line("// quantity: the room this parse asked for, which is what the arrays were sized");
			file.Line("// from. Held against Count instead, a document of long tokens reads as idle on");
			file.Line("// every parse of it, because the length of these arrays is a guess and not a count.");
			using (file.Block("if (room <= 4L * used)"))
			{
				file.Line("_spareTokensIdle = 0;");
				file.Line("tokens.Owner = tokens.Renter;");
			}

			using (file.Block("else if ((_spareTokensIdle += tokens.Renter == tokens.Owner ? 1L << 24 : global::System.Math.Max((global::System.Math.Min(room, 8L * (used + 1L)) << 24) / room, 1L << 15) + 1L) >= 8L << 24)"))
			{
				file.Line("(_spareTokensLetGo ??= new global::System.WeakReference<Tokens_DotGram>(tokens)).SetTarget(tokens);");
				file.Line("_spareTokensIdle = 0;");
				file.Line();
				file.Line("return;");
			}
			file.Line();
			file.Line("if (_spareTokens == null)");
			file.Then("_spareTokens = tokens;");
			file.Line($"else if (_deeperTokenCount < {DeeperSpares})");
			file.Then($"(_deeperTokens ??= new Tokens_DotGram?[{DeeperSpares}])[_deeperTokenCount++] = tokens;");
		}

		file.Line();
		file.Line("/// <summary>The input as kinds, with where each one was.</summary>");
		file.Line("/// <remarks>");
		file.Line("/// The seam first and then a terminal, which is §4.5 read from the other side:");
		file.Line("/// trivia stands between operands, so between tokens is exactly where it stands.");
		file.Line("/// A character that begins no terminal stops the scan and is reported as where");
		file.Line("/// the input stopped being this language.");
		file.Line("/// </remarks>");

		// What the tokenizer is handed to hand on to the machine that measures a terminal over its text (ValuingAsks),
		// and the same handed on. A cutting whose measuring reads the context is the parse's and not the string's:
		// it is not kept for the next reading of the same string, so there is nothing to keep it in. One whose
		// measuring tests the reading is kept beside the reading it was cut as (CuttingAsks).
		var asks      = valuing is null ? default : ValuingAsks.Of(valuing);
		var taken     = asks.Parameters(lexical.Source.Context, locating: false);
		var handed    = asks.Arguments("context", "parserReading", locating: null);
		var cuts      = CuttingAsks(lexical);
		var byReading = cuts.Reading;

		// The kept cutting is what a reading from a position cuts the input with, and a grammar
		// none of whose directives asks for one has no use for it.
		var whole = file;

		file = new Writer(whole.Depth);

		if (!cuts.Context)
		{
			file.Line();
			file.Line("/// <summary>The inputs whose kinds this thread still holds, and the kinds it holds for them.</summary>");
			file.Line("/// <remarks>");
			file.Line("/// A reading that begins where it is told cuts the whole input into kinds, and a host");
			file.Line("/// reading one value after another from one text would cut it again for every value:");
			file.Line("/// the text once per value is the square of the text. So the last cutting is kept and");
			file.Line("/// handed back where the next reading comes with the same string.");
			file.Line("/// </remarks>");
			file.Line("/// <remarks>");
			file.Line("/// Two of them, and not one. A host alternating between two documents would otherwise");
			file.Line("/// hold neither, and a parse reached from inside a factory of another — reading its own");
			file.Line("/// text — would push out the reading that called it and give the square back.");
			file.Line("/// </remarks>");
			file.Line("/// <remarks>");
			file.Line("/// The input is held weakly and the kinds strongly: the kinds are as long as the text,");
			file.Line("/// and a thread-static holding a document nobody else has is the leak this is not.");
			file.Line("/// Where the input is gone, so are its kinds, at the next reading that looks.");
			file.Line("/// A cutting that leaves a slot is let go of and never pooled: the reading it was");
			file.Line("/// cut for may still be holding it, and a pooled set is written over by the next.");
			file.Line("/// A string only: what a caller may write into between two readings — an array of");
			file.Line("/// bytes, a memory — would make a kept cutting a lie, so the byte forms keep none.");
			file.Line("/// </remarks>");
			file.Line("[global::System.ThreadStatic]");
			file.Line("static global::System.WeakReference<string>[]? _cutInputs;");
			file.Line();
			file.Line("[global::System.ThreadStatic]");
			file.Line("static Tokens_DotGram?[]? _cutTokens;");
			file.Line();
			file.Line("[global::System.ThreadStatic]");
			file.Line("static int _cutNext;");
			file.Line();

			if (byReading)
			{
				file.Line("/// <summary>The reading each kept cutting was cut as: what it measured asks which one it is.</summary>");
				file.Line("[global::System.ThreadStatic]");
				file.Line("static int[]? _cutReadings;");
				file.Line();
			}

			// A kept cutting is a reading of another entry to the pool's buffers, and the one that
			// hands nothing back: so it ages them itself, by its share of a round, as another
			// entry's reading returned would (Aged). Without it, a thread that read one huge text
			// whole and then only parts of texts from a position would hold that text's buffer
			// for good. A reading served from a kept cutting ages them too (Tokenized_DotGram).
			file.Line("/// <summary>A cutting kept for the next reading of its text ages the pool's buffers as a reading of another entry does.</summary>");

			using (file.Block("static void Passed_DotGram(long used)"))
			{
				foreach (var (slot, idle, letGo) in new[]
				{
					("_largeTokens", "_largeTokensIdle", "_largeTokensLetGo"),
					("_spareTokens", "_spareTokensIdle", "_spareTokensLetGo"),
				})
				{
					if (slot != "_largeTokens")
						file.Line();

					using (file.Block($"if ({slot} is {{ }} {slot.TrimStart('_')})"))
					{
						var held = slot.TrimStart('_');

						file.Line($"var room = (long){held}.Kinds.Length;");
						file.Line();

						using (file.Block($"if (room > 4L * used && ({idle} += global::System.Math.Max((global::System.Math.Min(room, 8L * (used + 1L)) << 24) / room, 1L << 15) + 1L) >= 8L << 24)"))
						{
							file.Line($"({letGo} ??= new global::System.WeakReference<Tokens_DotGram>({held})).SetTarget({held});");
							file.Line($"{slot} = null;");
							file.Line($"{idle} = 0;");
						}
					}
				}
			}

			file.Line();
			file.Line("/// <summary>The whole input as kinds, cut now or kept from the reading before this one.</summary>");

			using (file.Block($"static Tokens_DotGram Tokenized_DotGram(string input{taken})"))
			{
				file.Line("var inputs = _cutInputs;");
				file.Line("var kept   = _cutTokens;");

				if (byReading)
					file.Line("var cutAs  = _cutReadings;");

				file.Line();

				using (file.Block(byReading ? "if (inputs != null && kept != null && cutAs != null)" : "if (inputs != null && kept != null)"))
				using (file.Block("for (var slot = 0; slot < inputs.Length; slot++)"))
				{
					file.Line("var held = inputs[slot];");
					file.Line();
					file.Line("if (held == null || kept[slot] == null)");
					file.Then("continue;");
					file.Line();

					using (file.Block("if (!held.TryGetTarget(out var was))"))
					{
						file.Line("// The text is gone and its kinds go with it — dropped and not pooled: a");
						file.Line("// reading that took these kinds may still be reading them.");
						file.Line("inputs[slot] = null!;");
						file.Line("kept[slot]   = null;");
						file.Line();
						file.Line("continue;");
					}

					file.Line();

					using (file.Block(byReading ? "if (ReferenceEquals(was, input) && cutAs[slot] == parserReading)" : "if (ReferenceEquals(was, input))"))
					{
						file.Line("var cut = kept[slot]!;");
						file.Line();
						// A reading served from the kept cutting is as foreign to the pool's buffers
						// as the one that cut it: aged the same way, or a thread that read one
						// small text from a position over and over would hold for good the buffer
						// a huge whole reading grew. Not aged when the buffer is within four times
						// the kept text (Passed_DotGram): then the pool's buffer is a second copy
						// of that size, idle while the text is read from positions, and used again
						// by the next whole reading of it. The cutting itself is not touched: it is
						// its own buffer, not the pool's, and lives as long as its text.
						file.Line("Passed_DotGram(cut.Asked);");
						file.Line();
						file.Line("return cut;");
					}
				}

				file.Line();
				// Into a buffer of its own and not the pool's: a kept cutting is never handed back, so
				// one rented would take out of the pool for good the buffer a whole reading grew, and
				// the next whole reading grew another (the first reading from a position in every new
				// text cost a whole document's tokens).
				file.Line($"var tokens = Tokenize_DotGram(new Tokens_DotGram(), input, 0, input.Length, true{handed});");
				file.Line();
				file.Line("Passed_DotGram(tokens.Asked);");
				file.Line();
				file.Line("inputs ??= _cutInputs = new global::System.WeakReference<string>[2];");
				file.Line("kept   ??= _cutTokens = new Tokens_DotGram?[2];");

				if (byReading)
					file.Line("cutAs  ??= _cutReadings = new int[2];");

				file.Line();
				file.Line("var next = _cutNext;");
				file.Line();
				file.Line("_cutNext = next + 1 == inputs.Length ? 0 : next + 1;");
				file.Line();
				file.Line("// What was in the slot is let go of and not pooled. A reading that took it is");
				file.Line("// still holding it — this very cutting may be one its own factory asked for —");
				file.Line("// and a pooled set is written over by the next cutting, under the reading.");
				file.Line("inputs[next] = new global::System.WeakReference<string>(input);");
				file.Line("kept[next]   = tokens;");

				if (byReading)
					file.Line("cutAs[next]  = parserReading;");

				file.Line();
				file.Line("return tokens;");
			}
		}

		file.Line();

		if (lexical.Source.Publications.Any(static one => one.Positional))
			whole.Write(file.ToString());
		else
			whole.Line();

		file = whole;

		WriteUnexpected(file);

		file.Line($"static Tokens_DotGram Tokenize_DotGram(Tokens_DotGram tokens, string input{taken}) => Tokenize_DotGram(tokens, input, 0, input.Length, false{handed});");
		file.Line();
		file.Line("/// <summary>The kinds between two offsets of the input, with where each one was.</summary>");
		file.Line("/// <remarks>");
		file.Line("/// What a reading over a window of the text reads. The characters past the window are");
		file.Line("/// not there for it — a token that would run over the edge ends at it — and the");
		file.Line("/// positions are still offsets into the whole input.");
		file.Line("/// </remarks>");
		file.Line("/// <remarks>");
		file.Line("/// <c>through</c> says whether the cutting goes on past a character no token begins");
		file.Line("/// with. A whole parse is refused there and stops; a reading from a position or in a");
		file.Line("/// window is not, and the character becomes a token of no kind, which no terminal");
		file.Line("/// reads: it ends what such a reading can read without being taken for the end of");
		file.Line("/// the text.");
		file.Line("/// </remarks>");

		using (file.Block($"static Tokens_DotGram Tokenize_DotGram(Tokens_DotGram tokens, string input, int from, int to, bool through{taken})"))
		{
			file.Line("tokens.Cut = false;");
			file.Line();
			// A quarter of the characters is a fair first guess at how many tokens there
			// are, and being wrong costs a doubling rather than a document's worth of array.
			// That holds for the whole input and not for a window inside it: a window is read
			// while the reading around it still holds its own tokens, and a window nested in a
			// window — the hole of an interpolated string inside a hole — is text every level
			// around it holds as a single token. A quarter of each window was then a quarter of
			// everything nested in it, held at every level at once: bytes that grew as the square
			// of the depth, seventy-six megabytes at 3,200 levels. A window starts at sixty-four
			// tokens, more than a hole usually holds, and doubles as its tokens come. What it
			// asks is the guess, and at the end at least the room it took (below), so that the
			// rule which lets a spare go never takes a window's growth for room left unused.
			file.Line("var window  = from != 0 || to != input.Length;");
			file.Line();

			using (file.Block("if (!window)"))
			{
				file.Line("tokens.Room((to - from) / 4 + 16);");
			}

			using (file.Block("else"))
			{
				file.Line("tokens.Room(64);");
				file.Line();
				file.Line("tokens.Asked = (to - from) / 4 + 16;");
			}

			file.Line();
			file.Line("var text    = global::System.MemoryExtensions.AsSpan(input, 0, to);");
			file.Line("var kinds   = tokens.Kinds;");
			file.Line("var starts  = tokens.Starts;");
			file.Line("var lengths = tokens.Lengths;");
			file.Line();
			file.Line("var count   = 0;");
			file.Line("var p       = from;");
			file.Line("var stopped = -1;");

			// Where a pair the trivia counts opened at or after the place the trivia stopped, and the
			// text ended inside it (Machine.RecordsRunOut).
			var runsOut = skipping.Name is not null && seam.ScannerRunsOut(skipping.Rule);

			if (runsOut)
				file.Line("var ranOut  = -1;");

			file.Line();

			using (file.Block("while (true)"))
			{
				if (skipping.Name is { } scanner)
				{
					var asked = $"{scanner}(text, p{(runsOut ? ", ref ranOut" : "")}{(seam.ScannerReports(skipping.Rule) ? ", out _" : "")})";

					// What stands between two tokens is most often nothing, or blanks, and neither is
					// worth the scanner: a call, its frame, and every alternative of the trivia asked
					// in turn to find that none begins here — a third of what cutting an ordinary text
					// into tokens cost. So the blanks are stepped over here, and the scanner is asked
					// only where something else the trivia begins with stands, or a character past
					// ASCII, which is its own to judge (Between).
					if (Between(lexical.Source, skipping.Rule) is var (blanks, begun) && (blanks is not null || begun is not null))
					{
						using (file.Block(blanks is null ? "if ((uint)p < (uint)text.Length)" : "while ((uint)p < (uint)text.Length)"))
						{
							file.Line("var ahead = text[p];");
							file.Line();

							if (blanks is not null)
							{
								using (file.Block($"if ({blanks})"))
								{
									file.Line("p++;");
									file.Line();
									file.Line("continue;");
								}

								file.Line();
							}

							using (file.Block(begun is null ? $"if (ahead >= {AsciiSize})" : $"if (ahead >= {AsciiSize} || {begun})"))
							{
								file.Line($"var skipped = {asked};");
								file.Line();
								file.Line("if (skipped > p)");
								file.Then("p = skipped;");
							}

							if (blanks is not null)
							{
								file.Line();
								file.Line("break;");
							}
						}

						file.Line();
					}
					else
					{
						file.Line($"var skipped = {asked};");
						file.Line();
						file.Line("if (skipped > p)");
						file.Then("p = skipped;");
						file.Line();
					}
				}

				// The trivia's reading from here reached the end of the text inside a pair it counts:
				// everything from here on is inside that pair or the trivia before it, and the tokens
				// stop here, as at a character no token begins with, so the pair is refused where the
				// trivia that opened it began. Read on as tokens instead, the trivia would be asked
				// again inside the pair, at every opening it holds, each asking reading to the end.
				// Where the tokens go on past such a character, the rest is one token of no kind.
				if (runsOut)
				{
					using (file.Block("if (ranOut >= p)"))
					{
						using (file.Block("if (!through)"))
						{
							file.Line(Past);
							file.Line("tokens.Count   = count;");
							file.Line("tokens.Stopped = p;");
							file.Line();
							file.Line("return tokens;");
						}

						file.Line();
						file.Line("if (stopped < 0)");
						file.Then("stopped = p;");
						file.Line();
						file.Line("if (count == kinds.Length)");

						using (file.Block(""))
						{
							file.Line("tokens.Grow(count);");
							file.Line();
							file.Line("kinds   = tokens.Kinds;");
							file.Line("starts  = tokens.Starts;");
							file.Line("lengths = tokens.Lengths;");
						}

						file.Line();
						file.Line("kinds  [count] = (char)0;");
						file.Line("starts [count] = p;");
						file.Line("lengths[count] = text.Length - p;");
						file.Line("count++;");
						file.Line();
						file.Line("break;");
					}

					file.Line();
				}

				file.Line("if (p >= text.Length)");
				file.Then("break;");
				file.Line();

				// The terminals the lexer does not measure, asked before it and in the order
				// the grammar names them: there is no automaton to run them together, so there
				// is nothing to decide between them by, and ordered choice (§3) is the only
				// rule that does not need one. A grammar with none of them writes exactly what
				// it always wrote.
				if (lexical.Inventory.Externals.Count > 0)
				{
					file.Line("var kind = 0;");
					file.Line("var end  = p;");
					file.Line();

					var asked = 0;

					foreach (var (pattern, number) in lexical.Inventory.Externals)
					{
						var at = "at" + asked++;

						// A success that stood is no token. Where the site marks that it reads something, it throws
						// instead, as it does wherever else it is called.
						var moved = lexical.Source.Bodies[pattern.Rule] is Node.External { Least: > 0 } marked
							? HeldToMark(marked, $"{at} - p")
							: $"{at} > p";

						file.Line($"var {at} = p;");
						file.Line();

						using (file.Block($"if (kind == 0 && {HostCall(pattern.Method, (Chars, ""), ("int", "ref"))}(text, ref {at}) && {moved})"))
						{
							file.Line($"kind = {number};");
							file.Line($"end  = {at};");
						}

						file.Line();
					}

					file.Line("if (kind == 0)");
					file.Then("end = Scan(text, p, out kind);");
				}
				else
				{
					file.Line("var end = Scan(text, p, out var kind);");
				}

				file.Line();

				// A terminal the lexer only begins goes on from where its beginning ended, and
				// is measured there by the host or by its rule's machine over characters. Asked
				// only when the automaton stopped on that beginning, so it costs a comparison
				// on every other token; a refusal is a character nothing reads. One that binds
				// text is measured by its own rule from the token's start instead, the binding
				// standing in the beginning (TerminalInventory.Continuation.FromStart).
				var continued = 0;

				// What a measuring is handed besides the text: whatever that machine asks for — the whole input, the
				// context and the reading the tokenizer was handed, and, where locations are decided per call, that this
				// reading does not locate: it builds no value, so there is nothing to offer a location to
				// (RecognitionGraph.LocationsPerCall).
				var measuring = valuing is null ? "" : valuing.Handing("input", "context", "parserReading", "-1");

				// Where a keyword is taken back below, the shorter token found instead may be one
				// of these too, and is measured as the first was.
				var remeasured = lexical.Inventory.Asked.Count > 0 && lexical.Inventory.Continued.Count > 0;

				// Where a terminal that binds text was begun and its rule refused, the position is
				// read again without such terminals, up to where the scan that began it looked —
				// the whole text, or less where a keyword was taken back and a shorter token sought.
				var relexes = lexical.Inventory.Masked is not null;

				if (relexes)
					file.Line("var limit = text.Length;");

				if (remeasured)
				{
					file.Line("var rescanned = false;");
					file.Line();
					file.Line("Measured_DotGram:");
				}
				else if (relexes)
				{
					file.Line();
				}

				// Nearly every token is of none of the kinds a measuring begins from, and was asked
				// about each of them in turn: ten comparisons a token where a grammar has ten such
				// terminals. One test of the range those kinds span answers for all of them at once;
				// a kind inside the range that is none of them goes through the chain as it did.
				var measurable = lexical.Inventory.Continued
					.SelectMany(static one => one.Shared.Prepend(one.Kind).Concat(one.Extended.Select(static pair => pair.Kind)))
					.ToList();

				using (measurable.Count > 2 ? file.Block($"if ((uint)(kind - {measurable.Min()}) <= {measurable.Max() - measurable.Min()}u)") : null)
				foreach (var continuation in lexical.Inventory.Continued)
				{
					var begun = string.Join(" || ", continuation.Shared.Prepend(continuation.Kind).Select(static one => $"kind == {one}"));

					using (file.Block($"{(continued++ == 0 ? "if" : "else if")} ({begun})"))
					{
						if (continuation.Counted is { } pair)
						{
							// Std.Nested's rest, read with its counter. A pair the text ends inside
							// of is cut short (-1, below), as the rule's own reading would say.
							file.Line("var measured = end;");
							file.Line();
							CSharpEmitter.WriteNestedRest(file, pair, "measured", continued.ToString(System.Globalization.CultureInfo.InvariantCulture), ["measured = -1;", "break;"]);
							file.Line();
							file.Line("if (measured < 0)");
							file.Then("kind = -1;");
							file.Line("else");
							file.Then("end = measured;");
						}
						else if (MeasuredBy(lexical, continuation.Tail) is { } rule)
						{
							var output = valuing!.Results.QualifiedOf(rule) is null ? "" : ", out _";
							var from   = continuation.FromStart ? "p" : "end";

							// A terminal that binds text in some alternatives and not in others: where
							// none of what the binding ones necessarily begin with accepts at the
							// token's start, the token was read whole through one that binds nothing,
							// and stands as the automaton gave it (TerminalInventory.Continuation.Tagged).
							if (continuation.Tagged is not null)
							{
								file.Line($"Lex_DotGram_Tag{continuation.Kind}(text, p, out var tagged);");
								file.Line();
							}

							using (continuation.Tagged is not null ? file.Block("if (tagged != 0)") : null)
							{
								file.Line($"var failure  = new {FailureType} {{ Quiet = true }};");
								// The whole input where a construction in that machine asks for it: a
								// terminal's value may be a piece of the text it has to read again later.
								file.Line(
									$"var measured = {Named("Measure", IdentifierOf(rule))}(text, {from}, ref failure{output}" +
									$"{measuring});");
								file.Line();

								// A terminal that binds text: its rule decides the token, from the
								// token's start. Longer than what the automaton read, or begun on its own,
								// it is the terminal. As long as a string another token shares, the kind
								// stays both. Refused, or shorter than the shared string, the position is
								// read again without such terminals, and the other token stands — the
								// answer an ordinary token in its place would have given. Where no other
								// token can stand at such a place, nothing is read again: a refusal is
								// a refusal, cut short where the rule refused at the end of the text.
								if (continuation.FromStart && relexes)
								{
									using (file.Block("if (measured > end)"))
									{
										file.Line($"kind = {continuation.Kind};");
										file.Line("end  = measured;");
									}

									file.Line($"else if (measured >= 0 && kind == {continuation.Kind})");
									file.Then("end = measured;");

									using (file.Block("else if (measured != end)"))
									{
										file.Line("end = Lex_DotGram_Unbound(text.Slice(0, limit), p, out kind);");
										file.Line();

										// Nothing else stands here either. Where the rule refused at the
										// end of the text, the token is cut short rather than refused
										// (-1, below): more input could still complete it.
										using (file.Block("if (kind == 0 && measured < 0)"))
										{
											file.Line($"var again = new {FailureType}();");
											file.Line();
											file.Line(
												$"{Named("Measure", IdentifierOf(rule))}(text, {from}, ref again{output}" +
												$"{measuring});");
											file.Line();
											file.Line("kind = again.OutOfInput == again.Position + 1 || again.Position >= text.Length ? -1 : 0;");
										}
									}
								}
								else
								{
									// The quiet measuring writes down no position, so where it refused it is
									// asked again, recording, whether it ran out of text: a string the text
									// ends inside of is cut short rather than refused (-1, below), as the
									// reading over characters says of an unfinished token. Paid only where
									// the token did not close. Refused with text left, the position is read
									// again without such terminals where a shorter token can stand in its
									// place, and that token stands, as an ordinary token in its place would
									// have; asked of the place where the beginning ended, before `end` is
									// moved.
									using (file.Block("if (measured < 0)"))
									{
										file.Line($"var again = new {FailureType}();");
										file.Line();
										file.Line(
											$"{Named("Measure", IdentifierOf(rule))}(text, {from}, ref again{output}" +
											$"{measuring});");
										file.Line();

										if (relexes)
										{
											file.Line("if (again.OutOfInput == again.Position + 1 || again.Position >= text.Length)");
											file.Then("kind = -1;");
											file.Line("else");
											file.Then("end = Lex_DotGram_Unbound(text.Slice(0, limit), p, out kind);");
										}
										else
										{
											file.Line("kind = again.OutOfInput == again.Position + 1 || again.Position >= text.Length ? -1 : 0;");
										}
									}

									file.Line("else");
									file.Then("end = measured;");
								}
							}
						}
						else
						{
							// Refused by the host, the position is read again as for a rule that refused.
							file.Line("var measured = end;");
							file.Line();
							file.Line($"if ({HostMeasure(lexical, continuation.Tail, "end")})");
							file.Then("end = measured;");
							file.Line("else");
							file.Then(relexes ? "end = Lex_DotGram_Unbound(text.Slice(0, limit), p, out kind);" : "kind = 0;");
						}
					}

					// A longer token that starts with the beginning: the automaton stopped on
					// it and never read this terminal past its beginning, so the rest is
					// measured here too. Longer wins; as long, the token is both; shorter, or
					// refused, it is what the automaton said (TerminalInventory.Continuation).
					foreach (var (longer, union) in continuation.Extended)
					{
						var beginning = continuation.Beginning!;
						var begins    = continuation.BeginningFolds
							// Folded as the automaton folded it, which read the beginning this way.
							? $"text.Length - p >= {beginning.Length} && " +
								$"!({FoldedDiffers($"text.Slice(p, {beginning.Length})", beginning, $"begun{continued}_{longer}")})"
							: beginning.Length == 1
							? $"text[p] == {Char(beginning[0])}"
							: $"global::System.MemoryExtensions.StartsWith(text.Slice(p), global::System.MemoryExtensions.AsSpan({Quoted(beginning)}))";

						using (file.Block($"else if (kind == {longer} && {begins})"))
						{
							var from = continuation.FromStart ? "p" : $"p + {beginning.Length}";

							if (continuation.Counted is { } pair)
							{
								file.Line($"var measured = {from};");
								file.Line();
								CSharpEmitter.WriteNestedRest(file, pair, "measured", $"{continued}_{longer}", ["measured = -1;", "break;"]);
							}
							else if (MeasuredBy(lexical, continuation.Tail) is { } rule)
							{
								var output = valuing!.Results.QualifiedOf(rule) is null ? "" : ", out _";

								file.Line($"var failure  = new {FailureType} {{ Quiet = true }};");
								file.Line(
									$"var measured = {Named("Measure", IdentifierOf(rule))}(text, {from}, ref failure{output}" +
									$"{measuring});");
							}
							else
							{
								file.Line($"var measured = {from};");
								file.Line();
								file.Line($"if (!{HostMeasure(lexical, continuation.Tail, $"({from})")})");
								file.Then("measured = -1;");
							}

							file.Line();

							using (file.Block("if (measured > end)"))
							{
								file.Line($"kind = {continuation.Kind};");
								file.Line("end  = measured;");
							}

							file.Line("else if (measured == end)");
							file.Then($"kind = {union};");
						}
					}
				}

				if (continued > 0)
					file.Line();

				// A keyword is not followed by a character that continues a word (§4.6), and
				// longest match cannot say so: where no pattern covers the longer word, the token
				// ends inside it. Asked only of a kind that can end right before such a character —
				// which most cannot, a keyword that is also a name having taken the longer word
				// already — and then the token is the same without its keywords; where nothing
				// else matched it, the keyword never matched at all and the token is the longest
				// shorter one, asked the same. After the terminals the lexer only begins, so that
				// a longer one of those is not lost to a keyword that would not have stood.
				if (lexical.Inventory.Asked.Count > 0)
				{
					var inventory = lexical.Inventory;
					var goesOn    = inventory.WordBoundaries.Count > 1
						? "WordGoesOn_DotGram(kind, text[end])"
						: "WordGoesOn_DotGram(text[end])";
					var asked     = inventory.Asked.Count > AskedRuns
						? "kind > 0 && Asked_DotGram[kind] != 0"
						: string.Join(" || ", inventory.Asked.Select(static run => run.From == run.To
							? $"kind == {run.From}"
							: $"(uint)(kind - {run.From}) <= {run.To - run.From}u"));

					// A token shortened and measured again is asked whatever its kind: the pruning
					// is about where longest match stops, and this one did not stop there.
					if (remeasured)
						asked = $"{asked} || (rescanned && kind > 0 && Unworded_DotGram[kind] != kind)";

					file.Line($"if (({asked}) && end < text.Length && {goesOn})");

					using (file.Block(""))
					using (file.Block("while (true)"))
					{
						file.Line("kind = Unworded_DotGram[kind];");
						file.Line();
						file.Line("if (kind != 0 || end - 1 <= p)");
						file.Then("break;");
						file.Line();

						if (relexes)
							file.Line("limit = end - 1;");

						file.Line("end = Scan(text.Slice(0, end - 1), p, out kind);");
						file.Line();

						// A shorter token that is a terminal the lexer only begins is measured as
						// the first was, and asked again after.
						if (remeasured)
						{
							var begun = inventory.Continued
								.SelectMany(static one => one.Extended.Select(static pair => pair.Kind).Prepend(one.Kind))
								.Distinct()
								.Select(static one => $"kind == {one}");

							file.Line($"if ({string.Join(" || ", begun)})");

							using (file.Block(""))
							{
								file.Line("rescanned = true;");
								file.Line();
								file.Line("goto Measured_DotGram;");
							}

							file.Line();
						}

						file.Line($"if (kind == 0 || Unworded_DotGram[kind] == kind || !{goesOn})");
						file.Then("break;");
					}

					file.Line();
				}

				// A continuation measured by a rule says -1 where the text ended inside it.
				var cutShort = lexical.Inventory.Continued.Any(one => one.Counted is not null || MeasuredBy(lexical, one.Tail) is not null);

				using (file.Block($"if (kind {(cutShort ? "<=" : "==")} 0 || end <= p)"))
				{
					// No token here, and two reasons for it. The text — or the window — may end
					// inside one: an unclosed string, a comment that is a token, half an operator,
					// which more input could still complete. That is the last token, of no kind, and the reading that
					// reaches it is starved rather than refused (§7.5), as it is over characters.
					// Otherwise no token begins with this character at all.
					using (file.Block($"if ({(cutShort ? "kind < 0 || " : "")}Lex_DotGram_RunsOut(text, p))"))
					{
						file.Line("tokens.Cut = true;");
						file.Line();
						file.Line("kind = 0;");
						file.Line("end  = text.Length;");
					}

					using (file.Block("else if (!through)"))
					{
						file.Line(Past);
						file.Line("tokens.Count   = count;");
						file.Line("tokens.Stopped = p;");
						file.Line();
						file.Line("return tokens;");
					}

					using (file.Block("else"))
					{
						file.Line("if (stopped < 0)");
						file.Then("stopped = p;");
						file.Line();
						file.Line("kind = 0;");
						file.Line("end  = p + 1;");
					}
				}

				file.Line();

				using (file.Block("if (count == kinds.Length)"))
				{
					file.Line("tokens.Grow(count);");
					file.Line();
					file.Line("kinds   = tokens.Kinds;");
					file.Line("starts  = tokens.Starts;");
					file.Line("lengths = tokens.Lengths;");
				}

				file.Line();
				file.Line("kinds  [count] = (char)kind;");
				file.Line("starts [count] = p;");
				file.Line("lengths[count] = end - p;");
				file.Line("count++;");
				file.Line();
				file.Line("p = end;");
			}

			file.Line();
			file.Line(Past);
			file.Line("tokens.Count   = count;");
			file.Line("tokens.Stopped = stopped;");
			file.Line();
			// A window that grew asked for its guess and took more: a hundred and twenty-eight
			// tokens of one character each are a guess of forty-eight and arrays of two hundred
			// and fifty-six, which the rule that lets a spare go would read as room unused and
			// let go of after eight such readings, to be grown again after a collection. What it
			// asks is then what it took, the tokens and the end written after them. A window can
			// only end here: the returns above are for a cutting that stops, and a window goes on.
			file.Line("if (window && count >= tokens.Asked)");
			file.Then("tokens.Asked = count + 1;");
			file.Line();
			file.Line("return tokens;");
		}

		return file.ToString();
	}

	/// <summary>
	/// <c>find</c>: every occurrence, one at a time.
	/// </summary>
	/// <remarks>
	/// An iterator rather than an array, so that a document with a million occurrences
	/// costs one at a time — and so that "the first one" and "the ones that satisfy this"
	/// are LINQ's rather than three more directives. The span is made where it is passed
	/// and never held in a local, which is what lets this be an iterator at all.
	/// </remarks>
	/// <param name="text">
	/// The publication's names and arguments. In a trace build its <c>Tracing</c> is what it numbers
	/// by: the iterator is then a method of its own, handed the sink by a method that is not one,
	/// since an iterator's body runs at the first <c>MoveNext</c> and the sink is the one set where
	/// the call was made.
	/// </param>
	static void EmitFind(Writer file, PublicationText text, string hands, Func<string, string, string> recognized)
	{
		var (publication, method, name, value, match, built, takes, gives, machine, tracing) =
			(text.Publication, text.Method, text.Name, text.Value, text.Match, text.Built, text.Takes, text.Gives, text.Machine, text.Tracing);

		file.Line($"/// <summary>Every occurrence of <c>{name}</c>, in order, found as it is asked for.</summary>");

		var returns  = $"global::System.Collections.Generic.IEnumerable<{match}>";
		var limited  = LimitedOf(publication, tries: false);
		var limiting = limited is null ? "" : "ParserLimits? limits, ";
		var limits   = limited is null ? "" : "limits, ";

		if (tracing is not null)
		{
			using (Form(file, publication, returns, method, $"string input{takes}", limited, reads: true))
			{
				file.Line($"return {TracedOf(method)}({limits}input{gives}, Tracing_DotGram.Value);");
			}

			file.Line();
			file.Line($"/// <summary>What <c>{method}</c> enumerates, reporting to the sink that was set where it was called.</summary>");
		}

		using (tracing is null
			? Form(file, publication, returns, method, $"string input{takes}", limited, text.Probes, lazy: true)
			: file.Block($"static {returns} {TracedOf(method)}({limiting}string input{takes}, GramTrace? trace)"))
		{
			using (file.Block("for (var start = 0; start <= input.Length; )"))
			{
				file.Line(text.Probes && limited is not null
					? $"var failure = new {FailureType} {{ Quiet = true, Limits = limits }};"
					: $"var failure = new {FailureType} {{ Quiet = true }};");
				file.Line();

				var call = $"{MethodOf(publication.Rule)}(global::System.MemoryExtensions.AsSpan(input), start{hands})";

				if (tracing is not null)
				{
					file.Line(TraceBegin("read", name, "start", machine, "input", null, finding: true, sink: "trace"));
					TracedRead(file, call, built, declare: true, sink: "trace");
				}
				else
				{
					file.Line(
						$"var end = {MethodOf(publication.Rule)}(" +
						$"global::System.MemoryExtensions.AsSpan(input), start{hands});");
				}

				file.Line();

				using (file.Block("if (end < 0)"))
				{
					file.Line("start++;");
					file.Line("continue;");
				}

				file.Line();
				file.Line($"yield return {match}.Success({recognized("start", "end - start")}, start, end - start);");
				file.Line();
				file.Line("// A rule that matches nothing would otherwise find it for ever.");
				file.Line("start = end > start ? end : start + 1;");
			}
		}
	}

	/// <summary>
	/// The type a rule's captures are built into: a constructor and a get-only property
	/// per capture, and nothing else.
	/// </summary>
	/// <remarks>
	/// Nested in the host, unlike the support types of §6.1 — those are shared between
	/// assemblies and so have a version to skew, while this one is generated from the
	/// grammar it belongs to, in the assembly that uses it. That is what lets a published
	/// method hand it back: <c>public</c> where a public signature reaches it, <c>internal</c>
	/// where none does (<see cref="PublicResultTypes"/>), and <c>partial</c> always, so that a host
	/// that hands it out itself declares a part of it and says who may see it. Its constructor is
	/// <c>internal</c>: its parameters are the captures in the order the grammar writes them, so two
	/// captures of one type swapped in the grammar would swap what a caller outside passes without a
	/// word from the compiler. The parser builds it, and code beside the grammar may; a caller reads it.
	/// </remarks>
	/// <param name="access">What the generated part says of who may see it, with its space; empty where the host declares a part.</param>
	static void EmitResultType(Writer file, RecognitionGraph graph, ResultTypes results, RuleSymbol rule, string access)
	{
		var name    = results.NameOf(rule)!;
		var members = graph.Results[rule];

		string Type(ResultMember member)
		{
			return member.IsSequence ? results.ValueOf(member.Rule) + "[]" :
				member.IsOptional ? results.Optional(results.ValueOf(member.Rule)) :
				results.ValueOf(member.Rule);
		}

		file.Line($"/// <summary>What the rule <c>{rule.Name}</c> recognized.</summary>");

		using (file.Block($"{access}sealed partial class {name}"))
		{
			var parameters = members.Select(member => $"{Type(member)} {ResultTypes.ParameterOf(member)}");

			file.Line($"/// <summary>Builds what the rule <c>{rule.Name}</c> recognized from its captures.</summary>");

			using (file.Block($"internal {name}({string.Join(", ", parameters)})"))
				foreach (var member in members)
				{
					var property  = ResultTypes.PropertyOf(member, name);
					var parameter = ResultTypes.ParameterOf(member);

					// A capture written with a capital, `Hour: Hour`, is a parameter spelled as its
					// property, and `Hour = Hour` would assign the parameter to itself.
					file.Line($"{(property == parameter ? "this." : "")}{property} = {parameter};");
				}

			foreach (var member in members)
			{
				file.Line();
				file.Line($"/// <summary>The <c>{member.Name}</c> capture.</summary>");
				file.Line($"public {Type(member)} {ResultTypes.PropertyOf(member, name)} {{ get; }}");
			}
		}
	}

	/// <summary>
	/// The methods a rule's <c>=&gt;</c> expressions become: the C# they named, with the
	/// captures as parameters.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A method rather than an expression written where the value is assigned, and that
	/// is what makes the capture names usable at all — inside the machine they would have
	/// to dodge every local it has, and a capture called <c>p</c> or <c>state</c> would
	/// collide with the recognizer itself. Here they are parameters, in a scope of their
	/// own, named exactly as the grammar named them.
	/// </para>
	/// <para>
	/// One per alternative that carries a <c>=&gt;</c>, in the order they are written,
	/// which is the order the machine numbers them by.
	/// </para>
	/// </remarks>
	internal static IReadOnlyList<Machine.Factory> FactoriesOf(
		RecognitionGraph graph, ResultTypes results, RuleSymbol rule)
	{
		return results.FactoriesOf(graph, rule);
	}

	internal static IReadOnlyList<Machine.Factory> BuildFactories(
		RecognitionGraph graph, ResultTypes results, RuleSymbol rule)
	{
		var name   = IdentifierOf(rule);
		var fold   = graph.Folds.TryGetValue(rule, out var found0) ? found0 : null;
		var layout = LayoutOf(graph, results, rule);
		var found  = new List<Machine.Factory>();

		foreach (var node in Fold.Of(graph.Bodies[rule], fold))
		{
			if (node is not Node.Construct)
				continue;

			var from    = layout.Before(node);
			var to      = layout.After(node);
			var own     = Writes(layout, node);
			var visible = new List<ResultMember>();
			var step    = fold is not null && fold.Accumulators.ContainsKey(node);

			// Only what this alternative wrote, and optional only where this alternative may
			// skip it. A sibling's captures are neither its business nor ever written when it
			// is the one that matched.
			//
			// The range alone does not say that. Before is where an abandoned attempt is put
			// back to, which is in front of the whole choice, so every alternative's range
			// begins at the first one's and a `=>` was handed a chain of tests over slots its
			// own reading can never have filled — one per sibling in front of it, which is
			// quadratic in the alternatives. Eleven of them in the expression language's
			// `Assignment` wrote sixty-six tests where eleven would do.
			foreach (var member in graph.Results[rule])
			{
				var mine = new List<int>();

				foreach (var slot in member.Slots)
					if (slot >= from && slot < to && own.Contains(slot))
						mine.Add(slot);

				if (mine.Count > 0)
					visible.Add(member with
					{
						Slots      = mine,
						// The head a fold shares stands in front of this alternative and is
						// as much a part of it as the tail is.
						IsOptional = !GrammarNormalizer.Writes(node, member.Name) &&
							(layout.SharedHead(node) is not { } head ||
								!GrammarNormalizer.Writes(head, member.Name)),

						// A fold step is applied once per iteration and handed that iteration's
						// captures, so what the fold's loop collects arrives as one of it; what a
						// repetition inside the step collects arrives as the step's sequence.
						IsSequence = step ? mine.Exists(slot => layout.Slots[slot].Collects) : member.IsSequence,
					});
			}

			// The first construction under the plain kind, every later one numbered.
			var number = found.Count == 0 ? "" : found.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

			found.Add(new Machine.Factory(
				node,
				Named("New" + number, name),
				visible,
				fold is not null && fold.Accumulators.TryGetValue(node, out var accumulator)
					? accumulator
					: null,

				// Not where it hands back a value another rule made, which that rule located.
				graph.Located.Contains(rule) && !Machine.HandsBack(node, visible)) { BytesMethod = Named("NewBytes" + number, name) });
		}

		return found;
	}

	/// <summary>
	/// The slots one alternative writes: those captured under it, and those of the head
	/// a left-factoring moved out in front of the choice it stands in, which is as much
	/// its own as what it kept.
	/// </summary>
	static HashSet<int> Writes(CaptureLayout layout, Node alternative)
	{
		var found = new HashSet<int>();

		Gather(alternative);

		if (layout.SharedHead(alternative) is { } head)
			Gather(head);

		return found;

		void Gather(Node node)
		{
			foreach (var one in layout.Through(node))
				if (one is Node.Capture && layout.SlotOrNone(one) is var slot && slot >= 0)
					found.Add(slot);
		}
	}

	/// <summary>
	/// Why this machine has no reader for a carrier to be a property of, or null where it
	/// has one.
	/// </summary>
	/// <remarks>
	/// The words are <see cref="Machine.Refusal"/>'s, which GRAM5005 already says over
	/// kinds; over characters they were worked out and never spoken, so a carrier asked for
	/// over such a grammar changed nothing and said nothing.
	/// </remarks>
	static string? Unread(
		Compiled compiled, RecognitionGraph graph, bool overKinds, bool directAllowed)
	{
		return compiled.Direct ? null :

		// The carrier's own answer first, where it has one. Several of these can be true
		// of one grammar at once — a recovering rule keeps it off the reader and would
		// also be refused by the carrier — and the one worth saying is the one that names
		// what to change to get what was asked for.
		compiled.Plan.Carrier?.WouldRefuse ??

		(compiled.Flat ? "it needs no arena at all — no recursion, no backtracking and no " +
				"construction held back — so it is compiled flat, and a carrier carries what a " +
				"reader holds" :
			compiled.Publications.Any(one => Streams(graph, one, overKinds))
				? "it is read a window at a time, which the engine does" :
			compiled.Machine.Refusal is var (rule, why)
				? (rule is null ? "it" : $"'{graph.Origin(rule).Name}'") + $" cannot be read by methods because {why}"
				: directAllowed ? "it is not read by methods" : "methods are not asked for (Direct = false)");
	}

	/// <summary>Where a rule's captures are, with its fold loop known for what it is.</summary>
	static CaptureLayout LayoutOf(RecognitionGraph graph, ResultTypes results, RuleSymbol rule)
	{
		return CaptureLayout.Of(
			graph.Bodies[rule],
			other => !graph.OwnText.Contains(other) && results.QualifiedOf(other) is not null,
			graph.Folds.TryGetValue(rule, out var fold) ? fold.Loop : null,
			graph.LiftedBody);
	}

	/// <summary>
	/// A line of the author's own C#, under a <c>#line</c> that points back at where they
	/// wrote it (§7.6).
	/// </summary>
	/// <remarks>
	/// <para>
	/// Everything else in this file is machine-written and an error in it is our bug. This
	/// is the exception: the text came from the grammar, the C# compiler will have things
	/// to say about it, and it must say them on the grammar's line. Without the directive
	/// the author is sent into a generated file they did not write and cannot edit.
	/// </para>
	/// <para>
	/// Padded out to the column too, and that is not decoration: an error under one
	/// argument of <c>@Add(l, r)</c> should sit under that argument. The line is written
	/// with no indent of its own so that the padding is the whole of the column.
	/// </para>
	/// <para>
	/// The plain form, not the span form C# 10 added: the consumer's language version is
	/// not ours to assume (.claude/rules/emitted-code.md).
	/// </para>
	/// </remarks>
	/// <remarks>
	/// Only an expression has text of its own; the four the language supplies are written
	/// by the cases above, which know what they are writing and where it is not from.
	/// </remarks>
	/// <summary>
	/// A string as C# spells it, escapes and all.
	/// </summary>
	/// <remarks>
	/// Written here rather than taken from Roslyn: <c>Grammar/</c> does not reference it, and
	/// the rule is short enough to say. A verbatim literal would be shorter to produce and
	/// would put the grammar's own line breaks into the generated file, which is a great deal
	/// of noise in something nobody reads.
	/// <para>
	/// The one spelling of a string the generator has: every literal it writes goes through
	/// here, as every character goes through <see cref="Char"/>. What is not printable is an
	/// escape, and so are U+0085, U+2028 and U+2029, which C# takes for the end of a line inside
	/// a literal as surely as a newline; anything else outside ASCII is itself, so that a
	/// message says what it says.
	/// </para>
	/// </remarks>
	internal static string Quoted(string text)
	{
		return Quote(new System.Text.StringBuilder(text.Length + 2), text).ToString();
	}

	/// <summary><see cref="Quoted"/>, appended where it is wanted rather than made on its own.</summary>
	internal static System.Text.StringBuilder Quote(System.Text.StringBuilder into, string text)
	{
		into.Append('"');

		foreach (var c in text)
			switch (c)
			{
				case '"':  into.Append("\\\""); break;
				case '\\': into.Append("\\\\"); break;
				case '\n': into.Append("\\n");  break;
				case '\r': into.Append("\\r");  break;
				case '\t': into.Append("\\t");  break;
				default:
					if (c < ' ' || c is '\u0085' or '\u2028' or '\u2029')
						into.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
					else
						into.Append(c);

					break;
			}

		return into.Append('"');
	}

	/// <summary>
	/// The expression that creates an array of <paramref name="length"/> elements of
	/// <paramref name="element"/>.
	/// </summary>
	/// <remarks>
	/// C# writes the length in the first rank, whatever the element is: an array of
	/// <c>T[]</c> is <c>new T[n][]</c>, and <c>new T[][n]</c> is no expression at all
	/// (CS1586). A rule whose value is an array, captured in a repetition, collects exactly
	/// that. The ranks are the ones the type ends with, so an array inside a type argument —
	/// <c>List&lt;int[]&gt;</c> — stays where it is.
	/// </remarks>
	internal static string NewArray(string element, string length)
	{
		var rank = element.Length;

		while (rank > 0 && element[rank - 1] == ']')
		{
			var open = element.LastIndexOf('[', rank - 1);

			if (open < 0 || element.IndexOfAny(['<', '>', '(', ')'], open, rank - open) >= 0)
				break;

			rank = open;
		}

		return $"new {element.Substring(0, rank)}[{length}]{element.Substring(rank)}";
	}

	/// <summary>
	/// The expression that makes an array of <paramref name="length"/> elements of
	/// <paramref name="element"/> to be filled and handed on, and the one empty array of that
	/// type where there are none.
	/// </summary>
	/// <remarks>
	/// A repetition that read nothing is the commonest capture there is — the expression
	/// language's `(a)` hands its tuple's tail over empty at every bracket — and an array of
	/// none allocated for each is an object for nothing: an array of none can be neither written
	/// nor told apart from another by what it holds. Where the length is a constant <c>0</c> the
	/// test is not written.
	/// </remarks>
	internal static string FilledArray(string element, string length)
	{
		var empty = $"global::System.Array.Empty<{element}>()";

		return length == "0" ? empty : $"({length} == 0 ? {empty} : {NewArray(element, length)})";
	}

	internal static void Handed(Writer file, ILineMap? lines, Node.Construct construct)
	{
		if (construct.How is Construction.Expression { Text: var text, At: var at })
			Handed(file, lines, at, text + ";");
	}

	internal static void Handed(Writer file, ILineMap? lines, int at, string text)
	{
		if (lines is null || at < 0 || !lines.TryMap(at, out var path, out var line, out var column, out var fromLiteral))
		{
			file.Line("\t" + text);

			return;
		}

		if (fromLiteral)
		{
			// Where the literal stands in its file is the output step's to write (Placed): the line
			// as a count from the literal's first, and on that first line the column as a count from
			// the literal's first character, with a mark where the literal's own column goes.
			file.Exactly(LineMark + line.ToString(System.Globalization.CultureInfo.InvariantCulture));
			file.Exactly((line == 0 ? ColumnMark : "") + new string(' ', column - 1) + text);
		}
		else
		{
			file.Exactly($"#line {line.ToString(System.Globalization.CultureInfo.InvariantCulture)} \"{path}\"");
			file.Exactly(new string(' ', column - 1) + text);
		}

		file.Exactly("#line default");
	}

	/// <summary>A <c>#line</c> whose number and file the output step writes: the mark, then the line's count from the literal's first.</summary>
	/// <remarks>
	/// Control characters no other mark uses: a state is fenced by 1 (Machine.Graph.cs) and a
	/// value table by 3 and 4 (Machine.cs), and both are settled before the file is finished.
	/// </remarks>
	const string LineMark = "#line \u0005";

	/// <summary>Where the literal's own column goes, at the head of the line under such a <c>#line</c>.</summary>
	const string ColumnMark = "\u0006";

	/// <summary>
	/// Whether a grammar's C# can be written under marks: not where the grammar holds either
	/// mark's character, because its C# is copied as written and <see cref="Placed"/> could not
	/// tell a mark of the author's from its own.
	/// </summary>
	internal static bool CanMark(string grammar)
	{
		return grammar.IndexOf(LineMark[LineMark.Length - 1]) < 0 && grammar.IndexOf(ColumnMark[0]) < 0;
	}

	/// <summary>
	/// The emitted text with the place of the literal written into every mark <see cref="Handed"/>
	/// left in it, or the same text where it left none.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The second half of a <c>#line</c> into a grammar written into an attribute (D145). The
	/// compile knows the grammar and not where it stands in its file, so that it can be reused
	/// across every edit that leaves the grammar as it was; this is the part that changes when
	/// the grammar moves, and it is a pass over the text rather than a compile.
	/// </para>
	/// <para>
	/// A mark is only read at the head of a line, which is where <see cref="Handed"/> writes one
	/// and where the author's own C# cannot put one: it is the line after a directive, and a
	/// directive is the generator's.
	/// </para>
	/// </remarks>
	/// <param name="path">The C# file the literal is in.</param>
	/// <param name="line">The literal's first line in it, 1-based.</param>
	/// <param name="column">The literal's first column in it, 1-based.</param>
	internal static string Placed(string text, string path, int line, int column)
	{
		var at = text.IndexOf(LineMark, StringComparison.Ordinal);

		if (at < 0)
			return text;

		var placed = new StringBuilder(text.Length + 256);
		var from   = 0;
		var indent = new string(' ', Math.Max(column - 1, 0));

		for (; at >= 0; at = text.IndexOf(LineMark, from, StringComparison.Ordinal))
		{
			if (at > 0 && text[at - 1] != '\n')
			{
				placed.Append(text, from, at + LineMark.Length - from);
				from = at + LineMark.Length;

				continue;
			}

			var end   = at + LineMark.Length;
			var count = 0;

			while (end < text.Length && text[end] is >= '0' and <= '9')
				count = count * 10 + (text[end++] - '0');

			placed.Append(text, from, at - from)
				.Append("#line ")
				.Append((line + count).ToString(System.Globalization.CultureInfo.InvariantCulture))
				.Append(" \"").Append(path).Append('"');

			from = end;

			// The line under it: its column mark, where it is on the literal's first line.
			var under = text.IndexOf('\n', end) + 1;

			if (under > 0 && under < text.Length && text[under] == ColumnMark[0])
			{
				placed.Append(text, from, under - from).Append(indent);
				from = under + 1;
			}
		}

		return placed.Append(text, from, text.Length - from).ToString();
	}

	/// <summary>
	/// <paramref name="stem"/> if none of <paramref name="taken"/> is that, and otherwise the stem and underscores until
	/// none is. Taken, so the next is not it either.
	/// </summary>
	static string Unreserved(string stem, HashSet<string> taken)
	{
		var name = stem;

		while (!taken.Add(name))
			name += "_";

		return name;
	}

	static void EmitFactory(
		Writer file, RecognitionGraph graph, RuleSymbol rule, Machine.Factory factory,
		ResultTypes results, ILineMap? lines, bool spanCaptures = false, bool bytes = false)
	{
		var captureType = spanCaptures ? $"global::System.ReadOnlySpan<{(bytes ? "byte" : "char")}>" : "string";
		var parameters = new List<string>();

		// What §8.2 supplies that a construction can want: what the rule matched, and where
		// it matched. Both are passed when the expression says so — a name found inside a
		// string literal costs an unused parameter, and reading it exactly would mean lexing
		// C# on this side. What it saves is not a parameter: the text is the whole of what
		// the rule matched, built as a string on every construction, and most expressions
		// want the captures inside rather than the run around them.
		if (WantsText(graph, factory))
			parameters.Add(captureType + " parserText");

		if (TakesSpan(graph, factory))
			parameters.Add("SourceSpan parserSpan");

		// The whole input, for a construction that wants to keep where it matched and cut
		// the string later rather than be handed one now — §8.2. Nothing else here hands
		// over anything the parse did not itself produce, and that is the point of it: a
		// value built from this outlives the parse holding the input alive, which is a
		// bargain only the author of the grammar can strike.
		if (Asks(graph, factory, "parserInput"))
			parameters.Add("string parserInput");

		// The grammar's own state (§7.7), typed by the contract *this rule's* grammar
		// declared rather than by the effective type. The object is the caller's and every
		// hook sees the same one; what differs is the type it is seen through, which belongs
		// to whoever wrote the code. A rule included from another grammar goes on meaning
		// what it meant, and the call upcasts on its own (docs/internal/next.md, "Decided: `context`
		// is a contract").
		if (graph.ContextOf(rule) is { } contract && Asks(graph, factory, "context"))
			parameters.Add($"{contract} context");

		// The marks standing over this construction, outermost first (§7.8). A span rather
		// than an array because it is a view of a buffer the walk reuses: it is right for
		// the length of the call and no longer, which is what a factory needs and all it
		// may keep.
		if (graph.State is not null && Asks(graph, factory, "parserState"))
			parameters.Add($"global::System.ReadOnlySpan<{graph.State}> parserState");

		// And where each of them was placed, in the same order: what tells one mark from
		// another of the same value, which a jump needs to say which loop it leaves.
		if (graph.State is not null && Asks(graph, factory, "parserMarks"))
			parameters.Add("global::System.ReadOnlySpan<int> parserMarks");

		// A fold step is handed the value built so far under the name it captured the
		// rule itself by (§4.3). It is not a capture any more — the rewrite took the call
		// away — so it is written in here rather than found among the members.
		if (factory.Accumulator is { Length: > 0 } accumulator)
			parameters.Add($"{results.TypeOf(rule)} {ResultTypes.ParameterOf(accumulator)}");

		foreach (var member in factory.Members)
			if (member.Name != "parserText" && member.Name != factory.Accumulator)
			{
				var type = spanCaptures && member.Rule is null ? captureType : results.ValueOf(member);

				parameters.Add(

					// A fold step's members already say what the step is handed (BuildFactories).
					(member.IsSequence ? type + "[]" :
						member.IsOptional && !(spanCaptures && member.Rule is null) ? results.Optional(type) : type) +

					" " + ResultTypes.ParameterOf(member));
			}

		// What the factory's own text is called in: a member of the rule, which an author names as he likes, and
		// the names the generator supplies. A local the factory declares is given a name none of them has.
		var taken = new HashSet<string>(factory.Members.Select(ResultTypes.ParameterOf), StringComparer.Ordinal)
		{
			"parserText", "parserSpan", "parserInput", "context", "parserState", "parserMarks",
		};

		// A text member that is a span where captures are spans.
		bool SpanText(ResultMember member)
		{
			return spanCaptures && !bytes && member.Rule is null && !member.IsSequence;
		}

		// What the generator assembles a value of, an operand it hands back or an element it collects, is made of a
		// text member as a string, where captures are spans: the rule's own type is the string, and nothing the
		// author wrote takes it. What the author wrote takes the span as it is. A host's constructor or initializer
		// takes what its parameter says: the span where it takes one, and else the string, as where captures are
		// strings, with the overload still the host's to pick (§6.3). Over bytes there is no string to make:
		// BufferedEmitter refuses the grammar.
		string Held(ResultMember member)
		{
			var name = ResultTypes.ParameterOf(member);

			return SpanText(member) ? name + ".ToString()" : name;
		}

		var head    = $"static {results.TypeOf(rule)} {factory.Method}({string.Join(", ", parameters)})";
		var summary = $"/// <summary>What <c>{rule.Name}</c> builds its value with";

		// What a construction from names makes: the type itself, where the rule's value may be absent (`: @T?`).
		string Made()
		{
			var type = results.TypeOf(rule);

			return graph.AbsentTypes.Contains(type) ? graph.Language.OptionalElementOf(type) ?? type : type;
		}

		// Whether a member's values may be absent where the array's elements may not be: one that is null is no element.
		bool Skips(ResultMember member, string element)
		{
			return graph.AbsentTypes.Contains(results.ValueOf(member)) && !graph.AbsentTypes.Contains(element);
		}

		// Whether a member holds an array of values that may be absent, which an array of the values gives in place, each
		// that is not null.
		bool SkipsIn(ResultMember member, string element)
		{
			var absent = graph.Language.OptionalOf(element);

			return member.Rule is { } called && graph.Types.ContainsKey(called) && !graph.AbsentTypes.Contains(element) &&
				graph.AbsentTypes.Contains(absent) && results.TypeOf(called) == graph.Language.SequenceOf(absent);
		}

		switch (((Node.Construct)factory.Of).How)
		{
			// The author's own C#, written under a `#line` pointing back at it (§7.6).
			case Construction.Expression when factory.Located && !graph.LocationsPerCall:

				// Offered the range it was read over, which is a statement and not an
				// expression. What the offer does with it is the named interface's business, not
				// this file's — see `LocationType` on the attribute. A construction that hands back
				// a value another rule made is not located (Machine.HandsBack), so a value is
				// offered once, by the rule that made it, as a per-call reading offers it.
				//
				// A block body rather than a helper, so that nothing at all is emitted for the
				// grammars — most of them — that ask for no locations.
				file.Line(summary + " (docs/syntax.md §7.3), and where it was written.</summary>");

				// The author's C# is the argument of a call, with no local of the generator's beside it: a name the
				// factory declared would hide what the C# means by it (a member of the host, a capture), and no
				// name is one the C# may not use. The type is written to the call, as it was to a local: the C# may
				// be a conditional whose arms are two different records, and only a target type tells the compiler
				// which of them the whole expression is (CS0173).
				file.Line(head + " =>");
				file.Line($"	{Named("Written")}<{results.TypeOf(rule)}>(");

				if (((Node.Construct)factory.Of).How is Construction.Expression { Text: var located, At: var locatedAt })
					Handed(file, lines, locatedAt, located + ", parserSpan.Start, parserSpan.Length);");

				break;

			// The text a rule matched, which the compiler made the value of a string: over bytes, the bytes.
			case Construction.Expression { At: < 0, Text: ByteValues.MatchedText } when bytes && results.TypeOf(rule) != graph.Types[rule]:

				file.Line(summary + ": the bytes it matched.</summary>");
				file.Line(head + " =>");
				file.Line("	parserText.ToArray();");

				break;

			// A join over bytes is the one the byte form does not build: the form is refused where its value is read, so this one
			// is not, and the pieces it would join are built where they stand.
			case Construction.Join when bytes:

				file.Line(summary + ": nothing, where no one reads it.</summary>");
				file.Line(head + " =>");
				file.Line("	default!;");

				break;

			// The author's own C#, written under a `#line` pointing back at it (§7.6).
			case Construction.Expression:

				file.Line(summary + " (docs/syntax.md §7.3).</summary>");
				file.Line(head + " =>");
				Handed(file, lines, (Node.Construct)factory.Of);

				break;

			// §4.1 case 3: the value is one of the operands, handed back as it stands.
			case Construction.Operand(var captures):
			{
				// By the names the rewrite gave them, in the order it gave them: of several, the one the route
				// that ran wrote is the one that is not null.
				var held = new List<string>();

				foreach (var name in captures)
					foreach (var member in factory.Members)
						if (member.Name == name)
							held.Add(Held(member));

				// A rewrite that named a capture the rule does not have is a defect of the generator's, and is
				// said here rather than written as a `default` that is nobody's value.
				if (held.Count == 0)
					throw new InvalidOperationException($"'{rule.Name}' hands back an operand that none of its captures holds.");

				// Of several, the one the route that ran wrote is not null: a failed branch gives its capture up. The
				// whole may be null where the operand itself is, as it may be with one capture; `!` only keeps the
				// compiler from asking about the capture the route did not write.
				var value = held.Count == 1 ? held[0] : "(" + string.Join(" ?? ", held) + ")!";

				file.Line(summary + ": what its operand was (§4.1 case 3).</summary>");
				file.Line(head + " =>");
				file.Line($"	{value};");

				break;
			}

			// §7.3's first way: the captures fill the declared type's constructor, in the
			// order the case carries.
			case Construction.Constructor(var order, var declared) constructor:
			{
				var arguments = new List<string?>(order.Count);
				var leftOut   = false;

				// The text of a piece is handed as the string a constructor takes it as, as where captures are strings, unless
				// the parameter takes the characters as a span.
				foreach (var name in order)
				{
					var argument = (string?)null;

					foreach (var member in factory.Members)
						if (member.Name == name)
							argument = constructor.Spans.Contains(name) ? ResultTypes.ParameterOf(member) : Held(member);

					arguments.Add(argument);

					// A parameter with a default is left to it, which only a named argument can do.
					leftOut |= argument is null && declared is not null && declared[arguments.Count - 1].IsOptional;
				}

				// What the alternative does not make is handed nothing (GrammarNormalizer.BuildByConstructor);
				// where that is all of them, the call is the one it always was.
				var written = new List<string>(arguments.Count);

				for (var i = 0; i < arguments.Count; i++)
				{
					// A params array the alternative does not fill is handed no element, and is the last.
					if (arguments[i] is null && declared is not null && declared[i].IsParams)
						continue;

					// Typed, where the host said the type: between two overloads a bare default is no
					// argument C# can place (CS0121).
					var value = arguments[i] ??
						(declared is not null && declared[i].Type.Length > 0 ? $"default({declared[i].Type})" : "default");

					if (!leftOut)
						written.Add(value);
					else if (arguments[i] is not null || !declared![i].IsOptional)
						written.Add($"{ResultTypes.ParameterOf(declared![i].Name)}: {value}");
				}

				file.Line(summary + " (§7.3).</summary>");
				file.Line(head + " =>");
				file.Line($"	new {Made()}({string.Join(", ", written)});");

				break;
			}

			// §7.3's second way: made, then written into. An object initializer rather than
			// assignments, because `init` and `required` can only be written in one.
			case Construction.Initializer(var bindings) initializer:
			{
				var written = new List<string>();

				foreach (var binding in bindings)
					foreach (var member in factory.Members)
						if (member.Name == binding.Capture)
							written.Add($"{binding.Property} = {(initializer.Spans.Contains(binding.Capture) ? ResultTypes.ParameterOf(member) : Held(member))}");

				file.Line(summary + " (§7.3).</summary>");
				file.Line(head + " =>");
				file.Line($"	new {Made()} {{ {string.Join(", ", written)} }};");

				break;
			}

			// §4.1's string: the pieces the route read, joined in order. Fixed pieces and strings, four at most, are one
			// `string.Concat`; anything else is copied into a buffer borrowed from the pool, measured first, and made one
			// string. Either way the match makes one string, built from what the captures already hold.
			case Construction.Join(var joinedParts):
			{
				var pieces = new List<(string? Text, ResultMember? Member, List<(string? Text, ResultMember? Member)>? Turn)>();

				foreach (var part in joinedParts)
				{
					if (part.Text is { } text)
					{
						if (pieces.Count > 0 && pieces[^1] is { Text: { } before })
							pieces[^1] = (before + text, null, null);
						else
							pieces.Add((text, null, null));

						continue;
					}

					// A repetition joined turn by turn: every capture of it holds one value per turn.
					if (part.Turn is { } parts)
					{
						pieces.Add((null, null, [.. parts.Select(one => one.Text is { } fixedText ? (fixedText, null) : ((string?)null, (ResultMember?)Member(one.Capture!)))]));

						continue;
					}

					pieces.Add((null, Member(part.Capture!), null));
				}

				ResultMember Member(string name)
				{
					return factory.Members.FirstOrDefault(one => one.Name == name) ??
						throw new InvalidOperationException($"'{rule.Name}' joins a capture it does not have, '{name}'.");
				}

				file.Line(summary + ": the pieces it read, joined (§4.1).</summary>");

				// What a piece is: a string, or, in the buffer, a character, text of the input, or the strings of turns.
				bool Character(ResultMember member)
				{
					return member.Rule is { } called && graph.Types.TryGetValue(called, out var held) &&
						graph.Language.Classify(held, out _) == KnownType.Char;
				}

				// A joined string read as a part: its text and the trivia after its last piece.
				bool Paired(string? type)
				{
					return type == graph.Language.PairOf(graph.Language.Spelling(KnownType.Text), graph.Language.Spelling(KnownType.Text));
				}

				bool PairedMember(ResultMember member)
				{
					return member.Rule is { } called && graph.Types.TryGetValue(called, out var held) && Paired(held);
				}

				// Whether a part of the join is written as a piece rather than as trivia or as a part held as it stands.
				bool Pieced(JoinPart part)
				{
					if (part.Text is not null)
						return true;

					if (part.Turn is { } turn)
						return turn.Any(each => each.Text is not null || !each.Seam && !PairedMember(Member(each.Capture!)));

					if (graph.OverKinds && part.AfterPair)
						return false;

					return !part.Seam && !PairedMember(Member(part.Capture!));
				}

				bool Concatenated((string? Text, ResultMember? Member, List<(string? Text, ResultMember? Member)>? Turn) piece)
				{
					return piece.Turn is null && (piece.Member is not { } member || !member.IsSequence && !Character(member) && !SpanText(member));
				}

				// Trivia gives its text between two pieces that gave any, and nothing before the first of them or after the
				// last, which only the match can tell: what it read is held back until a piece follows it. A joined string read
				// as a part is a pair (GrammarNormalizer.JoinedPair): its text, and the trivia it read after its last piece,
				// which is held back as this string's own; a rule that is a pair hands back what it held back after its last.
				var paired = graph.Types.TryGetValue(rule, out var ruleType) && Paired(ruleType);

				if (paired || joinedParts.Any(part => part.Seam || part.Leads || part.Capture is { } held && PairedMember(Member(held)) ||
					part.Turn is { } turn && turn.Any(one => one.Seam || one.Capture is { } inTurn && PairedMember(Member(inTurn)))))
				{
					using (file.Block(head))
					{
						var buffer  = Unreserved("buffer", taken);
						var at      = Unreserved("at", taken);
						var made    = Unreserved("made", taken);
						var larger  = Unreserved("larger", taken);
						var append  = Unreserved("Append", taken);
						var gap     = Unreserved("gap", taken);
						var any     = Unreserved("any", taken);
						var one     = Unreserved("one", taken);
						var after   = Unreserved("after", taken);
						var index   = Unreserved("turn", taken);
						var piece   = Unreserved("Piece", taken);
						var between = Unreserved("Between", taken);
						var whole   = Unreserved("Part", taken);
						var held    = Unreserved("pieces", taken);

						// A joined string read as a part is handed in as it stands. Where this one is a part too, it holds the parts
						// it read as they are and its own pieces beside them, and its text is written where it is read: a string
						// nested in its own rule then copies its text once, not once a level (JoinedPairSupport). Anything else is
						// copied into a buffer borrowed from the pool, as the join of pieces alone is, and made one string.
						var parts = joinedParts.Any(one => one.Capture is { } named && PairedMember(Member(named)) ||
							one.Turn is { } turn && turn.Any(each => each.Capture is { } inTurn && PairedMember(Member(inTurn))));
						var rope  = paired && parts;

						if (rope)
						{
							file.Line($"var {held} = new JoinedPieces_DotGram();");
						}
						else
						{
							file.Line($"var {buffer} = global::System.Buffers.ArrayPool<char>.Shared.Rent(64);");
							file.Line($"var {at} = 0;");
						}

						file.Line($"var {gap} = (string?)null;");
						file.Line($"var {any} = false;");
						file.Line();

						foreach (var part in joinedParts)
						{
							if (part.Text is { } text)
							{
								file.Line($"{piece}({Quoted(text)});");

								continue;
							}

							if (part.Turn is { } turn)
							{
								var first = ResultTypes.ParameterOf(Member(turn.First(static one => one.Capture is not null).Capture!));

								file.Line($"if ({first} != null)");

								using (file.Block($"for (var {index} = 0; {index} < {first}.Length; {index}++)"))
									foreach (var each in turn)
									{
										if (each.Text is { } fixedText)
										{
											file.Line($"{piece}({Quoted(fixedText)});");

											continue;
										}

										var captured = Member(each.Capture!);
										var element  = $"{ResultTypes.ParameterOf(captured)}[{index}]";

										file.Line(each.Seam ? $"{between}({element});"
											: PairedMember(captured) ? $"{whole}({element});"
											: Character(captured) ? $"{piece}({element}.ToString());"
											: $"{piece}({element});");
									}

								continue;
							}

							// Over tokens a seam right after a joined part gives nothing: the part handed on what stands after its last piece.
							if (graph.OverKinds && part.AfterPair)
								continue;

							// Over tokens a seam after a piece that can read nothing gives what that piece's capture says.
							var member = Member(graph.OverKinds && part.Trail is { } trail ? trail : part.Capture!);
							var value  = ResultTypes.ParameterOf(member);
							var call   = part.Seam ? between : piece;

							if (member.IsSequence && Character(member))
								file.Line($"if ({value} != null) {call}(new string({value}));");
							else if (member.IsSequence && PairedMember(member))
								file.Line($"if ({value} != null) foreach (var {one} in {value}) {whole}({one});");
							else if (member.IsSequence && part.Leads)
								file.Line($"if ({value} != null) for (var {index} = 0; {index} < {value}.Length; {index}++) if ({index} == 0) {between}({value}[{index}]); else {call}({value}[{index}]);");
							else if (member.IsSequence)
								file.Line($"if ({value} != null) foreach (var {one} in {value}) {call}({one});");
							else if (PairedMember(member))
								file.Line(member.IsOptional ? $"if ({value} != null) {whole}({value}.Value);" : $"{whole}({value});");
							else if (Character(member))
								file.Line(member.IsOptional ? $"if ({value} != null) {call}({value}.Value.ToString());" : $"{call}({value}.ToString());");
							else
								file.Line($"{call}({Held(member)});");
						}

						file.Line();

						if (rope)
						{
							file.Line($"return new {JoinedPairType}({held}.Closed(), {gap} ?? \"\");");
						}
						else
						{
							file.Line($"var {made} = new string({buffer}, 0, {at});");
							file.Line();
							file.Line($"global::System.Buffers.ArrayPool<char>.Shared.Return({buffer});");
							file.Line();
							file.Line(paired ? $"return ({made}, {gap} ?? \"\");" : $"return {made};");
						}

						file.Line();

						// A piece with no text gives nothing, and what it read after its last piece is trivia all the same. Where
						// every piece is a part held as it stands, nothing calls it.
						if (!rope || joinedParts.Any(Pieced))
						{
							using (file.Block($"void {piece}(string? {one}, string? {after} = null)"))
							{
								using (file.Block($"if (string.IsNullOrEmpty({one}))"))
								{
									file.Line($"{between}({after});");
									file.Line("return;");
								}

								file.Line();
								file.Line($"if ({any})");
								file.Then($"{append}({gap});");
								file.Line();
								file.Line($"{append}({one});");
								file.Line($"{gap} = {after};");
								file.Line($"{any} = true;");
							}

							file.Line();
						}

						// A part with no text gives nothing either, and is held as it stands where this string is a part too.
						if (parts)
						{
							using (file.Block($"void {whole}({JoinedPairType} {one})"))
							{
								if (!rope)
								{
									file.Line($"{piece}({one}.Item1, {one}.Item2);");
								}
								else
								{
									using (file.Block($"if ({one}.Length == 0)"))
									{
										file.Line($"{between}({one}.Item2);");
										file.Line("return;");
									}

									file.Line();
									file.Line($"if ({any})");
									file.Then($"{append}({gap});");
									file.Line();
									file.Line($"{held}.Add({one}.Held);");
									file.Line($"{gap} = {one}.Item2;");
									file.Line($"{any} = true;");
								}
							}

							file.Line();
						}

						// Over kinds every seam between two pieces stands where the next token begins and is the whole of the input
						// the lexer skipped there: one of them is the text between the pieces.
						using (file.Block($"void {between}(string? {one})"))
						{
							file.Line(graph.OverKinds ? $"if ({any} && !string.IsNullOrEmpty({one}))" : $"if ({any})");
							file.Then(graph.OverKinds ? $"{gap} = {one};" : $"{gap} += {one};");
						}

						file.Line();

						if (rope)
						{
							using (file.Block($"void {append}(string? {one})"))
								file.Line($"{held}.Add({one});");

							break;
						}

						using (file.Block($"void {append}(string? {one})"))
						{
							file.Line($"if ({one} == null || {one}.Length == 0)");
							file.Then("return;");
							file.Line();

							using (file.Block($"if ({at} + {one}.Length > {buffer}.Length)"))
							{
								file.Line($"var {larger} = global::System.Buffers.ArrayPool<char>.Shared.Rent(global::System.Math.Max({buffer}.Length * 2, {at} + {one}.Length));");
								file.Line();
								file.Line($"global::System.Array.Copy({buffer}, {larger}, {at});");
								file.Line($"global::System.Buffers.ArrayPool<char>.Shared.Return({buffer});");
								file.Line($"{buffer} = {larger};");
							}

							file.Line();
							file.Line($"{one}.CopyTo(0, {buffer}, {at}, {one}.Length);");
							file.Line($"{at} += {one}.Length;");
						}
					}

					break;
				}

				if (pieces.Count <= 4 && pieces.All(Concatenated))
				{
					var operands = pieces.Select(piece => piece.Text is { } text ? Quoted(text) : Held(piece.Member!)).ToList();

					file.Line(head + " =>");
					file.Line(operands.Count switch
					{
						0 => "	\"\";",
						1 => $"	{operands[0]} ?? \"\";",
						_ => $"	string.Concat({string.Join(", ", operands)});",
					});

					break;
				}

				using (file.Block(head))
				{
					var length = Unreserved("length", taken);
					var buffer = Unreserved("buffer", taken);
					var at     = Unreserved("at", taken);
					var one    = Unreserved("one", taken);
					var made   = Unreserved("made", taken);
					var index  = Unreserved("turn", taken);
					var fixedLength = pieces.Sum(static piece => piece.Text?.Length ?? 0);

					file.Line($"var {length} = {fixedLength.ToString(System.Globalization.CultureInfo.InvariantCulture)};");

					foreach (var (_, member, turn) in pieces)
					{
						if (turn is not null)
						{
							var first = ResultTypes.ParameterOf(turn.First(static one => one.Member is not null).Member!);
							var each  = turn.Sum(static one => one.Text?.Length ?? 0);

							file.Line($"if ({first} != null)");

							using (file.Block($"for (var {index} = 0; {index} < {first}.Length; {index}++)"))
							{
								if (each > 0)
									file.Line($"{length} += {each.ToString(System.Globalization.CultureInfo.InvariantCulture)};");

								foreach (var (_, held) in turn)
									if (held is not null)
										file.Line(Character(held) ? $"{length}++;" : $"{length} += {ResultTypes.ParameterOf(held)}[{index}]?.Length ?? 0;");
							}

							continue;
						}

						if (member is null)
							continue;

						var value = ResultTypes.ParameterOf(member);

						if (member.IsSequence)
						{
							file.Line($"if ({value} != null)");
							file.Then(Character(member)
								? $"{length} += {value}.Length;"
								: $"foreach (var {one} in {value}) {length} += {one}?.Length ?? 0;");
						}
						else if (Character(member))
						{
							file.Line(member.IsOptional ? $"if ({value} != null) {length}++;" : $"{length}++;");
						}
						else
						{
							file.Line(SpanText(member) ? $"{length} += {value}.Length;" : $"{length} += {value}?.Length ?? 0;");
						}
					}

					file.Line();
					file.Line($"var {buffer} = global::System.Buffers.ArrayPool<char>.Shared.Rent({length});");
					file.Line($"var {at} = 0;");
					file.Line();

					foreach (var (text, member, turn) in pieces)
					{
						if (turn is not null)
						{
							var first = ResultTypes.ParameterOf(turn.First(static one => one.Member is not null).Member!);

							file.Line($"if ({first} != null)");

							using (file.Block($"for (var {index} = 0; {index} < {first}.Length; {index}++)"))
								foreach (var (fixedText, held) in turn)
								{
									if (fixedText is { Length: 1 })
									{
										file.Line($"{buffer}[{at}++] = {Char(fixedText[0])};");
									}
									else if (fixedText is not null)
									{
										file.Line($"{Quoted(fixedText)}.CopyTo(0, {buffer}, {at}, {fixedText.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)});");
										file.Line($"{at} += {fixedText.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)};");
									}
									else if (Character(held!))
									{
										file.Line($"{buffer}[{at}++] = {ResultTypes.ParameterOf(held!)}[{index}];");
									}
									else
									{
										var element = $"{ResultTypes.ParameterOf(held!)}[{index}]";

										using (file.Block($"if ({element} != null)"))
										{
											file.Line($"{element}.CopyTo(0, {buffer}, {at}, {element}.Length);");
											file.Line($"{at} += {element}.Length;");
										}
									}
								}

							continue;
						}

						if (text is { Length: 1 })
						{
							file.Line($"{buffer}[{at}++] = {Char(text[0])};");

							continue;
						}

						if (text is not null)
						{
							file.Line($"{Quoted(text)}.CopyTo(0, {buffer}, {at}, {text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)});");
							file.Line($"{at} += {text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)};");

							continue;
						}

						var value = ResultTypes.ParameterOf(member!);

						if (member!.IsSequence && Character(member))
						{
							using (file.Block($"if ({value} != null)"))
							{
								file.Line($"{value}.CopyTo({buffer}, {at});");
								file.Line($"{at} += {value}.Length;");
							}
						}
						else if (member.IsSequence)
						{
							using (file.Block($"if ({value} != null)"))
							using (file.Block($"foreach (var {one} in {value})"))
							{
								file.Line($"if ({one} == null)");
								file.Then("continue;");
								file.Line();
								file.Line($"{one}.CopyTo(0, {buffer}, {at}, {one}.Length);");
								file.Line($"{at} += {one}.Length;");
							}
						}
						else if (Character(member))
						{
							file.Line(member.IsOptional ? $"if ({value} != null) {buffer}[{at}++] = {value}.Value;" : $"{buffer}[{at}++] = {value};");
						}
						else if (SpanText(member))
						{
							file.Line($"{value}.CopyTo(new global::System.Span<char>({buffer}, {at}, {value}.Length));");
							file.Line($"{at} += {value}.Length;");
						}
						else
						{
							using (file.Block($"if ({value} != null)"))
							{
								file.Line($"{value}.CopyTo(0, {buffer}, {at}, {value}.Length);");
								file.Line($"{at} += {value}.Length;");
							}
						}
					}

					file.Line();
					file.Line($"var {made} = new string({buffer}, 0, {length});");
					file.Line();
					file.Line($"global::System.Buffers.ArrayPool<char>.Shared.Return({buffer});");
					file.Line();
					file.Line($"return {made};");
				}

				break;
			}

			// §4.1 case 2: the grammar wrote no expression, so there is none to write out.
			// A body rather than an expression, because a repetition contributes an unknown
			// number of elements and an optional operand contributes none.
			case Construction.Sequence(var collected):
			{
				var element = results.TypeOf(rule).Substring(0, results.TypeOf(rule).Length - "[]".Length);

				// What the rule collects: its operands. A capture of the author's that is not one is a member of the
				// rule, handed to this method, and is no part of the value (§4.1).
				var gathered = factory.Members.Where(member => collected is null || collected.Contains(member.Name)).ToList();

				file.Line($"/// <summary>Everything <c>{rule.Name}</c> is made of, in order (§4.1 case 2).</summary>");

				// A call of a rule of this rule's own type gives its elements in place (§4.1).
				bool Spread(ResultMember member)
				{
					return member.Rule is { } called && graph.Types.ContainsKey(called) && results.TypeOf(called) == results.TypeOf(rule);
				}

				// One repetition and nothing else means the array handed in already is the
				// result, fresh from the materializer and shared with nobody: hand it back
				// rather than counting it into a copy of itself.
				if (gathered.Count == 1 && gathered[0].IsSequence && !Spread(gathered[0]) &&
					results.ValueOf(gathered[0]) == element)
				{
					var only = ResultTypes.ParameterOf(gathered[0]);

					file.Line(head + " =>");
					file.Line($"	{only} ?? {FilledArray(element, "0")};");

					break;
				}

				// An alternative that reads no element — a separator written beside the
				// elements — contributes none, and needs no counting to say so.
				if (gathered.Count == 0)
				{
					file.Line(head + " =>");
					file.Line($"	{FilledArray(element, "0")};");

					break;
				}

				using (file.Block(head))
				{
					var count = Unreserved("count", taken);
					var items = Unreserved("items", taken);
					var at    = Unreserved("at", taken);
					var one   = Unreserved("one", taken);
					var each  = Unreserved("each", taken);

					file.Line($"var {count} = 0;");

					foreach (var member in gathered)
					{
						var value = Held(member);

						if (member.IsSequence && Spread(member))
						{
							file.Line($"if ({value} != null)");
							file.Then($"foreach (var {one} in {value}) {count} += {one}?.Length ?? 0;");
						}
						else if (member.IsSequence && SkipsIn(member, element))
						{
							using (file.Block($"if ({value} != null)"))
							using (file.Block($"foreach (var {one} in {value})"))
							{
								file.Line($"if ({one} != null)");
								file.Then($"foreach (var {each} in {one}) {count} += {each} != null ? 1 : 0;");
							}
						}
						else if (member.IsSequence && Skips(member, element) || SkipsIn(member, element))
						{
							file.Line($"if ({value} != null)");
							file.Then($"foreach (var {one} in {value}) {count} += {one} != null ? 1 : 0;");
						}
						else if (member.IsSequence || Spread(member))
							file.Line($"if ({value} != null) {count} += {value}.Length;");
						else if (member.IsOptional || Skips(member, element))
							file.Line($"if ({value} != null) {count}++;");
						else
							file.Line($"{count}++;");
					}

					file.Line();
					file.Line($"var {items} = {FilledArray(element, count)};");
					file.Line(at == "at" ? "var at    = 0;" : $"var {at} = 0;");
					file.Line();

					foreach (var member in gathered)
					{
						var value = Held(member);

						// The arrays of the turns of a repetition of a call of this rule's type, each in place.
						if (member.IsSequence && Spread(member))
						{
							using (file.Block($"if ({value} != null)"))
							using (file.Block($"foreach (var {one} in {value})"))
							{
								file.Line($"if ({one} == null)");
								file.Then("continue;");
								file.Line();
								file.Line($"global::System.Array.Copy({one}, 0, {items}, {at}, {one}.Length);");
								file.Line($"{at} += {one}.Length;");
							}
						}

						// The arrays of the turns of a repetition of a call of an array of values that may be absent, each value
						// that is not null in place.
						else if (member.IsSequence && SkipsIn(member, element))
						{
							using (file.Block($"if ({value} != null)"))
							using (file.Block($"foreach (var {one} in {value})"))
							{
								file.Line($"if ({one} == null)");
								file.Then("continue;");
								file.Line();

								using (file.Block($"foreach (var {each} in {one})"))
								{
									file.Line($"if ({each} != null)");
									file.Then($"{items}[{at}++] = ({element}){each};");
								}
							}
						}

						// The values of a repetition of a call that may be absent, or of a call of an array of such values, each
						// where it is not null.
						else if (member.IsSequence && Skips(member, element) || SkipsIn(member, element))
						{
							using (file.Block($"if ({value} != null)"))
							using (file.Block($"foreach (var {one} in {value})"))
							{
								file.Line($"if ({one} != null)");
								file.Then($"{items}[{at}++] = ({element}){one};");
							}
						}

						// A sequence capture already has its exact array, and so has a call of this rule's type. Copy it
						// into this rule's exact result rather than introducing a typed accumulator.
						else if (member.IsSequence || Spread(member))
						{
							using (file.Block($"if ({value} != null)"))
							{
								file.Line($"global::System.Array.Copy({value}, 0, {items}, {at}, {value}.Length);");
								file.Line($"{at} += {value}.Length;");
							}
						}
						else if (member.IsOptional || Skips(member, element))
						{
							file.Line($"if ({value} != null)");
							file.Then($"{items}[{at}++] = ({element}){value};");
						}
						else
						{
							file.Line($"{items}[{at}++] = {value};");
						}
					}

					file.Line();
					file.Line($"return {items};");
				}

				break;
			}
		}
	}

	/// <summary>Whether a construction names one of the parameters §8.2 supplies.</summary>
	/// <summary>
	/// Whether a construction wants the text the rule matched — which it can say in two
	/// ways.
	/// </summary>
	/// <remarks>
	/// An expression says it by naming it, and that is the way there is a test for. The
	/// other, kept because <see cref="EmitFactory"/> has always left room for it, is a
	/// member of that name — how the forms of §7.3 that are not expressions would ask, if
	/// §7.3 matched a constructor against the supplied names as well as the captures. It
	/// does not today, so this arm is insurance rather than a feature.
	/// </remarks>
	internal static bool WantsText(Machine.Factory factory)
	{
		return WantsText(null, factory);
	}

	/// <inheritdoc cref="WantsText(Machine.Factory)"/>
	internal static bool WantsText(RecognitionGraph? graph, Machine.Factory factory)
	{
		// Asked at every site that writes the factory, and the question hashes the construction's
		// whole text to find its free names: answered once per factory and kept beside it. The
		// answer depends on the graph as well, so it is kept for the graph it was given; a factory
		// is built for one graph and asked with that one, and any other is answered afresh.
		var kept = Wanted.GetValue(factory, static _ => new WantsTextAnswer());

		if (graph is null)
			return kept.Spelled ??= WantsTextNow(null, factory);

		if (kept.Graph is null)
		{
			kept.OfGraph = WantsTextNow(graph, factory);
			kept.Graph   = graph;
		}
		else if (!ReferenceEquals(kept.Graph, graph))
		{
			return WantsTextNow(graph, factory);
		}

		return kept.OfGraph;
	}

	/// <summary>What <see cref="WantsText(RecognitionGraph?, Machine.Factory)"/> answered for one factory.</summary>
	sealed class WantsTextAnswer
	{
		public RecognitionGraph? Graph;
		public bool              OfGraph;
		public bool?             Spelled;
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Machine.Factory, WantsTextAnswer> Wanted = new();

	static bool WantsTextNow(RecognitionGraph? graph, Machine.Factory factory)
	{
		if (factory.Of is Node.Construct { How: Construction.Expression { Text: var text } } &&
			Uses(graph, text, "parserText"))
			return true;

		foreach (var member in factory.Members)
			if (member.Name == "parserText")
				return true;

		return false;
	}

	/// <summary>
	/// Whether a grammar names the one type §4.1 case 4 offers besides <c>string</c>.
	/// </summary>
	/// <remarks>
	/// Three ways to name it: a rule declaring it, a construction asking for the supplied
	/// <c>parserSpan</c>, and a <c>recover</c> factory, whose C# is written by the consumer
	/// and not read here. The last is taken on trust, which emits an unused type into a
	/// grammar that recovers and never asks — the direction that compiles.
	/// </remarks>
	static bool UsesSourceSpan(RecognitionGraph graph)
	{
		// A rule told where it was written is handed one whether or not any C# names it.
		if (graph.Located.Count > 0)
			return true;

		foreach (var type in graph.Types.Values)
			if (type == "SourceSpan")
				return true;

		foreach (var rule in graph.Rules)
			if (graph.Bodies.TryGetValue(rule, out var body))
				foreach (var node in NodeWalk.Descendants(body))
					if (node is Node.Construct { How: Construction.Expression { Text: var text } } &&
						text.Contains("parserSpan") ||
						node is Node.Guard { Text: var condition } && condition.Contains("parserSpan"))
					{
						return true;
					}

		return graph.Recoveries.Count > 0;
	}

	/// <summary>
	/// The span as the generated part declares it: <c>public</c> where a public signature the
	/// generator writes names it, <c>internal</c> where none does — a span the grammar's own C#
	/// is handed, or a rule's value the host reads, is the host's business and not its callers'
	/// — and with nothing said of its own where the host declares a part of it, whose
	/// accessibility is then the author's (GramCompilerOptions.SpanDeclared).
	/// </summary>
	/// <remarks>
	/// <c>partial</c> always, so that a host can raise it with <c>public partial struct
	/// SourceSpan { }</c>. The <c>readonly</c> of the generated part makes the struct readonly
	/// whatever the author's part says.
	/// </remarks>
	static string SourceSpanOf(bool declared, bool shown)
	{
		var access = declared ? "" : shown ? "public " : "internal ";

		return SourceSpanStruct.Replace("{{access}}", access);
	}

	/// <summary>
	/// The file a host with several readings has of its own: the types its readings read from the
	/// host — the span, the match, the limits and the input a recognizer reads — each written where at least
	/// one reading needs it (<see cref="GramCompilation.SharedNeeds"/>), in the host's namespace
	/// and chain of classes.
	/// </summary>
	/// <remarks>
	/// Written apart from every reading's file because what one reading needs is known only once
	/// it is compiled, and the readings are compiled apart; the generator, which sees all of them,
	/// joins what they say. So what the host declares does not depend on how many readings it has:
	/// a second reading adds a type to the host only where it needs one the first did not.
	/// </remarks>
	/// <param name="spanDeclared">Whether the host declares a part of the span itself (GramCompilerOptions.SpanDeclared).</param>
	/// <param name="inputDeclared">And of the view of the input a recognizer takes (GramCompilerOptions.InputDeclared).</param>
	/// <param name="maxRetained">The default of the limits the readings that share them read (<see cref="SharedNeeds.Limits"/>).</param>
	/// <param name="stacks">The same, of the extra stacks.</param>
	/// <param name="depth">The same, of the depth, where the readings count it; null where they do not.</param>
	internal static string SharedTypes(
		string? @namespace, string className, SharedNeeds needs, bool spanDeclared, bool inputDeclared, int maxRetained, int stacks, int? depth)
	{
		var file  = new Writer(0);
		var scope = new Stack<IDisposable>();

		file.Line("// <auto-generated/>");
		file.Line("#nullable enable");

		// A dialect's types hide the base's of the same names, on purpose, as in its readings' files.
		if ((needs & SharedNeeds.Hides) != 0)
			file.Line("#pragma warning disable CS0108 // a dialect hides what it inherits, on purpose");

		file.Line();

		if (@namespace is not null)
			scope.Push(file.Block($"namespace {@namespace}"));

		foreach (var part in className.Split('.'))
			scope.Push(file.Block($"partial class {part}"));

		if ((needs & SharedNeeds.Span) != 0)
		{
			file.Write(SourceSpanOf(spanDeclared, (needs & SharedNeeds.SpanShown) != 0));
			file.Line();
		}

		if ((needs & SharedNeeds.Match) != 0)
		{
			file.Write(OutcomeEnum);
			file.Line();
			file.Write((needs & SharedNeeds.Said) != 0
				? MatchStructSaid(MatchStructOf((needs & SharedNeeds.ReadingEnd) != 0))
				: MatchStructOf((needs & SharedNeeds.ReadingEnd) != 0));
			file.Line();
		}

		if ((needs & SharedNeeds.Limits) != 0)
		{
			file.Write(LimitsSupport(maxRetained, stacks, (needs & SharedNeeds.BufferedLimits) != 0, depth));
			file.Line();
		}

		if ((needs & SharedNeeds.Input) != 0)
			file.Write(ParserInputSource);

		if ((needs & SharedNeeds.InputView) != 0)
			file.Write(ParserInputOf(inputDeclared));

		while (scope.Count > 0)
			scope.Pop().Dispose();

		return file.ToString();
	}

	/// <summary>
	/// Whether a public signature the generator writes names the span: the value of a
	/// publication declared public, and a property of a rule's generated type that is public
	/// (<paramref name="publicTypes"/>).
	/// </summary>
	static bool ShowsSourceSpan(RecognitionGraph graph, ResultTypes results, HashSet<RuleSymbol> publicTypes)
	{
		foreach (var publication in graph.Publications)
			if (PublishedAccess(publication) == "public" &&
				(NamesSpan(results.ValueOf(publication.Rule)) || publication.ResultType is { } contract && NamesSpan(contract.Name)))
				return true;

		foreach (var rule in publicTypes)
			foreach (var member in graph.Results[rule])
				if (NamesSpan(results.ValueOf(member)))
					return true;

		return false;
	}

	/// <summary>Whether a type as the grammar writes it is the span, or holds it (<c>SourceSpan[]</c>, <c>List&lt;SourceSpan&gt;</c>).</summary>
	static bool NamesSpan(string type)
	{
		return System.Text.RegularExpressions.Regex.IsMatch(type, @"(?<![\w.])@?SourceSpan\b");
	}

	internal static bool Asks(Machine.Factory factory, string name)
	{
		return factory.Of is Node.Construct { How: Construction.Expression { Text: var text } } &&
		Uses(null, text, name);
	}

	/// <summary>Whether an embedded expression asks the parser for that name.</summary>
	/// <remarks>
	/// <para>
	/// From the syntax where a graph has it — a name is what the C# parser calls a name,
	/// which is neither text inside a literal nor the member half of a member access.
	/// </para>
	/// <para>
	/// The spelling is the fallback, and only that: it is what this did always, and it was
	/// wrong in both directions. `@(Log("parserInput"))` claimed the whole input and so
	/// refused the grammar its flat rendering; `@(other.context)` claimed the context,
	/// because a dot is not an identifier character. A graph built without a scanner, or an
	/// expression that would not parse, still gets the old answer — which is over-immediate
	/// rather than absent, and so adds a parameter rather than dropping one.
	/// </para>
	/// </remarks>
	internal static bool Uses(RecognitionGraph? graph, string text, string name)
	{
		return graph is not null && graph.FreeNames.TryGetValue(text, out var free)
			? free.Contains(name)
			: name.StartsWith("parser", StringComparison.Ordinal) ? text.Contains(name) : Names(text, name);
	}

	/// <summary>
	/// Whether a value of this type can be null: a string, any array, or a class the host said is
	/// one. Not knowing is answered as a struct.
	/// </summary>
	internal static bool IsReferenceType(RecognitionGraph graph, string type)
	{
		return graph.Language.CanBeNull(type, graph.ReferenceTypes);
	}

	/// <summary>
	/// The type of the value table a value of this type is kept in (<see cref="Machine.StoredType"/>): a class, in that of
	/// the same class that may be absent where a sequence gathers the two (<see cref="RecognitionGraph.AbsentKeptWithClass"/>).
	/// </summary>
	internal static string StoredType(RecognitionGraph graph, string type)
	{
		var absent = graph.Language.OptionalOf(type);

		return absent != type && graph.AbsentKeptWithClass.Contains(absent) ? absent : type;
	}

	/// <summary>The same, for a factory whose graph is in hand.</summary>
	/// <summary>
	/// Whether a construction is handed the range it was read from — because its C# asked
	/// for it by name, or because what it builds is told where it was written.
	/// </summary>
	internal static bool WantsSpan(RecognitionGraph graph, Machine.Factory factory)
	{
		return factory.Located || Asks(graph, factory, "parserSpan");
	}

	/// <summary>
	/// Whether a construction's own parameters include the range it was read from.
	/// </summary>
	/// <remarks>
	/// As <see cref="WantsSpan"/>, but where locations are decided per call a located value is
	/// offered its range by the call around the construction (Machine.Offered), which stays the
	/// construction an unlocated grammar would have. The reading still keeps the range — that is
	/// what <see cref="WantsSpan"/> answers.
	/// </remarks>
	internal static bool TakesSpan(RecognitionGraph graph, Machine.Factory factory)
	{
		return factory.Located && !graph.LocationsPerCall || Asks(graph, factory, "parserSpan");
	}

	internal static bool Asks(RecognitionGraph graph, Machine.Factory factory, string name)
	{
		return factory.Of is Node.Construct { How: Construction.Expression { Text: var text } } &&
		Uses(graph, text, name);
	}

	/// <summary>Whether this C# names that identifier, rather than merely containing it.</summary>
	/// <remarks>
	/// The supplied names of §8.2 all begin with `parser`, and a substring test is enough
	/// for them — that prefix is what it is for. A name the author chose has no such
	/// protection: `context` is inside `contexts` and `myContext`, and taking either for
	/// the name itself would put a parameter on a publication that does not need one.
	/// </remarks>
	internal static bool Names(string text, string name)
	{
		for (var at = text.IndexOf(name, StringComparison.Ordinal); at >= 0;
			at = text.IndexOf(name, at + 1, StringComparison.Ordinal))
		{
			var before = at == 0 || !Continues(text[at - 1]);
			var after  = at + name.Length == text.Length || !Continues(text[at + name.Length]);

			if (before && after)
				return true;
		}

		return false;

		static bool Continues(char c)
		{
			return char.IsLetterOrDigit(c) || c == '_';
		}
	}

	/// <summary>
	/// The repetition of a rule that was marked <c>recover</c>, the slot its elements
	/// collect into, and what it was told (§8.2).
	/// </summary>
	internal static (Node Repetition, Recovery Recovery, int Slot)? RecoveryIn(
		RecognitionGraph graph, ResultTypes results, RuleSymbol rule)
	{
		var found = RecoveriesIn(graph, results, rule);

		return found.Count == 0 ? null : found[0];
	}

	/// <summary>
	/// Every repetition of a rule that was marked <c>recover</c>, in the order the rule
	/// reads, each with the slot its elements collect into and what it was told (§8.2).
	/// </summary>
	/// <remarks>
	/// A rule may mark more than one: each is its own repetition with its own sync, its
	/// own <c>=&gt;</c> and its own sequence to put a rejection in, and the arena has
	/// dispatched a recovery by plan since there was one plan. What has to differ per
	/// recovery is the name of the factory the grammar's <c>=&gt;</c> becomes, which
	/// <see cref="RecoveryMethod"/> settles for both halves of the emitter at once.
	/// </remarks>
	internal static IReadOnlyList<(Node Repetition, Recovery Recovery, int Slot)> RecoveriesIn(
		RecognitionGraph graph, ResultTypes results, RuleSymbol rule)
	{
		if (graph.Recoveries.Count == 0 || !graph.Bodies.ContainsKey(rule))
			return [];

		var layout = LayoutOf(graph, results, rule);
		var found  = new List<(Node, Recovery, int)>();

		Find(graph.Bodies[rule], -1);

		return found;

		// The capture a turn is: the turn itself, or under a trivia that reads something the one part of
		// it that is not the seam trivia wove before it (§4.5), as the normalizer's check takes it.
		Node.Capture? Turn(Node repeated)
		{
			if (repeated is Node.Capture capture)
				return capture;

			if (repeated is not Node.Sequence(var parts) || !graph.Trivia.TryGetValue(rule, out var seam) ||
				seam is not Node.Call(var woven, _))
				return null;

			var element = parts.Where(part => part is not Node.Call(var called, _) || !ReferenceEquals(called, woven)).ToList();

			return parts.Count > 1 && element is [Node.Capture only] ? only : null;
		}

		// The capture is where a recovered element goes: the same sequence its successful
		// siblings collect into. It may be either side of the quantifier — `rows: Row*` is
		// `(rows: Row)*`, because a capture binds tighter (§10) — so both are looked at.
		void Find(Node node, int slot)
		{
			if (node is Node.Repeat(var repeated, _, _) && graph.Recoveries.TryGetValue(node, out var recovery))
			{
				found.Add((
					node, recovery,
					slot >= 0 ? slot : Turn(repeated) is { } capture ? layout.SlotOf(capture) : -1));

				return;
			}

			if (node is Node.Capture(_, var captured))
			{
				Find(captured, layout.SlotOf(node));

				return;
			}

			foreach (var child in Children(node))
				Find(child, -1);
		}
	}

	/// <summary>
	/// What the factory a <c>recover</c>'s <c>=&gt;</c> becomes is called. The first keeps
	/// the name it always had, so a rule with one recovery — every rule that had one until
	/// now — generates exactly the text it did.
	/// </summary>
	/// <param name="spans">The machine whose spans the factory is handed, where it is handed spans.</param>
	internal static string RecoveryMethod(RuleSymbol rule, int index, MachineTag? spans = null)
	{
		var number = index == 0 ? "" : (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

		return spans is { } machine
			? machine.Of("RecoverSpan", IdentifierOf(rule), number)
			: Named("Recover" + number, IdentifierOf(rule));
	}

	static IEnumerable<Node> Children(Node node)
	{
		return node switch
		{
			Node.Sequence(var nodes) => nodes,
			Node.Choice(var nodes) => nodes,
			Node.Repeat(var body, _, _) => [body],
			Node.Construct(var body, _) => [body],
			Node.Atomic(var body) => [body],
			Node.Marked(var body, _) => [body],
			_ => [],
		};
	}

	/// <summary>
	/// What a broken element becomes: the C# the <c>recover</c> named, with the extent it
	/// covered and where in the sequence it was.
	/// </summary>
	/// <param name="method">
	/// The whole name, from <see cref="RecoveryMethod"/> — a rule may mark more than one
	/// repetition, and two factories cannot share a name.
	/// </param>
	internal static void EmitRecoveryFactory(
		Writer file, ResultTypes results, RuleSymbol rule, string method, Recovery recovery,
		RecognitionGraph graph, int slot, string? textType = null)
	{
		var element    = LayoutOf(graph, results, rule).Slots[slot].Rule;
		var parameters = new List<string>();

		foreach (var name in recovery.Asks)
			parameters.Add((name == "parserText" && textType is not null ? textType : TypeOfSupplied(name)) + " " + name);

		file.Line($"/// <summary>What <c>{rule.Name}</c> makes of an element it could not read.</summary>");
		file.Line(
			$"static {results.ValueOf(element)} {method}({string.Join(", ", parameters)}) =>");
		file.Line("\t" + recovery.Factory + ";");
		file.Line();
	}

	/// <summary>Whether any <c>recover</c> in this grammar asked where its element was.</summary>
	/// <remarks>
	/// A <c>recover</c> without a <c>=&gt;</c> always asks: the hook it reports on takes
	/// the line and the column whether or not anybody implements it.
	/// </remarks>
	static bool Locating(RecognitionGraph graph)
	{
		foreach (var recovery in graph.Recoveries.Values)
			if (recovery.Locates)
				return true;

		return false;
	}

	/// <summary>
	/// What a published method without a <c>Try</c> throws for a refusal: the sentence
	/// <c>Match&lt;T&gt;.Error</c> says, with where it was said before its full stop.
	/// </summary>
	/// <param name="segments">
	/// The joined text the parser read, in a grammar that names <c>eos</c>, where the place is said as
	/// a segment and an offset in it (SegmentEmitter); null where it is said as an offset.
	/// </param>
	internal static void ThrowRefusal(Writer file, string? segments = null)
	{
		file.Line("var error = match.Error!;");
		file.Line();
		file.Line("throw new global::System.FormatException(");
		file.Then("(error.EndsWith(\".\", global::System.StringComparison.Ordinal) ? error.Substring(0, error.Length - 1) : error) +");

		if (segments is null)
			file.Then("\" at \" + match.Position.ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \".\");");
		else
			file.Then($"\" at \" + At_DotGram({segments}, match.Position) + \".\");");
	}

	/// <summary>Whether any <c>recover</c> in this grammar is given a message (§8.2's <c>parserMessage</c>, §8.3's hook).</summary>
	static bool Wording(RecognitionGraph graph)
	{
		foreach (var recovery in graph.Recoveries.Values)
			if (recovery.Words)
				return true;

		return false;
	}

	/// <summary>Whether any <c>recover</c> in this grammar is told what would have fit where its element stopped.</summary>
	internal static bool Explaining(RecognitionGraph graph)
	{
		foreach (var recovery in graph.Recoveries.Values)
			if (recovery.Explains)
				return true;

		return false;
	}

	/// <summary>Whether any <c>recover</c> in this grammar reports out of band (§8.3).</summary>
	static bool Reporting(RecognitionGraph graph)
	{
		foreach (var recovery in graph.Recoveries.Values)
			if (recovery.Factory is null)
				return true;

		return false;
	}

	/// <summary>
	/// The C# type of a name §8.2 supplies to a failure factory.
	/// </summary>
	/// <remarks>
	/// <c>position</c> is a <c>long</c> and everything else counting is an <c>int</c>,
	/// which is the frozen rule: an absolute offset is into the input, and an input may be
	/// a file larger than an <c>int</c> can index, while an extent is into a buffer and a
	/// buffer never is. A line number and an ordinal are counts of things in that file
	/// rather than positions in it, and nothing counts two billion lines.
	/// </remarks>
	static string TypeOfSupplied(string name)
	{
		return name switch
		{
			"parserText" or "parserMessage" or "parserExpected" or "parserInput" => "string",
			"parserSpan" => "SourceSpan",
			"parserPosition" or "parserFailurePosition" => "long",
			_ => "int",
		};
	}

	internal static string MethodOf(RuleSymbol rule)
	{
		return Named("Rec", IdentifierOf(rule));
	}

	/// <summary>The name one machine's wrapper for a rule goes under.</summary>
	/// <remarks>
	/// A published rule's own machine writes the wrapper under the plain name, and every
	/// call meaning "recognize this rule" finds it there. A machine that streams a rule
	/// published elsewhere needs a wrapper of its own — over its engine, entered at its
	/// state — and cannot have that name, so it takes the machine's tag, the same one the
	/// engine carries. Both are wanted, and they are not one method twice: the reader
	/// enters this machine where it left off, and `find` enters the one compiled for it.
	/// <para>
	/// A rule published nowhere is no different: two machines that each stream a rule
	/// calling it — two `parse` directives over the same repetition's element — each wrap it
	/// over their own engine, and under the plain name both would be one member declared
	/// twice (CS0111). The tag tells them apart; the one machine of a grammar has none, and
	/// its wrapper keeps the plain name.
	/// </para>
	/// </remarks>
	internal static string MethodOf(
		RecognitionGraph graph, RuleSymbol rule, RuleSymbol? owner, MachineTag tag)
	{
		return rule.Equals(owner) ? MethodOf(rule) : tag.Of("Rec", IdentifierOf(rule));
	}

	/// <summary>What a publication's methods are declared as: what its directive said (§6).</summary>
	internal static string AccessOf(Publication publication)
	{
		// Over segments the forms over text are the parser's own, read through those (SegmentEmitter).
		if (publication.Joined)
			return "private";

		return publication.Access switch
		{
			PublishAccess.Internal => "internal",
			PublishAccess.Private => "private",
			_ => "public",
		};
	}

	/// <summary>
	/// How many of the sites that build have a point past which they are settled (<see
	/// cref="Commit"/>), of how many there are: a call whose value is built, and a construction.
	/// What a carrier that builds at the point could take off the tape, said for every grammar.
	/// </summary>
	/// <summary>The points of one machine: the sites it reads, and nobody else's.</summary>
	static string Points(Commit.Report commit, Demand.Report demand, IReadOnlyCollection<RuleSymbol> rules)
	{
		var building = 0;
		var settled  = 0;
		var reads    = new HashSet<RuleSymbol>(rules);

		foreach (var site in commit.Sites)
		{
			if (!reads.Contains(site.Owner))
				continue;

			if (site.Node is Node.Call call && (!demand.Knows(call) || demand.Of(call) == Demand.Kind.Never))
				continue;

			building++;

			if (commit.TryGet(site.Node, out _))
				settled++;
		}

		return $"; points: {settled}/{building}";
	}

	/// <summary>How a machine is named in the report: what it publishes, and the form it reads.</summary>
	static string Read(Compiled one)
	{
		var names = one.Publications.Count == 0
			? "unpublished"
			: string.Join(", ", one.Publications.Select(static publication => publication.MethodName).Distinct(StringComparer.Ordinal));

		var form = one.Machine.BufferedBytes ? "bytes" : one.Machine.BufferedInput ? "buffered" : "whole";

		return $"{names} [{form}]";
	}

	static string Points(RecognitionGraph graph, Replay.Report? replay)
	{
		var commit   = Commit.Of(graph, replay ?? Replay.Of(graph));
		var demand   = Demand.Of(graph);
		var building = 0;
		var settled  = 0;

		foreach (var site in commit.Sites)
		{
			if (site.Node is Node.Call call && (!demand.Knows(call) || demand.Of(call) == Demand.Kind.Never))
				continue;

			building++;

			if (commit.TryGet(site.Node, out _))
				settled++;
		}

		return $"; points: {settled}/{building}";
	}

	/// <summary>
	/// What a build is told about its carrier: a carrier asked for by name and not given
	/// (GRAM5007), and for a grammar left to the generator, a machine it put on the tape (GRAM5024)
	/// and why the tape would have been safer (GRAM5016) or would have held something back (GRAM5012).
	/// </summary>
	/// <remarks>
	/// <para>
	/// A grammar left to choose is carried as Immediate wherever that carrier does not refuse a
	/// machine, and a refused machine is on the tape, which is information (GRAM5024) where the
	/// grammar has a rule to change: the carrier's refusal of a rule, or the reason a machine is not
	/// read by methods at all — most often a recognizer's <c>out</c> value, which made a grammar
	/// two or three times slower and was said nowhere else.
	/// What the tape would have held back is said only of the machines that are carried
	/// immediately — a machine on the tape holds everything back already — and never where the
	/// author named a carrier: an explicit <c>Immediate</c> is the author having looked.
	/// </para>
	/// <para>
	/// A warning for the reasons that can change what a parse answers or what a refusal costs:
	/// constructions and hooks sharing <c>context</c>, and lists rebuilt on every turn given back.
	/// Information for the rest, which change only what a construction that throws or has side
	/// effects does on a reading that does not stand. What one throws there is held where the
	/// grammar says <c>ConstructionsMayThrow</c> (Machine.Immediate.cs), and the message names
	/// the option where it does not.
	/// </para>
	/// </remarks>
	/// <summary>What a machine read by the engine whose constructions use the context is told it does (Machine.ContextBuilders).</summary>
	const string Ordered =
		"The engine builds the constructions that use `context` ahead of a hook that reads it as they are read, as the " +
		"methods would, and the rest after the parse is accepted.";

	static void Told(
		ICollection<GramDiagnostic> diagnostics, CarrierKind requested, CarrierKind carrier, List<Compiled> machines,
		RecognitionGraph graph, bool overKinds, bool constructionsMayThrow, bool directAllowed)
	{
		if (requested == CarrierKind.Immediate)
		{
			// Two ways to end up on the tape after asking not to be. A carrier that refuses a
			// machine says so, naming what it reads; the rest of the grammar keeps the carrier. A
			// machine with no reader does not refuse the carrier — it never asks it — and the
			// file that came out was the same file byte for byte in silence. Asked only where
			// *no* machine in the grammar is read by methods: one `find` beside a `parse` is a
			// machine on the engine next to one the carrier is carrying, which is GRAM5005's
			// subject. A warning, though the parser that comes out is correct: a carrier asked for
			// by name is one somebody means to measure or rely on.
			var reader  = machines.Exists(static one => one.Direct);
			var carried = machines.Exists(static one => one.Direct && one.Plan.Carrier?.Immediate == true);
			var refused = new List<(string Why, bool Ordered, List<string> Read)>();

			foreach (var compiled in machines)
			{
				// A machine whose constructions the engine builds as they are read is not carried deferred: the
				// engine keeps the immediate order where a hook reads the context, and says why it reads it. Told
				// beside methods only where that order is why it is not read by them; a machine on the engine for
				// a reason of its own beside methods is GRAM5005's.
				// Where the order is not why, the machine is told why it left the methods as any other is.
				var ordered = !compiled.Direct && !compiled.Flat && compiled.Machine.OrdersContext &&
					(compiled.Machine.RefusedForOrder || !reader);
				var why     = compiled.Machine is { RefusedForOrder: true, Refusal: var (rule, because) }
					? (rule is null ? because : $"'{graph.Origin(rule).Name}' cannot be read by methods because {because}")
					: compiled.Plan.Carrier?.Refusal ?? (reader ? null : Unread(compiled, graph, overKinds, directAllowed));

				if (why is null)
					continue;

				var at = refused.FindIndex(one => one.Why == why && one.Ordered == ordered);

				if (at < 0)
					refused.Add((why, ordered, [Read(compiled)]));
				else if (!refused[at].Read.Contains(Read(compiled)))
					refused[at].Read.Add(Read(compiled));
			}

			foreach (var (why, ordered, read) in refused)
				diagnostics.Add(new GramDiagnostic(
					GramCompiler.CarrierRefused,
					ordered
						? (reader
							? $"{string.Join("; ", read)} {(read.Count == 1 ? "is" : "are")} read by the engine rather than by methods: {why}. "
							: $"This grammar is read by the engine rather than by methods: {why}. ") +
							Ordered + (carried ? " The rest of the grammar is Immediate." : "")
						: reader
							? $"{string.Join("; ", read)} {(read.Count == 1 ? "is" : "are")} carried deferred rather than as " +
								$"Immediate: {why}." + (carried ? " The rest of the grammar is Immediate." : "")
							: $"This grammar is carried deferred rather than as {carrier}: {why}. " +
								"The parser is the one it would have been without the request.",
					0,
					0,
					GramSeverity.Warning));

			return;
		}

		if (requested != CarrierKind.Auto)
			return;

		// Left to the generator, the same refusals are information (GRAM5024), said only where the
		// grammar has something to change and something it builds. A machine read by methods whose
		// rules the immediate carrier refuses is told once a rule, at that rule. A machine that is not
		// read by methods at all is told only where no machine of the grammar is, for the reason it
		// left the methods, and not of one whose place the grammar chose itself: compiled flat, which
		// builds as it reads already, publishing nothing (a grammar written to be included), a `find`
		// or a `yield`, read a window at a time, kept off by an option rather than by anything the
		// grammar says, or by a recovery the methods do not read yet. Over kinds GRAM5005 has said it
		// already, and a machine that builds nothing has nothing to build later.
		var direct = machines.Exists(static one => one.Direct);
		var fell   = new List<(RuleSymbol? Rule, string Why, bool Engine, bool Ordered, List<string> Read)>();

		foreach (var compiled in machines)
		{
			var refusals = new List<(RuleSymbol? Rule, string Why, bool Engine)>();

			if (compiled.Direct)
			{
				foreach (var (rule, why) in compiled.Machine.CarrierRefusals)
					refusals.Add((rule, why, false));
			}
			else if (!direct && !overKinds && !compiled.Flat && compiled.Publications.Count > 0 &&
				compiled.Publications.All(one => one.Kind == PublishKind.Parse && !Streams(graph, one, overKinds)) &&
				compiled.Machine is { Refusal: var (rule, why), RefusedForRecovery: false, BuildsValues: true })
			{
				refusals.Add((rule, rule is null ? why : $"'{graph.Origin(rule).Name}' cannot be read by methods because {why}", true));
			}

			var ordered = !compiled.Direct && compiled.Machine.OrdersContext;

			foreach (var (rule, why, engine) in refusals)
			{
				var known = fell.FindIndex(one => one.Rule == rule && one.Why == why && one.Engine == engine && one.Ordered == ordered);

				if (known < 0)
					fell.Add((rule, why, engine, ordered, [Read(compiled)]));
				else if (!fell[known].Read.Contains(Read(compiled)))
					fell[known].Read.Add(Read(compiled));
			}
		}

		foreach (var (rule, why, engine, ordered, read) in fell)
		{
			// A recognizer of the host is a rule nobody declared: said at the first rule that calls it.
			var at = rule is null ? null : graph.Origin(rule);

			if (at is { Declaration: null })
				at = graph.Bodies
					.Where(one => graph.Origin(one.Key).Declaration is not null &&
						NodeWalk.Descendants(one.Value).Any(node => node is Node.Call call && call.Rule == rule))
					.Select(one => graph.Origin(one.Key))
					.FirstOrDefault() ?? at;

			var span    = at?.Declaration?.At ?? default;
			var valued  = rule is not null && graph.Externals.ContainsKey(rule);
			var subject = $"{string.Join("; ", read)} {(read.Count == 1 ? "is" : "are")}";
			var change  = rule is null ? "change what is named" : $"change '{graph.Origin(rule).Name}'";

			var methods = valued ? " (a recognizer of the host that only moves the position, with no out value, is read by methods)" : "";

			diagnostics.Add(new GramDiagnostic(
				GramCompiler.CarrierFallback,
				ordered
					? $"{subject} read by the engine rather than by methods, the default being Immediate: {why}. {Ordered} " +
						$"The engine reads several times more slowly than methods. To get methods, {change}{methods}; writing " +
						"Carrier = GramCarrier.Deferred silences this, and builds every construction after the parse is accepted, " +
						"so that a hook no longer sees what a construction ahead of it wrote."
					: (engine
						? $"{subject} read by the engine rather than by methods, and carried deferred instead of Immediate, " +
							$"the default: {why}. The engine reads more slowly, and builds the values after the parse is accepted. " +
							$"To get methods and Immediate, {change}{methods}"
						: $"{subject} carried deferred instead of Immediate, the default: {why}. The deferred carrier builds the " +
							$"values after the parse is accepted, which is slower. To get Immediate, {change}") +
						"; to stay deferred and silence this, write Carrier = GramCarrier.Deferred.",
				span.Position,
				span.Length,
				GramSeverity.Info));
		}

		var reasons = ReasonsOf(machines);
		var serious = new List<string>();

		if (reasons.Shared.Count > 0)
			serious.Add(
				$"what this grammar accepts, and the values it builds, depend on the order in which the " +
				$"constructions of {Three(reasons.Shared)} and its `when`/`switch`/recognizers that use `context` run, which " +
				"share it: carried immediately, a construction runs as it is read, also for a reading the parse then gives " +
				"up, and a hook after it sees what it wrote; carried deferred, every construction runs once the parse is " +
				"accepted, and no hook sees what any of them wrote");

		if (reasons.Rebuilt.Count > 0)
			serious.Add(
				$"a refused input can allocate memory quadratic in its length: what {Three(reasons.Rebuilt)} read is built " +
				$"again each time a way back is taken, a list once a turn given back ({string.Join(", ", reasons.Because)}); " +
				"for untrusted input keep it deferred");

		const string choose =
			"Set Carrier = GramCarrier.Deferred to hold constructions until a parse is accepted, or " +
			"Carrier = GramCarrier.Immediate once you have checked; a carrier named explicitly silences this, " +
			"and every reason found later.";

		if (reasons.Serious)
		{
			// Neither carrier is the safe one where the hooks share the context: each reads its own way, and
			// which is meant is the author's to say. Deferred is the safer only for what a refusal costs.
			var changes = reasons.Shared.Count == 0 ? "what a refused input costs"
				: reasons.Rebuilt.Count == 0 ? "what it answers"
				: "what it answers and what a refused input costs";

			diagnostics.Add(new GramDiagnostic(
				GramCompiler.CarrierCaution,
				$"This grammar is carried as Immediate, and the carrier changes {changes}: {string.Join("; ", serious)}. {choose}",
				0,
				0,
				GramSeverity.Warning));

			return;
		}

		var mild = new List<string>();

		if (reasons.Writes.Count > 0)
			mild.Add($"constructions of {Three(reasons.Writes)} write `context`, and do so also for text the parser then reads another way");

		if (reasons.Replayed.Count > 0)
			mild.Add($"constructions of {Three(reasons.Replayed)} can run for text the parser then reads another way");
		else if (reasons.Again.Count > 0)
			mild.Add($"constructions of {Three(reasons.Again)} can run again for text the parser reads a second time");

		if (mild.Count > 0)
			diagnostics.Add(new GramDiagnostic(
				GramCompiler.CarrierChosen,
				$"This grammar is carried as Immediate: {string.Join("; ", mild)}. " +
					(constructionsMayThrow
						? "A construction with side effects behaves differently there than deferred; what one throws " +
							"there is held, and thrown only where the deferred carrier would have built its value (ConstructionsMayThrow). "
						: "A construction that can throw or has side effects there behaves differently than deferred: an " +
							"exception it throws escapes the parse. Where constructions only throw, set ConstructionsMayThrow = true " +
							"to have the immediate carrier hold what they throw as the deferred carrier would. ") +
					choose,
				0,
				0,
				GramSeverity.Info));

		static string Three(List<string> names)
		{
			return string.Join(", ", names.Take(3)) + (names.Count > 3 ? " and " + (names.Count - 3) + " more" : "");
		}
	}

	/// <summary>
	/// Why the tape would hold back what the immediate carrier runs, gathered from the machines it
	/// carries, by the names the grammar gave its rules: a grammar is one thing to its author however
	/// many machines it came out as, and a rule cloned by a `with` or a dialect is still the rule
	/// that was written.
	/// </summary>
	/// <param name="Shared">Rules whose constructions share <c>context</c> with a hook that runs during recognition, where a reading may not stand.</param>
	/// <param name="Rebuilt">Rules whose loops rebuild what they read each time a turn is given back.</param>
	/// <param name="Because">Why those loops do not defer, as a diagnostic says it.</param>
	/// <param name="Writes">Rules whose constructions name <c>context</c> where no hook does, where a reading may not stand.</param>
	/// <param name="Replayed">Building rules read for derivations that may not stand.</param>
	/// <param name="Again">Building rules that can be read again after answering, where none is replayed.</param>
	sealed record Reasons(
		List<string> Shared, List<string> Rebuilt, List<string> Because, List<string> Writes, List<string> Replayed, List<string> Again)
	{
		/// <summary>Whether a reason is serious enough to be a warning (GRAM5016).</summary>
		public bool Serious => Shared.Count > 0 || Rebuilt.Count > 0;

		/// <summary>The reasons there are, by a short name each: the carriers report's.</summary>
		public string Named()
		{
			var named = new List<string>();

			if (Shared.Count > 0)
				named.Add("shares context");

			if (Rebuilt.Count > 0)
				named.Add("rebuilds lists");

			if (Writes.Count > 0 && !Serious)
				named.Add("writes context");

			if (Replayed.Count > 0)
				named.Add("replay");
			else if (Again.Count > 0)
				named.Add("read again");

			return named.Count == 0 ? "none" : string.Join(", ", named);
		}
	}

	/// <summary>The reasons of every machine read by methods that the immediate carrier carries (<see cref="Reasons"/>).</summary>
	/// <remarks>
	/// Only theirs: a machine the carrier refused is on the tape, which holds everything back
	/// already. Every reason but the rebuilding is about a construction run for a reading that may
	/// not stand, which is what the gates say, and is asked only where they say so.
	/// </remarks>
	static Reasons ReasonsOf(List<Compiled> machines)
	{
		var reasons = new Reasons([], [], [], [], [], []);

		foreach (var one in machines)
		{
			if (!one.Direct || one.Plan.Carrier?.Immediate != true)
				continue;

			var machine = one.Machine;

			foreach (var loop in machine.RebuildingLoops())
			{
				Add(reasons.Rebuilt, loop.Owner);

				var why = loop.Excluded switch
				{
					Machine.ExcludedByContext  => "the grammar has a context",
					Machine.ExcludedByRecovery => "the grammar has a recovery",
					_                          => "a rule's own guard asks for its value so far",
				};

				if (!reasons.Because.Contains(why))
					reasons.Because.Add(why);
			}

			if (machine.GateReasons is not { } gates)
				continue;

			var (constructing, hooked) = machine.ContextSharing();

			foreach (var rule in constructing)
				Add(hooked ? reasons.Shared : reasons.Writes, rule);

			foreach (var rule in gates.Replayed)
				Add(reasons.Replayed, rule);

			foreach (var rule in gates.Again)
				Add(reasons.Again, rule);
		}

		return reasons;

		static void Add(List<string> names, RuleSymbol rule)
		{
			var name = rule.Declaration?.Name ?? rule.Name;

			if (!names.Contains(name))
				names.Add(name);
		}
	}

	/// <summary>
	/// Which rules each machine's reader remembers the failures of, and why not the others it probes
	/// the stack in (<c>Machine.Memo.cs</c>): a line a machine that has any.
	/// </summary>
	static void Memoised(ICollection<string> lines, List<Compiled> direct)
	{
		foreach (var one in direct)
		{
			var machine    = one.Machine;
			var remembered = machine.Memoised.Select(static rule => rule.Declaration?.Name ?? rule.Name).ToList();
			var kept       = machine.KeptRules.Select(static rule => rule.Declaration?.Name ?? rule.Name).ToList();
			var unasked    = machine.MemoRefused.Select(static pair => $"{pair.Rule.Declaration?.Name ?? pair.Rule.Name} ({pair.Why})").ToList();

			if (remembered.Count + unasked.Count > 0)
				lines.Add(
					$"memo {Read(one)}: remembered {remembered.Count}" +
					(remembered.Count > 0 ? ": " + string.Join(", ", remembered) : "") +
					$"; not {unasked.Count}" +
					(unasked.Count > 0 ? ": " + string.Join(", ", unasked) : "") +
					$"; kept {kept.Count}" +
					(kept.Count > 0 ? ": " + string.Join(", ", kept) : "") +
					(machine.KeptAlwaysWhy is { } always ? "; every success stored: " + always : ""));

			// And the units of the memo, where the machine was asked for them (Machine.MemoUnits.cs).
			foreach (var line in machine.UnitLines(Read(one)))
				lines.Add(line);
		}
	}

	/// <summary>
	/// The places of each machine (<c>Machine.Doom.cs</c>): the rules a refusal could read the same
	/// continuation through once for every reading of the nest below them. A line a machine that has any.
	/// </summary>
	static void Sites(ICollection<string> lines, List<Compiled> direct)
	{
		foreach (var one in direct)
		{
			var places = one.Machine.DoomPlaces.Select(static rule => rule.Name)
				.OrderBy(static name => name, StringComparer.Ordinal).ToList();

			if (places.Count > 0)
				lines.Add($"sites {Read(one)}: {places.Count}: {string.Join(", ", places)}");
		}
	}

	/// <summary>
	/// Which carrier each machine of a grammar left to choose took, as lines of the report a build
	/// writes on request: the immediate one, or the tape where it refused the machine; what the
	/// tape would have held back (the gates) and what of that a diagnostic says (GRAM5016, GRAM5012);
	/// and for each rule the gates name, why.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The first gate is <see cref="Replay"/>: a building rule read where the reading may not
	/// stand. A rule with a cause of its own is given the place it was found — the rule it was read
	/// in and what around it says so — and one under another is given the replayed rule that calls
	/// it. The second gate is the reader's: a rule that can be read again after it answered, which
	/// is only asked where the first holds nothing. A rule that opened a way of its own is said so,
	/// and one that did so through a call is given the call.
	/// </para>
	/// <para>
	/// Lines, not a table: `--carriers` in DotGram.Benchmarks gathers them into docs/carriers.md.
	/// </para>
	/// </remarks>
	static void Carriers(ICollection<string> lines, List<Compiled> machines, Replay.Report? replay, RecognitionGraph graph)
	{
		var direct    = machines.Where(static one => one.Direct).ToList();
		var gated     = direct.Select(static one => one.Machine.GateReasons).OfType<Machine.Kept>().ToList();
		var refused   = direct.Where(static one => one.Plan.Carrier?.Refusal is not null).ToList();
		var immediate = direct.Exists(static one => one.Plan.Carrier?.Immediate == true);
		var building  = gated.SelectMany(static one => one.Building).Distinct().ToList();
		var replayed  = gated.SelectMany(static one => one.Replayed).Distinct().ToList();
		var again     = gated.Where(static one => one.Replayed.Count == 0).SelectMany(static one => one.Again).Distinct().ToList();
		var opened    = new HashSet<RuleSymbol>(direct.SelectMany(static one => one.Machine.OpenedHere ?? []));
		var reasons   = ReasonsOf(machines);

		// A machine the immediate carrier refuses is on the tape; how many of those the gates would
		// hold nothing back of — no rule replayed, none read again — is what lifting the refusal
		// would move without a word said.
		var alone = refused.Count(static one => one.Machine.GateReasons is null);

		var gate = replayed.Count > 0 ? "replay" : again.Count > 0 ? "read again" : refused.Count > 0 ? "refused" : "none";
		var by   = refused.Count > 0 ? "deferred" : immediate ? "immediate" : "nothing to choose";
		var told = reasons.Serious ? "GRAM5016" : reasons.Named() != "none" ? "GRAM5012" : "none";

		// The grammar's own line is a summary of machines that were each carried on their own,
		// and it shows the worst of them; performance-ff read one as a description of the whole
		// grammar and predicted a gain where the machine in question had nothing to give. So it
		// says how many machines it stands for, and each machine says its own answer below.
		lines.Add((gated.Count + refused.Count == 0
			? $"carrier: {by}; gate: {gate}"
			: $"carrier: {by}; gate: {gate}; building: {building.Count}; replayed: {replayed.Count}; " +
				$"direct: {replayed.Count(rule => Own(rule))}; read again: {again.Count}; " +
				$"refused: {refused.Count}; alone: {alone}") +
			$"; reasons: {reasons.Named()}; told: {told}" +
			$"; machines: {direct.Count}; deferred: {direct.Count(static one => one.Plan.Carrier?.Immediate != true)}" +
			Points(graph, replay));

		var points = Commit.Of(graph, replay ?? Replay.Of(graph));
		var wanted = Demand.Of(graph);

		foreach (var one in direct)
		{
			var machine   = one.Machine;
			var refusal   = one.Plan.Carrier?.Refusal;
			var held      = machine.GateReasons;
			var replaying = held?.Replayed.Count ?? 0;
			var reading   = held is { Replayed.Count: 0 } ? held.Again.Count : 0;

			lines.Add(
				$"machine {Read(one)}: carrier: " +
				(one.Plan.Carrier?.Immediate == true ? "immediate" : "deferred") +
				"; gate: " +
				(replaying > 0 ? "replay" : reading > 0 ? "read again" : refusal is not null ? "refused" : "none") +
				$"; building: {held?.Building.Count ?? 0}; replayed: {replaying}; " +
				$"read again: {reading}; refused: {(refusal is null ? 0 : 1)}" +
				Points(points, wanted, machine.Reads));
		}

		Memoised(lines, direct);
		Sites(lines, direct);

		foreach (var one in refused)
		{
			var otherwise = one.Machine.GateReasons;

			lines.Add(
				$"refused: {one.Plan.Carrier?.Refusal}; otherwise " +
				(otherwise is null ? "nothing" :
					otherwise.Replayed.Count > 0 ? $"replay {otherwise.Replayed.Count}" : $"read again {otherwise.Again.Count}"));
		}

		foreach (var rule in replayed.OrderBy(static rule => rule.Name, StringComparer.Ordinal))
		{
			var because = replay is not null && replay.Rules.TryGetValue(rule, out var why) ? why.ToString() : "?";
			var site    = replay?.Sites?.LastOrDefault(one => ReferenceEquals(one.Called, rule) && one.Because.ToString() == because);

			lines.Add(site is not null && because != nameof(Replay.Because.Under)
				? $"replay {Name(rule)}: {because} in {Name(site.Owner)}{Around(site)}"
				: $"replay {Name(rule)}: under {Caller(rule, replayed) ?? "?"}");
		}

		foreach (var rule in again.OrderBy(static rule => rule.Name, StringComparer.Ordinal))
		{
			lines.Add(opened.Contains(rule)
				? $"again {Name(rule)}: opens a way"
				: $"again {Name(rule)}: through {Caller(rule, again, calls: true) ?? "?"}");

			// Where it opened it: the shape, why the way stays, and the node — once, however many
			// machines read the rule.
			var said = new HashSet<string>(StringComparer.Ordinal);

			foreach (var one in direct)
				if (one.Machine.OpenedAt is { } at && at.TryGetValue(rule, out var sites))
					foreach (var site in sites)
						if (said.Add(site))
							lines.Add($"open {Name(rule)}: {site}");
		}

		// What around the site says the reading may be replaced, and what after it can refuse, as
		// the grammar's author wrote it: over kinds a token is its kind's name, not its number.
		string Around(Replay.Site site)
		{
			var said = site.Around is null ? "" : " " + site.Around;

			if (site.Failing is null)
				return said;

			var failing = Shown(site.Failing);

			return said + ", then " + (failing.Length > 70 ? failing.Substring(0, 70) + "…" : failing);
		}

		// A capture, a repetition or a look around what the machine can say.
		string Shown(Node node)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Shown(node));

			return node switch
			{
				Node.Capture(_, var body) => Shown(body),
				Node.Construct(var body, _) => Shown(body),
				Node.Repeat(var body, _, _) => Shown(body) + " …",
				Node.Lookahead(var positive, var body) => (positive ? "?=" : "?!") + Shown(body),
				Node.Call(var called, _) => Name(called),
				_ => direct.Count > 0 ? direct[0].Machine.Display(node) : node.ToString(),
			};
		}

		bool Own(RuleSymbol rule)
		{
			return replay is not null && replay.Rules.TryGetValue(rule, out var why) && why != Replay.Because.Under;
		}

		// A rule of the set that calls this one, or with `calls`, one this one calls.
		string? Caller(RuleSymbol rule, List<RuleSymbol> among, bool calls = false)
		{
			foreach (var other in among)
			{
				var (from, to) = calls ? (rule, other) : (other, rule);

				if (!ReferenceEquals(other, rule) && graph.Bodies.TryGetValue(from, out var body) &&
					NodeWalk.Reading(body, graph).Any(node => node is Node.Call(var called, _) && ReferenceEquals(called, to)))
					return Name(other);
			}

			return null;
		}

		static string Name(RuleSymbol rule)
		{
			return rule.Declaration?.Name ?? rule.Name;
		}
	}

	/// <summary>
	/// The lines of <paramref name="text"/> to leave out of its support marked <c>// &lt;used Name&gt;</c> …
	/// <c>// &lt;/used&gt;</c>: the marks, and a part whose <c>Name</c> is named nowhere outside the marks of that name, in
	/// the text or in the <paramref name="parts"/> written apart from it, followed out: what only a part left out named
	/// goes with it. Where <paramref name="drop"/> is not set every part is kept, and only the marks go. Each span is whole
	/// lines, in the order they stand, and none overlaps another.
	/// </summary>
	/// <remarks>
	/// A file of a grammar that recovers keeps all of its support, as it was written before the recorder: it says
	/// refusals as it did, and its text is held to what it was.
	/// </remarks>
	static List<(int Begins, int Ends)> Unused(string text, IReadOnlyList<string> parts, bool drop)
	{
		const string opened = "// <used ";
		const string closed = "// </used>";

		var spans = new List<(int Begins, int Ends)>();

		if (text.IndexOf(opened, StringComparison.Ordinal) < 0)
			return spans;

		// Each marked part as whole lines: where its mark's line begins, where its body begins and ends, and where the
		// line after its closing mark begins.
		var marked = new List<(string Name, int Begins, int Body, int Foot, int Ends)>();

		for (var from = text.IndexOf(opened, StringComparison.Ordinal); from >= 0; from = text.IndexOf(opened, from + 1, StringComparison.Ordinal))
		{
			var begins = text.LastIndexOf('\n', from) + 1;
			var named  = from + opened.Length;
			var name   = text.Substring(named, text.IndexOf('>', named) - named);
			var body   = text.IndexOf('\n', from) + 1;
			var to     = text.IndexOf(closed, body, StringComparison.Ordinal);

			// The constant is ours, so an unclosed mark is a mistake in it and not an input.
			if (to < 0)
				throw new InvalidOperationException($"the support's mark of {name} is not closed.");

			var foot = text.LastIndexOf('\n', to) + 1;
			var ends = text.IndexOf('\n', to);

			marked.Add((name, begins, body, foot, ends < 0 ? text.Length : ends + 1));
		}

		var dropped = new HashSet<string>(StringComparer.Ordinal);

		if (drop)
		{
			var names = marked.Select(static one => one.Name).Distinct(StringComparer.Ordinal).ToList();
			var whole = names.ToDictionary(static name => name, name => Mentions(text, name, 0, text.Length), StringComparer.Ordinal);

			foreach (var part in parts)
				foreach (var name in names)
					whole[name] += Mentions(part, name, 0, part.Length);

			// Until nothing more goes: a name is used where it is named outside its own parts and outside the parts gone.
			for (var changed = true; changed;)
			{
				changed = false;

				foreach (var name in names)
				{
					if (dropped.Contains(name))
						continue;

					var inside = 0;

					foreach (var one in marked)
						if (one.Name == name || dropped.Contains(one.Name))
							inside += Mentions(text, name, one.Begins, one.Ends);

					if (whole[name] - inside > 0)
						continue;

					dropped.Add(name);
					changed = true;
				}
			}
		}

		foreach (var one in marked)
		{
			if (dropped.Contains(one.Name))
			{
				spans.Add((one.Begins, one.Ends));

				continue;
			}

			spans.Add((one.Begins, one.Body));
			spans.Add((one.Foot, one.Ends));
		}

		return spans;

		// How often the name stands as a whole identifier between the two offsets, on a line that is not a comment: the
		// support's comments name what they work with, and are not kept past the end (PublicDocs).
		static int Mentions(string text, string name, int begins, int ends)
		{
			var count = 0;

			for (var found = text.IndexOf(name, begins, ends - begins, StringComparison.Ordinal); found >= 0;
				found = found + name.Length >= ends ? -1 : text.IndexOf(name, found + name.Length, ends - found - name.Length, StringComparison.Ordinal))
			{
				// A mark's name may hold the punctuation it is named with, `.Field` or `Method(`, where the bare word is
				// also a word of the support's text; a name is held to a word's boundary only on a side that is a letter.
				var before = found > 0 && Word(name[0]) ? text[found - 1] : ' ';
				var after  = found + name.Length < text.Length && Word(name[^1]) ? text[found + name.Length] : ' ';

				if (Word(before) || Word(after))
					continue;

				var line = text.LastIndexOf('\n', found) + 1;

				while (text[line] is ' ' or '\t')
					line++;

				if (string.CompareOrdinal(text, line, "//", 0, 2) != 0)
					count++;
			}

			return count;
		}

		static bool Word(char one)
		{
			return char.IsLetterOrDigit(one) || one == '_';
		}
	}

	/// <summary>
	/// <paramref name="text"/> without the walks of a literal the input ends inside that nothing in it
	/// or in the <paramref name="parts"/> written apart from it calls, followed out: a walk only an
	/// uncalled one called goes with it.
	/// </summary>
	static string Unwalked(string text, IReadOnlyList<string> parts)
	{
		if (text.IndexOf("RecognizeRanOut", StringComparison.Ordinal) < 0 && text.IndexOf("RecognizeFurther", StringComparison.Ordinal) < 0 &&
			text.IndexOf("RecognizeAgreeing", StringComparison.Ordinal) < 0)
			return text;

		// One pass over everything: how often each walk is named in the text (its own signature is one
		// mention; a call anywhere is another) and in the parts, and where each method runs.
		var mentions = new Dictionary<string, int>(StringComparer.Ordinal);
		var apart    = new HashSet<string>(StringComparer.Ordinal);
		var methods  = new Dictionary<string, (int Begins, int Ends)>(StringComparer.Ordinal);

		foreach (System.Text.RegularExpressions.Match found in UnwalkedMention.Matches(text))
		{
			var name = found.Groups["name"].Value;

			mentions[name] = mentions.TryGetValue(name, out var seen) ? seen + 1 : 1;
		}

		foreach (var part in parts)
			foreach (System.Text.RegularExpressions.Match found in UnwalkedMention.Matches(part))
				apart.Add(found.Groups["name"].Value);

		foreach (System.Text.RegularExpressions.Match found in UnwalkedSignature.Matches(text))
		{
			// The method runs from its line to the brace at its own indentation, and the blank line
			// after it goes with it.
			var begins = text.LastIndexOf('\n', found.Index) + 1;
			var indent = text.Substring(begins, found.Index - begins);
			var close  = text.IndexOf("\n" + indent + "}", found.Index, StringComparison.Ordinal);
			var ends   = text.IndexOf('\n', close + 1) + 1;

			if (ends < text.Length && text[ends] == '\r')
				ends++;

			if (ends < text.Length && text[ends] == '\n')
				ends++;

			methods[found.Groups["name"].Value] = (begins, ends);
		}

		// The walks nothing calls, and, as each goes, the walks only it called.
		var pending = new Queue<string>(methods.Keys.Where(name => mentions[name] == 1 && !apart.Contains(name)));
		var dropped = new List<(int Begins, int Ends)>();

		if (pending.Count == 0)
			return text;

		while (pending.Count > 0)
		{
			var gone = pending.Dequeue();
			var span = methods[gone];

			dropped.Add(span);

			foreach (System.Text.RegularExpressions.Match found in UnwalkedMention.Matches(text.Substring(span.Begins, span.Ends - span.Begins)))
			{
				var name = found.Groups["name"].Value;

				if (name == gone)
					continue;

				mentions[name]--;

				if (mentions[name] == 1 && methods.ContainsKey(name) && !apart.Contains(name))
					pending.Enqueue(name);
			}
		}

		dropped.Sort(static (left, right) => left.Begins.CompareTo(right.Begins));

		var kept = new System.Text.StringBuilder(text.Length);
		var from = 0;

		foreach (var (begins, ends) in dropped)
		{
			kept.Append(text, from, begins - from);
			from = ends;
		}

		return kept.Append(text, from, text.Length - from).ToString();
	}

	static readonly System.Text.RegularExpressions.Regex UnwalkedMention = new(
		@"(?<!\w)(?<name>Recognize(?:RanOut|Agreeing|Further)\w*_DotGram\w*)\(",
		System.Text.RegularExpressions.RegexOptions.CultureInvariant);

	static readonly System.Text.RegularExpressions.Regex UnwalkedSignature = new(
		@"static \w+ (?<name>Recognize(?:RanOut|Agreeing|Further)\w*_DotGram\w*)\(",
		System.Text.RegularExpressions.RegexOptions.CultureInvariant);

	/// <summary>
	/// A generated file as it is handed over: the walk's checks only where they were asked for
	/// (<see cref="CheckBlocks"/>), the engine's step trace only where it was asked for
	/// (<see cref="StepCalls"/>), documentation only where another assembly reads it
	/// (<see cref="PublicDocs"/>).
	/// </summary>
	static string Finished(string text, bool checks, bool steps)
	{
		return PublicDocs.Keep(StepCalls.Settle(CheckBlocks.Settle(text, checks), steps));
	}

	/// <summary>
	/// What the methods of one publication are written with: its names, the type of what it answers,
	/// the arguments its methods take and hand on, and what reads it.
	/// </summary>
	sealed record PublicationText
	{
		public required Publication Publication { get; init; }

		/// <summary>The name its methods are emitted under.</summary>
		public required string Method { get; init; }

		/// <summary>What the author called it, which is what its documentation and its refusals say.</summary>
		public required string Name { get; init; }

		/// <summary>The type of the value it answers.</summary>
		public required string Value { get; init; }

		/// <summary>The match type over that value.</summary>
		public required string Match { get; init; }

		/// <summary>The type of the value the rule builds, where it builds one.</summary>
		public string? Built { get; init; }

		/// <summary>The grammar's context as its methods take it, or nothing.</summary>
		public string Takes { get; init; } = "";

		/// <summary>And as they hand it on.</summary>
		public string Gives { get; init; } = "";

		/// <summary>What reads the rule: <c>methods</c>, <c>flat</c> or <c>engine</c>.</summary>
		public required string Machine { get; init; }

		/// <summary>What a trace build numbers its events by; null where the build is not one.</summary>
		public TraceTables? Tracing { get; init; }

		/// <summary>Whether the machine is told where a window begins (<see cref="Places"/>).</summary>
		public bool Places { get; init; }

		/// <summary>And the lines before it (<see cref="PlacesLines"/>).</summary>
		public bool PlacesLines { get; init; }

		/// <summary>Whether its reader probes the stack, and so reads the limits a call is held to (<c>Machine.Probes</c>).</summary>
		public bool Probes { get; init; }

		/// <summary>The text its methods take, as they declare it (<see cref="TextInput"/>).</summary>
		public string Input { get; init; } = "string input";

		/// <summary>What a yield's element is said by where it read nothing (<see cref="ElementNamed"/>), or null.</summary>
		public string? Named { get; init; }

		/// <summary>
		/// Where its reader says refusals by the rule (<c>Machine.SaysByRule</c>), the number its tables know the
		/// publication by; null where the reader records the sets of old.
		/// </summary>
		public int? Said { get; init; }
	}

	/// <summary>
	/// What the element of a <c>yield</c> is said by where it was refused having read nothing: the name of a rule that
	/// reads one lexeme, as the collection's parse says a call of it (docs/syntax.md §7.5) — the C# of the set, or
	/// null where it is said by what it wanted. The yield reads the element from the top, where nothing called it,
	/// but the collection calls it — and names it so, even where a publication of its own also reads it from the top.
	/// </summary>
	internal static string? ElementNamed(Machine machine, Publication publication)
	{
		return publication.Kind == PublishKind.Yield && !publication.YieldRecovery ? Named(machine, publication.Rule) : null;
	}

	/// <summary>A call of <paramref name="rule"/> said by its name where it read nothing (docs/syntax.md §7.5): the C# of the set, or null.</summary>
	internal static string? Named(Machine machine, RuleSymbol rule)
	{
		if (!machine.ReadsOneLexeme(rule) || machine.SaysOf(rule) is not null)
			return null;

		return "new string[] { " + string.Join(", ", machine.LexemeSaid(new Node.Call(rule, []), rule).Select(static one => Quoted(one))) + " }";
	}

	/// <summary>
	/// The text a public form of a publication takes, as it declares it: <c>string input</c>, said to be in the
	/// grammar's language (<c>[StringSyntax("id")]</c>) where the host names one with <c>[GramLanguage]</c>, the
	/// compilation sees the attribute, and the publication is a <c>parse</c>, so that an editor treats a literal passed
	/// to it as that language. A <c>find</c> looks through text that is not, and says nothing.
	/// </summary>
	static string TextInput(Publication publication, GramCompilerOptions options)
	{
		if (!options.StringSyntax || options.LanguageId is not { } id || publication.Kind == PublishKind.Find)
			return "string input";

		return StringSyntaxOpen + Quoted(id) + ")] string input";
	}

	/// <summary>What <see cref="TextInput"/> opens the attribute with, before the language id's literal.</summary>
	const string StringSyntaxOpen = "[global::System.Diagnostics.CodeAnalysis.StringSyntax(";

	/// <summary>What the value of a <c>bool TryParse…</c> is annotated with (<c>GramCompilerOptions.MaybeNullWhen</c>).</summary>
	internal const string MaybeNullWhenFalse = "[global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] ";



	/// <summary>
	/// One machine as the planning stage weighs it: what it reads and how it would be read, before
	/// the machines are joined, shared and planned (<see cref="Planned"/>).
	/// </summary>
	/// <param name="PositionalOnly">
	/// Whether the machine reads only the forms of its publications that begin where they are told
	/// (<see cref="AddPositionalMachines"/>): their whole forms are the flat machine's.
	/// </param>
	/// <param name="Reason">Why a cheaper way of reading was not taken (<see cref="MachinePlan.Reason"/>).</param>
	sealed record Candidate(
		Machine Machine,
		IReadOnlyList<Publication> Publications,
		string Engine,
		MachineTag Tag,
		bool Flat,
		bool Direct = false,
		bool PositionalOnly = false,
		string? Reason = null)
	{
		/// <summary>Of each publication of a flat machine, whether it is lowered with its value (<see cref="MachinePlan.FlatValued"/>).</summary>
		public IReadOnlyDictionary<Publication, bool> FlatValued { get; init; } = Unvalued;
	}

	static readonly IReadOnlyDictionary<Publication, bool> Unvalued = new Dictionary<Publication, bool>();

	/// <summary>
	/// What put the machines of a graph with settled copies beyond the readers, where nothing a publication
	/// asks for or is given beside it did (<see cref="GramCompiler.Blocked"/> says those before the plan is
	/// made): the first plain <c>parse</c>, in the order written, of a machine that is not one, read as the
	/// plan says it is read — the engine's where methods refuse it, a flat machine where it lowers. Null where
	/// there is none: a machine that reads tokens again is made only over kinds, where nothing is settled.
	/// </summary>
	static SettleBlock? BlockedBy(List<Compiled> printed)
	{
		var held = printed
			.Where(NotAReader)
			.SelectMany(static compiled => compiled.Plan.Publications.Select(publication => (Publication: publication, compiled.Plan.Strategy)))
			.OrderBy(static one => one.Publication.At.Position)
			.ToList();

		if (held.Count == 0)
			return null;

		return new SettleBlock(held[0].Strategy == ReadingStrategy.Flat ? SettleCause.Flat : SettleCause.Engine, held[0].Publication);
	}

	/// <summary>Whether a machine is read as anything but methods over a string: what a graph with settled copies is not printed for.</summary>
	static bool NotAReader(Compiled compiled)
	{
		return compiled.Plan.Strategy != ReadingStrategy.Reader || compiled.Plan.PositionalOnly || compiled.Machine.BufferedInput;
	}

	/// <summary>
	/// The plan of a file (<see cref="ReadingPlan"/>), made from the machines the planning stage settled
	/// on, and those machines as the printer takes them.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The readers are settled here (<see cref="Machine.Settle"/>), before anything is printed: where
	/// they recurse, how they carry and where their loops defer are known only then. The machines are
	/// the ones the planning stage built, handed on to the printer rather than built again, so that
	/// nothing is analysed twice.
	/// </para>
	/// <para>
	/// Each machine is told its plan (<see cref="Machine.Plan"/>); from then on what it asks of the
	/// plan it no longer works out.
	/// </para>
	/// </remarks>
	/// <param name="seamed">
	/// Whether the file is read over kinds, and so has a lexer whose seam the file scans: a machine of
	/// its own, made where the lexer is printed (<see cref="Lexical"/>), and planned here with the rest.
	/// </param>
	static (ReadingPlan Plan, List<Compiled> Machines) Planned(
		List<Candidate> candidates, Machine? valuing, bool seamed, Dictionary<Candidate, string> refused,
		string? valuingRefused, List<GramDiagnostic> refusals, CarrierKind requested)
	{
		// Not where the plan refuses: nothing is printed for it, and what only printing needs to know
		// is not worked out.
		var settled = refusals.Count == 0;

		if (settled)
			foreach (var candidate in candidates)
				if (candidate.Direct)
					candidate.Machine.SettleAhead(candidate.Publications);

		// What the immediate carrier, asked for by name, would say of a machine with no readers: said
		// only where no machine of the file has readers (Told).
		var unread  = requested == CarrierKind.Immediate && !candidates.Exists(static one => one.Direct);
		var entries = new List<MachinePlan>(candidates.Count + 1);
		var printed = new List<Compiled>(candidates.Count);

		foreach (var candidate in candidates)
		{
			var machine = candidate.Machine;
			var entry   = new MachinePlan
			{
				Name           = candidate.Engine,
				Publications   = candidate.Publications,
				Strategy       = candidate.Flat ? ReadingStrategy.Flat : candidate.Direct ? ReadingStrategy.Reader : ReadingStrategy.Jump,
				Reason         = candidate.Reason,
				Refusal        = refused.TryGetValue(candidate, out var why) ? why : null,
				PositionalOnly = candidate.PositionalOnly,
				Places         = machine.Places,
				FlatValued     = candidate.FlatValued,
				Carrier        =
					!settled         ? null :
					candidate.Direct ? new CarrierPlan { Requested = requested, Immediate = machine.CarriesImmediately, Refusal = machine.CarrierRefusal } :
					unread           ? new CarrierPlan { Requested = requested, Immediate = false, WouldRefuse = machine.WouldRefuse(CarrierKind.Immediate) } :
					null,
				BackEdges      = settled && candidate.Direct ? machine.SettledBackEdges : null,
				Deferral       = settled && candidate.Direct ? machine.PlanDeferral() : null,
				Writes         = settled && candidate.Direct ? machine.Writes : null,
				Sites          = settled && candidate.Direct ? machine.RefusalSites : null,
				ReadInPlace    = settled && candidate.Direct ? machine.ReadInPlace(candidate.Publications) : null,
				Ledger         = settled && candidate.Direct ? machine.Ledger : null,
			};

			machine.Plan = entry;
			entries.Add(entry);
			printed.Add(new Compiled(machine, entry, candidate.Engine, candidate.Tag));
		}

		if (valuing is not null)
		{
			var entry = new MachinePlan
			{
				Name         = MachineTag.Value.Named("Recognize"),
				Publications = [],
				Strategy     = ReadingStrategy.Jump,
				Reason       = "it reads a token again for the value of a terminal, which is done by jumps",
				Refusal      = valuingRefused,
			};

			valuing.Plan = entry;
			entries.Add(entry);
		}

		// The scanners of the seam between tokens are the lexer's, and the lexer is written with jumps
		// on every target there is so far.
		if (seamed)
			entries.Add(new MachinePlan
			{
				Name         = SeamPlanName,
				Publications = [],
				Strategy     = ReadingStrategy.Jump,
				Reason       = "it scans the seam between tokens, which the lexer does by jumps",
			});

		// One entry a machine the file writes, and no entry without one.
		if (entries.Select(static one => one.Name).Distinct(StringComparer.Ordinal).Count() != entries.Count)
			throw new InvalidOperationException("Two machines of one plan are written under one name.");

		return (new ReadingPlan(entries, refusals), printed);
	}

	/// <summary>One machine of the file as it is printed: the machine, the names it is written under, and its plan.</summary>
	/// <remarks>How it reads is the plan's; nothing that prints it decides that again.</remarks>
	sealed record Compiled(Machine Machine, MachinePlan Plan, string Engine, MachineTag Tag)
	{
		public IReadOnlyList<Publication> Publications => Plan.Publications;

		public bool Flat => Plan.Strategy == ReadingStrategy.Flat;

		public bool Direct => Plan.Strategy == ReadingStrategy.Reader;

		public bool PositionalOnly => Plan.PositionalOnly;
	}

	/// <summary>
	/// A second machine for the <c>positional</c> publications of each flat one, which reads them
	/// from a position and inside a window.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A lowered publication is compiled with the one entry a whole parse asks for: its rules were
	/// proved to need nothing more only against the end of the input. The forms the directive asked
	/// for begin anywhere and end anywhere, so they are read by a machine of their own, by methods
	/// where the rules can be and by the engine where they cannot, as they would be with no flat
	/// path at all. The flat path stays the whole parse's: asking for a position must not slow the
	/// call that reads the whole input, and what it costs is the size of the second machine, which
	/// the author asked for.
	/// </para>
	/// <para>
	/// Its entries are named for its tag (<see cref="EntryOf"/>), so they meet neither the flat
	/// methods nor a <c>find</c> of the same rule, which the flat machine enters by the plain name.
	/// </para>
	/// </remarks>
	static void AddPositionalMachines(
		RecognitionGraph graph, ResultTypes results, List<Candidate> machines, MachineSettings woven,
		bool directAllowed)
	{
		var count = machines.Count;

		for (var index = 0; index < count; index++)
		{
			var flat = machines[index];

			if (!flat.Flat)
				continue;

			var asked = flat.Publications
				.Where(static one => one.Positional && one.Kind == PublishKind.Parse)
				.ToList();

			if (asked.Count == 0)
				continue;

			var reached = new HashSet<RuleSymbol>(
				asked.SelectMany(one => Reaches(graph, one.Rule)));
			var tag     = new MachineTag(PositionalVariant, flat.Tag.Id);
			var machine = new Machine(graph, results, woven with
			{
				Only             = graph.Rules.Where(reached.Contains).ToArray(),
				Tag              = tag,
				PositionalOnly   = true,
				DeferCompilation = true,
			});

			machine.Anchor = asked[0].Rule;

			var direct = directAllowed && machine.CanDirect(asked);

			machine.CompileRules();

			var reason = "it reads the forms of a flat machine's publications that begin where they are told" + (
				direct         ? "" :
				!directAllowed ? ", and methods are not asked for" :
				machine.Refusal is var (_, refused) ? $", and it cannot be read by methods because {refused}" :
				", and it is not read by methods");

			machines.Add(new Candidate(
				machine, asked, tag.Named("Recognize"), tag, false, direct, PositionalOnly: true, Reason: reason));
		}
	}

	/// <summary>The tag variant of a machine of <see cref="AddPositionalMachines"/>.</summary>
	const string PositionalVariant = "At";

	/// <summary>
	/// The published rules, each with its own publications, in the order they were written.
	/// </summary>
	/// <remarks>
	/// A grammar that publishes nothing still gets one group, with no rule of its own and no
	/// publications: the recognizers are emitted for every rule and there is nothing to split
	/// by.
	/// </remarks>
	static List<(RuleSymbol? Rule, IReadOnlyList<Publication> Publications)> Published(
		RecognitionGraph graph)
	{
		var groups = new List<(RuleSymbol? Rule, IReadOnlyList<Publication> Publications)>();
		var byRule = new Dictionary<RuleSymbol, List<Publication>>();

		foreach (var publication in graph.Publications)
		{
			// The same rule published twice — `parse R` and `find R` — has always shared a
			// machine, entered at two states. Two *different* rules that can each reach the
			// other share one now, and for the same reason: a machine is built over what its
			// root reaches, mutual reachability makes those sets equal, and what used to
			// happen instead was the whole grammar compiled once per publication.
			//
			// The expression layer of standard SQL is what made that visible. `SearchCondition`
			// reaches `ValueExpression` through its predicates and `ValueExpression` reaches
			// back through `CASE`, so publishing both wrote 119,722 lines where one machine
			// writes 60,150 — the second entry point cost a complete second copy.
			var host = byRule.TryGetValue(publication.Rule, out var already)
				? already
				: Sharing(groups, graph, publication.Rule);

			if (host is not null)
			{
				host.Add(publication);
				byRule[publication.Rule] = host;

				continue;
			}

			var mine = new List<Publication> { publication };

			byRule[publication.Rule] = mine;
			groups.Add((publication.Rule, mine));
		}

		if (groups.Count == 0 && graph.Rules.Count > 0)
			groups.Add((null, []));

		return groups;
	}

	/// <summary>
	/// The publications a rule may join: those of a rule it can reach and which can reach
	/// it, or null where there are none.
	/// </summary>
	/// <remarks>
	/// Mutual reachability, because a machine is compiled over what its root reaches and two
	/// rules reaching each other reach the same things. A rule reached one way only is asked
	/// about later, by <see cref="Joined"/>, once the machines exist: whether it may join
	/// depends on how each of them turned out to be written.
	/// </remarks>
	/// <summary>
	/// Every machine whose root another machine reaches, folded into that one.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A machine holds every rule its root reaches, so a publication of one of those rules
	/// needs nothing of its own but an entry — and it used to get a whole machine, compiling
	/// again everything it reaches. `Expression` inside `Lambda`, `QueryExpression` inside
	/// `DirectSelect` and `Uri` inside `UriReference` were a fifth to a half of their files.
	/// </para>
	/// <para>
	/// Only where the larger machine is written the way the smaller one was, so that joining
	/// changes how neither publication is read: a lowered publication keeps its flat method,
	/// methods join methods and the engine joins the engine, and a streamed publication keeps
	/// the machine it was compiled for. Methods are asked again over both lists of
	/// publications, since what they need is worked out from the publications they serve.
	/// </para>
	/// </remarks>
	static void Joined(RecognitionGraph graph, List<Candidate> machines, bool overKinds)
	{
		for (var joined = true; joined; )
		{
			joined = false;

			for (var guest = 0; guest < machines.Count && !joined; guest++)
			{
				var smaller = machines[guest];

				if (smaller.Flat ||
					smaller.Machine.Anchor is not { } root ||
					smaller.Publications.Count == 0 ||
					smaller.Publications.Any(publication => Streams(graph, publication, overKinds)))
				{
					continue;
				}

				for (var host = 0; host < machines.Count; host++)
				{
					var larger = machines[host];

					if (host == guest ||
						larger.Flat ||
						larger.Direct != smaller.Direct ||
						larger.Machine.Anchor is not { } owner ||
						!Reaches(graph, owner).Contains(root))
					{
						continue;
					}

					var publications = larger.Publications.Concat(smaller.Publications).ToList();

					if (larger.Direct && !larger.Machine.CanDirect(publications))
					{
						// Put back what the refused question worked out.
						larger.Machine.CanDirect(larger.Publications);

						continue;
					}

					machines[host] = larger with { Publications = publications };
					machines.RemoveAt(guest);
					joined = true;

					break;
				}
			}
		}
	}

	static List<Publication>? Sharing(
		List<(RuleSymbol? Rule, IReadOnlyList<Publication> Publications)> groups,
		RecognitionGraph graph,
		RuleSymbol rule)
	{
		foreach (var (owner, publications) in groups)
			if (owner is not null && graph.Calls.Together(owner, rule))
				return (List<Publication>)publications;

		return null;
	}

	/// <summary>
	/// The value types every machine numbers against, in one order they all agree on.
	/// </summary>
	/// <remarks>
	/// A machine names a type by where it sits in this list and the parser holds one table
	/// per entry, so two machines disagreeing about the order would each be reading the
	/// other's table. Built by taking them in machine order and keeping the first sighting,
	/// which is the order a single machine produced before there was more than one.
	/// </remarks>
	static IReadOnlyList<string> ValueTables(IReadOnlyList<Candidate> machines, Machine? valuing)
	{
		var tables = new List<string>();

		foreach (var compiled in machines)
			foreach (var type in compiled.Machine.ValueTypes)
				if (!tables.Contains(type))
					tables.Add(type);

		// Last, so that adding a second read to a grammar never renumbers what the syntactic
		// machines had already agreed on.
		if (valuing is not null)
			foreach (var type in valuing.ValueTypes)
				if (!tables.Contains(type))
					tables.Add(type);

		return tables;
	}

	/// <summary>
	/// The value types the pooled parser holds a table for: those of the machines that run on it.
	/// </summary>
	/// <remarks>
	/// Every machine numbers against the file's one list (<see cref="ValueTables"/>), but a machine
	/// rendered as methods keeps its values in a store of its own and never touches the parser's
	/// tables. A lexical grammar whose syntax is all methods runs only the valuing machine on the
	/// parser, which names the few types its terminals build; a table per type of the whole file
	/// was a field, a resize and a clear on every reading of a token's value, for nothing.
	/// </remarks>
	static HashSet<string> EngineTypes(List<Compiled> machines, Machine? valuing)
	{
		var types = new HashSet<string>(StringComparer.Ordinal);

		foreach (var compiled in machines)
			if (!compiled.Flat && !compiled.Direct)
				types.UnionWith(compiled.Machine.MaterializationTypes);

		if (valuing is not null)
			types.UnionWith(valuing.MaterializationTypes);

		return types;
	}

	/// <summary>
	/// The second read: one character machine, and a way in for each terminal that builds.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The lexer says where a terminal ended; this says what it was worth. It is the rule's
	/// own character machine — the same states the unsplit parser would have run — over
	/// exactly the text of the one token, so whatever the author wrote in <c>=&gt; @(...)</c>
	/// runs with the captures it was written against.
	/// </para>
	/// <para>
	/// It is not expected to fail: the extent is known, and the lexer accepted it by this very
	/// rule. It can fail only when a check on the way reads something that changed after the
	/// token was cut (a guard over the context, say); the value then cannot be built, and the
	/// parser throws an <see cref="System.InvalidOperationException"/> naming the terminal and
	/// where it was read, rather than hand back a default the grammar never produced.
	/// </para>
	/// </remarks>
	/// <summary>
	/// The construction of a lexical rule whose value is its own text put through the
	/// author's C#, or null where reading it again is what the value needs.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A token's value is normally had by reading the token again with a machine of its
	/// own: the lexer answered with a kind and kept none of the shape inside it, and the
	/// <c>=&gt;</c> names captures that shape held. But a rule like <c>Dec : @string =
	/// t: DecRun =&gt; @(t.Replace("_", ""))</c> names one capture, and every character
	/// the rule reads is inside it — so <c>t</c> <b>is</b> the token, and the second
	/// reading answers a question already answered.
	/// </para>
	/// <para>
	/// It was not free: every integer in an expression cost a string cut, a run of the
	/// value automaton over it, a boxed result and a cast. Measured on the expression
	/// language, an operand that is a number cost about a hundred nanoseconds more than
	/// one that is a name, where the hand-written parser pays the same for both
	/// (docs/internal/next.md).
	/// </para>
	/// <para>
	/// Refused where the construction wants anything the token alone cannot answer: a
	/// supplied name, the grammar's state, a second capture, a capture of a rule rather
	/// than of text, or one character read outside the capture — <c>Hex = "0x"i &amp;
	/// t: HexRun</c> reads two, and its <c>t</c> is not its token.
	/// </para>
	/// </remarks>
	static string? Verbatim(RecognitionGraph graph, ResultTypes results, RuleSymbol rule)
	{
		var factories = FactoriesOf(graph, results, rule);

		if (factories.Count != 1 || !graph.Bodies.TryGetValue(rule, out var body))
			return null;

		var factory = factories[0];

		// Anything supplied is something the token does not say — where it was written among it, for
		// a value told so per call: the reading again is what offers it the place.
		if (graph.LocationsPerCall && graph.Located.Contains(rule))
			return null;

		if (WantsText(graph, factory) || Asks(graph, factory, "parserSpan") ||
			Asks(graph, factory, "parserInput") || Asks(graph, factory, "context") ||
			Asks(graph, factory, "parserState") || Asks(graph, factory, "parserMarks"))
		{
			return null;
		}

		if (factory.Members.Count != 1 || factory.Members[0].Rule is not null ||
			factory.Members[0].IsSequence)
		{
			return null;
		}

		Node? capture = null;

		foreach (var node in NodeWalk.Descendants(body))
			if (node is Node.Capture)
			{
				if (capture is not null)
					return null;

				capture = node;
			}

		if (capture is null)
			return null;

		// Every character the rule reads has to be inside the capture, or what the
		// capture holds is not what the token holds.
		var inside = NodeWalk.ByIdentity(NodeWalk.Descendants(capture));

		foreach (var node in NodeWalk.Descendants(body))
			if (node is Node.Literal or Node.Element or Node.External or Node.Call &&
				!inside.Contains(node))
			{
				return null;
			}

		return factory.Method;
	}

	static string Rereading(LexicalSplit lexical, Machine valuing)
	{
		var file   = new Writer(1);
		var engine = MachineTag.Value.Named("Recognize");

		// The engine first, and written last: rendering it is what decides this machine
		// needs a materializer at all, and `Extra` is where that then is.
		var body     = valuing.RenderEngine(engine);
		var scanners = valuing.RenderScanners();

		foreach (var extra in valuing.Extras())
		{
			file.Write(extra);
			file.Line();
		}

		file.Write(body);
		file.Line();

		if (scanners.Length > 0)
		{
			file.Write(scanners);
			file.Line();
		}

		if (valuing.RenderCallEnds() is { Length: > 0 } callEnds)
		{
			file.Write(callEnds);
			file.Line();
		}

		// A terminal whose value is its own text still needs that text as a string, and most
		// of them are one character — a digit. `Text_DotGram` keeps those in a table rather
		// than cutting them again (every operator of standard SQL was a fresh string before
		// it did), and a construction handed its token here would otherwise undo that for
		// every one-digit number. Written once, and only where such a terminal exists.
		if (lexical.Valued.Any(rule => Verbatim(lexical.Source, valuing.Results, rule) is not null))
		{
			file.Line("/// <summary>The strings of one character a token's own text comes to, made once each.</summary>");
			file.Line($"static readonly string[] {MachineTag.Value.Named("Letters")} = new string[128];");
			file.Line();
			file.Line("/// <summary>A token's text, and a character of it kept rather than cut again.</summary>");

			using (file.Block("static string Cut_DotGram_Value(string source, int at, int length)"))
			{
				using (file.Block("if (length == 1 && source[at] < 128)"))
				{
					file.Line("var one = source[at];");
					file.Line();
					file.Line($"return {MachineTag.Value.Named("Letters")}[one] ??= source.Substring(at, 1);");
				}

				file.Line();
				file.Line("return source.Substring(at, length);");
			}

			file.Line();
		}

		foreach (var rule in lexical.Valued)
		{
			var type = valuing.Results.QualifiedOf(rule)!;
			var read = Named("Reread", IdentifierOf(rule));

			// Where the token is the whole of what the construction can be told, there is
			// nothing to read again and the construction is called on the text itself.
			// The caller hands on what the reading again asks for (ValuingAsks, Machine.TokenOf): the context and
			// the reading, and, where locations are decided per call, whether this reading locates.
			var locates = ValuingAsks.Of(valuing).Parameters(lexical.Source.Context, locating: true);

			if (Verbatim(lexical.Source, valuing.Results, rule) is { } made)
			{
				file.Line($"/// <summary>What the text of one <c>{rule.Name}</c> token is worth.</summary>");
				file.Line("/// <remarks>The token itself: the capture spans it, so nothing about how it was read is wanted.</remarks>");
				file.Line(
					$"static {type} {Named("Value", IdentifierOf(rule))}(string source, int at, int length{locates}) => " +
					$"{made}(Cut_DotGram_Value(source, at, length));");
				file.Line();

				continue;
			}

			file.Write(valuing.RenderWrapper(rule, read, engine, whole: true));
			file.Line();

			var through = Through(lexical, valuing, rule);

			if (through is { } taken)
			{
				file.Line($"/// <summary>What the text of one <c>{rule.Name}</c> token is worth, read through <c>{taken.Rule.Name}</c> alone; where that reading stops.</summary>");
				file.Write(valuing.RenderWrapper(taken.Rule, taken.Read, engine, whole: false));
				file.Line();
			}

			file.Line($"/// <summary>What the text of one <c>{rule.Name}</c> token is worth.</summary>");
			file.Line("/// <remarks>");
			file.Line("/// Read where the token stands in the text and not over a copy of it: the span ends");
			file.Line("/// where the token ends, so the whole reading still has to consume exactly the token,");
			file.Line("/// and a position inside it is a position in the input.");

			if (through is not null)
			{
				file.Line("/// Where none of the alternatives that bind text could begin the token — the tags");
				file.Line("/// the tokenizer asked, asked again over the token — it was read whole through the");
				file.Line("/// one that binds nothing, and its value is that alternative's, handed to the");
				file.Line("/// construction alone: the alternative's first reading, as the atomic choice would");
				file.Line("/// have committed to it, and only where that reading ends where the token ends. Where");
				file.Line("/// it stops short, the rule is read as written, which commits to the same reading and");
				file.Line("/// then finds the token unfinished.");
			}

			file.Line("/// </remarks>");

			// Over the source up to the token's end, entered where the token begins. A cut-out
			// string started every position inside at zero and cost a string a token; a span
			// costs nothing and keeps the positions true. The reading stays whole: a rule's
			// first derivation may be shorter than what the lexer measured, and only reading to
			// the end of the span says it was the token that was read.
			using (file.Block($"static {type} {Named("Value", IdentifierOf(rule))}(string source, int at, int length{locates})"))
			{
				var input = valuing.Handing("source", "context", "parserReading", "parserLocating");
				var text  = "global::System.MemoryExtensions.AsSpan(source, 0, at + length)";

				file.Line($"var failure = new {FailureType} {{ Quiet = true }};");

				if (through is { } one)
				{
					file.Line($"var text    = {text};");
					file.Line();
					file.Line($"Lex_DotGram_Tag{one.Kind}(text, at, out var tagged);");
					file.Line();
					file.Line($"if (tagged == 0 && {one.Read}(text, at, ref failure, out {one.Type} through{input}) == at + length)");
					file.Then($"return {one.Method}({string.Join(", ", one.Arguments)});");

					text = "text";
				}

				file.Line();

				// The lexer read the token as this rule: a reading again that refuses it is the two readings
				// disagreeing — a guard that answers otherwise by now (GRAM5019) — and not a value to make up.
				using (file.Block($"if ({read}({text}, at, ref failure, out {type} value{input}) < 0)"))
					file.Line(
						"throw new global::System.InvalidOperationException(" +
						$"\"The {rule.Name} token read at \" + " +
						"at.ToString(global::System.Globalization.CultureInfo.InvariantCulture) + " +
						"\" was refused when read again for its value: a check in it answered otherwise by then.\");");

				file.Line();
				file.Line("return value;");
			}

			file.Line();
		}

		// What the tokenizer calls where the automaton stopped on the beginning of a terminal
		// it does not end. Entered there and not whole: how far it reads is the answer.
		foreach (var rule in Measuring(lexical))
		{
			file.Line($"/// <summary>Where a token ends whose rest <c>{rule.Name}</c> reads.</summary>");
			file.Write(valuing.RenderWrapper(rule, Named("Measure", IdentifierOf(rule)), engine, whole: false, materialize: false));
			file.Line();
		}

		return file.ToString();
	}

	/// <summary>
	/// For a terminal that binds text in some alternatives and not in the one other, how its
	/// value is read where the tags say no binding alternative could begin the token: the rule
	/// the other alternative calls, read whole as a root of its own, and the terminal's
	/// construction handed that value in the capture's place and nothing in the others'. Null
	/// where the terminal is read for its value as written.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The same fact the tokenizer rests on (TerminalInventory.Skipping): a tag that accepts no
	/// prefix of the token rules its alternative out, and the alternatives that bind nothing
	/// are held apart, so the token is one alternative's reading whole. The rule read for its
	/// value would try the binding alternatives first, fail each on its tag, and read the
	/// other inside an atomic choice, a capture and a construction — the frame of the choice
	/// paid on every token for an answer the tags already gave. Over the token alone the tags
	/// say the same: a binding alternative that matched the token would have its necessary
	/// beginning inside it.
	/// </para>
	/// <para>
	/// The rule read through is read as the atomic choice reads it: its first reading, from
	/// the token's start, with no way back into it — not whole over the token, which would
	/// let the reading give back what the choice has committed to. <c>'a'+ &amp; ('a' &amp;
	/// 'b')?</c> reads <c>aa</c> of the token <c>aab</c> and stops; the terminal, read as
	/// written, commits to that and finds the token unfinished, and the shortcut must say the
	/// same. So the reading's end is compared with the token's, and anything but the token's
	/// end sends the value to the rule as written.
	/// </para>
	/// <para>
	/// Only the plain shape, which is what a string beside a raw one is: one alternative that
	/// binds nothing, a capture of a call to a rule that builds a value, under one construction
	/// that takes its captures and nothing else — no text, span, input, context, state or
	/// accumulator — every one of them optional and single, so that <c>default</c> stands for
	/// the ones the alternative taken did not write, as the engine hands them; and nothing the
	/// shortcut leaves out placing a state mark the rule read through could see, nor the
	/// terminal told where it was written.
	/// </para>
	/// </remarks>
	static (RuleSymbol Rule, string Read, string Type, string Method, IReadOnlyList<string> Arguments, int Kind)? Through(
		LexicalSplit lexical, Machine valuing, RuleSymbol rule)
	{
		var graph        = lexical.Source;
		var continuation = lexical.Inventory.Continued.FirstOrDefault(one => one.Pattern.Rule == rule && one.Tagged is not null);

		if (continuation is not { Unbound: [Node.Capture(var capture, Node.Call(var inner, { Count: 0 }))] } ||
			valuing.Results.QualifiedOf(inner) is not { } type ||
			graph.Trivia.ContainsKey(inner) || graph.Located.Contains(rule))
			return null;

		// The terminal's own reading is what the shortcut leaves out — its wrappers, the choice, the
		// capture, the construction — and a mark placed by any of them (`with state`) would stand
		// over the rule read through, where that rule's C# may read it. Only where nothing in the
		// terminal's body, the rule called excepted, places one.
		if (graph.Bodies.TryGetValue(rule, out var body) && NodeWalk.Descendants(body).Any(static node => node is Node.Marked))
			return null;

		var factories = valuing.Results.FactoriesOf(graph, rule);

		if (factories is not [{ Accumulator: null, Located: false } factory] ||
			WantsText(graph, factory) || TakesSpan(graph, factory) ||
			Asks(graph, factory, "parserInput") || Asks(graph, factory, "context") ||
			Asks(graph, factory, "parserState") || Asks(graph, factory, "parserMarks"))
			return null;

		var arguments = new List<string>(factory.Members.Count);
		var found     = false;

		foreach (var member in factory.Members)
		{
			if (!member.IsOptional || member.IsSequence || member.Joins.Count > 0 || member.Element is not null)
				return null;

			if (member.Name == capture)
			{
				if (member.Rule != inner)
					return null;

				found = true;
				arguments.Add("through");
			}
			else
				arguments.Add("default");
		}

		if (!found)
			return null;

		return (inner, Named("RereadFor", IdentifierOf(inner), IdentifierOf(rule)), type, factory.Method, arguments, continuation.Kind);
	}

	/// <summary>The name the seam's machine is planned under (<see cref="Planned"/>).</summary>
	static string SeamPlanName => MachineTag.Seam.Named("Recognize");

	/// <summary>
	/// What stands between two tokens that the tokenizer may judge without the trivia's scanner: a test
	/// of the characters it may step over itself, and a test of the others the trivia can begin with,
	/// each over <c>ahead</c> and each null where there are none; or nothing known at all.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Both are about ASCII alone; a character past it is always the scanner's. And both lean on what
	/// the trivia begins with being known (<see cref="FirstSets.Of(Node, RecognitionGraph)"/>): where a
	/// character is not among it, the scanner reads nothing there and says nothing, so not asking it is
	/// asking it.
	/// </para>
	/// <para>
	/// <b>A blank</b> is a character the trivia reads on its own and then goes on as if it had begun
	/// after it, so that stepping over one and asking the scanner at the next place is asking it at
	/// this one (<see cref="Blanks"/>).
	/// </para>
	/// </remarks>
	internal static (string? Blanks, string? Asks)? Between(RecognitionGraph graph, RuleSymbol trivia)
	{
		if (!graph.Bodies.TryGetValue(trivia, out var body) || FirstSets.Of(body, graph) is not { Anything: false } begins)
			return null;

		var blank = Blanks(graph, body);
		var asks  = new bool[AsciiSize];

		foreach (var range in begins.Ranges)
			for (var c = (int)range.From; c <= range.To && c < AsciiSize; c++)
				asks[c] = !blank[c];

		return (Among(blank), Among(asks));

		// A set of ASCII characters as a test of `ahead`: its ranges while they are few, two words of bits past that.
		static string? Among(bool[] set)
		{
			var ranges = new List<(int From, int To)>();

			for (var c = 0; c < set.Length; c++)
			{
				if (!set[c])
					continue;

				if (ranges.Count > 0 && ranges[^1].To == c - 1)
					ranges[^1] = (ranges[^1].From, c);
				else
					ranges.Add((c, c));
			}

			if (ranges.Count == 0)
				return null;

			// One range alone needs no brackets around it; beside others it does.
			if (ranges.Count == 1 && ranges[0].From > 0 && ranges[0].From < ranges[0].To)
				return $"ahead >= {Char((char)ranges[0].From)} && ahead <= {Char((char)ranges[0].To)}";

			if (ranges.Count <= 3)
				return string.Join(" || ", ranges.Select(static range =>
					range.From == range.To ? $"ahead == {Char((char)range.From)}" :
					range.From == 0        ? $"ahead <= {Char((char)range.To)}" :
					$"(ahead >= {Char((char)range.From)} && ahead <= {Char((char)range.To)})"));

			var low  = 0UL;
			var high = 0UL;

			for (var c = 0; c < set.Length; c++)
				if (set[c] && c < 64)
					low |= 1UL << c;
				else if (set[c])
					high |= 1UL << (c - 64);

			return $"(ahead < {AsciiSize} && ((ahead < 64 ? 0x{low:X}UL : 0x{high:X}UL) >> ahead & 1) != 0)";
		}
	}

	/// <summary>The ASCII characters a trivia steps over one at a time (<see cref="Between"/>), by character.</summary>
	/// <remarks>
	/// <para>
	/// Known of one shape, and none anywhere else: the trivia is turns of a choice, however often — in
	/// braces, optional, or through rules that only name it — and some of the alternatives are a set of
	/// characters or a run of one (<c>[…]</c>, <c>[…]+</c>, a character). The others each have to read
	/// something, and none of them begins with a character of any set.
	/// </para>
	/// <para>
	/// Then, where a character of the sets stands, the others refuse at it having read nothing, and
	/// the first set that holds it reads it, and what more of its own follows if it is a run — all of
	/// them characters of the sets. So from every place of a stretch of such characters the turns
	/// arrive at its end, and go on from there as one: a reading begun inside the stretch is the
	/// reading begun at its start. That is why no set may share a character with what another
	/// alternative begins with: a run would read on over the place where a reading begun there would
	/// have taken the other alternative. And why a run is one or more and not <c>{2,}</c>, which
	/// refuses a single character that stepping over would have taken.
	/// </para>
	/// </remarks>
	static bool[] Blanks(RecognitionGraph graph, Node body)
	{
		var blank = new bool[AsciiSize];
		var seen  = new HashSet<RuleSymbol>();
		var node  = Unwrapped(body);

		// What the turns are written inside: a `?`, and whatever that is wrapped in.
		while (node is Node.Repeat(var once, 0, 1))
			node = Unwrapped(once);

		if (node is not Node.Repeat { Max: null, Min: 0 or 1 } turns)
			return blank;

		var read         = Unwrapped(turns.Body);
		var alternatives = read is Node.Choice { Selection: null } choice ? choice.Nodes : [read];
		var others       = new List<CharRange>();
		var sets         = new List<CharRange>();

		foreach (var alternative in alternatives)
		{
			var one = Unwrapped(alternative);

			if (one is Node.Repeat { Max: null, Min: 1 } run)
				one = Unwrapped(run.Body);

			switch (one)
			{
				case Node.Element { References.Count: 0 } element when FirstSets.OfElement(element) is { Anything: false } set:
					sets.AddRange(set.Ranges);

					continue;

				case Node.Literal { IgnoreCase: false, Text.Length: 1 } literal:
					sets.Add(new CharRange(literal.Text[0], literal.Text[0]));

					continue;
			}

			// Anything else has to read something, and what it may begin with has to be known.
			if (FirstSets.Nullable(alternative, graph) || FirstSets.Of(alternative, graph) is not { Anything: false } first)
				return blank;

			others.AddRange(first.Ranges);
		}

		if (FirstSets.First.Chars(sets).Overlaps(FirstSets.First.Chars(others)))
			return blank;

		foreach (var range in sets)
			for (var c = (int)range.From; c <= range.To && c < AsciiSize; c++)
				blank[c] = true;

		return blank;

		// Without its braces, and through the rules that only name it, each once.
		Node Unwrapped(Node node)
		{
			while (true)
			{
				switch (node)
				{
					case Node.Atomic(var kept):
						node = kept;

						continue;

					case Node.Call(var rule, { Count: 0 }) when graph.Bodies.TryGetValue(rule, out var named) && seen.Add(rule):
						node = named;

						continue;
				}

				return node;
			}
		}
	}

	/// <summary>
	/// Every rule the second read compiles: the terminals that build, and what they reach.
	/// </summary>
	/// <summary>
	/// A machine over the original graph, asked for the seam. Only the seam is compiled: what
	/// it costs is the scanner it renders, not the parser it could have.
	/// </summary>
	/// <remarks>
	/// Built from the trivia and everything the trivia reaches. A machine compiles every rule
	/// it is given, and a comment the trivia calls is compiled as a call wherever it is not a
	/// scanner of its own — so a machine holding the trivia alone jumped to a state nobody
	/// wrote, and the generator failed on the first grammar whose trivia called a lexeme of
	/// its own.
	/// </remarks>
	internal static Machine Seam(LexicalSplit lexical, ExpectedSets? expectedSets = null)
	{
		return new(
			lexical.Source,
			new ResultTypes(lexical.Source, "Lexical", null, lexical: true),
			new MachineSettings
			{
				Only         = [.. lexical.Trivia.SelectMany(rule => Reaches(lexical.Source, rule)).Distinct()],
				// Tagged, because everything a machine emits is named after its tag and this one
				// stands in a file another machine has already filled: without it the seam's
				// character tables collide with the syntax's, name for name.
				Tag          = MachineTag.Seam,
				ExpectedSets = expectedSets,
			})
		{
			RecordsRunOut = true,
		};
	}

	/// <summary>The rules that measure the rest of a terminal the lexer only begins, each once.</summary>
	static IReadOnlyList<RuleSymbol> Measuring(LexicalSplit lexical)
	{
		return [
		.. lexical.Inventory.Continued
			.Where(static one => one.Counted is null)
			.Select(one => MeasuredBy(lexical, one.Tail))
			.OfType<RuleSymbol>()
			.Distinct(),
	];
	}

	/// <summary>The rule a terminal's rest is measured by, or null where the host measures it.</summary>
	static RuleSymbol? MeasuredBy(LexicalSplit lexical, Node tail)
	{
		return tail is Node.Call(var rule, _) &&
		lexical.Source.Bodies.TryGetValue(rule, out var body) &&
		body is not Node.External
			? rule
			: null;
	}

	/// <summary>
	/// What the tokens a publication cuts depend on besides the string: the context, where what the tokenizer measures
	/// reads it, and the reading, where what it measures tests it. Not what the machine that measures takes — that is
	/// every parameter any of its methods takes (<see cref="ValuingAsks"/>), and a context named only where a value is
	/// built is handed to the tokenizer and read by nothing it runs.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A cutting that depends on neither is the string's, and is kept for the next reading of it; one that depends on the
	/// reading only is kept beside the reading it was cut as, which is a number of the publication's; one that depends on
	/// the context is not kept at all. Its identity would not do: the same object may say otherwise by the next reading.
	/// </para>
	/// <para>
	/// A measuring builds no value, so a construction that names the context runs only where a guard asks for the value
	/// so far; where anything measured holds both, the cutting is taken to read the context.
	/// </para>
	/// </remarks>
	static (bool Context, bool Reading) CuttingAsks(LexicalSplit? lexical)
	{
		if (lexical is null)
			return default;

		var graph   = lexical.Source;
		var context = false;
		var reading = false;
		var guarded = false;
		var built   = false;

		foreach (var rule in Reached(lexical, Measuring(lexical)))
			if (graph.Bodies.TryGetValue(rule, out var body))
				foreach (var node in NodeWalk.Reading(body, graph))
				{
					guarded |= node is Node.Guard;
					reading |= node is Node.Reading;

					if (Machine.NamesContext(graph, node))
					{
						if (node is Node.Construct)
							built = true;
						else
							context = true;
					}
				}

		return (context || built && guarded, reading);
	}

	/// <summary>
	/// What the machine that reads a terminal again over its text will ask of every call into it, worked out before it is
	/// made: the syntactic machine, made first, has to have it in scope (<see cref="ValuingAsks"/>). The same questions
	/// that machine asks itself, over the rules it reads (<c>Machine.UsesContext</c>, <c>Machine.UsesReading</c>,
	/// <c>Machine.UsesLocating</c>), and checked against its answers once it is made.
	/// </summary>
	static ValuingAsks ValuingAsksOf(LexicalSplit? lexical)
	{
		if (lexical is null)
			return default;

		var graph   = lexical.Source;
		var context = false;
		var reading = false;

		foreach (var rule in Rereads(lexical))
			if (graph.Bodies.TryGetValue(rule, out var body))
				foreach (var node in NodeWalk.Reading(body, graph))
				{
					context |= Machine.NamesContext(graph, node);
					reading |= node is Node.Reading;
				}

		return new ValuingAsks(context, reading, graph.LocationsPerCall && graph.Located.Count > 0);
	}

	/// <summary>The host's call measuring a terminal's rest, moving <c>measured</c> on.</summary>
	/// <remarks>
	/// §7.1's second row where the grammar wrote a bare <c>@M</c>, and its third where the host
	/// has an overload with a value — which the normalizer made a rule of. The value is not
	/// wanted here: the lexer asks how far, and a terminal that builds reads its value again.
	/// </remarks>

	const string Chars = "global::System.ReadOnlySpan<char>";

	/// <param name="from">Where the measuring begins, which a site marked to read something is held to.</param>
	static string HostMeasure(LexicalSplit lexical, Node tail, string from)
	{
		var (measuring, call) = tail switch
		{
			Node.External bare =>
				(bare, $"{HostCall(bare.Name, (Chars, ""), ("int", "ref"))}(text, ref measured)"),
			Node.Call(var rule, _) when lexical.Source.Bodies[rule] is Node.External valued =>
				(valued, $"{HostCall(valued.Name, (Chars, ""), ("int", "ref"), ("", "discard"))}(text, ref measured)"),
			_ => throw new InvalidOperationException($"{tail} is not measured by the host"),
		};

		return measuring.Least > 0 ? $"{call} && {HeldToMark(measuring, $"measured - {from}")}" : call;
	}

	/// <summary>
	/// The test that a recognizer whose site marks its read length (<c>@Op:+</c>) read at least that much, given what it
	/// read: true where it did, and a throw where it did not, with the same words wherever it is called.
	/// </summary>
	/// <remarks>
	/// A throw and not a refusal: the site says what the host's code does, and code that breaks it is a defect of that
	/// code, which a parse that went on as if it had not matched would hide (docs/syntax.md §7.2).
	/// </remarks>
	internal static string HeldToMark(Node.External external, string read)
	{
		return $"({read} >= {external.Least} ? true : throw new global::System.InvalidOperationException(" +
			$"\"@{external.Name} read \" + ({read}) + \" items, against its mark ':+'\"))";
	}

	static HashSet<RuleSymbol> Rereads(LexicalSplit lexical)
	{
		return Reached(lexical, lexical.Valued.Concat(Measuring(lexical)));
	}

	/// <summary>
	/// Whether a guard of a rule, or of a rule it reaches, names the grammar's context.
	/// </summary>
	static bool GuardsNameContext(LexicalSplit lexical, RuleSymbol rule)
	{
		var graph = lexical.Source;

		foreach (var reached in Reached(lexical, [rule]))
			if (graph.Bodies.TryGetValue(reached, out var body))
				foreach (var node in NodeWalk.Reading(body, graph))
					if (node is Node.Guard && Machine.NamesContext(graph, node))
						return true;

		return false;
	}

	/// <summary>The rules of the graph over characters that these reach, these among them.</summary>
	static HashSet<RuleSymbol> Reached(LexicalSplit lexical, IEnumerable<RuleSymbol> from)
	{
		var reached = new HashSet<RuleSymbol>();
		var pending = new Stack<RuleSymbol>(from);

		while (pending.Count > 0)
		{
			var rule = pending.Pop();

			if (!reached.Add(rule) || !lexical.Source.Bodies.TryGetValue(rule, out var body))
				continue;

			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Call(var called, _))
					pending.Push(called);
		}

		return reached;
	}

	/// <summary>Every rule a published one reaches, its own trivia included.</summary>
	/// <remarks>
	/// The trivia matters and is easy to miss: a `parse` compiles the rule wrapped in it
	/// (<c>Machine.BodyOf</c>), so whatever the trivia calls belongs to that machine as much
	/// as the body does. A machine built without it would jump to a state nobody wrote.
	/// </remarks>
	static HashSet<RuleSymbol> Reaches(RecognitionGraph graph, RuleSymbol? root)
	{
		return graph.Reaches(root);
	}

	/// <summary>A buffer's class without the trace hook that calls the engine's, for a file with no engine.</summary>
	static string WithoutEngineTrace(string buffered)
	{
		var from = buffered.IndexOf("[global::System.Diagnostics.Conditional(\"DOTGRAM_STEPS\")]", StringComparison.Ordinal);
		var to   = buffered.IndexOf("// The end of the trace hook", StringComparison.Ordinal);

		return from < 0 || to < from ? buffered : buffered.Remove(from, to - from);
	}

	/// <summary>
	/// Whether a parse of text in memory reads quietly first and records only on reading a
	/// refusal again (Q7.2).
	/// </summary>
	/// <remarks>
	/// <para>
	/// A second reading has to begin where the first began. A grammar with a context hands the
	/// reading an object its guards and constructions write into, so it reads quietly first only
	/// where that object can be put back — a <c>Mark()</c> and a <c>Rollback</c> of what it
	/// returns, found on its type (GRAM5013, §7.7) — and keeps one recording reading otherwise.
	/// </para>
	/// <para>
	/// A recovering grammar hands its <c>recover</c> factories what the failure recorded
	/// while the parse goes on, so a quiet reading would hand them nothing. A stream, a buffer
	/// and a <c>yield</c> are not asked: their publications are written elsewhere and keep
	/// recording.
	/// </para>
	/// </remarks>
	static bool ReadsQuietlyFirst(RecognitionGraph graph)
	{
		return (graph.Context is null || graph.ContextRewinds) && graph.Recoveries.Count == 0;
	}

	/// <summary>
	/// Whether the failure carries where a reading's value began past the trivia it started on,
	/// and so whether a reading that begins where it is told writes it down (§6.3).
	/// </summary>
	/// <remarks>
	/// Only a <c>parse</c> publication's positional forms read it, so a grammar without one has
	/// no field to write into: the entry still reads the trivia, and says nothing about where it
	/// ended. The field and every write to it ask this one question, so that neither is ever
	/// emitted without the other.
	/// </remarks>
	internal static bool RecordsBegan(RecognitionGraph graph, bool overKinds)
	{
		return graph.Trivia.Count > 0 && !overKinds &&
			graph.Publications.Any(one => one.Kind == PublishKind.Parse);
	}

	/// <summary>
	/// Whether the failure carries where a whole reading's value ended, before the trivia after
	/// it: some machine's whole entry writes down where the rule began and ended — for a rule whose
	/// value is its extent in every machine (<c>Machine.TrimsWhole</c>), and for one that builds its
	/// value from its extent, or whose guard reads it, in the engine, which reads the rule in place of
	/// its call (<c>Machine.SpansWhole</c>, <c>Machine.GuardsWhole</c>).
	/// </summary>
	static bool RecordsEnded(List<Compiled> machines)
	{
		return machines.Exists(static compiled => compiled.Publications.Any(publication =>
			publication.Kind == PublishKind.Parse &&
			(compiled.Machine.TrimsWhole(publication.Rule) ||
				(!compiled.Direct && !compiled.Flat || compiled.Machine.BufferedInput) &&
				(compiled.Machine.SpansWhole(publication.Rule) || compiled.Machine.GuardsWhole(publication.Rule)))));
	}

	/// <summary>
	/// Whether a whole reading of <paramref name="publication"/> cuts its value from between the
	/// trivia on either side rather than from the whole input: the value is the rule's extent,
	/// and the trivia is not part of it (§6). The question <c>Machine.TrimsWhole</c> asks of
	/// the rule, asked of the publication.
	/// </summary>
	static bool TrimsWhole(RecognitionGraph graph, Publication publication, bool overKinds)
	{
		return !overKinds && publication.Kind == PublishKind.Parse &&
			graph.Trivia.ContainsKey(publication.Rule) &&
			!graph.Types.ContainsKey(publication.Rule) && graph.Results[publication.Rule].Count == 0;
	}

	/// <summary>Whether a recovery sits inside anything <paramref name="only"/> reaches.</summary>
	/// <remarks>
	/// Recoveries are keyed by node, so the reachable rules' bodies are walked for one.
	/// A null <paramref name="only"/> is the single-machine case, where reachable means
	/// the whole graph.
	/// </remarks>
	static bool RecoversWithin(RecognitionGraph graph, IReadOnlyCollection<RuleSymbol>? only)
	{
		if (graph.Recoveries.Count == 0)
			return false;

		if (only is null)
			return true;

		foreach (var rule in only)
		{
			if (graph.Bodies.TryGetValue(rule, out var body) &&
				NodeWalk.Descendants(body).Any(graph.Recoveries.ContainsKey))
				return true;

			if (graph.Trivia.TryGetValue(rule, out var trivia) &&
				NodeWalk.Descendants(trivia).Any(graph.Recoveries.ContainsKey))
				return true;
		}

		return false;
	}

	/// <summary>Whether anything <paramref name="only"/> reaches climbs precedence.</summary>
	static bool ClimbsWithin(RecognitionGraph graph, IReadOnlyCollection<RuleSymbol>? only)
	{
		return only is null
			? graph.Climbing.Count > 0
			: graph.Climbing.Keys.Any(only.Contains);
	}

	/// <summary>
	/// A rule's name as one C# identifier, unique across the grammar.
	/// </summary>
	/// <remarks>
	/// The short name is not unique and is not meant to be — shadowing is what a namespace
	/// is for, so a grammar with a <c>trivia</c> per namespace is the ordinary case rather
	/// than a clash. The namespaces a rule is declared in are prefixed to tell them apart,
	/// named rather than numbered so that a reader of the generated code can still see
	/// which rule a method came from. The built-in rules' namespace is not an identifier
	/// and is left off: its names are fixed, and a grammar that shadows one of them takes
	/// the name with it.
	/// </remarks>
	internal static string IdentifierOf(RuleSymbol rule)
	{
		// The rule that stands for a value-returning external recognizer is named after it (`@Count`),
		// which is no identifier. It is written with a digit first instead, which no rule of the
		// author's can begin with, so that it cannot be the identifier of one: `Rec_DotGram_0Count`.
		if (rule.Name.StartsWith("@", StringComparison.Ordinal))
		{
			var external = new System.Text.StringBuilder("0");

			foreach (var one in rule.Name.Substring(1))
				external.Append(char.IsLetterOrDigit(one) ? one : '_');

			return external.ToString();
		}

		var name = rule.Name;

		for (var ns = rule.Namespace; ns is { Name.Length: > 0 }; ns = ns.Parent)
			if (IsIdentifier(ns.Name))
				name = ns.Name + "_" + name;

		return name;
	}

	static bool IsIdentifier(string name)
	{
		foreach (var c in name)
			if (!char.IsLetterOrDigit(c) && c != '_')
				return false;

		return true;
	}

	/// <summary>The recognizer that also insists the input ended — what `parse` calls.</summary>
	static string WholeOf(RuleSymbol rule)
	{
		return Named("RecWhole", IdentifierOf(rule));
	}

	/// <summary>
	/// What a machine's reader is entered by for a rule: the rule's walk, or the walk that also insists the
	/// input ended. A machine over buffered input is one per publication, and two may read one rule over
	/// one input type, so its entries carry its tag; every other keeps the plain name its callers use.
	/// </summary>
	internal static string EntryOf(RuleSymbol rule, bool whole, MachineTag tag)
	{
		if (tag.Variant.StartsWith("Buf", StringComparison.Ordinal) ||
			tag.Variant == PositionalVariant)
			return tag.Of(whole ? "RecWhole" : "Rec", IdentifierOf(rule));

		return whole ? WholeOf(rule) : MethodOf(rule);
	}

	/// <summary>A name a streamed parse of a rule reads by: a stage, a probe of what follows one, its trivia, its sync.</summary>
	static string WholeOf(RuleSymbol rule, string kind, int? stage = null)
	{
		return Named(kind + stage?.ToString(System.Globalization.CultureInfo.InvariantCulture), IdentifierOf(rule));
	}

	internal static string Test(Node.Element element, Func<IReadOnlyList<CharRange>, string?>? tabulate = null)
	{
		var tests = new List<string>();

		// A class of any width is one test when it is read from a table, and the caller
		// that can declare one says so by handing the means to. Only where there is
		// nothing else in the element: a Unicode category is not in the table, and an
		// inversion is about what the table does not hold.
		if (tabulate is not null &&
			element is { IsNegated: false, Categories.Count: 0, References.Count: 0 } &&
			tabulate(element.Ranges) is { } table)
		{
			return table;
		}

		foreach (var range in element.Ranges)
			tests.Add(range.IsSingle
				? $"c == {Char(range.From)}"
				: $"(c >= {Char(range.From)} && c <= {Char(range.To)})");

		// `\p{Lu}` is the regular-expression spelling; the enum member is
		// UppercaseLetter. `\p{L}` is not one category but five, and every category an
		// element names is one mask over the enum's values — one test, a lookup in that
		// mask's bits (CategoryTests), and never a question to the runtime's tables.
		var categories = new List<string>();

		foreach (var category in element.Categories)
			foreach (var name in UnicodeCategories.Expand(category))
				if (!categories.Contains(name))
					categories.Add(name);

		var mask = 0;

		foreach (var name in categories)
			mask |= 1 << (int)Enum.Parse(typeof(System.Globalization.UnicodeCategory), name);

		if (categories.Count > 0)
		{
			tests.Add($"{CategoryTest(mask)}(c)");
			Ambient.Current.Emission?.CategoryMasks.Add(mask);
		}

		// §7.1's element predicate: `bool M(char c)` asks the same question about one item
		// that a range does, so it joins the set as one more test. Written as the grammar
		// wrote it — the grammar's own `@using` directives are in the file, which is what
		// they are there for — rather than qualified, which nothing here could do.
		foreach (var reference in element.References)
			if (reference is HostSymbol predicate)
				tests.Add($"{HostCall(predicate.Name, ("char", ""))}(c)");

		// An empty set admits nothing, and its complement admits everything. Said as
		// constants rather than as `!(false)`, so the caller can drop the test — and with
		// it the character it would otherwise read and never look at.
		if (tests.Count == 0)
			return element.IsNegated ? "true" : "false";

		var test  = string.Join(" || ", tests);
		var whole = element.IsNegated ? $"!({test})" : $"({test})";

		// A category is a call and two loads, taken once for every character of every name
		// a grammar reads, and nearly every one of them is ASCII. Below 128 the answer is the
		// class's own table, written from the same Unicode table as the bits; above it the
		// category's test.
		if (tabulate is null || element.Categories.Count == 0 || element.References.Count > 0)
			return whole;

		var low = Ascii(element, mask);

		if (low.Count == 0)
			return $"(c >= {AsciiSize} && {whole})";

		if (low.Count == 1 && low[0].From == '\0' && low[0].To == AsciiSize - 1)
			return $"(c < {AsciiSize} || {whole})";

		var reached = tabulate(low) is { } named
			? named
			: string.Join(" || ", low.Select(static one => one.IsSingle
				? $"c == {Char(one.From)}"
				: $"(c >= {Char(one.From)} && c <= {Char(one.To)})"));

		return $"(c < {AsciiSize} ? {reached} : {whole})";
	}

	/// <summary>How far up a class naming a category is answered from its own table rather than from the category's bits.</summary>
	/// <remarks>
	/// ASCII, where a keyword's neighbour and nearly every character of a name is. Both answers
	/// are the generator's Unicode table (<see cref="UnicodeCategories"/>), so where the line
	/// is drawn changes how fast a character is answered and never what the answer is.
	/// </remarks>
	internal const int AsciiSize = 128;

	/// <summary>What the test of a mask of categories is called, and its bits after it.</summary>
	const string CategoryPrefix = "Categories_DotGram_";

	/// <summary>The method that tests a character against the categories <paramref name="mask"/> holds, a bit per <c>UnicodeCategory</c>.</summary>
	static string CategoryTest(int mask)
	{
		return CategoryPrefix + mask.ToString("X", System.Globalization.CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// The name of a method of the generated class that calls the author's <paramref name="method"/> with
	/// parameters of these types, and whose own parameters cannot hide it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A reader names its parameters and locals <c>text</c>, <c>p</c>, <c>value</c>, <c>failure</c> and so
	/// on, and a method of the author's with one of those names, written as a call inside it, would be
	/// found as the local and not as the method (CS0149). The call is made from a method whose
	/// parameters end in <c>_DotGram</c>, which is a name nothing of the author's has: what it calls
	/// is found by the compiler as it would have been — in the class, around it, in what it derives
	/// from or imports — and the overload is the one the arguments choose.
	/// </para>
	/// <para>
	/// A mode of <c>discard</c> is a parameter the author's method has and the reader does not want:
	/// it is not a parameter of the wrapper, and is passed as <c>out _</c>.
	/// </para>
	/// </remarks>
	/// <summary>
	/// Where the place past the last token is written: the position the cutting stopped at, in the
	/// slot after the last token's. The arrays are pooled and sized from a guess, so that slot held
	/// nothing in a fresh buffer and a start of an earlier, longer parse in a reused one, and a run of
	/// no tokens after the last one (a <c>SourceSpan</c> of none, a recovery's position) read it.
	/// </summary>
	const string Past = "tokens.Grow(count); tokens.Starts[count] = p;";

	internal static string HostCall(string method, params (string Type, string Mode)[] parameters)
	{
		if (Ambient.Current.Emission is not { } scope)
			return method;

		var calls = scope.HostCalls;
		var keys  = scope.HostCallKeys;

		var key = method + "(" + string.Join(", ", parameters.Select(static one => one.Mode + " " + one.Type)) + ")";

		if (keys.TryGetValue(key, out var known))
			return known;

		var bare = new System.Text.StringBuilder();

		foreach (var one in method)
			bare.Append(char.IsLetterOrDigit(one) ? one : '_');

		var name = Named("Host" + keys.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), bare.ToString());

		var written = new List<string>();
		var passed  = new List<string>();
		var index   = 0;

		foreach (var (type, mode) in parameters)
		{
			if (mode == "discard")
			{
				passed.Add("out _");

				continue;
			}

			var local = "argument" + index++ + "_DotGram";

			written.Add((mode.Length > 0 ? mode + " " : "") + type + " " + local);
			passed.Add((mode.Length > 0 ? mode + " " : "") + local);
		}

		var file = new Writer(1);

		file.Line("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");

		using (file.Block($"static bool {name}({string.Join(", ", written)})"))
			file.Line($"return {method}({string.Join(", ", passed)});");

		keys[key]   = name;
		calls[name] = file.ToString();

		return name;
	}

	/// <summary>
	/// The test and the bits of every mask of categories in <paramref name="masks"/>, in the order of
	/// their masks; empty where there is none.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A category is what the generator's table says, Unicode <see cref="UnicodeCategories.UnicodeVersion"/>
	/// (<see cref="UnicodeCategories"/>), and the parser carries the answer rather than asking
	/// <c>CharUnicodeInfo</c>: the runtime's tables are its own Unicode version, 8.0 on .NET Framework
	/// and a later one with each .NET, so the same parser read the same character differently by the
	/// runtime it ran on, and the analysis, which had read the generator's runtime, could route a
	/// character away from an alternative the test then accepted.
	/// </para>
	/// <para>
	/// One set of bits a mask, not a table of categories: a grammar names a handful of masks — an
	/// identifier's start and its part — and the bits of one are about two kilobytes where a byte a
	/// category would be seventeen. Two levels over the plane: the code unit's high byte picks one of
	/// the distinct blocks of 256 bits, and its low byte the bit. A span over a literal, which the
	/// compiler lowers to the assembly's own data at the floor too, so reading it is neither a field
	/// load nor an allocation. Written for the masks a test was written of.
	/// </para>
	/// </remarks>
	static string CategoryTests(SortedSet<int>? masks)
	{
		if (masks is null || masks.Count == 0)
			return "";

		var file = new Writer(0);

		foreach (var mask in masks)
		{
			var name  = CategoryTest(mask);
			var names = new List<string>();

			for (var category = 0; category < 32; category++)
				if ((mask & 1 << category) != 0)
					names.Add(UnicodeCategories.Abbreviation((System.Globalization.UnicodeCategory)category));

			// Comments and not documentation, which a generated file keeps for public members only.
			file.Line($"// Whether a character is {string.Join(", ", names)} in Unicode {UnicodeCategories.UnicodeVersion}: its high byte picks one of");
			file.Line("// the blocks of 256 bits after the 256 bytes that number them, its low byte the bit.");
			file.Line("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");

			using (file.Block($"static bool {name}(char c)"))
			{
				file.Line($"var bits = {name}_Bits;");
				file.Line();
				file.Line("return (bits[256 + (bits[c >> 8] << 5) + ((c & 0xFF) >> 3)] & (1 << (c & 7))) != 0;");
			}

			file.Line();
			file.Line($"static global::System.ReadOnlySpan<byte> {name}_Bits => new byte[]");
			file.Line("{");

			using (file.Indent())
				foreach (var line in CategoryBits(mask))
					file.Line(line);

			file.Line("};");
			file.Line();
		}

		return file.ToString();
	}

	/// <summary>The lines of a mask's bits: the index, sixteen high bytes a line, then a line a block.</summary>
	/// <remarks>Decimal and unspaced, as the class tables are: a parser's source is read by its compiler far more often than by anyone.</remarks>
	static List<string> CategoryBits(int mask)
	{
		var index  = new byte[256];
		var blocks = new List<byte[]>();
		var seen   = new Dictionary<string, int>(StringComparer.Ordinal);

		for (var high = 0; high < 256; high++)
		{
			var block = new byte[32];

			for (var low = 0; low < 256; low++)
				if ((1 << (int)UnicodeCategories.Of((char)(high << 8 | low)) & mask) != 0)
					block[low >> 3] |= (byte)(1 << (low & 7));

			var key = Convert.ToBase64String(block);

			if (!seen.TryGetValue(key, out var number))
			{
				number = blocks.Count;
				seen.Add(key, number);
				blocks.Add(block);
			}

			index[high] = (byte)number;
		}

		var lines = new List<string>();

		for (var high = 0; high < 256; high += 16)
			lines.Add(string.Join(",", index.Skip(high).Take(16).Select(static one => one.ToString(System.Globalization.CultureInfo.InvariantCulture))) + ",");

		foreach (var block in blocks)
			lines.Add(string.Join(",", block.Select(static one => one.ToString(System.Globalization.CultureInfo.InvariantCulture))) + ",");

		return lines;
	}

	/// <summary>The characters below <see cref="AsciiSize"/> an element admits, as ranges.</summary>
	/// <param name="mask">The element's categories, as a bit per <c>UnicodeCategory</c>.</param>
	static IReadOnlyList<CharRange> Ascii(Node.Element element, int mask)
	{
		var found = new List<CharRange>();
		var from  = -1;

		for (var c = 0; c <= AsciiSize; c++)
		{
			var takes = c < AsciiSize && Admits(element, mask, (char)c);

			if (takes && from < 0)
				from = c;
			else if (!takes && from >= 0)
			{
				found.Add(new CharRange((char)from, (char)(c - 1)));
				from = -1;
			}
		}

		return found;
	}

	/// <summary>Whether an element with no C# predicate in it admits a character, by the generator's Unicode table.</summary>
	static bool Admits(Node.Element element, int mask, char c)
	{
		var takes  = false;
		var ranges = element.Ranges;

		// By index: asked for each of the 128 characters of every element written, and a
		// `foreach` over the interface makes an enumerator each time.
		for (var i = 0; i < ranges.Count; i++)
			if (c >= ranges[i].From && c <= ranges[i].To)
			{
				takes = true;
				break;
			}

		if (!takes && mask != 0)
			takes = (1 << (int)UnicodeCategories.Of(c) & mask) != 0;

		return takes != element.IsNegated;
	}

	/// <summary>
	/// The test that <paramref name="read"/> is not a character a literal's
	/// <paramref name="value"/> reads: itself, or where the literal ignores case, the characters
	/// <see cref="CaseFold"/> names.
	/// </summary>
	/// <remarks>
	/// Written as the characters themselves rather than folded at run time, so that what a
	/// parser accepts is decided here, once, and not by the casing tables of whatever runtime
	/// it runs on. An ASCII letter is one test: its two cases differ in the one bit that
	/// <c>| 0x20</c> sets, and no other character sets it to the same value.
	/// </remarks>
	internal static string Differs(string read, char value, bool ignoreCase)
	{
		if (!ignoreCase)
			return $"{read} != {Char(value)}";

		if (CaseFold.AsciiLetter(value) is { } letter)
			return $"({read} | 0x20) != {Char(letter)}";

		var cases = CaseFold.Of(value);

		return cases.Count == 1
			? $"{read} != {Char(value)}"
			: $"({string.Join(" && ", cases.Select(one => $"{read} != {Char(one)}"))})";
	}

	/// <summary>
	/// The test that <paramref name="span"/>, as long as the ASCII <paramref name="value"/>, differs
	/// from it ignoring case: <see cref="Differs"/> for each character, over one slice.
	/// </summary>
	/// <remarks>
	/// Not the runtime's ordinal ignore-case comparison, whose folding on .NET Framework and Mono
	/// may pair a character beyond ASCII with an ASCII one; this is the rule of <see cref="Differs"/>
	/// on every runtime. The slice is bound once, so the characters are read without a bounds
	/// check each, and the first that differs ends the test. <paramref name="name"/> is the slice's
	/// local, which scopes over the statement it is in and so must not be one an enclosing
	/// statement of the same method has taken.
	/// </remarks>
	internal static string FoldedDiffers(string span, string value, string name)
	{
		return $"{span} is var {name} && (" +
			string.Join(" || ", value.Select((one, i) => Differs($"{name}[{i}]", one, true))) + ")";
	}

	/// <summary>The test that <paramref name="read"/> is one; <see cref="Differs"/> turned round.</summary>
	internal static string Agrees(string read, char value, bool ignoreCase)
	{
		if (!ignoreCase)
			return $"{read} == {Char(value)}";

		if (CaseFold.AsciiLetter(value) is { } letter)
			return $"({read} | 0x20) == {Char(letter)}";

		var cases = CaseFold.Of(value);

		return cases.Count == 1
			? $"{read} == {Char(value)}"
			: $"({string.Join(" || ", cases.Select(one => $"{read} == {Char(one)}"))})";
	}

	/// <summary>
	/// A char as a C# character literal.
	/// </summary>
	/// <remarks>
	/// Everything outside plain printable ASCII goes out as <c>\uXXXX</c>. Putting the
	/// character itself into the file would work for most of them and produce a source
	/// file with a raw control character in it for the rest — and the emitted text is
	/// read by people, not only by a compiler.
	/// </remarks>
	internal static string Char(char value)
	{
		return _chars[value] ??= Spelled(value);
	}

	/// <summary>Each character's literal, written the first time it is asked for.</summary>
	/// <remarks>
	/// Every test of every character a machine makes spells one, and building the string again
	/// each time was two gigabytes of what generating the SQL parsers allocated. Two threads
	/// missing one slot spell the same literal, and whichever lands is kept.
	/// </remarks>
	static readonly string?[] _chars = new string?[char.MaxValue + 1];

	static string Spelled(char value)
	{
		return value switch
		{
			'\'' => @"'\''",
			'\\' => @"'\\'",
			>= ' ' and <= '~' => $"'{value}'",
			'\0' => @"'\0'",
			'\a' => @"'\a'",
			'\b' => @"'\b'",
			'\f' => @"'\f'",
			'\n' => @"'\n'",
			'\r' => @"'\r'",
			'\t' => @"'\t'",
			'\v' => @"'\v'",
			_ => $@"'\u{(int)value:X4}'",
		};
	}
}
