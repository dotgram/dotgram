using System;

using DotGram.Grammar.Binding;
using DotGram.Grammar.Parsing;

namespace DotGram.Grammar.Model;

/// <summary>
/// Lowers the bound syntax tree into a recognition graph and folds what can be folded.
/// </summary>
/// <remarks>
/// <para>
/// Folding is allowed only where it provably cannot change meaning. Adjacent literals
/// merge because concatenation is what a sequence of them already means; adjacent
/// single-item alternatives merge into one set because a set matches exactly one item,
/// so their order among themselves cannot matter.
/// </para>
/// <para>
/// What is not done is reordering. Roc's macro moved every single-character
/// alternative ahead of the rest, which turns <c>"ab" | 'a'</c> into <c>'a' | "ab"</c>
/// and makes the second unreachable. Here only an adjacent run is merged, so nothing
/// crosses anything else.
/// </para>
/// <para>
/// Lowering walks the located tree and matches on the shape it carries. Both are to
/// hand at once, which is the point of keeping them apart: the deep patterns below
/// read as shapes, while a diagnostic still has a node to point at.
/// </para>
/// </remarks>
sealed partial class GrammarNormalizer
{
	public const string NullableRepetition  = "GRAM4001";
	public const string LeftRecursion       = "GRAM4002";
	public const string TriviaNotNullable   = "GRAM4003";
	public const string UnsupportedElement  = "GRAM4005";
	public const string UnbuiltCapture      = "GRAM4006";
	public const string CaptureTypeMismatch = "GRAM4007";
	public const string UnbuiltConstruction = "GRAM4008";
	public const string UnbuiltBinding      = "GRAM4009";
	public const string UnbuiltRecovery     = "GRAM4010";
	public const string UnbuiltRuleType     = "GRAM4011";
	public const string ReservedCaptureName = "GRAM4012";
	public const string UnbuiltCall         = "GRAM4013";
	public const string AmbiguousExternal   = "GRAM4015";
	public const string SharedPrefix        = "GRAM4016";

	/// <summary>
	/// A call whose value may be absent (<c>: @T?</c>) joins an array whose elements may not be, which skips it where it
	/// is null (Information).
	/// </summary>
	public const string AbsentElement       = "GRAM4067";

	/// <summary>
	/// Two rules whose <c>with</c> sites reach each other, which has no order to be
	/// specialized in.
	/// </summary>
	public const string CircularWith        = "GRAM4017";

	/// <summary>
	/// A <c>with</c> expression inside an instance of a parameterized rule made only while
	/// another substitution was specialized, after every <c>with</c> was put in order.
	/// </summary>
	public const string LateWith            = "GRAM4036";

	/// <summary>A call to <c>Std.Nested</c> whose arguments a counter cannot tell apart.</summary>
	public const string NestedNeedsLiterals = "GRAM4037";

	/// <summary>
	/// A repetition marked <c>recover</c> inside a lookahead, which its rule plans no recovery
	/// for.
	/// </summary>
	public const string RecoveryInLookahead = "GRAM4038";

	/// <summary>
	/// A repetition marked <c>recover</c> in a rule the lexer reads, once the grammar is cut in two,
	/// which reads it as a plain repetition.
	/// </summary>
	public const string RecoveryInToken     = "GRAM4044";

	/// <summary>
	/// An argument of a call into a namespace with a header, written outside that namespace,
	/// that names a rule the header rebinds.
	/// </summary>
	public const string HeaderBoundArgument = "GRAM4040";

	/// <summary>
	/// A <c>with</c> expression inside an argument of a parameterized rule.
	/// </summary>
	public const string WithInArgument      = "GRAM4041";

	/// <summary>
	/// A rule whose value would be told where it was written, and is a <c>Nullable</c> of a struct,
	/// which has no property to write it on.
	/// </summary>
	public const string LocatedStruct       = "GRAM4046";

	/// <summary>A rule nothing reaches, so nothing it says is ever read.</summary>
	public const string UnusedRule          = "GRAM4018";

	/// <summary>
	/// A strength on an alternative of a climbing rule whose operand it cannot reach: the call of
	/// the rule the alternative may end with is inside an optional, a choice or a repetition.
	/// </summary>
	public const string UnreachedStrength   = "GRAM4042";

	/// <summary><c>word</c> in a grammar that never said what continues a word.</summary>
	public const string WordWithoutBoundary = "GRAM4019";

	/// <summary>A `when … is …` where deleting an alternative would mean nothing.</summary>
	public const string ConditionOutOfPlace = "GRAM4020";

	/// <summary>A `when … is …` whose sides are not two listable sets of strings.</summary>
	public const string UndecidedCondition  = "GRAM4021";

	/// <summary>A rule every alternative of which a condition ruled out of this parser.</summary>
	public const string EmptyAfterConditions = "GRAM4022";

	/// <summary>More readings of one grammar than a parser's number can tell apart.</summary>
	public const string TooManyReadings = "GRAM4023";

	/// <summary>A `when` that leaves different C# behind in different readings.</summary>
	public const string ReadingsDisagree = "GRAM4024";

	/// <summary>A bare <c>@Name</c> the parser cannot call as a recognizer.</summary>
	public const string UnresolvedExternal = "GRAM4025";

	public const string UnsafeYield = "GRAM4027";
	public const string PublicationTypeMismatch = "GRAM4028";

	/// <summary>A mark placed, or the marks asked for, in a grammar that declares no <c>state</c>.</summary>
	public const string MarkWithoutState = "GRAM4029";

	/// <summary>
	/// <c>positional parse</c> in a grammar that names <c>eos</c>: no position of the caller's can
	/// stand in the segments joined, which only the parser makes.
	/// </summary>
	public const string PositionalOverSegments = "GRAM4055";

	/// <summary>
	/// A construction whose value cannot be the type it builds: a capture handed back as a rule's value
	/// of another type, a grammar's type built with the wrong number or kinds of values, or a rule's
	/// type named for a construction that has none of its own.
	/// </summary>
	public const string ConstructionTypeMismatch = "GRAM4056";

	/// <summary>
	/// What a rule begins with did not settle: working it out came back to a state it had been in
	/// (<c>FirstSets.ByRule</c>), so the grammar is refused rather than compiled from an answer
	/// that is not one.
	/// </summary>
	public const string FirstSetUnsettled = "GRAM4057";

	/// <summary>
	/// C# in a rule — a guard, a switch's selector, a construction, a mark — naming a parameter that
	/// stands for a piece of grammar rather than a value.
	/// </summary>
	public const string RecognizerInHostCode = "GRAM4058";

	/// <summary>A supplied name in C# that is not handed it: the input to a <c>when</c>, a mark to a <c>when</c>, a rejected element's to a <c>=&gt;</c>; or one used as a method, a type or a variable, where it is reserved.</summary>
	public const string SuppliedNameNotHere = "GRAM4053";

	/// <summary>A mark whose value names a capture of its own alternative.</summary>
	public const string MarkNamesCapture = "GRAM4030";

	/// <summary>A guard in a fold step names another step's name for the value so far, not its own.</summary>
	public const string GuardNamesOtherAccumulator = "GRAM4031";

	/// <summary>A step of a left-recursive rule with no <c>=&gt;</c> that captures.</summary>
	public const string UnbuiltFoldCapture = "GRAM4039";

	/// <summary>Whether a refused input is read again over a context put back as it was, or read once.</summary>
	public const string ContextRestored = "GRAM5013";

	readonly GrammarModel                                      _model;
	readonly Dictionary<RuleSymbol, Node>                      _bodies      = [];
	readonly Dictionary<RuleSymbol, bool>                      _nullable    = [];
	readonly Dictionary<RuleSymbol, IReadOnlyList<ResultMember>> _results   = [];
	readonly Dictionary<RuleSymbol, string>                    _types       = [];
	readonly List<GramDiagnostic>                              _diagnostics = [];
	readonly List<GramDiagnostic>                              _whenSound   = [];
	readonly List<RuleSymbol>                                  _rules       = [];

	/// <summary>
	/// The language the parser is generated in: asked how the types a grammar names are spelled,
	/// which names a host fragment uses — never read here — and everything only the host can
	/// answer. Where it cannot read fragments, every question about one answers conservatively.
	/// </summary>
	readonly ITargetLanguage _language;

	/// <summary>The target language's name, for what is said of the code a grammar hands over.</summary>
	string HostLanguage => _language.Wording.Name;

	GrammarNormalizer(GrammarModel model, ITargetLanguage language)
	{
		_model    = model;
		_language = language;

		_ruleIsNullable = rule => _nullable.TryGetValue(rule, out var nullable) && nullable;
		_boundBodies    = BoundBodies;
	}

	/// <param name="model">The grammar as it was bound.</param>
	/// <param name="language">
	/// The language the parser is generated in, which reads the host fragments and answers for the
	/// host itself.
	/// </param>
	/// <param name="positionalFollow">
	/// What <see cref="RecognitionGraph.PositionalFollow"/> says: whether a <c>parse</c> is
	/// analysed as also read from a position. Normalization itself does not read it.
	/// </param>
	/// <param name="positionalSplit">
	/// What <see cref="RecognitionGraph.PositionalSplit"/> says. Normalization does not read it either.
	/// </param>
	/// <param name="collapse">
	/// Whether a call to a rule that only forwards another's value becomes the choice it forwards
	/// (<see cref="CollapseTransparent"/>). Always, but for a test that holds a trace build's frames
	/// of the forwarding rules to a parser that calls them as written.
	/// </param>
	/// <param name="settle">
	/// Whether a rule that ends in a run giving characters back gets a copy that does not, for the
	/// calls where nothing could take them (<see cref="SettleRunTails"/>). Asked by the compiler for a
	/// grammar read over characters where its options settle (the editor's do not, since the copies
	/// change only the parser printed); not by a question about the graph itself.
	/// </param>
	/// <param name="behind">What <see cref="RecognitionGraph.NarrowsBehind"/> says.</param>
	public static RecognitionGraph NormalizeIn(
		GrammarModel model, ITargetLanguage language,
		bool positionalFollow = false, bool positionalSplit = false, bool collapse = true, bool settle = false,
		bool behind = true)
	{
		if (model is null)
			throw new ArgumentNullException(nameof(model));

		if (language is null)
			throw new ArgumentNullException(nameof(language));

		// The type an alias names is what the host is asked about, as in the binder.
		var normalizer = new GrammarNormalizer(model, language.WithAliases(Aliases(model.Root)))
		{
			_segmented        = NamesEndOfSegment(model),
			_positionalFollow = positionalFollow,
			_positionalSplit  = positionalSplit,
			_behind           = behind,
		};

		normalizer.Collect(model.Root);
		PhaseMetrics.Begin("LowerAll");
		normalizer.LowerAll();
		PhaseMetrics.End();

		// Right after lowering, for the same reason as the checks below: it asks about the rules as
		// the author declared them, before a specialization or a clone is made of any.
		PhaseMetrics.Begin("CheckSpacedLexemes");
		normalizer.CheckSpacedLexemes();
		PhaseMetrics.End();

		// Straight after lowering: whether every route to a reference bound its text is a
		// question about the routes the author wrote, and every pass below may reshape them.
		PhaseMetrics.Begin("CheckBoundTexts");
		normalizer.CheckBoundTexts();
		PhaseMetrics.End();

		// And for the same reason, whether a `recover` sits where no recovery is planned for it: a
		// pass that rebuilds a repetition may leave it without the recovery it had.
		PhaseMetrics.Begin("CheckLookaheadRecoveries");
		normalizer.CheckLookaheadRecoveries();
		PhaseMetrics.End();

		// Here and not with the other checks, which run at the end: this one asks what the
		// author wrote, and by the end several passes have rewritten the calls it would be
		// reading. A specialization clones a rule and leaves the original reachable only
		// through a publication; `CollapseTransparent` replaces a call to a rule that only
		// forwards with what it forwarded, and the rule it emptied is then reached by
		// nothing. Neither is anything an author did, and neither is worth reporting.
		PhaseMetrics.Begin("CheckUnused");
		normalizer.CheckUnused();
		PhaseMetrics.End();

		// All three before RewriteLeftRecursion(), for the reason already there — a
		// clone's self-call must resolve to the clone before left-recursion rewriting
		// runs. Expression-scoped `with` and `namespace (...)` go in one dependency order:
		// a `with` a namespace reaches before that namespace, which must see the mutation
		// already applied, and a `with` around a call into a namespace after it, since it
		// composes on top of the header. A publication's own `with` goes last, since it is
		// the more locally written and composes on top of whatever the namespace already
		// did to the rule it publishes.
		PhaseMetrics.Begin("SpecializeWithSitesAndNamespaces");
		normalizer.SpecializeWithSitesAndNamespaces();
		PhaseMetrics.End();
		PhaseMetrics.Begin("SpecializePublicationWith");
		normalizer.SpecializePublicationWith();
		PhaseMetrics.End();
		PhaseMetrics.Begin("RefuseLateWith");
		normalizer.RefuseLateWith();
		PhaseMetrics.End();
		PhaseMetrics.Begin("RefuseNestedPairs");
		normalizer.RefuseNestedPairs();
		PhaseMetrics.End();

		// After all three substitutions, so that what a condition reads is what this parser
		// will be, and before anything rewrites the shape of a rule.
		PhaseMetrics.Begin("DecideIntersections");
		normalizer.DecideIntersections();
		PhaseMetrics.End();

		// Group factories need their contextual type before recursion introduces its
		// own nested constructions, which remain part of the enclosing fold.
		PhaseMetrics.Begin("ComputeTypes");
		normalizer.ComputeTypes();
		PhaseMetrics.End();
		PhaseMetrics.Begin("LowerGroupValues");
		normalizer.LowerGroupValues();
		PhaseMetrics.End();

		// A rule that comes back to itself past a prefix that may stand is split as written, before its value is decided: the
		// rules it is split into are decided as any rule is (GrammarNormalizer.Guarded.cs).
		// Before the guarded left recursion is split, which asks whether every alternative builds a value: in a rule whose
		// value may be absent, an alternative beside a `=>` that yields nothing yields null.
		PhaseMetrics.Begin("RealiseAbsentAlternatives");
		normalizer.RealiseAbsentAlternatives();
		PhaseMetrics.End();
		PhaseMetrics.Begin("RewriteGuardedLeftRecursion");
		normalizer.RewriteGuardedLeftRecursion();
		PhaseMetrics.End();

		// Once every type is known, and the groups that build a value have become rules: one decision per rule, before
		// anything rewrites a body (GrammarNormalizer.RuleValues.cs). A span, an operand and a construction are written
		// before the left-recursive rules are rewritten, which makes a fold of the construction on each alternative.
		PhaseMetrics.Begin("CheckLookaheadCaptures");
		normalizer.CheckLookaheadCaptures();
		PhaseMetrics.End();
		PhaseMetrics.Begin("DecideValues");
		normalizer.DecideValues();
		PhaseMetrics.End();
		PhaseMetrics.Begin("RefuseUnfoldedTypedCaptures");
		normalizer.RefuseUnfoldedTypedCaptures();
		PhaseMetrics.End();
		PhaseMetrics.Begin("RealiseBeforeRecursion");
		normalizer.RealiseBeforeRecursion();
		PhaseMetrics.End();
		PhaseMetrics.Begin("RewriteLeftRecursion");
		normalizer.RewriteLeftRecursion();
		PhaseMetrics.End();
		PhaseMetrics.Begin("ComputeNullability");
		normalizer.ComputeNullability();
		PhaseMetrics.End();

		// After the types, for the same reason as the two passes below it feeds: a
		// whole-body value-returning external recognizer is §4.1 case 3's pass-through
		// applied to a producer ComputeTypes never sees (its Declaration is null).
		PhaseMetrics.Begin("ProduceFromExternals");
		normalizer.ProduceFromExternals();
		PhaseMetrics.End();

		// After the types and before the results: it reads what each rule's type is and
		// writes captures the results are then computed from (§4.1 case 2).
		PhaseMetrics.Begin("CollectSequences");
		normalizer.CollectSequences();
		PhaseMetrics.End();

		// After the types and before the results, the same as the sequence rewrite above: it writes captures that the
		// results are then computed from (§4.1's string).
		PhaseMetrics.Begin("RealiseJoins");
		normalizer.RealiseJoins();
		PhaseMetrics.End();
		PhaseMetrics.Begin("SpellSpans");
		normalizer.SpellSpans();
		PhaseMetrics.End();

		// After the types — valuedness is what tells a collected thing from the inside
		// of a lexeme — and after the sequence captures exist, so the implicit capture
		// of a collection is inside the seam it gets here.
		PhaseMetrics.Begin("SpaceLists");
		normalizer.SpaceLists();
		PhaseMetrics.End();

		// After the seams are all in, because this takes some of them back out: §4.5 weaves
		// trivia into the rules that trivia is made of, which is a rule woven with itself
		// and says nothing (GrammarNormalizer.Trivia.cs).
		PhaseMetrics.Begin("UnweaveTrivia");
		normalizer.UnweaveTrivia();
		PhaseMetrics.End();

		// Before the results are computed from the captures, so that they are computed
		// from the hoisted shape: a capture repeated is recorded once, around the loop,
		// wherever the join of the turns is the extent of the repetition.
		PhaseMetrics.Begin("HoistTextCaptures");
		normalizer.HoistTextCaptures();
		PhaseMetrics.End();

		// After the pass-throughs exist and before the results are computed from the
		// captures: a call to a rule that only forwards becomes the choice it forwarded.
		// What the forwarding rule said about its refusal is handed on first, as a builder:
		// the collapse itself only changes the shape (D14).
		PhaseMetrics.Begin("SaysThroughForwarders");
		normalizer.SaysThroughForwarders();
		PhaseMetrics.End();

		if (collapse)
		{
			PhaseMetrics.Begin("CollapseTransparent");
			normalizer.CollapseTransparent();
			PhaseMetrics.End();
		}

		PhaseMetrics.Begin("ComputeResults");
		normalizer.ComputeResults();
		PhaseMetrics.End();

		// After the results: what a rebinding's replacement must be compatible with is the
		// result each rule was just worked out to have.
		PhaseMetrics.Begin("CheckRebindingReplacements");
		normalizer.CheckRebindingReplacements();
		PhaseMetrics.End();

		// After the results and the constructors, which are what a value is held to: whether what a
		// construction hands back can be the type it is declared to give.
		PhaseMetrics.Begin("CheckNamedTypes");
		normalizer.CheckNamedTypes();
		PhaseMetrics.End();
		PhaseMetrics.Begin("CheckConstructionTypes");
		normalizer.CheckConstructionTypes();
		PhaseMetrics.End();
		PhaseMetrics.Begin("CheckConstructorArguments");
		normalizer.CheckConstructorArguments();
		PhaseMetrics.End();
		PhaseMetrics.Begin("CheckRecognizersInHostCode");
		normalizer.CheckRecognizersInHostCode();
		PhaseMetrics.End();

		PhaseMetrics.Begin("Check");
		normalizer.Check();
		PhaseMetrics.End();
		PhaseMetrics.Begin("CheckSegmentedText");
		normalizer.CheckSegmentedText();
		PhaseMetrics.End();

		// After the checks, which read the grammar as it was written, and before the fold, which
		// then sees each turn begin past the seam, as every analysis after it does: the same
		// reading, with the seam no longer read at a turn's head and read again after it.
		PhaseMetrics.Begin("HoistSeams");
		normalizer.HoistSeams();
		PhaseMetrics.End();

		// After the checks, because the grammar is checked as it was written and the fold
		// makes a shape the author may not: a construction after a head shared with its
		// neighbours. Before the two below, which only read what binding recorded.
		PhaseMetrics.Begin("Factor");
		normalizer.Factor();
		PhaseMetrics.End();

		// What the fold declined to share, said once it has run: the fold changes the shape and
		// says nothing, and what it could not do is a check on the graph it leaves (D14).
		PhaseMetrics.Begin("ReportDeclines");
		normalizer.ReportDeclines();
		PhaseMetrics.End();

		// Last, and reading only what binding recorded: which contract each grammar in the
		// composition declared, and whether one type can be seen through all of them.
		PhaseMetrics.Begin("ReconcileContexts");
		normalizer.ReconcileContexts();
		PhaseMetrics.End();
		PhaseMetrics.Begin("ReconcileState");
		normalizer.ReconcileState();
		PhaseMetrics.End();
		PhaseMetrics.Begin("DecideRewind");
		normalizer.DecideRewind();
		PhaseMetrics.End();

		// Last of all, because what it drops is what nothing else left a way to.
		PhaseMetrics.Begin("CheckPublicationTypes");
		normalizer.CheckPublicationTypes();
		PhaseMetrics.End();
		PhaseMetrics.Begin("LowerYieldPublications");
		normalizer.LowerYieldPublications();
		PhaseMetrics.End();

		// After everything that rewrites a body, so that what it lifts is final and every instance
		// is lifted on its own; it only moves a node into a rule of its own.
		PhaseMetrics.Begin("LiftNestedRecoveries");
		normalizer.LiftNestedRecoveries();
		PhaseMetrics.End();
		PhaseMetrics.Begin("LiftTabledSyncs");
		normalizer.LiftTabledSyncs();
		PhaseMetrics.End();

		// After every pass that rewrites or makes a rule, so that a copy is made of the body as it is
		// emitted; before pruning, which drops a rule every call of which went to its copy.
		if (settle)
		{
			PhaseMetrics.Begin("SettleRunTails");
			normalizer.SettleRunTails();
			PhaseMetrics.End();
		}

		PhaseMetrics.Begin("Prune");
		normalizer.Prune();
		PhaseMetrics.End();

		// After pruning, because a rule nothing reaches is never emitted, and a mark in one
		// breaks nothing.
		PhaseMetrics.Begin("CheckMarksHaveState");
		normalizer.CheckMarksHaveState();
		PhaseMetrics.End();
		PhaseMetrics.Begin("CheckSuppliedNamesAreHandedOver");
		normalizer.CheckSuppliedNamesAreHandedOver();
		PhaseMetrics.End();

		PhaseMetrics.Begin("Graph");

		var located = Locating(normalizer, Imports(model.Root));

		// Last, so that every check above said what the author named: a grammar that names `eos`
		// publishes its forms over text under names of their own, read through those over segments.
		if (normalizer._segmented)
		{
			foreach (var publication in normalizer._publications)
				if (publication.Positional)
					normalizer.Report(
						PositionalOverSegments,
						$"'{publication.MethodName}' cannot be read from a position: the grammar names " +
						"'eos', so it reads a sequence of segments joined, and only the parser joins " +
						"them. Drop 'positional'.",
						publication.PositionalAt >= 0
							? new Location(publication.PositionalAt, "positional".Length)
							: publication.At);

			normalizer._publications =
			[
				.. normalizer._publications.Select(
					static publication => publication with { Joined = true, Positional = false }),
			];
		}

		normalizer.CheckLocatedAreNotNullable(located, Imports(model.Root));

		var graph = new RecognitionGraph(
			normalizer._rules,
			normalizer._bodies,
			normalizer._nullable,
			normalizer._results,
			normalizer._types,
			Imports(model.Root),
			normalizer._publications,
			normalizer._diagnostics)
		{
			Language   = normalizer._language,
			HostAliases = Aliases(model.Root),
			Folds      = normalizer._folds,
			NamedTypes = [.. normalizer._namedTypes.Values.Where(normalizer.HasGeneratedType).Distinct()],
			OwnText    = normalizer._ownText,
			Made       = normalizer._made,
			Trivia     = normalizer._trivia,
			Recoveries = normalizer._recoveries,
			StandingRefused = normalizer._standingRefused,
			SplitFrom  = normalizer._splitFrom,
			SplitWritten = normalizer._splitWritten,
			StandingKept = normalizer._standingKept,
			Lifted     = normalizer._lifted
				.Where(pair => normalizer._rules.Contains(pair.Key))
				.ToDictionary(pair => pair.Key, pair => pair.Value),
			Says       = normalizer._says,
			Forwarded  = normalizer._forwarded,
			Climbing   = normalizer._climbing,
			Powers     = normalizer._powers,
			Ceilings   = normalizer._ceilings,
			Externals  = normalizer._externals.ToDictionary(pair => pair.Value, pair => pair.Key),
			Context    = RecognitionGraph.Written(normalizer._context ?? model.Context),
			State      = (normalizer._state ?? model.State)?.Name,
			ContextRewinds = normalizer._rewinds,
			FreeNames  = FreeNames(normalizer._bodies.Values, normalizer._recoveries.Values, language),
			WhenSound  = normalizer._whenSound,
			Located    = located,
			Segmented  = normalizer._segmented,

			// The declared types the host vouches for as classes, for the one cast the emitter writes by kind.
			ReferenceTypes = ReferenceTypes(normalizer, model.Root, Imports(model.Root)),

			// The declared types that can be nothing already, which are made optional as they are.
			OptionalTypes = OptionalTypes(normalizer, model.Root, Imports(model.Root)),

			// The declared types written to be absent, `@T?`.
			AbsentTypes = normalizer._absent,

			// Those a sequence gathers beside the class itself.
			AbsentKeptWithClass = normalizer._absentKeptWithClass,

			Settled    = normalizer._settledFrom
				.Where(pair => normalizer._rules.Contains(pair.Key))
				.ToDictionary(pair => pair.Key, pair => pair.Value),
			SettledNodes = normalizer._settledNodes,
			SettledRuns  = [.. normalizer._settledFrom
				.Where(pair => normalizer._rules.Contains(pair.Key) && normalizer._settledRuns.Contains(pair.Key))
				.Select(static pair => pair.Value)
				.OrderBy(static rule => rule.Declaration?.At.Position ?? 0)],

			// Not read here: carried for FollowSets, which every later stage asks.
			PositionalFollow = positionalFollow,
			PositionalSplit  = positionalFollow && positionalSplit,
			NarrowsBehind    = behind,
		};

		PhaseMetrics.End();

		return graph;
	}

	/// <summary>
	/// A rule whose value is told where it was written does not build a <c>Nullable</c> of a struct
	/// (<see cref="LocatedStruct"/>).
	/// </summary>
	/// <remarks>
	/// The interface's property is written on the value the reader has just made, and a
	/// <c>Nullable</c> has no such property to write: the call did not compile where every rule is
	/// located, and where the door decides per call the value was boxed, told, and handed back
	/// without it. A struct itself is allowed to be one of these: it is told through a copy, so
	/// it keeps something only if it holds it by reference, and one that derives where it was
	/// written from its parts loses nothing.
	/// </remarks>
	void CheckLocatedAreNotNullable(
		IReadOnlyCollection<RuleSymbol> located, IReadOnlyList<string> imports)
	{
		foreach (var rule in located)
		{
			if (rule.Declaration is not { } declaration || !_types.TryGetValue(rule, out var type))
				continue;

			// Optional by the language's own notation, or by what the host says the name is: a class
			// of the grammar's own may be called Nullable.
			if (_language.OptionalElementOf(type) is null &&
				!(_language.HasHost &&
					_language.IsOptionalAsWritten(type, declaration.Type is { IsHost: true } written ? written.Definition : null, imports)))
				continue;

			Report(
				LocatedStruct,
				$"'{declaration.Name}' builds a '{type}', which is told where it was written (LocationType), and a " +
				$"{_language.Wording.OptionalWrapper} cannot be: its value is a copy of the struct, so the location would be written on a copy or " +
				"not at all. Build the struct itself, make the type a class or a record class, or keep it out of the " +
				"located rules (docs/syntax.md §6.8).",
				declaration.At);
		}
	}

	/// <summary>The rules whose value can be told where it was written.</summary>
	/// <remarks>
	/// <para>
	/// Which values those are is the target language's to say (<see cref="ITargetLanguage.IsLocated"/>):
	/// in C#, the host names an interface — <c>[Gram(…, LocationType = typeof(ISqlSpan))]</c> — and every
	/// rule whose value is assignable to it is one of these.
	/// </para>
	/// <para>
	/// Nothing is asked of a grammar whose host asked for no locations, which is most of them: a
	/// recognizer wants no positions, and a set that stays empty compiles to what it always did.
	/// </para>
	/// </remarks>
	static IReadOnlyCollection<RuleSymbol> Locating(GrammarNormalizer normalizer, IReadOnlyList<string> imports)
	{
		var language = normalizer._language;

		if (!language.LocationsRequested || !language.HasHost)
			return [];

		var located = new HashSet<RuleSymbol>();

		foreach (var rule in normalizer._rules)
			if (!normalizer._publications.Any(publication => publication.YieldRecovery && publication.Rule == rule) &&
				normalizer._types.TryGetValue(rule, out var type) && language.IsLocated(type, imports))
				located.Add(rule);

		return located;
	}

	/// <summary>
	/// The declared types the host knows to be classes rather than structs, by the spelling
	/// <see cref="RecognitionGraph.Types"/> carries (<see cref="ITargetLanguage.IsReferenceType"/>).
	/// </summary>
	/// <remarks>
	/// <para>
	/// A type the grammar wrote is asked bare and then under each import, and answered by the
	/// first spelling that names a type at all — the way C# binds the name in the generated file.
	/// A struct nested in the host is what a bare <c>Node</c> means there, even beside a
	/// <c>using</c> of a namespace with a class <c>Node</c>; taking the first spelling that is a
	/// class instead dropped the struct's cast and the parser did not compile. Whether a spelling
	/// exists is asked by its generic definition, as the binder asks it — the question the
	/// collector already foresees for every C# type a declaration writes, bare and under each
	/// import (<c>Questions.Of</c>).
	/// </para>
	/// <para>
	/// Any other spelling — an external recognizer's value type as the host spelled it, the
	/// <c>SourceSpan</c> nested in the generated class — was not written in the grammar, so no
	/// question about whether it exists was foreseen; it is answered as before, by whichever
	/// spelling is a class. An array spelling is not asked about — the emitter knows one for a
	/// class by its brackets — and a type nothing answers for is left out, which keeps the cast
	/// a struct would need.
	/// </para>
	/// </remarks>
	static IReadOnlyCollection<string> ReferenceTypes(
		GrammarNormalizer normalizer, GrammarNamespace root, IReadOnlyList<string> imports)
	{
		var references = new HashSet<string>(StringComparer.Ordinal);
		var language   = normalizer._language;

		if (!language.HasHost)
			return references;

		var written = WrittenTypes(root);
		var asked   = new HashSet<string>(StringComparer.Ordinal);

		foreach (var type in normalizer._types.Values)
		{
			if (language.IsSequence(type) || !asked.Add(type))
				continue;

			if (language.IsReferenceAsWritten(type, written.TryGetValue(type, out var definition) ? definition : null, imports))
				references.Add(type);
		}

		return references;
	}

	/// <summary>
	/// The declared types that can already be nothing — <c>T?</c>, or the framework's
	/// <c>Nullable&lt;T&gt;</c> however it is spelled — by the spelling <see cref="RecognitionGraph.Types"/>
	/// carries: a member or a local of one that may be absent is declared as the type itself.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The emitter made a value optional by writing <c>?</c> after its type, and a rule typed
	/// <c>: @Nullable&lt;int&gt;</c> captured on some paths only was declared <c>Nullable&lt;int&gt;?</c>,
	/// which C# refuses (CS0453): a nullable value type cannot be made nullable again.
	/// </para>
	/// <para>
	/// Asked of the host the way <see cref="CheckLocatedAreNotNullable"/> asks, since a class of the
	/// grammar's own may be called <c>Nullable</c>; a resolver that cannot see the host answers by the
	/// spelling (<see cref="CSharp.ISymbolResolver.IsNullable"/>).
	/// </para>
	/// </remarks>
	static IReadOnlyCollection<string> OptionalTypes(
		GrammarNormalizer normalizer, GrammarNamespace root, IReadOnlyList<string> imports)
	{
		var optional = new HashSet<string>(StringComparer.Ordinal);
		var language = normalizer._language;

		if (!language.HasHost)
			return optional;

		var written = WrittenTypes(root);

		foreach (var type in normalizer._types.Values)
		{
			if (language.IsSequence(type) || optional.Contains(type))
				continue;

			if (language.OptionalElementOf(type) is not null ||
				language.IsOptionalAsWritten(type, written.TryGetValue(type, out var definition) ? definition : null, imports))
				optional.Add(type);
		}

		return optional;
	}

	/// <summary>Each type a declaration wrote, by its spelling, with the definition it is looked for by.</summary>
	static Dictionary<string, string> WrittenTypes(GrammarNamespace root)
	{
		var written = new Dictionary<string, string>(StringComparer.Ordinal);

		Written(root);

		return written;

		void Written(GrammarNamespace ns)
		{
			foreach (var rule in ns.Rules.Values)
			{
				if (rule.Declaration is not { } declaration)
					continue;

				if (declaration.Type is { IsHost: true } type)
					written[type.Name] = type.Definition;

				foreach (var parameter in declaration.Params)
					if (parameter.Type is { IsHost: true } given)
						written[given.Name] = given.Definition;
			}

			foreach (var nested in ns.Nested)
				Written(nested);
		}
	}

	/// <summary>
	/// Which names each embedded expression uses, keyed by the expression itself.
	/// </summary>
	/// <remarks>
	/// <para>
	/// By text and not by node, which is what makes it immune to the rebuilds everything
	/// else here has to be careful about: two guards spelled the same use the same names,
	/// so a clone, a splice or a specialization needs no transfer at all. Built at the end
	/// of normalization, when every substitution has already happened and the text a node
	/// holds is the text that will be emitted.
	/// </para>
	/// <para>
	/// An expression the language cannot read is left out rather than recorded as using
	/// nothing, so a reader can tell "asks for none of them" from "could not be asked".
	/// </para>
	/// </remarks>
	static IReadOnlyDictionary<string, IReadOnlyCollection<string>> FreeNames(
		IEnumerable<Node> bodies, IEnumerable<Recovery> recoveries, ITargetLanguage language)
	{
		var names = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);

		if (!language.ReadsFragments)
			return names;

		foreach (var body in bodies)
			foreach (var node in NodeWalk.Descendants(body))
			{
				var text = node switch
				{
					Node.Guard(var condition)                                  => condition,
					Node.Construct(_, Construction.Expression(var built, _))   => built,
					Node.Marked(_, var mark)                                   => mark,
					_                                                          => null,
				};

				if (text is not null && !names.ContainsKey(text) && language.NamesUsed(text) is { } free)
					names[text] = free;
			}

		// A recovery's factory is no node of a body, and is asked for the same names.
		foreach (var recovery in recoveries)
			if (recovery.Factory is { } factory && !names.ContainsKey(factory) && language.NamesUsed(factory) is { } asked)
				names[factory] = asked;

		return names;
	}

	void Report(string id, string message, Location at)
	{
		var diagnostic = new GramDiagnostic(id, message, at.Position, at.Length, GramSeverity.Error);

		// Once: a rule and the copies a specialization made of it say the same thing at the
		// same place, and the author wrote it once.
		if (!_diagnostics.Contains(diagnostic))
			_diagnostics.Add(diagnostic);
	}

	/// <summary>The same, for a grammar that is correct and will be slower than it reads.</summary>
	/// <summary>Said only where the grammar is otherwise sound (<c>WhenSound</c>).</summary>
	void Remark(string id, string message, Location at)
	{
		_whenSound.Add(new GramDiagnostic(id, message, at.Position, at.Length, GramSeverity.Warning));
	}

	void Warn(string id, string message, Location at)
	{
		_diagnostics.Add(new GramDiagnostic(id, message, at.Position, at.Length, GramSeverity.Warning));
	}

	// ── Nullability and the checks that need it ──────────────────────────────────

	/// <summary>
	/// Whether a rule can match without consuming anything. Reached by fixpoint, since
	/// rules call one another.
	/// </summary>
	void ComputeNullability()
	{
		SeedBuiltIns(_model.Root);

		foreach (var rule in _rules)
			_nullable[rule] = false;

		for (var changed = true; changed; )
		{
			changed = false;

			foreach (var rule in _rules)
			{
				// A Std.Nested refused for its arguments (GRAM4037) is taken to read something, as
				// the pair it stands for does: an empty `open` is the one mistake, and is told once.
				if (_refusedPairs.Contains(rule))
					continue;

				var nullable = IsNullable(_bodies[rule]);

				if (nullable != _nullable[rule])
				{
					_nullable[rule] = nullable;
					changed         = true;
				}
			}
		}
	}

	/// <summary>
	/// Built-in rules have no body to compute from, so their nullability is stated:
	/// `none`, `eof` and the default `trivia` consume nothing, `any` and `eol` consume.
	/// </summary>
	void SeedBuiltIns(GrammarNamespace ns)
	{
		for (var outer = ns; outer is not null; outer = outer.Parent)
			foreach (var rule in outer.Rules.Values)
				if (rule.IsBuiltIn)
					_nullable[rule] = rule.Name is "none" or "eof" or "trivia" or "wordboundary";
	}

	/// <summary>
	/// Whether a node can match without consuming anything, asked of the one place that
	/// knows the shapes — with the answer for a call taken from the estimate this fixed
	/// point is still refining, and the answer for a reference from what its binding's
	/// bodies can match.
	/// </summary>
	bool IsNullable(Node node)
	{
		return FirstSets.Nullable(node, _ruleIsNullable, _boundBodies);
	}

	readonly Func<RuleSymbol, bool> _ruleIsNullable;

	readonly Func<TextBinding, IEnumerable<Node>> _boundBodies;

	/// <summary>The bodies a binding is bound to, in the rules as they stand now.</summary>
	/// <remarks>
	/// Looked for first in the rule that declared it, where every binding lowering made
	/// stands; a copy made for another rule still names the rule it was copied from, and is
	/// found by looking through every rule. Asked only where a reference or a length is met,
	/// so a grammar that binds nothing never pays for it.
	/// </remarks>
	IEnumerable<Node> BoundBodies(TextBinding binding)
	{
		var found = new List<Node>();

		if (_bodies.TryGetValue(binding.Rule, out var own))
			Collect(own);

		if (found.Count == 0)
			foreach (var body in _bodies.Values)
				Collect(body);

		return found;

		void Collect(Node body)
		{
			foreach (var node in NodeWalk.Descendants(body))
				if (node is Node.Bind(var bound, var held, _) && ReferenceEquals(bound, binding))
					found.Add(held);
		}
	}

	// ── Results ──────────────────────────────────────────────────────────────────

	/// <summary>
	/// What each rule's value is made of. A rule that captures nothing has no members and
	/// keeps the value it always had — the text it matched.
	/// </summary>
	// ── Left recursion (§4.3) ────────────────────────────────────────────────────

	readonly Dictionary<RuleSymbol, Fold> _folds  = [];
	readonly Dictionary<RuleSymbol, Node> _trivia = [];

	/// <summary>
	/// Turns a left-recursive rule into a base and a loop of tails.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>R = left: R &amp; op &amp; right | base</c> becomes <c>base &amp; (op &amp;
	/// right)*</c>. The leading self-call is what makes an alternative recursive and what
	/// the rewrite removes; <c>left</c> stops being a capture and becomes the value built
	/// so far, which the alternative's own <c>=&gt;</c> receives.
	/// </para>
	/// <para>
	/// The loop is an ordinary repetition, so backtracking, forgetting and everything
	/// else apply to it unchanged. What is different is only that a capture under it is
	/// consumed by the fold on the same iteration that wrote it, so it is a value rather
	/// than a sequence.
	/// </para>
	/// </remarks>
	void RewriteLeftRecursion()
	{
		// The forwarders are worked out once and kept while no body changes, rather than for every
		// rule: worked out per rule, a chain of forwarders was resolved once for each rule of it.
		_forwarders = null;

		foreach (var rule in _rules)
		{
			// An indirect recursion whose intermediaries only forward is made direct
			// first, so the one rewrite below is the one rewrite it always was
			// (GrammarNormalizer.Recursion.cs).
			var alternatives = Unfolded(rule, Alternatives(_bodies[rule]));
			var bases        = new List<Node>();
			var tails        = new List<Node>();
			var accumulators = new Dictionary<Node, string>(NodeIdentity.Instance);

			// A step is read as a loop of its own, once per operator, so a binding in it is
			// refused whichever way the rule is rewritten below — and so is a binding around the
			// leading call itself, which the rewrite never reads on its own.
			foreach (var alternative in alternatives)
				if (BoundHead(alternative, rule) is { } head)
					RefuseBoundHead(rule, head);
				else if (Tail(alternative, rule) is var (step, _))
					RefuseFoldStep(rule, step);

			// A string or an array without '=>' is its seed and its steps, read as a loop: the value so far is what the
			// steps add to, and a step's call of the rule itself is the value so far, so there is nothing to fold.
			if (_ruleValues.TryGetValue(rule, out var value) && value.Source is ValueSource.Joined or ValueSource.Collected &&
				Looped(rule, alternatives) is { } looped)
			{
				_bodies[rule] = looped;
				_forwarders   = null;

				continue;
			}

			// And a step that captures, where no alternative builds: there is no fold to hand
			// the capture to (§4.3). A rule whose value its type builds was held to this before that
			// value was written on its alternatives (RefuseUnfoldedTypedCaptures).
			if (!TypeBuilds(value) && !NodeWalk.Descendants(alternatives).Any(static one => one is Node.Construct))
				foreach (var alternative in alternatives)
					if (BoundHead(alternative, rule) is null && Tail(alternative, rule) is var (step, accumulator))
						RefuseUnbuiltFoldCapture(rule, step, accumulator);

			// A rule that states its own strengths is climbed rather than folded: the same
			// loop over the same tails, entered on a comparison instead of unconditionally.
			if (RewriteBindingPowers(rule, alternatives))
			{
				_forwarders = null;

				continue;
			}

			var ambiguous = false;

			foreach (var alternative in alternatives)
				if (Tail(alternative, rule) is var (tail, accumulator))
				{
					// Recursive on both sides. The leading call is the accumulator and the
					// trailing one would take everything to the right, so what is written
					// left-associative would parse right-associative — §4.3 refuses it
					// rather than answer differently from how it reads.
					if (EndsWith(tail, rule))
					{
						Report(
							LeftRecursion,
							$"An alternative of '{rule.Name}' is recursive on both sides. Ordered choice cannot " +
							"settle which way it groups: the trailing call would take everything to the right. " +
							"Write the operands at the next level of precedence down (docs/syntax.md §4.3).",
							rule.Declaration!.At);

						ambiguous = true;
					}

					tails.Add(tail);
					accumulators[tail] = accumulator;
				}
				else
				{
					bases.Add(alternative);
				}

			if (tails.Count == 0 || ambiguous)
				continue;

			if (bases.Count == 0)
			{
				Report(
					LeftRecursion,
					$"Every alternative of '{rule.Name}' is left-recursive, so there is nothing to start from.",
					rule.Declaration!.At);

				continue;
			}

			// A rule a split made past a prefix that stood is read in the order chosen for it (GrammarNormalizer.Guarded.cs).
			var steps = tails.Count == 1 ? tails[0] : new Node.Choice(tails);
			var loop  = _standing.Contains(rule) ? StandingLoop(steps) : new Node.Repeat(steps, 0, null);

			_bodies[rule] = new Node.Sequence(
				[bases.Count == 1 ? bases[0] : new Node.Choice(bases), loop]);
			_forwarders   = null;

			_folds[rule] = new Fold(loop, accumulators);
		}

		_forwarders = null;
	}

	/// <summary>
	/// A left-recursive rule as its seeds and the loop over its steps, each step's leading call of the rule taken off; null
	/// for a rule that is not left-recursive, or one whose alternatives all are.
	/// </summary>
	static Node? Looped(RuleSymbol rule, IReadOnlyList<Node> alternatives)
	{
		var bases = new List<Node>();
		var tails = new List<Node>();

		foreach (var alternative in alternatives)
			if (Tail(alternative, rule) is var (tail, _) && !EndsWith(tail, rule))
				tails.Add(tail);
			else
				bases.Add(alternative);

		if (tails.Count == 0 || bases.Count == 0)
			return null;

		return new Node.Sequence(
		[
			bases.Count == 1 ? bases[0] : new Node.Choice(bases),
			new Node.Repeat(tails.Count == 1 ? tails[0] : new Node.Choice(tails), 0, null),
		]);
	}

	/// <summary>
	/// A step that captures, in a left-recursive rule whose value its type builds — the one call of the type, or the
	/// construction its names fill — and that writes no '=>' (§4.3): refused as in a rule that builds nothing.
	/// </summary>
	/// <remarks>
	/// Asked of the body as the author wrote it, before that value is written on each alternative: the construction written
	/// there is no fold, and the captures it brings, the leading call's included, are not the author's. Taken for a fold,
	/// it built the rule and dropped every step's capture without a word.
	/// </remarks>
	void RefuseUnfoldedTypedCaptures()
	{
		_forwarders = null;

		foreach (var rule in _rules)
		{
			if (!_ruleValues.TryGetValue(rule, out var value) || !TypeBuilds(value) || !_bodies.TryGetValue(rule, out var body))
				continue;

			// Through the rules that only forward, as the rewrite will read it; the body itself is left as it is, for the value
			// to be written on first.
			var alternatives = Unfolded(rule, Alternatives(body));

			_bodies[rule] = body;

			foreach (var alternative in alternatives)
				if (BoundHead(alternative, rule) is null && Tail(alternative, rule) is var (step, accumulator))
					RefuseUnbuiltFoldCapture(rule, step, accumulator);
		}

		_forwarders = null;
	}

	/// <summary>Whether a rule's value is built from its type rather than a '=>' (§4.1): the call of the type, or its names.</summary>
	static bool TypeBuilds(RuleValue? value)
	{
		return value is { Source: ValueSource.Operand or ValueSource.Constructed };
	}

	/// <summary>The forwarders as the bodies stand, while <see cref="RewriteLeftRecursion"/> leaves them standing.</summary>
	Dictionary<RuleSymbol, IReadOnlyList<RuleSymbol>>? _forwarders;

	/// <summary>
	/// <c>E &lt;&lt; 1 | E &gt;&gt; 3 | …</c> — one rule holding a whole expression
	/// language (§4.3.1). Returns whether this rule was one.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The rewrite is the one §4.3 already does: the alternatives that begin with a call
	/// to the rule itself become the tails of a loop over the ones that do not. What
	/// binding powers add is two numbers on top of that shape — which strength a tail may
	/// be entered at, and which strength its own operand is parsed at — and those are what
	/// turn a fold into precedence climbing.
	/// </para>
	/// <para>
	/// So an alternative recursive on both sides, which §4.3 refuses because ordered
	/// choice cannot settle it, is exactly what this accepts: <c>&lt;&lt; n</c> and
	/// <c>&gt;&gt; n</c> are the settling. <c>&lt;&lt;</c> parses the operand one strength
	/// tighter, so the same operator cannot appear in it and the grouping goes left;
	/// <c>&gt;&gt;</c> parses it at the same strength, so it can, and the grouping goes
	/// right.
	/// </para>
	/// <para>
	/// That is said of the operand, and the loop around it needs saying too: an operand that
	/// gives an operator back — over characters every one can — must not have it taken by the
	/// enclosing loop, which would read the same text grouped the other way. What each
	/// alternative leaves the next turn is recorded beside the strengths (<see cref="LastReads"/>,
	/// <see cref="RecognitionGraph.Ceilings"/>).
	/// </para>
	/// </remarks>
	bool RewriteBindingPowers(RuleSymbol rule, IReadOnlyList<Node> alternatives)
	{
		var bound = 0;

		foreach (var alternative in alternatives)
			if (BoundOn(alternative) is not null)
				bound++;

		if (bound == 0)
			return false;

		var bases        = new List<Node>();
		var tails        = new List<Node>();
		var accumulators = new Dictionary<Node, string>(NodeIdentity.Instance);
		var levels       = new Dictionary<Node, int>(NodeIdentity.Instance);
		var powers       = new Dictionary<Node, int>(NodeIdentity.Instance);
		var ceilings     = new Dictionary<Node, int>(NodeIdentity.Instance);
		var refused      = false;

		foreach (var alternative in alternatives)
		{
			var bind     = BoundOn(alternative);
			var known    = bind is not null;
			var strength = bind ?? default;
			var head     = Tail(alternative, rule);
			var read     = head is var (tail0, _) ? tail0 : alternative;

			// An operand of the rule itself, at the end: the right side of an infix or the
			// operand of a prefix. `<<` parses it one tighter, `>>` at the same strength —
			// which is the whole of what the two markers say.
			var operand = known ? SelfCallAt(read, rule) : null;

			if (operand is not null)
				powers[operand] = strength.IsLeft ? strength.Level + 1 : strength.Level;

			var (last, other) = LastReads(read, rule);

			// A strength that cannot reach the operand it was written for: the call of the rule
			// the alternative may end with is inside an optional, a choice or a repetition, so it
			// is read at strength 0 and the marker says only where the alternative is entered.
			// Once, as Report says it: the copies a specialization made of the rule say the same.
			if (known && head is not null && operand is null && last.Count > 0)
			{
				var at   = rule.Declaration!.At;
				var told = new GramDiagnostic(
					UnreachedStrength,
					$"An alternative of '{rule.Name}' states a strength that reaches no operand: the call " +
					$"of '{rule.Name}' it may end with is inside an optional, a choice or a repetition, so " +
					"it is read at strength 0. A strength binds the operand an alternative ends with; " +
					"write the alternative twice, once ending with the operand and once without it, to " +
					"give the operand its strength (docs/syntax.md §4.3.1).",
					at.Position,
					at.Length,
					GramSeverity.Warning);

				if (!_diagnostics.Contains(told))
					_diagnostics.Add(told);
			}

			ceilings[read] = Ceiling(last, other, powers);

			if (head is var (tail, accumulator))
			{
				if (!known)
				{
					Report(
						UnbuiltBinding,
						$"An alternative of '{rule.Name}' is recursive but states no strength, and its " +
						"siblings do. A rule uses one convention or the other — levels as rules, or " +
						"'<<' and '>>' on every recursive alternative (docs/syntax.md §4.3.1).",
						rule.Declaration!.At);

					refused = true;
				}

				tails.Add(tail);
				accumulators[tail] = accumulator;
				levels[tail]       = strength.Level;
			}
			else
			{
				// A strength on something with no operand of its own says nothing: there is
				// nothing for it to be parsed at.
				if (known && !powers.ContainsKey(alternative) && SelfCallAt(alternative, rule) is null)
				{
					Report(
						UnbuiltBinding,
						$"An alternative of '{Shown(rule)}' states a strength and has no operand of its own " +
						"to parse at it. A strength says how tightly the operand to the right is read " +
						"(docs/syntax.md §4.3.1).",
						rule.Declaration!.At);

					refused = true;
				}

				bases.Add(alternative);
			}
		}

		if (refused)
			return true;

		if (bases.Count == 0)
		{
			Report(
				LeftRecursion,
				$"Every alternative of '{rule.Name}' is recursive on the left, so there is nothing to " +
				"start from.",
				rule.Declaration!.At);

			return true;
		}

		var start = bases.Count == 1 ? bases[0] : new Node.Choice(bases);

		// A rule of nothing but prefixes and atoms — all strength, no infix — climbs
		// without looping, and an empty repetition would only be a nullable one to refuse.
		if (tails.Count > 0)
		{
			var loop = new Node.Repeat(
				tails.Count == 1 ? tails[0] : new Node.Choice(tails), 0, null);

			_bodies[rule] = new Node.Sequence([start, loop]);
			_folds[rule]  = new Fold(loop, accumulators);
		}
		else
		{
			_bodies[rule] = start;
		}

		_climbing[rule] = levels;

		foreach (var power in powers)
			_powers[power.Key] = power.Value;

		foreach (var ceiling in ceilings)
			_ceilings[ceiling.Key] = ceiling.Value;

		return true;
	}

	/// <summary>
	/// What <c>&lt;&lt;</c> or <c>&gt;&gt;</c> said on this alternative, or null.
	/// </summary>
	/// <remarks>
	/// The marker binds to the pattern and the <c>=&gt;</c> wraps that, so the alternative
	/// the body holds is the construct and the strength was recorded against what is
	/// inside it.
	/// </remarks>
	(bool IsLeft, int Level)? BoundOn(Node alternative)
	{
		return _bounds.TryGetValue(alternative is Node.Construct(var built, _) ? built : alternative, out var found)
			? found
			: null;
	}

	/// <summary>
	/// The call to <paramref name="rule"/> that an alternative ends with, or null.
	/// </summary>
	/// <remarks>
	/// The node itself and not merely whether there is one: it is what the strength is
	/// recorded against, and what the machine reads when it emits the call.
	/// <para>
	/// A guard after the operand reads nothing (§4.5), so the operand before it is still the
	/// one the alternative ends with: <c>left: E &amp; '*' &amp; right: E &amp; when @(…) &lt;&lt; 2</c>
	/// reads <c>right</c> at 3, as it would without the guard. So does a lookahead, and
	/// everything else <see cref="ReadsNothing"/> names: <c>right: E &amp; ?!'x' &lt;&lt; 2</c>
	/// reads <c>right</c> at 3 too.
	/// </para>
	/// <para>
	/// The same walk answers <see cref="EndsWith"/>, so a rule refused for recursing on both
	/// sides and an operand given its strength are told by one reading of where an
	/// alternative ends.
	/// </para>
	/// </remarks>
	static Node.Call? SelfCallAt(Node node, RuleSymbol rule)
	{
		while (true)
			switch (node)
			{
				case Node.Construct(var built,  _)           : node = built; break;
				case Node.Capture  (_,          var captured): node = captured; break;
				case Node.Bind     (_,          var bound, _): node = bound; break;
				case Node.Sequence (var operands)            : node = operands[LastRead(operands)]; break;
				case Node.Call     (var called, _) call      : return ReferenceEquals(called, rule) ? call : null;
				default                                      : return null;
			}

		static int LastRead(IReadOnlyList<Node> operands)
		{
			var last = operands.Count - 1;

			while (last > 0 && ReadsNothing(operands[last]))
				last--;

			return last;
		}
	}

	/// <summary>
	/// What an alternative of a climbing rule may have read last: the calls of the rule itself
	/// among them, and whether anything else may be.
	/// </summary>
	/// <remarks>
	/// <para>
	/// It is what the next turn of the loop may take (§4.3.1). A call of the rule read last, at
	/// strength k, took every operator of strength k or more that it could; one it gave back
	/// is not for the enclosing loop to take, which would read the same text grouped the other
	/// way. So after it the loop takes only operators weaker than k. After anything else — an
	/// operator with no operand after it, a closing bracket — nothing was given back and the
	/// loop may take any operator its own strength allows.
	/// </para>
	/// <para>
	/// Said of what was read and not of the alternative's shape, so a guard after the operand,
	/// a ternary whose else is optional, and a prefix written without a strength are all
	/// covered: each ends having read a call of the rule, at whatever strength it was read.
	/// What reads nothing — a guard, a lookahead, an empty match — is passed over.
	/// </para>
	/// </remarks>
	/// <returns>
	/// The calls of <paramref name="rule"/> that may be read last, and whether something else
	/// may be read last instead, or nothing at all.
	/// </returns>
	static (List<Node.Call> Calls, bool Other) LastReads(Node node, RuleSymbol rule)
	{
		var calls = new List<Node.Call>();
		var other = false;

		// An alternative that may read nothing at all ends having read no call of the rule.
		if (Into(node))
			other = true;

		return (calls, other);

		// Notes what the node may read last, and answers whether it may read nothing, so that
		// what stands before it may be read last instead.
		bool Into(Node one)
		{
			// Follows calls, so a chain of them is as deep as the grammar makes it (DeepStack).
			if (DeepStack.Low)
				return DeepStack.Run(() => Into(one));

			switch (one)
			{
				case Node.Construct(var built, _):
					return Into(built);

				case Node.Capture(_, var captured):
					return Into(captured);

				case Node.Bind(_, var bound, _):
					return Into(bound);

				case Node.Atomic(var kept):
					return Into(kept);

				case Node.Marked(var marked, _):
					return Into(marked);

				case Node.Sequence(var operands):
					for (var i = operands.Count - 1; i >= 0; i--)
						if (!Into(operands[i]))
							return false;

					return true;

				case Node.Choice(var alternatives):
				{
					var empty = false;

					foreach (var alternative in alternatives)
						empty |= Into(alternative);

					return empty;
				}

				case Node.Repeat(var body, var min, _):
					return Into(body) || min == 0;

				case Node.Counted(var body, _, _):
					Into(body);

					return true;

				case { } nothing when ReadsNothing(nothing):
					return true;

				case Node.Call(var called, _) call when ReferenceEquals(called, rule):
					calls.Add(call);

					return false;

				default:
					other = true;

					return false;
			}
		}
	}

	/// <summary>
	/// The ceiling an alternative leaves the next turn of its loop: the strength the call of the
	/// rule it read last was read at, or -1 for none.
	/// </summary>
	/// <remarks>
	/// Only where that is the same whichever way the alternative was read. Where it ends with a
	/// call of the rule on one reading and with something else, or a call at another strength,
	/// on another, it leaves none: the loop then takes what it took before there was a ceiling,
	/// which is never less than it should.
	/// </remarks>
	static int Ceiling(List<Node.Call> last, bool other, IReadOnlyDictionary<Node, int> powers)
	{
		if (other || last.Count == 0)
			return -1;

		var strength = powers.TryGetValue(last[0], out var first) ? first : 0;

		foreach (var call in last)
			if ((powers.TryGetValue(call, out var each) ? each : 0) != strength)
				return -1;

		return strength;
	}

	/// <summary>
	/// Reports a step of a left-recursive rule with no <c>=&gt;</c> anywhere that captures:
	/// its leading call, or anything after it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Without a <c>=&gt;</c> nothing is folded. The rule's value is what its base made — the
	/// record of the base's captures, or the text — and the steps only extend the match. So
	/// the leading capture names a value so far that nothing builds, and a guard that reads
	/// it has nothing to be handed; and a capture after it is written once per step into a
	/// record that has one place for it. Both were accepted and then compiled into C# that
	/// does not compile, or answered with whatever one back end happened to keep.
	/// </para>
	/// <para>
	/// Refused rather than given a meaning: what a value so far without a construction should
	/// be, or which of the steps' captures a record should hold, is a design of its own. A
	/// <c>=&gt;</c> on every alternative says it, which is what the message asks for.
	/// </para>
	/// </remarks>
	void RefuseUnbuiltFoldCapture(RuleSymbol rule, Node step, string accumulator)
	{
		if (accumulator.Length > 0)
		{
			Report(
				UnbuiltFoldCapture,
				$"'{rule.Name}' captures its leading call as '{accumulator}', the value so far, and no " +
				"alternative of it has a '=>', so nothing is folded and there is no value so far to " +
				"capture (docs/syntax.md §4.3). Give every alternative a '=>' that builds the value step " +
				"by step, or drop the capture.",
				rule.Declaration!.At);

			return;
		}

		if (NodeWalk.Descendants(step).OfType<Node.Capture>().FirstOrDefault() is { } capture)
			Report(
				UnbuiltFoldCapture,
				$"A left-recursive alternative of '{rule.Name}' captures '{capture.Name}', and no " +
				"alternative of it has a '=>', so nothing is folded: the value is what the base made, " +
				"and each step's capture has nowhere to go (docs/syntax.md §4.3). Give every " +
				"alternative a '=>' that builds the value step by step, or capture only in the " +
				"alternatives that are not recursive.",
				rule.Declaration!.At);
	}

	/// <summary>
	/// An alternative with its leading call to <paramref name="rule"/> taken off, and the
	/// name that call was captured under — or null when it does not begin with one.
	/// </summary>
	static (Node Tail, string Accumulator)? Tail(Node alternative, RuleSymbol rule)
	{
		var built = alternative as Node.Construct;
		var body  = built?.Body ?? alternative;

		if (body is not Node.Sequence(var operands) || operands.Count < 2)
			return null;

		var head = operands[0];
		var name = head is Node.Capture(var captured, var inner) ? captured : null;

		if ((head is Node.Capture(_, var call) ? call : head) is not Node.Call(var called, _) ||
			!ReferenceEquals(called, rule))
			return null;

		var rest = new List<Node>(operands.Count - 1);

		for (var i = 1; i < operands.Count; i++)
			rest.Add(operands[i]);

		var tail = rest.Count == 1 ? rest[0] : new Node.Sequence(rest);

		return (built is null ? tail : built with { Body = tail }, name ?? "");
	}

	/// <summary>Whether the last thing an alternative matches is a call to this rule.</summary>
	/// <remarks>
	/// What reads nothing after that call — a guard, a lookahead — leaves it the last thing
	/// matched: <c>E = E &amp; '+' &amp; E &amp; when @(…)</c> is recursive on both sides
	/// as surely as it is without the guard.
	/// </remarks>
	static bool EndsWith(Node node, RuleSymbol rule)
	{
		return SelfCallAt(node, rule) is not null;
	}

	/// <summary>
	/// Whether a node reads no input: a guard, a condition, a lookahead either way, a
	/// lookbehind, glue, or nothing at all.
	/// </summary>
	static bool ReadsNothing(Node node)
	{
		return node is Node.Guard or Node.Condition or Node.Lookahead or Node.Behind or Node.Empty or Node.Glue or Node.Reading;
	}

	/// <summary>Every <c>@using</c> alias in the grammar, outermost namespace first.</summary>
	static IReadOnlyList<HostAlias> Aliases(GrammarNamespace ns)
	{
		var aliases = new List<HostAlias>(ns.HostAliases);

		foreach (var nested in ns.Nested)
			foreach (var alias in Aliases(nested))
				if (!aliases.Exists(one => one.Name == alias.Name))
					aliases.Add(alias);

		return aliases;
	}

	/// <summary>
	/// Every <c>@using</c> in the grammar as the generated file writes it, aliases too: what a name read in
	/// C# is asked beside, where an alias is a name that answers.
	/// </summary>
	static IReadOnlyList<string> Usings(GrammarNamespace ns)
	{
		return [.. Imports(ns), .. Aliases(ns).Select(static alias => alias.Directive)];
	}

	/// <summary>Every <c>@using</c> in the grammar, outermost namespace first.</summary>
	static IReadOnlyList<string> Imports(GrammarNamespace ns)
	{
		var imports = new List<string>(ns.HostImports);

		foreach (var nested in ns.Nested)
			foreach (var import in Imports(nested))
				if (!imports.Contains(import))
					imports.Add(import);

		return imports;
	}

	/// <summary>
	/// Whether every route that reaches <paramref name="site"/> writes <paramref name="name"/> before
	/// it: definite assignment, asked of one place in the rule rather than of the rule.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <see cref="Writes(Node, string)"/> asks whether the WHOLE body always writes a name, which is
	/// the question a member's type needs and the wrong question for a guard. A guard sits in one
	/// alternative, and what reaches it is that alternative's prefix: `a: X & when @(a...)` is handed a
	/// value that cannot be absent however many sibling alternatives write nothing, and a sibling
	/// alternative that writes the name adds nothing to what this one guarantees.
	/// </para>
	/// <para>
	/// Both of the terms this replaced were proxies for it, and both were wrong in the same direction —
	/// nullable where the value is certain. A rule whose other alternative writes nothing made the
	/// member optional; a rule whose other alternative writes the same name gave it a second slot and
	/// only one was visible at the guard. Either was enough on its own (measured), so a guard reading
	/// its own alternative's capture was nullable in every rule that had a second alternative at all.
	/// </para>
	/// <para>
	/// What stays nullable is what really can be absent: an option ON THE PATH, as in
	/// `('(' &amp; a: X)? &amp; when @(a...)`, where the route that skipped the group reaches the guard
	/// with nothing written. There the `?` is C#'s own answer and the author pattern-matches.
	/// </para>
	/// </remarks>
	internal static bool WritesBefore(Node node, Node site, string name)
	{
		if (ReferenceEquals(node, site))
			return false;

		switch (node)
		{
			// The prefix: anything before the child that holds the site, and then within it.
			//
			// EVERY child that holds it, and all of them must write, because a node is matched by
			// reference and the tree a normalizer rebuilt may hold one instance in two places. One
			// occurrence whose prefix writes says nothing about another whose prefix does not, and
			// getting this wrong the other way is not a warning: where this answers yes, the reader
			// asserts the capture is there and reads it unconditionally.
			case Node.Sequence(var nodes):
			{
				var held = false;
				var all  = true;

				for (var index = 0; index < nodes.Count; index++)
				{
					if (!Holds(nodes[index], site))
						continue;

					held = true;
					var here = WritesBefore(nodes[index], site, name);

					for (var earlier = 0; earlier < index && !here; earlier++)
						here = Writes(nodes[earlier], name);

					all &= here;
				}

				return held && all;
			}

			// Only the branches the site is in: the others are not routes to it. Again all of them.
			case Node.Choice(var nodes):
			{
				var held = false;
				var all  = true;

				foreach (var one in nodes)
					if (Holds(one, site))
					{
						held = true;
						all &= WritesBefore(one, site, name);
					}

				return held && all;
			}

			// A run may be on its first turn, so an earlier turn's write is not guaranteed;
			// what the same turn wrote before the site is.
			case Node.Repeat(var body, _, _):
				return WritesBefore(body, site, name);

			// A capture wrapping the site writes when the whole of it succeeds, which is after.
			case Node.Capture(_, var captured):
				return WritesBefore(captured, site, name);

			// A binding records text and writes no capture; what its body wrote before the site, did.
			case Node.Bind(_, var bound, _):
				return WritesBefore(bound, site, name);

			// As a run: what the same turn wrote before the site.
			case Node.Counted(var counted, _, _):
				return WritesBefore(counted, site, name);

			case Node.Atomic(var atomic):
				return WritesBefore(atomic, site, name);

			case Node.Marked(var marked, _):
				return WritesBefore(marked, site, name);

			case Node.Construct(var built, _):
				return WritesBefore(built, site, name);

			default:
				return false;
		}
	}

	/// <summary>Whether that node is, or contains, the site.</summary>
	static bool Holds(Node node, Node site)
	{
		if (ReferenceEquals(node, site))
			return true;

		foreach (var child in NodeWalk.Descendants(node))
			if (ReferenceEquals(child, site))
				return true;

		return false;
	}

	internal static bool Writes(Node node, string name)
	{
		return node switch
		{
			Node.Capture(var captured, var body) => captured == name || Writes(body, name),
			Node.Bind(_, var body, _) => Writes(body, name),
			Node.Atomic(var body) => Writes(body, name),
			Node.Marked(var body, _) => Writes(body, name),
			Node.Sequence(var nodes) => nodes.Any(child => Writes(child, name)),
			Node.Choice(var nodes) => nodes.All(child => Writes(child, name)),
			Node.Construct(var built, _) => Writes(built, name),

			// A run that may be empty still writes: the text of no iterations is "". Only a
			// genuine option — `X?`, which either happened or did not — leaves it unwritten.
			Node.Repeat(var body, var min, var max) => (min > 0 || max != 1) && Writes(body, name),

			// Never the option `{0,1}`: a length is not a number the parser is generated with.
			Node.Counted(var body, _, _) => Writes(body, name),

			_ => false,
		};
	}
}
