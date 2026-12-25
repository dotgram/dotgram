using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;

using DotGram.Grammar;
using DotGram.Grammar.Emit;
using DotGram.Language;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotGram.Generation;

/// <summary>
/// Roslyn shell over <see cref="GramCompiler"/>.
/// </summary>
/// <remarks>
/// Everything here is Roslyn-specific: find the classes that host a grammar, decide
/// accessibility from what the compilation references, convert diagnostics on the way
/// back. Compilation itself lives in <see cref="DotGram.Grammar"/> and is callable —
/// and testable — without any of this.
/// </remarks>
[Generator(LanguageNames.CSharp)]
sealed class GramGenerator : IIncrementalGenerator
{
	/// <summary>
	/// The name a grammar's generated file is added under, without its <c>.g.cs</c>: the host type as written
	/// with its type parameters (<c>P&lt;T&gt;</c> is <c>P_T_</c>), and the suffix of a nested grammar.
	/// Two hosts that give the same name are two sources for one file.
	/// </summary>
	public static string HintNameOf(INamedTypeSymbol type, string? suffix)
	{
		return type.ToDisplayString().Replace('<', '_').Replace('>', '_') + (suffix is { Length: > 0 } ? "." + suffix : "");
	}

	/// <summary>
	/// The budget past which the parsers of this generator remember where the units of their rules failed
	/// (GramCompilerOptions.MemoUnitBudget); null, as every build has it, writes none of it. Set by the tests that
	/// hold a parser with it to the parser without, on the generator they make: nothing of a build reaches it.
	/// </summary>
	internal int? MemoUnitBudget { get; init; }

	/// <summary>Whether the parsers of this generator tell a hook how much work a reading made (GramCompilerOptions.MeasureUnitWork).</summary>
	internal bool MeasureUnitWork { get; init; }

	/// <summary>
	/// Whether the parsers of this generator remember what their rules read inside a look apart
	/// (GramCompilerOptions.MemoiseWhileLooking); off, as every build has it. Set by the tests that hold a parser
	/// with it to the parser without, on the generator they make: nothing of a build reaches it.
	/// </summary>
	internal bool MemoiseWhileLooking { get; init; }

	const string GramFileExtension = ".gram";

	/// <summary>What the name of a class of this compilation begins with as an include names it.</summary>
	const string GlobalPrefix = "global::";
	const string GramAttribute        = "DotGram.GramAttribute";
	const string GramParserVariantAttribute = "DotGram.GramParserVariantAttribute";

	/// <summary>
	/// The stages, named so that what re-ran can be read back.
	/// </summary>
	/// <remarks>
	/// Visible to the tests because the names are how the incremental behaviour is checked
	/// at all — Roslyn reports a step under the name it was given and under no other — and
	/// a property nothing can observe is a property nothing keeps.
	/// </remarks>
	internal const string AskedStage    = "Asked";
	internal const string AnsweredStage = "Answered";
	internal const string CompiledStage = "Compiled";
	internal const string PlacedStage   = "Placed";

	public void Initialize(IncrementalGeneratorInitializationContext context)
	{
		// `[Gram]` itself: always internal, always present, so that the attribute can be
		// written in source at all and nothing has to be found anywhere.
		context.RegisterPostInitializationOutput(static postInit =>
		{
			var source = GramCompiler.EmitMarkerAttributes();

			// What `[Embedded]` on each of them names, shared with every other generator that
			// asks: the attributes are the assembly's own and are not seen from outside it.
			postInit.AddEmbeddedAttributeDefinition();
			postInit.AddSource(source.HintName, source.Text);
		});

		// The unit of generation is the host class, not the file (§1). A .gram file no
		// class claims generates nothing — there would be nowhere to put the result.
		var found = context.SyntaxProvider.ForAttributeWithMetadataName(
			GramAttribute,
			static (node, _) => node is ClassDeclarationSyntax,
			static (candidate, _) => Host.All(candidate))
			.SelectMany(static (all, _) => all);

		// The version of C# the project compiles, where it is one a generated parser cannot be
		// written in: below C# 8 no host is compiled at all, and the first is told why (GRAM0010)
		// rather than every generated file failing with errors about features of a language the
		// author did not choose. The effective version, which is what the compiler will read.
		var tooOld = context.ParseOptionsProvider.Select(static (options, _) =>
			options is CSharpParseOptions { LanguageVersion: < LanguageVersion.CSharp8 } parse
				? parse.LanguageVersion.ToDisplayString()
				: null);

		// What a host says, and where it says it, go separate ways (D145). The compile reads the
		// first alone, so an edit that moves an attribute and leaves what it says as it was stops
		// here: the host compares equal and nothing below it runs. Where it is — the attribute,
		// the literal's line and column — is gathered for the two steps at the end that need it.
		var hosts = found
			.Combine(tooOld)
			.Where(static input => input.Right is null)
			.Select(static (input, _) => input.Left.Host);

		context.RegisterSourceOutput(
			found
				.Select(static (one, _) => one.Site.At)
				.Collect()
				.Combine(tooOld)
				.Combine(context.CompilationProvider.Select(static (compilation, _) => compilation.SyntaxTrees.ToImmutableArray())),
			static (production, input) =>
			{
				var ((places, version), trees) = input;

				if (version is null || places.IsEmpty)
					return;

				production.ReportDiagnostic(Diagnostic.Create(
					Diagnostics.LanguageVersionTooLow,
					Foremost(places)?.ToLocation(path => trees.FirstOrDefault(tree => tree.FilePath == path)) ?? Location.None,
					version));
			});

		// A name the attributes had before 0.3.0, wherever it is written, with what it is called now:
		// C# only says it cannot find one (GramRenames).
		// Only rare nodes are bound: the old names' own spellings, and attributes named by an alias the
		// old [GramOptions] is given, which a cheap pass over the `using` directives names first.
		// One syntax provider for both: each walks every node of every tree on its own, and on a project
		// of much C# two walks were most of the generator's time.
		var renamedNodes = context.SyntaxProvider
			.CreateSyntaxProvider(
				static (node, _) => Renamed.IsVariantAlias(node) || Renamed.IsCandidate(node),
				static (candidate, cancellationToken) => Renamed.IsVariantAlias(candidate.Node)
					? new RenamedNode(Renamed.AliasName(candidate.Node), default)
					: new RenamedNode(null, new EquatableArray<RenamedUse>(Renamed.Find(candidate.Node, candidate.SemanticModel, cancellationToken))))
			.Collect();

		var renamedAliases = renamedNodes
			.Select(static (nodes, _) => new EquatableArray<string>(nodes
				.Select(static node => node.Alias)
				.OfType<string>()
				.Distinct(StringComparer.Ordinal)
				.OrderBy(static name => name, StringComparer.Ordinal)
				.ToImmutableArray()));

		var renamed = renamedNodes
			.Select(static (nodes, _) => nodes
				.Where(static node => node.Alias is null && node.Uses.Items.Length > 0)
				.Select(static node => node.Uses)
				.ToImmutableArray())
			.Combine(renamedAliases
				.Combine(context.CompilationProvider)
				.Select(static (input, cancellationToken) => new EquatableArray<RenamedUse>(
					Renamed.FindThroughAliases(input.Left, input.Right, cancellationToken))));

		context.RegisterSourceOutput(
			renamed.Combine(context.CompilationProvider.Select(static (compilation, _) => compilation.SyntaxTrees.ToImmutableArray())),
			static (production, input) =>
			{
				var ((named, aliased), trees) = input;

				foreach (var use in named.SelectMany(static one => one.Items).Concat(aliased.Items))
					production.ReportDiagnostic(Diagnostic.Create(
						Diagnostics.RenamedName,
						use.At?.ToLocation(path => trees.FirstOrDefault(tree => tree.FilePath == path)) ?? Location.None,
						use.Old,
						use.Now));
			});

		var sites = found
			.Select(static (one, _) => one.Site)
			.Collect()
			.Select(static (all, _) => Sites(all));

		var files = context.AdditionalTextsProvider
			.Where(static file => file.Path.EndsWith(GramFileExtension, StringComparison.OrdinalIgnoreCase))
			.Select(static (file, cancellationToken) => new GrammarFile(
				Path: file.Path,
				Text: file.GetText(cancellationToken)?.ToString() ?? ""))
			.Collect();

		// Three stages, and the shape of them is what makes this incremental.
		//
		// A `Compilation` is a different object after every keystroke, so anything
		// downstream of one is recomputed for every character typed. Binding genuinely
		// needs it for declared C# types, their constructors and their properties, so the
		// dependency cannot be removed, only narrowed to what it is for. C# methods are not
		// among those questions: syntax fixes their call shape and the C# compiler binds it.
		//
		//   grammar  ──► the questions its C# names raise      cached on the grammar
		//   + host                     │
		//                              ▼
		//   Compilation ──► the answers, as a list of values   re-runs, and is cheap
		//                              │
		//                              ▼
		//   grammar + host + answers ──► the parser            cached on all three
		//                              │
		//                              ▼
		//   parser + site ──► the parser's #line numbers        a pass over the text
		//
		// So editing a C# file re-runs the middle stage — a handful of symbol lookups —
		// and stops there, because the answers it produces are the same ones. Editing the
		// host's own file above its attribute re-runs the last, and only it.
		// The names are what a test reads to say which stage re-ran, and are the only way
		// to tell "the answers were the same" from "nothing was asked".
		// Each host is handed only the files it can read — its own and its includes' — so that
		// editing a .gram another host reads leaves this one's stage comparing equal, and its
		// grammar is not read again.
		var asked = hosts
			.Combine(files)
			.Select(static (input, _) => (Host: input.Left, Files: Candidates(input.Left, input.Right)))
			.Select(static (input, _) => AskedSafely(input.Host, input.Files.Items))
			.WithTrackingName(AskedStage);

		var answered = asked
			.Combine(context.CompilationProvider)
			.Select(static (input, _) => AnswerSafely(input.Left, input.Right))
			.WithTrackingName(AnsweredStage);

		var reportingAsked = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
			options.GlobalOptions.TryGetValue(ReportProperty, out var asked) ? asked : "");

		// A value the property does not take is said once for the compilation, and read as `none`.
		context.RegisterSourceOutput(reportingAsked, static (production, asked) =>
		{
			if (!IsReportLevel(asked))
				production.ReportDiagnostic(Diagnostic.Create(Diagnostics.ReportLevelUnknown, Location.None, asked.Trim()));
		});

		var reporting = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
			IsTrue(options, "build_property.DesignTimeBuild")
				? Reporting.None
				: options.GlobalOptions.TryGetValue(ReportProperty, out var asked)
					? Asked(asked)
					: Reporting.None);

		// A compilation that defines DOTGRAM_COUNTS — one of the repository's own count tests, never a
		// shipped package — gets a counter of entries in every rule method as well (D144). Asked of the
		// parse options, which change when the symbols do and not on an edit.
		// And one that defines DOTGRAM_NO_MEMO is compiled without the memo of failures, so that a
		// test can hold the parser with it to the parser without it (GramCompilerOptions.MemoiseFailures);
		// DOTGRAM_NO_SUCCESS_MEMO likewise for the memo of successes (GramCompilerOptions.MemoiseSuccesses).
		// And `DotGramTrace`: every grammar of the project compiled as a trace build, as if each of
		// its readings said `Trace = true` (GramCompilerOptions.Trace). Off unless the property says
		// `true`.
		var tracing = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
			IsTrue(options, "build_property.DotGramTrace"));

		// And one whose effective C# is 11 or later may hold UTF-8 string literals, which a lexer's
		// table is written as there (GramCompilerOptions.Utf8Literals): the version the consumer's
		// <LangVersion> resolves to, never one inferred from the target framework.
		//
		// And one that defines DOTGRAM_CHECKS gets the walk's invariants written into it, behind the
		// symbol as they always were; a parser built without it carries no text of them at all
		// (GramCompilerOptions.Checks).
		//
		// And one that defines DOTGRAM_STEPS gets the engine's step trace written into it, a line per step
		// of the automaton on standard error; a parser built without it carries no text of it
		// (GramCompilerOptions.Steps).
		//
		// And one that defines DOTGRAM_NO_COLLAPSE calls every rule that only forwards another's value
		// as written, so that a test can hold a trace build's frames of those rules to the rules
		// themselves (GramCompilerOptions.CollapseForwarders).
		//
		// And one that defines DOTGRAM_NO_SETTLE reads every call of a rule that ends in a run giving
		// characters back through the rule itself, so that a comparison can hold the parser with the
		// settled copies to the one without them (GramCompilerOptions.SettleRunTails).
		//
		// And the two attributes a generated signature carries where the compilation can see them, from the
		// framework or from a polyfill (GramCompilerOptions.MaybeNullWhen, .StringSyntax): asked of the
		// compilation, and handed on as two flags, which change only when a reference does.
		var attributes = context.CompilationProvider.Select(static (compilation, _) =>
			(MaybeNullWhen: Sees(compilation, MaybeNullWhenAttribute), StringSyntax: Sees(compilation, StringSyntaxAttribute)));

		// The two the tests set on the generator itself are read here, so this one is not static.
		var counting = context.ParseOptionsProvider.Combine(tracing).Combine(attributes).Select((both, _) =>
		{
			var (input, seen) = both;

			return new BuildSwitches
			{
				Counts        =  input.Left.PreprocessorSymbolNames.Contains(CountsSymbol),
				Memoises      = !input.Left.PreprocessorSymbolNames.Contains(NoMemoSymbol),
				Keeps         = !input.Left.PreprocessorSymbolNames.Contains(NoSuccessMemoSymbol),
				Traces        =  input.Right,
				Collapses     = !input.Left.PreprocessorSymbolNames.Contains(NoCollapseSymbol),
				Settles       = !input.Left.PreprocessorSymbolNames.Contains(NoSettleSymbol),
				Utf8          =  input.Left is CSharpParseOptions { LanguageVersion: >= LanguageVersion.CSharp11 },
				Checks        =  input.Left.PreprocessorSymbolNames.Contains(ChecksSymbol),
				Steps         =  input.Left.PreprocessorSymbolNames.Contains(StepsSymbol),
				Fuel          =  input.Left.PreprocessorSymbolNames.Contains(FuelCutSymbol) ? FuelPoints.Cut :
				                 input.Left.PreprocessorSymbolNames.Contains(FuelAllSymbol) ? FuelPoints.All :
				                 FuelPoints.None,
				Engine        =  input.Left.PreprocessorSymbolNames.Contains(EngineSymbol),
				MaybeNullWhen =  seen.MaybeNullWhen,
				StringSyntax  =  seen.StringSyntax,
				UnitBudget    =  MemoUnitBudget,
				MeasuresUnits =  MeasureUnitWork,
				WhileLooking  =  MemoiseWhileLooking,
			};
		});

		// `DotGramPositionalFollow`: an experimental build-wide switch that compiles every `parse`
		// knowing it is also read from a position (GramCompilerOptions.PositionalFollow). Off
		// unless the property says `true`.
		// `split` is the same switch with the positional end told apart where that changes no answer
		// (GramCompilerOptions.PositionalFollowSplit).
		var positional = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
			options.GlobalOptions.TryGetValue("build_property.DotGramPositionalFollow", out var value)
				? string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase) ? Positional.Follow :
				string.Equals(value.Trim(), "split", StringComparison.OrdinalIgnoreCase) ? Positional.Split :
				Positional.Off
				: Positional.Off);

		// `DotGramNoCache`: compile every grammar afresh rather than take a parser kept from an
		// earlier compilation in this process (Compiled). `DotGramVerifyCache` is the repository's
		// own: take it, compile afresh as well, and fail the build where the two differ.
		// A design-time build — the editor's — keeps nothing either: its driver keeps the last parser
		// already, its process does not end, and a grammar being typed would fill the cache with a
		// parser for every state of it.
		var caching = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
			IsTrue(options, "build_property.DotGramNoCache") ? Caching.Off :
			IsTrue(options, "build_property.DesignTimeBuild") ? Caching.Off :
			IsTrue(options, "build_property.DotGramVerifyCache") ? Caching.Verify :
			Caching.On);

		var compiled = answered.Combine(reporting).Combine(counting).Combine(positional).Combine(caching)
			.Select(static (input, cancellationToken) => CompileCached(
				input.Left.Left.Left.Left, input.Left.Left.Left.Right, input.Left.Left.Right, input.Left.Right, input.Right, cancellationToken))
			.WithTrackingName(CompiledStage);

		// Each parser beside where its host is written. The lookup runs for every parser whenever
		// any host moves, and is one dictionary read; what it hands on compares equal for every
		// host that did not move, so only those that did are placed again.
		var located = compiled
			.Combine(sites)
			.Select(static (input, _) => new Located(
				input.Left,
				input.Right.TryGetValue(input.Left.Key, out var site) ? site : default));

		// The generated file: the compiled text with the literal's place written into each
		// `#line` — a pass over the text, where a host that moved has any (Parser.PlacedAt). A
		// grammar from a `.gram` file has none, and its text is handed on as it is.
		var placed = located
			.Select(static (input, _) => input.Parser.PlacedAt(input.Site))
			.WithTrackingName(PlacedStage);

		context.RegisterSourceOutput(placed, static (production, parser) => parser.Deliver(production));

		// The types a host with several readings has written once for all of them, from what each
		// reading says it needs: known only once every reading is compiled, so joined here, where
		// all of them are seen, and written in a file of the host's own.
		var shared = compiled
			.Select(static (parser, _) => parser.Shared)
			.Collect()
			.Select(static (readings, _) => SharedTypes(readings));

		context.RegisterSourceOutput(shared, static (production, files) =>
		{
			foreach (var file in files.Items)
				try
				{
					production.AddSource(file.HintName, file.Text);
				}
				catch (Exception exception) when (Recoverable(exception))
				{
					production.ReportDiagnostic(InternalDiagnostic(
						"adding generated C# to the compilation", exception, null, static _ => null));
				}
		});

		// The diagnostics need a tree to point into, and the trees are a projection of the
		// compilation, which changes on every keystroke. So they are combined HERE and nowhere
		// earlier: the compile keeps its cached value and only the reporting runs again. The map is
		// built once per delivery and only where a diagnostic actually asks for a tree.
		//
		// Every host at once, so that a diagnostic two of them find is said once: a class with a
		// second reading compiles the same grammar twice, and each compilation finds the same
		// warning at the same place. Nothing is lost by collecting: the trees change on every
		// keystroke, so every host's reports were delivered again on each one anyway.
		//
		// And with them, what no host's grammar is found on: every class a [Gram] class of the
		// compilation includes or is derived from, transitively, as the include walk passes it —
		// every class it passes, whether its grammar is spliced or not (a base whose only reading
		// has a Name is derived from all the same). Here and not in the compile, so that a host
		// that comes to include another compiles no parser again; only the reporting, which runs
		// on every keystroke anyway, reads it (GRAM4059).
		//
		// And which hosts the generator reports an error of its own on, by the host and not by where
		// it is said: any reading's or variant's, the host's own (GRAM0002 to GRAM0011, carried in
		// each reading's reports: Parser.Faulted) and an option of an attribute on any declaration of
		// the class under a name it had before 0.3.0 (GRAM0012, RenamedUse.Host). Such a host is told
		// that, and not also that its grammar publishes nothing, which may be all the error left of it.
		var included = context.SyntaxProvider
			.ForAttributeWithMetadataName(
				GramAttribute,
				static (node, _) => node is ClassDeclarationSyntax,
				static (candidate, _) => new EquatableArray<string>(Reached((INamedTypeSymbol)candidate.TargetSymbol)))
			.Collect()
			.Combine(renamed.Select(static (input, _) => new EquatableArray<string>([.. input.Left
				.SelectMany(static one => one.Items)
				.Concat(input.Right.Items)
				.Select(static use => use.Host)
				.OfType<string>()
				.Distinct(StringComparer.Ordinal)
				.OrderBy(static one => one, StringComparer.Ordinal)])))
			.Select(static (input, _) => new Reachability(
				new EquatableArray<string>([.. input.Left
					.SelectMany(static one => one.Items.IsDefault ? [] : one.Items)
					.Distinct(StringComparer.Ordinal)
					.OrderBy(static one => one, StringComparer.Ordinal)]),
				input.Right));

		context.RegisterSourceOutput(
			located.Collect().Combine(included).Combine(context.CompilationProvider.Select(static (compilation, _) => compilation.SyntaxTrees.ToImmutableArray())),
			static (production, input) =>
			{
				Dictionary<string, SyntaxTree>? found = null;

				var said  = new HashSet<Said>();
				var trees = input.Right;

				SyntaxTree? TreeOf(string path)
				{
					found ??= trees
						.GroupBy(static tree => tree.FilePath, StringComparer.Ordinal)
						.ToDictionary(static one => one.Key, static one => one.First(), StringComparer.Ordinal);

					return found.TryGetValue(path, out var tree) ? tree : null;
				}

				foreach (var host in input.Left.Left)
					host.Parser.Report(production, host.Site, TreeOf, said);

				foreach (var (parser, site) in PublishesNothing(input.Left.Left, input.Left.Right))
					parser.Report(production, site, TreeOf, said);
			});

	}

	// ── Parsers ──────────────────────────────────────────────────────────────────

	/// <summary>
	/// Grammar text is untrusted input. An unexpected non-fatal exception is a compiler
	/// defect to report, never a reason for Roslyn to disable the generator with CS8785.
	/// </summary>
	static Grammar AskedSafely(Host host, ImmutableArray<GrammarFile> files)
	{
		try
		{
			return Asked(host, files);
		}
		catch (Exception exception) when (Recoverable(exception))
		{
			return Failed(
				new Grammar(host, null, null, default, default, default),
				"reading and analyzing the grammar",
				exception);
		}
	}

	static Grammar AnswerSafely(Grammar grammar, Compilation compilation)
	{
		try
		{
			// A location type that cannot be told a place is said once, on the attribute, rather
			// than as a compiler error in every generated construction that would tell one.
			// It is said where the type is named: on the per-call reading's attribute, where the
			// locations are that reading's.
			if (LocationRefused(grammar.Host, compilation, out var locatesClass, out var locatesGap) is { } refused)
				return grammar with
				{
					Text    = null,
					Reports = new EquatableArray<Report>([
						.. grammar.Reports.Items,
						Report.Of(
							Diagnostics.LocationTypeNotLocatable,
							grammar.Host.LocatedFacade is null ? Site.Attribute : Site.Facade,
							grammar.Host.ClassName,
							refused.Type,
							refused.Locate)]),
				};

			return grammar with
			{
				LocatesClass = locatesClass,
				LocatesGap   = locatesGap,
				Answers = new EquatableArray<Answer>(Questions.Ask(
					grammar.Questions.Items,
					new RoslynSymbolResolver(
						compilation,
						grammar.Host.MetadataName,
						[.. grammar.Host.Includes.Items.Select(static one => one.Imported)],
						grammar.Host.Options.Name,
						grammar.Host.SuffixDeclared,
						grammar.Published.Items))),
			};
		}
		catch (Exception exception) when (Recoverable(exception))
		{
			return Failed(grammar, "answering C# type questions", exception);
		}
	}

	/// <summary>
	/// The location type a reading is compiled with, where it cannot be told a place: neither an
	/// interface nor a class that declares the <c>Locate</c> the reading calls — two integers, or,
	/// where the locations are asked for per call, two or three. Null where there is none, where it
	/// can, or where it cannot be found.
	/// </summary>
	/// <remarks>
	/// An interface's own <c>Locate</c> or one it inherits, which generated code calls through the
	/// interface, so an explicit implementation serves; or a class's, its own or a base's, which it
	/// calls on the class. Found by the method's parameters, never by the type's name.
	/// </remarks>
	/// <param name="isClass">Whether the type is a class, which the constructions call it through.</param>
	/// <param name="takesGap">
	/// Whether a per-call reading tells the start of the gap in front of a value: the type declares
	/// the three-integer <c>Locate</c>, which is called where it declares both.
	/// </param>
	static (string Type, string Locate)? LocationRefused(Host host, Compilation compilation, out bool isClass, out bool takesGap)
	{
		isClass  = false;
		takesGap = true;

		if (host.LocationType is not { } named)
			return null;

		var type = compilation.GetTypeByMetadataName(host.MetadataName)?
			.GetAttributes()
			.SelectMany(static attribute => attribute.NamedArguments)
			.Where(static argument => argument.Key == "LocationType")
			.Select(static argument => argument.Value.Value as INamedTypeSymbol)
			.FirstOrDefault(found => found?.ToDisplayString() == named);

		// A type C# cannot find is the compiler's to report, and is.
		if (type is null || type.TypeKind == TypeKind.Error)
			return null;

		var perCall = host.LocatedFacade is not null;
		var locate  = perCall
			? "void Locate(int at, int length) or void Locate(int at, int length, int gapStart)"
			: "void Locate(int at, int length)";

		IEnumerable<ISymbol> candidates;

		if (type.TypeKind == TypeKind.Interface)
			candidates = type.GetMembers("Locate").Concat(type.AllInterfaces.SelectMany(static inherited => inherited.GetMembers("Locate")));
		else if (type.TypeKind == TypeKind.Class && !type.IsStatic)
		{
			isClass    = true;
			candidates = Bases(type).SelectMany(static one => one.GetMembers("Locate"))
				.Where(method => compilation.IsSymbolAccessibleWithin(method, compilation.Assembly));
		}
		else
			return (named, locate);

		var methods = candidates.OfType<IMethodSymbol>().ToList();

		if (perCall && Declares(methods, 3))
			return null;

		takesGap = false;

		return Declares(methods, 2) ? null : (named, locate);

		static bool Declares(List<IMethodSymbol> methods, int arity)
		{
			return methods.Exists(method =>
				!method.IsStatic &&
				method.ReturnsVoid &&
				method.TypeParameters.Length == 0 &&
				method.Parameters.Length == arity &&
				method.Parameters.All(static parameter => parameter.RefKind == RefKind.None && parameter.Type.SpecialType == SpecialType.System_Int32));
		}

		static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
		{
			for (var at = type; at is not null; at = at.BaseType)
				yield return at;
		}
	}

	/// <summary>The build property that asks for the generation report, as the generator is handed it.</summary>
	const string ReportProperty = "build_property.DotGramReportGeneration";

	/// <summary>
	/// What `DotGramReportGeneration` asked for: <c>none</c>, <c>summary</c> or <c>full</c>, in any case;
	/// <c>true</c> is <c>full</c> and <c>false</c> is <c>none</c>.
	/// </summary>
	/// <remarks>
	/// Anything else is <see cref="Reporting.None"/>, which is also what an unset property means, and is
	/// told once for the compilation (<see cref="IsReportLevel"/>).
	/// </remarks>
	static Reporting Asked(string asked)
	{
		return asked.Trim().ToLowerInvariant() switch
		{
			"full" or "true" => Reporting.Full,
			"summary"        => Reporting.Summary,
			_                => Reporting.None,
		};
	}

	/// <summary>
	/// Whether the property's value is one it takes: <c>none</c>, <c>summary</c>, <c>full</c>, <c>true</c> or
	/// <c>false</c> in any case, or nothing, which is what a project that does not set it hands on.
	/// </summary>
	internal static bool IsReportLevel(string asked)
	{
		return asked.Trim().ToLowerInvariant() is "" or "none" or "summary" or "full" or "true" or "false";
	}

	/// <summary>
	/// Whether one of the author's parts of a type says who may see it. A part that says nothing leaves it to
	/// another part, and where every part says nothing a nested type is private.
	/// </summary>
	static bool StatesAccess(INamedTypeSymbol type)
	{
		return type.DeclaringSyntaxReferences.Any(static reference =>
			reference.GetSyntax() is MemberDeclarationSyntax declaration &&
			declaration.Modifiers.Any(static modifier => modifier.Kind() is
				SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.ProtectedKeyword));
	}

	/// <summary>The symbol under which emitted code carries the counters of the repository's tests.</summary>
	const string CountsSymbol = "DOTGRAM_COUNTS";

	/// <summary>The symbol under which the walk asserts its invariants as it goes.</summary>
	const string ChecksSymbol = "DOTGRAM_CHECKS";

	/// <summary>The symbol under which the engine writes one line per step of the automaton to standard error.</summary>
	const string StepsSymbol = "DOTGRAM_STEPS";

	/// <summary>The symbol under which a test compiles a parser without the memo of failures.</summary>
	const string NoMemoSymbol = "DOTGRAM_NO_MEMO";

	/// <summary>The symbol under which a test compiles a parser without the memo of successes (GramCompilerOptions.MemoiseSuccesses).</summary>
	const string NoSuccessMemoSymbol = "DOTGRAM_NO_SUCCESS_MEMO";

	/// <summary>The symbol under which a test compiles a parser that calls its forwarding rules as written.</summary>
	const string NoCollapseSymbol = "DOTGRAM_NO_COLLAPSE";

	/// <summary>The symbol under which a comparison compiles a parser without settled copies.</summary>
	const string NoSettleSymbol = "DOTGRAM_NO_SETTLE";

	/// <summary>
	/// The symbol under which a measurement compiles every parser counting its steps, as if each grammar
	/// had written <c>MaxSteps = int.MaxValue</c> (<c>DotGramStepsAlways</c>). Not a supported setting.
	/// </summary>
	const string StepsAlwaysSymbol = "DOTGRAM_STEPS_ALWAYS";

	/// <summary>
	/// The symbols under which a measurement compiles every parser counting its work against a budget
	/// (GramCompilerOptions.Fuel): every rule counting its entry, or only the rules that cut every cycle of
	/// the calls. Either counts the steps of every grammar as <see cref="StepsAlwaysSymbol"/> does. Not a
	/// supported setting.
	/// </summary>
	const string FuelAllSymbol = "DOTGRAM_FUEL_ALL";

	/// <inheritdoc cref="FuelAllSymbol"/>
	const string FuelCutSymbol = "DOTGRAM_FUEL_CUT";

	/// <summary>The symbol under which an experiment compiles every publication as the table-driven engine, none by methods (GramCompilerOptions.Direct off).</summary>
	const string EngineSymbol = "DOTGRAM_ENGINE";

	/// <summary>
	/// What the consuming project's parse options say about how every grammar of it is compiled:
	/// the preprocessor symbols a test or a build defines, and the language version.
	/// </summary>
	/// <remarks>
	/// A value, as everything the pipeline carries is, and compared as one: a kept parser is found
	/// by it (<see cref="CompileKey"/>).
	/// </remarks>
	readonly record struct BuildSwitches
	{
		/// <summary>Whether the parsers count their rules' entries (<c>DOTGRAM_COUNTS</c>).</summary>
		public bool Counts { get; init; }

		/// <summary>Whether they may remember where a rule failed (not <c>DOTGRAM_NO_MEMO</c>).</summary>
		public bool Memoises { get; init; }

		/// <summary>Whether they may remember where a rule succeeded (not <c>DOTGRAM_NO_SUCCESS_MEMO</c>).</summary>
		public bool Keeps { get; init; }

		/// <summary>Whether the build asks for traces everywhere (<c>DotGramTrace</c>).</summary>
		public bool Traces { get; init; }

		/// <summary>Whether a rule that only forwards another's value is collapsed (not <c>DOTGRAM_NO_COLLAPSE</c>).</summary>
		public bool Collapses { get; init; }

		/// <summary>Whether a rule ending in a run that gives back gets settled copies (not <c>DOTGRAM_NO_SETTLE</c>).</summary>
		public bool Settles { get; init; }

		/// <summary>Whether the consumer's C# has UTF-8 literals (C# 11 or later).</summary>
		public bool Utf8 { get; init; }

		/// <summary>Whether the checks are written into the parsers (<c>DOTGRAM_CHECKS</c>, GramCompilerOptions.Checks).</summary>
		public bool Checks { get; init; }

		/// <summary>Whether the engine writes its step trace (<c>DOTGRAM_STEPS</c>).</summary>
		public bool Steps { get; init; }

		/// <summary>Where the parsers count their work against a budget (<c>DOTGRAM_FUEL_ALL</c>, <c>DOTGRAM_FUEL_CUT</c>).</summary>
		public FuelPoints Fuel { get; init; }

		/// <summary>Whether every publication is compiled as the table-driven engine (<c>DOTGRAM_ENGINE</c>).</summary>
		public bool Engine { get; init; }

		/// <summary>Whether the compilation sees <c>MaybeNullWhenAttribute</c> (GramCompilerOptions.MaybeNullWhen).</summary>
		public bool MaybeNullWhen { get; init; }

		/// <summary>Whether the compilation sees <c>StringSyntaxAttribute</c> (GramCompilerOptions.StringSyntax).</summary>
		public bool StringSyntax { get; init; }

		/// <summary>The budget of the memo of units, or null where there is none (GramCompilerOptions.MemoUnitBudget).</summary>
		public int? UnitBudget { get; init; }

		/// <summary>Whether a reading's work is told to a hook (GramCompilerOptions.MeasureUnitWork).</summary>
		public bool MeasuresUnits { get; init; }

		/// <summary>Whether what a rule read inside a look is remembered apart (GramCompilerOptions.MemoiseWhileLooking).</summary>
		public bool WhileLooking { get; init; }
	}

	const string MaybeNullWhenAttribute = "System.Diagnostics.CodeAnalysis.MaybeNullWhenAttribute";

	const string StringSyntaxAttribute = "System.Diagnostics.CodeAnalysis.StringSyntaxAttribute";

	/// <summary>
	/// Whether generated code in <paramref name="compilation"/> can name the attribute <paramref name="name"/> by its
	/// full name and mean one type: exactly one type of that name, from the framework or a polyfill, that the
	/// compilation's own assembly may use.
	/// </summary>
	/// <remarks>
	/// Two are as good as none. A polyfill a reference makes visible beside the framework's is an ambiguity the
	/// compiler refuses (CS0433), and one the compilation declares itself beside the framework's is chosen with a
	/// warning (CS0436), an error where warnings are; the generated signature then carries no attribute at all.
	/// </remarks>
	static bool Sees(Compilation compilation, string name)
	{
		var seen = 0;

		foreach (var type in compilation.GetTypesByMetadataName(name))
			if (compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
				seen++;

		return seen == 1;
	}

	/// <summary>What <c>DotGramPositionalFollow</c> asks for: nothing, <c>true</c> or <c>split</c>.</summary>
	enum Positional
	{
		Off,
		Follow,
		Split,
	}

	static Parser CompileSafely(
		Grammar grammar, Reporting reporting, BuildSwitches counting, Positional positional, CancellationToken cancellationToken)
	{
		try
		{
			var parser = Compile(grammar, reporting, counting, positional, cancellationToken);

			// A host whose alias was written with an old name, here or by a grammar it is built on, is told
			// so (GRAM0012), and not that a name that alias reached does not resolve; every other report
			// stands, a name the alias has nothing to do with among them.
			var dropped = grammar.Host.DroppedAliases.Items;

			if (!dropped.IsEmpty)
				parser = parser with
				{
					Reports = new EquatableArray<Report>([.. parser.Reports.Items.Where(one =>
						!Renamed.Explained(one.Id, one.Arguments.Items.FirstOrDefault() ?? "", dropped, grammar.Text))]),
				};

			return parser with
			{
				Unpublished = Unpublished(grammar, parser),
				Faulted     = FaultedHost(grammar.Host, parser),
			};
		}
		catch (Exception exception) when (Recoverable(exception))
		{
			var failed = Failed(grammar, "compiling the recognition graph", exception);

			return new Parser(grammar.Host.Key, null, null, failed.Reports, Faulted: grammar.Host.Identity);
		}
	}

	/// <summary>
	/// The class a grammar is written on, where the grammar publishes nothing — no <c>parse</c>,
	/// <c>find</c> or <c>yield</c> of any visibility — and nothing else is wrong with it: such a
	/// grammar is only of use included, which the build tells once every host is known
	/// (<see cref="PublishesNothing"/>). Null for a <c>[GramParserVariant]</c>, which compiles a
	/// grammar its class's <c>[Gram]</c> answers for, and for one that says <c>ExportGrammar = true</c>,
	/// which is what a grammar for other assemblies to include writes.
	/// </summary>
	static string? Unpublished(Grammar grammar, Parser parser)
	{
		var host = grammar.Host;

		if (host.Variant ||
			host.Options.ExportGrammarWritten == true ||
			grammar.Text is null ||
			grammar.PublishesAny ||
			parser.Reports.Items.Any(static report => report.Severity == DiagnosticSeverity.Error))
		{
			return null;
		}

		return host.Identity;
	}

	/// <summary>The host's identity where a reading of it reports an error, any of them; null where none does.</summary>
	static string? FaultedHost(Host host, Parser parser)
	{
		return parser.Reports.Items.Any(static report => report.Severity == DiagnosticSeverity.Error) ? host.Identity : null;
	}

	/// <summary>
	/// GRAM4059 for every grammar that publishes nothing (<see cref="Parser.Unpublished"/>) and that no
	/// <c>[Gram]</c> class of the compilation includes or is derived from: once per class, whichever of
	/// its readings says it first.
	/// </summary>
	static IEnumerable<(Parser Parser, Site Site)> PublishesNothing(ImmutableArray<Located> hosts, Reachability reachability)
	{
		var reachable = new HashSet<string>(reachability.Included.Items.IsDefault ? [] : reachability.Included.Items, StringComparer.Ordinal);
		var said      = new HashSet<string>(StringComparer.Ordinal);

		// A host the generator reports an error on of its own, in any reading or on the class, is told
		// that, and nothing more here.
		if (!reachability.Faulted.Items.IsDefault)
			said.UnionWith(reachability.Faulted.Items);

		foreach (var host in hosts)
			if (host.Parser.Faulted is { } faulted)
				said.Add(faulted);

		foreach (var host in hosts)
			if (host.Parser.Unpublished is { } identity && !reachable.Contains(identity) && said.Add(identity))
				yield return (
					host.Parser with
					{
						Reports = new EquatableArray<Report>([
							Report.Of(Diagnostics.GrammarPublishesNothing, Site.Attribute, NameOf(identity))]),
					},
					host.Site);
	}

	/// <summary>
	/// Every class a <c>[Gram]</c> class of the compilation reaches, and the classes the generator
	/// reports an option under its 0.2 name on (GRAM0012), each by <see cref="IdentityOf"/>.
	/// </summary>
	readonly record struct Reachability(EquatableArray<string> Included, EquatableArray<string> Faulted);

	/// <summary>What the one walk for the old names found at a node: an alias of the old <c>[GramOptions]</c>, or the uses of old names bound there.</summary>
	readonly record struct RenamedNode(string? Alias, EquatableArray<RenamedUse> Uses);

	/// <summary>
	/// A class as GRAM4059 tells one from another: its assembly, and its definition fully qualified —
	/// <c>Lib&lt;T&gt;</c> for <c>Lib&lt;int&gt;</c> too, and <c>Outer&lt;T&gt;.Lib</c> for a class nested in a
	/// constructed one — so that a class of a referenced assembly is never one of this compilation's of
	/// the same name, and a constructed generic is the class it is made of.
	/// </summary>
	internal static string IdentityOf(INamedTypeSymbol type)
	{
		return (type.ContainingAssembly?.Identity.ToString() ?? "") + IdentitySeparator +
			type.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
	}

	/// <summary>What divides a class's assembly from its name in <see cref="IdentityOf"/>.</summary>
	const string IdentitySeparator = "|";

	/// <summary>The class's name in <see cref="IdentityOf"/>, as a message says it.</summary>
	static string NameOf(string identity)
	{
		var name = identity.Substring(identity.IndexOf(IdentitySeparator, StringComparison.Ordinal) + 1);

		return name.StartsWith(GlobalPrefix, StringComparison.Ordinal) ? name.Substring(GlobalPrefix.Length) : name;
	}

	/// <summary>
	/// Every class a host is built on, by <see cref="IdentityOf"/>: every one the include walk passes,
	/// its bases and what any of them includes, whether a grammar of it is spliced or not.
	/// </summary>
	static ImmutableArray<string> Reached(INamedTypeSymbol host)
	{
		var reached = new SortedSet<string>(StringComparer.Ordinal);

		GramIncludes.Walk(host, passed => reached.Add(IdentityOf(passed)));

		// Never the host itself, which an include of a constructed form of it would reach.
		reached.Remove(IdentityOf(host));

		return [.. reached];
	}

	/// <summary>
	/// Whether a grammar publishes anything of its own: a <c>parse</c>, <c>find</c> or <c>yield</c>
	/// anywhere in the text the host wrote, inside a namespace of it too, and none an include spliced in.
	/// </summary>
	static bool PublishesOwn(IReadOnlyList<DotGram.Grammar.Parsing.Decl> declarations, int own)
	{
		foreach (var declaration in declarations)
			switch (declaration)
			{
				case DotGram.Grammar.Parsing.Decl.Publish publish when publish.At.Position < own:
					return true;

				case DotGram.Grammar.Parsing.Decl.Namespace space when space.At.Position < own && PublishesOwn(space.Decls, own):
					return true;
			}

		return false;
	}

	/// <summary>Whether a build asked for the parsers kept from earlier compilations, and how.</summary>
	enum Caching
	{
		On,
		Off,
		Verify,
	}

	/// <summary>Everything the compile reads, as values: what a kept parser is found by.</summary>
	/// <remarks>
	/// Exactly the arguments of <see cref="Compile"/>: the grammar — the host, its joined text and
	/// paths, the questions and the answers the compilation gave to them — and the three things the
	/// build says about how to compile it. The same equality the incremental pipeline already
	/// trusts to skip the compile within one driver, so keeping a parser across drivers adds no
	/// second notion of "the same input". <paramref name="Generator"/> is which build of the
	/// generator compiled it: implied already, since every loaded assembly of the generator has a
	/// cache of its own, and written down so that nothing has to know that.
	/// </remarks>
	readonly record struct CompileKey(
		Grammar    Grammar,
		Reporting  Reporting,
		BuildSwitches Counting,
		Positional Positional,
		Guid       Generator);

	/// <summary>
	/// The parsers compiled in this process, kept for the next compilation that asks for one of them.
	/// </summary>
	/// <remarks>
	/// A command-line build after an edit to C# alone compiles every grammar of the project again
	/// — the answers come out the same, but no driver is kept between two builds to know it — and
	/// that compile is most of the generator's time: seconds for a grammar of a thousand rules. The
	/// compiler server keeps this assembly loaded, so the parser kept here is found again.
	/// <para>
	/// The budget is forty million characters, 80 MB as .NET holds them: what the SQL parsers of
	/// DotGram.Sql hold, the largest this repository has, with room for them to grow. Counted, those
	/// are 23 million in five entries, most of it the parsers' text — T-SQL's alone is eleven million
	/// — and its two target frameworks hold them once: their parsers are one text (both see a
	/// MaybeNullWhenAttribute: net10.0 the framework's, netstandard2.0 the one DotGram.Sql declares
	/// itself, since a polyfill generator's is out of this one's sight), so the two compilations ask
	/// the same question and keep one answer. Their questions and answers are ten thousand between the
	/// grammars. A smaller budget keeps them apart, and each build compiles a grammar again. No
	/// larger, though: a long-lived server is shared by every project and every checkout on the
	/// machine, and each build of the generator it loads has a cache of its own. Two target
	/// frameworks of one project whose texts are the same hold them once (Shared). The large strings
	/// are counted exactly and the rest — the
	/// questions and answers, the diagnostics — by an estimate (WeightOf), so that a grammar whose
	/// C# types have thousands of members weighs what it holds; and no more than 64 entries are
	/// kept, whatever they weigh. A generator built again in the same place does not add a second
	/// cache beside the first: when that was measured, each build after such a change ran in a new
	/// compiler server process.
	/// </para>
	/// </remarks>
	static readonly CompileCache<CompileKey, Parser> Compiled = new(
		budget:   40_000_000,
		capacity: 64,
		strings:  static (key,    parser) => StringsOf(key, parser),
		weight:   static (key,    parser) => WeightOf(key, parser),
		share:    static (parser, kept)   => Shared(parser, kept));

	static readonly Guid GeneratorBuild = typeof(GramGenerator).Assembly.ManifestModule.ModuleVersionId;

	/// <summary>
	/// What a test asks of the compilations made in the flow that set it: a change to the options each grammar is compiled
	/// with, and what each compiled to. Null, and nothing asked, everywhere else.
	/// </summary>
	/// <remarks>
	/// The options a build can set are the attribute's and the build's properties, and neither offers the switches a test
	/// holds the machines to one another with (<c>Direct</c>, <c>Flat</c>, <c>PrefixTables</c>). A test that compiles a
	/// package of the repository through the generator, as its build does, sets them here; a probed compile is never kept
	/// for another (<see cref="CompileCached"/>).
	/// </remarks>
	internal static readonly System.Threading.AsyncLocal<Probe?> Probing = new();

	/// <summary>What <see cref="Probing"/> asks: <paramref name="tune"/> before each compile, <paramref name="compiled"/> after it, with the options it was compiled with.</summary>
	internal sealed class Probe(Action<GramCompilerOptions>? tune, Action<GramCompilerOptions, GramCompilation>? compiled)
	{
		public Action<GramCompilerOptions>? Tune { get; } = tune;

		public Action<GramCompilerOptions, GramCompilation>? Compiled { get; } = compiled;
	}

	/// <summary>
	/// <see cref="CompileSafely"/>, or the parser an earlier compilation in this process made of the
	/// same input.
	/// </summary>
	/// <remarks>
	/// A compile the token ends throws, and nothing is kept of it: what it would have made is not known.
	/// </remarks>
	static Parser CompileCached(
		Grammar grammar, Reporting reporting, BuildSwitches counting, Positional positional, Caching caching,
		CancellationToken cancellationToken)
	{
		// No text is a grammar that never got as far as the compile, which only hands its reports on; a probed one is a
		// test's, which asks for its own options and must not be answered from the compilations made without them.
		if (caching == Caching.Off || grammar.Text is null || Probing.Value is not null)
			return CompileSafely(grammar, reporting, counting, positional, cancellationToken);

		var key = new CompileKey(grammar, reporting, counting, positional, GeneratorBuild);

		if (Compiled.TryGet(key, out var kept))
			return caching == Caching.Verify ? Verified(key, kept, cancellationToken) : kept;

		var parser = CompileSafely(grammar, reporting, counting, positional, cancellationToken);

		// A compile that failed inside is a defect, and is answered again next time rather than
		// remembered: it may have been the moment and not the input.
		if (!parser.Reports.Items.Any(static report => report.Id == Diagnostics.InternalFailure.Id))
			Compiled.Add(key, Recalled(parser));

		return parser;
	}

	/// <summary>
	/// A kept parser held to a fresh compile of its own input: where the two differ, something the
	/// compile reads is missing from <see cref="CompileKey"/>, and the build fails saying so.
	/// </summary>
	static Parser Verified(CompileKey key, Parser kept, CancellationToken cancellationToken)
	{
		var fresh = CompileSafely(key.Grammar, key.Reporting, key.Counting, key.Positional, cancellationToken);

		if (Recalled(fresh) == kept)
			return kept with { Summary = Recalled(kept.Summary, "cached and verified") };

		Compiled.Remove(key);

		var reports = ImmutableArray.CreateBuilder<Report>();

		reports.AddRange(fresh.Reports.Items);
		reports.Add(Report.Of(
			Diagnostics.InternalFailure,
			Site.Attribute,
			"verifying the parser kept from an earlier compilation",
			"DotGram.Generation.CompileCache",
			"it differs from a fresh compile of the same input: " + Difference(kept, Recalled(fresh))));

		return fresh with { Reports = Values(reports) };
	}

	/// <summary>Which part of two parsers differs, for the message that says they do.</summary>
	static string Difference(Parser kept, Parser fresh)
	{
		return
			kept.Text    != fresh.Text    ? "the text" :
			kept.Parts   != fresh.Parts   ? "the parts" :
			kept.Reports != fresh.Reports ? "the diagnostics" :
			kept.Detail  != fresh.Detail  ? "the detail of the report" :
			"the summary or the names";
	}

	/// <summary>The parser as it is kept: the report's line says it was not compiled this time.</summary>
	static Parser Recalled(Parser parser)
	{
		return parser with { Summary = Recalled(parser.Summary, "cached") };
	}

	/// <summary>
	/// The report's line with the time the compile took replaced by <paramref name="instead"/>: that
	/// time is the line's last item, and a parser taken from the cache took none of it.
	/// </summary>
	static string? Recalled(string? summary, string instead)
	{
		var timing = summary?.LastIndexOf(", ", StringComparison.Ordinal) ?? -1;

		return timing < 0 ? summary : summary!.Substring(0, timing + 2) + instead;
	}

	/// <summary>
	/// The parser with its text the very string a kept parser already holds, where one holds the same:
	/// two target frameworks whose answers differ in nothing the parser spells compile the same text,
	/// and the second keeps no copy of it.
	/// </summary>
	static Parser Shared(Parser parser, IEnumerable<Parser> kept)
	{
		if (parser.Text is not { } text)
			return parser;

		foreach (var other in kept)
			if (other.Text is { } same && same.Length == text.Length && !ReferenceEquals(same, text) && string.Equals(same, text, StringComparison.Ordinal))
				return parser with { Text = same };

		return parser;
	}

	/// <summary>
	/// The large strings of an entry, which the budget counts exactly: the grammar, what it compiled
	/// into, and what the diagnostics quote of it.
	/// </summary>
	static IEnumerable<string?> StringsOf(CompileKey key, Parser parser)
	{
		yield return key.Grammar.Text;
		yield return key.Grammar.Host.Literal;
		yield return parser.Text;
		yield return parser.Summary;
		yield return parser.Detail;

		foreach (var part in parser.Parts.Items)
			yield return part.Text;

		foreach (var report in key.Grammar.Reports.Items.Concat(parser.Reports.Items))
		{
			yield return report.Grammar;
			yield return report.Written;
		}
	}

	/// <summary>
	/// Everything else an entry holds, in characters, as an estimate: the questions, the answers with
	/// the members and parameters they list, the diagnostics and the pieces.
	/// </summary>
	/// <remarks>
	/// The questions and answers are counted by the room their elements take in their arrays and not
	/// by the names in them, which a grammar's thousands of questions share among a few hundred
	/// types: the SQL:2023 grammar asks 8,172. The members and parameters an answer lists, and the
	/// diagnostics, are small objects with strings of their own, counted as such. Not exact, and not
	/// meant to be: it is what makes a key weigh what it holds.
	/// </remarks>
	static long WeightOf(CompileKey key, Parser parser)
	{
		var grammar = key.Grammar;
		var weight  = (long)ObjectWeight * (4 + grammar.Pieces.Items.Length + parser.Parts.Items.Length)
			+ (long)QuestionWeight * grammar.Questions.Items.Length
			+ (long)AnswerWeight   * grammar.Answers.Items.Length;

		foreach (var answer in grammar.Answers.Items)
		{
			foreach (var constructor in answer.Constructors.Items)
			{
				weight += ObjectWeight;

				foreach (var parameter in constructor.Items)
					weight += ObjectWeight + parameter.Name.Length + parameter.Type.Length;
			}

			if (answer.Properties.Items.Length > 0)
				weight += ObjectWeight;

			// The names a Fitting answer lists are the questions' own strings: only the array is its own.
			if (answer.Fits.Items.Length > 0)
				weight += ObjectWeight + (long)ReferenceWeight * answer.Fits.Items.Length;

			foreach (var member in answer.Properties.Items)
				weight += ObjectWeight + member.Name.Length + member.Type.Length;
		}

		foreach (var report in grammar.Reports.Items.Concat(parser.Reports.Items))
		{
			weight += 4 * ObjectWeight + report.Id.Length + report.Title.Length + report.MessageFormat.Length + (report.FilePath?.Length ?? 0);

			foreach (var argument in report.Arguments.Items)
				weight += ObjectWeight + argument.Length;
		}

		return weight;
	}

	/// <summary>A small object's header and fields, in characters: about 24 bytes.</summary>
	const int ObjectWeight = 12;

	/// <summary>A <see cref="Question"/> in its array, in characters: 24 bytes.</summary>
	const int QuestionWeight = 12;

	/// <summary>An <see cref="Answer"/> in its array, in characters: 64 bytes.</summary>
	const int AnswerWeight = 32;

	/// <summary>A reference in an array, in characters: 8 bytes.</summary>
	const int ReferenceWeight = 4;

	static bool IsTrue(AnalyzerConfigOptionsProvider options, string property)
	{
		return options.GlobalOptions.TryGetValue(property, out var value) &&
			string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
	}

	static bool Recoverable(Exception exception)
	{
		return exception is not OperationCanceledException and not OutOfMemoryException;
	}

	static Grammar Failed(Grammar grammar, string stage, Exception exception)
	{
		var reports = ImmutableArray.CreateBuilder<Report>();

		reports.AddRange(grammar.Reports.Items);
		reports.Add(Report.Of(
			Diagnostics.InternalFailure,
			Site.Attribute,
			stage,
			exception.GetType().FullName ?? exception.GetType().Name,
			exception.Message));

		// Stop this host here. Continuing with partial questions or answers would only turn
		// one defect into a cascade from the next stage.
		return grammar with
		{
			Text      = null,
			Questions = default,
			Answers   = default,
			Reports   = Values(reports),
		};
	}

	/// <summary>How much a build asked the generator to say about what it did.</summary>
	/// <remarks>
	/// Three levels and not a switch, because the two answers people want are different: a build
	/// wants to know the generator ran, and a measurement wants everything it decided. The middle
	/// one is what a repository leaves on, and the last costs analysis — the carriers are worked
	/// out for the report and for nothing else.
	/// </remarks>
	enum Reporting
	{
		None,
		Summary,
		Full,
	}

	/// <summary>
	/// What makes two diagnostics one: the identifier, severity and message, and where in which
	/// grammar it was found.
	/// </summary>
	/// <remarks>
	/// Where in the grammar, and not where Roslyn places it: a grammar that cannot be mapped into
	/// its attribute — a constant named there rather than a literal — places every diagnostic on
	/// the whole attribute, so two mistakes at two places in it would read as one, and a second
	/// reading places the same mistake on an attribute of its own, so one would read as two.
	/// <para>
	/// A report about the host rather than its grammar — the Roslyn shell's own, which carries no
	/// grammar text — is told apart by where Roslyn places it, the reading's own attribute.
	/// </para>
	/// </remarks>
	readonly record struct Said(
		string Id, DiagnosticSeverity Severity, string Message, string? Path, Place? Grammar, int Position, int Length,
		Location? Host);

	/// <summary>
	/// Everything one host produced, as values: the file to add and the diagnostics to
	/// report.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A <c>Diagnostic</c> is built at delivery rather than carried, because building it
	/// needs a <c>DiagnosticDescriptor</c> and a <c>Location</c>, and what those compare
	/// as is not this file's business to depend on. The pieces are strings and numbers,
	/// which compare the way arithmetic does.
	/// </para>
	/// <para>
	/// As the compile leaves it, the text of a grammar written into an attribute has a mark
	/// where each <c>#line</c>'s number goes, and <see cref="Summary"/> a hole for the size of
	/// the text; <see cref="PlacedAt"/> fills both in.
	/// </para>
	/// </remarks>
	/// <param name="Key">The host it came from, to find where that host is written.</param>
	/// <param name="Marked">
	/// Whether any mark in the text is the compile's. False where the grammar holds the mark's
	/// character itself, and then nothing in the text is rewritten.
	/// </param>
	/// <param name="Shared">
	/// Where the host has several readings, what of the types written once for all of them this one
	/// needs, and where they go.
	/// </param>
	/// <param name="Unpublished">
	/// The class, as an include names it, where the grammar publishes nothing (<see cref="GramGenerator.Unpublished"/>);
	/// null otherwise.
	/// </param>
	/// <param name="Faulted">
	/// The class, as <see cref="GramGenerator.IdentityOf"/> names it, where this reading reports an error:
	/// its grammar's, or the host's own; null otherwise. No reading of the class is then told GRAM4059.
	/// </param>
	readonly record struct Parser(string Key, string? HintName, string? Text, EquatableArray<Report> Reports, EquatableArray<GeneratedSource> Parts = default, string? Summary = null, string? Detail = null, bool Marked = false, SharedTypesOf? Shared = null, string? Unpublished = null, string? Faulted = null)
	{
		/// <summary>The diagnostics, which need a tree to point into and so cannot be cached.</summary>
		/// <param name="said">
		/// What every host reported so far: one already there is not said again.
		/// </param>
		public void Report(
			SourceProductionContext context, Site site, Func<string, SyntaxTree?> treeOf,
			HashSet<Said> said)
		{
			foreach (var report in Reports.Items)
				try
				{
					var diagnostic = report.ToRoslyn(treeOf, site);

					if (said.Add(new Said(
						diagnostic.Id, diagnostic.Severity, diagnostic.GetMessage(CultureInfo.InvariantCulture),
						report.FilePath, report.FilePath is null ? site.GrammarOf(report.Anchor) : null,
						report.Position, report.Length,
						report.Grammar is null && report.FilePath is null ? diagnostic.Location : null)))
					{
						context.ReportDiagnostic(diagnostic);
					}
				}
				catch (Exception exception) when (Recoverable(exception))
				{
					context.ReportDiagnostic(InternalDiagnostic(
						"delivering a grammar diagnostic", exception, site.PlaceOf(report.Anchor), treeOf));
				}

		}

		/// <summary>The parser with where its host is written written into it.</summary>
		/// <remarks>
		/// The step an edit that moves the attribute re-runs instead of the compile: a pass over
		/// the text. Handed back as it is where there is nothing to write, which is every grammar
		/// from a <c>.gram</c> file and every one whose C# has no <c>#line</c>.
		/// </remarks>
		public Parser PlacedAt(Site site)
		{
			if (Text is null)
				return this;

			var path  = site.Path ?? "";
			var text  = Marked ? CSharpEmitter.Placed(Text, path, site.Line, site.Column) : Text;
			var parts = !Marked ? Parts : new EquatableArray<GeneratedSource>(
			[
				.. Parts.Items.Select(part => part with { Text = CSharpEmitter.Placed(part.Text, path, site.Line, site.Column) }),
			]);

			return ReferenceEquals(text, Text) && Summary is null && parts == Parts
				? this
				: this with
				{
					Text    = text,
					Parts   = parts,
					Summary = Summary is null
						? null
						: string.Format(CultureInfo.InvariantCulture, Summary, Encoding.UTF8.GetByteCount(text)),
				};
		}

		/// <summary>
		/// The generated file, which depends on nothing outside the compiled value and so is added
		/// again only when that value changes.
		/// </summary>
		public void Deliver(SourceProductionContext context)
		{
			if (HintName is not null && Text is not null)
				try
				{
					context.AddSource(HintName, Text);
					for (var part = 0; part < Parts.Items.Length; part++)
						context.AddSource(HintName.Substring(0, HintName.Length - 5) + $".part-{part + 1:D4}.g.cs", Parts.Items[part].Text);

					if (Summary is not null)
						context.AddSource(HintName + ".DotGramReport.g.cs", "// " + Summary + "\n");

					// A file of its own rather than more lines in that one, so that the build can
					// print the two at two importances without reading what it prints.
					if (Detail is not null)
						context.AddSource(HintName + ".DotGramReportDetail.g.cs", "// " + Detail + "\n");
				}
				catch (Exception exception) when (Recoverable(exception))
				{
					context.ReportDiagnostic(InternalDiagnostic(
						"adding generated C# to the compilation", exception, null, static _ => null));
				}
		}
	}

	/// <summary>A compiled parser and where its host is written, met at the end of the pipeline.</summary>
	readonly record struct Located(Parser Parser, Site Site);

	/// <summary>
	/// What one reading of a host with several needs of the types written once for all of them
	/// (CSharpEmitter.SharedTypes), and the host they are written into.
	/// </summary>
	/// <param name="HintName">The file they are written into, one a host.</param>
	/// <param name="SpanDeclared">Whether the host declares a part of the span itself.</param>
	/// <param name="InputDeclared">And of the view of the input a recognizer takes.</param>
	/// <param name="MaxRetained">The default of the limits this reading reads from the host, where it shares them.</param>
	/// <param name="Stacks">The same, of the extra stacks.</param>
	/// <param name="Steps">The same, of the steps, where the readings count them; null where they do not.</param>
	readonly record struct SharedTypesOf(
		string HintName, string? Namespace, string ClassName, SharedNeeds Needs, bool SpanDeclared, bool InputDeclared, int MaxRetained, int Stacks, int? Steps);

	/// <summary>
	/// The files of the hosts with several readings: each host's types, each written where one of
	/// its readings needs it.
	/// </summary>
	static EquatableArray<GeneratedSource> SharedTypes(ImmutableArray<SharedTypesOf?> readings)
	{
		var files = ImmutableArray.CreateBuilder<GeneratedSource>();

		foreach (var host in readings.OfType<SharedTypesOf>().GroupBy(static one => one.HintName, StringComparer.Ordinal).OrderBy(static one => one.Key, StringComparer.Ordinal))
		{
			var first = host.First();
			var needs = SharedNeeds.None;

			foreach (var reading in host)
				needs |= reading.Needs;

			// Every reading that shares the limits says the same defaults, the first reading's (Host.SharesLimits).
			var limits = host.FirstOrDefault(static reading => (reading.Needs & SharedNeeds.Limits) != 0);

			if (needs != SharedNeeds.None)
				files.Add(new GeneratedSource(
					host.Key, CSharpEmitter.SharedTypes(first.Namespace, first.ClassName, needs, first.SpanDeclared, first.InputDeclared, limits.MaxRetained, limits.Stacks, limits.Steps)));
		}

		return new EquatableArray<GeneratedSource>(files.ToImmutable());
	}

	/// <summary>The place that comes first in the project: by file, then by where in it.</summary>
	static Place? Foremost(ImmutableArray<Place?> places)
	{
		Place? first = null;

		foreach (var place in places)
		{
			if (place is not { } one)
				continue;

			if (first is { } best)
			{
				var order = string.CompareOrdinal(one.Path, best.Path);

				if (order > 0 || order == 0 && one.Span.Start >= best.Span.Start)
					continue;
			}

			first = one;
		}

		return first;
	}

	/// <summary>Every host's <see cref="Site"/>, by its key.</summary>
	/// <remarks>
	/// Not a value that compares: it is rebuilt only when some site changed, and then everything
	/// that reads it has to look again anyway.
	/// </remarks>
	static Dictionary<string, Site> Sites(ImmutableArray<Site> all)
	{
		var sites = new Dictionary<string, Site>(all.Length, StringComparer.Ordinal);

		foreach (var site in all)
			sites[site.Key] = site;

		return sites;
	}

	static Diagnostic InternalDiagnostic(string stage, Exception exception, Place? location, Func<string, SyntaxTree?> treeOf)
	{
		return Diagnostic.Create(
			Diagnostics.InternalFailure,
			location?.ToLocation(treeOf) ?? Location.None,
			stage,
			exception.GetType().FullName ?? exception.GetType().Name,
			exception.Message);
	}

	/// <summary>
	/// One host's grammar, found and read, with the questions its C# names raise and —
	/// once the middle stage has run — what the host said about them.
	/// </summary>
	/// <remarks>
	/// Every field is a value, which is the point: this is what the expensive stage is
	/// cached on.
	/// </remarks>
	readonly record struct Grammar(
		Host                     Host,
		string?                  Text,
		string?                  Path,
		EquatableArray<Question> Questions,
		EquatableArray<Answer>   Answers,
		EquatableArray<Report>   Reports,
		EquatableArray<Piece>    Pieces = default,
		EquatableArray<string>   Published = default,
		bool                     LocatesClass = false,
		bool                     LocatesGap = true,
		bool                     PublishesAny = false);

	/// <summary>
	/// One grammar inside the joined text, and everything needed to put a position in it
	/// back where it was written.
	/// </summary>
	/// <remarks>
	/// The joining happens in the cheap stage, where the additional files are; the placing
	/// happens in the third, where the diagnostics are. This is what travels between them,
	/// and both a <c>#line</c> and a squiggle are built from the same one — working out
	/// which grammar a position came from twice, from two sets of numbers, is how the two
	/// come to disagree.
	/// </remarks>
	/// <param name="Anchor">
	/// The attribute a report from this piece falls back to, and whose literal
	/// <paramref name="Literal"/> is, as a <see cref="Site"/> anchor: where it is written is not
	/// the compile's to know (D145).
	/// </param>
	readonly record struct Piece(
		int     Start,
		int     Length,
		string? Path,
		string? Literal,
		int     Anchor);

	/// <summary>
	/// Stage one: find the grammar and work out what it needs to know about the host's C#.
	/// No compilation, so this is cached on the grammar text and the host alone.
	/// </summary>
	static Grammar Asked(Host host, ImmutableArray<GrammarFile> files)
	{
		var reports = ImmutableArray.CreateBuilder<Report>();

		if (!host.IsPartial)
		{
			reports.Add(Report.Of(Diagnostics.HostNotPartial, Site.Attribute, host.ClassName));

			return new Grammar(host, null, null, default, default, Values(reports));
		}

		// Said before the grammar is read, because it is about the host rather than about
		// the grammar, and because a name that cannot be a namespace would otherwise reach
		// the splice and come back as a parse error in a text nobody wrote.
		if (host.Options.DefaultAlias is { } included && !IsIdentifier(included))
			reports.Add(Report.Of(
				Diagnostics.InvalidIncludedName, Site.Attribute, host.ClassName, included));

		// Said about the host for the same reason: a scope named twice, or named with
		// something that is not a class's name, is settled before a grammar is read.
		// A further reading names its class, always: without one it has no scope to be compiled into.
		if (host.Variant && host.Options.Name is not { Length: > 0 })
		{
			reports.Add(Report.Of(Diagnostics.InvalidGrammarScope, Site.Attribute, host.ClassName, host.Options.Name ?? ""));

			return new Grammar(host, null, null, default, default, Values(reports));
		}

		if (host.Repeated)
		{
			reports.Add(Report.Of(Diagnostics.RepeatedGrammarScope, Site.Attribute, host.ClassName));

			return new Grammar(host, null, null, default, default, Values(reports));
		}

		if (host.Options.Name is { Length: > 0 } scope && !IsClassName(scope))
		{
			reports.Add(Report.Of(Diagnostics.InvalidGrammarScope, Site.Attribute, host.ClassName, scope));

			return new Grammar(host, null, null, default, default, Values(reports));
		}

		// A limit or a capacity of nothing is no reading of any input: say so where it is
		// written, rather than let every call throw ArgumentOutOfRangeException. A count of
		// stacks below nought is no count at all; nought itself is a limit. So is a count of steps.
		if (host.Options.MaxSteps < 0)
		{
			reports.Add(Report.Of(
				Diagnostics.BufferOptionOutOfRange, Site.Attribute, nameof(GramHostOptions.MaxSteps),
				host.Options.MaxSteps.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), " is negative; it has to be 0 or more"));

			return new Grammar(host, null, null, default, default, Values(reports));
		}

		if (host.Options.MaxExtraStacks < 0)
		{
			reports.Add(Report.Of(
				Diagnostics.BufferOptionOutOfRange, Site.Attribute, nameof(GramHostOptions.MaxExtraStacks),
				host.Options.MaxExtraStacks.ToString(System.Globalization.CultureInfo.InvariantCulture), " is negative; it has to be 0 or more"));

			return new Grammar(host, null, null, default, default, Values(reports));
		}

		foreach (var (option, value) in new[] { (nameof(GramHostOptions.MaxBufferedInputLength), host.Options.MaxBufferedInputLength), (nameof(GramHostOptions.InitialBufferSize), host.Options.InitialBufferSize) })
		{
			if (value > 0)
				continue;

			reports.Add(Report.Of(Diagnostics.BufferOptionOutOfRange, Site.Attribute, option, value.ToString(System.Globalization.CultureInfo.InvariantCulture), " reads no input; it has to be at least 1"));

			return new Grammar(host, null, null, default, default, Values(reports));
		}

		if (!TryResolveGrammar(reports, host, files, out var own, out var path))
			return new Grammar(host, null, null, default, default, Values(reports));

		// What [GramClassify] names, held to the grammar as written — the binder the editor reports
		// the same identifiers from, at the same places (ClassificationTargets).
		if (host.Classified.Items.Length > 0)
		{
			var targets = ClassificationTargets.Bind(own, host.Classified.Items, RoslynCSharpScanner.Instance);

			for (var index = 0; index < targets.Count; index++)
				if (targets[index].Id is { } id)
					reports.Add(Report.Of(
						Diagnostics.DescriptorFor(id, DiagnosticCatalog.TitleOf(id), "{0}", DiagnosticSeverity.Warning),
						Site.Classify(index),
						targets[index].Message!));
		}

		// What the host inherits, joined onto the end of its own — which is where it goes
		// so that the text somebody is editing keeps the offsets it always had
		// (GrammarSplice). A base whose grammar cannot be found is reported against the
		// class that declares it and left out; the rest still compiles, and what it was
		// going to provide comes back as ordinary undefined names.
		var parts   = new List<GrammarSplice.Part>();
		var bases   = new List<(Included Included, int Anchor)>();

		for (var index = 0; index < host.Includes.Items.Length; index++)
		{
			var inherited = host.Includes.Items[index];
			var anchor    = inherited.Placed ? Site.Include(index) : Site.None;

			// The file first, so that a grammar somebody can still edit is the one whose
			// offsets a diagnostic points into. What the assembly carries is the fallback and
			// is the only thing there is across a reference — reported against nothing rather
			// than reported twice, which is why the first attempt keeps its own list.
			var aside = ImmutableArray.CreateBuilder<Report>();

			// Except for a class of a referenced assembly that carries its grammar: that text is
			// the grammar the assembly was compiled from and ships with, and a file of the same
			// name here is somebody else's — a fixture, a copy, another project's. The assembly's
			// is read, and a local file that says something else is told of (GRAM0017). The order
			// is GramIncludes.Choose, which the editors take too.
			string? inheritedText = null;
			string? inheritedPath = null;

			var origin = GramIncludes.Choose(
				inherited.Placed,
				inherited.Portable,
				() => TryResolveGrammar(
					aside,
					inherited.Source,
					SimpleNameOf(inherited.ClassName),
					inherited.ClassName,
					anchor,
					files,
					out inheritedText,
					out inheritedPath));

			switch (origin)
			{
				case IncludedGrammarOrigin.Carried:
					var carried = inherited.Portable!;

					if (!inherited.Placed &&
						TryResolveGrammar(
							ImmutableArray.CreateBuilder<Report>(),
							inherited.Source,
							SimpleNameOf(inherited.ClassName),
							inherited.ClassName,
							anchor,
							files,
							out var local,
							out var localPath) &&
						localPath is not null &&
						!string.Equals(Normalized(local), Normalized(carried), StringComparison.Ordinal))
					{
						reports.Add(Report.Of(
							Diagnostics.LocalFileNotReferencedGrammar,
							Site.Attribute,
							localPath,
							inherited.ClassName));
					}

					// Carried by the assembly and written nowhere, so no literal of any file is it: a
					// report in it lands on the attribute rather than being looked for in a spelling
					// it was never in.
					parts.Add(new GrammarSplice.Part(carried, inherited.Name, null));
					bases.Add((inherited with { Source = null, Literal = null }, anchor));
					break;

				case IncludedGrammarOrigin.Resolved:
					parts.Add(new GrammarSplice.Part(inheritedText!, inherited.Name, null));
					bases.Add((inherited with { Source = inheritedPath }, anchor));
					break;

				default:
					reports.AddRange(aside);
					break;
			}
		}

		// Each include is spliced into a namespace named after it, and that is the whole of
		// why one grammar's rules cannot collide with another's. Two under one name are one
		// namespace, and then they can — reported here, where the names are still names,
		// rather than later as a duplicate rule in a namespace nobody wrote.
		foreach (var group in bases.GroupBy(static one => one.Included.Name, StringComparer.Ordinal))
		{
			if (group.Count() < 2)
				continue;

			var first = group.First().Anchor;

			reports.Add(Report.Of(
				Diagnostics.RepeatedIncludedName,
				first == Site.None ? Site.Attribute : first,
				host.ClassName,
				string.Join(" and ", group.Select(static one => SimpleNameOf(one.Included.ClassName))),
				group.Key));
		}

		var (text, joined) = GrammarSplice.Join(new GrammarSplice.Part(own, null, null), parts);

		var pieces = ImmutableArray.CreateBuilder<Piece>();

		pieces.Add(new Piece(0, own.Length, path, host.Literal, Site.Attribute));

		for (var at = 0; at < bases.Count; at++)
			pieces.Add(new Piece(
				joined.Segments[at + 1].Start,
				joined.Segments[at + 1].Length,

				// `Source` now holds the path it resolved to, or null where the grammar was
				// written into the attribute — the same two cases the host's own has.
				bases[at].Included.Source,
				bases[at].Included.Literal,

				// A base in a referenced assembly has no attribute to point at; the host's
				// is the nearest place that is somebody's.
				bases[at].Anchor == Site.None ? Site.Attribute : bases[at].Anchor));

		// Parsed twice over a grammar's life: once here for the questions, once in the
		// third stage for the answer. Both are cheap next to normalization and emission,
		// and this one only re-runs when the grammar itself changes. Through the compiler's
		// own reading, so that what the standard library brings in is asked about too.
		var parsed = GramCompiler.Read(
			text, RoslynCSharpScanner.Instance, parts.Count == 0 ? null : own.Length,
			GrammarSplice.Cuts(text, joined.Segments.Skip(1).Select(static one => (one.Start, one.Length)))).File;

		return new Grammar(
			host,
			text,
			path,
			new EquatableArray<Question>(Questions.Of(parsed, host.LocationType)),
			default,
			Values(reports),
			new EquatableArray<Piece>(pieces.ToImmutable()),
			new EquatableArray<string>(Questions.Published(parsed)),
			PublishesAny: PublishesOwn(parsed.Decls, own.Length));
	}

	/// <summary>
	/// Stage three: the grammar compiled against what the host answered. No compilation
	/// reaches here, so it runs only when the grammar or one of the answers changed.
	/// </summary>
	static Parser Compile(
		Grammar grammar, Reporting reporting, BuildSwitches counting, Positional positional, CancellationToken cancellationToken)
	{
		if (grammar.Text is not { } text)
			return new Parser(grammar.Host.Key, null, null, grammar.Reports);

		var host    = grammar.Host;
		var reports = ImmutableArray.CreateBuilder<Report>();

		// More than one piece means a base's grammar was joined onto this one, which is
		// what makes this class a dialect: its parser stands beside the base's and names
		// its members the same. A base whose grammar could not be found leaves one piece
		// and nothing to stand beside, which is the right answer either way.
		var inherits = grammar.Pieces.Items.Length > 1;

		// What the first stage had to say, carried rather than dropped. Every report it
		// used to make came with an early return — no text, so the branch above hands them
		// on — and the first one that could stand beside a grammar that reads perfectly
		// well went silently missing until it was looked for.
		reports.AddRange(grammar.Reports.Items);

		// Whether a `#line` into the host's literal may be left to the output step as a mark. Not
		// where the grammar itself holds the mark's character: its C# is copied into the output as
		// written, and a mark the author wrote would be rewritten as one the compile did. Such a
		// grammar keeps its literal's C# without a `#line` rather than risk a broken file.
		var marked = CSharpEmitter.CanMark(text);

		var timer = reporting != Reporting.None ? Stopwatch.StartNew() : null;
		var options = new GramCompilerOptions
		{
			FileName                    = grammar.Path ?? host.SimpleName + GramFileExtension,
			ClassName                   = host.ClassName,
			Namespace                   = host.Namespace,
			SymbolResolver              = new AnsweredSymbolResolver(grammar.Answers.Items),
			CSharpScanner               = RoslynCSharpScanner.Instance,
			LanguageId                  = host.LanguageId,
			LanguageSource              = host.LanguageId is null ? null : text,
			LanguageClassifications     = host.LanguageId is null ? null : host.LanguageClassifications,
			LanguageRecognitionContract = host.LanguageId is null ? null : host.LanguageRecognitionContract,

			// §7.6. A grammar that is its own file maps onto itself; one written into an
			// attribute maps into the C# file holding it, which has to be searched for
			// rather than computed — see InlineLineMap. Where a host inherits grammars the
			// text is several of them joined, and the map is one per piece with the same
			// two cases inside it.
			LineMap               = MapOf(grammar, text, marked),
			LocationType          = host.LocationType,
			LocationTypeIsClass   = grammar.LocatesClass,
			LocationTakesGap      = grammar.LocatesGap,
			LocatedFacade         = host.LocatedFacade,
			LocatedFacadeDeclared = host.LocatedFacadeDeclared,

			// The host of every grammar this one is built on: what a rule from there calls
			// lives beside it, and `using static` is what puts it in reach without the
			// including class having to derive from anything.
			StaticImports  = [.. host.Includes.Items.Select(static one => one.Imported)],
			SuffixDeclared = host.SuffixDeclared,
			Readings       = host.Readings.Items,
			SpanDeclared   = host.SpanDeclared,
			SpanDeclaredInReading = host.SpanDeclaredInReading,
			InputDeclared  = host.InputDeclared,
			InputDeclaredInReading = host.InputDeclaredInReading,
			AccessUnstated = host.AccessUnstated.Items,
			TypesDeclared  = host.TypesDeclared.Items,
			MembersDeclared = host.SharesLimits ? host.HostMembersDeclared.Items : host.MembersDeclared.Items,
			MembersDeclaredInReading = host.SharesLimits && host.Options.Name is { Length: > 0 } ? host.MembersDeclared.Items : [],
			SharesLimits   = host.SharesLimits,
			SharedTypes    = host.Shared,
			Inherits       = inherits,
			Own            = inherits ? grammar.Pieces.Items[0].Length : null,
			Cuts           = inherits
				? GrammarSplice.Cuts(grammar.Text!, grammar.Pieces.Items.Skip(1).Select(static one => (one.Start, one.Length)))
				: null,

			// The report asked for is the carriers' too: the carrier of each machine and what the
			// tape would hold back, rule by rule.
			// Only the full one — this is analysis nobody pays for who is not reading it.
			ReportCarriers     = reporting == Reporting.Full,
			CountRules         = counting.Counts,
			MemoiseFailures    = counting.Memoises,
			MemoiseSuccesses   = counting.Keeps,
			MemoUnitBudget     = counting.UnitBudget,
			MeasureUnitWork    = counting.MeasuresUnits,
			MemoiseWhileLooking = counting.WhileLooking,
			CollapseForwarders = counting.Collapses,
			SettleRunTails     = counting.Settles,
			Utf8Literals       = counting.Utf8,
			MaybeNullWhen      = counting.MaybeNullWhen,
			StringSyntax       = counting.StringSyntax,
			Checks             = counting.Checks,
			Fuel               = counting.Fuel,
			Steps              = counting.Steps,

			// Experimental and off unless the build asks (DotGramPositionalFollow).
			PositionalFollow      = positional != Positional.Off,
			PositionalFollowSplit = positional == Positional.Split,

			CancellationToken = cancellationToken,
		};

		// What the reading's attribute says, mapped where the editor maps it too, so that it analyses a
		// grammar with the options this compiles it with; and a trace build of the whole project on top.
		host.Options.ApplyTo(options);
		options.Trace |= counting.Traces;

		// An experiment's build reads nothing by methods (DOTGRAM_ENGINE).
		if (counting.Engine)
			options.Direct = false;

		var probe = Probing.Value;

		probe?.Tune?.Invoke(options);

		// The compile alone runs on a stack of its own (DeepStack.Entry): what it reads was gathered
		// before, and what it answers is reported to Roslyn after, on this thread.
		var result = DeepStack.Entry(() => GramCompiler.Compile(text, options));

		probe?.Compiled?.Invoke(options, result);

		timer?.Stop();

		foreach (var diagnostic in result.Diagnostics)
			reports.Add(PlacedIn(grammar, text, diagnostic));

		return new Parser(
			host.Key,
			result.Sources.Count > 0 ? host.HintName + ".g.cs" : null,
			result.Sources.Count > 0 ? result.Sources[0].Text  : null,
			Values(reports),
			new EquatableArray<GeneratedSource>([.. result.Sources.Skip(1)]),
			// The one line a quiet build shows: the generator ran, on this host, and this is what
			// came out of it. What it decided on the way — the mode, the options it was given,
			// and the carrier of every machine — is the detail beside it, which only a build that
			// asked for the full report has at all. The size is the placed text's, so it is left a
			// hole here and filled in where the text is placed (Parser.PlacedAt).
			timer is not null && result.Sources.Count > 0
				? string.Format(CultureInfo.InvariantCulture,
					"DotGram: {0}, {1} normalized {3}, {{0}} bytes UTF-8 C#, {2:F2} ms generation",
					host.HintName, result.NormalizedRuleCount, timer.Elapsed.TotalMilliseconds, result.NormalizedRuleCount == 1 ? "rule" : "rules")
				: null,
			reporting == Reporting.Full && result.Sources.Count > 0
				? string.Format(CultureInfo.InvariantCulture,
					"DotGram: {0}, mode={1}, options: {2}",
					host.HintName,
					result.UsesLexical ? "lexical" : "characters",
					ReportedOptions(host.Options)) +
					string.Concat((result.Carriers ?? []).Select(static line => "\n// " + line))
				: null,
			marked,
			// What it reads from the host where the host writes that for every reading: in a file
			// no reading's suffix can name, since a suffix is an identifier.
			host.Shared
				? new SharedTypesOf(
					(host.Namespace is null ? "" : host.Namespace + ".") + host.ClassName.Replace('<', '_').Replace('>', '_') + ".gram-shared.g.cs",
					host.Namespace,
					host.ClassName,
					result.SharedNeeds,
					host.SpanDeclared && !host.AccessUnstated.Items.Contains("SourceSpan"),
					host.InputDeclared && !host.AccessUnstated.Items.Contains("ParserInput"),
					host.Options.MaxBufferedInputLength,
					host.Options.MaxExtraStacks,
					host.Options.MaxSteps)
				: null);
	}

	/// <summary>Where each piece of the joined text belongs (§7.6).</summary>
	/// <param name="marked">Whether the host's own literal may be mapped with marks at all.</param>
	static ILineMap? MapOf(Grammar grammar, string text, bool marked)
	{
		var pieces = grammar.Pieces.Items;

		if (pieces.Length == 0)
			return MapOfPiece(new Piece(0, text.Length, grammar.Path, grammar.Host.Literal, Site.Attribute), text, marked);

		// One piece is the ordinary case and needs no splicing over it: a host inheriting
		// nothing compiles the map it always did.
		if (pieces.Length == 1)
			return MapOfPiece(pieces[0], text, marked);

		return new SplicedLineMap(
		[
			.. pieces.Select((piece, at) => new SplicedLineMap.Segment(
				piece.Start, piece.Length, MapOfPiece(piece, text, marked && at == 0))),
		]);
	}

	/// <param name="inline">
	/// Whether the piece, if it is written into an attribute, is mapped into its C# file. Only the
	/// host's own is: a base's literal is left without a <c>#line</c>, as it always was.
	/// </param>
	static ILineMap? MapOfPiece(Piece piece, string text, bool inline)
	{
		var written = text.Substring(piece.Start, piece.Length);

		return piece.Path is { } path
			? new GrammarLineMap(written, path)
			: inline && piece.Literal is { } spelling
				? new InlineLineMap(written, spelling)
				: null;
	}

	/// <summary>
	/// A diagnostic placed in the grammar it came from rather than in the joined text.
	/// </summary>
	/// <remarks>
	/// Its position arrives in the joined text's offsets and has to leave in one grammar's,
	/// because that is what a squiggle is put on. A position in the wrapper a joined grammar
	/// is written into belongs to no grammar; it keeps the host's own fallback, which puts
	/// the message on the class rather than nowhere.
	/// </remarks>
	static Report PlacedIn(Grammar grammar, string text, GramDiagnostic diagnostic)
	{
		foreach (var piece in grammar.Pieces.Items)
		{
			if (diagnostic.Position < piece.Start || diagnostic.Position > piece.Start + piece.Length)
				continue;

			// Cut at the piece's end: an unterminated `@(` runs to the end of the joined
			// text, and what lies past the piece is not this grammar's to underline.
			return Report.Of(
				diagnostic with { Position = diagnostic.Position - piece.Start, Length = Math.Min(diagnostic.Length, piece.Start + piece.Length - diagnostic.Position) },
				piece.Path,
				text.Substring(piece.Start, piece.Length),
				piece.Anchor,
				piece.Literal);
		}

		// Past every piece — the standard library, which is spliced on after the pieces are
		// cut. Nowhere to point, so the class it is, with no offset into a literal that does
		// not hold the position.
		return Report.Of(
			diagnostic with { Position = 0, Length = 0 },
			null, text, Site.Attribute);
	}

	/// <summary>The innermost name of a dotted one.</summary>
	static string SimpleNameOf(string className)
	{
		var dot = className.LastIndexOf('.');

		return dot < 0 ? className : className.Substring(dot + 1);
	}

	/// <summary>
	/// What a nested class the generated code declares can be named by: one identifier that is not a
	/// C# keyword, which would need an <c>@</c> the class's own code is not written with.
	/// </summary>
	static bool IsClassName(string name)
	{
		return IsIdentifier(name) && SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None;
	}

	/// <summary>One identifier, which is all a namespace can be named by.</summary>
	static bool IsIdentifier(string name)
	{
		if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_'))
			return false;

		for (var at = 1; at < name.Length; at++)
			if (!(char.IsLetterOrDigit(name[at]) || name[at] == '_'))
				return false;

		return true;
	}

	static EquatableArray<Report> Values(ImmutableArray<Report>.Builder reports)
	{
		return new(reports.ToImmutable());
	}

	/// <summary>
	/// Works out which grammar a host means: the text written into the attribute, an
	/// explicit path, or — with no argument at all — the file named after the class.
	/// </summary>
	static bool TryResolveGrammar(
		ImmutableArray<Report>.Builder reports,
		Host host,
		ImmutableArray<GrammarFile> files,
		out string text,
		out string? path)
	{
		return TryResolveGrammar(
			reports, host.Source, host.SimpleName, host.ClassName, Site.Attribute, files,
			out text, out path);
	}

	/// <summary>
	/// The same for a grammar that is not this host's — one it inherits.
	/// </summary>
	/// <remarks>
	/// Told apart from the host's own by nothing at all, which is the point: a base's
	/// grammar is found the way any grammar is, and its diagnostics are placed against the
	/// class that declares it rather than against the one that inherited it.
	/// </remarks>
	static bool TryResolveGrammar(
		ImmutableArray<Report>.Builder reports,
		string?                        source,
		string                         simpleName,
		string                         className,
		int                            anchor,
		ImmutableArray<GrammarFile>    files,
		out string                     text,
		out string?                    path)
	{
		text = "";
		path = null;

		// A single line ending in .gram is a path; anything else is the grammar itself.
		// The two are told apart exactly the way the attribute documents it, and a grammar
		// short enough to be mistaken for a path would not be a grammar.
		if (source is { } written && !IsPath(written))
		{
			text = written;

			return true;
		}

		var wanted = source ?? simpleName + GramFileExtension;
		var found  = files.Where(file => Matches(file.Path, wanted)).ToImmutableArray();

		switch (found.Length)
		{
			case 1:
				text = found[0].Text;
				path = found[0].Path;

				return true;

			case 0:
				reports.Add(Report.Of(
					Diagnostics.GrammarFileNotFound, anchor, wanted, className));

				return false;

			default:
				// Picking one by reference order would make which file won invisible.
				reports.Add(Report.Of(
					Diagnostics.AmbiguousGrammarFile,
					anchor,
					wanted,
					string.Join(", ", found.Select(file => file.Path))));

				return false;
		}
	}

	static bool IsPath(string source)
	{
		return GramIncludes.IsPath(source);
	}

	/// <summary>A grammar's text with its line ends made one, so that a file checked out with CRLF is the text an assembly carries with LF.</summary>
	static string Normalized(string text)
	{
		return text.Replace("\r\n", "\n");
	}

	/// <summary>
	/// The grammar files a host can read: those its own grammar, or a grammar it includes, would be
	/// looked for by — the same names <see cref="TryResolveGrammar(ImmutableArray{Report}.Builder, string?, string, string, int, ImmutableArray{GrammarFile}, out string, out string?)"/>
	/// matches against.
	/// </summary>
	/// <remarks>
	/// What the stage that reads the grammar is handed, so that it compares equal while every file it
	/// can read stays as it was, whatever else changes.
	/// </remarks>
	static EquatableArray<GrammarFile> Candidates(Host host, ImmutableArray<GrammarFile> files)
	{
		var wanted = new List<string>();

		if (host.Source is not { } own || IsPath(own))
			wanted.Add(host.Source ?? host.SimpleName + GramFileExtension);

		foreach (var included in host.Includes.Items)
			if (included.Source is not { } source || IsPath(source))
				wanted.Add(included.Source ?? SimpleNameOf(included.ClassName) + GramFileExtension);

		return new EquatableArray<GrammarFile>([.. files.Where(file => wanted.Any(one => Matches(file.Path, one)))]);
	}

	/// <summary>
	/// A file matches a wanted path when it ends with it on a separator boundary — the
	/// attribute names a path relative to the project, and what reaches us is absolute.
	/// </summary>
	static bool Matches(string filePath, string wanted)
	{
		return GramIncludes.Matches(filePath, wanted);
	}

	// ── What the shell carries between stages ────────────────────────────────────

	readonly record struct GrammarFile(string Path, string Text);

	/// <summary>
	/// A grammar a host inherits, as the attribute on that base class spells it.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Values and not symbols, for the reason <see cref="Host"/> gives about itself. Read in
	/// the cheap stage all the same: <c>ForAttributeWithMetadataName</c> hands over the
	/// target's symbol because that provider is semantic anyway, so walking to a base and
	/// reading a constant off it costs no dependency on the compilation and loses no
	/// caching. A string is equatable, and editing a base's grammar invalidates its
	/// derivatives exactly as it should.
	/// </para>
	/// <para>
	/// <see cref="Source"/> is the attribute's argument unresolved — a path or the text
	/// itself, told apart the same way the host's own is, and by the same code, one stage
	/// later where the additional files are in hand.
	/// </para>
	/// </remarks>
	/// <param name="Name">What a grammar including this one writes after `using`.</param>
	/// <param name="ClassName">Whose grammar it is, for anything that has to say so.</param>
	/// <param name="Placed">
	/// Whether its attribute is in this compilation's source, so a report can point at it. Where
	/// it is is the host's <see cref="Site"/>, which the compile does not read.
	/// </param>
	/// <param name="Portable">
	/// The grammar as the included class carries it — <c>[GramSource]</c>, written there by
	/// the generator that compiled it. Null where the class was not compiled by this
	/// generator. What makes an include work across an assembly boundary, where the
	/// <c>.gram</c> file is nowhere in reach.
	/// </param>
	/// <param name="Imported">
	/// The class as the generated file imports it: its name under the root it is reached from,
	/// <c>global::</c>, or the extern alias of the reference that brings it in.
	/// </param>
	readonly record struct Included(
		string  Name,
		string  ClassName,
		string? Source,
		string? Literal,
		bool    Placed,
		string? Portable = null,
		string  Imported = "");

	/// <summary>
	/// Every option of a reading as the full report prints it: under the names it is written with,
	/// what the reading said or took from the first, and the default where neither said anything.
	/// </summary>
	static string ReportedOptions(GramHostOptions options)
	{
		var carrier = ((CarrierKind)options.Carrier).ToString();

		return string.Join(", ",
			"Lexical="                + options.Lexical,
			"Carrier="                + carrier,
			"ConstructionsMayThrow="  + options.ConstructionsMayThrow,
			"BufferedText="           + options.BufferedText,
			"BufferedBytes="          + options.BufferedBytes,
			"UseSpanCaptures="        + options.UseSpanCaptures,
			"InitialBufferSize="      + options.InitialBufferSize.ToString(CultureInfo.InvariantCulture),
			"MaxBufferedInputLength=" + options.MaxBufferedInputLength.ToString(CultureInfo.InvariantCulture),
			"MaxExtraStacks="         + options.MaxExtraStacks.ToString(CultureInfo.InvariantCulture),
			"TargetMethodPartSize="   + options.TargetMethodPartSize.ToString(CultureInfo.InvariantCulture),
			"LocationType="           + (options.LocationType ?? "none"),
			"ExportGrammar="          + options.ExportGrammar,
			"Trace="                  + options.Trace);
	}

	/// <summary>
	/// A class marked <c>[Gram]</c>, reduced to what generation needs.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Deliberately values rather than symbols: an incremental generator compares what
	/// each step produced to decide whether the next one must run again, and a symbol
	/// compares equal to nothing across compilations.
	/// </para>
	/// <para>
	/// And what the class says rather than where it says it. Where — the attribute, where the
	/// literal begins, its line and column — is the host's <see cref="Site"/>, which travels
	/// beside this and reaches only the output and the reporting, so that an edit moving the
	/// class and leaving the grammar as it was leaves the compile to be reused (D145).
	/// </para>
	/// </remarks>
	/// <param name="Key">
	/// Which of the class's readings this is, to find its <see cref="Site"/> by: two readings
	/// may name one scope, and that is reported against each of them.
	/// </param>
	/// <param name="Literal">
	/// The grammar exactly as the attribute spells it — quotes, escapes, indentation and
	/// all — or null when the grammar came from a file.
	/// </param>
	readonly record struct Host(
		string  Key,
		string  ClassName,
		string? Namespace,
		string  HintName,
		bool    IsPartial,
		string? Source,
		string? LanguageId,
		string  LanguageClassifications,
		string  LanguageRecognitionContract,
		GramHostOptions Options,
		string? Literal    = null,
		EquatableArray<Included> Includes = default,
		bool    SuffixDeclared = false,
		bool    SpanDeclared   = false,
		bool    SpanDeclaredInReading = false,
		bool    InputDeclared  = false,
		bool    InputDeclaredInReading = false,
		EquatableArray<string> AccessUnstated = default,
		EquatableArray<string> TypesDeclared   = default,
		EquatableArray<string> MembersDeclared = default,
		EquatableArray<string> HostMembersDeclared = default,
		bool    Repeated       = false,
		bool    Shared         = false,
		bool    SharesLimits   = false,
		string? LocationType   = null,
		string? LocatedFacade  = null,
		bool    LocatedFacadeDeclared = false,
		EquatableArray<string> Readings = default,
		EquatableArray<string> Classified = default,
		bool    Variant        = false,
		EquatableArray<string> DroppedAliases = default,
		string  Identity       = "")
	{
		/// <summary>
		/// The name a grammar including this one writes after <c>using</c>.
		/// </summary>
		/// <remarks>
		/// The host's own name unless the attribute said otherwise, so that following the
		/// <c>:</c> from an including class lands on the answer. Not the C# namespace of
		/// the generated code, which is decided by where the host is declared — the two
		/// senses of the word were separated on purpose (docs/internal/next.md, the `context` to
		/// `namespace` rename) and are kept apart here by not using it.
		/// </remarks>
		public string IncludedName => Options.DefaultAlias ?? SimpleName;



		/// <summary>
		/// The host as metadata names it, for looking its own members up.
		/// </summary>
		/// <remarks>
		/// Nested classes are joined by <c>+</c> and not by <c>.</c>, and a generic one is named by
		/// how many type parameters it has and not by their names — <c>Outer&lt;T&gt;.Parser</c> is
		/// metadata's <c>Outer`1+Parser</c> — which is the whole difference between what a grammar
		/// writes and what a compilation is asked. A type parameter's name has no dot in it, so the
		/// parts are the classes.
		/// </remarks>
		public string MetadataName
		{
			get
			{
				var parts = ClassName.Split('.');

				for (var at = 0; at < parts.Length; at++)
					if (parts[at].IndexOf('<') is var open && open >= 0)
						parts[at] = parts[at].Substring(0, open) + "`" + (parts[at].Count(static one => one == ',') + 1).ToString(CultureInfo.InvariantCulture);

				var nested = string.Join("+", parts);

				return Namespace is null ? nested : Namespace + "." + nested;
			}
		}

		/// <summary>
		/// The class the grammar is looked up by: the innermost one, without its type
		/// parameters — <c>Parser&lt;T&gt;</c> looks for <c>Parser.gram</c>.
		/// </summary>
		public string SimpleName => GramIncludes.HostSimpleName(ClassName);

		static string TypeParametersOf(ClassDeclarationSyntax declaration)
		{
			return declaration.TypeParameterList is { Parameters.Count: > 0 } parameters
				? "<" + string.Join(", ", parameters.Parameters.Select(static p => p.Identifier.ValueText)) + ">"
				: "";
		}

		/// <summary>
		/// One host per reading the class asks for: the <c>[Gram]</c>, and then every
		/// <c>[GramParserVariant]</c> in the order written.
		/// </summary>
		/// <remarks>
		/// Several are several compilations of the class, each in a nested class of its own
		/// and a file of its own. A suffix written twice, or left off twice, would name one
		/// scope twice; the second one to do it is marked here and told so where the rest of
		/// the host's own diagnostics are said.
		/// </remarks>
		public static ImmutableArray<(Host Host, Site Site)> All(GeneratorAttributeSyntaxContext candidate)
		{
			var type     = (INamedTypeSymbol)candidate.TargetSymbol;
			var readings = new List<AttributeData>(candidate.Attributes);

			// Only the class's own: `[GramParserVariant]` is what a class writes about its own
			// grammar, and a base class's readings are that class's compilations.
			foreach (var attribute in type.GetAttributes())
				if (attribute.AttributeClass?.ToDisplayString() == GramParserVariantAttribute)
					readings.Add(attribute);

			var hosts = ImmutableArray.CreateBuilder<(Host Host, Site Site)>(readings.Count);
			var taken = new HashSet<string>(StringComparer.Ordinal);

			// A reading that differs from the first only in being told where its values were
			// written, decided per call: not a compilation of its own but a nested class of
			// published methods over the first's parser, which is compiled with the location
			// type and told the class's name.
			string? facade         = null;
			string? facadeLocation = null;
			var     facadeDeclared = false;
			Place?  facadeAt       = null;

			for (var index = 1; index < readings.Count; index++)
			{
				var (perCall, perCallSite, _) = From(candidate, readings[index], index);

				// A name no class can have stays a reading of its own, to be told so (GRAM0007), rather
				// than becoming the name of a class the generated code declares.
				if (!perCall.Options.UsePerCallLocations || perCall.LocationType is null || perCall.Options.Name is not { } name || !IsClassName(name) || facade is not null)
					continue;

				facade         = perCall.Options.Name;
				facadeLocation = perCall.LocationType;
				facadeDeclared = perCall.SuffixDeclared;
				facadeAt       = perCallSite.At;
				readings.RemoveAt(index);
				index--;
			}

			GramHostOptions? firstOptions = null;

			foreach (var attribute in readings)
			{
				// Everything a reading does not say, it takes from the grammar's own: which
				// grammar, whether it is read as tokens, how it is divided. That is what a
				// `[GramParserVariant]` means — the same parser, compiled differently — and what it
				// does say is the difference. The first has nothing to take from.
				var (host, site, options) = From(
					candidate, attribute, hosts.Count, firstOptions is null ? null : (hosts[0].Host, hosts[0].Site, firstOptions));

				firstOptions ??= options;

				hosts.Add((
					host with
					{
						Repeated = !taken.Add(host.Options.Name ?? ""),

						// What the host's own C# names is written once for every reading, in a file of
						// the host's own, from what each says it needs (SharedTypes).
						Shared   = readings.Count > 1,

						// And the limits a caller sets, by every reading that leaves their defaults the
						// first's: one setting bounds them all (CSharpHostShape.SharesLimits).
						SharesLimits = readings.Count > 1 &&
							options.MaxSteps               == firstOptions.MaxSteps &&
							options.MaxBufferedInputLength == firstOptions.MaxBufferedInputLength &&
							options.MaxExtraStacks         == firstOptions.MaxExtraStacks,
					},
					site));
			}

			// Given to the first only once every reading has taken what it inherits from it: the
			// location type is the per-call facade's, and another reading compiled into a class of its
			// own would otherwise inherit it and locate on every call.
			if (facade is not null)
				hosts[0] = (
					hosts[0].Host with
					{
						LocationType          = facadeLocation,
						LocatedFacade         = facade,
						LocatedFacadeDeclared = facadeDeclared,
					},
					hosts[0].Site with { Located = facadeAt });

			// The class of every reading, and the per-call facade's, told to each of them: what a
			// member may not be called and what a rule's type is named against, alike in all of them
			// (GramCompilerOptions.Readings).
			if (hosts.Count > 1 || facade is not null)
			{
				var classes = new EquatableArray<string>([.. hosts
					.Select(static one => one.Host.Options.Name)
					.Append(facade)
					.OfType<string>()
					.Where(static one => one.Length > 0)
					.Distinct(StringComparer.Ordinal)]);

				for (var at = 0; at < hosts.Count; at++)
					hosts[at] = (hosts[at].Host with { Readings = classes }, hosts[at].Site);
			}

			return hosts.ToImmutable();
		}

		/// <param name="reading">Which of the class's readings this is, the first being 0.</param>
		static (Host Host, Site Site, GramHostOptions Options) From(
			GeneratorAttributeSyntaxContext candidate,
			AttributeData attribute,
			int reading,
			(Host Host, Site Site, GramHostOptions Options)? firstRead = null)
		{
			var first = firstRead?.Host;

			var type        = (INamedTypeSymbol)candidate.TargetSymbol;
			var declaration = (ClassDeclarationSyntax)candidate.TargetNode;

			// A [GramParserVariant]'s one argument is the name of its class, and not a grammar: it takes
			// the first reading's.
			var variant = attribute.AttributeClass?.ToDisplayString() == GramParserVariantAttribute;

			var source = !variant && attribute.ConstructorArguments.Length == 1
				? attribute.ConstructorArguments[0].Value as string
				: null;

			var named = source is null && first is not null;

			// What the reading's named arguments say, and what it does not say taken from the
			// first's: read where the editor reads them too, so that it analyses a grammar with the
			// options this compiles it with.
			var options = GramHostOptions.Read(attribute, type, firstRead?.Options);

			// A measurement build that defines DOTGRAM_STEPS_ALWAYS counts the steps of every grammar, as if
			// each had written MaxSteps = int.MaxValue: what the count costs where nobody asked for it. A
			// grammar that writes its own MaxSteps keeps it.
			var symbols = declaration.SyntaxTree.Options.PreprocessorSymbolNames;

			if (options.MaxSteps is null &&
				(symbols.Contains(StepsAlwaysSymbol) || symbols.Contains(FuelAllSymbol) || symbols.Contains(FuelCutSymbol)))
			{
				options = options with { MaxSteps = int.MaxValue };
			}

			var languageId = type.GetAttributes()
				.FirstOrDefault(static candidate =>
					candidate.AttributeClass?.ToDisplayString() == GramMetadataNames.QualifiedLanguage)
				?.ConstructorArguments.FirstOrDefault().Value as string;
			var classifications = string.Join("\n", type.GetAttributes()
				.Where(static candidate =>
					candidate.AttributeClass?.ToDisplayString() == GramMetadataNames.QualifiedClassify)
				.Select(Classification)
				.Where(static value => value is not null));
			var recognitionContract = string.Join("\n", type.GetAttributes()
				.Select(RecognitionContract)
				.Where(static value => value is not null));

			var suffix = options.Name;

			// Whether the host declares that nested class itself, and so says how visible it
			// is. What a generator sees is the author's code alone — its own output is not in
			// the compilation yet — so a member of that name is the author's.
			var suffixDeclared = suffix is { Length: > 0 } && type.GetTypeMembers(suffix).Length > 0;

			// The same for the span the host's C# names (GramCompilerOptions.SpanDeclared).
			var spanDeclared = type.GetTypeMembers("SourceSpan").Length > 0;

			// And for the view of the input a recognizer takes (GramCompilerOptions.InputDeclared).
			var inputDeclared = type.GetTypeMembers("ParserInput", 1).Length > 0;

			// And in the reading's own class, where the author declares that (GramCompilerOptions.SpanDeclaredInReading).
			var spanDeclaredInReading = suffixDeclared &&
				type.GetTypeMembers(suffix!).Any(static reading => reading.GetTypeMembers("SourceSpan").Length > 0);

			// The same for the view of the input (GramCompilerOptions.InputDeclaredInReading).
			var inputDeclaredInReading = suffixDeclared &&
				type.GetTypeMembers(suffix!).Any(static reading => reading.GetTypeMembers("ParserInput", 1).Length > 0);

			// The span and the view the author declares a part of, in the host or in the reading's class, with
			// nothing said of who may see them: the generated part says it then (GramCompilerOptions.AccessUnstated).
			var accessUnstated = new[] { ("SourceSpan", 0), ("ParserInput", 1) }
				.Where(one => type.GetTypeMembers(one.Item1, one.Item2)
					.Concat(suffixDeclared ? type.GetTypeMembers(suffix!).SelectMany(reading => reading.GetTypeMembers(one.Item1, one.Item2)) : [])
					.Any(static declared => !StatesAccess(declared)))
				.Select(static one => one.Item1)
				.ToArray();

			// What the author declares in the class the reading goes into under a name the generated part
			// declares beside it (GramCompilerOptions.MembersDeclared). A reading's class the author did
			// not declare holds nothing of the author's.
			var into = suffix is not { Length: > 0 }
				? type
				: suffixDeclared ? type.GetTypeMembers(suffix).First() : null;
			var membersDeclared = into is null
				? []
				: CSharpEmitter.LimitsNames
					.Where(name => into.GetMembers(name).Length > 0)
					.ToArray();

			// The same in the host, where a reading of several shares the host's limits.
			var hostMembersDeclared = CSharpEmitter.LimitsNames
				.Where(name => type.GetMembers(name).Length > 0)
				.ToArray();

			// The classes the author declares in the class the reading goes into, which a rule's type of
			// the same name is a part of, where the author's part says who may see it
			// (GramCompilerOptions.TypesDeclared). A part that says nothing leaves it to the generated part.
			var typesDeclared = into is null
				? []
				: into.GetTypeMembers()
					.Where(static nested => nested is { TypeKind: TypeKind.Class, Arity: 0 } && StatesAccess(nested))
					.Select(static nested => nested.Name)
					.Distinct(StringComparer.Ordinal)
					.OrderBy(static name => name, StringComparer.Ordinal)
					.ToArray();

			// A request, like `Lexical`: a grammar the reader cannot write is written the
			// way it was before the reader existed and told so (GRAM5006).
			// The literal as written, kept beside the value it decodes to. A diagnostic
			// carries an offset into the value; putting it where the author can see it
			// means finding that place in the spelling, and the spelling is the only thing
			// that knows where the escapes and the indentation went.
			// The first positional argument and not the only one: a named argument beside it
			// is legal — `[Gram("…", DefaultAlias = "Json")]` — and requiring exactly one
			// would quietly stop finding the spelling the moment somebody wrote one, taking
			// every diagnostic's placement with it.
			var written = !variant && attribute.ApplicationSyntaxReference?.GetSyntax() is AttributeSyntax syntax &&
				syntax.ArgumentList?.Arguments.FirstOrDefault(
					static argument => argument.NameEquals is null) is
						{ Expression: LiteralExpressionSyntax spelled }
					? spelled.Token
					: default;

			// A nested host is written back out nested, so every enclosing class has to be
			// partial too. Checking here says so at the class; leaving it says so at
			// generated code the author never wrote.
			var names     = new List<string>();
			var isPartial = true;

			for (var node = declaration; node is not null; node = node.Parent as ClassDeclarationSyntax)
			{
				// With the type parameters: a partial declaration has to name them the
				// same way, or it declares a different type. Their constraints do not
				// have to be repeated, and are not.
				names.Insert(0, node.Identifier.ValueText + TypeParametersOf(node));
				isPartial &= node.Modifiers.Any(modifier => modifier.ValueText == "partial");
			}

			var hintName = HintNameOf(type, suffix);
			var key      = hintName + "#" + reading.ToString(CultureInfo.InvariantCulture);
			var included = Inherited(type, candidate.SemanticModel.Compilation);

			// Where the literal is: the first's where the grammar is, as the spelling is.
			var literal = written == default
				? default
				: written.GetLocation().GetLineSpan().StartLinePosition;

			var site = named
				? firstRead!.Value.Site with { Key = key }
				: new Site(
					key,
					At:        null,
					Path:      written == default ? null : candidate.SemanticModel.SyntaxTree.FilePath,
					LiteralAt: written == default ? 0 : written.SpanStart,
					Line:      literal.Line + 1,
					Column:    literal.Character + 1,
					Bases:     default);

			site = site with
			{
				At    = Place.Of(attribute.ApplicationSyntaxReference is { } reference
					? Microsoft.CodeAnalysis.Location.Create(reference.SyntaxTree, reference.Span)
					: declaration.Identifier.GetLocation()),
				Bases = new EquatableArray<Site.Base>([.. included.Select(static one => one.Site)]),
			};

			site = site with { Named = named ? firstRead!.Value.Site.Named : site.At };

			// What the class classifies, held to its grammar once, with the first reading: a
			// [GramClassify] is about the language, which every reading of the class speaks. The
			// targets go with what the class says, where each is written with where it is (D145).
			var classifies = reading == 0
				? type.GetAttributes()
					.Where(static one =>
						one.AttributeClass?.ToDisplayString() == GramMetadataNames.QualifiedClassify &&
						one.ConstructorArguments is [{ Value: string }, ..])
					.ToArray()
				: [];

			site = site with { Classified = new EquatableArray<Site.Base>([.. classifies.Select(static one => new Site.Base(Place.Of(TargetOf(one)), 0))]) };

			var host = new Host(
				Key:        key,
				ClassName:  string.Join(".", names),
				Namespace:  type.ContainingNamespace.IsGlobalNamespace
					? null
					: type.ContainingNamespace.ToDisplayString(),
				HintName:   hintName,
				IsPartial:  isPartial,
				Source:     named ? first!.Value.Source : source,
				LanguageId: languageId,
				LanguageClassifications:     classifications,
				LanguageRecognitionContract: recognitionContract,
				// The reading as GramHostOptions read it, which is what the compilation is handed
				// (GramHostOptions.ApplyTo): what the attribute says is read from there.
				Options:    options,
				// The spelling stays the first's where the grammar is: a diagnostic carries an
				// offset into the grammar, and putting it where the author can see it means
				// finding it in the text they actually wrote.
				Literal:    named ? first!.Value.Literal   : written == default ? null : written.Text,
				Includes:   new EquatableArray<Included>([.. included.Select(static one => one.Included)]),
				SuffixDeclared: suffixDeclared,
				SpanDeclared:   spanDeclared,
				SpanDeclaredInReading: spanDeclaredInReading,
				InputDeclared:  inputDeclared,
				InputDeclaredInReading: inputDeclaredInReading,
				AccessUnstated: new EquatableArray<string>([.. accessUnstated]),
				TypesDeclared:  new EquatableArray<string>([.. typesDeclared]),
				MembersDeclared: new EquatableArray<string>([.. membersDeclared]),
				HostMembersDeclared: new EquatableArray<string>([.. hostMembersDeclared]),
				// The reading's own until the per-call facade's is given to the first (All).
				LocationType:   options.LocationType,
				Variant:        variant,
				// Aliases written with a name they had before 0.3.0, here or on any class the grammar is
				// built on: GRAM0012 says so, and the names they no longer reach are not said again.
				DroppedAliases: new EquatableArray<string>(Renamed.DroppedAliases(type, candidate.SemanticModel.Compilation)),
				// What GRAM4059 tells the class by, from every other host's walk (Reached).
				Identity:       IdentityOf(type),
				Classified:     new EquatableArray<string>([.. classifies.Select(static one => (string)one.ConstructorArguments[0].Value!)]));

			return (host, site, options);
		}

		static string? Classification(AttributeData attribute)
		{
			if (attribute.ConstructorArguments is not
				[
					{ Value: string target },
					{ Kind: TypedConstantKind.Enum, Value: not null } role,
				])
				return null;

			var field = role.Type?.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(candidate =>
				candidate.HasConstantValue && Equals(candidate.ConstantValue, role.Value));
			return field is null ? null : target + "\t" + field.Name;
		}

		/// <summary>Where a <c>[GramClassify]</c>'s target is written, as the editor reports it too; the attribute where it cannot be found.</summary>
		static Microsoft.CodeAnalysis.Location? TargetOf(AttributeData attribute)
		{
			if (attribute.ApplicationSyntaxReference is not { } reference)
				return null;

			var syntax = reference.GetSyntax();
			var span   = syntax is AttributeSyntax { ArgumentList.Arguments: [{ Expression: var expression }, ..] }
				? DotGram.Language.CSharpStringMap.ValueSpanOf(expression)
				: reference.Span;

			return Microsoft.CodeAnalysis.Location.Create(reference.SyntaxTree, span);
		}

		static string? RecognitionContract(AttributeData attribute)
		{
			var name = attribute.AttributeClass?.ToDisplayString();
			return (name, attribute.ConstructorArguments) switch
			{
				(GramMetadataNames.QualifiedToolingGuard, [{ Value: string expression }, { Value: bool accepted }]) =>
					"G\t" + expression + "\t" + (accepted ? "1" : "0"),
				(GramMetadataNames.QualifiedToolingExternal, [{ Value: string method }, { Value: string rule }]) =>
					"E\t" + method + "\t" + rule,
				_ => null,
			};
		}

		/// <summary>
		/// An included class by the root it is reached from: a reference with extern aliases and
		/// no <c>global</c> among them puts its namespaces under the alias and not under
		/// <c>global::</c>, and the generated file declares the alias it names.
		/// </summary>
		static string Imported(INamedTypeSymbol type, Compilation compilation)
		{
			var aliases = type.ContainingAssembly is { } assembly && compilation.GetMetadataReference(assembly) is { } reference
				? reference.Properties.Aliases
				: ImmutableArray<string>.Empty;
			var root    = aliases.IsDefaultOrEmpty || aliases.Contains("global") ? "global" : aliases[0];

			return root + "::" + type.ToDisplayString();
		}

		/// <summary>Every grammar this one is built on, nearest first.</summary>
		/// <remarks>
		/// The walk is <see cref="GramIncludes.Walk"/>, which the editor reads too, so that what
		/// it analyses a grammar with is what this compiles it with. What is added here is
		/// where each one's attribute is written, for a report to point at.
		/// </remarks>
		static ImmutableArray<(Included Included, Site.Base Site)> Inherited(INamedTypeSymbol type, Compilation compilation)
		{
			var included = ImmutableArray.CreateBuilder<(Included, Site.Base)>();

			foreach (var include in GramIncludes.Walk(type))
			{
				var attribute = include.Attribute;

				var spelled = attribute.ApplicationSyntaxReference?.GetSyntax() is AttributeSyntax syntax &&
					syntax.ArgumentList?.Arguments.FirstOrDefault(
						static argument => argument.NameEquals is null) is
							{ Expression: LiteralExpressionSyntax literal }
						? literal.Token
						: default;

				// Null where the base is in a referenced assembly, which is what makes
				// a diagnostic in its grammar have nowhere to point (docs/internal/next.md):
				// another project's compilation handed over as a reference has syntax, but
				// not this compilation's.
				var at = Place.Of(include.Placed && attribute.ApplicationSyntaxReference is { } reference
					? Microsoft.CodeAnalysis.Location.Create(reference.SyntaxTree, reference.Span)
					: null);

				included.Add((
					new Included(
						Name:      include.Name,
						ClassName: include.Type.ToDisplayString(),
						Source:    include.Source,
						Literal:   spelled == default ? null : spelled.Text,
						Placed:    include.Placed,
						Portable:  include.Portable,
						Imported:  Imported(include.Type, compilation)),
					new Site.Base(at, spelled == default ? 0 : spelled.SpanStart)));
			}

			return included.ToImmutable();
		}
	}
}
